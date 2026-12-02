using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;
using Ribbit.Net;
using static BeMusicSeeker.TestSupport.Components.PlaylistUrlOwnershipTestSupport;

namespace BeMusicSeeker.Tests;


/// <summary>URLの取得判断と実workspaceから導入・表示への配送、受理されなかった入力の回収を確認します。</summary>
/// <remarks>取得は応答portで固定し、転送とpath caseの代表では実HTTPも使います。実stagingを使い、Windowとcompiled購読の接続はMainWindowの代表へ分担します。所有移転の代表では実ownerを、保留の代表では実推定・SQLite・FSまで通します。</remarks>
[TestClass]
[TestCategory("Windows.Shell")]
public sealed partial class PlaylistUrlAcquisitionOwnershipTests
{
    // MSTestが各ケースの実行前に必ず注入します。
    public TestContext TestContext { get; set; } = null!;

    private readonly List<PlaylistWorkspaceTestPorts.OwnedPlaylistStore> ownedPlaylistStores = [];
    // インスタンスはcaseごとに分かれ、未回収TaskとDBを次caseの所有へ移しません。
    private readonly List<Task> ownedHttpTasks = [];

    /// <summary>methodのcleanupで残った元HTTP処理がすべて終端した場合だけDBを回収します。外側で期限を更新して待ち直しません。</summary>
    [TestCleanup]
    public void CleanupOwnedPlaylistStores()
    {
        Assert.IsFalse(ownedHttpTasks.Any(task => !task.IsCompleted),
            "HTTP所有処理が未回収のため、依存するplaylist DBを保持します。");
        var failures = new List<Exception>();
        for (int index = ownedPlaylistStores.Count - 1; index >= 0; index--)
        {
            try { ownedPlaylistStores[index].Dispose(); }
            catch (Exception failure) { failures.Add(failure); }
        }
        if (failures.Count > 0) { throw new AggregateException(failures); }
        ownedPlaylistStores.Clear();
        ownedHttpTasks.Clear();
    }

    /// <summary>呼出し元と同じDB所有者でテスト対象と保存入力を準備します。</summary>
    /// <param name="databaseScope">同じappが使うプレイリストのDB所有者。</param>
    private PlaylistWorkspaceViewModel CreateWorkspace(ApplicationDatabaseScope databaseScope,
        Action<Action> dispatch,
        Func<PlaylistUrlAcquisitionOptionsSnapshot>? optionsProvider = null,
        PlaylistUrlAcquisitionWorkflow? acquisitionWorkflow = null,
        Func<IReadOnlyList<string>, bool>? installSink = null,
        Action<Uri>? browserSink = null,
        Action? treeExpansionSink = null,
        IUiDialogService? dialogService = null,
        Func<Action, Task>? presentationScheduler = null,
        Func<Task>? installCompletion = null, Action<BMSPlaylist>? captureStore = null,
        Func<DroppedInstallBatchRequest, bool>? ownedInstallSink = null,
        BMSLibrary? library = null, Func<BMSLibrary, IPlaylistCollectionInstallSession>? collectionInstall = null)
    {
        PlaylistWorkspaceTestPorts.OwnedPlaylistStore ownedPlaylistStore =
            PlaylistWorkspaceTestPorts.CreateOwnedPlaylistStore(databaseScope);
        ownedPlaylistStores.Add(ownedPlaylistStore);
        captureStore?.Invoke(ownedPlaylistStore.Store);
        Func<Action, Task> urlPresentationScheduler = presentationScheduler
            ?? (action =>
            {
                dispatch(action);
                return Task.CompletedTask;
            });
        Action actualTreeExpansionSink = treeExpansionSink ?? PlaylistWorkspaceTestPorts.PlaylistUrlInstallTreeExpansionSink;
        var workspace = new PlaylistWorkspaceViewModel(
            dispatch,
            new MainChartListViewModel(action => action()),
            new PlaylistDetailBuildState(),
            new PlaylistDetailViewState(),
            _ => { },
            _ => { },
            () => new CustomFolderOutputSettingsSnapshot(),
            acquisitionWorkflow ?? PlaylistWorkspaceFixturePorts.CreateUrlAcquisitionWorkflow(),
            PlaylistWorkspaceFixturePorts.CreateExternalPackageLookupService(),
            optionsProvider ?? PlaylistWorkspaceFixturePorts.UrlAcquisitionOptionsProvider,
            ownedInstallSink ?? (installSink == null ? PlaylistWorkspaceFixturePorts.PlaylistUrlInstallSink : request => installSink(Array.AsReadOnly(request.Paths))),
            browserSink ?? PlaylistWorkspaceFixturePorts.PlaylistUrlBrowserOpenSink,
            PlaylistWorkspaceFixturePorts.ExternalPlaylistImportWarningLog,
            PlaylistWorkspaceFixturePorts.ExternalPlaylistImportInfoLog,
            PlaylistWorkspaceFixturePorts.BeatorajaTableUrlImportWarningLog,
            PlaylistWorkspaceFixturePorts.BeatorajaTableUrlImportInfoLog,
            PlaylistWorkspaceFixturePorts.PlaylistSummaryColumnSettingsStore,
            PlaylistWorkspaceFixturePorts.PlaylistSummaryBmtSortCoordinator,
            PlaylistWorkspaceFixturePorts.KeywordSearchHistorySettingsStore,
            PlaylistWorkspaceFixturePorts.KeywordSearchFavoritesSettingsStore,
            () => ownedPlaylistStore.Store,
            PlaylistWorkspaceFixturePorts.PlaylistPropertySaveService,
            () => library!,
            () => null!,
            _ => { },
            new ObservableCollection<BMSTable>(),
            (_, _) => false,
            () => true,
            () => MainViewUpdateMode.FolderFilterSelected,
            () => Task.CompletedTask,
            () => false,
            () => { },
            _ => { },
            (exception, message) => { }, (_, _) => false, (_, _) => false, urlPresentationScheduler, PlaylistWorkspaceFixturePorts.PlaylistRestoreUiThreadCheck, dialogService ?? UndeclaredDialogs.Create(), playlistUrlInstallCompletionProvider: installCompletion, playlistCollectionInstallSessionFactory: collectionInstall);
        workspace.PlaylistUrlInstallTreeExpansionRequested += actualTreeExpansionSink;
        return workspace;
    }


