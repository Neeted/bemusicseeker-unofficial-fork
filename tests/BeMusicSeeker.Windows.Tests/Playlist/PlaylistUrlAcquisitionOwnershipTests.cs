using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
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
        BMSLibrary? library = null, Func<BMSLibrary, IPlaylistCollectionInstallSession>? collectionInstall = null,
        Func<BMSLibrary, IPlaylistManualInstallSession>? manualInstall = null, PlaylistExternalPackageLookupService? externalLookup = null,
        Func<BMSLibrary, bool, PlaylistCollectionAdmission>? collectionAdmission = null)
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
        PlaylistUrlAcquisitionWorkflow transfer = acquisitionWorkflow ?? PlaylistWorkspaceFixturePorts.CreateUrlAcquisitionWorkflow();
        var workspace = new PlaylistWorkspaceViewModel(
            dispatch,
            new MainChartListViewModel(action => action()),
            new PlaylistDetailBuildState(),
            new PlaylistDetailViewState(),
            _ => { },
            _ => { },
            () => new CustomFolderOutputSettingsSnapshot(),
            transfer,
            externalLookup ?? PlaylistWorkspaceFixturePorts.CreateExternalPackageLookupService(),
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
            (exception, message) => { }, (_, _) => false, (_, _) => false, urlPresentationScheduler, PlaylistWorkspaceFixturePorts.PlaylistRestoreUiThreadCheck, dialogService ?? UndeclaredDialogs.Create(), playlistUrlInstallCompletionProvider: installCompletion, playlistCollectionAdmission: collectionAdmission ?? (collectionInstall == null ? null
                : (activeLibrary, checkOnly) => new(PlaylistCollectionAdmissionStatus.Ready, checkOnly ? null : collectionInstall(activeLibrary))),
            playlistManualInstallSessionFactory: manualInstall ?? (_ => new ManualUrlInspectionFake(transfer)));
        workspace.PlaylistUrlInstallTreeExpansionRequested += actualTreeExpansionSink;
        return workspace;
    }


    /// <summary>選択と実MD5が不一致のZIPからも独立作品を導入し、全所持作品と同じMD5だけの別コピーを除きます。文書で先に完読した別ZIPから実一致する選択譜面を導入し、個別の追加GETを省きます。</summary>
    [TestMethod]
    [DoNotParallelize]
    public async Task CollectionSelectedRows_InstallTheActualSelectedChartsFromOneArchive()
    {
        byte[] chartA = Encoding.ASCII.GetBytes("#TITLE Collection Song\n#ARTIST Test\n#BPM 120\n#PLAYLEVEL 1\n#WAV01 unique.wav\n#00111:01\n");
        byte[] chartB = Encoding.ASCII.GetBytes("#TITLE Collection Song\n#ARTIST Test\n#BPM 120\n#PLAYLEVEL 2\n#WAV01 unique.wav\n#00111:01\n");
        byte[] unrelated = Encoding.ASCII.GetBytes("#TITLE Other Work\n#ARTIST Test\n#BPM 121\n#PLAYLEVEL 3\n#WAV01 secondary.wav\n#00111:01\n");
        byte[] mismatched = CollectionChartBytes("Mismatched Candidate", "mismatch.wav", 4);
        byte[] alreadyOwned = CollectionChartBytes("Already Owned Work", "owned.wav", 5);
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, false, false,
            ownedSongs: [("Owned", Encoding.ASCII.GetString(alreadyOwned), ["owned.wav"])]);
        await fixture.InitializeAsync();
        string a = Convert.ToHexStringLower(MD5.HashData(chartA));
        string b = Convert.ToHexStringLower(MD5.HashData(chartB));
        string x = Convert.ToHexStringLower(MD5.HashData(unrelated));
        string y = Convert.ToHexStringLower(MD5.HashData(mismatched));
        string owned = Convert.ToHexStringLower(MD5.HashData(alreadyOwned));
        byte[] bytes = CollectionZip(
            ("Collection Song/picked-a.bms", chartA),
            ("Collection Song/picked-b.bms", chartB),
            ("Collection Song/unique.wav", [1]),
            ("Other Work/redundant-copy.bms", unrelated),
            ("Other Work/secondary.wav", [2]));
        byte[] mismatchedZip = CollectionZip(
            ("Mismatched Candidate/mismatched.bms", mismatched),
            ("Mismatched Candidate/mismatch.wav", [3]),
            ("Other Work/unrelated.bms", unrelated),
            ("Other Work/secondary.wav", [2]),
            ("All Owned/owned-copy.bms", alreadyOwned),
            ("All Owned/owned.wav", [4]));
        string staging = TempDirectoryPublisher.Get("collection-integration-test");
        try
        {
            Uri uri = new("https://download.mediafire.com/files/collection.zip");
            Uri mismatch = new("https://files.invalid/mismatch.zip");
            Uri author = new("https://table.invalid/author");
            Uri header = new("https://table.invalid/header");
            Uri distribution = new("https://www.mediafire.com/file/test/collection");
            var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
            var reads = new List<long>();
            gateway.AddResponse(uri, () => new AppHttpResponse(uri, new CollectionResponseBody(bytes, reads.Add)));
            gateway.AddResponse(mismatch, () => new AppHttpResponse(mismatch, new MemoryStream(mismatchedZip, writable: false)));
            void AddPage(Uri page, string text, string mediaType)
            {
                gateway.AddResponse(page, () => new AppHttpResponse(page,
                    new HttpResponseMessage { Content = new StringContent(text, Encoding.UTF8, mediaType) }, new MemoryStream(Encoding.UTF8.GetBytes(text))));
            }
            AddPage(author, "<meta name='bmstable' content='header'>", "text/html");
            AddPage(header, "{\"data_url\":\"" + uri.AbsoluteUri + "\"}", "application/json");
            AddPage(distribution, "<a id='downloadButton' href='" + uri.AbsoluteUri + "'>Download</a>", "text/html");
            var session = new RecordingCollectionSession(fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session);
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
            PlaylistDetailRow mismatchRow = new PlaylistDetailSourceRow(CreatePlaylistEntry(a, mismatch.AbsoluteUri), resolvedChart: null).CreateViewRow();
            PlaylistDetailRow rowA = new PlaylistDetailSourceRow(CreatePlaylistEntry(a, distribution.AbsoluteUri), resolvedChart: null).CreateViewRow();
            PlaylistDetailRow rowB = new PlaylistDetailSourceRow(CreatePlaylistEntry(b, "https://files.invalid/not-required.zip"), resolvedChart: null).CreateViewRow();

            await workspace.RunPlaylistExternalPackageLookupAsync([mismatchRow, authorRow, rowA, rowB]).WaitAsync(TestContext.CancellationToken);
            await fixture.Owner.WaitForIdleAsync();

            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            Assert.IsTrue(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(a));
            Assert.IsTrue(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(b));
            Assert.IsTrue(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(x));
            Assert.IsTrue(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(y));
            Assert.IsTrue(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(owned));
            CollectionAssert.AreEqual(new[] { mismatch, author, header, uri, distribution }, gateway.RequestedUris);
            CollectionAssert.AreEqual(new[] { "mismatch.zip", "collection.zip" }, session.InspectionNames);
            CollectionAssert.AreEqual(new[] { bytes.LongLength }, reads);
            string installedA = Directory.GetFiles(fixture.LibraryRoot, "picked-a.bms", SearchOption.AllDirectories).Single();
            string installedB = Directory.GetFiles(fixture.LibraryRoot, "picked-b.bms", SearchOption.AllDirectories).Single();
            CollectionAssert.AreEqual(chartA, File.ReadAllBytes(installedA));
            CollectionAssert.AreEqual(chartB, File.ReadAllBytes(installedB));
            CollectionAssert.AreEqual(new byte[] { 1 }, File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(installedA)!, "unique.wav")));
            string installedX = Directory.GetFiles(fixture.LibraryRoot, "*.bms", SearchOption.AllDirectories)
                .Single(path => Path.GetFileName(path) is "unrelated.bms" or "redundant-copy.bms");
            string installedY = Directory.GetFiles(fixture.LibraryRoot, "mismatched.bms", SearchOption.AllDirectories).Single();
            CollectionAssert.AreEqual(unrelated, File.ReadAllBytes(installedX));
            CollectionAssert.AreEqual(mismatched, File.ReadAllBytes(installedY));
            Assert.IsEmpty(Directory.GetFiles(fixture.LibraryRoot, "owned-copy.bms", SearchOption.AllDirectories));
            Assert.IsEmpty(fixture.Library.ChartPackagesPending);
            Assert.IsFalse(File.Exists(Path.Combine(staging, "collection.zip")));
            using LR2SongDBExtended database = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true),
                fixture.Database).OpenSongDbReadOnly();
            Assert.AreEqual(installedX, database.Table<LR2SongDB.song>().Single(row => row.hash == x).path);
            Assert.AreEqual(installedY, database.Table<LR2SongDB.song>().Single(row => row.hash == y).path);
            Assert.AreEqual(string.Format(BeMusicSeeker.Properties.Resources.Msg_PlaylistCollectionResultCounts, 2, 0, 2, 0, 0, 0)
                + Environment.NewLine + string.Format(Resources.Msg_PlaylistCollectionResultAdditional, 2, 0),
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
            var session = new RecordingCollectionSession(fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session);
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
            Assert.IsFalse(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(Convert.ToHexStringLower(MD5.HashData(archive))));
            Assert.IsEmpty(fixture.Library.ChartPackagesPending);
            CollectionAssert.AreEqual(a, File.ReadAllBytes(Directory.GetFiles(fixture.LibraryRoot, "fallback.bms", SearchOption.AllDirectories).Single()));
            CollectionAssert.AreEqual(b, File.ReadAllBytes(Directory.GetFiles(fixture.LibraryRoot, "archive.bms", SearchOption.AllDirectories).Single()));
            Assert.AreEqual(string.Format(BeMusicSeeker.Properties.Resources.Msg_PlaylistCollectionResultCounts, 2, 0, 2, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
        }
        finally { TempDirectoryPublisher.TryDeleteManagedPath(staging); }
    }

    /// <summary>共有原本のエントリを読めた暗号化ZIPは、単体名でも最終登録しません。ZIP名で開けない実BMSは単体名で評価し、未同梱音源のある譜面として保留します。</summary>
    [TestMethod]
    [DataRow(true, false)]
    [DataRow(true, true)]
    [DataRow(false, true)]
    [DoNotParallelize]
    public async Task CollectionRedirectedArchive_FinalAdmissionRequiresTheActualInputKind(bool encrypted, bool archiveFirst)
    {
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, false, false);
        await fixture.InitializeAsync();
        var ownedBefore = fixture.Library.BmsCharts.Select(owned => owned.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        byte[] original = encrypted
            ? File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "archives", "collection-encrypted.zip"))
            : CollectionChartBytes("Standalone work", "absent.wav", 5);
        string originalMd5 = Convert.ToHexStringLower(MD5.HashData(original));
        byte[] fallbackChart = CollectionChartBytes("Fallback work", "fallback.wav", 3);
        string fallbackMd5 = Convert.ToHexStringLower(MD5.HashData(fallbackChart));
        byte[] fallback = CollectionZip(("Fallback/fallback.bms", fallbackChart), ("Fallback/fallback.wav", [2]));
        string staging = TempDirectoryPublisher.Get("collection-rejected-alias-test");
        try
        {
            Uri final = new("https://cdn.invalid/download");
            Uri chart = new("https://files.invalid/wrong.bms");
            Uri archive = new("https://files.invalid/right.zip");
            Uri alternative = new("https://files.invalid/fallback.zip");
            var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
            var reads = new List<long>();
            foreach (Uri alias in new[] { chart, archive })
            {
                gateway.AddResponse(alias, () =>
                {
                    var message = new HttpResponseMessage { RequestMessage = new HttpRequestMessage(HttpMethod.Get, final), Content = new ByteArrayContent(original) };
                    message.Content.Headers.ContentType = new("application/octet-stream");
                    return new AppHttpResponse(alias, message, new CollectionResponseBody(original, reads.Add));
                });
            }
            gateway.AddResponse(alternative, () => new AppHttpResponse(alternative, new MemoryStream(fallback, writable: false)));
            var session = new RecordingCollectionSession(fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session);
            PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
                () => new PlaylistUrlAcquisitionOptionsSnapshot { EnabledCollectionSources = ["Urls"], CollectionConcurrency = 1 },
                new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), dialogService: new RecordingPlaylistUrlDialogService(),
                library: fixture.Library, collectionInstall: _ => session);
            static PlaylistDetailRow Row(string md5, Uri uri) => new PlaylistDetailSourceRow(CreatePlaylistEntry(md5, uri.AbsoluteUri), resolvedChart: null).CreateViewRow();
            PlaylistDetailRow asChart = Row(fallbackMd5, chart);
            string unavailable = Convert.ToHexStringLower(MD5.HashData(Encoding.ASCII.GetBytes("Unavailable chart")));
            PlaylistDetailRow asArchive = Row(unavailable, archive);
            PlaylistDetailRow next = Row(fallbackMd5, alternative);
            await workspace.RunPlaylistExternalPackageLookupAsync(archiveFirst ? [asArchive, asChart, next] : [asChart, next, asArchive])
                .WaitAsync(TestContext.CancellationToken);
            await fixture.Owner.WaitForIdleAsync();

            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            CollectionAssert.AreEquivalent(new[] { chart, archive, alternative }, gateway.RequestedUris);
            Assert.AreEqual(archiveFirst, gateway.RequestedUris.IndexOf(archive) < gateway.RequestedUris.IndexOf(chart));
            Assert.AreEqual(original.LongLength, reads.Sum());
            Assert.AreEqual(1, session.InspectionNames.Count(name => name == "right.zip"));
            Assert.IsFalse(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(originalMd5));
            using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true),
                fixture.Database).OpenSongDbReadOnly();
            LR2SongDB.song installed = db.Table<LR2SongDB.song>().AsEnumerable().Single(owned => !ownedBefore.Contains(owned.path));
            Assert.AreEqual(fallbackMd5, installed.hash);
            CollectionAssert.AreEqual(fallbackChart, File.ReadAllBytes(installed.path));
            string[] pendingPaths = [.. fixture.Library.ChartPackagesPending.Select(package => package.path)];
            Assert.AreEqual(encrypted ? 0 : 1, pendingPaths.Length,
                "書庫として開けた共有原本は、単体譜面名から保留に登録しません。");
            CollectionAssert.AreEquivalent(pendingPaths, db.Table<LR2SongDBExtended.install>().Select(row => row.path).ToArray());
            if (!encrypted)
            {
                ChartFile pending = fixture.Library.ChartPackagesPending.Single().ChartEntries.Single().Chart;
                Assert.AreEqual(originalMd5, pending.Md5);
                CollectionAssert.AreEqual(original, File.ReadAllBytes(pending.Path));
            }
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
            var session = new RecordingCollectionSession(fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session);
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
            Assert.AreEqual(string.Format(BeMusicSeeker.Properties.Resources.Msg_PlaylistCollectionResultCounts,
                2, alreadyOwned ? 1 : 0, alreadyOwned ? 1 : 2, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
        }
        finally
        {
            TempDirectoryPublisher.TryDeleteManagedPath(staging);
        }
    }

    /// <summary>同じ失敗入力を異なる選択MD5で一回だけ検査し、次の正常ZIPだけを実照合して登録します。</summary>
    /// <remarks>HTTP応答以外は実保存・同梱7z・実解析・通常の収集受付・SQLiteを通します。譜面の全除外時は、空結果と除外の両方を診断します。</remarks>
    [TestMethod]
    [DataRow("unreadable.zip", "UnreadableArchive")]
    [DataRow("invalid-name.zip", "InvalidArchiveEntryName")]
    [DataRow("reserved-name.zip", "InvalidArchiveEntryName")]
    [DataRow("conflicting-paths.zip", "ArchivePathTypeConflict")]
    [DataRow("collection-missing-mtime.7z", "MissingArchiveLastWriteTime")]
    [DataRow("collection-encrypted.zip", "EncryptedArchiveEntry")]
    [DataRow("collection-truncated-body.zip", "ArchiveEntrySizeMismatch")]
    [DataRow("invalid-only.zip", "InvalidChart")]
    [DataRow("invalid.bmson", "InvalidChart")]
    [DataRow("borrowed-invalid.bmson", "InvalidChart")]
    [DataRow("long-chart", "FileNameTooLong")]
    [DoNotParallelize]
    public async Task CollectionUnreadableArchive_SharesFailureAndInstallsTheNextActualArchive(string badInput, string reason)
    {
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, false, false);
        await fixture.InitializeAsync();
        var ownedBefore = fixture.Library.BmsCharts.Select(owned => owned.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        byte[] chart = CollectionChartBytes("Usable Collection", "tone.wav", 4);
        string md5 = Convert.ToHexStringLower(MD5.HashData(chart));
        byte[] zip = CollectionZip(("Usable Collection/valid.bms", chart), ("Usable Collection/tone.wav", [8]));
        byte[] badChart = Encoding.UTF8.GetBytes("{ invalid bmson!");
        string otherMd5 = Convert.ToHexStringLower(MD5.HashData(badChart));
        byte[] badBody = badInput switch
        {
            "unreadable.zip" => Encoding.ASCII.GetBytes("Unrecognized archive"),
            "invalid-name.zip" => CollectionZip(("Rejected/work.bms", chart), ("Rejected/tone?.wav", [5])),
            "reserved-name.zip" => CollectionZip(("Rejected/work.bms", chart), ("Rejected/AuX.wav", [5])),
            "conflicting-paths.zip" => CollectionZip(("Rejected/work.bms", chart), ("Rejected/tone.wav", [5]),
                ("README", [1]), ("readme/credits.txt", [2])),
            "invalid-only.zip" => CollectionZip(("Rejected/bad.bmson", badChart), ("Rejected/tone.wav", [5])),
            "invalid.bmson" or "borrowed-invalid.bmson" => badChart,
            "long-chart" => chart,
            _ => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "archives", badInput))
        };
        string badFile = badInput == "long-chart" ? new string('x', 300) + ".bms" : badInput;
        string staging = TempDirectoryPublisher.Get("collection-unreadable-test");
        try
        {
            Uri bad = new("https://files.invalid/" + badInput);
            string responsePath = badInput is "borrowed-invalid.bmson" or "long-chart" ? "/asset" : "/" + badFile;
            string responseHost = badInput == "invalid-only.zip" ? "files.invalid:8443" : "files.invalid";
            Uri badResponse = new("https://reader:credential@" + responseHost + responsePath + "?test-token=secret#private");
            Uri good = new("https://files.invalid/valid.zip");
            var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
            gateway.AddResponse(bad, () =>
            {
                if (badInput != "long-chart") { return new AppHttpResponse(badResponse, new MemoryStream(badBody)); }
                var response = new HttpResponseMessage { Content = new ByteArrayContent(badBody) };
                response.Content.Headers.ContentDisposition = new("attachment") { FileName = badFile };
                return new AppHttpResponse(badResponse, response, new MemoryStream(badBody));
            });
            gateway.AddResponse(good, () => new AppHttpResponse(good, new MemoryStream(zip, writable: false)));
            var session = new RecordingCollectionSession(fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session);
            var messages = new RecordingPlaylistUrlDialogService();
            var diagnostics = new System.Collections.Concurrent.ConcurrentQueue<string>();
            PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
                () => new PlaylistUrlAcquisitionOptionsSnapshot { EnabledCollectionSources = ["Urls"], CollectionConcurrency = 1 },
                new PlaylistUrlAcquisitionWorkflow(gateway, diagnostics.Enqueue), dialogService: messages,
                library: fixture.Library, collectionInstall: _ => session);
            PlaylistDetailRow MakeRow(string target, string url) =>
                new PlaylistDetailSourceRow(CreatePlaylistEntry(target, url), resolvedChart: null).CreateViewRow();

            await workspace.RunPlaylistExternalPackageLookupAsync([MakeRow(md5, bad.AbsoluteUri), MakeRow(otherMd5, bad.AbsoluteUri + "#same"),
                MakeRow(md5, good.AbsoluteUri)]).WaitAsync(TestContext.CancellationToken);
            await fixture.Owner.WaitForIdleAsync();

            CollectionAssert.AreEqual(new[] { bad, good }, gateway.RequestedUris);
            CollectionAssert.AreEqual(new[] { badFile, "valid.zip" }, session.InspectionNames);
            Assert.AreEqual(md5, session.Applies.Single().Choices.Single().Md5);
            string diagnostic = diagnostics.Single(message => message.Contains("no_inspectable_input", StringComparison.Ordinal));
            string expectedUrl = "https://" + responseHost + responsePath;
            Assert.AreEqual("playlist_collection no_inspectable_input url=" + expectedUrl
                + " file=" + badFile + " reason=" + reason, diagnostic);
            string[] exclusions = [.. diagnostics.Where(message => message.StartsWith("playlist_collection invalid_chart_excluded ", StringComparison.Ordinal))];
            if (reason == "InvalidChart")
            {
                string paths = badInput == "invalid-only.zip" ? " archive_paths=" + Path.Combine("Rejected", "bad.bmson") : string.Empty;
                Assert.AreEqual("playlist_collection invalid_chart_excluded url=" + expectedUrl
                    + " file=" + badFile + " count=1" + paths, exclusions.Single());
            }
            else { Assert.IsEmpty(exclusions); }
            string installed = fixture.Library.BmsCharts.Single(owned => !ownedBefore.Contains(owned.Path)).Path;
            Assert.AreEqual("valid.bms", Path.GetFileName(installed));
            CollectionAssert.AreEqual(chart, File.ReadAllBytes(installed));
            CollectionAssert.AreEqual(new byte[] { 8 }, File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(installed)!, "tone.wav")));
            Assert.AreEqual(0, fixture.Library.ChartPackagesPending.Count);
            using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
            LR2SongDB.song row = db.Table<LR2SongDB.song>().AsEnumerable().Single(owned => !ownedBefore.Contains(owned.path));
            Assert.AreEqual(md5, row.hash);
            Assert.AreEqual(installed, row.path);
            Assert.AreEqual(0, db.Table<LR2SongDBExtended.install>().Count());
            Assert.AreEqual(0, Directory.EnumerateFileSystemEntries(staging).Count());
            Assert.AreEqual(string.Format(BeMusicSeeker.Properties.Resources.Msg_PlaylistCollectionResultCounts, 2, 0, 1, 0, 1, 0)
                + Environment.NewLine + string.Format(Resources.Msg_PlaylistCollectionResultMissing, 0, 0, 0, 1, 0),
                messages.Messages.Single().MessageBoxText);
        }
        finally
        {
            TempDirectoryPublisher.TryDeleteManagedPath(staging);
        }
    }

    /// <summary>404の後に実書庫の容量不足が起きると、実応答のURL、配布名、必要量と空きを一度記録し、後続の取得や最終受付へ進まず管理入力と受付を解放します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public async Task CollectionInsufficientDiskSpace_StopsBeforeTheNextActualArchive()
    {
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, false, false);
        await fixture.InitializeAsync();
        string[] ownedBefore = fixture.Library.BmsCharts.Select(owned => owned.Path).ToArray();
        Uri missing = new("https://files.invalid/missing.zip");
        Uri requested = new("https://files.invalid/download/start.zip");
        Uri final = new("https://reader:credential@cdn.invalid:8443/releases/redirected.zip?test-token=secret#private");
        const string effectiveName = "work-distribution.zip";
        Uri next = new("https://files.invalid/valid.zip");
        byte[] oversizedArchive = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "archives", "collection-insufficient-disk-space.zip"));
        byte[] chart = CollectionChartBytes("Usable Collection", "tone.wav", 4);
        byte[] nextArchive = CollectionZip(("valid.bms", chart), ("tone.wav", [8]));
        string md5 = Convert.ToHexStringLower(MD5.HashData(chart));
        var reclaimedExtractionRoots = new List<(string Path, bool HadOutput)>();
        fixture.Files.BeforeDeleteDirectory = path => reclaimedExtractionRoots.Add((path, Directory.EnumerateFileSystemEntries(path).Any()));
        string staging = TempDirectoryPublisher.Get("collection-disk-space-test");
        try
        {
            var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
            gateway.AddResponse(missing, () => new AppHttpResponse(missing, new HttpResponseMessage(HttpStatusCode.NotFound), Stream.Null));
            gateway.AddResponse(requested, () =>
            {
                var response = new HttpResponseMessage { Content = new ByteArrayContent(oversizedArchive) };
                response.Content.Headers.ContentDisposition = new("attachment") { FileName = effectiveName };
                return new AppHttpResponse(requested, response, new MemoryStream(oversizedArchive, writable: false), finalUri: final);
            });
            gateway.AddResponse(next, () => new AppHttpResponse(next, new MemoryStream(nextArchive, writable: false)));
            var session = new RecordingCollectionSession(fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session);
            var dialogs = new RecordingPlaylistUrlDialogService();
            var diagnostics = new System.Collections.Concurrent.ConcurrentQueue<string>();
            PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
                () => new PlaylistUrlAcquisitionOptionsSnapshot { EnabledCollectionSources = ["Urls"], CollectionConcurrency = 1 },
                new PlaylistUrlAcquisitionWorkflow(gateway, diagnostics.Enqueue), dialogService: dialogs,
                library: fixture.Library, collectionInstall: _ => session);

            ArchiveInsufficientSpaceException failure = await Assert.ThrowsExactlyAsync<ArchiveInsufficientSpaceException>(() =>
                workspace.RunPlaylistExternalPackageLookupAsync([CollectionDiffRow(md5, missing), CollectionDiffRow(md5, requested),
                    CollectionDiffRow(md5, next)]).WaitAsync(TestContext.CancellationToken));
            await fixture.Owner.WaitForIdleAsync();

            Assert.AreEqual(Resources.Warn_ArchiveExtractionDiskSpaceInsufficientDetail, failure.Message);
            // 同梱7zはZIP64の各エントリを2^63バイトと読みます。
            UInt128 requiredBytes = (UInt128)1 << 64;
            Assert.AreEqual(requiredBytes, failure.RequiredBytes);
            const string marker = "playlist_collection insufficient_disk_space ";
            string[] capacityDiagnostics = [.. diagnostics.Where(message => message.StartsWith(marker, StringComparison.Ordinal))];
            Assert.HasCount(1, capacityDiagnostics);
            Assert.AreEqual(marker + "url=https://cdn.invalid:8443/releases/redirected.zip file=work-distribution.zip "
                + FormattableString.Invariant($"required_bytes={requiredBytes} available_bytes={failure.AvailableBytes}"),
                capacityDiagnostics.Single());
            CollectionAssert.AreEqual(new[] { missing, requested }, gateway.RequestedUris);
            CollectionAssert.AreEqual(new[] { effectiveName }, session.InspectionNames);
            Assert.AreEqual(0, session.ApplyCallCount);
            Assert.HasCount(1, dialogs.Confirmations);
            Assert.IsEmpty(dialogs.Messages);
            CollectionAssert.AreEquivalent(ownedBefore, fixture.Library.BmsCharts.Select(owned => owned.Path).ToArray());
            Assert.IsEmpty(fixture.Library.ChartPackagesPending);
            using LR2SongDBExtended database = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true),
                fixture.Database).OpenSongDbReadOnly();
            Assert.IsFalse(database.Table<LR2SongDB.song>().Any(row => row.hash == md5));
            Assert.AreEqual(0, database.Table<LR2SongDBExtended.install>().Count());
            Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
            Assert.IsFalse(fixture.Library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
            Assert.IsTrue(workspace.CanStartPlaylistUrlAcquisition);
            Assert.IsEmpty(Directory.EnumerateFileSystemEntries(staging));
            (string extractionRoot, bool hadOutput) = reclaimedExtractionRoots.Single();
            Assert.IsFalse(hadOutput);
            Assert.IsFalse(Directory.Exists(extractionRoot));
        }
        finally { TempDirectoryPublisher.TryDeleteManagedPath(staging); }
    }

    /// <summary>URL取込みと自動収集は混載ZIPの正常譜面と添付物を導入し、不正譜面の総数と発見順の先頭3パスを診断します。長い配布名の正常ZIPでは除外診断がありません。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DoNotParallelize]
    public async Task CollectionDistribution_InstallsReadableChartsAndPreservesTheEffectiveArchiveName(bool manual, bool longName)
    {
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, true, false);
        fixture.Options = fixture.CreateOptions(enabled: true, deleteSource: false, keepNewPending: false);
        await fixture.InitializeAsync();
        var ownedBefore = fixture.Library.BmsCharts.Select(owned => owned.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        byte[] chart = CollectionChartBytes("Readable Work", "tone.wav", 4);
        byte[] audio = [8, 9];
        byte[] extra = [2, 5];
        List<(string, byte[])> entries = [("Work/valid.bms", chart), ("Work/tone.wav", audio), ("Work/note.txt", extra)];
        if (!longName)
        {
            byte[] invalid = Encoding.UTF8.GetBytes("{ invalid bmson!");
            // 各階層に1件ずつ置き、ZIPの格納順や同階層の列挙順に依存せず発見順を確認します。
            entries.Add(("Work/child/deeper/last/fourth.bmson", invalid));
            entries.Add(("Work/child/deeper/third.bmson", invalid));
            entries.Add(("Work/child/second.bmson", invalid));
            entries.Add(("Work/invalid.bmson", invalid));
        }
        byte[] archive = CollectionZip([.. entries]);
        string md5 = Convert.ToHexStringLower(MD5.HashData(chart));
        string fileName = longName ? new string('w', 300) + ".zip" : "work.zip";
        string staging = TempDirectoryPublisher.Get("collection-readable-test");
        try
        {
            Uri uri = new("https://files.invalid/work.zip");
            Uri final = new("https://reader:credential@cdn.invalid:8443/distribution%20asset?test-token=secret#private");
            var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
            gateway.AddResponse(uri, () =>
            {
                var response = new HttpResponseMessage { Content = new ByteArrayContent(archive) };
                response.Content.Headers.ContentDisposition = new("attachment") { FileName = fileName };
                return new AppHttpResponse(uri, response, new MemoryStream(archive, writable: false), finalUri: final);
            });
            RecordingCollectionSession? session = null;
            var diagnostics = new System.Collections.Concurrent.ConcurrentQueue<string>();
            PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
                () => new PlaylistUrlAcquisitionOptionsSnapshot { EnabledCollectionSources = ["Urls"], AutoInstall = true, ScanBmsFilesOnStartup = true },
                new PlaylistUrlAcquisitionWorkflow(gateway, diagnostics.Enqueue), dialogService: new RecordingPlaylistUrlDialogService(),
                ownedInstallSink: fixture.Owner.TryEnqueue, installCompletion: fixture.Owner.WaitForIdleAsync,
                library: fixture.Library, collectionInstall: library => session = new RecordingCollectionSession(fixture.Owner.AdmitPlaylistCollection(library).Session),
                manualInstall: fixture.Owner.CreatePlaylistManualInstallSession);
            PlaylistDetailRow row = new PlaylistDetailSourceRow(CreatePlaylistEntry(md5, uri.AbsoluteUri), resolvedChart: null).CreateViewRow();

            if (manual) { await workspace.RunSinglePlaylistUrlAsync(row, false).WaitAsync(TestContext.CancellationToken); }
            else
            {
                await workspace.RunPlaylistExternalPackageLookupAsync([row]).WaitAsync(TestContext.CancellationToken);
                Assert.IsNotNull(session);
                CollectionAssert.AreEqual(new[] { fileName }, session.InspectionNames);
            }
            await fixture.Owner.WaitForIdleAsync();

            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            CollectionAssert.AreEqual(new[] { uri }, gateway.RequestedUris);
            string[] exclusions = [.. diagnostics.Where(message => message.StartsWith("playlist_collection invalid_chart_excluded ", StringComparison.Ordinal))];
            if (longName) { Assert.IsEmpty(exclusions); }
            else
            {
                string paths = string.Join(" | ", Path.Combine("Work", "invalid.bmson"), Path.Combine("Work", "child", "second.bmson"),
                    Path.Combine("Work", "child", "deeper", "third.bmson"));
                Assert.AreEqual("playlist_collection invalid_chart_excluded url=https://cdn.invalid:8443/distribution%20asset file=work.zip count=4 archive_paths=" + paths,
                    exclusions.Single());
            }
            ChartFile installed = fixture.Library.BmsCharts.Single(owned => !ownedBefore.Contains(owned.Path));
            Assert.AreEqual(md5, installed.Md5);
            Assert.AreEqual("valid.bms", Path.GetFileName(installed.Path));
            string destination = Path.GetDirectoryName(installed.Path)!;
            CollectionAssert.AreEqual(chart, File.ReadAllBytes(installed.Path));
            CollectionAssert.AreEqual(audio, File.ReadAllBytes(Path.Combine(destination, "tone.wav")));
            CollectionAssert.AreEqual(extra, File.ReadAllBytes(Path.Combine(destination, "note.txt")));
            Assert.IsEmpty(Directory.GetFiles(destination, "*.bmson", SearchOption.AllDirectories));
            Assert.AreEqual(0, fixture.Library.ChartPackagesPending.Count);
            Assert.AreEqual(0, fixture.Library.BmsonCharts.Count);
            using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
            LR2SongDB.song installedRow = db.Table<LR2SongDB.song>().AsEnumerable().Single(owned => !ownedBefore.Contains(owned.path));
            Assert.AreEqual(installed.Path, installedRow.path);
            Assert.AreEqual(0, db.Table<LR2SongDBExtended.install>().Count());
        }
        finally
        {
            TempDirectoryPublisher.TryDeleteManagedPath(staging);
        }
    }

    /// <summary>同じ不正単体を二つの実効名で検査しても除外診断は受信ごとに一回です。同じ実応答URLとバイト列でも別受信は個別に診断します。</summary>
    /// <remarks>実保存と実解析を通し、書庫名の空結果の後でも、最初に除外した単体名と件数を記録することを確認します。</remarks>
    [TestMethod]
    [DoNotParallelize]
    public async Task CollectionInvalidChartAliases_LogOncePerPhysicalResponse()
    {
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, false, false);
        await fixture.InitializeAsync();
        byte[] original = Encoding.UTF8.GetBytes("{ invalid bmson!");
        string md5 = Convert.ToHexStringLower(MD5.HashData(original));
        string staging = TempDirectoryPublisher.Get("collection-invalid-alias-test");
        try
        {
            Uri final = new("https://reader:credential@cdn.invalid:8443/download?test-token=secret#private");
            Uri[] entrances = [new("https://files.invalid/first.zip"), new("https://files.invalid/first.bmson"),
                new("https://files.invalid/second.bmson"), new("https://other.invalid/first.bmson")];
            var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
            var reads = new System.Collections.Concurrent.ConcurrentQueue<long>();
            foreach (Uri entrance in entrances)
            {
                gateway.AddResponse(entrance, () =>
                {
                    var response = new HttpResponseMessage { Content = new ByteArrayContent(original) };
                    response.Content.Headers.ContentType = new("application/octet-stream");
                    response.Headers.ETag = new(entrance == entrances[^1] ? "\"separate\"" : "\"shared\"");
                    return new AppHttpResponse(entrance, response, new CollectionResponseBody(original, reads.Enqueue), finalUri: final);
                });
            }
            var diagnostics = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var session = new RecordingCollectionSession(fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session);
            PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
                () => new PlaylistUrlAcquisitionOptionsSnapshot { EnabledCollectionSources = ["Urls"], CollectionConcurrency = 1 },
                new PlaylistUrlAcquisitionWorkflow(gateway, diagnostics.Enqueue), dialogService: new RecordingPlaylistUrlDialogService(),
                library: fixture.Library, collectionInstall: _ => session);
            PlaylistDetailRow[] rows = [.. entrances.Select(uri => new PlaylistDetailSourceRow(CreatePlaylistEntry(md5, uri.AbsoluteUri),
                resolvedChart: null).CreateViewRow())];

            await workspace.RunPlaylistExternalPackageLookupAsync(rows).WaitAsync(TestContext.CancellationToken);
            await fixture.Owner.WaitForIdleAsync();

            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            CollectionAssert.AreEqual(entrances, gateway.RequestedUris);
            CollectionAssert.AreEqual(new[] { "first.zip", "first.bmson", "second.bmson", "first.bmson" }, session.InspectionNames);
            CollectionAssert.AreEqual(new[] { original.LongLength, 0L, 0L, original.LongLength }, reads.ToArray());
            string[] exclusions = [.. diagnostics.Where(message => message.StartsWith("playlist_collection invalid_chart_excluded ", StringComparison.Ordinal))];
            const string expected = "playlist_collection invalid_chart_excluded url=https://cdn.invalid:8443/download file=first.bmson count=1";
            CollectionAssert.AreEqual(new[] { expected, expected }, exclusions);
            Assert.IsFalse(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(md5));
            Assert.IsEmpty(fixture.Library.ChartPackagesPending);
            Assert.IsEmpty(Directory.GetFileSystemEntries(staging));
        }
        finally { TempDirectoryPublisher.TryDeleteManagedPath(staging); }
    }

    /// <summary>二つのHTTP応答を同時に待ち、後続差分の書庫を返す前に先着差分と本体を実ライブラリとDBへ確定します。後続差分も先行本体と同じ先へ導入し、同じZIPを順にドロップした結果と比較します。</summary>
    [TestMethod]
    public async Task CollectionParallelResponses_CommitTheEarlyDifferenceAndBodyBeforeReleasingTheSlowArchive()
    {
        const string title = "Early Song";
        await using var collection = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, false, false);
        await collection.InitializeAsync();
        var dropScope = new ApplicationDatabaseScope();
        await using var drop = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(dropScope, true, false);
        drop.Options = drop.CreateOptions(enabled: true, deleteSource: false, keepNewPending: false);
        await drop.InitializeAsync();

        byte[] difference = CollectionChartBytes(title, "early.wav", 2);
        byte[] body = CollectionChartBytes(title, "early.wav", 1);
        byte[] late = CollectionChartBytes(title, "early.wav", 3);
        string differenceMd5 = Convert.ToHexStringLower(MD5.HashData(difference));
        string bodyMd5 = Convert.ToHexStringLower(MD5.HashData(body));
        string lateMd5 = Convert.ToHexStringLower(MD5.HashData(late));
        (string Name, byte[] Content)[] bodyFiles = [("base.bms", body), ("early.wav", [5, 8]), ("readme.txt", [13])];
        (string Name, byte[] Content)[] differenceFiles = [("patch.bms", difference), ("patch.txt", [21])];
        (string Name, byte[] Content)[] lateFiles = [("late.bms", late), ("late.txt", [34])];
        byte[] bodyZip = Archive(bodyFiles);
        byte[] differenceZip = Archive(differenceFiles);
        byte[] lateZip = Archive(lateFiles);
        (string Path, string Md5)[] earlySongs = [($"{title}/base.bms", bodyMd5), ($"{title}/patch.bms", differenceMd5)];
        (string Path, string Md5)[] expectedSongs = [.. earlySongs, ($"{title}/late.bms", lateMd5)];
        (string Name, byte[] Content)[] earlyFiles = [.. bodyFiles, .. differenceFiles];
        (string Name, byte[] Content)[] expectedFiles = [.. earlyFiles, .. lateFiles];

        foreach ((string name, byte[] bytes) in new[] { ("body.zip", bodyZip), ("patch.zip", differenceZip), ("late.zip", lateZip) })
        {
            string archive = Path.Combine(drop.Root, name);
            File.WriteAllBytes(archive, bytes);
            Assert.IsTrue(drop.Owner.AcquireAndTryEnqueueDroppedPaths([archive]).Succeeded);
            await drop.Owner.WaitForIdleAsync();
            Assert.IsNull(drop.Failure, drop.Failure?.Exception.ToString());
            Assert.IsTrue(drop.Result?.HasDurableCommit);
        }
        (string Path, string Md5)[] droppedSongs = VerifyPlacement(drop, dropScope, expectedFiles, expectedSongs);

        Uri differenceUri = new("https://first.invalid/patch.zip");
        Uri bodyUri = new("https://first.invalid/body.zip");
        Uri lateUri = new("https://second.invalid/late.zip");
        string staging = TempDirectoryPublisher.Get("collection-parallel");
        var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
        Add(differenceUri, differenceZip);
        Add(bodyUri, bodyZip);
        Add(lateUri, lateZip);
        var fast = new HoldCollectionResponseGateway(gateway, differenceUri);
        var slow = new HoldCollectionResponseGateway(fast, lateUri);
        var earlyApplied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new RecordingCollectionSession(collection.Owner.AdmitPlaylistCollection(collection.Library).Session)
        {
            ApplyCompleted = result =>
            {
                if (result.Owned.Contains(differenceMd5)) { earlyApplied.TrySetResult(); }
            }
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new PlaylistUrlAcquisitionOptionsSnapshot { EnabledCollectionSources = ["Urls"], CollectionConcurrency = 2 },
            new PlaylistUrlAcquisitionWorkflow(slow, _ => { }), dialogService: dialogs,
            library: collection.Library, collectionInstall: _ => session);
        PlaylistDetailRow earlyRow = new PlaylistDetailSourceRow(CreatePlaylistEntry(differenceMd5, bodyUri.AbsoluteUri, diffUrl: differenceUri.AbsoluteUri),
            resolvedChart: null).CreateViewRow();
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([earlyRow, CollectionDiffRow(lateMd5, lateUri)]);
        try
        {
            await AwaitMilestone(Task.WhenAll(fast.Started.Task, slow.Started.Task), "collection.parallel.requests");
            CollectionAssert.AreEqual(Array.Empty<Uri>(), gateway.RequestedUris);
            fast.Release.TrySetResult();
            await AwaitMilestone(earlyApplied.Task, "collection.parallel.fast-apply");
            Assert.IsFalse(slow.Release.Task.IsCompleted);
            Assert.IsFalse(operation.IsCompleted);
            CollectionAssert.AreEqual(new[] { differenceUri, bodyUri }, gateway.RequestedUris);
            VerifyPlacement(collection, databaseScope, earlyFiles, earlySongs);

            slow.Release.TrySetResult();
            await operation.WaitAsync(TestContext.CancellationToken);
            Assert.IsNull(collection.Failure, collection.Failure?.Exception.ToString());
            Assert.IsFalse(collection.Library.OperationAdmission.IsActive);
            CollectionAssert.AreEqual(new[] { differenceUri, bodyUri, lateUri }, gateway.RequestedUris);
            CollectionAssert.AreEquivalent(droppedSongs, VerifyPlacement(collection, databaseScope, expectedFiles, expectedSongs));
            Assert.AreEqual(string.Format(Resources.Msg_PlaylistCollectionResultCounts, 2, 0, 2, 0, 0, 0)
                + Environment.NewLine + string.Format(Resources.Msg_PlaylistCollectionResultAdditional, 1, 0),
                dialogs.Messages.Single().MessageBoxText);
        }
        finally
        {
            fast.Release.TrySetResult();
            slow.Release.TrySetResult();
            try { await operation; }
            finally { ReleaseCollectionTestInputs(collection, staging); }
        }

        byte[] Archive((string Name, byte[] Content)[] files) =>
            CollectionZip(files.Select(file => ($"{title}/{file.Name}", file.Content)).ToArray());

        void Add(Uri uri, byte[] bytes) => gateway.AddResponse(uri, () => new AppHttpResponse(uri, new MemoryStream(bytes, writable: false)));

        Task AwaitMilestone(Task signal, string name) => TestUiDispatcherHost.AwaitNotificationAsync(signal, operation, name)
            .WaitAsync(TimeSpan.FromSeconds(12), TestContext.CancellationToken);

        (string Path, string Md5)[] VerifyPlacement(PackageInstallComponentTestSupport.AutomaticContinuationFixture fixture,
            ApplicationDatabaseScope scope, (string Name, byte[] Content)[] expectedContents, (string Path, string Md5)[] expectedRows)
        {
            Assert.IsEmpty(fixture.Library.ChartPackagesPending);
            string destination = Path.Combine(fixture.LibraryRoot, title);
            CollectionAssert.AreEquivalent(new[] { fixture.Destination, destination }, Directory.GetDirectories(fixture.LibraryRoot));
            CollectionAssert.AreEquivalent(expectedContents.Select(file => file.Name).ToArray(), Directory.GetFiles(destination, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(destination, path)).ToArray());
            foreach ((string name, byte[] bytes) in expectedContents)
            {
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(Path.Combine(destination, name)), name);
            }
            using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
            Assert.IsEmpty(db.Table<LR2SongDBExtended.install>().ToArray());
            (string, string hash)[] songs = db.Table<LR2SongDB.song>().ToArray().Where(row => row.path != Path.Combine(fixture.Destination, "owned.bms"))
                .Select(row => (Path.GetRelativePath(fixture.LibraryRoot, row.path).Replace('\\', '/'), row.hash)).ToArray();
            CollectionAssert.AreEquivalent(expectedRows, songs);
            return songs;
        }
    }

    /// <summary>同じ書庫から別本体を選んだ差分も先行本体が導入されれば同じ先にまとまります。後続の選択MD5が解決しても、選択外の同梱譜面は最終受付で導入します。</summary>
    [TestMethod]
    public async Task CollectionReadyBodies_ReestimateTheNextDifferenceAgainstTheFirstBody()
    {
        const string title = "Shared Song";
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, false, false);
        await fixture.InitializeAsync();
        byte[] differenceA = CollectionChartBytes(title, "alpha.wav", 2);
        byte[] differenceB = CollectionChartBytes(title, "tone.wav", 3);
        byte[] bodyA = CollectionChartBytes(title, "alpha.wav", 1);
        byte[] extraB = CollectionChartBytes(title, "tone.wav", 4);
        string a = Convert.ToHexStringLower(MD5.HashData(differenceA));
        string b = Convert.ToHexStringLower(MD5.HashData(differenceB));
        string bodyAMd5 = Convert.ToHexStringLower(MD5.HashData(bodyA));
        string extraBMd5 = Convert.ToHexStringLower(MD5.HashData(extraB));
        Uri patch = new("https://files.invalid/differences.zip");
        Uri body = new("https://files.invalid/bodies.zip");
        string staging = TempDirectoryPublisher.Get("collection-ready-bodies");
        var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
        Add(patch, CollectionZip(("PatchA/a-diff.bms", differenceA), ("PatchB/b-diff.bms", differenceB)));
        Add(body, CollectionZip(("BodyA/a-base.bms", bodyA), ("BodyA/alpha.wav", [3]), ("BodyA/tone.wav", [5]),
            ("BodyB/b-body.bms", differenceB), ("BodyB/b-extra.bms", extraB), ("BodyB/tone.wav", [5]), ("BodyB/readme.txt", [8])));
        var held = new HoldCollectionResponseGateway(gateway, body);
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new PlaylistUrlAcquisitionOptionsSnapshot { EnabledCollectionSources = ["Urls"], CollectionConcurrency = 2 },
            new PlaylistUrlAcquisitionWorkflow(held, _ => { }), dialogService: dialogs,
            library: fixture.Library, collectionInstall: library => fixture.Owner.AdmitPlaylistCollection(library).Session);
        PlaylistDetailRow Row(string md5) => new PlaylistDetailSourceRow(
            CreatePlaylistEntry(md5, body.AbsoluteUri, diffUrl: patch.AbsoluteUri), resolvedChart: null).CreateViewRow();
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([Row(a), Row(b)]);
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(held.Started.Task, operation, "collection.ready-bodies.request")
                .WaitAsync(TimeSpan.FromSeconds(12), TestContext.CancellationToken);
            Assert.IsFalse(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(a));
            Assert.IsFalse(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(b));
            held.Release.TrySetResult();
            await operation.WaitAsync(TestContext.CancellationToken);

            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            Assert.IsEmpty(fixture.Library.ChartPackagesPending);
            CollectionAssert.AreEqual(new[] { patch, body }, gateway.RequestedUris);
            Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);

            string destination = Path.Combine(fixture.LibraryRoot, title);
            Assert.HasCount(2, Directory.GetDirectories(fixture.LibraryRoot));
            CollectionAssert.AreEquivalent(new[] { "a-base.bms", "a-diff.bms", "b-diff.bms", "b-extra.bms", "alpha.wav", "tone.wav", "readme.txt" },
                Directory.GetFiles(destination).Select(Path.GetFileName).ToArray());
            using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true),
                fixture.Database).OpenSongDbReadOnly();
            Assert.IsEmpty(db.Table<LR2SongDBExtended.install>().ToArray());
            AssertSong("a-base.bms", bodyAMd5, bodyA);
            AssertSong("a-diff.bms", a, differenceA);
            AssertSong("b-diff.bms", b, differenceB);
            AssertSong("b-extra.bms", extraBMd5, extraB);
            CollectionAssert.AreEqual(new byte[] { 8 }, File.ReadAllBytes(Path.Combine(destination, "readme.txt")));
            Assert.AreEqual(string.Format(Resources.Msg_PlaylistCollectionResultCounts, 2, 0, 2, 0, 0, 0)
                + Environment.NewLine + string.Format(Resources.Msg_PlaylistCollectionResultAdditional, 2, 0),
                dialogs.Messages.Single().MessageBoxText);

            void AssertSong(string name, string hash, byte[] bytes)
            {
                string path = Path.Combine(destination, name);
                Assert.AreEqual(path, db.Table<LR2SongDB.song>().Single(row => row.hash == hash).path);
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path), name);
            }
        }
        finally
        {
            held.Release.TrySetResult();
            try { await operation; }
            finally { ReleaseCollectionTestInputs(fixture, staging); }
        }

        void Add(Uri uri, byte[] bytes) => gateway.AddResponse(uri, () => new AppHttpResponse(uri, new MemoryStream(bytes, writable: false)));
    }

    /// <summary>二行が同じ未登録差分を共有し、一行目でその一式が保留になっても、二行目のMD5を含む別本体は準備済みの受付で配置します。無関係な通信を待つ間にsongと実ファイルを確認し、保留行を重複登録しません。</summary>
    [TestMethod]
    public async Task CollectionReadyBodies_InstallsTheSecondBodyWhileItsSharedDifferenceIsPending()
    {
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, false, false);
        await fixture.InitializeAsync();
        const string title = "Shared Difference";
        byte[] a = CollectionChartBytes(title, "alpha.wav", 2);
        byte[] b = CollectionChartBytes(title, "beta.wav", 3);
        byte[] first = CollectionChartBytes(title, "alpha.wav", 1);
        static string Md5(byte[] chart) => Convert.ToHexStringLower(MD5.HashData(chart));
        string aMd5 = Md5(a), bMd5 = Md5(b);
        Uri patch = new("https://files.invalid/differences.zip"), body = new("https://files.invalid/bodies.zip"),
            slow = new("https://unused.invalid/unrelated.zip");
        string staging = TempDirectoryPublisher.Get("collection-shared-pending");
        var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
        Add(patch, CollectionZip(("a.bms", a), ("b.bms", b)));
        Add(body, CollectionZip(("First/first.bms", first), ("First/alpha.wav", [1]),
            ("Second/selected-b.bms", b), ("Second/beta.wav", [2])));
        Add(slow, CollectionZip(("note.txt", [7])));
        var heldBody = new HoldCollectionResponseGateway(gateway, body);
        var heldSlow = new HoldCollectionResponseGateway(heldBody, slow);
        var retried = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool applyingSecond = false;
        string? registered = null;
        var session = new RecordingCollectionSession(fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session)
        {
            BeforeApply = (choices, final) =>
            {
                applyingSecond = !final && choices.Count == 1 && choices[0].Md5 == bMd5 && choices[0].Body != null;
                if (applyingSecond)
                {
                    using LR2SongDBExtended db = OpenDb();
                    registered = db.Table<LR2SongDBExtended.install>().Single().path;
                }
                return Task.CompletedTask;
            },
            ApplyCompleted = _ => { if (applyingSecond) { retried.TrySetResult(); } }
        };
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new PlaylistUrlAcquisitionOptionsSnapshot { EnabledCollectionSources = ["Urls"], CollectionConcurrency = 3 },
            new PlaylistUrlAcquisitionWorkflow(heldSlow, _ => { }), dialogService: new RecordingPlaylistUrlDialogService(),
            library: fixture.Library, collectionInstall: _ => session);
        PlaylistDetailRow Row(string md5) => new PlaylistDetailSourceRow(
            CreatePlaylistEntry(md5, body.AbsoluteUri, diffUrl: patch.AbsoluteUri), resolvedChart: null).CreateViewRow();
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([Row(aMd5), Row(bMd5), CollectionDiffRow(new string('7', 32), slow)]);
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(Task.WhenAll(heldBody.Started.Task, heldSlow.Started.Task),
                operation, "collection.shared-pending.downloads").WaitAsync(TimeSpan.FromSeconds(12), TestContext.CancellationToken);
            heldBody.Release.TrySetResult();
            await TestUiDispatcherHost.AwaitNotificationAsync(retried.Task, operation, "collection.shared-pending.second-body")
                .WaitAsync(TimeSpan.FromSeconds(12), TestContext.CancellationToken);
            Assert.IsNotNull(registered);
            Assert.AreEqual(0, session.FinalApplyCallCount);
            using (LR2SongDBExtended db = OpenDb())
            {
                LR2SongDB.song? placed = db.Table<LR2SongDB.song>().SingleOrDefault(row => row.hash == bMd5);
                Assert.IsNotNull(placed, "準備済みの本体にあるBを、別の通信が完了する前に配置します。");
                Assert.AreEqual("selected-b.bms", Path.GetFileName(placed.path));
                CollectionAssert.AreEqual(b, File.ReadAllBytes(placed.path));
                Assert.IsTrue(db.Table<LR2SongDBExtended.install>().All(row => row.path == registered));
            }
            heldSlow.Release.TrySetResult();
            await operation.WaitAsync(TestContext.CancellationToken);
            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            using LR2SongDBExtended finalDb = OpenDb();
            Assert.AreEqual(1, finalDb.Table<LR2SongDB.song>().Count(row => row.hash == bMd5));
            Assert.IsTrue(finalDb.Table<LR2SongDBExtended.install>().All(row => row.path == registered));
        }
        finally
        {
            heldBody.Release.TrySetResult();
            heldSlow.Release.TrySetResult();
            try { await operation; }
            finally { ReleaseCollectionTestInputs(fixture, staging); }
        }

        void Add(Uri uri, byte[] bytes) => gateway.AddResponse(uri, () => new AppHttpResponse(uri, new MemoryStream(bytes, writable: false)));
        LR2SongDBExtended OpenDb() => new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
    }

    /// <summary>二つの差分に一致した共通本体が検査後に既所持混在となっても、先に選び直した本体へ両差分を導入します。もう一方の新規本体は最終受付で初めて配置します。</summary>
    [TestMethod]
    public async Task CollectionReadyBodies_RegroupsAfterTheInspectedBodyBecomesMixed()
    {
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, false, false);
        await fixture.InitializeAsync();
        const string title = "Regrouped Song";
        byte[] a = CollectionChartBytes(title, "alpha.wav", 2);
        byte[] b = CollectionChartBytes(title, "beta.wav", 3);
        byte[] first = CollectionChartBytes(title, "alpha.wav", 1);
        byte[] second = CollectionChartBytes("Separate Body", "beta.wav", 4);
        byte[] prior = CollectionChartBytes("Prior", "prior.wav", 5);
        static string Md5(byte[] chart) => Convert.ToHexStringLower(MD5.HashData(chart));
        string staging = TempDirectoryPublisher.Get("collection-reselected-bodies");
        Uri patch = new("https://files.invalid/differences.zip"), body = new("https://files.invalid/bodies.zip");
        var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
        Add(patch, CollectionZip(("A/a.bms", a), ("A/beta.wav", [7]), ("B/b.bms", b)));
        Add(body, CollectionZip(("Common/a.bms", a), ("Common/b.bms", b), ("Common/prior.bms", prior),
            ("Common/alpha.wav", [1]), ("Common/beta.wav", [2]), ("Common/prior.wav", [3]),
            ("First/first.bms", first), ("First/alpha.wav", [5]), ("Second/second.bms", second), ("Second/beta.wav", [8])));
        var held = new HoldCollectionResponseGateway(gateway, body);
        IPlaylistCollectionInstallSession inner = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session;
        string priorArchive = Path.Combine(staging, "prior.zip");
        File.WriteAllBytes(priorArchive, CollectionZip(("prior.bms", prior), ("prior.wav", [3])));
        bool seeded = false;
        LR2SongDB.song[]? beforeFinal = null;
        var session = new RecordingCollectionSession(inner)
        {
            BeforeApply = async (choices, final) =>
            {
                if (final)
                {
                    using LR2SongDBExtended db = OpenDb();
                    beforeFinal = db.Table<LR2SongDB.song>().ToArray();
                }
                else if (!seeded && choices.Any(choice => choice.Body != null))
                {
                    PlaylistCollectionArtifact seed = await inner.InspectAsync(priorArchive, default);
                    PlaylistCollectionInstallResult installed = await inner.ApplyAsync([new(Md5(prior), seed)], false, default);
                    seeded = installed.Owned.Contains(Md5(prior));
                }
            }
        };
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new PlaylistUrlAcquisitionOptionsSnapshot { EnabledCollectionSources = ["Urls"], CollectionConcurrency = 2 },
            new PlaylistUrlAcquisitionWorkflow(held, _ => { }), dialogService: new RecordingPlaylistUrlDialogService(),
            library: fixture.Library, collectionInstall: _ => session);
        PlaylistDetailRow Row(byte[] chart) => new PlaylistDetailSourceRow(
            CreatePlaylistEntry(Md5(chart), body.AbsoluteUri, diffUrl: patch.AbsoluteUri), resolvedChart: null).CreateViewRow();
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([Row(a), Row(b)]);
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(held.Started.Task, operation, "collection.reselected-bodies.request")
                .WaitAsync(TimeSpan.FromSeconds(12), TestContext.CancellationToken);
            held.Release.TrySetResult();
            await operation.WaitAsync(TestContext.CancellationToken);

            Assert.IsTrue(seeded);
            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            IReadOnlyList<PlaylistCollectionInstallChoice> prepared = session.Applies.First(batch => batch.Choices.Any(choice => choice.Body != null)).Choices;
            CollectionAssert.AreEqual(new[] { Md5(a), Md5(b) }, prepared.Select(choice => choice.Md5).ToArray());
            Assert.IsNotNull(beforeFinal);
            Assert.IsFalse(beforeFinal.Any(row => row.hash == Md5(second)), "別の本体を最終受付前に配置しました。");
            foreach ((string name, byte[] chart) in new[] { ("first.bms", first), ("a.bms", a), ("b.bms", b) })
            {
                string path = Path.Combine(fixture.LibraryRoot, title, name);
                Assert.AreEqual(path, beforeFinal.Single(row => row.hash == Md5(chart)).path);
                CollectionAssert.AreEqual(chart, File.ReadAllBytes(path));
            }
            CollectionAssert.AreEqual(new byte[] { 7 }, File.ReadAllBytes(Path.Combine(fixture.LibraryRoot, title, "beta.wav")));
            using LR2SongDBExtended finalDb = OpenDb();
            string secondPath = Path.Combine(fixture.LibraryRoot, "Separate Body", "second.bms");
            Assert.AreEqual(Md5(second), finalDb.Find<LR2SongDB.song>(secondPath)?.hash);
            CollectionAssert.AreEqual(second, File.ReadAllBytes(secondPath));
            Assert.IsEmpty(finalDb.Table<LR2SongDBExtended.install>().ToArray());
            CollectionAssert.AreEqual(new[] { patch, body }, gateway.RequestedUris);
        }
        finally
        {
            held.Release.TrySetResult();
            try { await operation; }
            finally { ReleaseCollectionTestInputs(fixture, staging); }
        }

        void Add(Uri uri, byte[] bytes) => gateway.AddResponse(uri, () => new AppHttpResponse(uri, new MemoryStream(bytes, writable: false)));
        LR2SongDBExtended OpenDb() => new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
    }

    /// <summary>後続の選択本体と最終受付の追加本体から差分を推定します。配置後に初めて導入可能なコピーを選び、未確定の追加譜面と開始前の保留は実DBに残します。</summary>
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
        byte[] additionalBody = CollectionChartBytes("Additional Work", "additional.wav", 1);
        byte[] additionalDiff = Encoding.ASCII.GetBytes("#TITLE Additional Work\n#ARTIST Test\n#BPM 120\n#PLAYLEVEL 2\n"
            + "#WAV01 additional.wav\n#WAV02 additional-fix.wav\n#00111:0102\n");
        byte[] additionalPending = CollectionChartBytes("Unresolved Extra", "unavailable.wav", 4);
        string a = Convert.ToHexStringLower(MD5.HashData(chartA));
        string b = Convert.ToHexStringLower(MD5.HashData(chartB));
        string d = Convert.ToHexStringLower(MD5.HashData(chartD));
        string extraMain = Convert.ToHexStringLower(MD5.HashData(additionalBody));
        string extraDiff = Convert.ToHexStringLower(MD5.HashData(additionalDiff));
        string extraPending = Convert.ToHexStringLower(MD5.HashData(additionalPending));
        Uri uriA = new("https://files.invalid/a.zip");
        Uri uriD = new("https://files.invalid/d.zip");
        Uri uriB = new("https://files.invalid/b.zip");
        string staging = TempDirectoryPublisher.Get("collection-deferred-test");
        var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
        foreach ((Uri, byte[]) archive in new[]
        {
            (uriA, CollectionZip(("Collection Song/late-a.bms", chartA), ("Additional Work/extra-diff.bms", additionalDiff))),
            (uriD, CollectionZip(("Unavailable/unplaced-d.bms", chartD), ("Unresolved Extra/extra-pending.bms", additionalPending),
                ("Additional Work/extra-complete.bms", additionalDiff), ("Additional Work/additional-fix.wav", [6]))),
            (uriB, CollectionZip(("Collection Song/song-b.bms", chartB), ("Collection Song/new-audio.wav", [9]),
                ("Additional Work/extra-body.bms", additionalBody), ("Additional Work/additional.wav", [7])))
        })
        {
            gateway.AddResponse(archive.Item1, () => new AppHttpResponse(archive.Item1, new MemoryStream(archive.Item2, writable: false)));
        }
        var held = new HoldCollectionResponseGateway(gateway, uriB);
        var session = new RecordingCollectionSession(fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session);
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
            Assert.IsTrue(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(extraMain));
            Assert.IsTrue(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(extraDiff));
            Assert.IsFalse(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(extraPending));
            string installedExtraDiff = Directory.GetFiles(fixture.LibraryRoot, "extra-complete.bms", SearchOption.AllDirectories).Single();
            string installedExtraBody = Directory.GetFiles(fixture.LibraryRoot, "extra-body.bms", SearchOption.AllDirectories).Single();
            Assert.AreEqual(Path.GetDirectoryName(installedExtraBody), Path.GetDirectoryName(installedExtraDiff));
            CollectionAssert.AreEqual(additionalDiff, File.ReadAllBytes(installedExtraDiff));
            CollectionAssert.AreEqual(additionalBody, File.ReadAllBytes(installedExtraBody));
            CollectionAssert.AreEqual(new byte[] { 6 }, File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(installedExtraDiff)!, "additional-fix.wav")));
            Assert.IsEmpty(Directory.GetFiles(fixture.LibraryRoot, "extra-diff.bms", SearchOption.AllDirectories));
            ChartPackage pending = fixture.Library.ChartPackagesPending.Single(package => package.ChartEntries.Any(entry => entry.Chart.Md5 == d));
            ChartPackage pendingExtra = fixture.Library.ChartPackagesPending.Single(package => package.ChartEntries.Any(entry => entry.Chart.Md5 == extraPending));
            CollectionAssert.AreEqual(additionalPending, File.ReadAllBytes(pendingExtra.ChartEntries.Single().Chart.Path));
            Assert.AreEqual(d, pending.ChartEntries.Single().Chart.Md5);
            CollectionAssert.AreEqual(chartD, File.ReadAllBytes(pending.ChartEntries.Single().Chart.Path));
            Assert.AreEqual(previousDestination, previous.ChartEntries.Single().Chart.InstallDestination);
            using LR2SongDBExtended after = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true),
                fixture.Database).OpenSongDbReadOnly();
            CollectionAssert.AreEquivalent(new[] { previous.path, pending.path, pendingExtra.path }, after.Table<LR2SongDBExtended.install>().Select(item => item.path).ToArray());
            Assert.AreEqual(installedExtraDiff, after.Table<LR2SongDB.song>().Single(row => row.hash == extraDiff).path);
            Assert.AreEqual(string.Format(BeMusicSeeker.Properties.Resources.Msg_PlaylistCollectionResultCounts, 3, 0, 2, 1, 0, 0)
                + Environment.NewLine + string.Format(Resources.Msg_PlaylistCollectionResultAdditional, 2, 1),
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

    /// <summary>表の未所持譜面の自動収集を本体の要求中に取り消すと、実ZIPの差分を保留し、同梱の独立作品を導入して、実DBと管理入力を確定します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public async Task CollectionCanceledTable_InstallsAndKeepsCompletedArchiveInputs()
    {
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, false, false);
        await fixture.InitializeAsync();

        byte[] diff = CollectionChartBytes("Canceled Difference", "never-present.wav", 2);
        byte[] extra = CollectionChartBytes("Canceled Additional Work", "present.wav", 1);
        byte[] archive = CollectionZip(("Difference/diff.bms", diff), ("Additional/additional.bms", extra), ("Additional/present.wav", [7]));
        string diffMd5 = Convert.ToHexStringLower(MD5.HashData(diff));
        string extraMd5 = Convert.ToHexStringLower(MD5.HashData(extra));
        Uri archiveUri = new("https://files.invalid/cancel-diff.zip");
        Uri bodyUri = new("https://files.invalid/cancel-body.zip");
        string staging = TempDirectoryPublisher.Get("collection-canceled-test");
        var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
        gateway.AddResponse(archiveUri, () => new AppHttpResponse(archiveUri, new MemoryStream(archive, writable: false)));
        var held = new HoldCollectionResponseGateway(gateway, bodyUri);
        var dialogs = new RecordingPlaylistUrlDialogService();
        BMSPlaylist store = null!;
        RecordingCollectionSession? session = null;
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new PlaylistUrlAcquisitionOptionsSnapshot { EnabledCollectionSources = ["Urls"], CollectionConcurrency = 1 },
            new PlaylistUrlAcquisitionWorkflow(held, _ => { }), dialogService: dialogs, captureStore: value => store = value,
            library: fixture.Library, collectionAdmission: (library, checkOnly) =>
            {
                PlaylistCollectionAdmission admission = fixture.Owner.AdmitPlaylistCollection(library, checkOnly);
                if (admission.Session == null) { return admission; }
                session = new RecordingCollectionSession(admission.Session);
                return admission with { Session = session };
            });
        var table = new BMSTable
        {
            playlist_id = 49,
            name = "Cancel collection",
            is_bmt_output = false,
            entries = [CreatePlaylistEntry(diffMd5, bodyUri.AbsoluteUri, diffUrl: archiveUri.AbsoluteUri)]
        };
        store.BMSTables.Add(table);

        Task operation = workspace.RunUnownedPlaylistAcquisitionAsync([table], collectAutomatically: true);
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(held.Started.Task, operation, "collection.body-requested-before-cancel")
                .WaitAsync(TestContext.CancellationToken);
            Assert.IsNotNull(session);
            Assert.IsFalse(session.Applies.Single().KeepUnresolved);
            Assert.IsEmpty(fixture.Library.ChartPackagesPending);
            Assert.IsFalse(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(extraMd5));
            workspace.CancelPlaylistUrlDownload();
            await operation.WaitAsync(TestContext.CancellationToken);

            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            CollectionAssert.AreEqual(new[] { archiveUri }, gateway.RequestedUris);
            CollectionAssert.AreEqual(new[] { "cancel-diff.zip" }, session.InspectionNames);
            (bool KeepUnresolved, IReadOnlyList<PlaylistCollectionInstallChoice> Choices) final = session.Applies.Single(stage => stage.KeepUnresolved);
            Assert.AreEqual(diffMd5, final.Choices.Single().Md5);
            Assert.AreSame(session.Applies[0].Choices.Single().Chart, final.Choices.Single().Chart);
            ChartFile installed = fixture.Library.BmsCharts.Single(chart => chart.Md5 == extraMd5);
            ChartPackage pending = fixture.Library.ChartPackagesPending.Single();
            Assert.AreEqual(diffMd5, pending.ChartEntries.Single().Chart.Md5);
            CollectionAssert.AreEqual(diff, File.ReadAllBytes(pending.ChartEntries.Single().Chart.Path));
            CollectionAssert.AreEqual(extra, File.ReadAllBytes(installed.Path));
            using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true),
                fixture.Database).OpenSongDbReadOnly();
            Assert.AreEqual(installed.Path, db.Table<LR2SongDB.song>().Single(row => row.hash == extraMd5).path);
            Assert.IsFalse(db.Table<LR2SongDB.song>().Any(row => row.hash == diffMd5));
            Assert.AreEqual(pending.path, db.Table<LR2SongDBExtended.install>().Single().path);
            Assert.IsEmpty(Directory.EnumerateFileSystemEntries(staging));
            Assert.AreEqual(string.Format(BeMusicSeeker.Properties.Resources.Msg_PlaylistCollectionResultCounts, 1, 0, 0, 1, 0, 0)
                + Environment.NewLine + string.Format(Resources.Msg_PlaylistCollectionResultAdditional, 1, 0),
                dialogs.Messages.Single().MessageBoxText);
        }
        finally
        {
            held.Release.TrySetResult();
            try { await operation; }
            finally
            {
                foreach (ChartPackage package in fixture.Library.ChartPackagesPending)
                {
                    TempDirectoryPublisher.TryDeleteManagedPath(Path.GetDirectoryName(package.ChartEntries.Single().Chart.Path));
                }
                TempDirectoryPublisher.TryDeleteManagedPath(staging);
            }
        }
    }

    /// <summary>実宛先の種別衝突は一回だけ警告し、後続の選択取得と選択外の最終導入を続けます。同じ作品の保留は重複比較に使い、確定可能な別コピーを導入します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public async Task CollectionDestinationTypeRefusal_ContinuesAndComparesOtherCopies()
    {
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, true, false);
        fixture.Options = fixture.CreateOptions(enabled: true, deleteSource: false, keepNewPending: false);
        await fixture.InitializeAsync();
        string sentinel = CreateCollectionTypeConflict(fixture.Destination);
        string ownedChart = BmsLibraryInitializationTestSupport.CreateValidBmsText("Song");
        byte[] blocked = Encoding.ASCII.GetBytes(ownedChart + "#GENRE refused-to-be-replaced\n");
        byte[] retained = Encoding.ASCII.GetBytes(ownedChart.Replace("sound.wav", "bundled.wav") + "#GENRE retained\n");
        byte[] later = CollectionChartBytes("Later Selection", "later.wav", 1);
        byte[] extra = CollectionChartBytes("Independent Extra", "extra.wav", 2);
        byte[] unique = CollectionChartBytes("Song", "missing.wav", 3);
        string blockedMd5 = Convert.ToHexStringLower(MD5.HashData(blocked));
        string retainedMd5 = Convert.ToHexStringLower(MD5.HashData(retained));
        string laterMd5 = Convert.ToHexStringLower(MD5.HashData(later));
        string extraMd5 = Convert.ToHexStringLower(MD5.HashData(extra));
        string uniqueMd5 = Convert.ToHexStringLower(MD5.HashData(unique));
        Uri refusedUri = new("https://files.invalid/refused.zip");
        Uri laterUri = new("https://files.invalid/later.zip");
        string staging = TempDirectoryPublisher.Get("collection-type-refusal-test");
        var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
        gateway.AddResponse(refusedUri, () => new AppHttpResponse(refusedUri, new MemoryStream(CollectionZip(
            ("Song/blocked.bms", blocked), ("Song/retained.bms", retained), ("Song/bundled.wav", [9]), ("Song/BGA", [4])))));
        gateway.AddResponse(laterUri, () => new AppHttpResponse(laterUri, new MemoryStream(CollectionZip(
            ("Later/later.bms", later), ("Later/later.wav", [7]),
            ("Extra/extra.bms", extra), ("Extra/extra.wav", [8]),
            ("Ready/ready-copy.bms", blocked), ("Duplicate/unresolved-copy.bms", retained),
            ("Unique/unique.bms", unique)))));
        (List<PackageInstallCommandResult> reported, FileDbReportRecordingDialogs reports, List<Task> deliveries) =
            RecordCollectionInstallReports(fixture.Owner);
        var dialogs = new RecordingPlaylistUrlDialogService();
        RecordingCollectionSession? session = null;
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new PlaylistUrlAcquisitionOptionsSnapshot { EnabledCollectionSources = ["Urls"], CollectionConcurrency = 1 },
            new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), dialogService: dialogs,
            library: fixture.Library, collectionAdmission: (library, checkOnly) =>
            {
                PlaylistCollectionAdmission admission = fixture.Owner.AdmitPlaylistCollection(library, checkOnly);
                if (admission.Session == null) { return admission; }
                session = new RecordingCollectionSession(admission.Session);
                return admission with { Session = session };
            });

        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([CollectionDiffRow(blockedMd5, refusedUri),
            new PlaylistDetailSourceRow(CreatePlaylistEntry(laterMd5, laterUri.AbsoluteUri), resolvedChart: null).CreateViewRow()]);
        try
        {
            await operation.WaitAsync(TestContext.CancellationToken);
            await Task.WhenAll(deliveries);
            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            CollectionAssert.AreEqual(new[] { refusedUri, laterUri }, gateway.RequestedUris);
            Assert.IsNotNull(session);
            Assert.AreEqual(1, session.FinalApplyCallCount);
            ChartPackage refused = AssertCollectionTypeRefusal(fixture, reported, reports, sentinel, blockedMd5, MessageBoxImage.Warning);
            CollectionAssert.AreEqual(blocked, File.ReadAllBytes(refused.ChartEntries.Single(entry => entry.Chart.Md5 == blockedMd5).Chart.Path));
            CollectionAssert.AreEqual(retained, File.ReadAllBytes(refused.ChartEntries.Single(entry => entry.Chart.Md5 == retainedMd5).Chart.Path));
            CollectionAssert.AreEqual(new byte[] { 9 }, File.ReadAllBytes(Path.Combine(refused.path, "bundled.wav")));

            ChartFile installedCopy = fixture.Library.BmsCharts.Single(chart => chart.Md5 == blockedMd5);
            ChartFile installedLater = fixture.Library.BmsCharts.Single(chart => chart.Md5 == laterMd5);
            ChartFile installedExtra = fixture.Library.BmsCharts.Single(chart => chart.Md5 == extraMd5);
            Assert.AreEqual(Path.Combine(fixture.Destination, "ready-copy.bms"), installedCopy.Path);
            CollectionAssert.AreEqual(blocked, File.ReadAllBytes(installedCopy.Path));
            CollectionAssert.AreEqual(later, File.ReadAllBytes(installedLater.Path));
            CollectionAssert.AreEqual(extra, File.ReadAllBytes(installedExtra.Path));
            ChartPackage uniquePending = fixture.Library.ChartPackagesPending.Single(package => package != refused);
            CollectionAssert.AreEqual(unique, File.ReadAllBytes(uniquePending.ChartEntries.Single().Chart.Path));
            Assert.IsFalse(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(retainedMd5));
            Assert.IsFalse(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(uniqueMd5));

            using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true),
                fixture.Database).OpenSongDbReadOnly();
            CollectionAssert.AreEquivalent(new[] { refused.path, uniquePending.path },
                db.Table<LR2SongDBExtended.install>().Select(row => row.path).ToArray());
            Assert.AreEqual(blockedMd5, db.Find<LR2SongDB.song>(installedCopy.Path)?.hash);
            Assert.AreEqual(laterMd5, db.Find<LR2SongDB.song>(installedLater.Path)?.hash);
            Assert.AreEqual(extraMd5, db.Find<LR2SongDB.song>(installedExtra.Path)?.hash);
            Assert.AreEqual(4, db.Table<LR2SongDB.song>().Count());
            Assert.AreEqual(string.Format(Resources.Msg_PlaylistCollectionResultCounts, 2, 0, 2, 0, 0, 0)
                + Environment.NewLine + string.Format(Resources.Msg_PlaylistCollectionResultAdditional, 1, 2),
                dialogs.Messages.Single().MessageBoxText);
            Assert.IsEmpty(Directory.EnumerateFileSystemEntries(staging));
        }
        finally
        {
            if (!operation.IsCompleted) { workspace.CancelPlaylistUrlDownload(); }
            try { await operation; }
            finally { ReleaseCollectionTestInputs(fixture, staging); }
        }
    }

    /// <summary>衝突と同じ先行受付で利用者が取り消すと完読済み書庫を一回だけ最終受付へ渡し、別作品の実コピーが故障すると実原因を報告して最終受付を見送ります。</summary>
    [TestMethod]
    [DoNotParallelize]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CollectionDestinationTypeRefusal_DistinguishesCancellationFromCopyFailure(bool cancel)
    {
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, true, false,
            ownedSongs: [("Second", BmsLibraryInitializationTestSupport.CreateValidBmsText("Second Work"), ["sound.wav"])]);
        fixture.Options = fixture.CreateOptions(enabled: true, deleteSource: false, keepNewPending: false);
        await fixture.InitializeAsync();
        string sentinel = CreateCollectionTypeConflict(fixture.Destination);

        byte[] blocked = Encoding.ASCII.GetBytes(BmsLibraryInitializationTestSupport.CreateValidBmsText("Song") + "#GENRE blocked\n");
        byte[] second = Encoding.ASCII.GetBytes(BmsLibraryInitializationTestSupport.CreateValidBmsText("Second Work") + "#GENRE second\n");
        byte[] extra = CollectionChartBytes("Completed Extra", "extra.wav", 5);
        string blockedMd5 = Convert.ToHexStringLower(MD5.HashData(blocked));
        string secondMd5 = Convert.ToHexStringLower(MD5.HashData(second));
        string extraMd5 = Convert.ToHexStringLower(MD5.HashData(extra));
        Uri archive = new("https://files.invalid/first-batch.zip");
        Uri next = new("https://files.invalid/not-started.bms");
        string staging = TempDirectoryPublisher.Get("collection-type-refusal-terminal-test");
        var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
        gateway.AddResponse(archive, () => new AppHttpResponse(archive, new MemoryStream(CollectionZip(
            ("Blocked/blocked.bms", blocked), ("Blocked/BGA", [4]), ("Second/second.bms", second),
            ("Extra/extra.bms", extra), ("Extra/extra.wav", [5])))));
        (List<PackageInstallCommandResult> reported, FileDbReportRecordingDialogs reports, List<Task> deliveries) =
            RecordCollectionInstallReports(fixture.Owner);
        var dialogs = new RecordingPlaylistUrlDialogService();
        RecordingCollectionSession? session = null;
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new PlaylistUrlAcquisitionOptionsSnapshot { EnabledCollectionSources = ["Urls"], CollectionConcurrency = 1 },
            new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), dialogService: dialogs,
            library: fixture.Library, collectionAdmission: (library, checkOnly) =>
            {
                PlaylistCollectionAdmission admission = fixture.Owner.AdmitPlaylistCollection(library, checkOnly);
                if (admission.Session == null) { return admission; }
                session = new RecordingCollectionSession(admission.Session);
                return admission with { Session = session };
            });
        FileStream? lockedSource = null;
        int secondCopyAttempts = 0;
        fixture.Files.BeforeCopy = source =>
        {
            if (Path.GetFileName(source) != "second.bms") { return; }
            secondCopyAttempts++;
            if (cancel) { workspace.CancelPlaylistUrlDownload(); }
            else { lockedSource = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.None); }
        };
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([CollectionDiffRow(blockedMd5, archive), CollectionDiffRow(secondMd5, archive),
            CollectionDiffRow(new string('f', 32), next)]);
        try
        {
            await operation.WaitAsync(TestContext.CancellationToken);
            await Task.WhenAll(deliveries);
            lockedSource?.Dispose();
            Assert.AreEqual(1, secondCopyAttempts);
            CollectionAssert.AreEqual(new[] { archive }, gateway.RequestedUris);
            Assert.IsNotNull(session);
            Assert.AreEqual(cancel ? 1 : 0, session.FinalApplyCallCount);
            ChartPackage refused = AssertCollectionTypeRefusal(fixture, reported, reports, sentinel, blockedMd5,
                cancel ? MessageBoxImage.Warning : MessageBoxImage.Error);
            CollectionAssert.AreEqual(blocked, File.ReadAllBytes(refused.ChartEntries.Single().Chart.Path));

            using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true),
                fixture.Database).OpenSongDbReadOnly();
            Assert.IsFalse(db.Table<LR2SongDB.song>().Any(row => row.hash == blockedMd5));
            string secondDestination = Path.Combine(fixture.LibraryRoot, "Second", "second.bms");
            if (cancel)
            {
                Assert.IsFalse(reported.Single(command => command.DestinationTypeConflicts.Count > 0).HasRequiredFailure);
                Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
                Assert.AreEqual(secondDestination, db.Table<LR2SongDB.song>().Single(row => row.hash == secondMd5).path);
                CollectionAssert.AreEqual(second, File.ReadAllBytes(secondDestination));
                ChartFile installedExtra = fixture.Library.BmsCharts.Single(chart => chart.Md5 == extraMd5);
                Assert.AreEqual(installedExtra.Path, db.Table<LR2SongDB.song>().Single(row => row.hash == extraMd5).path);
                CollectionAssert.AreEqual(extra, File.ReadAllBytes(installedExtra.Path));
                Assert.AreEqual(refused.path, db.Table<LR2SongDBExtended.install>().Single().path);
                Assert.AreEqual(string.Format(Resources.Msg_PlaylistCollectionResultCounts, 3, 0, 1, 1, 0, 1)
                    + Environment.NewLine + string.Format(Resources.Msg_PlaylistCollectionResultAdditional, 1, 0),
                    dialogs.Messages.Single().MessageBoxText);
            }
            else
            {
                PackageInstallCommandResult failed = reported.Single();
                Assert.IsTrue(failed.HasRequiredFailure);
                var actual = failed.EstimatedInstallReceipt?.PhysicalFailure as FileMutationException;
                Assert.IsNotNull(actual);
                Assert.AreEqual(FileMutationKind.CopyFile, actual.Kind);
                Assert.AreEqual(32, actual.Win32ErrorCode, actual.ToString());
                Assert.AreEqual("second.bms", Path.GetFileName(actual.PrimaryPath));
                Assert.IsInstanceOfType<IOException>(actual.RootCause);
                StringAssert.Contains(reports.Messages.Single().MessageBoxText, "file_mutation_failed kind=CopyFile");
                Assert.IsFalse(File.Exists(secondDestination));
                Assert.IsFalse(db.Table<LR2SongDB.song>().Any(row => row.hash == secondMd5 || row.hash == extraMd5));
                ChartPackage pendingSecond = fixture.Library.ChartPackagesPending.Single(package => package != refused);
                CollectionAssert.AreEqual(second, File.ReadAllBytes(pendingSecond.ChartEntries.Single().Chart.Path));
                CollectionAssert.AreEquivalent(new[] { refused.path, pendingSecond.path },
                    db.Table<LR2SongDBExtended.install>().Select(row => row.path).ToArray());
                Assert.AreEqual(string.Format(Resources.Msg_PlaylistCollectionResultCounts, 3, 0, 0, 2, 0, 0)
                    + Environment.NewLine + Resources.Msg_PlaylistCollectionResultInstallFailed, dialogs.Messages.Single().MessageBoxText);
            }
            Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
            Assert.IsEmpty(Directory.EnumerateFileSystemEntries(staging));
        }
        finally
        {
            lockedSource?.Dispose();
            if (!operation.IsCompleted) { workspace.CancelPlaylistUrlDownload(); }
            try { await operation; }
            finally { ReleaseCollectionTestInputs(fixture, staging); }
        }
    }

    private static (List<PackageInstallCommandResult> Reported, FileDbReportRecordingDialogs Dialogs, List<Task> Deliveries)
        RecordCollectionInstallReports(PackageInstallWorkflowOwner owner)
    {
        var dialogs = new FileDbReportRecordingDialogs();
        var reported = new List<PackageInstallCommandResult>();
        var deliveries = new List<Task>();
        owner.CompletionPublished += receipt => Record(receipt.CommandResult);
        owner.FailurePublished += failure => Record(failure.CommandResult, failure.Exception);
        return (reported, dialogs, deliveries);

        void Record(PackageInstallCommandResult command, Exception? failure = null)
        {
            reported.Add(command);
            deliveries.Add(FileDbMutationReport.ShowPackageInstallAsync(dialogs, Resources.Install, command, failure));
        }
    }

    private static string CreateCollectionTypeConflict(string destination)
    {
        string collision = Directory.CreateDirectory(Path.Combine(destination, "BGA")).FullName;
        string sentinel = Path.Combine(collision, "sentinel");
        File.WriteAllBytes(sentinel, [1, 6, 3]);
        return sentinel;
    }

    private static ChartPackage AssertCollectionTypeRefusal(PackageInstallComponentTestSupport.AutomaticContinuationFixture fixture,
        List<PackageInstallCommandResult> reported, FileDbReportRecordingDialogs reports, string sentinel, string md5, MessageBoxImage icon)
    {
        PackageInstallCommandResult command = reported.Single(result => result.DestinationTypeConflicts.Count > 0);
        LibraryMutationSessionItemFailure refusal = command.SessionReceipts.SelectMany(receipt => receipt.ItemFailures)
            .Single(item => item.IsDestinationTypeConflictRefusal);
        ChartPackage pending = fixture.Library.ChartPackagesPending.Single(package => package.ChartEntries.Any(entry => entry.Chart.Md5 == md5));
        Assert.AreEqual(pending.path, refusal.Target.SourcePath);
        FileDbMutationDestinationTypeConflict conflict = refusal.DestinationTypeConflicts.Single();
        Assert.AreEqual(Path.GetDirectoryName(sentinel), conflict.DestinationPath);
        CollectionAssert.AreEqual(new byte[] { 4 }, File.ReadAllBytes(conflict.SourcePath));
        CollectionAssert.AreEqual(new byte[] { 1, 6, 3 }, File.ReadAllBytes(sentinel));
        UiMessageRequest warning = reports.Messages.Single();
        Assert.AreEqual(icon, warning.Icon);
        StringAssert.Contains(warning.MessageBoxText, Path.GetDirectoryName(sentinel));
        return pending;
    }

    private static void ReleaseCollectionTestInputs(PackageInstallComponentTestSupport.AutomaticContinuationFixture fixture, string staging)
    {
        foreach (ChartPackage package in fixture.Library.ChartPackagesPending)
        {
            string? managedPath = File.Exists(package.path) ? Path.GetDirectoryName(package.path) : package.path;
            Assert.IsTrue(TempDirectoryPublisher.TryDeleteManagedPath(managedPath), managedPath);
        }
        Assert.IsTrue(TempDirectoryPublisher.TryDeleteManagedPath(staging), staging);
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

    /// <summary>実導入の後続コピーの失敗を、既存の導入側が一度だけ報告します。収集は確定済みの導入・保留と導入失敗を表示して終わります。</summary>
    [TestMethod]
    [DoNotParallelize]
    public async Task CollectionResults_ReportsRealInstallFailureOnce()
    {
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, false, false);
        await fixture.InitializeAsync();
        string ownedChart = BmsLibraryInitializationTestSupport.CreateValidBmsText("Song");
        byte[] good = Encoding.ASCII.GetBytes(ownedChart + "#GENRE success\n");
        byte[] bad = Encoding.ASCII.GetBytes(ownedChart + "#GENRE failure\n");
        string goodMd5 = Convert.ToHexStringLower(MD5.HashData(good)), badMd5 = Convert.ToHexStringLower(MD5.HashData(bad));
        Uri goodUri = new("https://files.invalid/success.bms"), badUri = new("https://files.invalid/failed.bms");
        Uri nextUri = new("https://files.invalid/unused.bms");
        var failure = new IOException("collection test failed copy");
        int failedCopies = 0;
        fixture.Files.BeforeCopy = source =>
        {
            if (!string.Equals(Path.GetFileName(source), "failed.bms", StringComparison.OrdinalIgnoreCase)) { return; }
            failedCopies++;
            throw failure;
        };
        var reportedFailures = new List<PackageInstallCommandResult>();
        fixture.Owner.CompletionPublished += receipt =>
        {
            if (receipt.CommandResult.HasRequiredFailure) { reportedFailures.Add(receipt.CommandResult); }
        };
        fixture.Owner.FailurePublished += report => reportedFailures.Add(report.CommandResult);
        string staging = TempDirectoryPublisher.Get("collection-result-failure-test");
        try
        {
            var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
            gateway.AddResponse(goodUri, () => new AppHttpResponse(goodUri, new MemoryStream(good, writable: false)));
            gateway.AddResponse(badUri, () => new AppHttpResponse(badUri, new MemoryStream(bad, writable: false)));
            var dialogs = new RecordingPlaylistUrlDialogService();
            PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
                () => new PlaylistUrlAcquisitionOptionsSnapshot { EnabledCollectionSources = ["Urls"], CollectionConcurrency = 1 },
                new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), dialogService: dialogs,
                library: fixture.Library, collectionAdmission: fixture.Owner.AdmitPlaylistCollection);

            await workspace.RunPlaylistExternalPackageLookupAsync([CollectionDiffRow(goodMd5, goodUri), CollectionDiffRow(badMd5, badUri),
                CollectionDiffRow(new string('f', 32), nextUri)]).WaitAsync(TestContext.CancellationToken);
            await fixture.Owner.WaitForIdleAsync();

            Assert.AreEqual(1, failedCopies);
            Assert.HasCount(1, reportedFailures);
            Assert.IsTrue(reportedFailures.Single().HasRequiredFailure);
            CollectionAssert.AreEqual(new[] { goodUri, badUri }, gateway.RequestedUris);
            UiMessageRequest message = dialogs.Messages.Single();
            Assert.AreEqual(MessageBoxImage.Information, message.Icon);
            Assert.AreEqual(string.Format(Resources.Msg_PlaylistCollectionResultCounts, 3, 0, 1, 1, 0, 0) + Environment.NewLine
                + Resources.Msg_PlaylistCollectionResultInstallFailed, message.MessageBoxText);
            string installed = Path.Combine(fixture.Destination, "success.bms");
            CollectionAssert.AreEqual(good, File.ReadAllBytes(installed));
            using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true),
                fixture.Database).OpenSongDbReadOnly();
            Assert.AreEqual(goodMd5, db.Find<LR2SongDB.song>(installed)?.hash);
            Assert.IsFalse(db.Table<LR2SongDB.song>().Any(row => row.hash == badMd5));
            string pending = db.Table<LR2SongDBExtended.install>().Single().path;
            CollectionAssert.AreEqual(bad, File.ReadAllBytes(pending));
            Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
            Assert.IsEmpty(Directory.EnumerateFileSystemEntries(staging));
        }
        finally { TempDirectoryPublisher.TryDeleteManagedPath(staging); }
    }

    /// <summary>複数回の実導入と通信待ちの間、先行のDB局所反映とL/Pの保持を確認します。後着の導入・試聴、ドロップ進捗と全体同期は開始せず、終了は開始済みのコピーと入力回収を待ちます。</summary>
    [TestMethod]
    [DoNotParallelize]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionSession_HoldsAdmissionThroughTransfersAndInstallTerminal(bool shutdown)
    {
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, false, false, holdPlayback: true);
        await fixture.InitializeAsync();
        fixture.Options = fixture.CreateOptions(false, false, lr2: true);
        const string runId = "before-collection";
        var before = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, fixture.Database, db =>
            Lr2SongDbSyncStatusService.MarkIncomplete(db, runId, 1, 2, "shutdown", "previous run", before));

        string ownedChart = BmsLibraryInitializationTestSupport.CreateValidBmsText("Song");
        byte[] a = Encoding.ASCII.GetBytes(ownedChart + "#GENRE first\n");
        byte[] b = Encoding.ASCII.GetBytes(ownedChart + "#GENRE second\n");
        string md5A = Convert.ToHexStringLower(MD5.HashData(a));
        string md5B = Convert.ToHexStringLower(MD5.HashData(b));
        Uri uriA = new("https://files.invalid/first.bms"), uriB = new("https://files.invalid/second.bms");
        string staging = TempDirectoryPublisher.Get("collection-admission-test");
        var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
        gateway.AddResponse(uriA, () => new AppHttpResponse(uriA, new MemoryStream(a, writable: false)));
        gateway.AddResponse(uriB, () => new AppHttpResponse(uriB, new MemoryStream(b, writable: false)));
        var held = new HoldCollectionResponseGateway(gateway, uriB);
        var dialogs = new RecordingPlaylistUrlDialogService();
        ChartFileOperationSynchronizer libraryAdmission = fixture.Library.OperationAdmission;
        ChartFileOperationSynchronizer playlistAdmission = fixture.Library.Lr2Synchronization.PlaylistOperationAdmission;
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new PlaylistUrlAcquisitionOptionsSnapshot { EnabledCollectionSources = ["Urls"], CollectionConcurrency = 1 },
            new PlaylistUrlAcquisitionWorkflow(held, _ => { }), dialogService: dialogs,
            library: fixture.Library, collectionAdmission: fixture.Owner.AdmitPlaylistCollection);
        using var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        workspace.PlaylistUrlDownloadStatusChanged += (_, progress) => hub.UpdatePlaylistUrlDownloadStatus(progress);
        var player = new FakeBmsPlayer();
        var playbackDialogs = new PlaybackPanelTestSupport.FakePlaybackDialogService();
        var chartRows = new MainChartListViewModel { Rows = new List<object> { fixture.Library.BmsCharts.First() } };
        var panel = new PlaybackPanelViewModel(player, new PlaybackPanelTestSupport.ImmediatePlaybackUiDispatcher(),
            new MainChartListPlaybackQueue(chartRows), new PlaybackPanelTestSupport.InMemoryPlaybackSettingsStore(),
            playbackDialogs, _ => throw new AssertFailedException("先着収集の試聴が開始されました。"), libraryAdmission);
        var copying = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCopy = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var terminals = new List<PackageInstallCommandResult>();
        int queueStarts = 0, queueTerminals = 0, queueActiveStatuses = 0;
        bool terminalsAfterRelease = true;
        fixture.Owner.BatchStarted += _ => Interlocked.Increment(ref queueStarts);
        fixture.Owner.BatchTerminated += _ => Interlocked.Increment(ref queueTerminals);
        fixture.Owner.StatusChanged += status => { if (status.IsActive) { Interlocked.Increment(ref queueActiveStatuses); } };
        fixture.Owner.CompletionPublished += terminal => ObserveTerminal(terminal.CommandResult);
        fixture.Owner.FailurePublished += terminal => ObserveTerminal(terminal.CommandResult);
        void ObserveTerminal(PackageInstallCommandResult result)
        {
            terminalsAfterRelease &= !libraryAdmission.IsActive && !playlistAdmission.IsActive && !Directory.EnumerateFileSystemEntries(staging).Any();
            terminals.Add(result);
        }
        fixture.Files.BeforeCopy = source =>
        {
            if (!string.Equals(Path.GetFileName(source), "second.bms", StringComparison.OrdinalIgnoreCase)) { return; }
            copying.TrySetResult(source);
            releaseCopy.Task.WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
        };
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([CollectionDiffRow(md5A, uriA), CollectionDiffRow(md5B, uriB)]);
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(fixture.PlaybackEntered.Task, operation, "collection.entry-playback-stop")
                .WaitAsync(TestContext.CancellationToken);
            Assert.IsTrue(libraryAdmission.IsActive);
            Assert.IsTrue(playlistAdmission.IsActive);
            Assert.IsEmpty(gateway.RequestedUris);
            fixture.ReleasePlayback.SetResult();

            await TestUiDispatcherHost.AwaitNotificationAsync(held.Started.Task, operation, "collection.later-transfer")
                .WaitAsync(TestContext.CancellationToken);
            Assert.IsTrue(libraryAdmission.IsActive);
            Assert.IsTrue(playlistAdmission.IsActive);
            Assert.IsFalse(fixture.Owner.Enqueue([fixture.WriteInput("Rejected", "rejected.bms", "late")]));
            await panel.StartAtIndex(0).WaitAsync(TestContext.CancellationToken);
            Assert.AreEqual(1, playbackDialogs.LibraryOperationBusyNotificationCount);
            Assert.IsNull(panel.NowPlayingChart);
            Assert.IsEmpty(terminals);

            string first = Path.Combine(fixture.Destination, "first.bms");
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true),
                fixture.Database).OpenSongDbReadOnly())
            {
                Assert.AreEqual(md5A, db.Find<LR2SongDB.song>(first)?.hash);
                Assert.IsTrue(db.Table<LR2SongDB.folder>().ToList()
                    .Any(row => Path.TrimEndingDirectorySeparator(row.path) == fixture.Destination));
            }
            CollectionAssert.AreEqual(a, File.ReadAllBytes(first));
            held.Release.SetResult();
            await TestUiDispatcherHost.AwaitNotificationAsync(copying.Task, operation, "collection.second-install")
                .WaitAsync(TestContext.CancellationToken);
            Assert.IsTrue(File.Exists(await copying.Task));
            Assert.IsTrue(libraryAdmission.IsActive);
            Assert.IsTrue(playlistAdmission.IsActive);
            Assert.IsTrue(hub.Rows.Any(row => row.Key == "url"));
            Assert.IsTrue(hub.PlaylistCollectionRows.Any(row => row.ParentKey == "url" && row.Label == BeMusicSeeker.Properties.Resources.Playlist_collection_install));
            Assert.IsEmpty(terminals);
            if (shutdown) { workspace.RequestPlaylistUrlShutdown(); }
            Assert.IsFalse(workspace.WaitForPlaylistUrlIdleAsync().IsCompleted);
            releaseCopy.SetResult();
            await operation.WaitAsync(TestContext.CancellationToken);

            Assert.IsFalse(libraryAdmission.IsActive);
            Assert.IsFalse(playlistAdmission.IsActive);
            Assert.IsTrue(terminalsAfterRelease);
            Assert.IsTrue(terminals.Any(terminal => terminal?.HasDurableCommit == true));
            Assert.AreEqual(0, queueStarts);
            Assert.AreEqual(0, queueActiveStatuses);
            Assert.AreEqual(0, queueTerminals);
            Assert.AreEqual(1, fixture.Playback.StopCount);
            Assert.AreEqual(0, fixture.Library.Lr2SongDbSyncRequestedVersion);
            Assert.AreEqual(0, fixture.Library.Lr2SongDbSyncCompletedVersion);
            Assert.IsFalse(hub.Rows.Any(row => row.Key == "url"));
            Assert.IsEmpty(hub.PlaylistCollectionRows);
            Assert.IsFalse(fixture.Library.BmsCharts.Any(chart => Path.GetFileName(chart.Path) == "rejected.bms"));
            if (shutdown) { Assert.IsEmpty(dialogs.Messages); }
            else
            {
                Assert.AreEqual(string.Format(BeMusicSeeker.Properties.Resources.Msg_PlaylistCollectionResultCounts, 2, 0, 2, 0, 0, 0),
                    dialogs.Messages.Single().MessageBoxText);
            }
            using LR2SongDBExtended finalDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true),
                fixture.Database).OpenSongDbReadOnly();
            Assert.AreEqual(md5A, finalDb.Find<LR2SongDB.song>(first)?.hash);
            if (!shutdown) { Assert.AreEqual(md5B, finalDb.Find<LR2SongDB.song>(Path.Combine(fixture.Destination, "second.bms"))?.hash); }
            Assert.AreEqual(runId, finalDb.Find<LR2SongDBExtended.lr2_song_db_sync_status>(Lr2SongDbSyncStatusService.DefaultStatusName).run_id);
        }
        finally
        {
            fixture.ReleasePlayback.TrySetResult();
            held.Release.TrySetResult();
            releaseCopy.TrySetResult();
            try { await operation; }
            finally
            {
                panel.BeginShutdown();
                await panel.CloseForShutdown();
                TempDirectoryPublisher.TryDeleteManagedPath(staging);
            }
        }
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
        private int applyCallCount;
        private int finalApplyCallCount;
        internal List<string> InspectionNames { get; } = [];
        internal List<(bool KeepUnresolved, IReadOnlyList<PlaylistCollectionInstallChoice> Choices)> Applies { get; } = [];
        internal int ApplyCallCount => Volatile.Read(ref applyCallCount);
        internal int FinalApplyCallCount => Volatile.Read(ref finalApplyCallCount);
        internal Action<PlaylistCollectionInstallResult>? ApplyCompleted { get; init; }
        internal Func<IReadOnlyList<PlaylistCollectionInstallChoice>, bool, Task>? BeforeApply { get; init; }

        public Task<bool> PrepareAsync(CancellationToken token) => session.PrepareAsync(token);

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

        public async Task<PlaylistCollectionInstallResult> ApplyAsync(IReadOnlyList<PlaylistCollectionInstallChoice> choices,
            bool keepUnresolved, CancellationToken token, IReadOnlyCollection<PlaylistCollectionArtifact>? acquired = null)
        {
            Interlocked.Increment(ref applyCallCount);
            if (acquired != null) { Interlocked.Increment(ref finalApplyCallCount); }
            if (choices.Count > 0) { Applies.Add((keepUnresolved, choices)); }
            if (BeforeApply != null) { await BeforeApply(choices, acquired != null); }
            PlaylistCollectionInstallResult result = await session.ApplyAsync(choices, keepUnresolved, token, acquired);
            ApplyCompleted?.Invoke(result);
            return result;
        }

        public void Dispose() => session.Dispose();
    }

    /// <summary>セル、一括、自動収集のURL1は、先頭の追加BGAとそのミラー、難度表の別役割のURLを除き、404の本体の次に同じ正常ミラーを導入します。</summary>
    /// <remarks>Atharnal由来のHTMLから表を解決します。LR2IR・BMS SEARCHが難度表を本体として示す場合も、先頭の64件の差分を候補に数えません。旧BMS SEARCHのリンクはMD5なしでも役割を判別します。</remarks>
    [TestMethod]
    [DataRow("cell", "Manbow")]
    [DataRow("bulk", "Manbow")]
    [DataRow("collection", "Manbow")]
    [DataRow("cell", "table")]
    [DataRow("bulk", "table")]
    [DataRow("collection", "table")]
    [DataRow("Lr2Ir", "table")]
    [DataRow("BmsSearch", "table")]
    [DataRow("cell", "legacy")]
    [DoNotParallelize]
    public async Task SameWorkDistribution_UsesTheSameGetOrderAndRealPayload(string ingress, string distribution)
    {
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, true, false);
        fixture.Options = fixture.CreateOptions(enabled: true, deleteSource: false, keepNewPending: false);
        await fixture.InitializeAsync();
        string staging = TempDirectoryPublisher.Get("url-manbow");
        try
        {
            Uri page = new(distribution switch
            {
                "table" => "https://author.invalid/table.html",
                "legacy" => "https://bmssearch.net/bmses/42",
                _ => "https://manbow.nothing.sh/event/event.cgi?action=More_def&num=42&event=1"
            });
            Uri header = new("https://author.invalid/header.json");
            Uri data = new("https://author.invalid/data.json");
            Uri additional = new("https://files.invalid/additional.zip");
            Uri additionalMirror = new("https://files.invalid/additional-mirror.zip");
            Uri missing = new("https://files.invalid/main.zip");
            Uri mirror = new("https://files.invalid/mirror.zip");
            Uri later = new("https://files.invalid/later.zip");
            string html = distribution == "legacy" ? $"""
                <a href="{additional}">Download</a>（追加BGA）<br>
                <a href="{additionalMirror}">ミラー</a><br>
                <a href="{later}">差分</a><br>
                <a href="{missing}">本体</a><br>
                <a href="{mirror}">ミラー</a><br>
                <a href="/bmses/other">他の作品</a>
                """ : $"""
                <table><tr><th>Download Address</th><td>
                <a href="{additional}">追加BGA</a><br>
                <a href="{additionalMirror}">ミラー</a><br>
                <a href="{missing}">本体</a><br>
                <a href="{mirror}">本体ミラー</a><br>
                <a href="{later}">本体ミラー 2</a>
                </td></tr></table>
                """;
            byte[] chart = Encoding.ASCII.GetBytes("#TITLE Mirror Song\n#ARTIST Test\n#BPM 120\n#PLAYLEVEL 1\n#WAV01 mirror.wav\n#00111:01\n");
            byte[] audio = [3, 14, 15, 92];
            string md5 = Convert.ToHexStringLower(MD5.HashData(chart));
            byte[] archive = CollectionZip(("Mirror Song/mirror-only.bms", chart), ("Mirror Song/mirror.wav", audio));
            byte[] laterArchive = CollectionZip(("Mirror Song/later-only.bms", chart), ("Mirror Song/mirror.wav", [42]));
            var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
            void AddPage(Uri uri, string content, string mediaType) => gateway.AddResponse(uri, () => new AppHttpResponse(uri,
                new HttpResponseMessage { Content = new StringContent(content, Encoding.UTF8, mediaType) },
                new MemoryStream(Encoding.UTF8.GetBytes(content))));
            if (distribution == "table")
            {
                var entries = new List<object>();
                for (int index = 0; index < 64; index++)
                {
                    entries.Add(new { md5, url_diff = $"https://files.invalid/diff-{index}.zip" });
                }
                entries.AddRange(new[] { missing, mirror, later }.Select(uri => new { md5, url = uri.AbsoluteUri }));
                AddPage(page, """
                    <!DOCTYPE html>
                    <html><head><meta name="bmstable" content="./header.json"></head><body>
                    <?/* 표 시작 */?>
                    <table id="table_int"><tr><td>Atharnal</td></tr></table>
                    <?/* 표 끝 */?>
                    </body></html>
                    """, "text/html");
                AddPage(header, """{"data_url":"data.json"}""", "application/json");
                AddPage(data, System.Text.Json.JsonSerializer.Serialize(entries), "application/json");
            }
            else
            {
                AddPage(page, html, "text/html");
                byte[] additionalArchive = CollectionZip(("Mirror Song/bga-only.bms", chart), ("Mirror Song/mirror.wav", [17]));
                gateway.AddResponse(additional, () => new AppHttpResponse(additional, new MemoryStream(additionalArchive)));
                gateway.AddResponse(additionalMirror, () => new AppHttpResponse(additionalMirror, new MemoryStream(additionalArchive)));
            }
            gateway.AddResponse(missing, () => throw new HttpRequestException("Main link is missing.", null, System.Net.HttpStatusCode.NotFound));
            gateway.AddResponse(mirror, () => new AppHttpResponse(mirror, new MemoryStream(archive)));
            gateway.AddResponse(later, () => new AppHttpResponse(later, new MemoryStream(laterArchive)));
            using var metadata = new StagedResponseHandler();
            void AddMetadata(string uri, object response) =>
                metadata.Stage(new Uri(uri), System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(response), holdBody: false, contentType: "application/json");
            if (ingress == "Lr2Ir")
            {
                AddMetadata("https://lr2ir.com/api/charts/" + md5, new { chart = new { md5, body_url = page.AbsoluteUri } });
            }
            if (ingress == "BmsSearch")
            {
                AddMetadata("https://api.bmssearch.net/v1/patterns/" + md5, new { bms = new { id = "work" } });
                AddMetadata("https://api.bmssearch.net/v1/bmses/work", new { id = "work", downloads = new[] { new { url = page.AbsoluteUri } } });
            }
            metadata.ReleaseAll();
            var dialogs = new RecordingPlaylistUrlDialogService();
            PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
                () => new PlaylistUrlAcquisitionOptionsSnapshot
                {
                    AutoInstall = true,
                    ScanBmsFilesOnStartup = true,
                    EnabledCollectionSources = [ingress is "Lr2Ir" or "BmsSearch" ? ingress : "Urls"],
                    CollectionConcurrency = 1
                },
                new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }),
                ownedInstallSink: fixture.Owner.TryEnqueue,
                browserSink: _ => Assert.Fail("取得成功はブラウザーを開きません。"),
                dialogService: dialogs, installCompletion: fixture.Owner.WaitForIdleAsync, library: fixture.Library,
                collectionAdmission: fixture.Owner.AdmitPlaylistCollection, manualInstall: fixture.Owner.CreatePlaylistManualInstallSession,
                externalLookup: new PlaylistExternalPackageLookupService(new AppPlaylistExternalPackageLookupHttpClient(new AppHttpClient(metadata, 10000, TimeProvider.System))));
            PlaylistDetailRow row = new PlaylistDetailSourceRow(CreatePlaylistEntry(distribution == "legacy" ? string.Empty : md5, page.AbsoluteUri), resolvedChart: null).CreateViewRow();
            PlaylistDetailRow duplicate = new PlaylistDetailSourceRow(CreatePlaylistEntry(md5, page.AbsoluteUri), resolvedChart: null).CreateViewRow();

            if (ingress == "cell") { await workspace.RunSinglePlaylistUrlAsync(row, isDiffUrl: false); }
            else if (ingress == "bulk") { await workspace.RunPlaylistUrlActionAsync([row, duplicate], isDiffUrl: false); }
            else { await workspace.RunPlaylistExternalPackageLookupAsync([row]); }

            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            Assert.IsFalse(metadata.RequestStarted.Task.IsCompleted, "未登録のメタ照会が発生しました。");
            CollectionAssert.AreEqual(distribution == "table" ? new[] { page, header, data, missing, mirror } : new[] { page, missing, mirror }, gateway.RequestedUris);
            string installed = Directory.GetFiles(fixture.LibraryRoot, "mirror-only.bms", SearchOption.AllDirectories).Single();
            CollectionAssert.AreEqual(chart, File.ReadAllBytes(installed));
            CollectionAssert.AreEqual(audio, File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(installed)!, "mirror.wav")));
            Assert.IsTrue(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(md5));
            Assert.IsEmpty(Directory.GetFiles(fixture.LibraryRoot, "later-only.bms", SearchOption.AllDirectories));
        }
        finally { Directory.Delete(staging, recursive: true); }
    }

    /// <summary>列の指定をページの役割に反映し、後順位の追加素材も実譜面で照合します。依存本体とMD5のないURLは実譜面があれば受理します。</summary>
    [TestMethod]
    [DataRow("diff-known")]
    [DataRow("diff-unknown")]
    [DataRow("body-known")]
    [DataRow("body-unknown")]
    [DataRow("dependency")]
    [DataRow("cancel")]
    [DoNotParallelize]
    public async Task ManualColumn_UsesOnlyItsRoleAndChecksRealChartBytes(string purpose)
    {
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, true, false);
        fixture.Options = fixture.CreateOptions(enabled: true, deleteSource: false, keepNewPending: false);
        await fixture.InitializeAsync();
        string staging = TempDirectoryPublisher.Get("url-purpose");
        try
        {
            bool cancel = purpose == "cancel";
            bool diff = cancel || purpose.StartsWith("diff-", StringComparison.Ordinal);
            bool known = !purpose.EndsWith("-unknown", StringComparison.Ordinal);
            bool dependency = purpose == "dependency";
            string label = diff ? "差分" : "本体";
            bool additional = purpose is "diff-unknown" or "body-known" or "dependency";
            string lastLabel = additional ? "追加BGA" : label + "ミラー";
            Uri page = new("https://manbow.nothing.sh/event/event.cgi?action=More_def&num=52&event=1");
            Uri sibling = new("https://files.invalid/sibling.zip");
            Uri wrongRole = new("https://files.invalid/other-role.zip");
            Uri expired = new("https://files.invalid/timeout.zip");
            Uri broken = new("https://files.invalid/broken.zip");
            Uri wrong = new("https://files.invalid/wrong-md5.zip");
            Uri correct = new("https://files.invalid/correct.zip");
            string html = $"""
                <table><tr><th>Download Address</th><td>
                <a href="{wrongRole}">{(diff ? "本体" : "差分")}</a><br>
                <a href="{expired}">{label}</a><br>
                <a href="{broken}">{lastLabel}</a><br>
                <a href="{wrong}">ミラー</a><br>
                <a href="{correct}">ミラー</a>
                </td></tr></table>
                """;
            byte[] wanted = Encoding.ASCII.GetBytes("#TITLE Valid Song\n#ARTIST Test\n#BPM 120\n#PLAYLEVEL 1\n#WAV01 tone.wav\n#00111:01\n");
            byte[] other = Encoding.ASCII.GetBytes("#TITLE Other Song\n#ARTIST Test\n#BPM 120\n#PLAYLEVEL 2\n#WAV01 tone.wav\n#00111:01\n");
            string? md5 = known ? Convert.ToHexStringLower(MD5.HashData(wanted)) : null;
            var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
            gateway.AddResponse(page, () => new AppHttpResponse(page,
                new HttpResponseMessage { Content = new StringContent(html, Encoding.UTF8, "text/html") },
                new MemoryStream(Encoding.UTF8.GetBytes(html))));

            void AddFile(Uri uri, byte[] bytes) => gateway.AddResponse(uri, () => new AppHttpResponse(uri, new MemoryStream(bytes)));
            AddFile(broken, additional ? CollectionZip(("Movie/bga.dat", [1, 2, 3])) : [1, 2, 3]);
            AddFile(wrong, CollectionZip(("Other Song/other.bms", other), ("Other Song/tone.wav", [1])));
            AddFile(correct, CollectionZip(("Valid Song/wanted.bms", wanted), ("Valid Song/tone.wav", [2])));
            PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
                () => new PlaylistUrlAcquisitionOptionsSnapshot
                {
                    AutoInstall = true,
                    ScanBmsFilesOnStartup = true,
                    EnabledCollectionSources = ["GingerRush", "Urls"],
                    CollectionConcurrency = 1
                },
                new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }),
                ownedInstallSink: fixture.Owner.TryEnqueue,
                browserSink: _ => Assert.Fail("候補が残っている間はブラウザーを起動しません。"),
                dialogService: new RecordingPlaylistUrlDialogService(), installCompletion: fixture.Owner.WaitForIdleAsync,
                library: fixture.Library, manualInstall: fixture.Owner.CreatePlaylistManualInstallSession);
            PlaylistDetailRow row = new PlaylistDetailSourceRow(CreatePlaylistEntry(md5 ?? string.Empty,
                diff ? sibling.AbsoluteUri : page.AbsoluteUri, diff ? page.AbsoluteUri : dependency ? sibling.AbsoluteUri : null),
                resolvedChart: null).CreateViewRow();

            gateway.AddResponse(expired, () =>
            {
                if (cancel) { workspace.CancelPlaylistUrlDownload(); }
                throw new OperationCanceledException("Header deadline reached.");
            });

            if (cancel)
            {
                await Assert.ThrowsAsync<OperationCanceledException>(() => workspace.RunSinglePlaylistUrlAsync(row, diff));
                CollectionAssert.AreEqual(new[] { page, expired }, gateway.RequestedUris);
                Assert.IsEmpty(Directory.GetFiles(fixture.LibraryRoot, "wanted.bms", SearchOption.AllDirectories));
                Assert.IsEmpty(fixture.Library.ChartPackagesPending);
                return;
            }
            await workspace.RunSinglePlaylistUrlAsync(row, diff);

            bool exact = known && !dependency;
            CollectionAssert.AreEqual(exact ? new[] { page, expired, broken, wrong, correct } : new[] { page, expired, broken, wrong },
                gateway.RequestedUris);
            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            string adopted = Directory.GetFiles(fixture.LibraryRoot, exact ? "wanted.bms" : "other.bms", SearchOption.AllDirectories).Single();
            CollectionAssert.AreEqual(exact ? wanted : other, File.ReadAllBytes(adopted));
        }
        finally { Directory.Delete(staging, recursive: true); }
    }

    /// <summary>一括で同じURLを選んだ異なるMD5をそれぞれ照合し、先の一致が後の譜面のミラー探索を省略させないことを確認します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public async Task ManualBatch_SameUrlAndDifferentMd5ReuseFirstArchiveThenTryNextMirror()
    {
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, true, false);
        fixture.Options = fixture.CreateOptions(enabled: true, deleteSource: false, keepNewPending: false);
        await fixture.InitializeAsync();
        string staging = TempDirectoryPublisher.Get("url-multiple-md5");
        try
        {
            Uri page = new("https://manbow.nothing.sh/event/event.cgi?action=More_def&num=62&event=1");
            Uri primary = new("https://files.invalid/primary.zip");
            Uri mirror = new("https://files.invalid/mirror.zip");
            string html = $"<table><tr><th>Download Address</th><td><a href='{primary}'>本体</a><br><a href='{mirror}'>本体ミラー</a></td></tr></table>";
            var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
            gateway.AddResponse(page, () => new AppHttpResponse(page,
                new HttpResponseMessage { Content = new StringContent(html, Encoding.UTF8, "text/html") },
                new MemoryStream(Encoding.UTF8.GetBytes(html))));
            PlaylistDetailRow AddWork(Uri uri, string title, byte sound)
            {
                byte[] chart = Encoding.ASCII.GetBytes("#TITLE " + title + "\n#ARTIST Test\n#BPM 120\n#PLAYLEVEL 1\n#WAV01 tone.wav\n#00111:01\n");
                byte[] bytes = CollectionZip(($"{title}/{title}.bms", chart), ($"{title}/tone.wav", [sound]));
                gateway.AddResponse(uri, () => new AppHttpResponse(uri, new MemoryStream(bytes)));
                return new PlaylistDetailSourceRow(CreatePlaylistEntry(Convert.ToHexStringLower(MD5.HashData(chart)), page.AbsoluteUri), null).CreateViewRow();
            }
            PlaylistDetailRow a = AddWork(primary, "First", 2);
            PlaylistDetailRow b = AddWork(mirror, "Second", 7);
            int installRequests = 0;
            PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
                () => new PlaylistUrlAcquisitionOptionsSnapshot { AutoInstall = true, ScanBmsFilesOnStartup = true },
                new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }),
                ownedInstallSink: request => { installRequests++; return fixture.Owner.TryEnqueue(request); },
                dialogService: new RecordingPlaylistUrlDialogService(), installCompletion: fixture.Owner.WaitForIdleAsync,
                library: fixture.Library, manualInstall: fixture.Owner.CreatePlaylistManualInstallSession);

            await workspace.RunPlaylistUrlActionAsync([a, b], isDiffUrl: false);

            CollectionAssert.AreEqual(new[] { page, primary, mirror }, gateway.RequestedUris);
            Assert.AreEqual(2, gateway.OpenWriteCount);
            Assert.AreEqual(1, installRequests);
            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            Assert.IsTrue(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(GridRowResolver.GetPlaylistExternalPackageLookupMd5(a)));
            Assert.IsTrue(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(GridRowResolver.GetPlaylistExternalPackageLookupMd5(b)));
        }
        finally { Directory.Delete(staging, recursive: true); }
    }

    /// <summary>単体・一括の実取得と実導入・推定を通し、保留の正本、DB行、bytesを取得終端後も保ち、後の明示導入を成立させます。</summary>
    /// <remarks>HTTP応答だけを固定します。空TITLEによる実推定の保留を必須とし、推定結果を注入しません。管理sessionの初期化を共有するため非並列です。
    /// ZIPのpreview.oggを同梱資源に使い、空TITLEの譜面を一式1件として扱います。</remarks>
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
            var gateway = new RecordingPlaylistUrlDownloadGateway(staging);
            Uri uri = new("https://example.invalid/pending.zip");
            string[] names = ["first.bms", "second.bms"];
            int expectedCount = ingress == "single" ? 1 : 2;
            byte[][] contents = [.. Enumerable.Range(0, expectedCount).Select(index => Encoding.ASCII.GetBytes(
                "#TITLE\n#ARTIST\n#BPM 120\n#PLAYLEVEL 1\n#WAV01 sound.wav\n#00111:01\n#GENRE distinct-" + index + "\n"))];
            byte[] archive = CollectionZip([("preview.ogg", new byte[] { 9 }), .. names.Take(expectedCount).Select((name, index) => (name, contents[index]))]);
            gateway.AddResponse(uri, () => new AppHttpResponse(uri, new MemoryStream(archive, writable: false)));
            PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
                () => new PlaylistUrlAcquisitionOptionsSnapshot { ScanBmsFilesOnStartup = true, AutoInstall = true },
                new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }),
                ownedInstallSink: fixture.Owner.TryEnqueue,
                dialogService: new RecordingPlaylistUrlDialogService(),
                installCompletion: fixture.Owner.WaitForIdleAsync, library: fixture.Library,
                manualInstall: fixture.Owner.CreatePlaylistManualInstallSession);
            object row = CreatePlaylistUrlRow(uri.AbsoluteUri, null);
            if (ingress == "single") { await workspace.RunSinglePlaylistUrlAsync(row, false); }
            else { await workspace.RunPlaylistUrlActionAsync([row, CreatePlaylistUrlRow(uri.AbsoluteUri, null)], false); }
            await fixture.Owner.WaitForIdleAsync();

            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            CollectionAssert.AreEqual(new[] { uri }, gateway.RequestedUris);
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
                foreach (string name in names.Take(expectedCount))
                {
                    string destination = Path.Combine(fixture.Destination, name);
                    Assert.IsTrue(File.Exists(destination));
                    Assert.IsNotNull(db.Find<LR2SongDB.song>(destination));
                    Assert.IsTrue(fixture.Library.BmsCharts.Any(chart => string.Equals(chart.Path, destination, StringComparison.OrdinalIgnoreCase)));
                    int index = Array.IndexOf(names, name);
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
