using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.ViewModels;
using Ribbit.Net;
using static BeMusicSeeker.TestSupport.Components.PlaylistUrlOwnershipTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaylistUrlAcquisitionOwnershipTests
{
    /// <summary>選択行と表の通常入口で明細曲名から実MD5の差分へ進み、その実TITLEで本体を順位付けし、実際の音源配置が成立した本体に差分を導入します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [DoNotParallelize]
    public async Task CollectionGeneralHtml_UsesEntryTitleForTheChartAndAcquiredTitleForItsBody(bool wholeTable)
    {
        const string listedTitle = "Listed Work";
        const string acquiredTitle = "Actual Work";
        const string requiredAudio = "needed.wav";
        byte[] chart = CollectionChartBytes(acquiredTitle, requiredAudio, 3);
        byte[] suitableBody = CollectionChartBytes(acquiredTitle, requiredAudio, 1);
        byte[] unrelatedBody = CollectionChartBytes(acquiredTitle, "other.wav", 2);
        string md5 = Convert.ToHexStringLower(MD5.HashData(chart));
        Uri page = new("https://author.invalid/works");
        Uri chartUri = new(page, "chart.zip");
        Uri insufficientUri = new(page, "insufficient.zip");
        Uri bodyUri = new(page, "body.zip");
        string decoys = string.Concat(Enumerable.Range(1, 8).Select(index => $"""<p><a href="/other-{index}.zip">Download 差分</a></p>"""));
        string html = decoys + $"""
            <p>{listedTitle} 追加 <a href="/bga.zip">Download</a></p>
            <p><a href="/chart.zip">{listedTitle}</a></p>
            <p>{listedTitle} 本体 <a href="/listed-body.zip">Download</a></p>
            <p>{acquiredTitle} 本体 <a href="/insufficient.zip">Download</a></p>
            <p>{acquiredTitle} 本体 <a href="/body.zip">Download</a></p>
            """;

        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, false, false);
        await fixture.InitializeAsync();
        string staging = TempDirectoryPublisher.Get("collection-general-html");
        try
        {
            var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
            gateway.AddResponse(page, () => CreateGeneralDistributionResponse(page, System.Text.Encoding.UTF8.GetBytes(html), "text/html"));
            void AddArchive(Uri uri, byte[] archive)
                => gateway.AddResponse(uri, () => CreateGeneralDistributionResponse(uri, archive, "application/zip"));
            AddArchive(chartUri, CollectionZip(("Earlier/wrong.bms", unrelatedBody), ("Earlier/other.wav", [8]), ("Work/wanted.bms", chart)));
            AddArchive(insufficientUri, CollectionZip(("Wrong/wrong.bms", unrelatedBody), ("Wrong/other.wav", [4])));
            AddArchive(bodyUri, CollectionZip(("Work/body.bms", suitableBody), ("Work/" + requiredAudio, [7, 3, 1])));

            var dialogs = new RecordingPlaylistUrlDialogService();
            BMSPlaylist? store = null;
            PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
                () => new PlaylistUrlAcquisitionOptionsSnapshot { EnabledCollectionSources = ["Urls"], CollectionConcurrency = 1 },
                new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), dialogService: dialogs, captureStore: value => store = value,
                library: fixture.Library, collectionAdmission: fixture.Owner.AdmitPlaylistCollection);
            BMSTableEntry entry = CreatePlaylistEntry(md5, diffUrl: page.AbsoluteUri);
            entry.title = listedTitle;
            Func<Task> start;
            if (wholeTable)
            {
                var table = new BMSTable { playlist_id = 63, name = "作品一覧", is_bmt_output = false, entries = [entry] };
                (store ?? throw new AssertFailedException("表のストアがありません。")).BMSTables.Add(table);
                start = () => workspace.RunUnownedPlaylistAcquisitionAsync([table], collectAutomatically: true);
            }
            else
            {
                PlaylistDetailRow row = new PlaylistDetailSourceRow(entry, resolvedChart: null).CreateViewRow();
                start = () => workspace.RunPlaylistExternalPackageLookupAsync([row]);
            }
            await RunGeneralDistributionCaseAsync(workspace, start);

            CollectionAssert.AreEqual(new[] { page, chartUri, insufficientUri, bodyUri }, gateway.RequestedUris);
            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            string installed = fixture.Library.BmsCharts.Single(item => item.Md5 == md5).Path;
            string installedFolder = Path.GetDirectoryName(installed) ?? throw new AssertFailedException("導入先がありません。");
            CollectionAssert.AreEqual(chart, File.ReadAllBytes(installed));
            CollectionAssert.AreEqual(suitableBody, File.ReadAllBytes(Path.Combine(installedFolder, "body.bms")));
            CollectionAssert.AreEqual(new byte[] { 7, 3, 1 }, File.ReadAllBytes(Path.Combine(installedFolder, requiredAudio)));
            Assert.IsEmpty(Directory.EnumerateFileSystemEntries(staging));
        }
        finally { TempDirectoryPublisher.TryDeleteManagedPath(staging); }
    }

    /// <summary>一般HTMLで先に掲載され高得点の追加BGAでも、通常の配布2件の実MD5がいずれも不一致だった後にだけ取得して実導入します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public async Task CollectionGeneralHtml_UsesMatchingAdditionalBgaAfterNormalPackagesMismatch()
    {
        const string title = "BGA Work";
        const string soundName = "included.wav";
        byte[] selected = CollectionChartBytes(title, soundName, 3);
        byte[] sound = [9, 2, 4];
        string md5 = Convert.ToHexStringLower(MD5.HashData(selected));
        var origin = new Uri("https://author.invalid/works");
        var first = new Uri(origin, "normal-1.zip");
        var second = new Uri(origin, "normal-2.zip");
        var additional = new Uri(origin, "extra.zip");
        string html = $"""
            <p>{title} 追加BGA <a href="/extra.zip">Download</a></p>
            <p><a href="/normal-1.zip">本体</a></p>
            <p><a href="/normal-2.zip">ミラー</a></p>
            """;

        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, false, false);
        await fixture.InitializeAsync();
        string staging = TempDirectoryPublisher.Get("collection-general-bga");
        try
        {
            var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
            gateway.AddResponse(origin, () => CreateGeneralDistributionResponse(origin, System.Text.Encoding.UTF8.GetBytes(html), "text/html"));
            AddArchive(first, "Normal 1", CollectionChartBytes(title, soundName, 1));
            AddArchive(second, "Normal 2", CollectionChartBytes(title, soundName, 2));
            AddArchive(additional, "Additional", selected);
            PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
                () => new PlaylistUrlAcquisitionOptionsSnapshot { EnabledCollectionSources = ["Urls"], CollectionConcurrency = 1 },
                new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), dialogService: new RecordingPlaylistUrlDialogService(),
                library: fixture.Library, collectionAdmission: fixture.Owner.AdmitPlaylistCollection);
            BMSTableEntry entry = CreatePlaylistEntry(md5, origin.AbsoluteUri);
            entry.title = title;
            PlaylistDetailRow row = new PlaylistDetailSourceRow(entry, resolvedChart: null).CreateViewRow();

            await RunGeneralDistributionCaseAsync(workspace, () => workspace.RunPlaylistExternalPackageLookupAsync([row]));

            CollectionAssert.AreEqual(new[] { origin, first, second, additional }, gateway.RequestedUris);
            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            string installed = fixture.Library.BmsCharts.Single(item => item.Md5 == md5).Path;
            string installedFolder = Path.GetDirectoryName(installed) ?? throw new AssertFailedException("導入先がありません。");
            CollectionAssert.AreEqual(selected, File.ReadAllBytes(installed));
            CollectionAssert.AreEqual(sound, File.ReadAllBytes(Path.Combine(installedFolder, soundName)));
            Assert.IsEmpty(Directory.EnumerateFileSystemEntries(staging));

            void AddArchive(Uri uri, string folder, byte[] chart)
            {
                byte[] archive = CollectionZip(($"{folder}/chart.bms", chart), ($"{folder}/{soundName}", sound));
                gateway.AddResponse(uri, () => CreateGeneralDistributionResponse(uri, archive, "application/zip"));
            }
        }
        finally { TempDirectoryPublisher.TryDeleteManagedPath(staging); }
    }

    /// <summary>有効MD5の非依存の手動取得だけが一般候補を読み、実MD5の不一致は単体では元URL、一括では由来に応じた従来分類へ進みます。</summary>
    [TestMethod]
    [DataRow("allowed")]
    [DataRow("no-md5")]
    [DataRow("invalid-md5")]
    [DataRow("dependency")]
    [DataRow("single-mismatch")]
    [DataRow("batch-inferred")]
    [DataRow("batch-explicit")]
    [DataRow("batch-transport")]
    [DoNotParallelize]
    public async Task ManualGeneralHtml_ChecksEligibilityAndClassifiesMismatchByOrigin(string condition)
    {
        const string title = "Wanted Manual";
        byte[] chart = CollectionChartBytes(title, "tone.wav", 3);
        byte[] otherChart = CollectionChartBytes("Other", "tone.wav", 1);
        string md5 = Convert.ToHexStringLower(MD5.HashData(chart));
        Uri author = new("https://author.invalid/works");
        Uri explicitPage = new("https://bmssearch.net/bmses/work");
        Uri file = new("https://files.invalid/opaque");
        bool batch = condition.StartsWith("batch-", StringComparison.Ordinal);
        bool allowsGeneral = condition is not ("no-md5" or "invalid-md5" or "dependency");
        bool downloaded = condition == "allowed";
        Uri root = condition == "batch-explicit" ? explicitPage : author;
        Uri rowUrl = new(root, "#original");
        string html = batch ? $"""<p><a href="{explicitPage}">{title}</a></p>"""
            : $"""<p><a href="{file}">{title}</a></p>""";
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, true, false);
        fixture.Options = fixture.CreateOptions(enabled: true, deleteSource: false, keepNewPending: false);
        await fixture.InitializeAsync();
        string staging = TempDirectoryPublisher.Get("manual-general-html");
        try
        {
            var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
            if (root == author)
            {
                gateway.AddResponse(author, () => CreateGeneralDistributionResponse(author, System.Text.Encoding.UTF8.GetBytes(html), "text/html"));
            }
            if (batch)
            {
                const string page = """
                    <script type="application/json">{"id":"work","downloads":[
                    {"type":"DIFF","url":"https://files.invalid/decoy.zip"},
                    {"type":"CORE","url":"https://files.invalid/opaque"}]}</script>
                    """;
                gateway.AddResponse(explicitPage, () => CreateGeneralDistributionResponse(explicitPage, System.Text.Encoding.UTF8.GetBytes(page), "text/html"));
            }
            if (allowsGeneral)
            {
                byte[] archive = CollectionZip(("Work/manual.bms", downloaded ? chart : otherChart), ("Work/tone.wav", [2]));
                gateway.AddResponse(file, () => condition == "batch-transport"
                    ? throw new HttpRequestException("差替え先の通信失敗", null, HttpStatusCode.ServiceUnavailable)
                    : CreateGeneralDistributionResponse(file, archive, "application/zip", "manual.zip"));
            }
            var browsers = new List<Uri>();
            var dialogs = new RecordingPlaylistUrlDialogService();
            PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
                () => new PlaylistUrlAcquisitionOptionsSnapshot
                {
                    AutoInstall = true,
                    ScanBmsFilesOnStartup = true,
                    ManualImportConcurrency = 1
                },
                new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), browserSink: browsers.Add,
                ownedInstallSink: fixture.Owner.TryEnqueue, dialogService: dialogs, installCompletion: fixture.Owner.WaitForIdleAsync,
                library: fixture.Library, manualInstall: fixture.Owner.CreatePlaylistManualInstallSession);

            // 既存の明細は末尾LF付きの値を読めるため、手動入口でも厳密な32桁の条件を確認します。
            string entryMd5 = condition switch { "no-md5" => string.Empty, "invalid-md5" => md5 + "\n", _ => md5 };
            BMSTableEntry entry = CreatePlaylistEntry(entryMd5, rowUrl.AbsoluteUri,
                condition == "dependency" ? "https://files.invalid/depends.bms" : null);
            entry.title = title;
            PlaylistDetailRow row = new PlaylistDetailSourceRow(entry, resolvedChart: null).CreateViewRow();
            await RunGeneralDistributionCaseAsync(workspace, () => batch
                ? workspace.RunPlaylistUrlActionAsync([row, row], isDiffUrl: false)
                : workspace.RunSinglePlaylistUrlAsync(row, isDiffUrl: false));

            Uri[] expectedRequests = condition switch
            {
                "batch-explicit" => [explicitPage, file],
                "batch-inferred" or "batch-transport" => [author, explicitPage, file],
                "allowed" or "single-mismatch" => [author, file],
                _ => [author]
            };
            CollectionAssert.AreEqual(expectedRequests, gateway.RequestedUris);
            CollectionAssert.AreEqual(batch || downloaded ? Array.Empty<Uri>() : new[] { rowUrl }, browsers);
            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            Assert.AreEqual(downloaded, fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(md5));
            Assert.IsFalse(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(Convert.ToHexStringLower(MD5.HashData(otherChart))));
            if (batch)
            {
                int fallback = condition == "batch-inferred" ? 1 : 0;
                Assert.AreEqual(string.Format(Resources.Msg_SelectedPlaylistUrlDownloadResult, 1, 0, fallback, 0, 0, 1 - fallback, 0),
                    dialogs.Messages.Single().MessageBoxText);
            }
            Assert.IsEmpty(Directory.EnumerateFileSystemEntries(staging));
        }
        finally { TempDirectoryPublisher.TryDeleteManagedPath(staging); }
    }

    private static AppHttpResponse CreateGeneralDistributionResponse(Uri uri, byte[] contents, string mediaType, string? fileName = null)
    {
        var response = new HttpResponseMessage { Content = new ByteArrayContent(contents) };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        if (fileName != null)
        {
            response.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = fileName };
        }
        return new AppHttpResponse(uri, response, new MemoryStream(contents, writable: false));
    }

    private async Task RunGeneralDistributionCaseAsync(PlaylistWorkspaceViewModel workspace, Func<Task> start)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        using CancellationTokenRegistration stop = deadline.Token.Register(workspace.RequestPlaylistUrlShutdown);
        await start();
        deadline.Token.ThrowIfCancellationRequested();
    }
}
