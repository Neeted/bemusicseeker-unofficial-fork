using System.Collections.Specialized;
using System.Net;
using System.Text;
using System.Web;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using Ribbit.Net;
using static BeMusicSeeker.TestSupport.Components.PlaylistUrlOwnershipTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaylistUrlAcquisitionOwnershipTests
{
    private const string DriveFolderUrl = "https://drive.google.com/drive/u/2/folders/Parent_Id/?ignored=1&resourcekey=parent%2Bkey#original";
    private const string DriveEmbeddedFolderUrl = "https://drive.google.com/embeddedfolderview?id=Parent_Id&resourcekey=parent%2Bkey";
    private const string DriveArchiveEndpoint = "https://drive.usercontent.google.com/download";
    private const string DriveArchiveDownload = DriveArchiveEndpoint + "?id=";
    private const string DriveManbowWork = "https://manbow.nothing.sh/event/event.cgi?action=More_def&num=1&event=1";
    private const string DriveExplicitMirror = "https://files.invalid/mirror.zip";

    /// <summary>実際の埋込DOMの書庫だけを一覧順に試し、子固有のキーを初回から送り、404と別MD5の後に対象を採用して探索を終えます。</summary>
    [TestMethod]
    [DataRow(3)]
    [DataRow(4)]
    public async Task DriveFolder_CollectsOnlyItsListedArchivesAndUsesEachChildKey(int successAt)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        (string Id, string? Key)[] children = [("Expired", "early+%2F"), ("Other", "second&1"), ("Public", null), ("Later", null)];
        const string html = """
            <!DOCTYPE html><html><body>
            <div class="flip-entry"><a href="https://files.invalid/foreign.zip"><div class="flip-entry-title">Foreign.zip</div></a></div>
            <div class="flip-entry"><a href="https://user@drive.google.com/file/d/UserInfo/view"><div class="flip-entry-title">Wrong.zip</div></a></div>
            <div class="flip-entry"><a href="https://drive.google.com:444/file/d/CustomPort/view"><div class="flip-entry-title">Wrong.zip</div></a></div>
            <div class="flip-entry"><a href="https://drive.google.com/drive/folders/Nested"><div class="flip-entry-title">Nested.zip</div></a></div>
            <div class="flip-entry"><a href="https://drive.google.com/file/d/OtherPath/preview"><div class="flip-entry-title">Wrong.zip</div></a></div>
            <div class="flip-entry"><a href="https://drive.google.com/open?id=OpenId"><div class="flip-entry-title">Wrong.zip</div></a></div>
            <div class="flip-entry"><a href="https://drive.google.com/file/d/OtherDom/view">Wrong.zip</a><span class="flip-entry-title">Wrong.zip</span></div>
            <div class="flip-entry"><a href="https://drive.google.com/file/d/OtherAnchor/view">Wrong.zip</a><a><span class="flip-entry-title">Wrong.zip</span></a></div>
            <div class="flip-entry"><a href="https://drive.google.com/file/d/Chart/view"><div class="flip-entry-title">Song.bms</div></a></div>
            <textarea><a href="https://drive.google.com/file/d/Unknown/view"><div class="flip-entry-title">Unknown.zip</div></a></textarea>
            <svg><a href="https://drive.google.com/file/d/Svg/view"><text class="flip-entry-title">SVG.zip</text></a></svg>
            <div class="flip-entry"><a href="https://drive.google.com/file/d/Expired/view?usp=sharing&amp;resourcekey=early%2B%252F"><div class="flip-entry-title"> first.ZIP </div></a></div>
            <div class="flip-entry"><a href="https://drive.google.com/file/d/Other/view/?resourcekey=second%261&amp;ignored=1"><div class="flip-entry-title">second.rar</div></a></div>
            <div class="flip-entry"><a href="/file/d/Public/view?usp=sharing"><div class="flip-entry-title">third.7z</div></a></div>
            <div class="flip-entry"><a href="https://drive.google.com/file/d/Later/view"><div class="flip-entry-title">later.lzh</div></a></div>
            </body></html>
            """;
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) =>
        {
            if (uri.AbsoluteUri == DriveEmbeddedFolderUrl) { return Task.FromResult(CollectionTextResponse(uri, html, "text/html")); }
            Assert.AreEqual(DriveArchiveEndpoint, uri.GetLeftPart(UriPartial.Path));
            NameValueCollection query = HttpUtility.ParseQueryString(uri.Query);
            int index = Array.FindIndex(children, child => child.Id == query["id"]);
            Assert.IsTrue(index >= 0 && index < successAt, $"一覧の有効な子だけを、照合成立まで要求します。実際の要求は {uri.AbsoluteUri} です。");
            Assert.AreEqual(children[index].Key, query["resourcekey"]);
            Assert.AreEqual("download", query["export"]);
            Assert.AreEqual(children[index].Key == null ? 2 : 3, query.Count);
            if (index == 0) { throw new HttpRequestException("missing", null, HttpStatusCode.NotFound); }
            return Task.FromResult(DriveFolderArchiveResponse(uri, index + 1 == successAt ? "a" : "b"));
        });
        var dialogs = new RecordingPlaylistUrlDialogService();
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(CollectionMd5s[0], DriveFolderUrl)])
            .WaitAsync(TestContext.CancellationToken);

        string[] expected = [DriveEmbeddedFolderUrl, .. children.Take(successAt).Select(child => child.Id)];
        CollectionAssert.AreEqual(expected, gateway.Requests.Select(request => request.Uri.AbsoluteUri == DriveEmbeddedFolderUrl
            ? DriveEmbeddedFolderUrl : HttpUtility.ParseQueryString(request.Uri.Query)["id"]).ToArray());
        Assert.AreEqual(CollectionMd5s[0], install.Applies.Single().Choices.Single().Md5);
        Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>同じ一覧を一回取得しても、対象タイトルごとに掲載ファイル名を評価し、各譜面に対応する子を先に取得します。</summary>
    [TestMethod]
    public async Task DriveFolder_SharedListingPrefersEachSelectedTitle()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var embedded = new Uri(DriveEmbeddedFolderUrl);
        var first = new Uri(DriveArchiveDownload + "33&export=download");
        var second = new Uri(DriveArchiveDownload + "11&export=download");
        string html = DriveFolderEntry("11", "Second Work.zip") + DriveFolderEntry("22", "Other.zip") + DriveFolderEntry("33", "first-work.zip");
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            DriveEmbeddedFolderUrl => CollectionTextResponse(uri, html, "text/html"),
            _ when uri == first => DriveFolderArchiveResponse(uri, "a"),
            _ when uri == second => DriveFolderArchiveResponse(uri, "b"),
            _ => throw new AssertFailedException("別作品の子を取得しました。")
        }));
        var dialogs = new RecordingPlaylistUrlDialogService();
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

        await workspace.RunPlaylistExternalPackageLookupAsync([DriveFolderRow(CollectionMd5s[0], "Ｆｉｒｓｔ　Ｗｏｒｋ [Hyper]"), DriveFolderRow(CollectionMd5s[1], "Second Work")])
            .WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { embedded, first, second }, gateway.Requests.Select(request => request.Uri).ToArray());
        CollectionAssert.AreEqual(CollectionMd5s.Take(2).ToArray(), install.Applies.SelectMany(apply => apply.Choices).Select(choice => choice.Md5).ToArray());
        Assert.AreEqual(CollectionSummary(2, 0, 2, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>同順位の子は掲載順に8件まで試し、対象MD5を持つ9件目を取得しません。</summary>
    [TestMethod]
    public async Task DriveFolder_LimitsEqualRankedChildrenToEightInListingOrder()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var embedded = new Uri(DriveEmbeddedFolderUrl);
        Uri[] children = [.. Enumerable.Range(1, 9).Select(index => new Uri(DriveArchiveDownload + index + "&export=download"))];
        string html = string.Concat(Enumerable.Range(1, 9).Select(index => DriveFolderEntry(index.ToString(), $"Archive {index}.zip")));
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri == embedded
            ? CollectionTextResponse(uri, html, "text/html")
            : DriveFolderArchiveResponse(uri, uri == children[^1] ? "a" : "b")));
        var dialogs = new RecordingPlaylistUrlDialogService();
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(CollectionMd5s[0], DriveFolderUrl)])
            .WaitAsync(TestContext.CancellationToken);

        Uri[] expected = [embedded, .. children.Take(8)];
        CollectionAssert.AreEqual(expected, gateway.Requests.Select(request => request.Uri).ToArray());
        Assert.IsEmpty(install.Applies);
    }

    /// <summary>手動の一覧と子は有効なMD5を持つ独立した本体だけが取得します。MD5なし・依存本体は後続ミラーがあれば取得し、なければ従来のブラウザー扱いになります。</summary>
    [TestMethod]
    [DataRow("match", true, false)]
    [DataRow("match", false, false)]
    [DataRow("no-md5", true, false)]
    [DataRow("dependency", true, false)]
    [DataRow("no-md5", false, true)]
    [DataRow("dependency", false, true)]
    public async Task DriveFolder_ManualMd5EligibilityKeepsExplicitMirror(string condition, bool withMirror, bool bulk)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var folder = new Uri(DriveFolderUrl);
        var embedded = new Uri(DriveEmbeddedFolderUrl);
        var child = new Uri(DriveArchiveDownload + "Child&export=download");
        var work = new Uri(DriveManbowWork);
        var mirror = new Uri(DriveExplicitMirror);
        var gateway = new RecordingPlaylistUrlDownloadGateway(files.RootDirectory);
        gateway.AddResponse(work, () => DriveFolderWorkResponse(work));
        gateway.AddResponse(embedded, () => CollectionTextResponse(embedded, DriveFolderEntry("Child", "work.zip"), "text/html"));
        gateway.AddResponse(child, () => DriveFolderArchiveResponse(child, "downloaded"));
        gateway.AddResponse(mirror, () => DriveFolderArchiveResponse(mirror, "mirror"));
        var dialogs = new RecordingPlaylistUrlDialogService();
        var browser = new List<Uri>();
        var handedOff = new List<string>();
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new() { AutoInstall = true, ScanBmsFilesOnStartup = true }, new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }),
            browserSink: browser.Add, dialogService: dialogs, installSink: paths => { handedOff.Add(File.ReadAllText(paths.Single())); return true; });

        var input = new PlaylistManualUrlTarget(withMirror ? work : folder, condition == "no-md5" ? null : CollectionMd5s[0],
            PlaylistPackageCandidateRole.Body, condition == "dependency");
        if (bulk)
        {
            await workspace.RunPlaylistUrlBatchAsync([input], isDiffUrl: false).WaitAsync(TestContext.CancellationToken);
            Assert.AreEqual(ManualSummary(1, 0, browser: 1), dialogs.Messages.Single().MessageBoxText);
        }
        else { await workspace.RunSinglePlaylistUrlAsync(input).WaitAsync(TestContext.CancellationToken); }

        List<Uri> expected = withMirror ? [work] : [];
        if (condition == "match") { expected.AddRange([embedded, child]); }
        else if (withMirror) { expected.Add(mirror); }
        CollectionAssert.AreEqual(expected, gateway.RequestedUris);
        CollectionAssert.AreEqual(condition == "match" ? new[] { "downloaded" } : withMirror ? new[] { "mirror" } : [], handedOff);
        Assert.IsEmpty(browser);
    }

    /// <summary>正常な検査が対象と別のMD5だけを返す子を、単体では元URL、一括では要ブラウザーとし、同じ不一致を持つ明示ミラーは取得失敗と数えます。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task DriveFolder_ManualMismatchKeepsOnlyExplicitMirrorFailure(bool bulk, bool withMirror)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var folder = new Uri(DriveFolderUrl);
        var embedded = new Uri(DriveEmbeddedFolderUrl);
        var child = new Uri(DriveArchiveDownload + "Different&export=download");
        var work = new Uri(DriveManbowWork);
        var mirror = new Uri(DriveExplicitMirror);
        var gateway = new RecordingPlaylistUrlDownloadGateway(files.RootDirectory);
        gateway.AddResponse(work, () => DriveFolderWorkResponse(work));
        gateway.AddResponse(embedded, () => CollectionTextResponse(embedded, DriveFolderEntry("Different", "different.zip"), "text/html"));
        gateway.AddResponse(child, () => DriveFolderArchiveResponse(child, "valid candidate for another MD5"));
        gateway.AddResponse(mirror, () => DriveFolderArchiveResponse(mirror, "valid explicit archive for another MD5"));
        var dialogs = new RecordingPlaylistUrlDialogService();
        var browser = new List<Uri>();
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new() { AutoInstall = true, ScanBmsFilesOnStartup = true }, new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }),
            browserSink: browser.Add, dialogService: dialogs, installSink: _ => throw new AssertFailedException("不一致の書庫を導入しました。"));

        // 既存fixtureの正常な検査結果には CollectionMd5s[0] の譜面が一つあります。
        var input = new PlaylistManualUrlTarget(withMirror ? work : folder, CollectionMd5s[1], PlaylistPackageCandidateRole.Body, false);
        if (bulk)
        {
            await workspace.RunPlaylistUrlBatchAsync([input], isDiffUrl: false).WaitAsync(TestContext.CancellationToken);
            Assert.AreEqual(ManualSummary(1, 0, browser: withMirror ? 0 : 1, failed: withMirror ? 1 : 0),
                dialogs.Messages.Single().MessageBoxText);
        }
        else
        {
            await workspace.RunSinglePlaylistUrlAsync(input).WaitAsync(TestContext.CancellationToken);
            Assert.IsEmpty(dialogs.Messages);
        }

        Uri[] expected = withMirror ? [work, embedded, child, mirror] : [embedded, child];
        CollectionAssert.AreEqual(expected, gateway.RequestedUris);
        CollectionAssert.AreEqual(bulk ? Array.Empty<string>() : [folder.AbsoluteUri], browser.Select(uri => uri.AbsoluteUri).ToArray());
        Assert.AreEqual(withMirror ? 2 : 1, gateway.OpenWriteCount);
        Assert.IsEmpty(Directory.EnumerateFiles(files.RootDirectory, "*.zip", SearchOption.AllDirectories));
    }

    /// <summary>未知の一覧や別ページへの転送を、通常の配布や確認フォームへ置き換えて探索しません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DriveFolder_UnknownOrRedirectedListingUsesOriginalAddress(bool redirects)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var folder = new Uri(DriveFolderUrl);
        var embedded = new Uri(DriveEmbeddedFolderUrl);
        Uri final = redirects ? new Uri(DriveManbowWork) : embedded;
        string html = """
            <meta name="bmstable" content="https://files.invalid/header.json">
            <form id="download-form" method="get" action="https://drive.usercontent.google.com/download?id=Other"></form>
            <table><tr><th>DownloadAddress</th><td><a href="https://files.invalid/mirror.zip">本体</a></td></tr></table>
            <a href="https://drive.google.com/file/d/NoTitle/view">work.zip</a>
            """;
        var gateway = new RecordingPlaylistUrlDownloadGateway(files.RootDirectory);
        gateway.AddResponse(embedded, () => CreateHttpResponse(embedded, Encoding.UTF8.GetBytes(html), "text/html", responseUri: final));
        var browser = new List<Uri>();
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new() { AutoInstall = true, ScanBmsFilesOnStartup = true }, new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }),
            browserSink: browser.Add, installSink: _ => throw new AssertFailedException("形式の異なる一覧を使いました。"));

        await workspace.RunSinglePlaylistUrlAsync(new PlaylistManualUrlTarget(folder, CollectionMd5s[0], PlaylistPackageCandidateRole.Body, false))
            .WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { embedded }, gateway.RequestedUris);
        CollectionAssert.AreEqual(new[] { folder.AbsoluteUri }, browser.Select(uri => uri.AbsoluteUri).ToArray());
        Assert.AreEqual(0, gateway.OpenWriteCount);
    }

    /// <summary>明示本体の一覧は不足音源を満たす先頭の子を採用し、パッケージ・追加素材・作品関連からの一覧は対象MD5を持つ次の子まで探索します。</summary>
    [TestMethod]
    [DataRow("body")]
    [DataRow("package")]
    [DataRow("additional")]
    [DataRow("related")]
    public async Task DriveFolder_DependencyChildrenKeepTheirParentRole(string origin)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        var difference = new Uri("https://files.invalid/diff.zip");
        var bmsSearch = new Uri("https://bmssearch.net/bmses/song");
        var relatedWork = new Uri(DriveManbowWork);
        var embedded = new Uri(DriveEmbeddedFolderUrl);
        var audio = new Uri(DriveArchiveDownload + "Audio&export=download");
        var matched = new Uri(DriveArchiveDownload + "Matched&export=download");
        ChartPackage diff = CreateCollectionAudioPackage(files.RootDirectory, "diff", md5, hasSound: false);
        ChartPackage other = CreateCollectionAudioPackage(files.RootDirectory, "other", CollectionMd5s[1], hasSound: true);
        ChartPackage actual = CreateCollectionAudioPackage(files.RootDirectory, "actual", md5, hasSound: true);
        var chart = new PlaylistCollectionArtifact([diff], new HashSet<ChartPackage>(), 100);
        var audioBody = new PlaylistCollectionArtifact([other], new HashSet<ChartPackage> { other }, 100);
        var matchedBody = new PlaylistCollectionArtifact([actual], new HashSet<ChartPackage> { actual }, 100);
        Assert.IsTrue(audioBody.MatchesBody(chart, md5));

        var lookup = new CollectionLookupHttp((uri, _) => Task.FromResult(uri.Host switch
        {
            "gingerrush.com" when origin == "package" => $$"""{"downloadURL":"{{DriveFolderUrl}}"}""",
            "api.bmssearch.net" when origin == "additional" => $$"""{"downloads":[{"type":"ADDITIONAL","url":"{{DriveFolderUrl}}"}]}""",
            _ => throw new AssertFailedException("不要な照会 " + uri)
        }));
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            DriveEmbeddedFolderUrl => CollectionTextResponse(uri, DriveFolderEntry("Audio", "first.zip") + DriveFolderEntry("Matched", "second.zip"), "text/html"),
            _ when uri == difference => DriveFolderArchiveResponse(uri, "diff"),
            _ when uri == bmsSearch => CollectionTextResponse(uri, BmsSearchRelatedWorkHtml([("DIFF", difference.AbsoluteUri)], [DriveManbowWork]), "text/html"),
            DriveManbowWork => DriveFolderWorkResponse(relatedWork),
            _ when uri == audio => DriveFolderArchiveResponse(uri, "audio"),
            _ when uri == matched => DriveFolderArchiveResponse(uri, "matched"),
            _ => throw new AssertFailedException("不要な配布要求 " + uri)
        }));
        var install = new CollectionInstall
        {
            Apply = (choices, keepUnresolved, _) => Task.FromResult(keepUnresolved
                ? CollectionInstallResult(owned: choices.Select(choice => choice.Md5).ToArray())
                : CollectionInstallResult()),
            Inspect = content => content switch
            {
                "diff" => chart,
                "audio" => audioBody,
                "matched" => matchedBody,
                _ => throw new AssertFailedException("不要な検査 " + content)
            }
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        bool explicitBody = origin == "body";
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs,
            () => origin switch
            {
                "package" => CollectionOptions(1, "Urls", "GingerRush"),
                "additional" => CollectionOptions(1, "Urls", "BmsSearch"),
                _ => CollectionOptions(1, "Urls")
            }, lookup);

        string diffSource = (origin == "related" ? bmsSearch : difference).AbsoluteUri;
        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5, explicitBody ? DriveFolderUrl : null, diffSource)])
            .WaitAsync(TestContext.CancellationToken);

        Uri[] expected = origin switch
        {
            "body" => [difference, embedded, audio],
            "related" => [bmsSearch, difference, relatedWork, embedded, audio, matched],
            _ => [difference, embedded, audio, matched]
        };
        CollectionAssert.AreEqual(expected, gateway.Requests.Select(request => request.Uri).ToArray());
        PlaylistCollectionInstallChoice chosen = install.Applies.Single(apply => apply.KeepUnresolved).Choices.Single();
        Assert.AreSame(explicitBody ? audioBody : matchedBody, chosen.Body);
        Assert.AreEqual(!explicitBody, chosen.BodyRequiresSelectedMd5);
    }

    /// <summary>手動の明示フォルダの一覧要求が失敗しても「失敗」にせず、一括では要ブラウザー、単体では元URLを開きます。要求は一覧の1件だけです。</summary>
    [TestMethod]
    [DataRow("forbidden", true)]
    [DataRow("not-found", true)]
    [DataRow("server-error", true)]
    [DataRow("body-failure", true)]
    [DataRow("forbidden", false)]
    [DataRow("body-failure", false)]
    public async Task DriveFolder_ManualListingFailureFallsBackToBrowser(string failure, bool bulk)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var folder = new Uri(DriveFolderUrl);
        var embedded = new Uri(DriveEmbeddedFolderUrl);
        var gateway = new RecordingPlaylistUrlDownloadGateway(files.RootDirectory);
        gateway.AddResponse(embedded, () => DriveFolderListingFailure(failure, embedded));
        var dialogs = new RecordingPlaylistUrlDialogService();
        var browser = new List<Uri>();
        PlaylistWorkspaceViewModel workspace = CreateGuessedManualWorkspace(gateway, dialogs, browser);
        var input = new PlaylistManualUrlTarget(folder, CollectionMd5s[0], PlaylistPackageCandidateRole.Body, false);

        await (bulk ? workspace.RunPlaylistUrlBatchAsync([input], isDiffUrl: false) : workspace.RunSinglePlaylistUrlAsync(input))
            .WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { embedded }, gateway.RequestedUris);
        if (bulk) { Assert.AreEqual(ManualSummary(1, 0, browser: 1), dialogs.Messages.Single().MessageBoxText); }
        CollectionAssert.AreEqual(bulk ? Array.Empty<string>() : [folder.AbsoluteUri], browser.Select(uri => uri.AbsoluteUri).ToArray());
    }

    /// <summary>自動収集で一覧要求が500または本文の受信失敗でも、未取得理由は候補なしです。</summary>
    [TestMethod]
    [DataRow("server-error")]
    [DataRow("body-failure")]
    public async Task DriveFolder_CollectionListingFailureLeavesNoCandidate(string failure)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(DriveFolderListingFailure(failure, uri)));
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(CollectionMd5s[0], DriveFolderUrl)])
            .WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { DriveEmbeddedFolderUrl }, gateway.Requests.Select(request => request.Uri.AbsoluteUri).ToArray());
        Assert.AreEqual(CollectionSummary(1, 0, 0, 0, 1, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>自動収集で一覧要求が429なら、未取得理由は候補なしで、停止したホストとして表示します。</summary>
    [TestMethod]
    public async Task DriveFolder_CollectionListingOverloadStopsTheHostWithoutCountingTheTarget()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        using var handler = new CollectionHttpHandler((uri, _) => uri.AbsoluteUri == DriveEmbeddedFolderUrl
            ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests))
            : throw new AssertFailedException("送信すべきでない通信が開始されました " + uri));
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install, dialogs,
            () => CollectionOptions(1, "Urls"));

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(CollectionMd5s[0], DriveFolderUrl)])
            .WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { DriveEmbeddedFolderUrl }, handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
        Assert.AreEqual(CollectionSummary(1, 0, 0, 0, 1, 0, stoppedHost: "drive.google.com"), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>一覧が正常でも、載っている書庫の500とサイズ上限超過は明示の候補の失敗です。自動収集は通信失敗とサイズ上限、手動の一括は失敗とサイズ上限に数えます。</summary>
    [TestMethod]
    [DataRow("server-error", false)]
    [DataRow("declared-size", false)]
    [DataRow("server-error", true)]
    [DataRow("declared-size", true)]
    public async Task DriveFolder_ListedArchiveFailureCountsAsExplicit(string failure, bool manual)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var embedded = new Uri(DriveEmbeddedFolderUrl);
        var child = new Uri(DriveArchiveDownload + "Child&export=download");
        AppHttpResponse Child() => failure == "server-error" ? DriveFolderListingFailure(failure, child) : DriveFolderOversizedResponse(child);
        string listing = DriveFolderEntry("Child", "work.zip");
        if (manual)
        {
            var gateway = new RecordingPlaylistUrlDownloadGateway(files.RootDirectory);
            gateway.AddResponse(embedded, () => CollectionTextResponse(embedded, listing, "text/html"));
            gateway.AddResponse(child, Child);
            var dialogs = new RecordingPlaylistUrlDialogService();
            PlaylistWorkspaceViewModel workspace = CreateGuessedManualWorkspace(gateway, dialogs, []);

            await workspace.RunPlaylistUrlBatchAsync([new PlaylistManualUrlTarget(new Uri(DriveFolderUrl), CollectionMd5s[0], PlaylistPackageCandidateRole.Body, false)],
                isDiffUrl: false).WaitAsync(TestContext.CancellationToken);

            CollectionAssert.AreEqual(new[] { embedded, child }, gateway.RequestedUris);
            Assert.AreEqual(failure == "server-error" ? ManualSummary(1, 0, failed: 1) : ManualSummary(1, 0, blocked: 1), dialogs.Messages.Single().MessageBoxText);
        }
        else
        {
            var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri == embedded ? CollectionTextResponse(uri, listing, "text/html") : Child()));
            var install = new CollectionInstall();
            var dialogs = new RecordingPlaylistUrlDialogService();
            PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

            await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(CollectionMd5s[0], DriveFolderUrl)])
                .WaitAsync(TestContext.CancellationToken);

            CollectionAssert.AreEqual(new[] { embedded, child }, gateway.Requests.Select(request => request.Uri).ToArray());
            Assert.AreEqual(CollectionSummary(1, 0, 0, 0, 1, 0, reasons: failure == "server-error" ? (0, 0, 1, 0, 0) : (0, 1, 0, 0, 0)),
                dialogs.Messages.Single().MessageBoxText);
        }
    }

    private static AppHttpResponse DriveFolderListingFailure(string failure, Uri uri)
        => failure == "body-failure" ? CollectionResponse(uri, new ReadFailureStream(), uri, mediaType: "text/html") : GuessedFailureResponse(failure, uri);

    private static AppHttpResponse DriveFolderOversizedResponse(Uri uri)
    {
        var message = new HttpResponseMessage
        {
            RequestMessage = new HttpRequestMessage(HttpMethod.Get, uri),
            Content = new StreamContent(new NonSeekableMemoryStream([]))
        };
        message.Content.Headers.ContentLength = 5000;
        message.Content.Headers.ContentType = new("application/zip");
        message.Content.Headers.ContentDisposition = new("attachment") { FileName = "work.zip" };
        return new AppHttpResponse(uri, message, new NonSeekableMemoryStream([1]));
    }

    private static string DriveFolderEntry(string child, string title)
        => $"""<div class="flip-entry"><a href="https://drive.google.com/file/d/{child}/view"><span class="flip-entry-title">{title}</span></a></div>""";

    private static AppHttpResponse DriveFolderArchiveResponse(Uri uri, string body)
        => CreateHttpResponse(uri, Encoding.UTF8.GetBytes(body), "application/zip", "attachment; filename=work.zip");

    private static AppHttpResponse DriveFolderWorkResponse(Uri uri)
        => CollectionTextResponse(uri, $"""
            <table><tr><th>DownloadAddress</th><td><a href="{DriveFolderUrl.Replace("&", "&amp;")}">本体</a><br>
            <a href="{DriveExplicitMirror}">本体ミラー</a></td></tr></table>
            """, "text/html");

    private static object DriveFolderRow(string md5, string title)
        => new PlaylistDetailSourceRow(BMSTableEntry.CreateHydratedPlaylistEntry(
            playlistId: 1, md5Value: md5, sha256Value: null, levelValue: null, titleValue: title, artistValue: "Artist",
            folderValue: "", lr2BmsIdValue: "", urlValue: DriveFolderUrl, urlDiffValue: "", nameDiffValue: "", orgMd5Value: "",
            addDateValue: null, commentValue: "", memoValue: "", isRemovedValue: false), resolvedChart: null).CreateViewRow();
}
