using System.Collections.Specialized;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using Newtonsoft.Json;
using Ribbit.Net;
using static BeMusicSeeker.TestSupport.Components.PlaylistUrlOwnershipTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaylistUrlAcquisitionOwnershipTests
{
    /// <summary>作品の配布候補だけをURI検査し、通常配布物を優先して一件だけを保存します。未対応HTTPは元ページへ戻し、非HTTP本体だけは要求せず失敗します。</summary>
    [TestMethod]
    [DataRow("folder")]
    [DataRow("zip")]
    [DataRow("mirror")]
    [DataRow("shiftjis")]
    [DataRow("venue")]
    [DataRow("venue-none")]
    [DataRow("search")]
    [DataRow("flight")]
    [DataRow("nonhttp")]
    public async Task DownloadCandidate_SelectsOnlyCurrentWorkDistribution(string condition)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var owned = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Uri page = new(condition.StartsWith("venue", StringComparison.Ordinal) || condition == "flight"
            ? "https://venue.bmssearch.net/test/30" : condition == "search" ? "https://bmssearch.net/bmses/current"
            : "https://manbow.nothing.sh/event/event.cgi?action=More_def&num=1&event=1");
        Uri archive = condition == "flight" ? new Uri(page, "body.zip") : new Uri("https://files.example.test/body.zip");
        string folder = "https://drive.google.com/drive/folders/unresolved";
        string unrelated = "<a href='mailto:author@example.test'>mail</a><a href='javascript:void(0)'>other</a>";
        string html = condition switch
        {
            "folder" => "<table><tr><th>DownloadAddress</th><td><a href='" + folder + "'>本体</a></td></tr></table>",
            "nonhttp" => "<table><tr><th>DownloadAddress</th><td><a href='file:///C:/body.zip'>本体</a></td></tr></table>",
            "mirror" or "shiftjis" => "<table><tr><TH> Down Load Address <td><a href='" + folder + "'>WAV本体</a><br>本体ミラー <a href='" + archive + "'>mirror</a><br>追加BGA mirror <a href='https://files.example.test/bga.zip'>mirror</a><tr><th>Comment<td><a href='https://files.example.test/comment.zip'>other</a></table>",
            "zip" => "<table><tr><th>DownloadAddress</th><td><a href='" + archive + "'>ogg本体</a></td></tr></table>",
            "search" => "<script type='application/json'>" + JsonConvert.SerializeObject(new
            {
                list = new object[] {
                new { id = "current", title = "省略形" },
                new { id = "other", downloads = new[] { new { url = "https://files.example.test/other.zip" } } },
                new { id = "current", downloads = new[] { new { url = archive.ToString() } }, relatedLinks = new[] { new { url = "https://files.example.test/related.zip" } } }
            }
            }) + "</script>",
            _ => string.Empty
        };
        if (condition.StartsWith("venue", StringComparison.Ordinal) || condition == "flight")
        {
            string json = JsonConvert.SerializeObject(new
            {
                bms = new
                {
                    number = 30,
                    exhibition = new { alias = "test", packages = new[] { new { downloadURL = "https://files.example.test/event.zip" } } },
                    description = "quote \" brace } 日本語",
                    downloadLinks = new[] {
                    new { type = "ADDITIONAL", downloadURL = "https://files.example.test/bga.zip" },
                    new { type = "CORE", downloadURL = folder },
                    new { type = condition == "venue-none" ? "ADDITIONAL" : "CORE", downloadURL = condition == "flight" ? "body.zip" : archive.ToString() }
                }
                },
                other = new { number = 31, exhibition = new { alias = "test" }, downloadLinks = new[] { new { type = "CORE", downloadURL = "https://files.example.test/other.zip" } } }
            });
            html = "<script type='application/json'>" + json + "</script>";
            if (condition == "flight")
            {
                string records = "1:I[\"ignored\"]\n2:HL[\"ignored\"]\n3:" + json + "\n";
                int split = records.Length / 2;
                html = "<script>self.__next_f.push(" + JsonConvert.SerializeObject(new object[] { 1, records[..split] }) + ")</script>"
                    + "<script>self.__next_f.push(" + JsonConvert.SerializeObject(new object[] { 1, records[split..] }) + ")</script>";
            }
            html += "<a href='https://files.example.test/bga.zip'>additional</a><a href='https://files.example.test/event.zip'>package</a>";
        }
        html = "<html><head>" + (condition switch
        {
            "shiftjis" => "<meta http-equiv='Content-Type' content='text/html; charset=Shift_JIS'>",
            "flight" => "<base href='https://files.example.test/decoy/'>",
            _ => ""
        })
            + "</head><body>" + unrelated + html + "</body></html>";
        var gateway = new RecordingPlaylistUrlDownloadGateway(owned.RootDirectory);
        byte[] bytes = condition == "shiftjis" ? Encoding.GetEncoding("shift_jis").GetBytes(html) : Encoding.UTF8.GetBytes(html);
        gateway.AddResponse(page, () =>
        {
            AppHttpResponse response = CreateHttpResponse(page, bytes, "text/html");
            if (condition == "shiftjis") { (response.ContentHeaders.ContentType ?? throw new AssertFailedException()).CharSet = "unknown-charset"; }
            return response;
        });
        byte[] body = [1, 2, 3, 4];
        gateway.AddResponse(archive, () => CreateHttpResponse(archive, body, "application/octet-stream"));
        var additional = new Uri("https://files.example.test/bga.zip");
        gateway.AddResponse(additional, () => CreateHttpResponse(additional, body, "application/zip"));
        var workflow = new PlaylistUrlAcquisitionWorkflow(gateway, _ => { });
        PlaylistUrlDownloadResult result = await workflow.DownloadCandidateAsync(page);
        bool success = condition is not "folder" and not "nonhttp";
        Assert.AreEqual(success ? PlaylistUrlDownloadResultKind.Downloaded : condition == "nonhttp" ? PlaylistUrlDownloadResultKind.Failed : PlaylistUrlDownloadResultKind.BrowserFallback, result.Kind);
        Assert.AreEqual(condition == "nonhttp", result.IsUnsupportedScheme);
        Assert.AreEqual(success ? 1 : 0, gateway.OpenWriteCount);
        CollectionAssert.AreEqual(success ? new[] { page, condition == "venue-none" ? additional : archive } : new[] { page }, gateway.RequestedUris.ToArray());
        if (success) { CollectionAssert.AreEqual(body, File.ReadAllBytes(result.FilePath)); }
    }
    /// <summary>旧anchorページでも配布archiveだけを検査し、非HTTP本体の失敗と後続HTTP本体の成功を区別します。</summary>
    [TestMethod]
    [DataRow("venue", false)]
    [DataRow("venue", true)]
    [DataRow("search", false)]
    [DataRow("search", true)]
    public async Task DownloadCandidate_LegacyArchiveAnchorsPreserveSchemeValidation(string site, bool hasHttpArchive)
    {
        using var owned = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Uri page = new(site == "venue" ? "https://venue.bmssearch.net/test/30" : "https://bmssearch.net/bmses/current");
        Uri archive = new("https://files.example.test/body.zip");
        string html = "<html><body><a href='mailto:author.zip@example.test'>mail</a><a href='javascript:body.zip'>action</a>"
            + "<a href='ftp://files.example.test/body.zip'>body</a>"
            + (hasHttpArchive ? "<a href='" + archive + "'>mirror</a>" : "") + "</body></html>";
        var gateway = new RecordingPlaylistUrlDownloadGateway(owned.RootDirectory);
        gateway.AddResponse(page, () => CreateHttpResponse(page, Encoding.UTF8.GetBytes(html), "text/html"));
        byte[] body = [7, 8, 9];
        gateway.AddResponse(archive, () => CreateHttpResponse(archive, body, "application/octet-stream"));
        var workflow = new PlaylistUrlAcquisitionWorkflow(gateway, _ => { });
        PlaylistUrlDownloadResult result = await workflow.DownloadCandidateAsync(page);
        Assert.AreEqual(hasHttpArchive ? PlaylistUrlDownloadResultKind.Downloaded : PlaylistUrlDownloadResultKind.Failed, result.Kind);
        Assert.AreEqual(!hasHttpArchive, result.IsUnsupportedScheme);
        Assert.AreEqual(hasHttpArchive ? 1 : 0, gateway.OpenWriteCount);
        CollectionAssert.AreEqual(hasHttpArchive ? new[] { page, archive } : new[] { page }, gateway.RequestedUris.ToArray());
        if (hasHttpArchive) { CollectionAssert.AreEqual(body, File.ReadAllBytes(result.FilePath)); }
    }

    /// <summary>BMS SEARCHの旧埋込みとアンカーが同じ追加素材を示す場合も、パスの大小文字が異なる通常配布物を先に試します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DownloadCandidate_LegacyBmsSearchTriesAdditionalAfterOtherArchives(bool hasBody)
    {
        using var owned = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Uri page = new("https://bmssearch.net/bmses/current");
        Uri additional = new("https://files.example.test/bga.zip");
        Uri body = new("https://files.example.test/BGA.zip");
        const string distribution = """
            <script type="application/json">
            {"downloads":[{"name":"追加BGA","url":"https://files.example.test/bga.zip#json"}]}
            </script>
            <a href="HTTPS://FILES.EXAMPLE.TEST/bga.zip#anchor">Download</a>
            """;
        string html = distribution + (hasBody ? $"<a href='{body}'>Download</a>" : "");
        byte[] bytes = [2, 3, 5];
        var gateway = new RecordingPlaylistUrlDownloadGateway(owned.RootDirectory);
        gateway.AddResponse(page, () => CreateHttpResponse(page, Encoding.UTF8.GetBytes(html), "text/html"));
        gateway.AddResponse(additional, () => CreateHttpResponse(additional, [1], "application/zip"));
        gateway.AddResponse(body, () => CreateHttpResponse(body, bytes, "application/zip"));

        PlaylistUrlDownloadResult result = await new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }).DownloadCandidateAsync(page);

        CollectionAssert.AreEqual(new[] { page, hasBody ? body : additional }, gateway.RequestedUris.ToArray());
        Assert.AreEqual(PlaylistUrlDownloadResultKind.Downloaded, result.Kind);
        Assert.AreEqual(1, gateway.OpenWriteCount);
        CollectionAssert.AreEqual(hasBody ? bytes : new byte[] { 1 }, File.ReadAllBytes(result.FilePath));
    }

    /// <summary>旧埋込みの追加素材と同じDriveファイルの別resourcekeyを、埋込み・アンカーの両方で保持します。通常配布の後に無効なキーを一度だけ試し、有効なキーの実体を保存します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DownloadCandidate_LegacyBmsSearchTriesDistinctDriveResourceKeys(bool mirrorInAnchor)
    {
        using var owned = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var page = new Uri("https://bmssearch.net/bmses/current");
        var body = new Uri("https://files.example.test/normal.zip");
        const string share = "https://drive.google.com/file/d/song/view?resourcekey=";
        var links = new List<object> { new { name = "追加BGA", url = share + "expired" } };
        if (!mirrorInAnchor) { links.Add(new { name = "ミラー", url = share + "valid" }); }
        string html = "<script type='application/json'>" + JsonConvert.SerializeObject(new { downloads = links }) + "</script>"
            + $"<a href='{share}expired#same'>Download</a><br>"
            + (mirrorInAnchor ? $"<a href='{share}valid'>Download</a><br>" : "")
            + $"<a href='{body}'>本体</a>";
        byte[] bytes = [7, 1, 4];
        var gateway = new RecordingPlaylistUrlDownloadGateway(owned.RootDirectory)
        {
            ResponseFactory = uri =>
            {
                if (uri == page) { return CreateHttpResponse(page, Encoding.UTF8.GetBytes(html), "text/html"); }
                if (uri == body) { throw new HttpRequestException("missing", null, System.Net.HttpStatusCode.NotFound); }
                Assert.AreEqual("https://drive.usercontent.google.com/download", uri.GetLeftPart(UriPartial.Path));
                NameValueCollection query = System.Web.HttpUtility.ParseQueryString(uri.Query);
                Assert.AreEqual("song", query["id"]);
                Assert.AreEqual("download", query["export"]);
                if (query["resourcekey"] == "expired") { throw new HttpRequestException("expired", null, System.Net.HttpStatusCode.NotFound); }
                Assert.AreEqual("valid", query["resourcekey"]);
                return CreateHttpResponse(uri, bytes, "application/zip", "attachment; filename=song.zip");
            }
        };

        PlaylistUrlDownloadResult result = await new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }).DownloadCandidateAsync(page);

        CollectionAssert.AreEqual(new[] { page.AbsoluteUri, body.AbsoluteUri, "expired", "valid" },
            gateway.RequestedUris.Select(uri => System.Web.HttpUtility.ParseQueryString(uri.Query)["resourcekey"] ?? uri.AbsoluteUri).ToArray());
        Assert.AreEqual(PlaylistUrlDownloadResultKind.Downloaded, result.Kind);
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(result.FilePath));
        Assert.AreEqual(1, gateway.OpenWriteCount);
    }

    /// <summary>競合するBOM・HTTP・本物と偽のmeta、4 KiB境界の完結有無を、日本語の本体ミラーだけで選ばれる実要求から区別します。</summary>
    [TestMethod]
    [DataRow("bom")]
    [DataRow("utf32")]
    [DataRow("http")]
    [DataRow("meta")]
    [DataRow("leading-text")]
    [DataRow("default")]
    [DataRow("cdata")]
    [DataRow("title")]
    [DataRow("partial-meta")]
    [DataRow("last-complete-meta")]
    public async Task DownloadCandidate_DecodingPrioritySelectsJapaneseBodyMirror(string condition)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var owned = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Uri page = new("https://manbow.nothing.sh/event/event.cgi?action=More_def&num=1&event=1");
        Uri archive = new("https://files.example.test/body.zip");
        const string head = "<html><head>";
        string meta = condition switch
        {
            "http" => "<meta charset='UTF-8'>",
            "meta" or "leading-text" => "<meta charset='Shift_JIS'>",
            "cdata" => "<svg><![CDATA[<meta charset=Shift_JIS>]]></svg><meta charset=UTF-8>",
            "title" => "<title><meta charset=Shift_JIS></title><meta charset=UTF-8>",
            _ => ""
        };
        if (condition is "partial-meta" or "last-complete-meta")
        {
            const string partial = "<meta charset=Shift_JIS title=\"unused>";
            const string complete = "<meta charset=Shift_JIS>";
            string boundary = condition == "partial-meta" ? partial : complete;
            meta = new string(' ', 4096 - head.Length - boundary.Length) + boundary;
            if (condition == "partial-meta")
            {
                meta += "continued\">";
            }
        }
        string leadingText = condition == "leading-text" ? "Work details" : "";
        string html = leadingText + head + meta + "</head><body><table><tr><th>DownloadAddress</th><td>"
            + "<a href='https://drive.google.com/drive/folders/unresolved'>original</a><br>本体ミラー <a href='" + archive + "'>download</a>"
            + "</td></tr></table></body></html>";
        byte[] bytes = condition is "http" or "meta" or "leading-text" or "last-complete-meta" ? Encoding.GetEncoding("shift_jis").GetBytes(html) : Encoding.UTF8.GetBytes(html);
        if (condition == "bom") { bytes = [0xef, 0xbb, 0xbf, .. bytes]; }
        if (condition == "utf32") { bytes = [.. Encoding.UTF32.Preamble, .. Encoding.UTF32.GetBytes(html)]; }
        var gateway = new RecordingPlaylistUrlDownloadGateway(owned.RootDirectory);
        gateway.AddResponse(page, () =>
        {
            AppHttpResponse response = CreateHttpResponse(page, bytes, "text/html");
            if (condition is "bom" or "http" or "utf32")
            {
                (response.ContentHeaders.ContentType ?? throw new AssertFailedException()).CharSet = condition == "utf32" ? "utf-16" : "Shift_JIS";
            }
            return response;
        });
        byte[] body = [9, 4, 2];
        gateway.AddResponse(archive, () => CreateHttpResponse(archive, body, "application/octet-stream"));
        var workflow = new PlaylistUrlAcquisitionWorkflow(gateway, _ => { });
        PlaylistUrlDownloadResult result = await workflow.DownloadCandidateAsync(page);
        Assert.AreEqual(PlaylistUrlDownloadResultKind.Downloaded, result.Kind);
        CollectionAssert.AreEqual(new[] { page, archive }, gateway.RequestedUris.ToArray());
        Assert.AreEqual(1, gateway.OpenWriteCount); CollectionAssert.AreEqual(body, File.ReadAllBytes(result.FilePath));
    }

    /// <summary>後続タグが4 KiB境界や応答末尾で途切れても、先に完結したmetaと本体候補に従って保存します。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task DownloadCandidate_UsesCompletePrefixMetaAndKeepsCompletedCandidate(bool complete)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var owned = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var page = new Uri("https://manbow.nothing.sh/event/event.cgi?action=More_def&num=1&event=1");
        var archive = new Uri("https://files.example.test/body.zip");
        string html = BoundaryTruncatedManbowPage(archive, complete);
        var gateway = new RecordingPlaylistUrlDownloadGateway(owned.RootDirectory);
        gateway.AddResponse(page, () => CreateHttpResponse(page, Encoding.GetEncoding("shift_jis").GetBytes(html), "text/html"));
        byte[] body = [9, 4, 2];
        gateway.AddResponse(archive, () => CreateHttpResponse(archive, body, "application/octet-stream"));

        PlaylistUrlDownloadResult result = await new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }).DownloadCandidateAsync(page);

        Assert.AreEqual(PlaylistUrlDownloadResultKind.Downloaded, result.Kind);
        CollectionAssert.AreEqual(new[] { page, archive }, gateway.RequestedUris.ToArray());
        Assert.AreEqual(1, gateway.OpenWriteCount);
        CollectionAssert.AreEqual(body, File.ReadAllBytes(result.FilePath));
    }

    private static string BoundaryTruncatedManbowPage(Uri archive, bool complete)
    {
        string prefix = """
            <html><head><!-- <meta charset="utf-8"> --><script>const demo = '<meta charset="utf-8">';</script>
            <meta HTTP-EQUIV='Content-Type' content='text/html; charset="Shift_JIS"'></head><body>
            <table><tr><th>DownloadAddress</th><td><a href="https://drive.google.com/drive/mobile/folders/no?id=skip">本体</a><br>
            """;
        prefix += "本体ミラー <a href='" + archive.AbsoluteUri + "'>download</a></td></tr></table>";
        const string cut = "<a title=\"unfinished";
        int pad = 4096 - Encoding.GetEncoding("shift_jis").GetByteCount(prefix + cut);
        return prefix + new string(' ', pad) + cut + (complete ? "\">complete</a></body></html>" : "");
    }

    private static string UnfinishedManbowLink(Uri archive)
        => $"""<table><tr><th>Download Address</th><td>本体 <a href="{archive}""";

    /// <summary>venueとBMS SEARCHの純JSONをBOM・HTTP charset・既定のUTF-8で読み、リンク値の文字参照やタグのような記号を維持して最終URIから解決します。</summary>
    [TestMethod]
    [DataRow(false, "utf8")]
    [DataRow(true, "utf8")]
    [DataRow(true, "shiftjis")]
    [DataRow(false, "bom")]
    [DataRow(false, "declared")]
    public async Task DownloadCandidate_PureJsonUsesFinalUriAndPreservesLiteralValues(bool venue, string encoding)
    {
        using var owned = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var page = new Uri(venue ? "https://venue.bmssearch.net/source/7" : "https://bmssearch.net/bmses/source");
        var final = new Uri(venue ? "https://venue.bmssearch.net/work/42/" : "https://bmssearch.net/bmses/final/");
        string name = encoding == "declared" ? "Ã©" : "配布";
        string link = name + ".zip?from=entry&copy=1&raw=&copy;<meta>";
        string note = "<meta charset=Shift_JIS>" + (encoding == "declared" ? "" : " 日本語");
        var archive = new Uri(final, link);
        string json = venue
            ? JsonConvert.SerializeObject(new { number = 42, exhibition = new { alias = "work" }, note, downloadLinks = new[] { new { type = "CORE", downloadURL = link } } })
            : JsonConvert.SerializeObject(new { id = "final", note, downloads = new[] { new { url = link } } });
        var gateway = new RecordingPlaylistUrlDownloadGateway(owned.RootDirectory);
        gateway.AddResponse(page, () => CreateJsonEncodingResponse(page, final, json, encoding));
        byte[] body = [1, 3, 5, 7];
        gateway.AddResponse(archive, () => CreateHttpResponse(archive, body, "application/zip", "attachment; filename=actual.zip"));

        PlaylistUrlDownloadResult result = await new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }).DownloadCandidateAsync(page);

        Assert.AreEqual(PlaylistUrlDownloadResultKind.Downloaded, result.Kind);
        CollectionAssert.AreEqual(new[] { page.AbsoluteUri, archive.AbsoluteUri }, gateway.RequestedUris.Select(uri => uri.AbsoluteUri).ToArray());
        CollectionAssert.AreEqual(body, File.ReadAllBytes(result.FilePath));
    }

    private static AppHttpResponse CreateJsonEncodingResponse(Uri uri, Uri final, string json, string encoding, string contentType = "application/json")
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        byte[] body = encoding switch
        {
            "utf8" => Encoding.UTF8.GetBytes(json),
            "shiftjis" => Encoding.GetEncoding("shift_jis").GetBytes(json),
            "bom" => [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(json)],
            "declared" => Encoding.GetEncoding("windows-1252").GetBytes(json),
            _ => throw new AssertFailedException("未知のテスト入力 " + encoding)
        };
        AppHttpResponse response = CreateHttpResponse(uri, body, contentType, responseUri: final);
        (response.ContentHeaders.ContentType ?? throw new AssertFailedException()).CharSet = encoding switch
        {
            "bom" or "shiftjis" => "Shift_JIS",
            "declared" => "windows-1252",
            _ => null
        };
        return response;
    }

    /// <summary>共有ページ型のURLでもバイナリの添付実体は保存し、同じ添付名が付いたHTMLは保存しません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DownloadCandidate_KnownSharedAddressUsesExplicitFileResponseOnly(bool html)
    {
        using var owned = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var page = new Uri("https://www.mediafire.com/file/A1/package.zip/file");
        var final = new Uri("https://www.mediafire.com/file/A1/landing");
        byte[] body = html ? "<html><body>Not a package</body></html>"u8.ToArray() : [0x50, 0x4b, 0x03, 0x04, 5];
        var gateway = new RecordingPlaylistUrlDownloadGateway(owned.RootDirectory);
        gateway.AddResponse(page, () => CreateHttpResponse(page, body, html ? "text/html" : "application/zip", "attachment; filename=actual.zip", responseUri: final));

        PlaylistUrlDownloadResult result = await new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }).DownloadCandidateAsync(page);

        Assert.AreEqual(html ? PlaylistUrlDownloadResultKind.BrowserFallback : PlaylistUrlDownloadResultKind.Downloaded, result.Kind);
        CollectionAssert.AreEqual(new[] { page }, gateway.RequestedUris.ToArray());
        Assert.AreEqual(html ? 0 : 1, gateway.OpenWriteCount);
        if (!html)
        {
            Assert.AreEqual("actual.zip", Path.GetFileName(result.FilePath));
            CollectionAssert.AreEqual(body, File.ReadAllBytes(result.FilePath));
        }
    }

    /// <summary>ファイル名を応答URIのパスから判定し、クエリ値やフラグメントの見かけの拡張子では採用しません。</summary>
    [TestMethod]
    [DataRow("https://author.example/index.html?download=body.zip#run", true)]
    [DataRow("https://author.example/index.htm?download=body.zip", true)]
    [DataRow("https://author.example/folder/?download=body.zip", true)]
    [DataRow("https://author.example/body.zip?download=index.html#dir/", false)]
    public async Task DownloadCandidate_ClassifiesInitialAddressByPath(string address, bool browser)
    {
        using var owned = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var uri = new Uri(address);
        Uri requested = PlaylistUrlAcquisitionWorkflow.NormalizeCollectionRequest(uri);
        var gateway = new RecordingPlaylistUrlDownloadGateway(owned.RootDirectory);
        byte[] body = [9, 8, 7];
        gateway.AddResponse(requested, () => CreateHttpResponse(requested, body, "application/zip"));

        PlaylistUrlDownloadResult result = await new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }).DownloadCandidateAsync(uri);

        Assert.AreEqual(browser ? PlaylistUrlDownloadResultKind.BrowserFallback : PlaylistUrlDownloadResultKind.Downloaded, result.Kind);
        CollectionAssert.AreEqual(new[] { requested }, gateway.RequestedUris.ToArray());
        if (!browser)
        {
            CollectionAssert.AreEqual(body, File.ReadAllBytes(result.FilePath));
        }
    }
    /// <summary>63件目の配布ページでFTPしかなければ失敗し、64件目で探索枠が尽きた場合は単体の元URL代替・一括の要ブラウザーになります。</summary>
    [TestMethod]
    [DataRow(62, false)]
    [DataRow(62, true)]
    [DataRow(63, false)]
    [DataRow(63, true)]
    public async Task WorkspaceUnsupportedSchemePage_UsesRemainingCandidateBudget(int emptyCount, bool bulk)
    {
        using var owned = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var original = new Uri("https://bmssearch.net/bmses/root#original");
        var root = new Uri("https://bmssearch.net/bmses/root");
        var last = new Uri("https://bmssearch.net/bmses/last");
        Uri[] children = [.. Enumerable.Range(0, emptyCount).Select(i => new Uri($"https://bmssearch.net/bmses/empty-{i}")), last];
        var downloads = children.Select(uri => new { type = "CORE", url = uri.AbsoluteUri });
        string html = "<script type='application/json'>" + JsonConvert.SerializeObject(new { id = "root", downloads }) + "</script>";
        var gateway = new RecordingPlaylistUrlDownloadGateway(owned.RootDirectory)
        {
            ResponseFactory = uri => CreateHttpResponse(uri, Encoding.UTF8.GetBytes(uri == root ? html : uri == last
                ? "<a href='ftp://files.example.test/body.zip'>本体</a>" : "<html></html>"), "text/html")
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        var browser = new List<Uri>();
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new PlaylistUrlAcquisitionOptionsSnapshot { AutoInstall = true, ScanBmsFilesOnStartup = true },
            acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }),
            installSink: _ => throw new AssertFailedException("未解決の配布ページを導入しました"),
            browserSink: browser.Add, dialogService: dialogs);

        bool exhausted = emptyCount == 63;
        if (bulk)
        {
            await workspace.RunPlaylistUrlBatchAsync([original], isDiffUrl: false);
            Assert.AreEqual(string.Format(Resources.Msg_SelectedPlaylistUrlDownloadResult, 1, 0, exhausted ? 1 : 0, 0, 0, exhausted ? 0 : 1, 0),
                dialogs.Messages.Single().MessageBoxText);
        }
        else { await workspace.RunSinglePlaylistUrlAsync(original); }

        CollectionAssert.AreEqual(!bulk && exhausted ? new[] { original.AbsoluteUri } : Array.Empty<string>(), browser.Select(uri => uri.AbsoluteUri).ToArray());
        Uri[] expected = [root, .. children];
        CollectionAssert.AreEqual(expected, gateway.RequestedUris.ToArray());
        Assert.AreEqual(0, gateway.OpenWriteCount);
    }

    /// <summary>確定できない共有ページを単体では元URLで開き、一括ではブラウザー対象だけに集計します。hrefが未終端のHTMLとコメントだけの応答のどちらも導入へ渡しません。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task WorkspaceUnresolvedSharedPage_UsesExistingBrowserFallback(bool bulk, bool commentOnly)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var owned = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var page = new Uri("https://manbow.nothing.sh/event/event.cgi?action=More_def&num=1&event=1#original");
        Uri requested = PlaylistUrlAcquisitionWorkflow.NormalizeCollectionRequest(page);
        var final = new Uri("https://manbow.nothing.sh/event/event.cgi?action=More_def&num=2&event=1");
        var partial = new Uri("https://files.example.test/partial.zip");
        byte[] body = commentOnly ? "<!-- maintenance -->"u8.ToArray()
            : Encoding.UTF8.GetBytes(UnfinishedManbowLink(partial));
        var gateway = new RecordingPlaylistUrlDownloadGateway(owned.RootDirectory);
        gateway.AddResponse(requested, () => CreateHttpResponse(requested, body, "text/html", responseUri: final));
        var dialogs = new RecordingPlaylistUrlDialogService();
        var browser = new List<Uri>();
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new PlaylistUrlAcquisitionOptionsSnapshot { AutoInstall = true, ScanBmsFilesOnStartup = true },
            acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }),
            installSink: _ => throw new AssertFailedException("不完全なページを導入しました。"),
            browserSink: browser.Add, dialogService: dialogs);

        if (bulk)
        {
            await workspace.RunPlaylistUrlBatchAsync([page], isDiffUrl: false);
            string expected = string.Format(Resources.Msg_SelectedPlaylistUrlDownloadResult, 1, 0, 1, 0, 0, 0, 0);
            Assert.AreEqual(expected, dialogs.Messages.Single().MessageBoxText);
        }
        else
        {
            await workspace.RunSinglePlaylistUrlAsync(page);
        }

        CollectionAssert.AreEqual(bulk ? Array.Empty<string>() : new[] { page.AbsoluteUri }, browser.Select(uri => uri.AbsoluteUri).ToArray());
        CollectionAssert.AreEqual(new[] { requested.AbsoluteUri }, gateway.RequestedUris.Select(uri => uri.AbsoluteUri).ToArray());
        Assert.AreEqual(0, gateway.OpenWriteCount);
    }

}
