using System.Net;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Components;
using Ribbit.Net;

namespace BeMusicSeeker.Tests;

/// <summary>取得済みページから指定譜面の候補だけを抽出し、役割と相対参照を保つことを検証します。</summary>
[TestClass]
public sealed class PlaylistCollectionPageTests
{
    private const string FirstMd5 = "f8dcdfe070630bbb365323c662561a1a";
    private const string SecondMd5 = "1b183408863bfc8df81ae0c64e784c2b";

    /// <summary>テストの取消を受け取ります。</summary>
    public TestContext TestContext { get; set; } = null!;

    /// <summary>応答URIと本文を本番の収集と同じ入口へそのまま渡し、指定用途のページを返します。そのページが得られない場合は失敗させ、ページの欠落が空の候補として素通りしないようにします。</summary>
    private async Task<PlaylistCollectionPage> ParsePageAsync(Uri responseUri, string text, PlaylistCollectionDocumentKind kind)
    {
        PlaylistCollectionPages pages = await PlaylistManualUrlTestSupport.ParseCollectionPagesAsync(responseUri, text, TestContext.CancellationToken)
            ?? throw new AssertFailedException("応答の本文が解析されませんでした。");
        return pages.GetPage(kind) ?? throw new AssertFailedException($"{kind} 用のページが得られませんでした。");
    }