    /// <summary>並列1で実ZIPから同梱の選択A/Bを一回で取得・実導入し、誤った表のdata_urlで先に完読したZIPを、後続の配布ページから一度だけ検査し、別作品とBの個別要求を除きます。全体自動導入OFFでも配置と所持を確定します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public async Task CollectionSelectedRows_InstallTheActualSelectedChartsFromOneArchive()
    {
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, false, false);
        await fixture.InitializeAsync();
        byte[] chartA = Encoding.ASCII.GetBytes("#TITLE Collection Song\n#ARTIST Test\n#BPM 120\n#PLAYLEVEL 1\n#WAV01 unique.wav\n#00111:01\n");
        byte[] chartB = Encoding.ASCII.GetBytes("#TITLE Collection Song\n#ARTIST Test\n#BPM 120\n#PLAYLEVEL 2\n#WAV01 unique.wav\n#00111:01\n");
        byte[] unrelated = Encoding.ASCII.GetBytes("#TITLE Other Work\n#ARTIST Test\n#BPM 121\n#PLAYLEVEL 3\n#WAV01 secondary.wav\n#00111:01\n");
        string a = Convert.ToHexStringLower(MD5.HashData(chartA));
        string b = Convert.ToHexStringLower(MD5.HashData(chartB));
        string x = Convert.ToHexStringLower(MD5.HashData(unrelated));
        byte[] bytes = CollectionZip(
            ("Collection Song/picked-a.bms", chartA),
            ("Collection Song/picked-b.bms", chartB),
            ("Collection Song/unique.wav", [1]),
            ("Other Work/unrelated.bms", unrelated),
            ("Other Work/secondary.wav", [2]));
        string staging = TempDirectoryPublisher.Get("collection-integration-test");
        try
        {
            Uri uri = new("https://download.mediafire.com/files/collection.zip");
            Uri author = new("https://table.invalid/author");
            Uri header = new("https://table.invalid/header");
            Uri distribution = new("https://www.mediafire.com/file/test/collection");
            var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
            var reads = new List<long>();
            gateway.AddResponse(uri, () => new AppHttpResponse(uri, new CollectionResponseBody(bytes, reads.Add)));
            void AddPage(Uri page, string text, string mediaType)
            {
                gateway.AddResponse(page, () => new AppHttpResponse(page,
                    new HttpResponseMessage { Content = new StringContent(text, Encoding.UTF8, mediaType) }, new MemoryStream(Encoding.UTF8.GetBytes(text))));
            }
            AddPage(author, "<meta name='bmstable' content='header'>", "text/html");
            AddPage(header, "{\"data_url\":\"" + uri.AbsoluteUri + "\"}", "application/json");
            AddPage(distribution, "<a id='downloadButton' href='" + uri.AbsoluteUri + "'>Download</a>", "text/html");
            var session = new RecordingCollectionSession(fixture.Owner.CreatePlaylistCollectionSession(fixture.Library));
            var dialogs = new RecordingPlaylistUrlDialogService();
            PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
                () => new PlaylistUrlAcquisitionOptionsSnapshot { EnabledCollectionSources = ["Urls"], CollectionConcurrency = 1 },
                new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }),
                installSink: _ => throw new AssertFailedException("手動取得の導入入口を通りました。"),
                dialogService: dialogs,
                library: fixture.Library, collectionInstall: _ => session);
            Assert.IsFalse(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(a));
            Assert.IsFalse(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(b));
            PlaylistDetailRow authorRow = new PlaylistDetailSourceRow(CreatePlaylistEntry(a, author.AbsoluteUri), resolvedChart: null).CreateViewRow();
            PlaylistDetailRow rowA = new PlaylistDetailSourceRow(CreatePlaylistEntry(a, distribution.AbsoluteUri), resolvedChart: null).CreateViewRow();
            PlaylistDetailRow rowB = new PlaylistDetailSourceRow(CreatePlaylistEntry(b, "https://files.invalid/not-required.zip"), resolvedChart: null).CreateViewRow();

            await workspace.RunPlaylistExternalPackageLookupAsync([authorRow, rowA, rowB]);
            await fixture.Owner.WaitForIdleAsync();

            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            Assert.IsTrue(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(a));
            Assert.IsTrue(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(b));
            Assert.IsFalse(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(x));
            CollectionAssert.AreEqual(new[] { author, header, uri, distribution }, gateway.RequestedUris);
            CollectionAssert.AreEqual(new[] { "collection.zip" }, session.InspectionNames);
            CollectionAssert.AreEqual(new[] { bytes.LongLength }, reads);
            string installedA = Directory.GetFiles(fixture.LibraryRoot, "picked-a.bms", SearchOption.AllDirectories).Single();
            string installedB = Directory.GetFiles(fixture.LibraryRoot, "picked-b.bms", SearchOption.AllDirectories).Single();
            CollectionAssert.AreEqual(chartA, File.ReadAllBytes(installedA));
            CollectionAssert.AreEqual(chartB, File.ReadAllBytes(installedB));
            CollectionAssert.AreEqual(new byte[] { 1 }, File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(installedA)!, "unique.wav")));
            Assert.IsEmpty(Directory.GetFiles(fixture.LibraryRoot, "unrelated.bms", SearchOption.AllDirectories));
            Assert.IsFalse(File.Exists(Path.Combine(staging, "collection.zip")));
            Assert.AreEqual(string.Format(BeMusicSeeker.Properties.Resources.Msg_PlaylistCollectionResult, 2, 0, 2, 0, 0, 0),
                dialogs.Messages.Single().MessageBoxText);
        }
        finally
        {
            Directory.Delete(staging, recursive: true);
        }
    }

    /// <summary>同じ最終URIのZIPを無名の表データまたは単体譜面名と書庫名の二つの入口から参照します。先後にかかわらず正しい名前で一度展開し、他方の選択譜面はその後続候補から導入します。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    [DoNotParallelize]
    public async Task CollectionRedirectedArchive_UsesEachEntranceNameAndTransfersOneBody(bool document, bool archiveFirst)
    {
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, false, false);
        await fixture.InitializeAsync();
        byte[] a = CollectionChartBytes("Fallback work", "fallback.wav", 3);
        byte[] b = CollectionChartBytes("Archive work", "archive.wav", 4);
        string md5A = Convert.ToHexStringLower(MD5.HashData(a));
        string md5B = Convert.ToHexStringLower(MD5.HashData(b));
        byte[] archive = CollectionZip(("Archive/archive.bms", b), ("Archive/archive.wav", [1]));
        byte[] fallback = CollectionZip(("Fallback/fallback.bms", a), ("Fallback/fallback.wav", [2]));
        string staging = TempDirectoryPublisher.Get("collection-alias-test");
        try
        {
            Uri final = new("https://cdn.invalid/download");
            Uri first = new(document ? "https://table.invalid/data" : "https://files.invalid/wrong.bms");
            Uri correct = new("https://files.invalid/right.zip");
            Uri author = new("https://table.invalid/author");
            Uri header = new("https://table.invalid/header");
            Uri alternative = new("https://files.invalid/fallback.zip");
            var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
            var reads = new List<long>();
            void Add(Uri requested, Uri destination, byte[] bytes, string type, Action<long>? closed = null)
            {
                gateway.AddResponse(requested, () =>
                {
                    var message = new HttpResponseMessage { RequestMessage = new HttpRequestMessage(HttpMethod.Get, destination), Content = new ByteArrayContent(bytes) };
                    message.Content.Headers.ContentType = new(type);
                    return new AppHttpResponse(requested, message, new CollectionResponseBody(bytes, closed));
                });
            }
            Add(first, final, archive, "application/octet-stream", reads.Add);
            Add(correct, final, archive, "application/octet-stream", reads.Add);
            Add(alternative, alternative, fallback, "application/zip");
            Add(author, author, Encoding.UTF8.GetBytes("<meta name='bmstable' content='header'>"), "text/html");
            Add(header, header, Encoding.UTF8.GetBytes("{\"data_url\":\"data\"}"), "application/json");
            var session = new RecordingCollectionSession(fixture.Owner.CreatePlaylistCollectionSession(fixture.Library));
            var dialogs = new RecordingPlaylistUrlDialogService();
            PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
                () => new PlaylistUrlAcquisitionOptionsSnapshot { EnabledCollectionSources = ["Urls"], CollectionConcurrency = 1 },
                new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), dialogService: dialogs,
                library: fixture.Library, collectionInstall: _ => session);
            static PlaylistDetailRow Row(string md5, Uri uri) => new PlaylistDetailSourceRow(CreatePlaylistEntry(md5, uri.AbsoluteUri), resolvedChart: null).CreateViewRow();
            PlaylistDetailRow other = Row(md5A, document ? author : first);
            PlaylistDetailRow next = Row(md5A, alternative);
            PlaylistDetailRow file = Row(md5B, correct);
            await workspace.RunPlaylistExternalPackageLookupAsync(archiveFirst ? [file, other, next] : [other, next, file])
                .WaitAsync(TestContext.CancellationToken);
            await fixture.Owner.WaitForIdleAsync();

            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            int otherRequest = gateway.RequestedUris.IndexOf(first), archiveRequest = gateway.RequestedUris.IndexOf(correct);
            Assert.IsTrue(otherRequest >= 0 && archiveRequest >= 0);
            Assert.AreEqual(archiveFirst, archiveRequest < otherRequest);
            Assert.AreEqual(1, reads.Count(count => count == archive.LongLength));
            Assert.AreEqual(archive.LongLength, reads.Sum());
            Assert.AreEqual(1, session.InspectionNames.Count(name => name == "right.zip"));
            Assert.IsTrue(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(md5A));
            Assert.IsTrue(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(md5B));
            CollectionAssert.AreEqual(a, File.ReadAllBytes(Directory.GetFiles(fixture.LibraryRoot, "fallback.bms", SearchOption.AllDirectories).Single()));
            CollectionAssert.AreEqual(b, File.ReadAllBytes(Directory.GetFiles(fixture.LibraryRoot, "archive.bms", SearchOption.AllDirectories).Single()));
            Assert.AreEqual(string.Format(BeMusicSeeker.Properties.Resources.Msg_PlaylistCollectionResult, 2, 0, 2, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
        }
        finally { TempDirectoryPublisher.TryDeleteManagedPath(staging); }
    }

    private sealed class CollectionResponseBody(byte[] bytes, Action<long>? closed) : MemoryStream(bytes, writable: false)
    {
        protected override void Dispose(bool disposing)
        {
            if (disposing && CanRead) { closed?.Invoke(Position); }
            base.Dispose(disposing);
        }
    }

    /// <summary>差分Aに採用した本体の選択Bを実導入の結果で集計し、B自身の取得を省きます。開始前から所持するBと区別します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [DoNotParallelize]
    public async Task CollectionAdoptedBody_CountsTheSelectedChartItActuallyIntroduced(bool alreadyOwned)
    {
        const string title = "Collection Body";
        const string sound = "body-tone.wav";
        const string existingFolder = "Existing Collection";
        byte[] chartA = CollectionChartBytes(title, sound, 1);
        byte[] chartB = CollectionChartBytes(title, sound, 2);
        string a = Convert.ToHexStringLower(MD5.HashData(chartA));
        string b = Convert.ToHexStringLower(MD5.HashData(chartB));
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, false, false,
            ownedSongs: alreadyOwned ? [(existingFolder, Encoding.ASCII.GetString(chartB), [sound])] : []);
        await fixture.InitializeAsync();
        Assert.AreEqual(alreadyOwned, fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(b));
        string staging = TempDirectoryPublisher.Get("collection-adopted-body-test");
        try
        {
            Uri difference = new("https://files.invalid/diff.zip");
            Uri body = new("https://files.invalid/body.zip");
            byte[] archiveA = CollectionZip(("Collection Body/diff-a.bms", chartA));
            byte[] archiveB = CollectionZip(("Collection Body/body-b.bms", chartB), ("Collection Body/" + sound, [7]));
            var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
            gateway.AddResponse(difference, () => new AppHttpResponse(difference, new MemoryStream(archiveA, writable: false)));
            gateway.AddResponse(body, () => new AppHttpResponse(body, new MemoryStream(archiveB, writable: false)));
            var session = new RecordingCollectionSession(fixture.Owner.CreatePlaylistCollectionSession(fixture.Library));
            var dialogs = new RecordingPlaylistUrlDialogService();
            PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
                () => new PlaylistUrlAcquisitionOptionsSnapshot { EnabledCollectionSources = ["Urls"], CollectionConcurrency = 1 },
                new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), dialogService: dialogs,
                library: fixture.Library, collectionInstall: _ => session);
            PlaylistDetailRow rowA = new PlaylistDetailSourceRow(CreatePlaylistEntry(a, body.AbsoluteUri, difference.AbsoluteUri),
                resolvedChart: null).CreateViewRow();
            PlaylistDetailRow rowB = new PlaylistDetailSourceRow(CreatePlaylistEntry(b, "https://files.invalid/individual-b.zip"),
                resolvedChart: null).CreateViewRow();

            await workspace.RunPlaylistExternalPackageLookupAsync([rowA, rowB]).WaitAsync(TestContext.CancellationToken);

            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            CollectionAssert.AreEqual(alreadyOwned ? new[] { difference } : new[] { difference, body }, gateway.RequestedUris);
            CollectionAssert.AreEqual(alreadyOwned ? new[] { "diff.zip" } : new[] { "diff.zip", "body.zip" }, session.InspectionNames);
            Assert.AreEqual(alreadyOwned ? 1 : 2, session.Applies.Count);
            Assert.IsFalse(session.Applies[0].KeepUnresolved);
            if (!alreadyOwned)
            {
                Assert.IsTrue(session.Applies[1].KeepUnresolved);
                Assert.IsNotNull(session.Applies[1].Choices.Single().Body);
            }
            Assert.IsTrue(session.Applies.All(batch => batch.Choices.Single().Md5 == a));
            Assert.IsTrue(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(a));
            Assert.IsTrue(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(b));
            string installedA = Directory.GetFiles(fixture.LibraryRoot, "diff-a.bms", SearchOption.AllDirectories).Single();
            string installedB = alreadyOwned
                ? Path.Combine(fixture.LibraryRoot, existingFolder, "owned.bms")
                : Directory.GetFiles(fixture.LibraryRoot, "body-b.bms", SearchOption.AllDirectories).Single();
            Assert.AreEqual(Path.GetDirectoryName(installedB), Path.GetDirectoryName(installedA));
            CollectionAssert.AreEqual(chartA, File.ReadAllBytes(installedA));
            CollectionAssert.AreEqual(chartB, File.ReadAllBytes(installedB));
            using LR2SongDBExtended database = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true),
                fixture.Database).OpenSongDbReadOnly();
            Assert.AreEqual(installedB, database.Table<LR2SongDB.song>().Single(row => row.hash == b).path);
            Assert.AreEqual(string.Format(BeMusicSeeker.Properties.Resources.Msg_PlaylistCollectionResult,
                2, alreadyOwned ? 1 : 0, alreadyOwned ? 1 : 2, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
        }
        finally
        {
            TempDirectoryPublisher.TryDeleteManagedPath(staging);
        }
    }

    /// <summary>実際の署名不明書庫はその実体を一回だけ検査し、次の正常ZIPを実照合して導入します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public async Task CollectionUnreadableArchive_SharesFailureAndInstallsTheNextActualArchive()
    {
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, false, false);
        await fixture.InitializeAsync();
        byte[] chart = CollectionChartBytes("Usable Collection", "tone.wav", 4);
        string md5 = Convert.ToHexStringLower(MD5.HashData(chart));
        byte[] zip = CollectionZip(("Usable Collection/valid.bms", chart), ("Usable Collection/tone.wav", [8]));
        string staging = TempDirectoryPublisher.Get("collection-unreadable-test");
        try
        {
            Uri bad = new("https://files.invalid/invalid.zip");
            Uri good = new("https://files.invalid/valid.zip");
            var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
            gateway.AddResponse(bad, () => new AppHttpResponse(bad, new MemoryStream(Encoding.ASCII.GetBytes("Unrecognized archive"))));
            gateway.AddResponse(good, () => new AppHttpResponse(good, new MemoryStream(zip, writable: false)));
            var session = new RecordingCollectionSession(fixture.Owner.CreatePlaylistCollectionSession(fixture.Library));
            var messages = new RecordingPlaylistUrlDialogService();
            var diagnostics = new List<string>();
            PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
                () => new PlaylistUrlAcquisitionOptionsSnapshot { EnabledCollectionSources = ["Urls"], CollectionConcurrency = 1 },
                new PlaylistUrlAcquisitionWorkflow(gateway, diagnostics.Add), dialogService: messages,
                library: fixture.Library, collectionInstall: _ => session);
            PlaylistDetailRow MakeRow(string url) =>
                new PlaylistDetailSourceRow(CreatePlaylistEntry(md5, url), resolvedChart: null).CreateViewRow();

            await workspace.RunPlaylistExternalPackageLookupAsync([MakeRow(bad.AbsoluteUri), MakeRow(bad.AbsoluteUri + "#same"),
                MakeRow(good.AbsoluteUri)]).WaitAsync(TestContext.CancellationToken);

            CollectionAssert.AreEqual(new[] { bad, good }, gateway.RequestedUris);
            CollectionAssert.AreEqual(new[] { "invalid.zip", "valid.zip" }, session.InspectionNames);
            Assert.AreEqual(md5, session.Applies.Single().Choices.Single().Md5);
            Assert.IsTrue(diagnostics.Any(message => message.Contains("no_inspectable_input", StringComparison.Ordinal)));
            Assert.IsTrue(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(md5));
            string installed = Directory.GetFiles(fixture.LibraryRoot, "valid.bms", SearchOption.AllDirectories).Single();
            CollectionAssert.AreEqual(chart, File.ReadAllBytes(installed));
            Assert.AreEqual(string.Format(BeMusicSeeker.Properties.Resources.Msg_PlaylistCollectionResult, 1, 0, 1, 0, 0, 0),
                messages.Messages.Single().MessageBoxText);
        }
        finally
        {
            TempDirectoryPublisher.TryDeleteManagedPath(staging);
        }
    }

    /// <summary>別対象の実導入で導入先が成立する差分は終端まで私有入力に保持し、最後に元の実体で一括再推定します。無関係な既存保留はそのままです。</summary>
    [TestMethod]
    [DoNotParallelize]
    public async Task CollectionDeferredDifferences_UseTheLaterInstalledDestinationBeforeCreatingPendingInputs()
    {
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, false, false);
        await fixture.InitializeAsync();
        string previousDirectory = fixture.WriteInput("Previous", "previous.bms", "pending before collection");
        Assert.IsTrue(fixture.Owner.Enqueue([previousDirectory]));
        await fixture.Owner.WaitForIdleAsync();
        ChartPackage previous = fixture.Library.ChartPackagesPending.Single();
        string previousDestination = previous.ChartEntries.Single().Chart.InstallDestination;

        byte[] chartA = CollectionChartBytes("Collection Song", "new-audio.wav", 1);
        byte[] chartB = CollectionChartBytes("Collection Song", "new-audio.wav", 3);
        byte[] chartD = CollectionChartBytes("Unavailable", "never-present.wav", 2);
        string a = Convert.ToHexStringLower(MD5.HashData(chartA));
        string b = Convert.ToHexStringLower(MD5.HashData(chartB));
        string d = Convert.ToHexStringLower(MD5.HashData(chartD));
        Uri uriA = new("https://files.invalid/a.zip");
        Uri uriD = new("https://files.invalid/d.zip");
        Uri uriB = new("https://files.invalid/b.zip");
        string staging = TempDirectoryPublisher.Get("collection-deferred-test");
        var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
        foreach ((Uri, byte[]) archive in new[]
        {
            (uriA, CollectionZip(("Collection Song/late-a.bms", chartA))),
            (uriD, CollectionZip(("Unavailable/unplaced-d.bms", chartD))),
            (uriB, CollectionZip(("Collection Song/song-b.bms", chartB), ("Collection Song/new-audio.wav", new byte[] { 9 })))
        })
        {
            gateway.AddResponse(archive.Item1, () => new AppHttpResponse(archive.Item1, new MemoryStream(archive.Item2, writable: false)));
        }
        var held = new HoldCollectionResponseGateway(gateway, uriB);
        var session = new RecordingCollectionSession(fixture.Owner.CreatePlaylistCollectionSession(fixture.Library));
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new PlaylistUrlAcquisitionOptionsSnapshot { EnabledCollectionSources = ["Urls"], CollectionConcurrency = 1 },
            new PlaylistUrlAcquisitionWorkflow(held, _ => { }), dialogService: dialogs,
            library: fixture.Library, collectionInstall: _ => session);
        object[] rows = [CollectionDiffRow(a, uriA), CollectionDiffRow(d, uriD),
            new PlaylistDetailSourceRow(CreatePlaylistEntry(b, uriB.AbsoluteUri), resolvedChart: null).CreateViewRow()];
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync(rows);
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(held.Started.Task, operation, "collection.later-body-requested")
                .WaitAsync(TimeSpan.FromSeconds(12), TestContext.CancellationToken);
            CollectionAssert.AreEqual(new[] { previous }, fixture.Library.ChartPackagesPending.ToArray());
            Assert.AreEqual(2, session.Applies.Count);
            Assert.IsTrue(session.Applies.All(batch => !batch.KeepUnresolved));
            Assert.IsFalse(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(a));
            Assert.IsFalse(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(d));
            using (LR2SongDBExtended before = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true),
                fixture.Database).OpenSongDbReadOnly())
            {
                Assert.AreEqual(previous.path, before.Table<LR2SongDBExtended.install>().Single().path);
            }

            held.Release.TrySetResult();
            await operation.WaitAsync(TestContext.CancellationToken);
            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            CollectionAssert.AreEqual(new[] { uriA, uriD, uriB }, gateway.RequestedUris);
            CollectionAssert.AreEqual(new[] { "a.zip", "d.zip", "b.zip" }, session.InspectionNames);
            (bool KeepUnresolved, IReadOnlyList<PlaylistCollectionInstallChoice> Choices) final = session.Applies.Single(batch => batch.KeepUnresolved);
            CollectionAssert.AreEqual(new[] { a, d }, final.Choices.Select(choice => choice.Md5).ToArray());
            Assert.AreSame(session.Applies[0].Choices.Single().Chart, final.Choices[0].Chart);
            Assert.AreSame(session.Applies[1].Choices.Single().Chart, final.Choices[1].Chart);
            Assert.IsTrue(final.Choices.All(choice => choice.Body == null));
            ChartFile installedA = fixture.Library.BmsCharts.Single(chart => chart.Md5 == a);
            ChartFile installedB = fixture.Library.BmsCharts.Single(chart => chart.Md5 == b);
            Assert.AreEqual(Path.GetDirectoryName(installedB.Path), Path.GetDirectoryName(installedA.Path));
            CollectionAssert.AreEqual(chartA, File.ReadAllBytes(installedA.Path));
            CollectionAssert.AreEqual(chartB, File.ReadAllBytes(installedB.Path));
            Assert.IsFalse(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(d));
            ChartPackage pending = fixture.Library.ChartPackagesPending.Single(package => package != previous);
            Assert.AreEqual(d, pending.ChartEntries.Single().Chart.Md5);
            CollectionAssert.AreEqual(chartD, File.ReadAllBytes(pending.ChartEntries.Single().Chart.Path));
            Assert.AreEqual(previousDestination, previous.ChartEntries.Single().Chart.InstallDestination);
            using LR2SongDBExtended after = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true),
                fixture.Database).OpenSongDbReadOnly();
            CollectionAssert.AreEquivalent(new[] { previous.path, pending.path }, after.Table<LR2SongDBExtended.install>().Select(item => item.path).ToArray());
            Assert.AreEqual(string.Format(BeMusicSeeker.Properties.Resources.Msg_PlaylistCollectionResult, 3, 0, 2, 1, 0, 0),
                dialogs.Messages.Single().MessageBoxText);
        }
        finally
        {
            held.Release.TrySetResult();
            try { await operation; }
            finally
            {
                foreach (ChartPackage package in fixture.Library.ChartPackagesPending.Where(package => package != previous))
                {
                    TempDirectoryPublisher.TryDeleteManagedPath(Path.GetDirectoryName(package.ChartEntries.Single().Chart.Path));
                }
                TempDirectoryPublisher.TryDeleteManagedPath(staging);
            }
        }
    }

    private static PlaylistDetailRow CollectionDiffRow(string md5, Uri uri)
        => new PlaylistDetailSourceRow(CreatePlaylistEntry(md5, diffUrl: uri.AbsoluteUri), resolvedChart: null).CreateViewRow();

    private static byte[] CollectionChartBytes(string title, string audioName, int level)
        => Encoding.ASCII.GetBytes($"#TITLE {title}\n#ARTIST Test\n#BPM 120\n#PLAYLEVEL {level}\n#WAV01 {audioName}\n#00111:01\n");

    private static byte[] CollectionZip(params (string Name, byte[] Content)[] entries)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, byte[] content) in entries)
            {
                using Stream entry = archive.CreateEntry(name).Open();
                entry.Write(content);
            }
        }
        return output.ToArray();
    }

    private sealed class HoldCollectionResponseGateway(IPlaylistUrlDownloadGateway gateway, Uri heldUri) : IPlaylistUrlDownloadGateway
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<AppHttpResponse> OpenReadAsync(Uri uri, TimeSpan headerTimeout, CancellationToken cancellationToken)
        {
            if (uri == heldUri)
            {
                Started.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
            return await gateway.OpenReadAsync(uri, headerTimeout, cancellationToken);
        }

        public string GetTemporaryDirectory() => gateway.GetTemporaryDirectory();
        public FileStream OpenWrite(string path, FileMode mode, FileAccess access, FileShare share) => gateway.OpenWrite(path, mode, access, share);
        public bool FileExists(string path) => gateway.FileExists(path);
        public void DeleteFile(string path) => gateway.DeleteFile(path);
    }

    private sealed class RecordingCollectionSession(IPlaylistCollectionInstallSession session) : IPlaylistCollectionInstallSession
    {
        internal List<string> InspectionNames { get; } = [];
        internal List<(bool KeepUnresolved, IReadOnlyList<PlaylistCollectionInstallChoice> Choices)> Applies { get; } = [];

        public bool IsOwned(string md5) => session.IsOwned(md5);

        public Task<PlaylistCollectionArtifact> InspectAsync(string downloadedFilePath, CancellationToken token)
        {
            InspectionNames.Add(Path.GetFileName(downloadedFilePath));
            return session.InspectAsync(downloadedFilePath, token);
        }

        public Task<PlaylistCollectionArtifact> InspectBorrowedAsync(string physicalPath, string effectiveFileName, CancellationToken token,
            IReadOnlyCollection<PlaylistCollectionArtifact>? previouslyOpenedArchives = null)
        {
            InspectionNames.Add(effectiveFileName);
            return session.InspectBorrowedAsync(physicalPath, effectiveFileName, token, previouslyOpenedArchives);
        }

        public Task<PlaylistCollectionInstallResult> ApplyAsync(IReadOnlyList<PlaylistCollectionInstallChoice> choices,
            bool keepUnresolved, CancellationToken token)
        {
            Applies.Add((keepUnresolved, choices));
            return session.ApplyAsync(choices, keepUnresolved, token);
        }

        public void Dispose() => session.Dispose();
    }

    /// <summary>単体・一括の実取得と実導入・推定を通し、保留の正本、DB行、bytesを取得終端後も保ち、後の明示導入を成立させます。</summary>
    /// <remarks>HTTP応答だけを固定します。空TITLEによる実推定の保留を必須とし、推定結果を注入しません。管理sessionの初期化を共有するため非並列です。
    /// 取得先の直下へ事前にpreview.oggを置き、同梱資源（規則1）で取得物を一式1件にします。空TITLEの譜面だけでは規則5で単体に分かれるためです。</remarks>
    [TestMethod]
    [DataRow("single")]
    [DataRow("url")]
    [DoNotParallelize]
    public async Task DownloadedChart_RealEstimationRetainsPendingBytesForLaterManualInstall(string ingress)
    {
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, true, false);
        await fixture.InitializeAsync();
        int estimationApplied = 0;
        fixture.Observer.Applied = () => Interlocked.Increment(ref estimationApplied);
        string staging = TempDirectoryPublisher.Get("url-pending");
        try
        {
            // 取得物は取得先の直下へ保存されるため、直下のpreview音声が同梱資源として一式の根拠になります。
            File.WriteAllBytes(Path.Combine(staging, "preview.ogg"), [9]);
            var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
            Uri[] uris = [new("https://example.invalid/first.bms"), new("https://example.invalid/second.bms")];
            byte[][] contents = [.. Enumerable.Range(0, 2).Select(index => Encoding.ASCII.GetBytes(
                "#TITLE\n#ARTIST\n#BPM 120\n#PLAYLEVEL 1\n#WAV01 sound.wav\n#00111:01\n#GENRE distinct-" + index + "\n"))];
            for (int index = 0; index < uris.Length; index++)
            {
                int captured = index;
                gateway.AddResponse(uris[index], () => new AppHttpResponse(uris[captured], new MemoryStream(contents[captured], writable: false)));
            }
            PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
                () => new PlaylistUrlAcquisitionOptionsSnapshot { ScanBmsFilesOnStartup = true, AutoInstall = true },
                new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }),
                ownedInstallSink: fixture.Owner.TryEnqueue,
                dialogService: new RecordingPlaylistUrlDialogService(),
                installCompletion: fixture.Owner.WaitForIdleAsync);
            if (ingress == "single") { await workspace.RunSinglePlaylistUrlAsync(uris[0]); }
            else { await workspace.RunPlaylistUrlActionAsync(uris.Select(uri => CreatePlaylistUrlRow(uri.AbsoluteUri, null)), false); }
            await fixture.Owner.WaitForIdleAsync();

            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            int expectedCount = ingress == "single" ? 1 : 2;
            ChartPackage[] pending = [.. fixture.Library.ChartPackagesPending];
            Assert.AreEqual(1, pending.Length, "同じ取得先の単体譜面は一つのパッケージとして保留します。");
            Assert.AreEqual(expectedCount, pending.Sum(package => package.ChartEntries.Count));
            Assert.IsTrue(estimationApplied > 0, "実推定の結果適用を通過して保留へ残ることを必須とします。");
            Assert.AreEqual(0, fixture.Library.ChartPackagesInstalled.Count);
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly())
            {
                Assert.AreEqual(1, db.Table<LR2SongDBExtended.install>().Count());
                Assert.IsTrue(string.Equals(pending.Single().path, db.Table<LR2SongDBExtended.install>().Single().path, StringComparison.OrdinalIgnoreCase));
            }
            foreach (PackageChartEntry entry in pending.SelectMany(package => package.ChartEntries))
            {
                Assert.IsTrue(string.IsNullOrEmpty(entry.Chart.InstallDestination));
                string source = entry.Chart.Path;
                int index = string.Equals(Path.GetFileName(source), "first.bms", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
                Assert.IsTrue(File.Exists(source), "取得Taskとowner実idleの後も保留実体を保持します。");
                CollectionAssert.AreEqual(contents[index], File.ReadAllBytes(source));
                entry.ApplyInstallDestinationMetadata(fixture.Destination, "Song", "");
            }
            PendingInstallBatchResult result = fixture.Library.InstallPendingPackagesToEstimatedDestinationsWithReceipt(pending, new LibraryOperationNotices());
            Assert.IsTrue(result.SessionReceipt.DurableCommit);
            Assert.AreEqual(0, fixture.Library.ChartPackagesPending.Count);
            Assert.AreEqual(1, fixture.Library.ChartPackagesInstalled.Count);
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly())
            {
                foreach (Uri uri in uris.Take(expectedCount))
                {
                    string destination = Path.Combine(fixture.Destination, Path.GetFileName(uri.AbsolutePath));
                    Assert.IsTrue(File.Exists(destination));
                    Assert.IsNotNull(db.Find<LR2SongDB.song>(destination));
                    Assert.IsTrue(fixture.Library.BmsCharts.Any(chart => string.Equals(chart.Path, destination, StringComparison.OrdinalIgnoreCase)));
                    int index = Array.IndexOf(uris, uri);
                    CollectionAssert.AreEqual(contents[index], File.ReadAllBytes(destination));
                }
            }
        }
        finally
        {
            await fixture.Owner.WaitForIdleAsync();
            if (Directory.Exists(staging)) { Directory.Delete(staging, recursive: true); }
        }
    }
}
