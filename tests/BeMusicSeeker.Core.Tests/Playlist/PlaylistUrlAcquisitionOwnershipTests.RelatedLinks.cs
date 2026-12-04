using System.Text;
using System.Text.Json;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Components.PlaylistUrlOwnershipTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaylistUrlAcquisitionOwnershipTests
{
    /// <summary>自動収集では明示本体、同じ作品の関連配布ページ、追加素材の順で探索し、実MD5が一致した配布物を渡します。</summary>
    [TestMethod]
    [DataRow("normal")]
    [DataRow("related")]
    [DataRow("additional")]
    public async Task CollectionBmsSearchRelatedLinks_TriesTheThreePrioritiesUntilTheSelectedMd5Matches(string accepted)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        const string work = "https://bmssearch.net/bmses/song";
        const string output = "https://files.invalid/";
        const string manbow = "https://manbow.nothing.sh/event/event.cgi?action=More_def&num=8&event=1";
        string md5 = CollectionMd5s[0];
        PlaylistCollectionArtifact matched = CollectionArtifact("a", installable: true);
        PlaylistCollectionArtifact wrong = CollectionArtifact("b", installable: true);
        string html = BmsSearchRelatedWorkHtml([("ADDITIONAL", output + "additional.zip"), ("CORE", output + "normal.zip")], [manbow]);
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri.AbsolutePath switch
        {
            "/bmses/song" => CollectionTextResponse(uri, html, "text/html"),
            "/event/event.cgi" => CollectionTextResponse(uri,
                $"<table><tr><th>DownloadAddress</th><td><a href='{output}other-diff.zip'>差分</a><br>"
                + $"<a href='{output}related.zip'>本体</a></td></tr></table>", "text/html"),
            _ => CollectionResponse(uri, uri.AbsolutePath)
        }));
        var install = new CollectionInstall { Inspect = path => path == $"/{accepted}.zip" ? matched : wrong };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5, body: work)]).WaitAsync(TestContext.CancellationToken);

        string[] expected = accepted switch
        {
            "normal" => [work, output + "normal.zip"],
            "related" => [work, output + "normal.zip", manbow, output + "related.zip"],
            _ => [work, output + "normal.zip", manbow, output + "related.zip", output + "additional.zip"]
        };
        CollectionAssert.AreEqual(expected, gateway.Requests.Select(request => request.Uri.AbsoluteUri).ToArray());
        PlaylistCollectionInstallChoice choice = install.Applies.Single().Choices.Single();
        Assert.AreSame(matched, choice.Chart);
        Assert.AreEqual(md5, choice.Md5);
        Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>差分ページで観測した関連候補は、通常本体の次に厳格に照合します。一般作者ページの「本体」リンクを経由しても、対象MD5を導入できない混成配布を採用しません。</summary>
    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, false)]
    [DataRow(true, true)]
    public async Task CollectionBmsSearchRelatedLinks_RequiresAnInstallableWorkInTheBodySearch(bool relatedMatches, bool fromAuthorPage)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        const string work = "https://bmssearch.net/bmses/song";
        const string author = "https://author.invalid/distribution";
        const string output = "https://files.invalid/";
        string md5 = CollectionMd5s[0];
        ChartPackage difference = CreateCollectionAudioPackage(files.RootDirectory, "diff", md5, hasSound: false);
        ChartPackage unrelated = CreateCollectionAudioPackage(files.RootDirectory, "unrelated", CollectionMd5s[1], hasSound: true);
        ChartPackage actual = CreateCollectionAudioPackage(files.RootDirectory, "actual", md5, hasSound: true);
        var chart = new PlaylistCollectionArtifact([difference], new HashSet<ChartPackage>(), 100);
        var mixed = new PlaylistCollectionArtifact([difference, unrelated], new HashSet<ChartPackage> { unrelated }, 100);
        var matched = new PlaylistCollectionArtifact([actual], new HashSet<ChartPackage> { actual }, 100);
        Assert.IsTrue(mixed.MatchesBody(chart, md5), "通常本体の照合なら採用される混成配布を使います。");
        string[] relatedLinks = fromAuthorPage ? [author] : [output + "mixed.zip", output + "related.zip"];
        string html = BmsSearchRelatedWorkHtml([("ADDITIONAL", output + "extra.zip"), ("DIFF", output + "diff.zip"),
            ("CORE", output + "normal.zip")], relatedLinks);
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            work => CollectionTextResponse(uri, html, "text/html"),
            author => CollectionTextResponse(uri, $"""
                <p><a href="{output}mixed.zip">本体</a></p>
                <p><a href="{output}related.zip">本体</a></p>
                """, "text/html"),
            _ => CollectionResponse(uri, uri.AbsolutePath)
        }));
        var install = new CollectionInstall
        {
            Inspect = path => path switch
            {
                "/normal.zip" or "/diff.zip" => chart,
                "/mixed.zip" => mixed,
                "/related.zip" => relatedMatches ? matched : mixed,
                "/extra.zip" => matched,
                _ => throw new AssertFailedException("不要な検査 " + path)
            },
            Apply = (choices, _, _) => Task.FromResult(CollectionInstallResult(
                owned: choices.Where(choice => choice.Body != null).Select(choice => choice.Md5).ToArray()))
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5, diff: work)]).WaitAsync(TestContext.CancellationToken);

        string[] expected = [work, output + "diff.zip", output + "normal.zip", .. (fromAuthorPage ? new[] { author } : Array.Empty<string>()),
            output + "mixed.zip", output + "related.zip",
            .. (relatedMatches ? Array.Empty<string>() : new[] { output + "extra.zip" })];
        CollectionAssert.AreEqual(expected, gateway.Requests.Select(request => request.Uri.AbsoluteUri).ToArray());
        AssertCollectionBodyChoice(install, md5, chart, matched, requireSelectedMd5: true);
        Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>有効MD5のある非依存手動取込みだけが関連リンクを照合し、不成立は単体の元URLまたは一括の要ブラウザーに戻ります。</summary>
    [TestMethod]
    [DataRow("match", false)]
    [DataRow("match", true)]
    [DataRow("mismatch", false)]
    [DataRow("mismatch", true)]
    [DataRow("missing-md5", false)]
    [DataRow("dependency", true)]
    [DataRow("invalid-md5", true)]
    [DataRow("explicit-mismatch", true)]
    public async Task ManualBmsSearchRelatedLinks_PreservesSelectionAndBrowserResults(string condition, bool bulk)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var original = new Uri("https://origin.invalid/entry#original");
        var requested = new Uri("https://origin.invalid/entry");
        var final = new Uri("https://bmssearch.net/bmses/song");
        var related = new Uri("https://files.invalid/related.zip");
        var explicitBody = new Uri("https://files.invalid/normal.zip");
        bool normalFails = condition == "explicit-mismatch";
        bool matched = condition == "match";
        string html = BmsSearchRelatedWorkHtml(normalFails ? [("CORE", explicitBody.AbsoluteUri)] : [], [related.AbsoluteUri]);
        var gateway = new RecordingPlaylistUrlDownloadGateway(files.RootDirectory);
        gateway.AddResponse(requested, () => CreateHttpResponse(requested, Encoding.UTF8.GetBytes(html), "text/html", responseUri: final));
        gateway.AddResponse(related, () => CreateHttpResponse(related, [7, 8], "application/zip"));
        gateway.AddResponse(explicitBody, () => CreateHttpResponse(explicitBody, [5], "application/zip"));
        var adopted = new List<byte[]>();
        var browser = new List<Uri>();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new PlaylistUrlAcquisitionOptionsSnapshot { AutoInstall = true, ScanBmsFilesOnStartup = true },
            acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), browserSink: browser.Add, dialogService: dialogs,
            installSink: paths => { adopted.AddRange(paths.Select(File.ReadAllBytes)); return true; });
        string? md5 = condition switch
        {
            "missing-md5" => null,
            "invalid-md5" => "invalid",
            "match" or "dependency" => CollectionMd5s[0],
            _ => CollectionMd5s[1]
        };
        var input = new PlaylistManualUrlTarget(original, md5, PlaylistPackageCandidateRole.Body, IsDependency: condition == "dependency");

        Task operation = bulk ? workspace.RunPlaylistUrlBatchAsync([input], isDiffUrl: false) : workspace.RunSinglePlaylistUrlAsync(input);
        await operation.WaitAsync(TestContext.CancellationToken);

        Uri[] expected = condition switch
        {
            "match" or "mismatch" => [requested, related],
            "explicit-mismatch" => [requested, explicitBody, related],
            _ => [requested]
        };
        CollectionAssert.AreEqual(expected, gateway.RequestedUris.ToArray());
        if (matched) { CollectionAssert.AreEqual(new byte[] { 7, 8 }, adopted.Single()); }
        else { Assert.IsEmpty(adopted); }
        CollectionAssert.AreEqual(!matched && !bulk ? new[] { original.AbsoluteUri } : Array.Empty<string>(), browser.Select(uri => uri.AbsoluteUri).ToArray());
        if (bulk)
        {
            Assert.AreEqual(ManualSummary(1, matched ? 1 : 0, browser: matched || normalFails ? 0 : 1, failed: normalFails ? 1 : 0),
                dialogs.Messages.Single().MessageBoxText);
        }
    }

    /// <summary>BMS SEARCHの作品ページの関連リンクが500で、`downloads`に一致がなくても、一括では要ブラウザー、単体では元URLを開きます。失敗には数えません。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ManualBmsSearchRelatedLinks_FailureOfARelatedLinkOnlyFallsBackToBrowser(bool bulk)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var original = new Uri("https://bmssearch.net/bmses/song#original");
        var work = new Uri("https://bmssearch.net/bmses/song");
        var related = new Uri("https://files.invalid/related.zip");
        var gateway = new RecordingPlaylistUrlDownloadGateway(files.RootDirectory);
        gateway.AddResponse(work, () => CollectionTextResponse(work, BmsSearchRelatedWorkHtml([], [related.AbsoluteUri]), "text/html"));
        gateway.AddResponse(related, () => GuessedFailureResponse("server-error", related));
        var dialogs = new RecordingPlaylistUrlDialogService();
        var browser = new List<Uri>();
        PlaylistWorkspaceViewModel workspace = CreateGuessedManualWorkspace(gateway, dialogs, browser);
        var input = new PlaylistManualUrlTarget(original, CollectionMd5s[1], PlaylistPackageCandidateRole.Body, false);

        await (bulk ? workspace.RunPlaylistUrlBatchAsync([input], isDiffUrl: false) : workspace.RunSinglePlaylistUrlAsync(input))
            .WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { work, related }, gateway.RequestedUris);
        if (bulk) { Assert.AreEqual(ManualSummary(1, 0, browser: 1), dialogs.Messages.Single().MessageBoxText); }
        CollectionAssert.AreEqual(bulk ? Array.Empty<string>() : [original.AbsoluteUri], browser.Select(uri => uri.AbsoluteUri).ToArray());
    }

    private static string BmsSearchRelatedWorkHtml((string Type, string Url)[] downloads, string[] relatedLinks)
    {
        string json = JsonSerializer.Serialize(new
        {
            props = new
            {
                bms = new
                {
                    id = "song",
                    downloads = downloads.Select(link => new { type = link.Type, url = link.Url }),
                    relatedLinks = relatedLinks.Select(url => new { url })
                }
            }
        });
        return $"<script type='application/json'>{json}</script>";
    }
}