    /// <summary>各段の実応答URIを基準に表を解決し、同じ表データから二つのMD5に対応する行だけを別々に返します。</summary>
    [TestMethod]
    public async Task AuthorTable_ResolvesEachResponseBaseAndIndexesRowsByMd5()
    {
        PlaylistCollectionPage author = await ParsePageAsync(new Uri("https://author.example/pages/index"),
            """
            <html><head><meta name="bmstable" content="../tables/header?group=a&amp;mode=b"></head>
            <body><a href="https://author.example/unknown.zip">Unrelated</a></body></html>
            """, PlaylistCollectionDocumentKind.Download);
        AssertLinks(author, FirstMd5, PlaylistPackageCandidateRole.Diff,
            ("https://author.example/tables/header?group=a&mode=b", PlaylistPackageCandidateRole.Diff, PlaylistCollectionDocumentKind.TableHeader));

        PlaylistCollectionPage header = await ParsePageAsync(new Uri("https://static.example/group/header"),
            """{"data_url":"../v1/charts","data":"https://static.example/unrelated"}""", PlaylistCollectionDocumentKind.TableHeader);
        AssertLinks(header, FirstMd5, PlaylistPackageCandidateRole.Diff,
            ("https://static.example/v1/charts", PlaylistPackageCandidateRole.Diff, PlaylistCollectionDocumentKind.TableData));

        PlaylistCollectionPage data = await ParsePageAsync(new Uri("https://records.example/active/list"), $$"""
            [
              {"md5":"{{FirstMd5.ToUpperInvariant()}}","url":"../archive/body","url_diff":"patches/first.bms"},
              {"md5":"{{SecondMd5}}","url":"//mirror.example/second","url_diff":"file:///C:/second.bms"},
              {"md5":"{{FirstMd5}}","url":"https://other.example/first"},
              {"md5":"invalid","url":"https://other.example/invalid"},
              {"sha256":"{{SecondMd5}}","url":"https://other.example/unrelated"}
            ]
            """, PlaylistCollectionDocumentKind.TableData);
        AssertLinks(data, FirstMd5, PlaylistPackageCandidateRole.Package,
            ("https://records.example/archive/body", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
            ("https://records.example/active/patches/first.bms", PlaylistPackageCandidateRole.Diff, PlaylistCollectionDocumentKind.Download),
            ("https://other.example/first", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download));
        AssertLinks(data, SecondMd5.ToUpperInvariant(), PlaylistPackageCandidateRole.Diff,
            ("https://mirror.example/second", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download));
        AssertLinks(data, new string('0', 32), PlaylistPackageCandidateRole.Package);
    }

    /// <summary>一般HTMLの実アンカーだけをbaseから解決し、無関係なmetaを明示配布として扱いません。</summary>
    [TestMethod]
    public async Task GeneralHtml_ResolvesAnchorsAgainstBaseAndIgnoresUnrelatedMeta()
    {
        PlaylistCollectionPage page = await ParsePageAsync(new Uri("https://unknown.example/final/"),
            """<html><head><base href="../files/"><meta name="other" content="/header.json"></head><body><a href="archive.zip#part">download</a></body></html>""",
            PlaylistCollectionDocumentKind.Download);

        AssertLinks(page, FirstMd5, PlaylistPackageCandidateRole.Package);
        CollectionAssert.AreEqual(new[] { "https://unknown.example/files/archive.zip" }, GeneralUrls(page));
    }

    /// <summary>静的DOMにないリンクと非配布先を除き、実キャプチャと一般配布物だけを残します。</summary>
    [TestMethod]
    public async Task GeneralHtml_IgnoresFalseDomAndNonDistributionUrls()
    {
        PlaylistCollectionPage page = await ParsePageAsync(new Uri("https://author.invalid/final/index.html"),
            """
            <!doctype html><base href="https://files.invalid/music/">
            <script type="application/json">{"hint":"<a href='fake1.zip'>Download</a>"}</script>
            <!-- <a href="fake2.zip">Download</a> -->
            <textarea><a href="fake3.zip">Download</a></textarea>
            <template><a href="fake4.zip">Download</a></template>
            <noscript><a href="fake5.zip">Download</a></noscript>
            <svg><a href="fake6.zip">Download</a></svg>
            <form method="post" action="fake7.zip"><button>Download</button></form>
            <a data-href="fake8.zip">Download</a>
            <a href="#fragment">Download</a>
            <a href="https://author.invalid/final/index.html#self">Download</a>
            <a href="https://account@files.invalid/secret.zip">Download</a>
            <a href="https://twitter.com/download.zip">Download</a>
            <a href="https://www.youtube.com/download.zip">Download</a>
            <a href="https://docs.google.com/forms/d/survey/edit">Download</a>
            <a href="https://web.archive.org/web/*/https://files.invalid/archive.zip">Download</a>
            <a href="https://web.archive.org/screenshot/https://files.invalid/archive.zip">Download</a>
            <a href="https://www.mediafire.com/file_repair.php?download=id">Download</a>
            <a href="https://www.mediafire.com/diagnosis/abc.zip">Download</a>
            <a href="https://www.mediafire.com/file/aaaa/media.zip/file?utm_source=mfftr">Download</a>
            <a href="https://ux.getuploader.com/bms/report/12">Download</a>
            <a href="/preview.zip">Download</a><a href="/login.php">Download</a><a href="/share.php">Download</a>
            <a href="/beatoraja.zip">Download</a>
            <a href="/a.zip">Sample</a><a href="/b.zip">広告</a>
            <p><a href="https://form-mailer.jp/fms/form.zip">配布</a></p>
            <p><a href="https://www.form-mailer.jp/fms/form-www.zip">配布</a></p>
            <p><a href="https://web.archive.org/web/20250304050607/https://files.invalid/capture.zip">配布</a></p>
            <p><a href="real.zip">配布</a></p>
            """, PlaylistCollectionDocumentKind.Download);

        CollectionAssert.AreEqual(new[]
        {
            "https://web.archive.org/web/20250304050607/https://files.invalid/capture.zip",
            "https://files.invalid/music/real.zip"
        }, GeneralUrls(page));
    }

    /// <summary>リンクの前後・表の項目名・見出しが試聴等を示せば、配布の文言と書庫名があっても除きます。隣の配布リンクは残します。</summary>
    [TestMethod]
    public async Task GeneralHtml_ExcludesOnlyLinksWhoseOwnDescriptionIndicatesNonDistribution()
    {
        PlaylistCollectionPage page = await ParsePageAsync(new Uri("https://author.invalid/site"),
            """
            <p>試聴 <a href="/first.zip">Download</a></p>
            <p><a href="/second.zip">Download</a> <span>Preview</span></p>
            <p><a href="/keep.zip">Download</a> 広告 <a href="/third.zip">Download</a></p>
            <table><tr><th>Sample</th><td><a href="/fourth.zip">Download</a></td></tr>
            <tr><th>配布</th><td><a href="/table.zip">Download</a></td></tr></table>
            <section><h3>バナー</h3><p><a href="/fifth.zip">Download</a></p></section>
            """, PlaylistCollectionDocumentKind.Download);

        CollectionAssert.AreEqual(new[] { "https://author.invalid/keep.zip", "https://author.invalid/table.zip" }, GeneralUrls(page));
    }

    /// <summary>明示的なクエリ操作・有効なフラグを候補から除き、無効なフラグやファイル名・署名・共有キーの同じ語を保ちます。</summary>
    [TestMethod]
    public void DistributionCandidate_DistinguishesQueryOperationsFromFileIdentifiers()
    {
        var page = new Uri("https://author.invalid/site");
        foreach (string query in new[] { "type=preview", "Action=LOGin", "mode=share", "id=work&%70review=1", "login", "share=true" })
        {
            Assert.IsFalse(PlaylistUrlAcquisitionWorkflow.TryNormalizeDistributionCandidate(page, new Uri(page, "/download.php?" + query), out _), query);
        }
        var download = new Uri(page, "/download.php?type=file&name=preview.zip&signature=share&id=login&preview=0");
        Assert.IsTrue(PlaylistUrlAcquisitionWorkflow.TryNormalizeDistributionCandidate(page, download, out Uri actual));
        Assert.AreEqual(download, actual);
        var drive = new Uri("https://drive.google.com/file/d/work/view?usp=sharing&resourcekey=preview");
        Assert.IsTrue(PlaylistUrlAcquisitionWorkflow.TryNormalizeDistributionCandidate(page, drive, out actual));
        Assert.AreEqual("https://drive.usercontent.google.com/download?id=work&export=download&resourcekey=preview", actual.AbsoluteUri);
    }

    /// <summary>共有ファイルの識別子があるDropbox・OneDriveだけを共有根拠で採用し、通常の配布文言やURLによる採用と区別します。</summary>
    [TestMethod]
    public async Task GeneralHtml_RequiresFileIdentifiersForDropboxAndOneDriveEvidence()
    {
        PlaylistCollectionPage page = await ParsePageAsync(new Uri("https://author.invalid/works"),
            """
            <p><a href="https://onedrive.live.com/download?resid=">Mirror</a></p>
            <p><a href="https://1drv.ms/u/">Mirror</a></p>
            <p><a href="https://www.dropbox.com/s/">Mirror</a></p>
            <p><a href="https://www.dropbox.com/scl/fi/">Mirror</a></p>
            <p><a href="https://www.dropbox.com/scl/fo/folder">Mirror</a></p>
            <p><a href="https://1drv.ms/u/c/owner/">Mirror</a></p>
            <p><a href="https://www.dropbox.com/s/work">Mirror</a></p>
            <p><a href="https://www.dropbox.com/scl/fi/work?rlkey=k">Mirror</a></p>
            <p><a href="https://1drv.ms/u/s!work?e=k">Mirror</a></p>
            <p><a href="https://1drv.ms/u/c/owner/work">Mirror</a></p>
            <p><a href="https://onedrive.live.com/download?resid=work">Mirror</a></p>
            <p><a href="https://1drv.ms/u/unknown">配布</a></p>
            """, PlaylistCollectionDocumentKind.Download);

        CollectionAssert.AreEqual(new[]
        {
            "https://onedrive.live.com/download?resid=work", "https://www.dropbox.com/s/work?dl=1",
            "https://www.dropbox.com/scl/fi/work?rlkey=k&dl=1", "https://1drv.ms/u/s!work?e=k&download=1",
            "https://1drv.ms/u/c/owner/work?download=1", "https://onedrive.live.com/download?resid=", "https://1drv.ms/u/unknown"
        }, GeneralUrls(page));
    }

    /// <summary>局所、ラベル、URLの曲名と配布根拠を加算し、同点の掲載順と重複の最も強い根拠を使って上位8件を選びます。</summary>
    [TestMethod]
    public async Task GeneralHtml_RanksUniqueUrlsForTheRawTitle()
    {
        PlaylistCollectionPage page = await ParsePageAsync(new Uri("https://author.invalid/site"),
            """
            <title>Skyline (Blue Mix)</title>
            <p><a href="/winner.zip#first">file</a></p>
            <section><h3>Skyline (Blue Mix)</h3><p><a href="/local.zip">download download</a></p></section>
            <p><a href="/tie.zip">Skyline (Blue Mix) 配布</a></p>
            <p><a href="/winner.zip#best">Skyline (Blue Mix) 配布</a></p>
            <p><a href="https://pixeldrain.com/u/Zyx987">download</a></p>
            <p><a href="https://pixeldrain.com/api/file/Zyx987#same">file</a></p>
            <p><a href="/Skyline-Blue-Mix.zip">file</a></p>
            <p><a href="https://bmssearch.net/bmses/known">download</a></p>
            <p><a href="/plain.zip">file</a></p>
            <p><a href="/plain2.zip">file</a></p>
            <p><a href="/below.zip">file</a></p>
            <section><p>Skyline (Blue Mix)</p></section>
            <section><a href="/navigation">next</a></section>
            <p><a href="/short">Skyline</a></p>
            """, PlaylistCollectionDocumentKind.Download);

        CollectionAssert.AreEqual(new[]
        {
            "https://author.invalid/local.zip", "https://author.invalid/tie.zip", "https://author.invalid/winner.zip",
            "https://pixeldrain.com/api/file/Zyx987", "https://author.invalid/Skyline-Blue-Mix.zip", "https://bmssearch.net/bmses/known",
            "https://author.invalid/plain.zip", "https://author.invalid/plain2.zip"
        }, GeneralUrls(page, "Skyline (Blue Mix) [Hyper]"));
    }

    /// <summary>曲名の短い断片と近隣の別ブロックを使わず、同じブロックの説明を役割と曲名の根拠にできます。</summary>
    [TestMethod]
    public async Task GeneralHtml_UsesOnlyLocalContextAndAppliesTheTitleNormalizerOnce()
    {
        PlaylistCollectionPage page = await ParsePageAsync(new Uri("https://author.invalid/site"),
            """
            <title>Skyline (Blue) Encore</title>
            <p><a href="/short">Skyline</a></p>
            <section><h3>Skyline (Blue) Encore</h3><p>紹介文</p></section>
            <section><p><a href="/another">次のページ</a></p></section>
            <p>Skyline (Blue) Encore 本体 <a href="/found">ファイル</a></p>
            """, PlaylistCollectionDocumentKind.Download);
        PlaylistGeneralDistributionLinks links = page.GeneralDistributionLinks
            ?? throw new AssertFailedException("一般ページの判定結果がありません。");

        CollectionAssert.AreEqual(new[]
        {
            new PlaylistCollectionPageLink(new Uri("https://author.invalid/found"), PlaylistPackageCandidateRole.Body,
                PlaylistCollectionDocumentKind.Download)
        }, links.GetLinks(PlaylistGeneralDistributionLinks.GetTitleKey("Skyline (Blue) Encore [Hyper]"), PlaylistPackageCandidateRole.Body, _ => true, CancellationToken.None).ToArray());
    }

    /// <summary>同じ表の説明を複数リンクに使い、セルの先頭とアンカー直前・直後の短文だけを根拠にします。</summary>
    [TestMethod]
    public async Task GeneralHtml_UsesShortSharedTableAndAdjacentInlineEvidence()
    {
        const string near = "Near Work 本体";
        string prefix = new('x', 256 - near.Length - 1);
        string distant = new('x', 1024);
        PlaylistCollectionPage page = await ParsePageAsync(new Uri("https://author.invalid/site"),
            $"""
            <table><tr><th><span>{prefix} </span><span>{near}</span><span> Tail</span> {distant} Far Work 差分</th><td>
            <a href="/table-a">file</a> <p><a href="/table-b">file</a></p></td></tr>
            <tr><th>Far Work 差分</th><td><table><caption><a href="/caption">file</a></caption>
            <tr><td><p><a href="/inner-cell">file</a></p></td></tr></table></td></tr></table>
            <p>Far Work 差分 {distant} <span>Near Work 本体</span><a href="/before">file</a></p>
            <p><a href="/after">file</a><span>Near Work 本体</span> {distant} Far Work 差分</p>
            """, PlaylistCollectionDocumentKind.Download);

        PlaylistGeneralDistributionLinks links = page.GeneralDistributionLinks
            ?? throw new AssertFailedException("一般ページの判定結果がありません。");
        PlaylistCollectionPageLink[] expected = new[] { "/table-a", "/table-b", "/before", "/after" }.Select(path =>
            new PlaylistCollectionPageLink(new Uri(new Uri("https://author.invalid/"), path), PlaylistPackageCandidateRole.Body,
                PlaylistCollectionDocumentKind.Download)).ToArray();
        CollectionAssert.AreEqual(expected,
            links.GetLinks(PlaylistGeneralDistributionLinks.GetTitleKey("Near Work"), PlaylistPackageCandidateRole.Body, _ => true, CancellationToken.None).ToArray());
        Assert.IsEmpty(links.GetLinks(PlaylistGeneralDistributionLinks.GetTitleKey("Far Work"), PlaylistPackageCandidateRole.Body, _ => true, CancellationToken.None));
        Assert.IsEmpty(links.GetLinks(PlaylistGeneralDistributionLinks.GetTitleKey("Tail"), PlaylistPackageCandidateRole.Body, _ => true, CancellationToken.None));
    }

    /// <summary>アンカーの文言は先頭256 UTF-16コード単位だけを曲名・役割・非配布の判定に使い、256をまたぐ・越える曲名、後ろの役割の語、後ろの試聴の語は効きません。</summary>
    [TestMethod]
    public async Task GeneralHtml_UsesOnlyTheFirst256CodeUnitsOfTheAnchorLabel()
    {
        string long300 = new('x', 300);
        string near250 = new('x', 250);
        PlaylistCollectionPage page = await ParsePageAsync(new Uri("https://author.invalid/site"),
            $"""
            <p><a href="/late-role.zip">{long300} 差分</a></p>
            <p><a href="/late-label.zip">{long300} Preview</a></p>
            <p><a href="/beyond.zip">{long300} Beyond Work</a></p>
            <p><a href="/straddle.zip">{near250} Straddle Work</a></p>
            <p><a href="/inside.zip">Inside Work {long300}</a></p>
            """, PlaylistCollectionDocumentKind.Download);
        PlaylistGeneralDistributionLinks links = page.GeneralDistributionLinks
            ?? throw new AssertFailedException("一般ページの判定結果がありません。");
        IReadOnlyList<PlaylistCollectionPageLink> Find(string title)
            => links.GetLinks(PlaylistGeneralDistributionLinks.GetTitleKey(title), PlaylistPackageCandidateRole.Body, _ => true, CancellationToken.None);

        // 後ろの試聴の語は候補から除かず、後ろの役割の語は役割に効かない。
        PlaylistCollectionPageLink[] unboosted = [.. Find("Unrelated Title")];
        CollectionAssert.AreEqual(
            new[] { "late-role", "late-label", "beyond", "straddle", "inside" }.Select(name => $"https://author.invalid/{name}.zip").ToArray(),
            unboosted.Select(link => link.Uri.AbsoluteUri).ToArray());
        Assert.AreEqual(PlaylistPackageCandidateRole.Package, unboosted[0].Role);

        // 内側の曲名だけが加点され、またぐ・越える曲名は加点されないため最初の候補は掲載順のままになる。
        Assert.AreEqual("https://author.invalid/inside.zip", Find("Inside Work")[0].Uri.AbsoluteUri);
        Assert.AreEqual("https://author.invalid/late-role.zip", Find("Straddle Work")[0].Uri.AbsoluteUri);
        Assert.AreEqual("https://author.invalid/late-role.zip", Find("Beyond Work")[0].Uri.AbsoluteUri);
    }

    /// <summary>比較キーが3文字以下の曲名は、文言・局所の説明・URLのどこでも、畳んだ文字列の空白か端で囲まれた位置だけ一致し、4文字以上は部分一致です。</summary>
    [TestMethod]
    public async Task GeneralHtml_MatchesShortTitlesOnlyAtWordBoundaries()
    {
        PlaylistCollectionPage page = await ParsePageAsync(new Uri("https://author.invalid/site"),
            """
            <p><a href="/p1.zip">Air</a></p>
            <p><a href="/p2.zip">Rain</a></p>
            <p>Air <a href="/p3.zip">file</a></p>
            <p><a href="/xaix.zip">file</a></p>
            <p><a href="/p4.zip">Ai</a></p>
            <p><a href="/p5.zip">New Ai Song</a></p>
            <p>Ai <a href="/p6.zip">file</a></p>
            <p><a href="/ai/p7.zip">file</a></p>
            """, PlaylistCollectionDocumentKind.Download);
        CollectionAssert.AreEqual(
            new[] { "p6.zip", "p4.zip", "p5.zip", "ai/p7.zip", "p1.zip", "p2.zip", "p3.zip", "xaix.zip" }.Select(name => "https://author.invalid/" + name).ToArray(),
            GeneralUrls(page, "Ai"));

        PlaylistCollectionPage embedded = await ParsePageAsync(new Uri("https://author.invalid/site"),
            """
            <p><a href="/q1.zip">xabcx</a></p>
            <p><a href="/q2.zip">abc</a></p>
            <p><a href="/q3.zip">xabcdx</a></p>
            """, PlaylistCollectionDocumentKind.Download);
        CollectionAssert.AreEqual(new[] { "q2", "q1", "q3" }.Select(name => $"https://author.invalid/{name}.zip").ToArray(), GeneralUrls(embedded, "abc"));
        CollectionAssert.AreEqual(new[] { "q3", "q1", "q2" }.Select(name => $"https://author.invalid/{name}.zip").ToArray(), GeneralUrls(embedded, "abcd"));
    }

    /// <summary>既知作品ページと共有サービスの空・異常HTMLから一般アンカーや表に進みません。</summary>
    [TestMethod]
    [DataRow("https://drive.usercontent.google.com/download?id=work")]
    [DataRow("https://www.mediafire.com/file/id/work.zip/file")]
    [DataRow("https://manbow.nothing.sh/event/event.cgi?action=More_def&num=1")]
    [DataRow("https://venue.bmssearch.net/event/15")]
    [DataRow("https://bmssearch.net/bmses/current")]
    [DataRow("https://www.dropbox.com/scl/fi/key/work.zip")]
    [DataRow("https://onedrive.live.com/login")]
    [DataRow("https://pixeldrain.com/api/file/Abc123")]
    public async Task GeneralHtml_IsUnavailableOnSpecializedPages(string pageUri)
    {
        PlaylistCollectionPage page = await ParsePageAsync(new Uri(pageUri),
            """<meta name="bmstable" content="/fake.json"><script type="application/json">{invalid}</script><a href="/work-download">Download</a>""",
            PlaylistCollectionDocumentKind.Download);

        AssertLinks(page, FirstMd5, PlaylistPackageCandidateRole.Body);
        Assert.IsNull(page.GeneralDistributionLinks);
    }

    private static string[] GeneralUrls(PlaylistCollectionPage page, string? rawTitle = null)
        => page.GeneralDistributionLinks?.GetLinks(PlaylistGeneralDistributionLinks.GetTitleKey(rawTitle), PlaylistPackageCandidateRole.Body, _ => true, CancellationToken.None)
            .Select(link => link.Uri.AbsoluteUri).ToArray() ?? [];

    /// <summary>venueでURLに一致する作品のCORE複数と同作品マニフェストだけを取得し、別作品・追加素材・イベント・無関係な難度表を除外します。</summary>
    [TestMethod]
    public async Task Venue_CollectsOnlySameWorkCoreAndManifest()
    {
        var uri = new Uri("https://venue.bmssearch.net/entry/17/");
        const string html = """
            <html><head><meta name="bmstable" content="/unrelated-header.json"></head><body>
              <a href="bndlr://manifest/bms?url=https%3A%2F%2Fvenue.bmssearch.net%2Fentry%2F18%2Fmanifest">Other manifest</a>
              <a href="bndlr://manifest/bms?url=https%3A%2F%2Fforeign.example%2Fentry%2F17%2Fmanifest">Other host</a>
              <a href="https://venue.bmssearch.net/entry/17/manifest">Unmarked manifest</a>
              <a href="bndlr://manifest/bms?url=https%3A%2F%2Fvenue.bmssearch.net%2Fentry%2F17%2Fmanifest">Work manifest</a>
              <script type="application/json">
                {"bms":{"number":17,"exhibition":{"alias":"entry"},"downloadLinks":[
                  {"type":"CORE","downloadURL":"download?token=AbC"},
                  {"type":"CORE","downloadURL":"Download?token=AbC"},
                  {"type":"CORE","downloadURL":"https://author.example/first.7z"},
                  {"type":"CORE","downloadURL":"https://drive.google.com/drive/folders/folder?id=folder"},
                  {"type":"CORE","downloadURL":"ftp://author.example/ignored.zip"},
                  {"type":"CORE","downloadURL":"https://www.pixeldrain.com/u/aBc-D123/"},
                  {"type":"BGA","downloadURL":"https://author.example/bga.zip"}]},
                 "another":{"number":18,"exhibition":{"alias":"entry"},"downloadLinks":[
                  {"type":"CORE","downloadURL":"https://author.example/another.zip"}]},
                 "packages":[{"type":"CORE","downloadURL":"https://author.example/event.zip"}]}
              </script>
            </body></html>
            """;

        PlaylistCollectionPage page = await ParsePageAsync(uri, html, PlaylistCollectionDocumentKind.Download);
        Assert.AreEqual(new Uri("https://venue.bmssearch.net/entry/17/download?token=AbC"), await PlaylistManualUrlTestSupport.FirstBodyLinkAsync(uri, html, TestContext.CancellationToken));
        AssertLinks(page, FirstMd5, PlaylistPackageCandidateRole.Diff,
            ("https://venue.bmssearch.net/entry/17/download?token=AbC", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
            ("https://venue.bmssearch.net/entry/17/Download?token=AbC", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
            ("https://author.example/first.7z", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
            ("https://drive.google.com/embeddedfolderview?id=folder", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
            ("https://pixeldrain.com/api/file/aBc-D123", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
            ("https://venue.bmssearch.net/entry/17/manifest", PlaylistPackageCandidateRole.Diff, PlaylistCollectionDocumentKind.VenueManifest));
        AssertLinks(page, FirstMd5, PlaylistPackageCandidateRole.Package,
            ("https://venue.bmssearch.net/entry/17/download?token=AbC", PlaylistPackageCandidateRole.Package, PlaylistCollectionDocumentKind.Download),
            ("https://venue.bmssearch.net/entry/17/Download?token=AbC", PlaylistPackageCandidateRole.Package, PlaylistCollectionDocumentKind.Download),
            ("https://author.example/first.7z", PlaylistPackageCandidateRole.Package, PlaylistCollectionDocumentKind.Download),
            ("https://drive.google.com/embeddedfolderview?id=folder", PlaylistPackageCandidateRole.Package, PlaylistCollectionDocumentKind.Download),
            ("https://pixeldrain.com/api/file/aBc-D123", PlaylistPackageCandidateRole.Package, PlaylistCollectionDocumentKind.Download),
            ("https://venue.bmssearch.net/entry/17/manifest", PlaylistPackageCandidateRole.Package, PlaylistCollectionDocumentKind.VenueManifest));
    }

    /// <summary>venueマニフェストのv1ではcoreとdiffだけを読み、相対ダウンロード参照と役割を正しく解決します。</summary>
    [TestMethod]
    [DataRow(1, false)]
    [DataRow(1, true)]
    [DataRow(2, false)]
    public async Task VenueManifest_RequiresVersionOneAndKnownResourceTypes(int version, bool packageOrigin)
    {
        PlaylistCollectionPages? pages = await PlaylistManualUrlTestSupport.ParseCollectionPagesAsync(new Uri("https://venue.bmssearch.net/entry/17/manifest"), $$"""
            {"version":{{version}},"resources":[
              {"type":"body","url":"https://author.example/not-a-role.zip"},
              {"type":"CORE","url":"https://author.example/wrong-case.zip"},
              {"type":"bga","url":"https://author.example/extra.zip"},
              {"type":"core","url":"/mirror/core.7z"},
              {"type":"diff","url":"../diffs/patch.bms"},
              {"type":"diff","url":"ftp://author.example/patch.bms"}
            ]}
            """, TestContext.CancellationToken);
        PlaylistCollectionPage? page = pages?.GetPage(PlaylistCollectionDocumentKind.VenueManifest);

        if (version == 1)
        {
            Assert.IsNotNull(page, "版1のマニフェストを読めませんでした。");
            PlaylistPackageCandidateRole inheritedRole = packageOrigin ? PlaylistPackageCandidateRole.Package : PlaylistPackageCandidateRole.Body;
            PlaylistPackageCandidateRole core = packageOrigin ? PlaylistPackageCandidateRole.Package : PlaylistPackageCandidateRole.Body;
            PlaylistPackageCandidateRole diff = packageOrigin ? PlaylistPackageCandidateRole.Package : PlaylistPackageCandidateRole.Diff;
            AssertLinks(page, FirstMd5, inheritedRole,
                ("https://venue.bmssearch.net/mirror/core.7z", core, PlaylistCollectionDocumentKind.Download),
                ("https://venue.bmssearch.net/entry/diffs/patch.bms", diff, PlaylistCollectionDocumentKind.Download));
        }
        else
        {
            // 版2はマニフェストとして読まず、venueマニフェストのページを作らない。
            Assert.IsNull(page);
        }
    }

    /// <summary>BMS SEARCHの当該作品のミラーをすべて採用し、他作品だけに識別情報がある場合も任意リンクや難度表メタを候補に加えません。</summary>
    [TestMethod]
    [DataRow("wanted", true)]
    [DataRow("other", false)]
    public async Task BmsSearchPage_UsesMatchingWorkOrStopsAtIdentifiedWorks(string id, bool matches)
    {
        var uri = new Uri("https://bmssearch.net/bmses/wanted");
        string html = $$"""
            <html><head><meta name="bmstable" content="/unrelated-header.json"></head><body>
              <a href="https://mirror.example/a.zip">Structured archive repeated as anchor</a>
              <a href="https://foreign.example/unrelated.zip">Unrelated archive</a>
              <script type="application/json">
                {"minimal":{"id":"wanted","title":"作品"},"work":{"id":"{{id}}","downloads":[
                {"url":"https://author.example/charts"},{"url":"https://mirror.example/a.zip"},
                {"url":"https://pixeldrain.com/api/file/BcD23"},{"url":"https://drive.google.com/folderview?id=folder"}],
                "relatedLinks":[{"url":"https://foreign.example/related.7z"}] } }
              </script>
            </body></html>
            """;
        PlaylistCollectionPage page = await ParsePageAsync(uri, html, PlaylistCollectionDocumentKind.Download);
        if (matches)
        {
            AssertLinks(page, FirstMd5, PlaylistPackageCandidateRole.Diff,
                ("https://author.example/charts", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
                ("https://mirror.example/a.zip", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
                ("https://pixeldrain.com/api/file/BcD23", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
                ("https://drive.google.com/embeddedfolderview?id=folder", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download));
        }
        else
        {
            AssertLinks(page, FirstMd5, PlaylistPackageCandidateRole.Body);
            Assert.IsNull(await PlaylistManualUrlTestSupport.FirstBodyLinkAsync(uri, html, TestContext.CancellationToken));
        }
    }

    /// <summary>BMS SEARCHに当該作品または別作品の省略形だけがある場合、関連ZIPを配布候補に加えません。</summary>
    [TestMethod]
    [DataRow("wanted")]
    [DataRow("other")]
    public async Task BmsSearchPage_SummaryDoesNotPromoteRelatedArchive(string id)
    {
        var uri = new Uri("https://bmssearch.net/bmses/wanted");
        string html = $$"""
            <html><body><script type="application/json">
              {"id":"{{id}}","title":"作品","relatedLinks":[{"url":"https://foreign.example/related.zip"}]}
            </script><a href="https://foreign.example/related.zip">Related work</a></body></html>
            """;
        PlaylistCollectionPage page = await ParsePageAsync(uri, html, PlaylistCollectionDocumentKind.Download);

        AssertLinks(page, FirstMd5, PlaylistPackageCandidateRole.Body);
        Assert.IsEmpty(page.RelatedLinks);
        Assert.IsNull(await PlaylistManualUrlTestSupport.FirstBodyLinkAsync(uri, html, TestContext.CancellationToken));
    }

    /// <summary>実応答の作品IDに一致するprops.bmsの関連欄だけを読みます。配布欄・曲名・説明を省略した公開ページや分割されたNextレコードも解決します。</summary>
    [TestMethod]
    [DataRow("https://bmssearch.net/bmses/wanted/", "wanted", "next", true)]
    [DataRow("http://bmssearch.net/bmses/wanted", "wanted", "props", true)]
    [DataRow("https://bmssearch.net/bmses/wanted", "other", "next", false)]
    [DataRow("https://bmssearch.net/bmses/wanted", "wanted", "json", false)]
    [DataRow("https://bmssearch.net/bmses/wanted", "wanted", "generic", false)]
    [DataRow("https://bmssearch.net/bmses/wanted/details", "details", "props", false)]
    [DataRow("https://bmssearch.net/bmses//wanted", "wanted", "props", false)]
    [DataRow("https://api.bmssearch.net/bmses/wanted", "wanted", "props", false)]
    public async Task BmsSearchPage_RequiresThePublishedWorkProperties(string address, string id, string shape, bool matches)
    {
        const string related = "https://artist.invalid/downloads";
        const string preview = "https://artist.invalid/preview.zip";
        string work = $$"""
            {"id":"{{id}}","relatedLinks":["{{preview}}",{"url":37},{"url":"{{related}}"}],"previews":[{"url":"{{preview}}"}]}
            """;
        string properties = $$"""{"bms":{{work}}}""";
        string html = shape switch
        {
            "json" => $$"""{"props":{{properties}}}""",
            "props" => $$"""<script type="application/json">{"props":{{properties}}}</script>""",
            "generic" => $$$"""<script type="application/json">{"summary":{"props":{{{properties}}}}}</script>""",
            _ => BmsSearchNextScripts("a:[\"$\",\"$L2a\",null," + properties + "]\n")
                + $"<a href='{preview}'>プレビュー</a>"
        };

        PlaylistCollectionPage page = await ParsePageAsync(new Uri(address), html, PlaylistCollectionDocumentKind.Download);

        CollectionAssert.AreEqual(matches ? new[] { related } : Array.Empty<string>(), page.RelatedLinks.Select(uri => uri.AbsoluteUri).ToArray());
        AssertLinks(page, FirstMd5, PlaylistPackageCandidateRole.Package);
    }

    /// <summary>許可される関連リンクだけを正規化し、明示配布や既出の要求を重ねず、掲載順の8件を残します。</summary>
    [TestMethod]
    public async Task BmsSearchPage_LimitsOrderedRelatedLinksAfterFilteringAndDeduplication()
    {
        const string source = "https://bmssearch.net/bmses/wanted";
        const string artist = "https://artist.invalid/downloads";
        const string manbow = "https://manbow.nothing.sh/event/event.cgi?action=More_def&num=500&event=142";
        const string pixeldrain = "https://pixeldrain.com/api/file/Other123";
        const string primary = "https://pixeldrain.com/api/file/AbcD1234";
        const string additional = "https://files.invalid/additional.zip";
        string[] textUrls = ["relative.zip", "//files.invalid/relative.zip", source + "#same", "https://u:p@files.invalid/private.zip",
            "ftp://files.invalid/file.zip", "https://www.youtube.com/watch?v=demo", "https://x.com/artist", "https://files.invalid/movie.mp4",
            "https://pixeldrain.com/u/AbcD1234#duplicate", additional + "#duplicate", artist + "#listed", manbow,
            "https://pixeldrain.com/u/Other123", artist, pixeldrain, .. Enumerable.Range(0, 6).Select(i => $"https://files.invalid/{i}.zip")];
        string links = System.Text.Json.JsonSerializer.Serialize(textUrls.Select(url => new { url }));
        string html = BmsSearchNextScripts($$$"""
            a:["$","$L9",null,{"bms":{"id":"wanted","downloads":[{"url":"{{{additional}}}","type":"ADDITIONAL"},{"url":"{{{primary}}}"}],"relatedLinks":{{{links}}}}}]
            """) + "<a href='https://files.invalid/unrelated.zip'>Download</a>";

        PlaylistCollectionPage page = await ParsePageAsync(new Uri(source), html, PlaylistCollectionDocumentKind.Download);

        AssertLinks(page, FirstMd5, PlaylistPackageCandidateRole.Body,
            (additional, PlaylistPackageCandidateRole.Additional, PlaylistCollectionDocumentKind.Download),
            (primary, PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download));
        string[] expected = [artist, manbow, pixeldrain, .. Enumerable.Range(0, 5).Select(i => $"https://files.invalid/{i}.zip")];
        CollectionAssert.AreEqual(expected, page.RelatedLinks.Select(uri => uri.AbsoluteUri).ToArray());
    }

    private static string BmsSearchNextScripts(string records)
    {
        int split = records.Length / 2;
        return Script(records[..split]) + Script(records[split..]);

        static string Script(string chunk) => "<script>self.__next_f.push("
            + Newtonsoft.Json.JsonConvert.SerializeObject(new object[] { 1, chunk }) + ")</script>";
    }

    /// <summary>純JSONとJSONを埋めたHTMLから、HTML baseの影響を受けず最終URIを基準に二つの本体ミラーを掲載順に一度ずつ返します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BmsSearchPage_ReadsEachPublishedMirrorOnce(bool embedded)
    {
        const string json = """{"id":"wanted","downloads":[{"url":"primary.zip"},{"url":"mirror.zip"}]}""";
        string text = embedded ? $"<html><head><base href='/other/'></head><body><script type='application/json'>{json}</script></body></html>" : json;
        var uri = new Uri("https://bmssearch.net/bmses/wanted/");
        PlaylistCollectionPage page = await ParsePageAsync(uri, text, PlaylistCollectionDocumentKind.Download);

        Assert.AreEqual(new Uri("https://bmssearch.net/bmses/wanted/primary.zip"), await PlaylistManualUrlTestSupport.FirstBodyLinkAsync(uri, text, TestContext.CancellationToken));
        AssertLinks(page, FirstMd5, PlaylistPackageCandidateRole.Body,
            ("https://bmssearch.net/bmses/wanted/primary.zip", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
            ("https://bmssearch.net/bmses/wanted/mirror.zip", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download));
    }

    /// <summary>venueの旧形式でJSONとアンカーを別々の基準から解決し、同じURLになったイベントパッケージを除外します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LegacyVenue_AllowsCoreButExcludesEventPackage(bool hasWorkJson)
    {
        var uri = new Uri("https://venue.bmssearch.net/entry/17/");
        string work = hasWorkJson ? ""","bms":{"downloadLinks":[{"type":"CORE","downloadURL":"song.7z"}]}""" : "";
        string html = $$"""
            <html><head><base href="../99/"></head><body><a href="../17/event.zip">Whole event</a>
              <a href="song.7z">Work</a>
              <script type="application/json">
                {"event":{"packages":[{"type":"CORE","downloadURL":"event.zip"}]}{{work}}}
              </script>
            </body></html>
            """;
        PlaylistCollectionPage page = await ParsePageAsync(uri, html, PlaylistCollectionDocumentKind.Download);
        string expected = hasWorkJson ? "https://venue.bmssearch.net/entry/17/song.7z" : "https://venue.bmssearch.net/entry/99/song.7z";

        Assert.AreEqual(new Uri(expected), await PlaylistManualUrlTestSupport.FirstBodyLinkAsync(uri, html, TestContext.CancellationToken));
        AssertLinks(page, FirstMd5, PlaylistPackageCandidateRole.Diff,
            (expected, hasWorkJson ? PlaylistPackageCandidateRole.Body : PlaylistPackageCandidateRole.Diff,
                PlaylistCollectionDocumentKind.Download));
    }

    /// <summary>venueの旧埋込みで本体と明示追加素材の配布元・ミラーを区別します。
    /// 同一要求は一件、同じDrive実体の別キーは別候補とし、埋込み本体があるときは未対応種別と無関係なアンカーを採用しません。</summary>
    [TestMethod]
    public async Task LegacyVenue_CollectsCoreAndExplicitAdditionalWithTheirMirrors()
    {
        var uri = new Uri("https://venue.bmssearch.net/entry/17/");
        const string html = """
            <html><body>
              <script type="application/json">
                {"bms":{"downloadLinks":[
                  {"type":"ADDITIONAL","downloadURL":"https://drive.google.com/file/d/extra/view?resourcekey=First"},
                  {"type":"CORE","downloadURL":"song.7z"},
                  {"type":"PACKAGE","downloadURL":"package.zip"},
                  {"type":"BGA","downloadURL":"bga.zip"},
                  {"type":"$undefined","downloadURL":"unknown.zip"},
                  {"downloadURL":"missing.zip"}],
                  "previewUrl":"https://drive.google.com/file/d/preview/view?resourcekey=Video"},
                 "event":{"packages":[
                  {"type":"CORE","downloadURL":"event.zip"},
                  {"type":"ADDITIONAL","downloadURL":"event-extra.zip"}]}}
              </script>
              <a href="song.7z#duplicate">Download</a><br>
              <a href="https://drive.usercontent.google.com/download?id=preview&amp;resourcekey=Video&amp;export=download">Mirror</a><br>
              <a href="unpublished-bga.zip">BGA Mirror</a><br>
              <a href="song-mirror.7z">Mirror</a><br>
              <a href="https://drive.usercontent.google.com/download?id=extra&amp;resourcekey=First&amp;export=download">Download</a><br>
              <a href="extra-mirror.zip">Mirror</a><br>
              <a href="https://drive.usercontent.google.com/download?id=extra&amp;resourcekey=Second&amp;export=download">Download</a><br>
              <a href="event.zip">Event</a><br>
              <a href="event-mirror.zip">Mirror</a><br>
              <a href="event-extra.zip">Event extras</a><br>
              <a href="package.zip">Package</a><br>
              <a href="bga.zip">BGA</a><br>
              <a href="unknown.zip">Unknown</a><br>
              <a href="missing.zip">Unmarked</a><br>
              <a href="unrelated.zip">Download</a><br>
              <a href="unrelated-mirror.zip">Mirror</a>
            </body></html>
            """;

        PlaylistCollectionPage page = await ParsePageAsync(uri, html, PlaylistCollectionDocumentKind.Download);

        AssertLinks(page, FirstMd5, PlaylistPackageCandidateRole.Diff,
            ("https://venue.bmssearch.net/entry/17/song.7z", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
            ("https://venue.bmssearch.net/entry/17/song-mirror.7z", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
            ("https://drive.usercontent.google.com/download?id=extra&resourcekey=First&export=download", PlaylistPackageCandidateRole.Additional,
                PlaylistCollectionDocumentKind.Download),
            ("https://venue.bmssearch.net/entry/17/extra-mirror.zip", PlaylistPackageCandidateRole.Additional, PlaylistCollectionDocumentKind.Download),
            ("https://drive.usercontent.google.com/download?id=extra&resourcekey=Second&export=download", PlaylistPackageCandidateRole.Additional,
                PlaylistCollectionDocumentKind.Download));
    }

    /// <summary>同じDrive IDの本体と追加素材が異なるキーで明示されている場合、アンカーは一致する要求の役割を次のミラーへ伝えます。</summary>
    [TestMethod]
    public async Task LegacyVenue_UsesTheRoleOfTheExactDriveRequestForEachMirror()
    {
        var uri = new Uri("https://venue.bmssearch.net/entry/17/");
        const string html = """
            <script type="application/json">
              {"bms":{"downloadLinks":[
                {"type":"CORE","downloadURL":"https://drive.google.com/file/d/shared/view?resourcekey=Body"},
                {"type":"ADDITIONAL","downloadURL":"https://drive.google.com/file/d/shared/view?resourcekey=Extra"}]}}
            </script>
            <a href="https://drive.usercontent.google.com/download?id=shared&amp;resourcekey=Extra&amp;export=download">Download</a><br>
            <a href="extra-mirror.zip">Mirror</a><br>
            <a href="https://drive.usercontent.google.com/download?id=shared&amp;resourcekey=Body&amp;export=download">Download</a><br>
            <a href="body-mirror.zip">Mirror</a>
            """;

        PlaylistCollectionPage page = await ParsePageAsync(uri, html, PlaylistCollectionDocumentKind.Download);

        AssertLinks(page, FirstMd5, PlaylistPackageCandidateRole.Diff,
            ("https://drive.usercontent.google.com/download?id=shared&resourcekey=Body&export=download", PlaylistPackageCandidateRole.Body,
                PlaylistCollectionDocumentKind.Download),
            ("https://venue.bmssearch.net/entry/17/body-mirror.zip", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
            ("https://drive.usercontent.google.com/download?id=shared&resourcekey=Extra&export=download", PlaylistPackageCandidateRole.Additional,
                PlaylistCollectionDocumentKind.Download),
            ("https://venue.bmssearch.net/entry/17/extra-mirror.zip", PlaylistPackageCandidateRole.Additional, PlaylistCollectionDocumentKind.Download));
    }

    /// <summary>venueの旧埋込みに追加素材だけがあるとき、明示プレビューを追加素材やそのミラーとして新たに採用しません。
    /// 同じプレビューURIでも従来の独立した通常配布アンカーは残し、追加素材より先に試します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LegacyVenue_AdditionalWithoutCoreKeepsTheNormalAnchorFirst(bool previewIsAdditional)
    {
        var uri = new Uri("https://venue.bmssearch.net/entry/17/");
        string embeddedPreview = previewIsAdditional ? """,{"type":"ADDITIONAL","downloadURL":"preview.zip"}""" : "";
        string independentPreview = previewIsAdditional ? "" : """<a href="preview.zip">Download</a>""";
        string html = $$$"""
            <script type="application/json">
              {"bms":{"previewUrl":"preview.zip","downloadLinks":[{"type":"ADDITIONAL","downloadURL":"extra.zip"}{{{embeddedPreview}}}]}}
            </script>
            <a href="extra.zip">Download</a><br>
            <a href="preview.zip">Mirror</a><br>
            <a href="extra-mirror.zip">Mirror</a><br>
            <a href="body.zip">Download</a><br>
            {{{independentPreview}}}
            """;

        PlaylistCollectionPage page = await ParsePageAsync(uri, html, PlaylistCollectionDocumentKind.Download);

        PlaylistCollectionDocumentKind download = PlaylistCollectionDocumentKind.Download;
        List<(string, PlaylistPackageCandidateRole, PlaylistCollectionDocumentKind)> expected =
        [
            ("https://venue.bmssearch.net/entry/17/body.zip", PlaylistPackageCandidateRole.Body, download),
        ];
        if (!previewIsAdditional)
        {
            expected.Add(("https://venue.bmssearch.net/entry/17/preview.zip", PlaylistPackageCandidateRole.Body, download));
        }
        expected.Add(("https://venue.bmssearch.net/entry/17/extra.zip", PlaylistPackageCandidateRole.Additional, download));
        expected.Add(("https://venue.bmssearch.net/entry/17/extra-mirror.zip", PlaylistPackageCandidateRole.Additional, download));
        AssertLinks(page, FirstMd5, PlaylistPackageCandidateRole.Body, [.. expected]);
    }

    /// <summary>旧venueのアンカーから拡張子なしのDropbox・OneDrive配布を採用し、未知形式やOneDriveのフォルダは除きます。通常の書庫と共有URLの掲載順・配布役割も確認します。</summary>
    [TestMethod]
    public async Task LegacyVenue_CollectsExtensionlessFileSharesInDistributionOrder()
    {
        var uri = new Uri("https://venue.bmssearch.net/entry/17/");
        const string html = """
            <a href="https://files.invalid/body.zip">本体</a><br>
            <a href="https://www.dropbox.com/s/Body">Mirror</a><br>
            <a href="https://dl.dropbox.com/sh/Direct">Mirror</a><br>
            <a href="https://1drv.ms/u/s!Ab_C">Mirror</a><br>
            <a href="https://1drv.ms/f/s!Folder">Mirror</a><br>
            <a href="https://www.dropbox.com/home/Unrelated">Mirror</a><br>
            <a href="https://1drv.ms/u/Unrelated">Mirror</a><br>
            <a href="https://dropbox.com/scl/fo/Extra/?raw=1">BGA</a><br>
            <a href="https://1drv.ms/u/c/Owner/Ab_C">Mirror</a><br>
            <a href="https://files.invalid/extra.7z">Mirror</a>
            """;
        PlaylistCollectionPage page = await ParsePageAsync(uri, html, PlaylistCollectionDocumentKind.Download);

        const PlaylistCollectionDocumentKind download = PlaylistCollectionDocumentKind.Download;
        AssertLinks(page, FirstMd5, PlaylistPackageCandidateRole.Diff,
            ("https://files.invalid/body.zip", PlaylistPackageCandidateRole.Body, download),
            ("https://www.dropbox.com/s/Body?dl=1", PlaylistPackageCandidateRole.Body, download),
            ("https://dl.dropbox.com/sh/Direct", PlaylistPackageCandidateRole.Body, download),
            ("https://1drv.ms/u/s!Ab_C?download=1", PlaylistPackageCandidateRole.Body, download),
            ("https://dropbox.com/scl/fo/Extra/?dl=1", PlaylistPackageCandidateRole.Additional, download),
            ("https://1drv.ms/u/c/Owner/Ab_C?download=1", PlaylistPackageCandidateRole.Additional, download),
            ("https://files.invalid/extra.7z", PlaylistPackageCandidateRole.Additional, download));
    }

    /// <summary>旧venueの独立した一般アンカーが同じURIに本体とBGAを掲載した場合、掲載順によらず両方の役割を保ち、同じ役割の重複を除きます。</summary>
    [TestMethod]
    [DataRow("本体", "BGA")]
    [DataRow("BGA", "本体")]
    public async Task LegacyVenue_IndependentAnchorsRetainDifferentRolesForTheSameRequest(string first, string second)
    {
        var uri = new Uri("https://venue.bmssearch.net/entry/17/");
        const string archive = "https://files.invalid/archive.zip";
        string html = $"""
            <a href="{archive}">{first}</a><br>
            <a href="{archive}">{second}</a><br>
            <a href="{archive}">{first}</a>
            """;

        PlaylistCollectionPage page = await ParsePageAsync(uri, html, PlaylistCollectionDocumentKind.Download);

        AssertLinks(page, FirstMd5, PlaylistPackageCandidateRole.Diff,
            (archive, PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
            (archive, PlaylistPackageCandidateRole.Additional, PlaylistCollectionDocumentKind.Download));
    }

    /// <summary>識別子のない既知共有ページの旧リンクとMediaFireの同一提供元のミラーを収集でき、外部リンクや共有ページ上の難度表メタは除外します。</summary>
    [TestMethod]
    public async Task KnownPages_KeepBoundedLegacyLinksAndMediaFireMirrors()
    {
        PlaylistCollectionPage bmsSearch = await ParsePageAsync(new Uri("https://bmssearch.net/bmses/wanted"),
            """<html><body><a href="https://author.example/charts">table</a><a href="https://mirror.example/a.zip">download</a><a href="/bmses/another">other</a></body></html>""",
            PlaylistCollectionDocumentKind.Download);
        AssertLinks(bmsSearch, FirstMd5, PlaylistPackageCandidateRole.Diff,
            ("https://mirror.example/a.zip", PlaylistPackageCandidateRole.Diff, PlaylistCollectionDocumentKind.Download));

        PlaylistCollectionPage mediaFire = await ParsePageAsync(new Uri("https://www.mediafire.com/file/id"),
            """
            <html><head><meta name="bmstable" content="/unrelated-header.json"></head><body>
              <a id="downloadButton" href="/a">first</a>
              <a class="popsok" href="https://download1.mediafire.com/b">second</a>
              <a class="popsok" href="https://other.example/ignore">unrelated</a>
              <a href="/ignored">unmarked</a>
            </body></html>
            """, PlaylistCollectionDocumentKind.Download);
        AssertLinks(mediaFire, FirstMd5, PlaylistPackageCandidateRole.Diff,
            ("https://www.mediafire.com/a", PlaylistPackageCandidateRole.Diff, PlaylistCollectionDocumentKind.Download),
            ("https://download1.mediafire.com/b", PlaylistPackageCandidateRole.Diff, PlaylistCollectionDocumentKind.Download));
    }

    /// <summary>Manbowの配布欄で先頭に追加物があっても、本体と明示ミラーだけを本体として収集します。
    /// パッケージ由来では実照合を要する役割を保ち、通常URL取得では従来条件に合う先頭候補を選びます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Manbow_CollectsExplicitExtensionlessMirrorsOnlyInDistributionCell(bool startsWithBga)
    {
        var uri = new Uri("https://manbow.nothing.sh/event/event.cgi?action=More_def&num=1&event=1");
        string leadingLink = startsWithBga ? """追加BGA <a href="https://author.example/bga.zip">Download</a><br>""" : "";
        string html = $"""
            <html><body><table>
              <tr><th>Download Address</th><td>
                {leadingLink}
                <a href="https://author.example/table">Body</a><br>
                <a href="../files/Current">Body Mirror</a><br>
                <a href="https://author.example/extra.zip">BGA Mirror</a><br>
                <a href="https://author.example/contact">Contact</a><br>
                <a href="https://drive.google.com/drive/u/0/folders/example">Mirror</a><br>
                <a href="https://mirror.example/current.7z">Mirror</a>
              </td></tr>
              <tr><th>Other Works</th><td><a href="https://mirror.example/other.7z">Mirror</a></td></tr>
            </table></body></html>
            """;

        PlaylistCollectionPage page = await ParsePageAsync(uri, html, PlaylistCollectionDocumentKind.Download);
        foreach (PlaylistPackageCandidateRole parent in new[] { PlaylistPackageCandidateRole.Body, PlaylistPackageCandidateRole.Diff, PlaylistPackageCandidateRole.Package })
        {
            PlaylistPackageCandidateRole expected = parent == PlaylistPackageCandidateRole.Package ? PlaylistPackageCandidateRole.Package : PlaylistPackageCandidateRole.Body;
            List<(string, PlaylistPackageCandidateRole, PlaylistCollectionDocumentKind)> links = [];
            if (startsWithBga) { links.Add(("https://author.example/bga.zip", PlaylistPackageCandidateRole.Additional, PlaylistCollectionDocumentKind.Download)); }
            links.AddRange([
                ("https://author.example/table", expected, PlaylistCollectionDocumentKind.Download),
                ("https://manbow.nothing.sh/files/Current", expected, PlaylistCollectionDocumentKind.Download),
                ("https://author.example/extra.zip", PlaylistPackageCandidateRole.Additional, PlaylistCollectionDocumentKind.Download),
                ("https://drive.google.com/embeddedfolderview?id=example", expected, PlaylistCollectionDocumentKind.Download),
                ("https://mirror.example/current.7z", expected, PlaylistCollectionDocumentKind.Download)]);
            AssertLinks(page, FirstMd5, parent, [.. links]);
        }
        Assert.AreEqual(new Uri("https://author.example/table"),
            await PlaylistManualUrlTestSupport.FirstBodyLinkAsync(uri, html, TestContext.CancellationToken));
    }

    /// <summary>Manbowの配布欄で独立したDIFFとそのミラーを差分とし、differentを含む本体とそのミラーを区別します。</summary>
    [TestMethod]
    public async Task Manbow_CollectionRecognizesDiffAsAWord()
    {
        var uri = new Uri("https://manbow.nothing.sh/event/event.cgi?action=More_def&num=1&event=1");
        const string html = """
            <table><tr><th>Download Address</th><td>
              DIFF<a href="/patch.zip">Download</a><br>
              <a href="/patch-mirror.zip">ミラー</a><br>
              <a href="/body.zip">Different edition</a><br>
              <a href="/extra.zip">Mirror (diff)</a><br>
              <a href="/mirror.zip">Different mirror</a>
            </td></tr></table>
            """;
        PlaylistCollectionPage page = await ParsePageAsync(uri, html, PlaylistCollectionDocumentKind.Download);

        AssertLinks(page, FirstMd5, PlaylistPackageCandidateRole.Diff,
            ("https://manbow.nothing.sh/patch.zip", PlaylistPackageCandidateRole.Diff, PlaylistCollectionDocumentKind.Download),
            ("https://manbow.nothing.sh/patch-mirror.zip", PlaylistPackageCandidateRole.Diff, PlaylistCollectionDocumentKind.Download),
            ("https://manbow.nothing.sh/body.zip", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
            ("https://manbow.nothing.sh/extra.zip", PlaylistPackageCandidateRole.Diff, PlaylistCollectionDocumentKind.Download),
            ("https://manbow.nothing.sh/mirror.zip", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download));
        Assert.AreEqual(new Uri("https://manbow.nothing.sh/body.zip"), await PlaylistManualUrlTestSupport.FirstBodyLinkAsync(uri, html, TestContext.CancellationToken));
    }

    /// <summary>Manbowの収集では名前アンカーをリンクに数えず、本体と、名前アンカーを挟んで前後に説明があるミラーを収集します。
    /// 通常URL取得も名前アンカーを数えず、先頭の実リンクを選びます。</summary>
    [TestMethod]
    public async Task Manbow_CollectionIgnoresNamedAnchorsInDistributionCell()
    {
        var uri = new Uri("https://manbow.nothing.sh/event/event.cgi?action=More_def&num=1&event=1");
        const string html = """
            <table><tr><th>Download Address</th><td>
              <a name="download"></a><a href="/body.zip">本体</a><br>
              本体ミラー<a name="marker"></a><a href="/named-prefix.zip">Download</a><br>
              <a href="/second.zip">Download</a><a name="second"></a>（本体ミラー）<br>
              <a href="/third.zip">Mirror</a>
            </td></tr></table>
            """;

        PlaylistCollectionPage page = await ParsePageAsync(uri, html, PlaylistCollectionDocumentKind.Download);
        AssertLinks(page, FirstMd5, PlaylistPackageCandidateRole.Body,
            ("https://manbow.nothing.sh/body.zip", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
            ("https://manbow.nothing.sh/named-prefix.zip", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
            ("https://manbow.nothing.sh/second.zip", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
            ("https://manbow.nothing.sh/third.zip", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download));
        Assert.AreEqual(new Uri("https://manbow.nothing.sh/body.zip"), await PlaylistManualUrlTestSupport.FirstBodyLinkAsync(uri, html, TestContext.CancellationToken));
    }

    /// <summary>Manbowの収集では後置の説明で追加BGAと分かる配布元とそのミラーを本体ミラーと区別します。
    /// 同じ行のリンク間の説明は次のリンクに、行末の説明は直前のリンクにだけ適用します。</summary>
    [TestMethod]
    public async Task Manbow_AssociatesDistributionLabelsWithTheirLinks()
    {
        var uri = new Uri("https://manbow.nothing.sh/event/event.cgi?action=More_def&num=1&event=1");
        const string html = """
            <table><tr><th>Download Address</th><td>
              <a href="/first-extra.zip">Download</a>（追加BGA）<br>
              <a href="/first-extra-mirror.zip">ミラー</a><br>
              <a href="/body.zip">本体</a> 差分 <span><a href="/diff.zip">Mirror</a></span><br>
              <a href="/bga.zip">Mirror</a>（追加BGA）<br>
              <strong><a href="/mirror-one.zip">Download</a></strong> <span>（本体ミラー）</span><br>
              追加BGA<br>
              <a href="/mirror-two.zip">Mirror</a><br>
              <a href="/contact">連絡先</a> <nobr>本体ミラー</nobr> <a href="/mirror-three.zip">Download</a>
            </td></tr></table>
            """;

        PlaylistCollectionPage page = await ParsePageAsync(uri, html, PlaylistCollectionDocumentKind.Download);
        AssertLinks(page, FirstMd5, PlaylistPackageCandidateRole.Diff,
            ("https://manbow.nothing.sh/first-extra.zip", PlaylistPackageCandidateRole.Additional, PlaylistCollectionDocumentKind.Download),
            ("https://manbow.nothing.sh/first-extra-mirror.zip", PlaylistPackageCandidateRole.Additional, PlaylistCollectionDocumentKind.Download),
            ("https://manbow.nothing.sh/body.zip", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
            ("https://manbow.nothing.sh/diff.zip", PlaylistPackageCandidateRole.Diff, PlaylistCollectionDocumentKind.Download),
            ("https://manbow.nothing.sh/bga.zip", PlaylistPackageCandidateRole.Additional, PlaylistCollectionDocumentKind.Download),
            ("https://manbow.nothing.sh/mirror-one.zip", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
            ("https://manbow.nothing.sh/mirror-two.zip", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
            ("https://manbow.nothing.sh/mirror-three.zip", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download));
        Assert.AreEqual(new Uri("https://manbow.nothing.sh/body.zip"), await PlaylistManualUrlTestSupport.FirstBodyLinkAsync(uri, html, TestContext.CancellationToken));
    }


    /// <summary>BGAを含む本体・差分の明示を優先し、BGAだけの配布物は追加素材に分類します。</summary>
    [TestMethod]
    [DataRow("BGA同梱", "BGA追加差分(5/19 16:00以前にDLされた方向け)", true)]
    [DataRow("BMS本体（BGA反映済み）：", "BGA単体：", false)]
    [DataRow("[BGA全部入り]", "[beatoraja向け高画質BGA付属]", false)]
    [DataRow("本体（BGA込み）", "BGAのみ", false)]
    [DataRow("本体+BGA", "高画質BGA", false)]
    public async Task Manbow_BundledBgaIsPartOfTheBody(string bodyLabel, string extraLabel, bool difference)
    {
        var uri = new Uri("https://manbow.nothing.sh/event/event.cgi?action=More_def&num=1&event=1");
        string html = $$"""
            <table><tr><th><b>DownLoadAddress</b></th><td colspan="3">
              {{bodyLabel}} <a href="/body.zip">配布物</a><br>
              {{extraLabel}} <a href="/extra.zip">mirror</a><br>
              本体ミラー <a href="/real-mirror.zip">配布物</a>
            </td></tr></table>
            """;
        PlaylistCollectionPage page = await ParsePageAsync(uri, html, PlaylistCollectionDocumentKind.Download);

        Assert.AreEqual(new Uri("https://manbow.nothing.sh/body.zip"), await PlaylistManualUrlTestSupport.FirstBodyLinkAsync(uri, html, TestContext.CancellationToken));
        AssertLinks(page, FirstMd5, PlaylistPackageCandidateRole.Diff,
            ("https://manbow.nothing.sh/body.zip", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
            ("https://manbow.nothing.sh/extra.zip", difference ? PlaylistPackageCandidateRole.Diff : PlaylistPackageCandidateRole.Additional, PlaylistCollectionDocumentKind.Download),
            ("https://manbow.nothing.sh/real-mirror.zip", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download));
    }

    /// <summary>明示されたDriveフォルダ5形式を一覧用URIへ変換し、パスIDと最初のクエリIDを使い分け、親キーと後続ミラーを保ちます。</summary>
    [TestMethod]
    [DataRow("http://drive.google.com/drive/mobile/folders/aB-0_/?id=wrong", "aB-0_")]
    [DataRow("https://drive.google.com/drive/u/004/folders/aB-0_?id=wrong", "aB-0_")]
    [DataRow("https://drive.google.com/drive/folders/aB-0_?id=wrong", "aB-0_")]
    [DataRow("https://drive.google.com/folderview/?ID=b%2D%5F1&id=wrong", "b-_1")]
    [DataRow("https://drive.google.com/embeddedfolderview?id=c%5FA&id=wrong", "c_A")]
    public async Task DriveFolder_NormalizesExplicitFolderAndKeepsTheNextMirror(string address, string id)
    {
        var uri = new Uri("https://manbow.nothing.sh/event/event.cgi?action=More_def&num=1&event=1");
        var folder = new Uri(address + "&resourcekey=r%2B%252F&unrelated=1#source");
        var embedded = new Uri($"https://drive.google.com/embeddedfolderview?id={id}&resourcekey=r%2B%252F");
        var mirror = new Uri("https://manbow.nothing.sh/mirror.zip");
        string text = $$"""
            <table><tr><th>DownloadAddress</th><td><a href="{{folder.AbsoluteUri}}">本体</a><br>
            <a href="{{mirror.AbsoluteUri}}">Mirror</a></td></tr></table>
            """;
        PlaylistCollectionPage page = await ParsePageAsync(uri, text, PlaylistCollectionDocumentKind.Download);

        Assert.AreEqual(embedded.AbsoluteUri, PlaylistUrlAcquisitionWorkflow.NormalizeDownloadUri(folder).AbsoluteUri);
        Assert.AreEqual(embedded.AbsoluteUri, PlaylistUrlAcquisitionWorkflow.NormalizeCollectionRequest(folder)?.AbsoluteUri);
        Assert.AreEqual(embedded.AbsoluteUri, PlaylistUrlAcquisitionWorkflow.NormalizeCollectionRequest(embedded)?.AbsoluteUri);
        AssertLinks(page, FirstMd5, PlaylistPackageCandidateRole.Diff,
            (embedded.AbsoluteUri, PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
            (mirror.AbsoluteUri, PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download));
    }

    /// <summary>不正なフォルダ様URLをファイル共有や一覧へ変換せず、明示配布欄の後続ミラーを残します。</summary>
    [TestMethod]
    [DataRow("https://drive.google.com/drive/folders/?id=good")]
    [DataRow("https://drive.google.com/drive/folders/a/extra?id=good")]
    [DataRow("https://drive.google.com/drive/u/me/folders/a?id=good")]
    [DataRow("https://drive.google.com/folders/a?id=good")]
    [DataRow("https://drive.google.com/drive/folders/a.b?id=good")]
    [DataRow("https://drive.google.com/folderview?id=&id=good")]
    [DataRow("https://drive.google.com/folderview?id=a%252Db")]
    [DataRow("https://drive.google.com/folderview?id=a%2Fb")]
    [DataRow("https://drive.google.com/embeddedfolderview?id=a%2Bb")]
    [DataRow("https://user@drive.google.com/drive/folders/a?id=good")]
    [DataRow("https://drive.google.com:444/drive/folders/a?id=good")]
    public async Task DriveFolder_RejectsInvalidFolderLikeAddresses(string address)
    {
        var uri = new Uri("https://manbow.nothing.sh/event/event.cgi?action=More_def&num=1&event=1");
        var folder = new Uri(address);
        var mirror = new Uri("https://manbow.nothing.sh/mirror.zip");
        string text = $$"""
            <table><tr><th>DownloadAddress</th><td><a href="{{folder.AbsoluteUri}}">本体</a><br>
            <a href="{{mirror.AbsoluteUri}}">Mirror</a></td></tr></table>
            """;

        Assert.AreEqual(folder.AbsoluteUri, PlaylistUrlAcquisitionWorkflow.NormalizeDownloadUri(folder).AbsoluteUri);
        Assert.IsNull(PlaylistUrlAcquisitionWorkflow.NormalizeCollectionRequest(folder));
        AssertLinks(await ParsePageAsync(uri, text, PlaylistCollectionDocumentKind.Download), FirstMd5, PlaylistPackageCandidateRole.Diff,
            (mirror.AbsoluteUri, PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download));
    }

    /// <summary>旧venueの明示フォルダは同一要求のアンカーから通常ミラーへ役割を伝え、配布データにないフォルダは候補にしません。</summary>
    [TestMethod]
    public async Task LegacyVenue_DriveFolderUsesOnlyItsDeclaredAnchorAndKeepsTheMirror()
    {
        var uri = new Uri("https://venue.bmssearch.net/entry/17/");
        const string html = """
            <script type="application/json">
              {"downloadURL":"https://drive.google.com/drive/folders/Declared?resourcekey=one","type":"CORE"}
            </script>
            <a href="https://drive.google.com/folderview?id=Declared&amp;resourcekey=one">Download</a><br>
            <a href="https://files.invalid/mirror.zip">Mirror</a><br>
            <a href="https://drive.google.com/drive/folders/Unknown">Download</a>
            """;

        AssertLinks(await ParsePageAsync(uri, html, PlaylistCollectionDocumentKind.Download), FirstMd5, PlaylistPackageCandidateRole.Body,
            ("https://drive.google.com/embeddedfolderview?id=Declared&resourcekey=one", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
            ("https://files.invalid/mirror.zip", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download));
    }

    /// <summary>open?id= はフォルダのIDと同じ値でも従来の単一ファイルとして正規化します。</summary>
    [TestMethod]
    public void DriveOpenId_KeepsFileNormalization()
    {
        var uri = new Uri("https://drive.google.com/open?id=Shared-Id&resourcekey=r%2B1#original");
        Assert.AreEqual("https://drive.usercontent.google.com/download?id=Shared-Id&export=download&resourcekey=r%2B1",
            PlaylistUrlAcquisitionWorkflow.NormalizeCollectionRequest(uri)?.AbsoluteUri);
    }

    /// <summary>Driveの実フォームから4つのhidden値だけを一度符号化し、他フォーム・textarea内の疑似要素や入力操作を送りません。</summary>
    [TestMethod]
    public async Task Drive_UsesOnlyHiddenFieldsInKnownGetForm()
    {
        var uri = new Uri("https://drive.google.com/uc?id=Original");
        const string html = """
            <html><head><base href="https://drive.usercontent.google.com/current/"></head><body>
            <textarea><form id="download-form" action="https://drive.usercontent.google.com/ignored"><input type="hidden" name="fake" value="x"></form></textarea>
            <form id="other" action="https://foreign.example/download"><input type="hidden" name="wrong" value="yes"></form>
            <form id="download-form" action="../download?resourcekey=rk%261" method="GET">
              <input type="submit" value="Download anyway">
              <input type="hidden" name="id" value="file+id">
              <input type="hidden" name="export" value="download">
              <input type="hidden" name="confirm" value="t">
              <input type="hidden" name="uuid" value="u/1">
              <textarea><input type="hidden" name="example" value="x"></textarea>
              <input type="hidden" name="disabled" value="x" disabled>
              <input type="hidden" name="belongsElsewhere" value="x" form="other">
              <input name="notHidden" value="x">
              <input type="checkbox" name="unselected" value="x">
              <input type="submit" name="namedSubmit" value="x">
            </form></body></html>
            """;
        const string expected = "https://drive.usercontent.google.com/download?resourcekey=rk%261&id=file%2Bid&export=download&confirm=t&uuid=u%2F1";
        Assert.AreEqual(expected, (await PlaylistManualUrlTestSupport.FirstBodyLinkAsync(uri, html, TestContext.CancellationToken))?.AbsoluteUri);
        AssertLinks(await ParsePageAsync(uri, html, PlaylistCollectionDocumentKind.Download), FirstMd5, PlaylistPackageCandidateRole.Diff,
            (expected, PlaylistPackageCandidateRole.Diff, PlaylistCollectionDocumentKind.Download));
    }

    /// <summary>MediaFireの手動取得は正しいホストのIDを優先し、収集は正しいIDとclassを掲載順に保ちます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MediaFire_UsesValidButtonBeforeClassOnly(bool hasValidId)
    {
        var uri = new Uri("https://www.mediafire.com/file/Id/page");
        string validId = hasValidId ? """<a id="downloadButton" href="/button.zip">button</a>""" : "";
        string html = $$"""
            <html><head><base href="https://download1.mediafire.com/location/"></head><body>
              <a class="xpopsok" href="/partial.zip">partial token</a>
              <a id="downloadButton" href="https://mediafire.com.foreign.example/bad.zip">fake</a>
              <a class="marker popsok other" href="first.zip">class-only</a>
              {{validId}}
            </body></html>
            """;
        const string first = "https://download1.mediafire.com/location/first.zip";
        const string button = "https://download1.mediafire.com/button.zip";
        Assert.AreEqual(new Uri(hasValidId ? button : first), await PlaylistManualUrlTestSupport.FirstBodyLinkAsync(uri, html, TestContext.CancellationToken));
        AssertLinks(await ParsePageAsync(uri, html, PlaylistCollectionDocumentKind.Download), FirstMd5, PlaylistPackageCandidateRole.Body,
            hasValidId
                ? [(button, PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
                    (first, PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download)]
                : [(first, PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download)]);
    }

    /// <summary>textarea内の疑似baseとリンクを除き、最初の実baseだけを使います。不正時は実応答URIを基準にします。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task HtmlBase_ResolvesOnlyFirstHrefAgainstFinalUri(bool invalid)
    {
        var uri = new Uri("https://bmssearch.net/bmses/wanted/");
        string first = invalid ? "http://[" : "../files/";
        string html = $$"""
            <html><body><textarea><base href="/example/"><a href="/example.zip">Example</a></textarea>
            <base target="_blank"><base href="{{first}}"><base href="/never/">
            <a href="body.zip?from=entry&amp;copy=1">Body</a>
            </body></html>
            """;
        const string link = "body.zip?from=entry&copy=1";
        var expected = new Uri(uri, invalid ? link : "../files/" + link);

        Assert.AreEqual(expected.AbsoluteUri, (await PlaylistManualUrlTestSupport.FirstBodyLinkAsync(uri, html, TestContext.CancellationToken))?.AbsoluteUri);
        AssertLinks(await ParsePageAsync(uri, html, PlaylistCollectionDocumentKind.Download), FirstMd5, PlaylistPackageCandidateRole.Body,
            (expected.AbsoluteUri, PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download));
    }

    /// <summary>venueでJSONは最終URI、マニフェストへのHTMLアンカーはbaseを基準にし、当該作品の配布だけを採用します。</summary>
    [TestMethod]
    public async Task Venue_BaseDoesNotChangeWorkIdentityOrManifestAllowlist()
    {
        var uri = new Uri("https://venue.bmssearch.net/show/17/");
        const string html = """
            <html><head><base href="../18/"></head><body>
              <script type="application/json">{"number":17,"exhibition":{"alias":"show"},"downloadLinks":[{"type":"CORE","downloadURL":"main.zip"}]}</script>
              <a href="bndlr://manifest/bms?url=manifest">Wrong work from base</a>
              <a href="bndlr://manifest/bms?url=../17/manifest">Current work from base</a>
            </body></html>
            """;
        Assert.AreEqual(new Uri("https://venue.bmssearch.net/show/17/main.zip"), await PlaylistManualUrlTestSupport.FirstBodyLinkAsync(uri, html, TestContext.CancellationToken));
        AssertLinks(await ParsePageAsync(uri, html, PlaylistCollectionDocumentKind.Download), FirstMd5, PlaylistPackageCandidateRole.Body,
            ("https://venue.bmssearch.net/show/17/main.zip", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.Download),
            ("https://venue.bmssearch.net/show/17/manifest", PlaylistPackageCandidateRole.Body, PlaylistCollectionDocumentKind.VenueManifest));
    }

    /// <summary>作者HTMLと明示した表・マニフェストを読み、既知共有ページのファイル判定の優先順位も保ちます。</summary>
    [TestMethod]
    [DataRow("https://author.example/download.zip", "text/html", nameof(PlaylistCollectionDocumentKind.Download), true)]
    [DataRow("https://author.example/download", "application/octet-stream", nameof(PlaylistCollectionDocumentKind.Download), false)]
    [DataRow("https://drive.usercontent.google.com/download?id=fileId", "application/octet-stream", nameof(PlaylistCollectionDocumentKind.Download), true)]
    [DataRow("https://drive.usercontent.google.com/archive.zip", "application/octet-stream", nameof(PlaylistCollectionDocumentKind.Download), false)]
    [DataRow("https://venue.bmssearch.net/entry/17", "application/json", nameof(PlaylistCollectionDocumentKind.Download), true)]
    [DataRow("https://venue.bmssearch.net/entry/17/manifest", "application/octet-stream", nameof(PlaylistCollectionDocumentKind.VenueManifest), true)]
    [DataRow("https://author.example/header", "application/octet-stream", nameof(PlaylistCollectionDocumentKind.TableHeader), true)]
    [DataRow("https://author.example/data", "application/octet-stream", nameof(PlaylistCollectionDocumentKind.TableData), true)]
    public void ShouldReadCollectionPage_UsesKindMimeAndKnownSiteRules(string url, string mediaType, string kind, bool expected)
    {
        var uri = new Uri(url);
        using var content = new StringContent("body", encoding: null, mediaType: mediaType);
        using var message = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        using var response = new AppHttpResponse(uri, message, Stream.Null);

        Assert.AreEqual(expected, PlaylistUrlAcquisitionWorkflow.ShouldReadCollectionPage(uri, response, Enum.Parse<PlaylistCollectionDocumentKind>(kind)));
    }

    /// <summary>正規形に合うPixeldrain共有URLだけをIDの大小文字を保って直接URLへ変換します。</summary>
    [TestMethod]
    [DataRow("https://pixeldrain.com/u/aBcd_9", "https://pixeldrain.com/api/file/aBcd_9")]
    [DataRow("http://www.pixeldrain.com/u/iD-9/?view=1#file", "https://pixeldrain.com/api/file/iD-9")]
    [DataRow("https://pixeldrain.com/u/abc", null)]
    [DataRow("https://pixeldrain.com/u/aBcd_9/more", null)]
    [DataRow("https://pixeldrain.com/u/aBcd%2f9", null)]
    [DataRow("https://pixeldrain.com:444/u/aBcd", null)]
    [DataRow("https://name@pixeldrain.com/u/aBcd", null)]
    [DataRow("https://pixeldrain.com.other.example/u/aBcd", null)]
    [DataRow("https://pixeldrain.com/U/aBcd", null)]
    [DataRow("ftp://pixeldrain.com/u/aBcd", null)]
    public void NormalizeDownloadUri_OnlyConvertsWellFormedPixelDrainShare(string url, string? normalized)
    {
        Uri original = new(url);
        Assert.AreEqual(normalized ?? original.AbsoluteUri, PlaylistUrlAcquisitionWorkflow.NormalizeDownloadUri(original).AbsoluteUri);
    }

    /// <summary>対応するDropbox・OneDrive共有URLはパスとクエリの有意な表記を保ち、配信モードだけを確定します。対象外URIはそのまま返します。</summary>
    [TestMethod]
    [DataRow("https://www.dropbox.com/s/MixId", "https://www.dropbox.com/s/MixId", "dl=1")]
    [DataRow("http://dropbox.com/sh/MixId/", "http://dropbox.com/sh/MixId/", "dl=1")]
    [DataRow("https://www.dropbox.com/scl/fi/MixId/Folder%2FName/file?dl=0&rlkey=Ab%2fc+De&raw=1&Tag=Va%26l&dl=2&Tag=x%3dy&raw&DL=keep&flag#part",
        "https://www.dropbox.com/scl/fi/MixId/Folder%2FName/file?rlkey=Ab%2fc+De&Tag=Va%26l&Tag=x%3dy&DL=keep&flag#part", "dl=1")]
    [DataRow("https://dropbox.com/scl/fo/Folder/?raw=1&preview=Sub%2FChart%3F.bms&dl=0", "https://dropbox.com/scl/fo/Folder/?preview=Sub%2FChart%3F.bms", "dl=1")]
    [DataRow("https://dl.dropbox.com/sh/MixId/package.zip?dl=0&raw=1", null, null)]
    [DataRow("http://dl.dropboxusercontent.com/s/MixId?rlkey=X&dl=0", null, null)]
    [DataRow("https://www.dropbox.com/s/?dl=0", null, null)]
    [DataRow("https://www.dropbox.com/scl/fo//Filename?dl=0", null, null)]
    [DataRow("https://www.dropbox.com/S/Case?dl=0", null, null)]
    [DataRow("https://www.dropbox.com/scl/xy/MixId?dl=0", null, null)]
    [DataRow("ftp://www.dropbox.com/s/MixId?dl=0", null, null)]
    [DataRow("https://db.tt/MixId?dl=0", null, null)]
    [DataRow("https://files.dropbox.com/scl/fi/MixId?dl=0", null, null)]
    [DataRow("https://www.dropbox.com.other.invalid/s/MixId?dl=0", null, null)]
    [DataRow("https://example.invalid/redirect?next=https://www.dropbox.com/s/MixId?dl=0&label=keep", null, null)]
    [DataRow("https://1drv.ms/u/s!aB?download=0&e=Q%2B%2f&download=2&Other=a+b&Other=%26&Download=keep",
        "https://1drv.ms/u/s!aB?e=Q%2B%2f&Other=a+b&Other=%26&Download=keep", "download=1")]
    [DataRow("https://1drv.ms/u/c/Id-X/f%2FQ?e=Keep", "https://1drv.ms/u/c/Id-X/f%2FQ?e=Keep", "download=1")]
    [DataRow("https://1drv.ms/f/s!Folder?download=0", null, null)]
    [DataRow("https://1drv.ms/u/s!?download=0", null, null)]
    [DataRow("https://1drv.ms/u/s!aB/more?download=0", null, null)]
    [DataRow("https://1drv.ms/u/c//Share?download=0", null, null)]
    [DataRow("https://1drv.ms/u/c/Owner/?download=0", null, null)]
    [DataRow("https://1drv.ms/u/unknown?download=0", null, null)]
    [DataRow("https://1drv.ms.other.invalid/u/s!aB?download=0", null, null)]
    [DataRow("https://onedrive.live.com/redir?resid=abc&authkey=xyz", null, null)]
    [DataRow("https://example.invalid/redirect?next=https://1drv.ms/u/s!aB?download=0&label=keep", null, null)]
    [DataRow("https://example.invalid/redirect?next=https://onedrive.live.com/redir?resid=abc&authkey=xyz", null, null)]
    public void NormalizeDownloadUri_UsesSupportedDropboxAndOneDriveFileShares(string url, string? withoutMode, string? mode)
    {
        Uri original = new(url);
        Uri normalized = PlaylistUrlAcquisitionWorkflow.NormalizeDownloadUri(original);

        if (withoutMode == null)
        {
            Assert.AreEqual(original.AbsoluteUri, normalized.AbsoluteUri);
            return;
        }

        var expected = new Uri(withoutMode);
        Assert.AreEqual(expected.GetLeftPart(UriPartial.Path), normalized.GetLeftPart(UriPartial.Path));
        Assert.AreEqual(expected.Fragment, normalized.Fragment);
        string[] query = normalized.Query.Length == 0 ? [] : normalized.Query[1..].Split('&');
        Assert.AreEqual(1, query.Count(part => part == mode));
        string[] expectedQuery = expected.Query.Length == 0 ? [] : expected.Query[1..].Split('&');
        CollectionAssert.AreEqual(expectedQuery, query.Where(part => part != mode).ToArray());
    }

    private static void AssertLinks(PlaylistCollectionPage page, string md5, PlaylistPackageCandidateRole inheritedRole,
        params (string Uri, PlaylistPackageCandidateRole Role, PlaylistCollectionDocumentKind Kind)[] expected)
    {
        CollectionAssert.AreEqual(expected, page.GetLinks(md5, inheritedRole)
            .Select(link => (link.Uri.AbsoluteUri, link.Role, link.Kind)).ToArray());
    }
}
