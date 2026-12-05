using System.Collections.ObjectModel;
using System.Net;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using Ribbit.Net;

namespace BeMusicSeeker.Tests;


[TestClass]
public sealed partial class BmsPlaylistExternalLoadTests
{
    // MSTestが各ケースの実行前に必ず注入します。
    public TestContext TestContext { get; set; } = null!;

    private readonly BeMusicSeeker.Properties.Settings testSettings = TestSettingsFactory.CreateIsolatedSettings();

    /// <summary>新規表作成へ利用者指定の出力除外maskを渡し、既定maskへ戻る設定接続の漏れを検出します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void CreateBMSTable_UsesPlaylistDefaultIgnoreFolderOutputSetting()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        testSettings.PlaylistDefaultIgnoreFolderOutput =
            (int)LR2SongDBExtended.playlist.CustomFolderType.AllFolders;
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistExternalLoadTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, lr2PlaylistFolderSynchronization: new TestLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath), uiScheduler: new TestUiScheduler(() => null), settings: testSettings)
            {
                BMSTables = new ObservableCollection<BMSTable>()
            };

            BMSTable table = playlist.CreateBMSTable();

            Assert.AreEqual(LR2SongDBExtended.playlist.CustomFolderType.AllFolders, table.ignore_folder_output);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>既存表を再取得すると新規表の出力除外設定より既存表のmaskを優先し、利用者設定の上書きを防ぎます。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task LoadExternalTableAsync_BaseTablePreservesIgnoreFolderOutput()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        testSettings.PlaylistDefaultIgnoreFolderOutput =
            (int)LR2SongDBExtended.playlist.CustomFolderType.AllFolders;
        LR2SongDBExtended.playlist.CustomFolderType expectedMask = LR2SongDBExtended.playlist.CustomFolderType.UserFolder
            | LR2SongDBExtended.playlist.CustomFolderType.LastPlaySortFolder;
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistExternalLoadTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string headerJsonPath = Path.Combine(tempDirectory, "header.json");
            string scoreJsonPath = Path.Combine(tempDirectory, "score.json");
            File.WriteAllBytes(headerJsonPath, CreateUtf8BomBytes("{\"name\":\"PreserveMaskImport\",\"symbol\":\"P\",\"data_url\":\"./score.json\"}"));
            File.WriteAllBytes(scoreJsonPath, CreateUtf8BomBytes("[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"Song\",\"artist\":\"Artist\",\"level\":\"1\"}]"));

            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, lr2PlaylistFolderSynchronization: new TestLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath), uiScheduler: new TestUiScheduler(() => null), settings: testSettings);
            var baseTable = new BMSTable
            {
                ignore_folder_output = expectedMask
            };

            BMSTable table = await playlist.ExternalSyncOwner.LoadExternalTableAsync(new Uri(headerJsonPath), baseTable);

            Assert.AreEqual(expectedMask, table.ignore_folder_output);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>BOM付きUTF-8ヘッダーと相対data_urlの実ファイルを読み、日本語の名称・記号と譜面識別子・タイトルを欠落させません。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task LoadExternalTableAsync_BomHeaderAndRelativeDataUrl_LoadsSuccessfully()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistExternalLoadTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string headerJsonPath = Path.Combine(tempDirectory, "header.json");
            string scoreJsonPath = Path.Combine(tempDirectory, "score.json");
            File.WriteAllBytes(headerJsonPath, CreateUtf8BomBytes("{\r\n\"name\":\"Samalite難易度表\",\r\n\"symbol\":\"夏\",\r\n\"data_url\":\"./score.json\",\r\n\"level_order\":[1,2]\r\n}"));
            File.WriteAllBytes(scoreJsonPath, CreateUtf8BomBytes("[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"Test Song\",\"artist\":\"Test Artist\",\"level\":\"1\"}]"));

            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, lr2PlaylistFolderSynchronization: new TestLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath), uiScheduler: new TestUiScheduler(() => null), settings: testSettings);

            BMSTable table = await playlist.ExternalSyncOwner.LoadExternalTableAsync(new Uri(headerJsonPath));

            Assert.AreEqual("Samalite難易度表", table.name);
            Assert.AreEqual("夏", table.symbol);
            Assert.AreEqual("./score.json", table.data_url);
            Assert.AreEqual(1, table.entries.Count);
            Assert.AreEqual("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", table.entries.Single().md5);
            Assert.AreEqual("Test Song", table.entries.Single().title);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>取得済みShift_JISのHTMLから通常の相対header/dataを保持して各一回だけ取得し、解析の再取得・別表採用・外部副資源通信を検出します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task LoadExternalTableAsync_UsesFetchedHtmlWithoutParserNetworkRequests()
    {
        var httpServers = new List<SingleRequestHttpServer>();
        var httpRequests = new List<Task>();
        SingleRequestHttpServer OwnHttpServer(SingleRequestHttpServer ownedServer) { httpServers.Add(ownedServer); return ownedServer; }

        using var httpOperation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        httpOperation.CancelAfter(TimeSpan.FromSeconds(30));
        SingleRequestHttpServer? parserNetworkServer = null;

        Exception? httpFailure = null;
        RecordedExternalTableHttpMessageHandler? handler = null;
        HttpClient? transport = null;
        try
        {
            string parserFallbackHtml =
                "<html><head><meta name=\"bmstable\" content=\"../headers/alternate.json\"></head>"
                + "<body>table B</body></html>";
            parserNetworkServer = OwnHttpServer(new SingleRequestHttpServer(httpOperation.Token, Encoding.UTF8.GetBytes(parserFallbackHtml)));

            Uri pageUri = new(parserNetworkServer.Address, "pages/start.html");
            const string rawHeader = "../headers/表の定義.json?group=a&copy=1";
            Uri headerUri = new(pageUri, rawHeader);
            Uri dataUri = new(parserNetworkServer.Address, "data/rows.json");
            Uri alternateHeaderUri = new(parserNetworkServer.Address, "headers/alternate.json");
            Uri alternateDataUri = new(parserNetworkServer.Address, "data/alternate.json");
            Uri externalDtdUri = new(parserNetworkServer.Address, "doctype/table.dtd");

            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            string pageHtml = "<!DOCTYPE html SYSTEM \"" + externalDtdUri.AbsoluteUri + "\">"
                + "<html><head><META ChArSeT='Shift_JIS'>"
                + "<META CoNtEnT='../headers/表の定義.json?group=a&amp;copy=1' NaMe=BMSTABLE></head>"
                + "<body><img src='" + externalDtdUri.AbsoluteUri + "'>"
                + "<script src='" + externalDtdUri.AbsoluteUri + "'></script>table A</body></html>";
            var responses = new Dictionary<Uri, string>
            {
                [pageUri] = pageHtml,
                [headerUri] = "{\"name\":\"Table A\",\"symbol\":\"A\",\"data_url\":\"../data/rows.json\"}",
                [dataUri] = "[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"Song A\",\"artist\":\"Artist A\",\"level\":\"1\"}]",
                [alternateHeaderUri] = "{\"name\":\"Table B\",\"symbol\":\"B\",\"data_url\":\"../data/alternate.json\"}",
                [alternateDataUri] = "[{\"md5\":\"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\",\"title\":\"Song B\",\"artist\":\"Artist B\",\"level\":\"2\"}]"
            };
            handler = new RecordedExternalTableHttpMessageHandler(responses, pageUri);
            transport = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
            var appHttpClient = new AppHttpClient(transport, TimeProvider.System);
            var recommendedTableOwner = new PlaylistRecommendedTableOwner(
                static _ => Task.FromException<WalkureScoreInput>(new InvalidOperationException("内蔵推薦はこのケースの対象外です。")),
                new PlaylistOperationNotificationOwner(),
                static () => new CustomFolderOutputSettingsSnapshot());
            var externalOwner = new PlaylistExternalSyncOwner(
                appHttpClient,
                recommendedTableOwner,
                (_, _) => { },
                static () => false,
                static _ => { },
                customFolderOutputSettingsProvider: static () => new CustomFolderOutputSettingsSnapshot());

            BMSTable table = await SingleRequestHttpServer.AwaitOperationAsync(externalOwner.LoadExternalTableAsync(pageUri, cancellationToken: httpOperation.Token), httpRequests, httpOperation.Token);

            Assert.AreEqual("Table A", table.name);
            Assert.AreEqual("A", table.symbol);
            Assert.AreEqual(1, table.entries.Count);
            Assert.AreEqual("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", table.entries.Single().md5);
            Assert.AreEqual("Song A", table.entries.Single().title);
            Assert.AreEqual(pageUri, table.Page_url);
            Assert.AreEqual(rawHeader, table.Header_url.OriginalString);
            Assert.AreEqual("../data/rows.json", table.Data_url.OriginalString);
            Assert.AreEqual(headerUri, table.GetAbsoluteHeaderUrl());
            Assert.AreEqual(dataUri, table.GetAbsoluteDataUrl());
            Assert.AreEqual(1, handler.GetRequestCount(pageUri));
            Assert.AreEqual(1, handler.GetRequestCount(headerUri));
            Assert.AreEqual(1, handler.GetRequestCount(dataUri));
            Assert.AreEqual(3, handler.RequestUris.Count);
            Assert.AreEqual(string.Empty, parserNetworkServer.RequestMethod, parserNetworkServer.Diagnostics);
        }
        catch (Exception failure) { httpFailure = failure; throw; }
        finally
        {
            using var httpCleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            httpOperation.Cancel();
            transport?.CancelPendingRequests();
            try { await SingleRequestHttpServer.CompleteCleanupAsync(httpCleanup.Token, httpFailure, httpRequests, httpServers.ToArray()); }
            finally
            {
                if (httpRequests.All(task => task.IsCompleted)) { transport?.Dispose(); handler?.Dispose(); }
            }
        }
    }

    /// <summary>slash付きページへの実転送後に相対header/dataを各一回だけ辿り、元pageとentry本体・差分の意味を保持します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task LoadExternalTableAsync_RedirectedPageResolvesRelativeHeaderAndData()
    {
        var httpServers = new List<SingleRequestHttpServer>();
        var httpRequests = new List<Task>();
        SingleRequestHttpServer OwnHttpServer(SingleRequestHttpServer ownedServer) { httpServers.Add(ownedServer); return ownedServer; }

        using var httpOperation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        httpOperation.CancelAfter(TimeSpan.FromSeconds(30));

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(httpOperation.Token);
        HttpClient? transport = null;
        Task<BMSTable>? loading = null;
        Exception? failure = null;
        try
        {
            transport = new HttpClient();
            SingleRequestHttpServer final = OwnHttpServer(SingleRequestHttpServer.StartFiniteResponses(httpOperation.Token, [
                new("/tables/", Encoding.UTF8.GetBytes("<html><head><meta name=\"bmstable\" content=\"meta/header.json\"></head></html>")),
                new("/tables/meta/header.json", Encoding.UTF8.GetBytes("{\"name\":\"Page redirect\",\"symbol\":\"P\",\"data_url\":\"../data/rows.json\"}")),
                new("/tables/data/rows.json", Encoding.UTF8.GetBytes(RedirectedRelativeEntries))]));
            SingleRequestHttpServer source = OwnHttpServer(new SingleRequestHttpServer(httpOperation.Token, [], responseStatusCode: HttpStatusCode.Redirect,
                additionalResponseHeaders: "Location: " + new Uri(final.Address, "tables/").AbsoluteUri + "\r\n"));
            Uri originalPage = new(source.Address, "tables");
            loading = CreateRedirectExternalOwner(transport).LoadExternalTableAsync(originalPage, cancellationToken: cancellation.Token);
            BMSTable table = await SingleRequestHttpServer.AwaitOperationAsync(loading, httpRequests, httpOperation.Token);
            Assert.AreEqual("Page redirect", table.name);
            Assert.AreEqual(originalPage, table.Page_url);
            Assert.AreEqual(new Uri(final.Address, "tables/meta/header.json"), table.GetAbsoluteHeaderUrl());
            AssertRedirectedEntries(table, new Uri(final.Address, "tables/data/rows.json"),
                new Uri(final.Address, "tables/packages/song.zip?Token=A"), new Uri(final.Address, "tables/data/patches/fix.zip?Key=B"));
            CollectionAssert.AreEqual(new[] { "/tables" }, source.RequestTargets);
            CollectionAssert.AreEqual(new[] { "/tables/", "/tables/meta/header.json", "/tables/data/rows.json" }, final.RequestTargets);
            await (Task.WhenAll(source.Completion, final.Completion)).WaitAsync(httpOperation.Token);
        }
        catch (Exception ex) { failure = ex; throw; }
        finally
        {
            using var httpCleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            cancellation.Cancel();
            httpOperation.Cancel();
            transport?.CancelPendingRequests();
            Task[] owned = httpRequests.Concat(new Task?[] { loading }.OfType<Task>()).ToArray();
            try { await SingleRequestHttpServer.CompleteCleanupAsync(httpCleanup.Token, failure, owned, httpServers.ToArray()); }
            finally { if (owned.All(task => task.IsCompleted)) { transport?.Dispose(); } }
        }
    }

    /// <summary>直接headerの実転送後のdirectoryから相対dataを取得し、次回同期用の元headerを転送先へ置換しないことを確認します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task LoadExternalTableAsync_RedirectedDirectHeaderPreservesSourceAndResolvesData()
    {
        var httpServers = new List<SingleRequestHttpServer>();
        var httpRequests = new List<Task>();
        SingleRequestHttpServer OwnHttpServer(SingleRequestHttpServer ownedServer) { httpServers.Add(ownedServer); return ownedServer; }

        using var httpOperation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        httpOperation.CancelAfter(TimeSpan.FromSeconds(30));

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(httpOperation.Token);
        HttpClient? transport = null;
        Task<BMSTable>? loading = null;
        Exception? failure = null;
        try
        {
            transport = new HttpClient();
            SingleRequestHttpServer final = OwnHttpServer(SingleRequestHttpServer.StartFiniteResponses(httpOperation.Token, [
                new("/definitions/header.json", Encoding.UTF8.GetBytes("{\"name\":\"Header redirect\",\"symbol\":\"H\",\"data_url\":\"../rows/data.json\"}")),
                new("/rows/data.json", Encoding.UTF8.GetBytes(RedirectedRelativeEntries))]));
            SingleRequestHttpServer source = OwnHttpServer(new SingleRequestHttpServer(httpOperation.Token, [], responseStatusCode: HttpStatusCode.Redirect,
                additionalResponseHeaders: "Location: " + new Uri(final.Address, "definitions/header.json").AbsoluteUri + "\r\n"));
            Uri originalHeader = new(source.Address, "old/header.json");
            loading = CreateRedirectExternalOwner(transport).LoadExternalTableAsync(originalHeader, cancellationToken: cancellation.Token);
            BMSTable table = await SingleRequestHttpServer.AwaitOperationAsync(loading, httpRequests, httpOperation.Token);
            Assert.AreEqual("Header redirect", table.name);
            Assert.IsNull(table.Page_url);
            Assert.AreEqual(originalHeader, table.Header_url);
            AssertRedirectedEntries(table, new Uri(final.Address, "rows/data.json"),
                new Uri(final.Address, "packages/song.zip?Token=A"), new Uri(final.Address, "rows/patches/fix.zip?Key=B"));
            CollectionAssert.AreEqual(new[] { "/old/header.json" }, source.RequestTargets);
            CollectionAssert.AreEqual(new[] { "/definitions/header.json", "/rows/data.json" }, final.RequestTargets);
            await (Task.WhenAll(source.Completion, final.Completion)).WaitAsync(httpOperation.Token);
        }
        catch (Exception ex) { failure = ex; throw; }
        finally
        {
            using var httpCleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            cancellation.Cancel();
            httpOperation.Cancel();
            transport?.CancelPendingRequests();
            Task[] owned = httpRequests.Concat(new Task?[] { loading }.OfType<Task>()).ToArray();
            try { await SingleRequestHttpServer.CompleteCleanupAsync(httpCleanup.Token, failure, owned, httpServers.ToArray()); }
            finally { if (owned.All(task => task.IsCompleted)) { transport?.Dispose(); } }
        }
    }

    /// <summary>Atharnal由来の本文に続く記法を含むHTMLでも、実metaと後置baseからヘッダーを取得できます。
    /// dataの実転送先を公開基準にして相対entryを読み、取得済み表の実登録・別readonly DB・新readerでも同じ参照と元同期元を保ちます。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RegistrateExternalTableAsync_RedirectedDataPreservesReferencesAfterDatabaseReload(bool htmlPage)
    {
        var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var httpServers = new List<SingleRequestHttpServer>();
        var httpRequests = new List<Task>();
        SingleRequestHttpServer OwnHttpServer(SingleRequestHttpServer ownedServer) { httpServers.Add(ownedServer); return ownedServer; }

        using var httpOperation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        httpOperation.CancelAfter(TimeSpan.FromSeconds(30));

        string directory = Path.Combine(migrationWorkspace.RootDirectory, nameof(BmsPlaylistExternalLoadTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(httpOperation.Token);
        TestBmsPlaylist? playlist = null, reader = null;
        Task? operation = null;
        Exception? failure = null;
        var acceptedWork = new System.Collections.Concurrent.ConcurrentQueue<(string Store, Task Work)>();
        var releaseWork = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        void OwnStartupWork(TestBmsPlaylist store, string storeName)
        {
            store.StartupBackgroundTaskScheduler = (_, _, _, work) =>
            {
                // 元のHTTP/DB/BMT観測までは保持し、受理した実delegateを一度呼ぶunwrapped Taskを所有する。
                var task = Task.Run(async () =>
                {
                    await releaseWork.Task.ConfigureAwait(false);
                    await work().ConfigureAwait(false);
                });
                acceptedWork.Enqueue((storeName, task));
                return true;
            };
        }

        try
        {
            SingleRequestHttpServer final = OwnHttpServer(new SingleRequestHttpServer(httpOperation.Token, Encoding.UTF8.GetBytes(RedirectedRelativeEntries)));
            Uri finalData = new(final.Address, "published/current/rows.json");
            SingleRequestHttpServer redirect = OwnHttpServer(new SingleRequestHttpServer(httpOperation.Token, [], responseStatusCode: HttpStatusCode.Redirect,
                additionalResponseHeaders: "Location: " + finalData.AbsoluteUri + "\r\n"));
            string json = "{\"name\":\"Data redirect\",\"symbol\":\"D\",\"data_url\":\""
                + new Uri(redirect.Address, "old/rows.json").AbsoluteUri + "\"}";
            string headerPath = htmlPage ? "/published/表の定義.json?group=a&copy=1" : "/definitions/header.json";
            string headerTarget = new Uri(new Uri("http://localhost"), headerPath).PathAndQuery;
            const string pagePath = "/definitions/index.html";
            SingleRequestHttpServer header;
            if (htmlPage)
            {
                const string html = """
                    <html><head>
                      <!-- <meta name="bmstable" content="wrong-comment.json"> -->
                      <META ChArSeT='UTF-8'>
                      <META CoNtEnT='表の定義.json?group=a&amp;copy=1' NaMe=BMSTABLE>
                      <base target="_blank"><base href="../published/"><base href="/wrong/">
                    </head><body>
                      <div name="bmstable" content="wrong-element.json"></div>
                      <?/* 표 시작 */?>
                      <table id="table_int"><tr><td>Atharnal</td></tr></table>
                      <?/* 표 끝 */?>
                    </body></html>
                    """;
                header = OwnHttpServer(SingleRequestHttpServer.StartFiniteResponses(httpOperation.Token, [
                    new(pagePath, Encoding.UTF8.GetBytes(html)),
                    new(headerTarget, Encoding.UTF8.GetBytes(json))
                ]));
            }
            else
            {
                header = OwnHttpServer(new SingleRequestHttpServer(httpOperation.Token, Encoding.UTF8.GetBytes(json)));
            }
            string songPath = CreateTempSongDbPath(databaseScope, directory);
            playlist = new TestBmsPlaylist(databaseScope, songPath, null, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(), () => new BeatorajaBmtOptionsSnapshot(), () => new CustomFolderOutputSettingsSnapshot { OperationModeLR2DB = false }, uiScheduler: new TestUiScheduler(() => null))
            { BMSTables = new ObservableCollection<BMSTable>() };
            OwnStartupWork(playlist, nameof(playlist));
            Uri storedHeader = new(header.Address, headerPath);
            Uri? originalPage = htmlPage ? new Uri(header.Address, pagePath) : null;
            Task<BMSTable> loading = playlist.ExternalSyncOwner.LoadExternalTableAsync(originalPage ?? storedHeader, cancellationToken: cancellation.Token);
            operation = loading;
            BMSTable loaded = await SingleRequestHttpServer.AwaitOperationAsync(loading, httpRequests, httpOperation.Token);
            Uri expectedUrl = new(final.Address, "published/packages/song.zip?Token=A");
            Uri expectedDiff = new(final.Address, "published/current/patches/fix.zip?Key=B");
            AssertRedirectedEntries(loaded, finalData, expectedUrl, expectedDiff);
            Task<BMSTable> registration = playlist.ExternalSyncOwner.RegistrateExternalTableAsync(loaded, false, "redirect-data-test", cancellation.Token);
            operation = registration;
            BMSTable registered = await SingleRequestHttpServer.AwaitOperationAsync(registration, httpRequests, httpOperation.Token);
            Assert.AreSame(registered, playlist.BMSTables.Single());
            Assert.AreEqual(originalPage, registered.Page_url);
            Assert.AreEqual(storedHeader, registered.Header_url);
            AssertRedirectedEntries(registered, finalData, expectedUrl, expectedDiff);
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songPath).OpenSongDbReadOnly())
            {
                BMSTable persisted = db.Table<BMSTable>().Single();
                Assert.AreEqual(originalPage, persisted.Page_url);
                Assert.AreEqual(storedHeader, persisted.Header_url);
                Assert.AreEqual(finalData, persisted.GetAbsoluteDataUrl());
                LR2SongDBExtended.playlist_entry entry = db.Table<LR2SongDBExtended.playlist_entry>().Single();
                Assert.AreEqual(expectedUrl, new Uri(entry.url));
                Assert.AreEqual(expectedDiff, new Uri(entry.url_diff));
            }
            reader = new TestBmsPlaylist(databaseScope, songPath, null, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(), () => new BeatorajaBmtOptionsSnapshot(), () => new CustomFolderOutputSettingsSnapshot { OperationModeLR2DB = false }, uiScheduler: new TestUiScheduler(() => null));
            OwnStartupWork(reader, nameof(reader));
            operation = reader.ReloadTablesAsync(exportBeatorajaBmt: false);
            await SingleRequestHttpServer.AwaitOperationAsync(operation, httpRequests, httpOperation.Token);
            BMSTable hydrated = reader.BMSTables.Single();
            reader.EnsurePlaylistEntriesLoaded(hydrated, "redirect-data-test");
            Assert.AreEqual(originalPage, hydrated.Page_url);
            Assert.AreEqual(storedHeader, hydrated.Header_url);
            AssertRedirectedEntries(hydrated, finalData, expectedUrl, expectedDiff);
            CollectionAssert.AreEqual(htmlPage ? new[] { pagePath, headerTarget } : new[] { headerTarget }, header.RequestTargets);
            CollectionAssert.AreEqual(new[] { "/old/rows.json" }, redirect.RequestTargets);
            CollectionAssert.AreEqual(new[] { "/published/current/rows.json" }, final.RequestTargets);
            await (Task.WhenAll(header.Completion, redirect.Completion, final.Completion)).WaitAsync(httpOperation.Token);
        }
        catch (Exception ex) { failure = ex; throw; }
        finally
        {
            using var httpCleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            cancellation.Cancel();
            httpOperation.Cancel();
            Exception? httpJoinFailure = null;
            try { await SingleRequestHttpServer.CompleteCleanupAsync(httpCleanup.Token, failure, httpRequests.Concat(new Task?[] { operation }.OfType<Task>().Where(task => !task.IsCompleted)), httpServers.ToArray()); }
            catch (Exception httpJoinError) { httpJoinFailure = httpJoinError; }
            finally { releaseWork.TrySetResult(); }
            try
            {
                var cleanupFailures = new List<Exception>();

                // 主operationとHTTPのproducer終端後に固定し、store別の実work異常も主失敗と区別する。
                foreach (IGrouping<string, (string Store, Task Work)> storeWork in acceptedWork.ToArray().GroupBy(item => item.Store))
                {
                    var workCompletion = Task.WhenAll(storeWork.Select(item => item.Work));
                    try { await (workCompletion).WaitAsync(httpCleanup.Token); }
                    catch (Exception ex)
                    {
                        cleanupFailures.Add(new InvalidOperationException(
                            "転送テストの任意startup work終了失敗: " + storeWork.Key, workCompletion.Exception ?? ex));
                    }
                }
                foreach (TestBmsPlaylist? store in new[] { reader, playlist })
                {
                    if (store == null) { continue; }
                    try
                    {
                        store.RequestShutdown("redirect-data-test-complete");
                        await (store.WaitForPlaylistMutationIdleAsync()).WaitAsync(httpCleanup.Token);
                        Assert.IsFalse(store.HasShutdownBlockingWork);
                    }
                    catch (Exception ex) { cleanupFailures.Add(ex); }
                }
                try { httpCleanup.Token.ThrowIfCancellationRequested(); Directory.Delete(directory, recursive: true); migrationWorkspace.Dispose(); }
                catch (Exception ex) { cleanupFailures.Add(ex); }
                if (cleanupFailures.Count > 0)
                {
                    var cleanupFailure = new AggregateException(cleanupFailures);
                    if (failure == null) { throw cleanupFailure; }
                    System.Diagnostics.Trace.WriteLine("転送登録のcleanup二次失敗: " + cleanupFailure);
                }

            }
            catch (Exception httpSecondaryError)
            {
                if (httpJoinFailure != null) { throw new AggregateException(httpJoinFailure, httpSecondaryError); }
                if (failure != null) { throw new AggregateException(failure, httpSecondaryError); }
                throw;
            }
            if (httpJoinFailure != null) { throw httpJoinFailure; }
        }
    }

    /// <summary>実転送先headerの本文prefix到達後に取り消し、取得Taskの取消終端とfixture解放前のpeer切断を確認します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task LoadExternalTableAsync_RedirectedBodyCancellationDisposesResponse()
    {
        var httpServers = new List<SingleRequestHttpServer>();
        var httpRequests = new List<Task>();
        SingleRequestHttpServer OwnHttpServer(SingleRequestHttpServer ownedServer) { httpServers.Add(ownedServer); return ownedServer; }

        using var httpOperation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        httpOperation.CancelAfter(TimeSpan.FromSeconds(30));

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(httpOperation.Token);
        HttpClient? transport = null;
        Task<BMSTable>? loading = null;
        Exception? failure = null;
        try
        {
            transport = new HttpClient();
            SingleRequestHttpServer final = OwnHttpServer(new SingleRequestHttpServer(httpOperation.Token, Encoding.UTF8.GetBytes("{\"name\":\"Incomplete\",\"data_url\":\"never.json\"}"), holdBody: true));
            SingleRequestHttpServer source = OwnHttpServer(new SingleRequestHttpServer(httpOperation.Token, [], responseStatusCode: HttpStatusCode.Redirect,
                additionalResponseHeaders: "Location: " + new Uri(final.Address, "header.json").AbsoluteUri + "\r\n"));
            loading = CreateRedirectExternalOwner(transport).LoadExternalTableAsync(new Uri(source.Address, "source.json"), cancellationToken: cancellation.Token);
            await final.WaitForPhaseAsync(final.BodyPrefixSent.Task, "redirected body prefix", loading, source.Completion);
            cancellation.Cancel();
            Task cancelled = SingleRequestHttpServer.AssertClientCancelledAsync(loading);
            await SingleRequestHttpServer.AwaitOperationAsync(cancelled, httpRequests, httpOperation.Token);
            await final.WaitForPhaseAsync(final.ClientDisconnected.Task, "peer disconnected before fixture release", cancelled, source.Completion);
            Assert.IsFalse(final.ReleaseBody.Task.IsCompleted);
            CollectionAssert.AreEqual(new[] { "/source.json" }, source.RequestTargets);
            CollectionAssert.AreEqual(new[] { "/header.json" }, final.RequestTargets);
            await (Task.WhenAll(source.Completion, final.Completion)).WaitAsync(httpOperation.Token);
        }
        catch (Exception ex) { failure = ex; throw; }
        finally
        {
            using var httpCleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            cancellation.Cancel();
            httpOperation.Cancel();
            transport?.CancelPendingRequests();
            Task[] owned = httpRequests.Concat(new Task?[] { loading }.OfType<Task>()).ToArray();
            try { await SingleRequestHttpServer.CompleteCleanupAsync(httpCleanup.Token, failure, owned, httpServers.ToArray()); }
            finally { if (owned.All(task => task.IsCompleted)) { transport?.Dispose(); } }
        }
    }

    private const string RedirectedRelativeEntries = "[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"Redirected song\",\"level\":\"1\",\"url\":\"../packages/song.zip?Token=A\",\"url_diff\":\"patches/fix.zip?Key=B\"}]";

    /// <summary>実loopback通信を使う最小外部取得主体を作り、推薦・補完・出力を対象へ混ぜません。</summary>
    private static PlaylistExternalSyncOwner CreateRedirectExternalOwner(HttpClient transport)
    {
        var recommended = new PlaylistRecommendedTableOwner(
            static _ => Task.FromException<WalkureScoreInput>(new InvalidOperationException("内蔵推薦は対象外です。")),
            new PlaylistOperationNotificationOwner(), static () => new CustomFolderOutputSettingsSnapshot());
        return new PlaylistExternalSyncOwner(new AppHttpClient(transport, TimeProvider.System), recommended,
            (_, _) => { }, static () => false, static _ => { },
            customFolderOutputSettingsProvider: static () => new CustomFolderOutputSettingsSnapshot());
    }

    /// <summary>公開data基準とentry本体・差分を独立した既知の参照先で照合します。</summary>
    private static void AssertRedirectedEntries(BMSTable table, Uri data, Uri url, Uri diff)
    {
        Assert.AreEqual(data, table.GetAbsoluteDataUrl());
        BMSTableEntry entry = table.entries.Single();
        Assert.AreEqual("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", entry.md5);
        Assert.AreEqual("Redirected song", entry.title);
        Assert.AreEqual(url, entry.Url);
        Assert.AreEqual(diff, entry.Url_diff);
    }

    /// <summary>相対data_urlをドライブとUNCのfileヘッダー基準で解決し、上位ディレクトリとUNCホストを失う互換性退行を検出します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void BMSTable_ExternalDataUrlResolutionPreservesDriveFileAndUncRoutes()
    {
        var driveTable = new BMSTable
        {
            Header_url = new Uri("file:///C:/tables/header.json"),
            Data_url = new Uri("../data/score.json", UriKind.Relative)
        };

        Uri driveDataUri = driveTable.GetAbsoluteDataUrl();

        Assert.AreEqual("file", driveDataUri.Scheme);
        Assert.AreEqual("C:/data/score.json", driveDataUri.AbsolutePath);

        var uncTable = new BMSTable
        {
            Header_url = new Uri("file://server/share/tables/header.json"),
            Data_url = new Uri("../data/score.json", UriKind.Relative)
        };

        Uri uncDataUri = uncTable.GetAbsoluteDataUrl();

        Assert.AreEqual("file", uncDataUri.Scheme);
        Assert.AreEqual("server", uncDataUri.Host);
        Assert.AreEqual("/share/data/score.json", uncDataUri.AbsolutePath);
    }

    /// <summary>ヘッダー参照のないHTMLやコメントだけの応答は、同期入口からヘッダー未検出の専用例外を返します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    [DataRow("<html><head><title>No header</title></head><body>moved</body></html>")]
    [DataRow("<!-- maintenance -->")]
    public void LoadExternalTable_HtmlWithoutHeaderMeta_ThrowsHeaderUriNotFound(string html)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistExternalLoadTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string htmlPath = Path.Combine(tempDirectory, "table.html");
            File.WriteAllText(htmlPath, html, Encoding.UTF8);

            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, lr2PlaylistFolderSynchronization: new TestLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath), uiScheduler: new TestUiScheduler(() => null), settings: testSettings);

            Assert.ThrowsExactly<PlaylistHeaderUriNotFoundException>(() => playlist.ExternalSyncOwner.LoadExternalTable(new Uri(htmlPath)));
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>閉じタグの省略や先頭にパス文字列のあるHTML断片から実metaを読み、textarea内のbaseやmetaを使わず表を復元します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    [DataRow("<html><head><meta content=\"header.json\" name=\"bmstable\"><title>unfinished")]
    [DataRow("/tables/<textarea><base href='missing/'><meta name='bmstable' content='ignored.json'></textarea><meta content='header.json' name='bmstable'>")]
    public void LoadExternalTable_WithRealHeaderMeta_LoadsSuccessfully(string html)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistExternalLoadTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string htmlPath = Path.Combine(tempDirectory, "table.html");
            string headerJsonPath = Path.Combine(tempDirectory, "header.json");
            string scoreJsonPath = Path.Combine(tempDirectory, "score.json");
            File.WriteAllText(htmlPath, html, Encoding.UTF8);
            File.WriteAllBytes(headerJsonPath, CreateUtf8BomBytes(
                "{\"name\":\"UnclosedHtml\",\"symbol\":\"U\",\"data_url\":\"./score.json\"}"));
            File.WriteAllBytes(scoreJsonPath, CreateUtf8BomBytes(
                "[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"Song\",\"artist\":\"Artist\",\"level\":\"1\"}]"));

            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, lr2PlaylistFolderSynchronization: new TestLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath), uiScheduler: new TestUiScheduler(() => null), settings: testSettings);

            BMSTable table = playlist.ExternalSyncOwner.LoadExternalTable(new Uri(htmlPath));

            Assert.AreEqual(new Uri(headerJsonPath), table.GetAbsoluteHeaderUrl());
            Assert.AreEqual("UnclosedHtml", table.name);
            Assert.AreEqual("U", table.symbol);
            Assert.AreEqual(1, table.entries.Count);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>SHA-256だけの外部行をMD5欠損のまま保持し、SHA識別子とタイトルを同期入口から復元します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void LoadExternalTable_Sha256OnlyEntry_LoadsSuccessfully()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistExternalLoadTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string headerJsonPath = Path.Combine(tempDirectory, "header.json");
            string scoreJsonPath = Path.Combine(tempDirectory, "score.json");
            string sha256 = new('a', 64);
            File.WriteAllBytes(headerJsonPath, CreateUtf8BomBytes("{\"name\":\"ShaOnly\",\"symbol\":\"S\",\"data_url\":\"./score.json\"}"));
            File.WriteAllBytes(scoreJsonPath, CreateUtf8BomBytes("[{\"sha256\":\"" + sha256 + "\",\"title\":\"Sha Song\",\"artist\":\"Sha Artist\",\"level\":\"1\"}]"));

            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, lr2PlaylistFolderSynchronization: new TestLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath), uiScheduler: new TestUiScheduler(() => null), settings: testSettings);

            BMSTable table = playlist.ExternalSyncOwner.LoadExternalTable(new Uri(headerJsonPath));

            Assert.AreEqual(1, table.entries.Count);
            Assert.IsNull(table.entries.Single().md5);
            Assert.AreEqual(sha256, table.entries.Single().sha256);
            Assert.AreEqual("Sha Song", table.entries.Single().title);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>両hashを持つ外部行のMD5とSHA-256を共に保持し、一方の識別子を失う取込みを検出します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void LoadExternalTable_Md5AndSha256Entry_LoadsBothHashes()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistExternalLoadTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string headerJsonPath = Path.Combine(tempDirectory, "header.json");
            string scoreJsonPath = Path.Combine(tempDirectory, "score.json");
            File.WriteAllBytes(headerJsonPath, CreateUtf8BomBytes("{\"name\":\"DualHash\",\"symbol\":\"D\",\"data_url\":\"./score.json\"}"));
            File.WriteAllBytes(scoreJsonPath, CreateUtf8BomBytes("[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"sha256\":\"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\",\"title\":\"Dual Song\",\"artist\":\"Dual Artist\",\"level\":\"1\"}]"));

            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, lr2PlaylistFolderSynchronization: new TestLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath), uiScheduler: new TestUiScheduler(() => null), settings: testSettings);

            BMSTable table = playlist.ExternalSyncOwner.LoadExternalTable(new Uri(headerJsonPath));

            Assert.AreEqual(1, table.entries.Count);
            Assert.AreEqual("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", table.entries.Single().md5);
            Assert.AreEqual("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", table.entries.Single().sha256);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>不正SHA-256は除外しても有効MD5の行を残し、従来受理した譜面まで破棄する厳格化を検出します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void LoadExternalTable_InvalidSha256_IgnoresSha256AndKeepsRow()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistExternalLoadTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string headerJsonPath = Path.Combine(tempDirectory, "header.json");
            string scoreJsonPath = Path.Combine(tempDirectory, "score.json");
            File.WriteAllBytes(headerJsonPath, CreateUtf8BomBytes("{\"name\":\"InvalidSha\",\"symbol\":\"I\",\"data_url\":\"./score.json\"}"));
            File.WriteAllBytes(scoreJsonPath, CreateUtf8BomBytes("[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"sha256\":\"invalid\",\"title\":\"Song\",\"artist\":\"Artist\",\"level\":\"1\"}]"));

            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, lr2PlaylistFolderSynchronization: new TestLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath), uiScheduler: new TestUiScheduler(() => null), settings: testSettings);

            BMSTable table = playlist.ExternalSyncOwner.LoadExternalTable(new Uri(headerJsonPath));

            Assert.AreEqual(1, table.entries.Count);
            Assert.AreEqual("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", table.entries.Single().md5);
            Assert.IsNull(table.entries.Single().sha256);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>タイトルだけの行は保持し、全項目が空の行だけを除外することで空行判定の過剰除外を検出します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void LoadExternalTable_FullyEmptyEntry_IgnoresRow()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistExternalLoadTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string headerJsonPath = Path.Combine(tempDirectory, "header.json");
            string scoreJsonPath = Path.Combine(tempDirectory, "score.json");
            File.WriteAllBytes(headerJsonPath, CreateUtf8BomBytes("{\"name\":\"EmptyRow\",\"symbol\":\"E\",\"data_url\":\"./score.json\"}"));
            File.WriteAllBytes(scoreJsonPath, CreateUtf8BomBytes("[{\"title\":\"Title Only\"},{\"title\":\"\",\"artist\":\"\",\"folder\":\"\"}]"));

            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, lr2PlaylistFolderSynchronization: new TestLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath), uiScheduler: new TestUiScheduler(() => null), settings: testSettings);

            BMSTable table = playlist.ExternalSyncOwner.LoadExternalTable(new Uri(headerJsonPath));

            Assert.AreEqual(1, table.entries.Count);
            Assert.AreEqual("Title Only", table.entries.Single().title);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>外部ヘッダーに接頭辞がない再取得でも既存の空・通常・非CP932接頭辞を維持し、その接頭辞でfolderを作成します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    [DataRow("", "1")]
    [DataRow("LEVEL ", "LEVEL 1")]
    [DataRow("😀", "😀1")]
    public async Task LoadExternalTableAsync_BaseTableCompatPrefixIsPreservedWhenHeaderOmitsCompatPrefix(string compatPrefix, string expectedFolder)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistExternalLoadTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string headerJsonPath = Path.Combine(tempDirectory, "header.json");
            string scoreJsonPath = Path.Combine(tempDirectory, "score.json");
            File.WriteAllBytes(headerJsonPath, CreateUtf8BomBytes("{\"name\":\"Reloaded\",\"symbol\":\"st\",\"data_url\":\"./score.json\",\"level_order\":[1]}"));
            File.WriteAllBytes(scoreJsonPath, CreateUtf8BomBytes("[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"Song\",\"artist\":\"Artist\",\"level\":\"1\"}]"));

            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, lr2PlaylistFolderSynchronization: new TestLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath), uiScheduler: new TestUiScheduler(() => null), settings: testSettings);
            var baseTable = new BMSTable
            {
                name = "Existing",
                symbol = "ExistingSymbol",
                compat_prefix = compatPrefix
            };

            BMSTable table = await playlist.ExternalSyncOwner.LoadExternalTableAsync(new Uri(headerJsonPath), baseTable);

            Assert.AreEqual(compatPrefix, table.compat_prefix);
            Assert.AreEqual(expectedFolder, table.entries.Single().folder);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>外部ヘッダーの接頭辞より既存の空または利用者指定接頭辞を優先し、folderの利用者設定を上書きしません。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    [DataRow("", "1")]
    [DataRow("LOCAL ", "LOCAL 1")]
    public async Task LoadExternalTableAsync_BaseTableCompatPrefixIsPreservedWhenHeaderDefinesCompatPrefix(string compatPrefix, string expectedFolder)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistExternalLoadTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string headerJsonPath = Path.Combine(tempDirectory, "header.json");
            string scoreJsonPath = Path.Combine(tempDirectory, "score.json");
            File.WriteAllBytes(headerJsonPath, CreateUtf8BomBytes("{\"name\":\"Reloaded\",\"symbol\":\"st\",\"compat_prefix\":\"EXTERNAL \",\"data_url\":\"./score.json\",\"level_order\":[1]}"));
            File.WriteAllBytes(scoreJsonPath, CreateUtf8BomBytes("[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"Song\",\"artist\":\"Artist\",\"level\":\"1\"}]"));

            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, lr2PlaylistFolderSynchronization: new TestLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath), uiScheduler: new TestUiScheduler(() => null), settings: testSettings);
            var baseTable = new BMSTable
            {
                name = "Existing",
                symbol = "ExistingSymbol",
                compat_prefix = compatPrefix
            };

            BMSTable table = await playlist.ExternalSyncOwner.LoadExternalTableAsync(new Uri(headerJsonPath), baseTable);

            Assert.AreEqual(compatPrefix, table.compat_prefix);
            Assert.AreEqual(expectedFolder, table.entries.Single().folder);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>既存接頭辞の維持に合わせて外部folder_orderを変換し、folder_listにも外部で指定した逆順を引き継ぎます。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task LoadExternalTableAsync_HeaderFolderOrderIsRewrittenWhenCompatPrefixIsPreserved()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistExternalLoadTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string headerJsonPath = Path.Combine(tempDirectory, "header.json");
            string scoreJsonPath = Path.Combine(tempDirectory, "score.json");
            File.WriteAllBytes(headerJsonPath, CreateUtf8BomBytes("{\"name\":\"Reloaded\",\"symbol\":\"st\",\"compat_prefix\":\"EXTERNAL \",\"data_url\":\"./score.json\",\"folder_order\":[\"EXTERNAL 2\",\"EXTERNAL 1\"]}"));
            File.WriteAllBytes(scoreJsonPath, CreateUtf8BomBytes("[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"Song 1\",\"artist\":\"Artist\",\"level\":\"1\"},{\"md5\":\"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\",\"title\":\"Song 2\",\"artist\":\"Artist\",\"level\":\"2\"}]"));

            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, lr2PlaylistFolderSynchronization: new TestLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath), uiScheduler: new TestUiScheduler(() => null), settings: testSettings);
            var baseTable = new BMSTable
            {
                name = "Existing",
                symbol = "ExistingSymbol",
                compat_prefix = "LOCAL "
            };

            BMSTable table = await playlist.ExternalSyncOwner.LoadExternalTableAsync(new Uri(headerJsonPath), baseTable);

            CollectionAssert.AreEqual(new[] { "LOCAL 2", "LOCAL 1" }, table.Folder_order.ToArray());
            CollectionAssert.AreEqual(new[] { "LOCAL 2", "LOCAL 1" }, table.folder_list.ToArray());
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>外部接頭辞と対応folder名だけの変更はheader hashを変えず、再取得で既存接頭辞を保つ互換性を確認します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task LoadExternalTableAsync_HeaderHashIgnoresCompatPrefix()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistExternalLoadTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string headerJsonPath = Path.Combine(tempDirectory, "header.json");
            string scoreJsonPath = Path.Combine(tempDirectory, "score.json");
            File.WriteAllBytes(scoreJsonPath, CreateUtf8BomBytes("[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"Song\",\"artist\":\"Artist\",\"level\":\"1\"}]"));

            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, lr2PlaylistFolderSynchronization: new TestLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath), uiScheduler: new TestUiScheduler(() => null), settings: testSettings);
            File.WriteAllBytes(headerJsonPath, CreateUtf8BomBytes("{\"name\":\"Reloaded\",\"symbol\":\"st\",\"compat_prefix\":\"EXTERNAL \",\"data_url\":\"./score.json\",\"folder_order\":[\"EXTERNAL 1\"]}"));
            BMSTable first = await playlist.ExternalSyncOwner.LoadExternalTableAsync(new Uri(headerJsonPath));

            File.WriteAllBytes(headerJsonPath, CreateUtf8BomBytes("{\"name\":\"Reloaded\",\"symbol\":\"st\",\"compat_prefix\":\"CHANGED \",\"data_url\":\"./score.json\",\"folder_order\":[\"CHANGED 1\"]}"));
            BMSTable second = await playlist.ExternalSyncOwner.LoadExternalTableAsync(new Uri(headerJsonPath), first);

            Assert.AreEqual(first.header_sha256, second.header_sha256);
            Assert.AreEqual(first.compat_prefix, second.compat_prefix);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>接頭辞と順序のない外部ヘッダーではsymbolからfolder接頭辞を推定し、levelゼロも失わず結合します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task LoadExternalTableAsync_InferCompatPrefixFromHeaderSymbolWhenHeaderOrderIsMissing()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistExternalLoadTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string headerJsonPath = Path.Combine(tempDirectory, "header.json");
            string scoreJsonPath = Path.Combine(tempDirectory, "score.json");
            File.WriteAllBytes(headerJsonPath, CreateUtf8BomBytes("{\"name\":\"Stella\",\"symbol\":\"st\",\"data_url\":\"./score.json\"}"));
            File.WriteAllBytes(scoreJsonPath, CreateUtf8BomBytes("[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"Song\",\"artist\":\"Artist\",\"level\":\"0\"}]"));

            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, lr2PlaylistFolderSynchronization: new TestLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath), uiScheduler: new TestUiScheduler(() => null), settings: testSettings);

            BMSTable table = await playlist.ExternalSyncOwner.LoadExternalTableAsync(new Uri(headerJsonPath));

            Assert.AreEqual("st", table.compat_prefix);
            Assert.AreEqual("st0", table.entries.Single().folder);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>実JSON登録で非CP932タグを従来接頭辞へ変換し、実保存と新主体のhydration後も名称・行・所属ID・folderを保持します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task RegistrateExternalTableAsync_NonCp932TagPersistsLegacyPrefix()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        testSettings.EnablePlaylistUrlCompletion = false;
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistExternalLoadTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        TestBmsPlaylist? playlist = null, reader = null;
        try
        {
            string headerJsonPath = Path.Combine(tempDirectory, "header.json");
            string scoreJsonPath = Path.Combine(tempDirectory, "score.json");
            File.WriteAllBytes(headerJsonPath, CreateUtf8BomBytes("{\"name\":\"UnicodeImport\",\"symbol\":\"st\",\"tag\":\"😀\",\"data_url\":\"./score.json\",\"level_order\":[1]}"));
            File.WriteAllBytes(scoreJsonPath, CreateUtf8BomBytes("[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"Song\",\"artist\":\"Artist\",\"level\":\"1\"}]"));

            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            playlist = new TestBmsPlaylist(databaseScope, songDbPath, lr2PlaylistFolderSynchronization: new TestLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath), uiScheduler: new TestUiScheduler(() => null), settings: testSettings)
            {
                BMSTables = new ObservableCollection<BMSTable>()
            };

            await playlist.ExternalSyncOwner.RegistrateExternalTableAsync(new Uri(headerJsonPath));

            BMSTable table = playlist.BMSTables.Single();
            Assert.AreEqual("LEVEL ", table.compat_prefix);
            Assert.AreEqual("LEVEL 1", table.entries.Single().folder);
            Assert.AreSame(table, table.entries.Single().parent);
            Assert.AreEqual(table.playlist_id, table.entries.Single().playlist_id);
            using (LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
            {
                LR2SongDBExtended.playlist persisted = verify.Table<LR2SongDBExtended.playlist>().Single(row => row.playlist_id == table.playlist_id);
                Assert.AreEqual("LEVEL ", persisted.compat_prefix);
                Assert.AreEqual("LEVEL 1", verify.ExecuteScalar<string>("SELECT folder FROM playlist_entry WHERE playlist_id = ?;", table.playlist_id));
            }
            reader = new TestBmsPlaylist(databaseScope, songDbPath, null, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(), () => new BeatorajaBmtOptionsSnapshot(), () => new CustomFolderOutputSettingsSnapshot { OperationModeLR2DB = false }, settings: testSettings, uiScheduler: new TestUiScheduler(() => null));
            await reader.ReloadTablesAsync(exportBeatorajaBmt: false);
            BMSTable hydrated = reader.BMSTables.Single();
            reader.EnsurePlaylistEntriesLoaded(hydrated, "json-registration-test");
            Assert.AreEqual(table.playlist_id, hydrated.playlist_id);
            Assert.AreEqual("UnicodeImport", hydrated.name);
            BMSTableEntry entry = hydrated.entries.Single();
            Assert.AreSame(hydrated, entry.parent);
            Assert.AreEqual(hydrated.playlist_id, entry.playlist_id);
            Assert.AreEqual("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", entry.md5);
            Assert.AreEqual("Song", entry.title);
            Assert.AreEqual("Artist", entry.artist);
            Assert.AreEqual("LEVEL 1", entry.folder);
            Assert.AreEqual(1d, entry.level);
        }
        finally
        {
            reader?.RequestShutdown("json-registration-test-complete");
            playlist?.RequestShutdown("json-registration-test-complete");
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>登録済み名称と衝突するURL取込みは名称付き専用例外を返し、既存表を増減させない拒否を確認します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task RegistrateExternalTableAsync_ExistingPlaylistNameThrowsSpecificException()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        testSettings.EnablePlaylistUrlCompletion = false;
        string tempDirectory = Path.Combine(migrationWorkspace.RootDirectory, "BmsPlaylistExternalLoadTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string headerJsonPath = Path.Combine(tempDirectory, "header.json");
            string scoreJsonPath = Path.Combine(tempDirectory, "score.json");
            File.WriteAllBytes(headerJsonPath, CreateUtf8BomBytes("{\"name\":\"DuplicateImport\",\"symbol\":\"D\",\"data_url\":\"./score.json\"}"));
            File.WriteAllBytes(scoreJsonPath, CreateUtf8BomBytes("[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"Song\",\"artist\":\"Artist\",\"level\":\"1\"}]"));

            string songDbPath = CreateTempSongDbPath(databaseScope, tempDirectory);
            var playlist = new TestBmsPlaylist(databaseScope, songDbPath, lr2PlaylistFolderSynchronization: new TestLr2PlaylistFolderSynchronizationPort(databaseScope, songDbPath), uiScheduler: new TestUiScheduler(() => null), settings: testSettings)
            {
                BMSTables = new ObservableCollection<BMSTable>(new[] { new BMSTable { name = "DuplicateImport" } })
            };

            PlaylistAlreadyExistsException ex = await Assert.ThrowsExactlyAsync<PlaylistAlreadyExistsException>(async delegate
            {
                await playlist.ExternalSyncOwner.RegistrateExternalTableAsync(new Uri(headerJsonPath));
            });

            Assert.AreEqual(BeMusicSeeker.Properties.Resources.Error_PlaylistAlreadyExists, ex.Message);
            Assert.AreEqual("DuplicateImport", ex.PlaylistName);
            Assert.AreEqual(1, playlist.BMSTables.Count);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    private static byte[] CreateUtf8BomBytes(string text)
    {
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text)];
    }

    /// <summary>呼出し元と同じDB所有者でテスト対象と保存入力を準備します。</summary>
    /// <param name="databaseScope">呼出し元と接続・書込み排他を共有するfixtureのDB所有者。</param>
    private static string CreateTempSongDbPath(ApplicationDatabaseScope databaseScope, string tempDirectory)
    {
        string tempSongDbPath = Path.Combine(tempDirectory, "song.db");
        using (LR2SongDBExtended _ = databaseScope.OpenSongWrite(tempSongDbPath))
        {
        }
        PlaylistPersistenceRepository.EnsureSchema(databaseScope, tempSongDbPath);
        return tempSongDbPath;
    }

    private sealed class RecordedExternalTableHttpMessageHandler : HttpMessageHandler
    {
        private readonly IReadOnlyDictionary<Uri, string> responses;
        private readonly Uri htmlPage;
        private readonly List<Uri> requestUris = [];

        /// <summary>要求先ごとの合成応答を設定し、HTMLページだけShift_JISの本文をcharsetなしで返します。</summary>
        internal RecordedExternalTableHttpMessageHandler(IReadOnlyDictionary<Uri, string> responses, Uri htmlPage)
        {
            this.responses = responses ?? throw new ArgumentNullException(nameof(responses));
            this.htmlPage = htmlPage;
        }

        /// <summary>アプリのHTTP経路が取得したURIの記録です。</summary>
        internal IReadOnlyList<Uri> RequestUris => requestUris;

        /// <summary>指定URIがアプリ側で取得された回数を返します。</summary>
        internal int GetRequestCount(Uri uri)
        {
            return requestUris.Count(requestUri => requestUri == uri);
        }

        /// <summary>実通信せず合成応答を返し、未定義の取得先と取消しを失敗として伝えます。</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Uri requestUri = request.RequestUri ?? throw new InvalidOperationException("HTTP request URI is missing.");
            requestUris.Add(requestUri);
            if (!responses.TryGetValue(requestUri, out string? responseBody) || responseBody is null)
            {
                throw new HttpRequestException("Unexpected external table request: " + requestUri);
            }
            HttpContent content;
            if (requestUri == htmlPage)
            {
                content = new ByteArrayContent(Encoding.GetEncoding("shift_jis").GetBytes(responseBody));
                content.Headers.ContentType = new("text/html");
            }
            else
            {
                content = new StringContent(responseBody, Encoding.UTF8, "application/json");
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

}
