using System.Collections.ObjectModel;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Ribbit.Net;

namespace BeMusicSeeker.Tests;


/// <summary>URL候補の解析・優先順位と、実playlistへの適用・編集保存を分担して確認します。</summary>
/// <remarks>通信は固定応答にし、保存差・hash互換は実DBの新readerで観測します。画面の実接続はMainWindow側に分担します。</remarks>
[TestClass]
public sealed class PlaylistUrlCompletionTests
{
    private TestWorkspace? ownedCaseWorkspace;

    /// <summary>返却されたfixtureの終端まで、ケースが専有媒体の親領域を保持します。</summary>
    private TestWorkspace CaseWorkspace => ownedCaseWorkspace ?? throw new InvalidOperationException("ケースの媒体は初期化後に使用します。");

    // MSTestが各ケースの実行前に必ず注入します。
    public TestContext TestContext { get; set; } = null!;

    private readonly ApplicationDatabaseScope databaseScope = new();

    private readonly List<Task> ownedHttpTasks = [];

    private string isolatedSettingsDirectory = string.Empty;
    private BeMusicSeeker.Properties.Settings testSettings = null!;

    [TestInitialize]
    public void InitializeIsolatedSettings()
    {
        ownedCaseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        isolatedSettingsDirectory = Path.Combine(
            CaseWorkspace.RootDirectory,
            nameof(PlaylistUrlCompletionTests),
            "settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(isolatedSettingsDirectory);
        testSettings = TestSettingsFactory.OpenSettings(
            Path.Combine(isolatedSettingsDirectory, "user.config"));
    }

    /// <summary>元HTTP処理の実終端後だけ設定directoryを削除し、methodのcleanup期限を外側で更新しません。</summary>
    [TestCleanup]
    public void CleanupIsolatedSettings()
    {
        Assert.IsFalse(ownedHttpTasks.Any(task => !task.IsCompleted),
            "HTTP所有処理が未回収のため、依存する設定・DBを保持します。");
        if (Directory.Exists(isolatedSettingsDirectory))
        {
            Directory.Delete(isolatedSettingsDirectory, recursive: true);
        }
        ownedCaseWorkspace?.Dispose();
    }

    /// <summary>cleanup待機だけの取消では、TestCleanupも依存DB・設定を削除せず非成功にし、元Taskはgate解放後に同じ保存値を読み取れます。</summary>
    [TestMethod]
    public async Task HttpCleanup_UnfinishedProducerRetainsSettingsAndDatabaseThroughTestCleanup()
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        operation.CancelAfter(TimeSpan.FromSeconds(30));
        using var expiredCleanup = new CancellationTokenSource();
        expiredCleanup.Cancel();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? primaryFailure = null;
        string databasePath = Path.Combine(isolatedSettingsDirectory, "song.db");
        string settingsPath = Path.Combine(isolatedSettingsDirectory, "user.config");
        bool persistedCompletion = !testSettings.EnablePlaylistUrlCompletion;
        try
        {
            using (LR2SongDBExtended setup = databaseScope.OpenSongWrite(databasePath)) { }
            // 既定値との差分がある実Commitで、保持対象の設定ファイルを準備します。
            testSettings.Commit((nameof(testSettings.EnablePlaylistUrlCompletion), persistedCompletion));
            Assert.IsTrue(File.Exists(settingsPath), "保持を検証する前に、実providerで設定を永続化します。");
            Assert.AreEqual(persistedCompletion, TestSettingsFactory.OpenSettings(settingsPath).EnablePlaylistUrlCompletion);
            Task producer = UseSettingsAfterReleaseAsync();
            ownedHttpTasks.Add(producer);
            await Assert.ThrowsExactlyAsync<AggregateException>(
                () => SingleRequestHttpServer.CompleteCleanupAsync(expiredCleanup.Token, null, ownedHttpTasks)).WaitAsync(operation.Token);
            Assert.ThrowsExactly<AssertFailedException>(CleanupIsolatedSettings);
            Assert.IsFalse(producer.IsCompleted);
            Assert.IsTrue(File.Exists(settingsPath));
            Assert.IsTrue(File.Exists(databasePath));
        }
        catch (Exception failure) { primaryFailure = failure; throw; }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            release.TrySetResult();
            operation.Cancel();
            await SingleRequestHttpServer.CompleteCleanupAsync(cleanup.Token, primaryFailure, ownedHttpTasks);
            CleanupIsolatedSettings();
        }

        async Task UseSettingsAfterReleaseAsync()
        {
            await release.Task;
            Assert.IsTrue(File.Exists(settingsPath));
            Assert.AreEqual(persistedCompletion, TestSettingsFactory.OpenSettings(settingsPath).EnablePlaylistUrlCompletion);
            Assert.IsTrue(File.Exists(databasePath));
            using LR2SongDBExtended db = databaseScope.OpenSongWrite(databasePath);
            Assert.AreEqual(1, db.ExecuteScalar<int>("SELECT 1"));
        }
    }

    /// <summary>TSVの見出し・不正MD5・URL欠損を除外し、重複MD5は最初の主URLと差分URLを残して件数も区別します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void ParseMd5UrlMappingTsv_SkipsHeaderInvalidRowsAndKeepsFirstDuplicate()
    {
        string content = string.Join("\r\n",
        [
            "md5\turl_diff\turl",
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\thttps://example.com/diff-a\thttps://example.com/main-a",
            "not-md5\thttps://example.com/diff-invalid\thttps://example.com/main-invalid",
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\thttps://example.com/diff-duplicate\thttps://example.com/main-duplicate",
            "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\t\t",
            "cccccccccccccccccccccccccccccccc\t\thttps://example.com/main-c"
        ]);

        PlaylistUrlCompletionSourceSnapshot snapshot = PlaylistUrlCompletionSupport.ParseMd5UrlMappingTsv(content);

        Assert.AreEqual(2, snapshot.CandidateCount);
        Assert.AreEqual(1, snapshot.DuplicateCount);
        Assert.AreEqual(2, snapshot.IgnoredRowCount);
        Assert.AreEqual(new Uri("https://example.com/main-a"), snapshot.Candidates["aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"].Url);
        Assert.AreEqual(new Uri("https://example.com/diff-a"), snapshot.Candidates["aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"].UrlDiff);
        Assert.AreEqual(new Uri("https://example.com/main-c"), snapshot.Candidates["cccccccccccccccccccccccccccccccc"].Url);
        Assert.IsNull(snapshot.Candidates["cccccccccccccccccccccccccccccccc"].UrlDiff);
    }

    /// <summary>Stellaの主URL・差分URLを直接読み、重複は先勝ち、不正hash・URLは除外し、submissionだけから差分URLを作りません。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void ParseStellaUploadFullJson_UsesUrlAndUrlDiffWithoutSubmissionBuild()
    {
        string content = "[" +
            "{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"url\":\"https://example.com/main-a\",\"url_diff\":\"https://example.com/diff-a\"}," +
            "{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"url\":\"https://example.com/main-duplicate\",\"url_diff\":\"https://example.com/diff-duplicate\"}," +
            "{\"md5\":\"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\",\"url\":\"https://example.com/main-b\",\"submission\":\"222\"}," +
            "{\"md5\":\"cccccccccccccccccccccccccccccccc\",\"url\":\"not-url\",\"url_diff\":\"\"}," +
            "{\"md5\":\"invalid\",\"url\":\"https://example.com/main-invalid\",\"url_diff\":\"https://example.com/diff-invalid\"}" +
            "]";

        PlaylistUrlCompletionSourceSnapshot snapshot = PlaylistUrlCompletionSupport.ParseStellaUploadFullJson(content);

        Assert.AreEqual(2, snapshot.CandidateCount);
        Assert.AreEqual(1, snapshot.DuplicateCount);
        Assert.AreEqual(2, snapshot.IgnoredRowCount);
        Assert.AreEqual(new Uri("https://example.com/main-a"), snapshot.Candidates["aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"].Url);
        Assert.AreEqual(new Uri("https://example.com/diff-a"), snapshot.Candidates["aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"].UrlDiff);
        Assert.AreEqual(new Uri("https://example.com/main-b"), snapshot.Candidates["bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"].Url);
        Assert.IsNull(snapshot.Candidates["bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"].UrlDiff);
    }

    /// <summary>大文字MD5キーとnull行を除外して小文字キーの有効行だけを受理し、誤った形の行を候補へ混入させません。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void ParseStellaUploadFullJson_PreservesCaseSensitiveAndWrongShapeFiltering()
    {
        string content = "["
            + "{\"MD5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"url\":\"https://example.com/ignored\"},"
            + "null,"
            + "{\"md5\":\"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\",\"url\":\"https://example.com/accepted\"}"
            + "]";

        PlaylistUrlCompletionSourceSnapshot snapshot = PlaylistUrlCompletionSupport.ParseStellaUploadFullJson(content);

        Assert.AreEqual(1, snapshot.CandidateCount);
        Assert.AreEqual(2, snapshot.IgnoredRowCount);
        Assert.AreEqual(new Uri("https://example.com/accepted"), snapshot.Candidates["bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"].Url);
    }

    /// <summary>配列の後ろに別JSON文書が続く入力を読取例外とし、先頭配列だけの成功へ隠しません。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void ParseStellaUploadFullJson_RejectsTrailingDocument()
    {
        Assert.ThrowsExactly<JsonReaderException>(
            () => PlaylistUrlCompletionSupport.ParseStellaUploadFullJson("[]{}"));
    }

    /// <summary>外部JSONのURLをUriへ変換し、名前・symbol・小文字tagを読み、大文字tagで上書きしません。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void BMSTableSimple_ParsesTypedCaseSensitiveFields()
    {
        var table = new BMSTableSimple(JObject.Parse("{\"symbol\":\"st\",\"name\":\"Table\",\"url\":\"https://example.com/table\",\"tag1\":\"First\",\"tag2\":\"Second\",\"TAG1\":\"ignored\"}"));

        Assert.AreEqual("st", table.symbol);
        Assert.AreEqual("Table", table.name);
        Assert.AreEqual(new Uri("https://example.com/table"), table.url);
        Assert.AreEqual("First", table.tag1);
        Assert.AreEqual("Second", table.tag2);
    }

    /// <summary>外部JSONの壊れた絶対URLをUriFormatExceptionとして公開し、不正URLを空の成功へ置換しません。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void BMSTableSimple_InvalidUrlPreservesFailureContract()
    {
        Assert.ThrowsExactly<UriFormatException>(
            () => new BMSTableSimple(JObject.Parse("{\"name\":\"Table\",\"url\":\"http://[broken\"}")));
    }

    /// <summary>ローカル絶対パスをfileの絶対URIへ解決し、HTTP形式だけを受理する誤りを検出します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void TryResolveSourceUri_LocalFilePath_ResolvesFileUri()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempFilePath = Path.Combine(migrationWorkspace.RootDirectory, "playlist-url-source.tsv");
        bool resolved = PlaylistUrlCompletionSupport.TryResolveSourceUri(tempFilePath, out Uri uri);

        Assert.IsTrue(resolved);
        Assert.IsNotNull(uri);
        Assert.IsTrue(uri.IsAbsoluteUri);
        Assert.AreEqual(Uri.UriSchemeFile, uri.Scheme);
    }

    /// <summary>上書き有効時は保存済みURLを保持したまま実効URLを補完候補へ切り替え、保存値そのものを破壊しません。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void BMSTableEntry_EffectiveUrlPrefersRuntimeCompletionWhenOverwriteEnabled()
    {
        BMSTableEntry entry = CreateEntry("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "SongA");
        entry.Url = new Uri("https://example.com/persisted");

        bool changed = entry.ApplyRuntimeUrlCompletion(new Uri("https://example.com/runtime"), null, overwriteExisting: true);

        Assert.IsTrue(changed);
        Assert.AreEqual(new Uri("https://example.com/persisted"), entry.Url);
        Assert.AreEqual(new Uri("https://example.com/runtime"), entry.RuntimeUrlCompletion);
        Assert.AreEqual(new Uri("https://example.com/runtime"), entry.EffectiveUrl);
    }

    /// <summary>利用者が主URLと差分URLを編集すると各補完値を消し、手編集より古い補完を表示し続けません。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void BMSTableEntry_ExplicitUrlEditClearsRuntimeCompletion()
    {
        BMSTableEntry entry = CreateEntry("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "SongB");
        entry.ApplyRuntimeUrlCompletion(new Uri("https://example.com/runtime"), new Uri("https://example.com/runtime-diff"), overwriteExisting: false);

        entry.Url = new Uri("https://example.com/manual");
        entry.Url_diff = new Uri("https://example.com/manual-diff");

        Assert.IsNull(entry.RuntimeUrlCompletion);
        Assert.IsNull(entry.RuntimeUrlDiffCompletion);
        Assert.AreEqual(new Uri("https://example.com/manual"), entry.EffectiveUrl);
        Assert.AreEqual(new Uri("https://example.com/manual-diff"), entry.EffectiveUrlDiff);
    }

    /// <summary>上書き無効で通常の保存済みURLがある場合は補完候補を採らず、利用者のURLを優先します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void BMSTableEntry_OverwriteDisabledKeepsPersistedUrl()
    {
        BMSTableEntry entry = CreateEntry("cccccccccccccccccccccccccccccccc", "SongC");
        entry.Url = new Uri("https://example.com/persisted");

        entry.ApplyRuntimeUrlCompletion(new Uri("https://example.com/runtime"), null, overwriteExisting: false);

        Assert.IsNull(entry.RuntimeUrlCompletion);
        Assert.AreEqual(new Uri("https://example.com/persisted"), entry.EffectiveUrl);
    }

    /// <summary>既知の失効サイトURLはarchive経由と省略schemeも補完し、上書き無効でも表示を更新しつつ元保存値を残します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void BMSTableEntry_OverwriteDisabledCompletesKnownDeadPlaylistUrls()
    {
        BMSTableEntry entry = CreateEntry("cdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcd", "DeadUrlSong");
        entry.Url = new Uri("https://web.archive.org/web/20200101000000/http://absolute.pv.land.to/archive.zip");
        entry.Url_diff = new Uri("ttp://gnqg.rosx.net/diff.zip");

        bool changed = entry.ApplyRuntimeUrlCompletion(new Uri("https://example.com/runtime"), new Uri("https://example.com/runtime-diff"), overwriteExisting: false);

        Assert.IsTrue(changed);
        Assert.AreEqual(new Uri("https://web.archive.org/web/20200101000000/http://absolute.pv.land.to/archive.zip"), entry.Url);
        Assert.AreEqual(new Uri("ttp://gnqg.rosx.net/diff.zip"), entry.Url_diff);
        Assert.AreEqual(new Uri("https://example.com/runtime"), entry.RuntimeUrlCompletion);
        Assert.AreEqual(new Uri("https://example.com/runtime-diff"), entry.RuntimeUrlDiffCompletion);
        Assert.AreEqual(new Uri("https://example.com/runtime"), entry.EffectiveUrl);
        Assert.AreEqual(new Uri("https://example.com/runtime-diff"), entry.EffectiveUrlDiff);
    }

    /// <summary>失効サイトでも候補がなければ元の主URL・差分URLを実効値として保持し、候補なしを理由に消しません。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void BMSTableEntry_KnownDeadPlaylistUrlRemainsWhenCompletionCandidateIsMissing()
    {
        BMSTableEntry entry = CreateEntry("cececececececececececececececece", "DeadUrlNoCandidateSong");
        entry.Url = new Uri("http://absolute.pv.land.to/archive.zip");
        entry.Url_diff = new Uri("https://web.archive.org/web/20200101000000/http://gnqg.rosx.net/diff.zip");

        bool changed = entry.ApplyRuntimeUrlCompletion(null, null, overwriteExisting: false);

        Assert.IsFalse(changed);
        Assert.IsNull(entry.RuntimeUrlCompletion);
        Assert.IsNull(entry.RuntimeUrlDiffCompletion);
        Assert.AreEqual(new Uri("http://absolute.pv.land.to/archive.zip"), entry.EffectiveUrl);
        Assert.AreEqual(new Uri("https://web.archive.org/web/20200101000000/http://gnqg.rosx.net/diff.zip"), entry.EffectiveUrlDiff);
    }

    /// <summary>前回の主URL・差分URL補完がある行から候補が消えると両方を解除し、古い実効URLを残しません。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void BMSTableEntry_ApplyRuntimeUrlCompletion_ClearsWhenCandidateDisappears()
    {
        BMSTableEntry entry = CreateEntry("dddddddddddddddddddddddddddddddd", "SongD");
        entry.ApplyRuntimeUrlCompletion(new Uri("https://example.com/runtime"), new Uri("https://example.com/runtime-diff"), overwriteExisting: false);

        bool changed = entry.ApplyRuntimeUrlCompletion(null, null, overwriteExisting: false);

        Assert.IsTrue(changed);
        Assert.IsNull(entry.RuntimeUrlCompletion);
        Assert.IsNull(entry.RuntimeUrlDiffCompletion);
        Assert.IsNull(entry.EffectiveUrl);
        Assert.IsNull(entry.EffectiveUrlDiff);
    }

    /// <summary>URL1/2それぞれでHTTPのpath・queryの大小文字を反映し、percent表記と非HTTPを含む従来の同値では元候補を保持します。</summary>
    [TestMethod]
    // HTTP の通常文字は path、query キー、query 値でそれぞれ有意です。
    [DataRow("https://example.com/Song.zip", "https://example.com/song.zip", true)]
    [DataRow("https://example.com/song?Key=value", "https://example.com/song?key=value", true)]
    [DataRow("https://example.com/song?key=Value", "https://example.com/song?key=value", true)]
    // 実 %hh の hex case だけを無視し、通常文字・二重escape・reserved の意味を保ちます。
    [DataRow("https://example.com/Song%2fPart.zip", "https://example.com/Song%2FPart.zip", false)]
    [DataRow("https://example.com/Pack%2fSong.zip", "https://example.com/pack%2FSong.zip", true)]
    [DataRow("https://example.com/%252f", "https://example.com/%252F", true)]
    [DataRow("https://example.com/Song%2FPart.zip", "https://example.com/Song/Part.zip", true)]
    [DataRow("https://example.com/song?q=A%26B", "https://example.com/song?q=A&B", true)]
    [DataRow("https://example.com/%53ong.zip", "https://example.com/Song.zip", false)]
    // scheme/host、fragment/userinfo の case と Windows file・非HTTP は従来の比較を維持します。
    [DataRow("HTTPS://EXAMPLE.COM/Song.zip", "https://example.com/Song.zip", false)]
    [DataRow("http://example.com/Song.zip", "http://example.com/song.zip", true)]
    [DataRow("https://example.com/song#Part", "https://example.com/song#part", false)]
    [DataRow("https://example.com/song#first", "https://example.com/song#second", true)]
    [DataRow("https://User:Pass@example.com/song", "https://user:pass@example.com/song", false)]
    [DataRow("file:///C:/Music/Song.zip", "file:///c:/music/song.zip", false)]
    [DataRow("ftp://example.com/Song.zip", "ftp://example.com/song.zip", false)]
    [DataRow(null, null, false)]
    [DataRow(null, "https://example.com/song", true)]
    [DataRow("https://example.com/song", null, true)]
    [TestCategory("Playlist")]
    public void BMSTableEntry_RuntimeUrlCompletionPreservesSignificantUriCase(string? initialText, string? nextText, bool expectedChanged)
    {
        foreach (bool diff in new[] { false, true })
        {
            BMSTableEntry entry = CreateEntry(new string('a', 32), "UriComparison");
            Uri? initial = initialText == null ? null : new Uri(initialText);
            Uri? next = nextText == null ? null : new Uri(nextText);
            entry.ApplyRuntimeUrlCompletion(diff ? null : initial, diff ? initial : null, overwriteExisting: false);

            bool changed = entry.ApplyRuntimeUrlCompletion(diff ? null : next, diff ? next : null, overwriteExisting: false);

            Assert.AreEqual(expectedChanged, changed, diff ? "URL2" : "URL1");
            Uri? expected = expectedChanged ? next : initial;
            Assert.AreEqual(expected?.AbsoluteUri, (diff ? entry.RuntimeUrlDiffCompletion : entry.RuntimeUrlCompletion)?.AbsoluteUri);
            Assert.AreEqual(expected?.AbsoluteUri, (diff ? entry.EffectiveUrlDiff : entry.EffectiveUrl)?.AbsoluteUri);
            Assert.IsNull(diff ? entry.RuntimeUrlCompletion : entry.RuntimeUrlDiffCompletion);
            Assert.IsNull(entry.Url);
            Assert.IsNull(entry.Url_diff);
            Assert.IsFalse(entry.ApplyRuntimeUrlCompletion(diff ? null : expected, diff ? expected : null, overwriteExisting: false),
                "同じ参照を再適用しても変更しません。");
        }
    }

    /// <summary>保存済みsourceのpath caseだけの変更を実HTTPの別targetへ渡し、新本文を採用します。同一元cacheとTSV優先も保持します。</summary>
    /// <remarks>候補はcase以外も変え、候補比較の不具合と独立して取得前cacheを検出します。設定は専用providerの別readerで再読込みします。</remarks>
    /// <summary>設定へ保存した同値URIは再取得せず、path/queryの有意な大小差は別取得元として取得・保存します。両取得元で次回取得が失敗しても、それぞれの正常版が復元されます。</summary>
    [TestMethod]
    [DataRow("/Map.tsv?key=A%2Fb", "/map.tsv?key=A%2Fb")]
    [DataRow("/Map.tsv?Key=A%2Fb", "/Map.tsv?key=A%2Fb")]
    [DataRow("/Map.tsv?key=A%252f", "/Map.tsv?key=A%252F")]
    [TestCategory("Playlist")]
    public async Task BMSPlaylist_UrlCompletionFetchesSourcesOnceAndRefetchesTsvWhenUriChanges(string firstTarget, string secondTarget)
    {
        var httpServers = new List<SingleRequestHttpServer>();
        List<Task> httpRequests = ownedHttpTasks;
        SingleRequestHttpServer OwnHttpServer(SingleRequestHttpServer ownedServer) { httpServers.Add(ownedServer); ownedHttpTasks.Add(ownedServer.Completion); return ownedServer; }

        Exception? httpPrimaryFailure = null;
        using var httpOperation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        httpOperation.CancelAfter(TimeSpan.FromSeconds(30));
        SingleRequestHttpServer? server = null;

        ApplicationPathSnapshot profile = CreateCompletionProfile();
        string tempDbPath = Path.Combine(isolatedSettingsDirectory, "song.db");
        TestBmsPlaylist? playlist = null;
        try
        {
            using (LR2SongDBExtended setup = databaseScope.OpenSongWrite(tempDbPath)) { }
            server = OwnHttpServer(SingleRequestHttpServer.StartFiniteResponses(httpOperation.Token,
            [
                new(firstTarget, Encoding.UTF8.GetBytes("md5\turl_diff\turl\r\naaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\thttps://example.com/diff-first\thttps://example.com/main-first")),
                new(secondTarget, Encoding.UTF8.GetBytes("md5\turl_diff\turl\r\naaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\thttps://example.com/diff-second\thttps://example.com/main-second"))
            ]));
            int stellaFetchCount = 0;
            var tsvRequests = new List<string>();
            string firstSource = new Uri(server.Address, firstTarget).AbsoluteUri;
            string equivalentSource = firstSource.Replace("http://", "HTTP://", StringComparison.Ordinal)
                .Replace("/Map.tsv", "/%4Dap.tsv", StringComparison.Ordinal)
                .Replace("%2F", "%2f", StringComparison.Ordinal);
            string secondSource = new Uri(server.Address, secondTarget).AbsoluteUri;
            testSettings.Commit(
                (nameof(testSettings.OperationModeLR2DB), false),
                (nameof(testSettings.EnablePlaylistUrlCompletion), true),
                (nameof(testSettings.OverwritePlaylistUrlsWithCompletion), false),
                (nameof(testSettings.EnableStellaFullPlaylistUrlCompletion), true),
                (nameof(testSettings.PlaylistMd5UrlMappingTsvUri), firstSource));
            string settingsPath = Path.Combine(isolatedSettingsDirectory, "user.config");
            testSettings = TestSettingsFactory.OpenSettings(settingsPath);
            Assert.AreEqual(firstSource, testSettings.PlaylistMd5UrlMappingTsvUri);
            Func<Uri, CancellationToken, Task<string>> stellaFetcher = (uri, cancellationToken) =>
            {
                stellaFetchCount++;
                return Task.FromResult("[" +
                    "{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"url\":\"https://example.com/main-stella-a\",\"url_diff\":\"https://example.com/diff-stella-a\"}," +
                    "{\"md5\":\"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\",\"url\":\"https://example.com/main-stella-b\",\"url_diff\":\"https://example.com/diff-stella-b\"}" +
                    "]");
            };
            playlist = CreateCompletionPlaylist(tempDbPath, profile, () => PlaylistUrlCompletionOptionsSnapshot.CreateCurrent(testSettings),
                (uri, token) =>
                {
                    tsvRequests.Add(uri.AbsoluteUri);
                    return AppHttpClient.Shared.GetStringAsync(uri, cancellationToken: token);
                }, stellaFetcher);
            BMSTable table = CreateTable(5001, "CompletionTable");
            BMSTableEntry tsvEntry = CreateEntry("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "TsvSong");
            BMSTableEntry stellaEntry = CreateEntry("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "StellaSong");
            table.entries = [tsvEntry, stellaEntry];
            playlist.BMSTables = new ObservableCollection<BMSTable>(new[] { table });

            await SingleRequestHttpServer.AwaitOperationAsync(ScheduleUrlCompletionRefreshAsync(playlist, "first"), httpRequests, httpOperation.Token);
            testSettings.Commit((nameof(testSettings.PlaylistMd5UrlMappingTsvUri), equivalentSource));
            await SingleRequestHttpServer.AwaitOperationAsync(ScheduleUrlCompletionRefreshAsync(playlist, "reload"), httpRequests, httpOperation.Token);

            CollectionAssert.AreEqual(new[] { firstTarget }, server.RequestTargets);
            Assert.AreEqual(1, stellaFetchCount);
            Assert.AreEqual("https://example.com/main-first", tsvEntry.EffectiveUrl.AbsoluteUri);
            Assert.AreEqual("https://example.com/diff-first", tsvEntry.EffectiveUrlDiff.AbsoluteUri);
            Assert.AreEqual(new Uri("https://example.com/main-stella-b"), stellaEntry.RuntimeUrlCompletion);
            Assert.AreEqual(new Uri("https://example.com/diff-stella-b"), stellaEntry.RuntimeUrlDiffCompletion);

            testSettings.Commit((nameof(testSettings.PlaylistMd5UrlMappingTsvUri), secondSource));
            testSettings = TestSettingsFactory.OpenSettings(settingsPath);
            Assert.AreEqual(secondSource, testSettings.PlaylistMd5UrlMappingTsvUri);
            BMSTable imported = CreateTable(5010, "Imported");
            BMSTableEntry importedEntry = CreateEntry("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "Imported");
            imported.entries = [importedEntry];
            playlist.ApplyCachedPlaylistUrlCompletionToTables([imported], "imported_before_refresh");
            Assert.AreEqual(new Uri("https://example.com/main-stella-a"), importedEntry.EffectiveUrl);
            Assert.AreEqual(new Uri("https://example.com/diff-stella-a"), importedEntry.EffectiveUrlDiff);
            await SingleRequestHttpServer.AwaitOperationAsync(ScheduleUrlCompletionRefreshAsync(playlist, "settings_changed"), httpRequests, httpOperation.Token);

            CollectionAssert.AreEqual(new[] { firstTarget, secondTarget }, server.RequestTargets);
            Assert.AreEqual(1, stellaFetchCount);
            Assert.AreEqual("https://example.com/main-second", tsvEntry.RuntimeUrlCompletion.AbsoluteUri);
            Assert.AreEqual("https://example.com/diff-second", tsvEntry.RuntimeUrlDiffCompletion.AbsoluteUri);
            Assert.AreEqual("https://example.com/main-second", tsvEntry.EffectiveUrl.AbsoluteUri);
            Assert.AreEqual("https://example.com/diff-second", tsvEntry.EffectiveUrlDiff.AbsoluteUri);
            await server.Completion.WaitAsync(httpOperation.Token);
            Assert.AreEqual(2, Directory.GetFiles(Path.Combine(profile.ExternalCacheDirectoryPath, "md5-url-map"), "*.tsv").Length);

            // Listenerは有限応答で停止済みなので、この先は保存版を読み直してから取得に失敗します。
            testSettings.Commit((nameof(testSettings.PlaylistMd5UrlMappingTsvUri), equivalentSource));
            await SingleRequestHttpServer.AwaitOperationAsync(ScheduleUrlCompletionRefreshAsync(playlist, "back_to_first"), httpRequests, httpOperation.Token);
            Assert.AreEqual("https://example.com/main-first", tsvEntry.EffectiveUrl.AbsoluteUri);
            Assert.AreEqual("https://example.com/diff-first", tsvEntry.EffectiveUrlDiff.AbsoluteUri);
            testSettings.Commit((nameof(testSettings.PlaylistMd5UrlMappingTsvUri), secondSource));
            await SingleRequestHttpServer.AwaitOperationAsync(ScheduleUrlCompletionRefreshAsync(playlist, "back_to_second"), httpRequests, httpOperation.Token);
            Assert.AreEqual("https://example.com/main-second", tsvEntry.EffectiveUrl.AbsoluteUri);
            Assert.AreEqual("https://example.com/diff-second", tsvEntry.EffectiveUrlDiff.AbsoluteUri);
            CollectionAssert.AreEqual(new[] { firstSource, secondSource, new Uri(equivalentSource).AbsoluteUri, secondSource }, tsvRequests);
            Assert.AreEqual(1, stellaFetchCount);
        }
        catch (Exception httpPrimary) { httpPrimaryFailure = httpPrimary; throw; }
        finally
        {
            using var httpCleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            playlist?.RequestShutdown("http-fixture-cleanup");
            httpOperation.Cancel();
            Exception? httpJoinFailure = null;
            try { await SingleRequestHttpServer.CompleteCleanupAsync(httpCleanup.Token, httpPrimaryFailure, httpRequests, httpServers.ToArray()); }
            catch (Exception httpJoinError) { httpJoinFailure = httpJoinError; }
            if (httpJoinFailure != null && httpCleanup.IsCancellationRequested) { throw httpJoinFailure; }
            try
            {

                playlist?.RequestShutdown("source-case-fixture");
                httpCleanup.Token.ThrowIfCancellationRequested(); DeleteTempSongDbDirectory(tempDbPath);

            }
            catch (Exception httpSecondaryError)
            {
                if (httpJoinFailure != null) { throw new AggregateException(httpJoinFailure, httpSecondaryError); }
                if (httpPrimaryFailure != null) { throw new AggregateException(httpPrimaryFailure, httpSecondaryError); }
                throw;
            }
            if (httpJoinFailure != null) { throw httpJoinFailure; }
        }
    }

    /// <summary>切替先のホスト・転送先・圧縮本文を処理できなければ元のTSV補完を解除し、元の保存版を保持しながら今回取得したStellaを適用します。</summary>
    [TestMethod]
    [DataRow("host")]
    [DataRow("redirect")]
    [DataRow("gzip")]
    [TestCategory("Playlist")]
    public async Task BMSPlaylist_UnusableTsvHttpSourceDropsOtherSourceAndAppliesStella(string failureKind)
    {
        const string invalidHostSource = "https://example.invalid／bms/list.tsv";
        Assert.IsTrue(PlaylistUrlCompletionSupport.TryResolveSourceUri(invalidHostSource, out _));
        string databasePath = CreateEmptySongDbPath(databaseScope);
        ApplicationPathSnapshot profile = CreateCompletionProfile();
        const string tsvMd5 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string stellaMd5 = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        operation.CancelAfter(TimeSpan.FromSeconds(30));
        const string initialBody = $"md5\turl_diff\turl\n{tsvMd5}\thttps://example.com/tsv-diff\thttps://example.com/tsv";
        var initialServer = new SingleRequestHttpServer(operation.Token, Encoding.UTF8.GetBytes(initialBody));
        ownedHttpTasks.Add(initialServer.Completion);
        string source = new Uri(initialServer.Address, "initial.tsv").AbsoluteUri;
        bool enableStella = false;
        TestBmsPlaylist playlist = CreateCompletionPlaylist(databasePath, profile,
            () => new PlaylistUrlCompletionOptionsSnapshot
            {
                EnablePlaylistUrlCompletion = true,
                PlaylistMd5UrlMappingTsvUri = source,
                EnableStellaFullPlaylistUrlCompletion = enableStella
            },
            stellaFetcher: (_, _) => Task.FromResult(
                $$"""[{"md5":"{{stellaMd5}}","url":"https://example.com/stella","url_diff":"https://example.com/stella-diff"}]"""));
        SingleRequestHttpServer? server = null;
        Exception? primaryFailure = null;
        try
        {
            BMSTable table = CreateTable(5005, "TsvHostTable");
            BMSTableEntry initial = CreateEntry(tsvMd5, "Initial");
            table.entries = [initial];
            playlist.BMSTables = new ObservableCollection<BMSTable>([table]);
            await SingleRequestHttpServer.AwaitOperationAsync(ScheduleUrlCompletionRefreshAsync(playlist, "initial"), ownedHttpTasks, operation.Token);
            Assert.AreEqual(new Uri("https://example.com/tsv"), initial.EffectiveUrl);

            server = failureKind switch
            {
                "redirect" => new SingleRequestHttpServer(operation.Token, [], responseStatusCode: System.Net.HttpStatusCode.Redirect,
                    additionalResponseHeaders: $"Location: {invalidHostSource}\r\n"),
                "gzip" => new SingleRequestHttpServer(operation.Token, Encoding.UTF8.GetBytes("not compressed"),
                    additionalResponseHeaders: "Content-Encoding: gzip\r\n"),
                _ => null
            };
            source = invalidHostSource;
            if (server != null)
            {
                ownedHttpTasks.Add(server.Completion);
                source = new Uri(server.Address, "map.tsv").AbsoluteUri;
            }
            enableStella = true;
            BMSTableEntry fetched = CreateEntry(stellaMd5, "Fetched");
            table.entries = [initial, fetched];
            await SingleRequestHttpServer.AwaitOperationAsync(ScheduleUrlCompletionRefreshAsync(playlist, "source_changed"), ownedHttpTasks, operation.Token);

            Assert.IsNull(initial.EffectiveUrl);
            Assert.IsNull(initial.EffectiveUrlDiff);
            Assert.AreEqual(new Uri("https://example.com/stella"), fetched.EffectiveUrl);
            Assert.AreEqual(new Uri("https://example.com/stella-diff"), fetched.EffectiveUrlDiff);
            Assert.AreEqual(initialBody, File.ReadAllText(GetOnlyCompletionCacheFile(profile, "md5-url-map")));
            if (server != null)
            {
                await server.Completion.WaitAsync(operation.Token);
                CollectionAssert.AreEqual(new[] { "/map.tsv" }, server.RequestTargets);
            }
        }
        catch (Exception failure) { primaryFailure = failure; throw; }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            playlist.RequestShutdown("unusable-tsv-source-cleanup");
            operation.Cancel();
            await SingleRequestHttpServer.CompleteCleanupAsync(cleanup.Token, primaryFailure, ownedHttpTasks, server == null ? [initialServer] : [initialServer, server]);
        }
    }

    /// <summary>通常の取得失敗と内部故障で同じHTTP取得元の保存版を保持し、内部故障だけを伝播します。次の明示要求では再取得できます。</summary>
    [TestMethod]
    [DataRow("http")]
    [DataRow("io")]
    [DataRow("timeout")]
    [DataRow("internal")]
    [DataRow("internalUri")]
    [DataRow("resource")]
    public async Task BMSPlaylist_UrlCompletionDistinguishesUnavailableSourceFromInternalFailure(string kind)
    {
        string databasePath = CreateEmptySongDbPath(databaseScope);
        ApplicationPathSnapshot profile = CreateCompletionProfile();
        TestBmsPlaylist? playlist = null;
        try
        {
            Exception failure = kind switch
            {
                "http" => new HttpRequestException("source unavailable"),
                "io" => new IOException("source unreadable"),
                "timeout" => new TaskCanceledException("source timeout"),
                "resource" => new OutOfMemoryException("resource failure"),
                "internalUri" => new UriFormatException("internal URI failure"),
                _ => new InvalidOperationException("internal failure")
            };
            bool shouldFail = false;
            int fetchCount = 0;
            var options = new PlaylistUrlCompletionOptionsSnapshot
            {
                EnablePlaylistUrlCompletion = true,
                PlaylistMd5UrlMappingTsvUri = "https://譜面.invalid/first.tsv",
                OverwritePlaylistUrlsWithCompletion = true
            };
            string response = "https://example.invalid/first";
            Func<Uri, CancellationToken, Task<string>> fetch = (_, _) =>
                {
                    fetchCount++;
                    if (shouldFail) { throw failure; }
                    return Task.FromResult("md5\turl_diff\turl\r\naaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\t\t" + response);
                };
            playlist = CreateCompletionPlaylist(databasePath, profile, () => options, tsvFetcher: fetch);
            BMSTable table = CreateTable(5004, "SourceFailureTable");
            BMSTableEntry entry = CreateEntry("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "SourceFailureSong");
            table.entries = [entry];
            playlist.BMSTables = new ObservableCollection<BMSTable>([table]);
            await ScheduleUrlCompletionRefreshAsync(playlist, "initial");
            var previous = new Uri(response);
            Assert.AreEqual(previous, entry.RuntimeUrlCompletion);
            playlist.RequestShutdown("reopen-profile");
            playlist = CreateCompletionPlaylist(databasePath, profile, () => options, tsvFetcher: fetch);
            table = CreateTable(5004, "ReopenedSourceFailureTable");
            entry = CreateEntry("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "ReopenedSourceFailureSong");
            table.entries = [entry];
            playlist.BMSTables = new ObservableCollection<BMSTable>([table]);
            Assert.IsNull(entry.RuntimeUrlCompletion);
            shouldFail = true;
            Exception? observed = null;
            try { await ScheduleUrlCompletionRefreshAsync(playlist, "reopen_same_source"); }
            catch (Exception exception) { observed = exception; }
            if (kind is "internal" or "internalUri" or "resource") { Assert.AreSame(failure, observed); }
            else { Assert.IsNull(observed); }
            Assert.AreEqual(previous, entry.RuntimeUrlCompletion);
            Assert.AreEqual(2, fetchCount);

            shouldFail = false;
            response = "https://example.invalid/next";
            await ScheduleUrlCompletionRefreshAsync(playlist, "next_explicit_request");
            Assert.AreEqual(3, fetchCount);
            Assert.AreEqual(new Uri(response), entry.RuntimeUrlCompletion);
        }
        finally
        {
            playlist?.RequestShutdown("source-failure-fixture");
            DeleteTempSongDbDirectory(databasePath);
        }
    }

    /// <summary>片方だけの保存版でも新しい構成で先に使えます。両通信の並列開始を確認し、新版の適用と実ファイルへの置換まで回収します。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    [TestCategory("Playlist")]
    public async Task BMSPlaylist_UrlCompletionAppliesOneSavedSourceBeforeParallelHttpFinishes(bool saveTsv)
    {
        const string tsvA = "md5\turl_diff\turl\naaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\t\thttps://example.com/tsv-a";
        const string tsvB = "md5\turl_diff\turl\naaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\t\thttps://example.com/tsv-b";
        const string stellaA = """[{"md5":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb","url":"https://example.com/stella-a"}]""";
        const string stellaB = """[{"md5":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb","url":"https://example.com/stella-b"}]""";
        ApplicationPathSnapshot profile = CreateCompletionProfile();
        string databasePath = CreateEmptySongDbPath(databaseScope);
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        operation.CancelAfter(TimeSpan.FromSeconds(30));
        var seedServer = new SingleRequestHttpServer(operation.Token, Encoding.UTF8.GetBytes(saveTsv ? tsvA : stellaA));
        var tsvServer = new SingleRequestHttpServer(operation.Token, Encoding.UTF8.GetBytes(tsvB), holdBody: true);
        var stellaServer = new SingleRequestHttpServer(operation.Token, Encoding.UTF8.GetBytes(stellaB), holdBody: true);
        ownedHttpTasks.AddRange([seedServer.Completion, tsvServer.Completion, stellaServer.Completion]);
        var source = new Uri(tsvServer.Address, "map.tsv");
        Task<string> fetchSeed(Uri _, CancellationToken token) =>
            AppHttpClient.Shared.GetStringAsync(seedServer.Address, cancellationToken: token);
        TestBmsPlaylist? playlist = null;
        Exception? primaryFailure = null;
        try
        {
            playlist = CreateCompletionPlaylist(databasePath, profile, () => new PlaylistUrlCompletionOptionsSnapshot
            {
                EnablePlaylistUrlCompletion = true,
                PlaylistMd5UrlMappingTsvUri = saveTsv ? source.AbsoluteUri : string.Empty,
                EnableStellaFullPlaylistUrlCompletion = !saveTsv
            }, tsvFetcher: fetchSeed, stellaFetcher: fetchSeed);
            (BMSTableEntry seedTsv, BMSTableEntry seedStella) = SetCompletionEntries(playlist);
            await SingleRequestHttpServer.AwaitOperationAsync(ScheduleUrlCompletionRefreshAsync(playlist, "first_process"), ownedHttpTasks, operation.Token);
            Assert.AreEqual(saveTsv ? new Uri("https://example.com/tsv-a") : null, seedTsv.EffectiveUrl);
            Assert.AreEqual(saveTsv ? null : new Uri("https://example.com/stella-a"), seedStella.EffectiveUrl);
            playlist.RequestShutdown("reopen-profile");

            playlist = CreateCompletionPlaylist(databasePath, profile, () => new PlaylistUrlCompletionOptionsSnapshot
            {
                EnablePlaylistUrlCompletion = true,
                PlaylistMd5UrlMappingTsvUri = source.AbsoluteUri,
                EnableStellaFullPlaylistUrlCompletion = true
            }, stellaFetcher: (_, token) => AppHttpClient.Shared.GetStringAsync(stellaServer.Address, cancellationToken: token));
            (BMSTableEntry tsv, BMSTableEntry stella) = SetCompletionEntries(playlist);
            Assert.IsNull(tsv.EffectiveUrl);
            Assert.IsNull(stella.EffectiveUrl);
            Task refresh = ScheduleUrlCompletionRefreshAsync(playlist, "reopen_profile");
            ownedHttpTasks.Add(refresh);
            await Task.WhenAll(
                tsvServer.WaitForPhaseAsync(tsvServer.BodyPrefixSent.Task, "TSV response held", refresh),
                stellaServer.WaitForPhaseAsync(stellaServer.BodyPrefixSent.Task, "Stella response held", refresh));
            Assert.IsFalse(refresh.IsCompleted);
            Assert.AreEqual(saveTsv ? new Uri("https://example.com/tsv-a") : null, tsv.EffectiveUrl);
            Assert.AreEqual(saveTsv ? null : new Uri("https://example.com/stella-a"), stella.EffectiveUrl);

            tsvServer.ReleaseBody.TrySetResult();
            stellaServer.ReleaseBody.TrySetResult();
            await refresh.WaitAsync(operation.Token);
            Assert.AreEqual(new Uri("https://example.com/tsv-b"), tsv.EffectiveUrl);
            Assert.AreEqual(new Uri("https://example.com/stella-b"), stella.EffectiveUrl);
            Assert.AreEqual(tsvB, File.ReadAllText(GetOnlyCompletionCacheFile(profile, "md5-url-map")));
            Assert.AreEqual(stellaB, File.ReadAllText(GetOnlyCompletionCacheFile(profile, "stella-upload-full")));
        }
        catch (Exception failure) { primaryFailure = failure; throw; }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            tsvServer.ReleaseBody.TrySetResult();
            stellaServer.ReleaseBody.TrySetResult();
            playlist?.RequestShutdown("completion-http-cleanup");
            operation.Cancel();
            await SingleRequestHttpServer.CompleteCleanupAsync(cleanup.Token, primaryFailure, ownedHttpTasks, seedServer, tsvServer, stellaServer);
        }
    }

    /// <summary>不正な受信と保存破損を採用せず、同一本文は再保存しません。整形だけ異なるJSON、配布見出しや独自見出しだけのTSV、空のJSON配列を新しい本文として保存します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task BMSPlaylist_UrlCompletionDistinguishesUnchangedInvalidAndEmptyBodies()
    {
        const string tsvA = "custom\tURL2\tURL1\naaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\t\thttps://example.com/tsv-a";
        const string stellaA = """[{"md5":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb","url":"https://example.com/stella-a"}]""";
        const string invalidTsv = "<html>unavailable</html>";
        const string invalidStella = "{}";
        const string emptyTsv = "md5\turl_diff\turl";
        const string emptyCustomTsv = "custom\tURL2\tURL1";
        const string emptyStella = "[]";
        string formattedStella = "[\n  " + stellaA[1..^1] + "\n]";
        ApplicationPathSnapshot profile = CreateCompletionProfile();
        string databasePath = CreateEmptySongDbPath(databaseScope);
        var options = new PlaylistUrlCompletionOptionsSnapshot
        {
            EnablePlaylistUrlCompletion = true,
            EnableStellaFullPlaylistUrlCompletion = true,
            PlaylistMd5UrlMappingTsvUri = "https://example.invalid/map.tsv"
        };

        async Task refreshAndVerify(string? tsvBody, string? stellaBody, Uri? expectedTsv, Uri? expectedStella)
        {
            int fetches = 0;
            Task<string> fetch(string? body)
            {
                Interlocked.Increment(ref fetches);
                return body == null ? Task.FromException<string>(new HttpRequestException("offline")) : Task.FromResult(body);
            }
            TestBmsPlaylist playlist = CreateCompletionPlaylist(databasePath, profile, () => options,
                (_, _) => fetch(tsvBody), (_, _) => fetch(stellaBody));
            try
            {
                (BMSTableEntry tsv, BMSTableEntry stella) = SetCompletionEntries(playlist);
                await ScheduleUrlCompletionRefreshAsync(playlist, "refresh_from_profile");
                Assert.AreEqual(2, fetches);
                Assert.AreEqual(expectedTsv, tsv.EffectiveUrl);
                Assert.AreEqual(expectedStella, stella.EffectiveUrl);
            }
            finally { playlist.RequestShutdown("reopen-profile"); }
        }

        var tsvUrl = new Uri("https://example.com/tsv-a");
        var stellaUrl = new Uri("https://example.com/stella-a");
        await refreshAndVerify(tsvA, stellaA, tsvUrl, stellaUrl);
        string tsvPath = GetOnlyCompletionCacheFile(profile, "md5-url-map");
        string stellaPath = GetOnlyCompletionCacheFile(profile, "stella-upload-full");
        DateTime oldWriteTime = new(2020, 6, 1, 2, 3, 4, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(tsvPath, oldWriteTime);
        File.SetLastWriteTimeUtc(stellaPath, oldWriteTime);
        Assert.AreEqual(oldWriteTime, File.GetLastWriteTimeUtc(tsvPath));
        Assert.AreEqual(oldWriteTime, File.GetLastWriteTimeUtc(stellaPath));

        await refreshAndVerify(tsvA, stellaA, tsvUrl, stellaUrl);
        Assert.AreEqual(oldWriteTime, File.GetLastWriteTimeUtc(tsvPath));
        Assert.AreEqual(oldWriteTime, File.GetLastWriteTimeUtc(stellaPath));
        await refreshAndVerify(invalidTsv, invalidStella, tsvUrl, stellaUrl);
        Assert.AreEqual(tsvA, File.ReadAllText(tsvPath));
        Assert.AreEqual(stellaA, File.ReadAllText(stellaPath));

        await refreshAndVerify(tsvA, formattedStella, tsvUrl, stellaUrl);
        Assert.AreEqual(formattedStella, File.ReadAllText(stellaPath));
        await refreshAndVerify(emptyTsv, emptyStella, null, null);
        Assert.AreEqual(emptyTsv, File.ReadAllText(tsvPath));
        Assert.AreEqual(emptyStella, File.ReadAllText(stellaPath));

        File.WriteAllText(tsvPath, invalidTsv);
        File.WriteAllBytes(stellaPath, [0xFF, 0xFF]);
        await refreshAndVerify(tsvA, stellaA, tsvUrl, stellaUrl);
        Assert.AreEqual(tsvA, File.ReadAllText(tsvPath));
        Assert.AreEqual(stellaA, File.ReadAllText(stellaPath));

        await refreshAndVerify(emptyCustomTsv, null, null, stellaUrl);
        Assert.AreEqual(emptyCustomTsv, File.ReadAllText(tsvPath));
    }

    /// <summary>正常版の置換をファイル共有で失敗させても、新しいTSV候補を使用でき、旧正常版とStellaの保存は維持します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task BMSPlaylist_UrlCompletionKeepsNewMemoryVersionWhenCacheWriteFails()
    {
        const string tsvA = "md5\turl_diff\turl\naaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\t\thttps://example.com/tsv-a";
        const string tsvB = "md5\turl_diff\turl\naaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\t\thttps://example.com/tsv-b";
        const string stella = """[{"md5":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb","url":"https://example.com/stella"}]""";
        ApplicationPathSnapshot profile = CreateCompletionProfile();
        string databasePath = CreateEmptySongDbPath(databaseScope);
        var options = new PlaylistUrlCompletionOptionsSnapshot
        {
            EnablePlaylistUrlCompletion = true,
            PlaylistMd5UrlMappingTsvUri = "https://example.invalid/map.tsv"
        };
        TestBmsPlaylist playlist = CreateCompletionPlaylist(databasePath, profile, () => options, tsvFetcher: (_, _) => Task.FromResult(tsvA));
        try
        {
            (BMSTableEntry initial, _) = SetCompletionEntries(playlist);
            await ScheduleUrlCompletionRefreshAsync(playlist, "save_initial_tsv");
            Assert.AreEqual(new Uri("https://example.com/tsv-a"), initial.EffectiveUrl);
            playlist.RequestShutdown("reopen-profile");

            options = new PlaylistUrlCompletionOptionsSnapshot
            {
                EnablePlaylistUrlCompletion = true,
                PlaylistMd5UrlMappingTsvUri = options.PlaylistMd5UrlMappingTsvUri,
                EnableStellaFullPlaylistUrlCompletion = true
            };
            string tsvPath = GetOnlyCompletionCacheFile(profile, "md5-url-map");
            Assert.AreEqual(tsvA, File.ReadAllText(tsvPath));
            using (File.Open(tsvPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                playlist = CreateCompletionPlaylist(databasePath, profile, () => options,
                    (_, _) => Task.FromResult(tsvB), (_, _) => Task.FromResult(stella));
                (BMSTableEntry newTsv, BMSTableEntry newStella) = SetCompletionEntries(playlist);
                await ScheduleUrlCompletionRefreshAsync(playlist, "reject_tsv_cache_replacement");
                Assert.AreEqual(new Uri("https://example.com/tsv-b"), newTsv.EffectiveUrl);
                Assert.AreEqual(new Uri("https://example.com/stella"), newStella.EffectiveUrl);
            }
            Assert.AreEqual(tsvA, File.ReadAllText(tsvPath));
            Assert.AreEqual(stella, File.ReadAllText(GetOnlyCompletionCacheFile(profile, "stella-upload-full")));
        }
        finally { playlist.RequestShutdown("completion-fixture"); }
    }

    /// <summary>Stella無効時は取得せず、有効化で適用後に再無効化すると補完を消し、不要な再取得もしません。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task BMSPlaylist_StellaFullSettingDisablesFetchAndClearsStellaRuntimeCompletion()
    {
        string tempDbPath = CreateEmptySongDbPath(databaseScope);
        try
        {
            int stellaFetchCount = 0;
            testSettings.EnablePlaylistUrlCompletion = true;
            testSettings.OverwritePlaylistUrlsWithCompletion = false;
            testSettings.EnableStellaFullPlaylistUrlCompletion = false;
            testSettings.PlaylistMd5UrlMappingTsvUri = "https://example.com/empty.tsv";
            Func<Uri, CancellationToken, Task<string>> tsvFetcher = (uri, cancellationToken) => Task.FromResult("md5\turl_diff\turl");
            Func<Uri, CancellationToken, Task<string>> stellaFetcher = (uri, cancellationToken) =>
            {
                stellaFetchCount++;
                return Task.FromResult("[{\"md5\":\"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\",\"url\":\"https://example.com/main-stella\",\"url_diff\":\"https://example.com/diff-stella\"}]");
            };
            var playlist = new TestBmsPlaylist(databaseScope, tempDbPath, null, null, null, () => PlaylistUrlCompletionOptionsSnapshot.CreateCurrent(testSettings), () => BeatorajaBmtOptionsSnapshot.CreateCurrent(testSettings), () => CustomFolderOutputSettingsSnapshot.CreateCurrent(testSettings), null, tsvFetcher, stellaFetcher, uiScheduler: new TestUiScheduler(() => null));
            BMSTable table = CreateTable(5002, "StellaToggleTable");
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, tempDbPath);
            BMSTableEntry stellaEntry = CreateEntry("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "StellaSong");
            table.entries = [stellaEntry];
            playlist.BMSTables = new ObservableCollection<BMSTable>(new[] { table });
            playlist.CommitBMSTableWithEntriesToDB(table);
            int initialEntryVersion = table.PlaylistEntriesRevision;
            DateTime initialLastUpdate = table.last_update;

            await ScheduleUrlCompletionRefreshAsync(playlist, "disabled");

            Assert.AreEqual(0, stellaFetchCount);
            Assert.IsNull(stellaEntry.RuntimeUrlCompletion);
            Assert.IsNull(stellaEntry.RuntimeUrlDiffCompletion);

            testSettings.EnableStellaFullPlaylistUrlCompletion = true;
            await ScheduleUrlCompletionRefreshAsync(playlist, "enabled");
            PlaylistEntryCommitReceipt completed = playlist.DrainPlaylistEntryCommits().Single();
            Assert.AreEqual(initialEntryVersion, completed.BaseRevision);
            Assert.AreEqual(initialEntryVersion + 1, completed.Revision);
            Assert.AreSame(stellaEntry, completed.Changes.Single().Entry);
            Assert.AreEqual(new Uri("https://example.com/main-stella"), completed.Changes.Single().After.EffectiveUrl);
            Assert.AreEqual(initialLastUpdate, table.last_update);

            Assert.AreEqual(1, stellaFetchCount);
            Assert.AreEqual(new Uri("https://example.com/main-stella"), stellaEntry.RuntimeUrlCompletion);
            Assert.AreEqual(new Uri("https://example.com/diff-stella"), stellaEntry.RuntimeUrlDiffCompletion);

            testSettings.EnableStellaFullPlaylistUrlCompletion = false;
            await ScheduleUrlCompletionRefreshAsync(playlist, "disabled_again");
            PlaylistEntryCommitReceipt cleared = playlist.DrainPlaylistEntryCommits().Single();
            Assert.AreEqual(completed.Revision, cleared.BaseRevision);
            Assert.AreEqual(completed.Revision + 1, cleared.Revision);
            Assert.IsNull(cleared.Changes.Single().After.EffectiveUrl);
            Assert.AreEqual(new Uri("https://example.com/main-stella"), completed.Changes.Single().After.EffectiveUrl,
                "過去の補完結果は解除後も不変です。");
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), tempDbPath).OpenSongDbReadOnly())
            {
                Assert.AreEqual(string.Empty, db.ExecuteScalar<string>("SELECT url FROM playlist_entry WHERE playlist_id = 5002;"));
                Assert.AreEqual(initialLastUpdate, db.Table<BMSTable>().Single(row => row.playlist_id == 5002).last_update);
            }

            Assert.AreEqual(1, stellaFetchCount);
            Assert.IsNull(stellaEntry.RuntimeUrlCompletion);
            Assert.IsNull(stellaEntry.RuntimeUrlDiffCompletion);
        }
        finally
        {
            DeleteTempSongDbDirectory(tempDbPath);
        }
    }

    /// <summary>注入した設定で通信を開始し、退役・新規要求で置き換えられた応答を旧行や保存先へ反映しません。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [TestCategory("Playlist")]
    public async Task BMSPlaylist_UrlCompletionUsesInjectedOptionsAndRetiredResultDoesNotApply(bool retire, bool replaceRequest)
    {
        string tempDbPath = CreateEmptySongDbPath(databaseScope);
        ApplicationPathSnapshot profile = CreateCompletionProfile();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        operation.CancelAfter(TimeSpan.FromSeconds(20));
        const string firstSource = "https://example.invalid/injected.tsv";
        const string replacementSource = "https://example.invalid/replacement.tsv";
        const string firstBody = "md5\turl_diff\turl\naaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\t\thttps://example.com/injected";
        const string replacementBody = "md5\turl_diff\turl\naaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\t\thttps://example.com/replacement";
        CancellationToken capturedToken = default;
        var options = new PlaylistUrlCompletionOptionsSnapshot
        {
            PlaylistMd5UrlMappingTsvUri = firstSource,
            OverwritePlaylistUrlsWithCompletion = true
        };
        int fetchCount = 0;
        Func<Uri, CancellationToken, Task<string>> tsvFetcher = async (uri, cancellationToken) =>
        {
            fetchCount++;
            if (uri.AbsoluteUri == replacementSource) { return replacementBody; }
            capturedToken = cancellationToken;
            entered.TrySetResult();
            await release.Task;
            return firstBody;
        };
        TestBmsPlaylist playlist = CreateCompletionPlaylist(tempDbPath, profile, () => options, tsvFetcher: tsvFetcher);
        Exception? primaryFailure = null;
        try
        {
            (BMSTableEntry entry, _) = SetCompletionEntries(playlist);
            await ScheduleUrlCompletionRefreshAsync(playlist, "disabled");
            Assert.AreEqual(0, fetchCount);
            Assert.IsNull(entry.RuntimeUrlCompletion);

            options = new PlaylistUrlCompletionOptionsSnapshot
            {
                EnablePlaylistUrlCompletion = true,
                PlaylistMd5UrlMappingTsvUri = firstSource,
                OverwritePlaylistUrlsWithCompletion = true
            };
            Task refresh = ScheduleUrlCompletionRefreshAsync(playlist, "enabled");
            ownedHttpTasks.Add(refresh);
            await Task.WhenAny(entered.Task, refresh).WaitAsync(operation.Token);
            Assert.IsTrue(entered.Task.IsCompletedSuccessfully, "TSV通信へ到達しませんでした。");
            Assert.IsFalse(refresh.IsCompleted);
            Task replacement = Task.CompletedTask;
            if (retire)
            {
                playlist.RequestStop("test_replaced_pair");
                Assert.IsTrue(capturedToken.IsCancellationRequested);
            }
            if (replaceRequest)
            {
                options = new PlaylistUrlCompletionOptionsSnapshot
                {
                    EnablePlaylistUrlCompletion = true,
                    PlaylistMd5UrlMappingTsvUri = replacementSource,
                    OverwritePlaylistUrlsWithCompletion = true
                };
                replacement = ScheduleUrlCompletionRefreshAsync(playlist, "replace_request");
                ownedHttpTasks.Add(replacement);
            }
            release.TrySetResult();
            if (retire)
            {
                OperationCanceledException? canceled = null;
                try { await refresh.WaitAsync(operation.Token); }
                catch (OperationCanceledException failure) { canceled = failure; }
                Assert.IsNotNull(canceled);
                Assert.AreEqual(capturedToken, canceled.CancellationToken);
                Assert.IsTrue(refresh.IsCanceled);
                Assert.IsNull(entry.RuntimeUrlCompletion);
                Assert.IsFalse(Directory.Exists(profile.ExternalCacheDirectoryPath));
            }
            else
            {
                await Task.WhenAll(refresh, replacement).WaitAsync(operation.Token);
                Assert.AreEqual(new Uri(replaceRequest ? "https://example.com/replacement" : "https://example.com/injected"), entry.RuntimeUrlCompletion);
                Assert.AreEqual(replaceRequest ? replacementBody : firstBody, File.ReadAllText(GetOnlyCompletionCacheFile(profile, "md5-url-map")));
                Assert.AreEqual(1, playlist.DrainPlaylistEntryCommits().Count(), "後着した旧応答で一時的な補完差分も作らないこと。");
            }
            Assert.AreEqual(replaceRequest ? 2 : 1, fetchCount);
        }
        catch (Exception failure) { primaryFailure = failure; throw; }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            release.TrySetResult();
            playlist.RequestShutdown("completion-request-cleanup");
            await SingleRequestHttpServer.CompleteCleanupAsync(cleanup.Token, primaryFailure, ownedHttpTasks);
        }
    }

    /// <summary>別名sourceから取得した候補のpath/query case差をURL1/2の正規receiptへ捕捉し、通常配送で同じ実表示行へ反映します。</summary>
    /// <remarks>workspace接続前だけreceiptを直接取得し、接続後は単一consumerへ任せます。空の保存URLでも両effective URLを表示する旧保証を含みます。</remarks>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task PlaylistDetailVirtualView_CandidateCaseChangesFlowThroughReceiptAndUpdateSameRow()
    {
        string songDbPath = CreateEmptySongDbPath(databaseScope);
        TestBmsPlaylist? playlist = null;
        TestBmsLibrary? library = null;
        PlaylistWorkspaceViewModel? workspace = null;
        try
        {
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            testSettings.OperationModeLR2DB = false;
            testSettings.EnablePlaylistUrlCompletion = true;
            testSettings.EnableStellaFullPlaylistUrlCompletion = false;
            testSettings.OverwritePlaylistUrlsWithCompletion = false;
            testSettings.PlaylistMd5UrlMappingTsvUri = "https://example.com/initial.tsv";
            const string upperMain = "https://example.com/Song.zip";
            const string lowerMain = "https://example.com/song.zip";
            const string upperDiff = "https://example.com/diff?token=Value";
            const string lowerDiff = "https://example.com/diff?token=value";
            var fetchedSources = new List<string>();
            Func<Uri, CancellationToken, Task<string>> fetcher = (uri, _) =>
            {
                fetchedSources.Add(uri.AbsolutePath);
                (string main, string diff) = uri.AbsolutePath switch
                {
                    "/initial.tsv" or "/display.tsv" => (upperMain, upperDiff),
                    "/candidate.tsv" => (lowerMain, lowerDiff),
                    "/equivalent.tsv" => ("HTTPS://EXAMPLE.COM/song.zip", "HTTPS://EXAMPLE.COM/diff?token=value"),
                    _ => throw new InvalidOperationException("Unknown completion fixture source: " + uri)
                };
                return Task.FromResult($"md5\turl_diff\turl\r\neeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee\t{diff}\t{main}");
            };
            library = new TestBmsLibrary(databaseScope, songDbPath, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null), settings: testSettings);
            playlist = new TestBmsPlaylist(databaseScope, songDbPath, null, null, null, () => PlaylistUrlCompletionOptionsSnapshot.CreateCurrent(testSettings), () => BeatorajaBmtOptionsSnapshot.CreateCurrent(testSettings), () => CustomFolderOutputSettingsSnapshot.CreateCurrent(testSettings), null, fetcher, (_, _) => Task.FromResult("[]"), uiScheduler: new TestUiScheduler(() => null));
            BMSTable table = CreateTable(5004, "CandidateCase");
            BMSTableEntry entry = CreateEntry(new string('e', 32), "CandidateSong");
            table.entries = [entry];
            playlist.BMSTables = new ObservableCollection<BMSTable>([table]);
            playlist.CommitBMSTableWithEntriesToDB(table);
            int initialRevision = table.PlaylistEntriesRevision;

            await ScheduleUrlCompletionRefreshAsync(playlist, "initial_candidate");
            PlaylistEntryCommitReceipt initial = playlist.DrainPlaylistEntryCommits().Single();
            Assert.AreEqual(initialRevision, initial.BaseRevision);
            Assert.AreEqual(initialRevision + 1, initial.Revision);
            PlaylistEntryChange initialChange = initial.Changes.Single();
            Assert.AreSame(entry, initialChange.Entry);
            Assert.IsNull(initialChange.Before.EffectiveUrl);
            Assert.IsNull(initialChange.Before.EffectiveUrlDiff);
            Assert.AreEqual(upperMain, initialChange.After.EffectiveUrl.AbsoluteUri);
            Assert.AreEqual(upperDiff, initialChange.After.EffectiveUrlDiff.AbsoluteUri);

            // source は case 以外も変え、取得前キャッシュの誤りを候補比較の判定へ混ぜません。
            testSettings.PlaylistMd5UrlMappingTsvUri = "https://example.com/candidate.tsv";
            await ScheduleUrlCompletionRefreshAsync(playlist, "candidate_case");
            PlaylistEntryCommitReceipt changed = playlist.DrainPlaylistEntryCommits().Single();
            Assert.AreEqual(initial.Revision, changed.BaseRevision);
            Assert.AreEqual(initial.Revision + 1, changed.Revision);
            PlaylistEntryChange change = changed.Changes.Single();
            Assert.AreSame(entry, change.Entry);
            Assert.AreEqual(upperMain, change.Before.EffectiveUrl.AbsoluteUri);
            Assert.AreEqual(upperDiff, change.Before.EffectiveUrlDiff.AbsoluteUri);
            Assert.AreEqual(lowerMain, change.After.EffectiveUrl.AbsoluteUri);
            Assert.AreEqual(lowerDiff, change.After.EffectiveUrlDiff.AbsoluteUri);
            Assert.AreEqual(lowerMain, entry.RuntimeUrlCompletion.AbsoluteUri);
            Assert.AreEqual(lowerDiff, entry.RuntimeUrlDiffCompletion.AbsoluteUri);
            Assert.AreEqual(lowerMain, entry.EffectiveUrl.AbsoluteUri);
            Assert.AreEqual(lowerDiff, entry.EffectiveUrlDiff.AbsoluteUri);

            testSettings.PlaylistMd5UrlMappingTsvUri = "https://example.com/equivalent.tsv";
            await ScheduleUrlCompletionRefreshAsync(playlist, "equivalent_candidate");
            Assert.IsTrue(playlist.DrainPlaylistEntryCommits().IsEmpty);
            Assert.AreEqual(changed.Revision, table.PlaylistEntriesRevision);
            Assert.AreEqual(lowerMain, entry.RuntimeUrlCompletion.AbsoluteUri);
            Assert.AreEqual(lowerDiff, entry.RuntimeUrlDiffCompletion.AbsoluteUri);

            TestBmsPlaylist store = playlist;
            TestBmsLibrary catalog = library;
            workspace = SharedPlaylistWorkspaceFixture.CreateDetailWorkspace(out _, playlistStoreProvider: () => store,
                playlistLibraryProvider: () => catalog);
            workspace.SetDetailDataSource(new PlaylistDetailDataSource(catalog, store, new MainChartRowProjectionOwner()));
            workspace.RequestDetailSelection(table);
            await workspace.RequestDetailRefreshTask(MainViewUpdateMode.PlaylistFilterSelected,
                MainViewUpdateMode.PlaylistFilterSelected, MainViewUpdateMode.PlaylistFilterSelected, false, default);
            var rows = (PlaylistDetailVirtualView)workspace.DetailViewState.View.Rows;
            var row = (PlaylistDetailRow)rows[0];
            Assert.AreSame(entry, row.Entry);
            Assert.AreEqual(lowerMain, row.Url.AbsoluteUri);
            Assert.AreEqual(lowerDiff, row.Url_diff.AbsoluteUri);

            testSettings.PlaylistMd5UrlMappingTsvUri = "https://example.com/display.tsv";
            await ScheduleUrlCompletionRefreshAsync(playlist, "display_candidate_case");
            await workspace.WaitForDetailBuildIdleAsync();

            Assert.AreSame(rows, workspace.DetailViewState.View.Rows);
            Assert.AreSame(row, rows[0]);
            Assert.AreEqual(upperMain, row.Url.AbsoluteUri);
            Assert.AreEqual(upperDiff, row.Url_diff.AbsoluteUri);
            Assert.AreEqual(upperMain, entry.RuntimeUrlCompletion.AbsoluteUri);
            Assert.AreEqual(upperDiff, entry.RuntimeUrlDiffCompletion.AbsoluteUri);
            Assert.AreEqual(changed.Revision + 1, table.PlaylistEntriesRevision);
            Assert.AreEqual(table.PlaylistEntriesRevision, workspace.DetailViewState.Source.LastBuiltPlaylistRevision);
            Assert.IsNull(entry.Url);
            Assert.IsNull(entry.Url_diff);
            Assert.AreEqual(upperMain, initialChange.After.EffectiveUrl.AbsoluteUri, "過去receiptは後続の適用でも不変です。");
            Assert.AreEqual(lowerMain, change.After.EffectiveUrl.AbsoluteUri);
            Assert.AreEqual(lowerDiff, change.After.EffectiveUrlDiff.AbsoluteUri);
            CollectionAssert.AreEqual(new[] { "/initial.tsv", "/candidate.tsv", "/equivalent.tsv", "/display.tsv" }, fetchedSources);
        }
        finally
        {
            try
            {
                if (workspace != null)
                {
                    workspace.CancelDetailBuilds();
                    await workspace.WaitForDetailBuildIdleAsync();
                }
            }
            finally
            {
                workspace?.Dispose();
                playlist?.RequestShutdown("candidate-case-fixture");
                library?.RequestShutdown("candidate-case-fixture");
                DeleteTempSongDbDirectory(songDbPath);
            }
        }
    }

    /// <summary>ローカル表のmemo編集保存で主URL・差分URLの補完も確定し、新DB読取と表の更新時刻へ反映します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task DetailEdit_LocalPlaylistMaterializesEffectiveUrlsIntoDatabase()
    {
        string tempDbPath = CreateEmptySongDbPath(databaseScope);
        PlaylistWorkspaceViewModel? workspace = null;
        TestBmsPlaylist? playlist = null;
        TestBmsLibrary? library = null;
        try
        {
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, tempDbPath);
            BMSTable table = CreateTable(4001, "LocalTable");
            DateTime oldLastUpdate = DateTime.Now.AddDays(1);
            table.last_update = oldLastUpdate;
            BMSTableEntry entry = CreateEntry("ffffffffffffffffffffffffffffffff", "LocalSong");
            table.entries = [entry];
            workspace = CreateSavedDetailWorkspace(tempDbPath, table, out playlist, out library);
            entry.ApplyRuntimeUrlCompletion(new Uri("https://example.com/runtime"), new Uri("https://example.com/runtime-diff"), overwriteExisting: false);

            await SaveDetailMemoAsync(workspace, entry, "saved memo");

            using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), tempDbPath).OpenSongDbReadOnly();
            BMSTableEntry storedEntry = db.Table<BMSTableEntry>().Single(row => row.playlist_id == table.playlist_id && row.md5 == entry.md5);
            Assert.AreEqual("saved memo", storedEntry.memo);
            Assert.AreEqual(new Uri("https://example.com/runtime"), entry.Url);
            Assert.AreEqual(new Uri("https://example.com/runtime-diff"), entry.Url_diff);
            Assert.AreEqual(new Uri("https://example.com/runtime"), entry.EffectiveUrl);
            Assert.AreEqual(new Uri("https://example.com/runtime-diff"), entry.EffectiveUrlDiff);
            Assert.AreEqual(new Uri("https://example.com/runtime"), storedEntry.Url);
            Assert.AreEqual(new Uri("https://example.com/runtime-diff"), storedEntry.Url_diff);
            BMSTable storedTable = db.Table<BMSTable>().Single(row => row.playlist_id == table.playlist_id);
            Assert.IsTrue(table.last_update > oldLastUpdate);
            Assert.AreEqual(table.last_update, storedTable.last_update);
        }
        finally
        {
            if (workspace != null)
            {
                workspace.CancelDetailBuilds();
                await workspace.WaitForDetailBuildIdleAsync();
            }
            playlist?.RequestShutdown("url-completion-edit-fixture");
            library?.RequestShutdown("url-completion-edit-fixture");
            DeleteTempSongDbDirectory(tempDbPath);
        }
    }

    /// <summary>URL1/2の空文字・空白だけは当該補完ごと解除し、有効入力は置換します。他方の補完材料化・保存値保持をDBと実効表示で確認します。</summary>
    /// <remarks>実編集Taskと別属性保存を終端まで待ち、旧補完の復活と両URL一括消去を検出します。実セルの空欄配送とEscapeは既存WPF系列が分担します。</remarks>
    [TestMethod]
    [DataRow(nameof(PlaylistDetailRow.Url), "", false)]
    [DataRow(nameof(PlaylistDetailRow.Url), "", true)]
    [DataRow(nameof(PlaylistDetailRow.Url), " \t ", false)]
    [DataRow(nameof(PlaylistDetailRow.Url), " \t ", true)]
    [DataRow(nameof(PlaylistDetailRow.Url_diff), "", false)]
    [DataRow(nameof(PlaylistDetailRow.Url_diff), "", true)]
    [DataRow(nameof(PlaylistDetailRow.Url_diff), " \t ", false)]
    [DataRow(nameof(PlaylistDetailRow.Url_diff), " \t ", true)]
    [DataRow(nameof(PlaylistDetailRow.Url), "https://example.com/manual", false)]
    [DataRow(nameof(PlaylistDetailRow.Url), "https://example.com/manual", true)]
    [DataRow(nameof(PlaylistDetailRow.Url_diff), "https://example.com/manual", false)]
    [DataRow(nameof(PlaylistDetailRow.Url_diff), "https://example.com/manual", true)]
    [TestCategory("Playlist")]
    public async Task DetailEdit_LocalUrlClearOrReplacePreservesOtherUrl(string propertyName, string text, bool completeOther)
    {
        string path = CreateEmptySongDbPath(databaseScope);
        PlaylistWorkspaceViewModel? workspace = null;
        TestBmsPlaylist? playlist = null;
        TestBmsLibrary? library = null;
        try
        {
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, path);
            BMSTable table = CreateTable(4103, "URL edit");
            BMSTableEntry entry = CreateEntry(new string('e', 32), "URL edit song");
            entry.Url = new Uri("https://example.com/saved-main");
            entry.Url_diff = new Uri("https://example.com/saved-diff");
            table.entries = [entry];
            workspace = CreateSavedDetailWorkspace(path, table, out playlist, out library);
            bool editMain = propertyName == nameof(PlaylistDetailRow.Url);
            entry.ApplyRuntimeUrlCompletion(
                editMain || completeOther ? new Uri("https://example.com/runtime-main") : null,
                !editMain || completeOther ? new Uri("https://example.com/runtime-diff") : null,
                overwriteExisting: true);
            var source = new PlaylistDetailSourceRow(entry, resolvedChart: null);
            PlaylistDetailRow row = source.CreateViewRow();
            workspace.DetailViewState.Source.Rows = [source];
            var context = new MainChartListCellEditContext(row, propertyName,
                ChartOperationSourceScope.PlaylistOwned, MainViewOperationSection.Playlist);
            Assert.IsTrue(workspace.CanBeginDetailEdit(context));
            workspace.BeginDetailEdit(context);
            await workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(context, text, commit: true));
            Assert.IsFalse(workspace.DetailViewState.Source.IsPlaylistCellEditing);

            Uri? editedUrl = string.IsNullOrWhiteSpace(text) ? null : new Uri("https://example.com/manual");
            Uri otherUrl = new(editMain
                ? completeOther ? "https://example.com/runtime-diff" : "https://example.com/saved-diff"
                : completeOther ? "https://example.com/runtime-main" : "https://example.com/saved-main");
            Uri? expectedMain = editMain ? editedUrl : otherUrl;
            Uri? expectedDiff = editMain ? otherUrl : editedUrl;
            void AssertUrls()
            {
                Assert.AreEqual(expectedMain, entry.Url);
                Assert.AreEqual(expectedDiff, entry.Url_diff);
                Assert.AreEqual(expectedMain, entry.EffectiveUrl);
                Assert.AreEqual(expectedDiff, entry.EffectiveUrlDiff);
                Assert.IsNull(entry.RuntimeUrlCompletion);
                Assert.IsNull(entry.RuntimeUrlDiffCompletion);
                Assert.AreEqual(expectedMain, row.Url);
                Assert.AreEqual(expectedDiff, row.Url_diff);
                PlaylistDetailRow current = new PlaylistDetailSourceRow(entry, resolvedChart: null).CreateViewRow();
                Assert.AreEqual(expectedMain, current.Url);
                Assert.AreEqual(expectedDiff, current.Url_diff);
                using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), path).OpenSongDbReadOnly();
                BMSTableEntry saved = db.Table<BMSTableEntry>().Single();
                Assert.AreEqual(expectedMain, saved.Url);
                Assert.AreEqual(expectedDiff, saved.Url_diff);
            }
            AssertUrls();
            await SaveDetailMemoAsync(workspace, entry, "after URL edit");
            AssertUrls();
        }
        finally
        {
            if (workspace != null) { workspace.CancelDetailBuilds(); await workspace.WaitForDetailBuildIdleAsync(); workspace.Dispose(); }
            playlist?.RequestShutdown("url-edit-fixture");
            library?.RequestShutdown("url-edit-fixture");
            DeleteTempSongDbDirectory(path);
        }
    }

    /// <summary>外部同期表のmemoは保存する一方、主URL・差分URL補完は実効表示だけに保持し、外部由来の保存値へ混入させません。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task DetailEdit_ExternalSyncPlaylistDoesNotMaterializeEffectiveUrls()
    {
        string tempDbPath = CreateEmptySongDbPath(databaseScope);
        PlaylistWorkspaceViewModel? workspace = null;
        TestBmsPlaylist? playlist = null;
        TestBmsLibrary? library = null;
        try
        {
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, tempDbPath);
            BMSTable table = CreateTable(4002, "ExternalTable");
            table.Page_url = new Uri("https://example.com/page.html");
            table.Header_url = new Uri("https://example.com/header.json");
            table.Data_url = new Uri("https://example.com/data.json");
            table.EnableExternalSync();
            BMSTableEntry entry = CreateEntry("12121212121212121212121212121212", "ExternalSong");
            table.entries = [entry];
            workspace = CreateSavedDetailWorkspace(tempDbPath, table, out playlist, out library);
            entry.ApplyRuntimeUrlCompletion(new Uri("https://example.com/runtime"), new Uri("https://example.com/runtime-diff"), overwriteExisting: false);

            await SaveDetailMemoAsync(workspace, entry, "saved memo");

            using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), tempDbPath).OpenSongDbReadOnly();
            BMSTableEntry storedEntry = db.Table<BMSTableEntry>().Single(row => row.playlist_id == table.playlist_id && row.md5 == entry.md5);
            Assert.AreEqual("saved memo", storedEntry.memo);
            Assert.IsNull(entry.Url);
            Assert.IsNull(entry.Url_diff);
            Assert.AreEqual(new Uri("https://example.com/runtime"), entry.EffectiveUrl);
            Assert.AreEqual(new Uri("https://example.com/runtime-diff"), entry.EffectiveUrlDiff);
            Assert.IsNull(storedEntry.Url);
            Assert.IsNull(storedEntry.Url_diff);
        }
        finally
        {
            if (workspace != null)
            {
                workspace.CancelDetailBuilds();
                await workspace.WaitForDetailBuildIdleAsync();
            }
            playlist?.RequestShutdown("url-completion-edit-fixture");
            library?.RequestShutdown("url-completion-edit-fixture");
            DeleteTempSongDbDirectory(tempDbPath);
        }
    }

    /// <summary>MD5なしのSHA256行を二回memo編集しても一行を更新し、互換識別子で重複行を増やしません。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task DetailEdit_Sha256Identity_ReplacesExistingRowWithoutDuplicates()
    {
        string tempDbPath = CreateEmptySongDbPath(databaseScope);
        PlaylistWorkspaceViewModel? workspace = null;
        TestBmsPlaylist? playlist = null;
        TestBmsLibrary? library = null;
        try
        {
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, tempDbPath);
            BMSTable table = CreateTable(4003, "ShaTable");
            TestablePlaylistEntry entry = CreateShaOnlyEntry("3434343434343434343434343434343434343434343434343434343434343434", "ShaSong", "before");
            table.entries = [entry];
            workspace = CreateSavedDetailWorkspace(tempDbPath, table, out playlist, out library);

            await SaveDetailMemoAsync(workspace, entry, "memo-1");
            await SaveDetailMemoAsync(workspace, entry, "memo-2");

            using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), tempDbPath).OpenSongDbReadOnly();
            List<BMSTableEntry> rows = [.. db.Table<BMSTableEntry>().Where(row => row.playlist_id == table.playlist_id)];
            Assert.AreEqual(1, rows.Count);
            Assert.AreEqual("memo-2", rows[0].memo);
            Assert.IsNull(rows[0].md5);
        }
        finally
        {
            if (workspace != null)
            {
                workspace.CancelDetailBuilds();
                await workspace.WaitForDetailBuildIdleAsync();
            }
            playlist?.RequestShutdown("url-completion-edit-fixture");
            library?.RequestShutdown("url-completion-edit-fixture");
            DeleteTempSongDbDirectory(tempDbPath);
        }
    }

    /// <summary>SHA256だけで保存された行の編集時にbmsonのMD5を補い、元SHA256を保って旧行を置換し二重登録しません。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task DetailEdit_AddedMd5ReplacesExistingSha256CompatibilityRow()
    {
        string tempDbPath = CreateEmptySongDbPath(databaseScope);
        PlaylistWorkspaceViewModel? workspace = null;
        TestBmsPlaylist? playlist = null;
        TestBmsLibrary? library = null;
        try
        {
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, tempDbPath);
            BMSTable table = CreateTable(4005, "ShaToBothTable");
            string sha256 = "4545454545454545454545454545454545454545454545454545454545454545";
            TestablePlaylistEntry entry = CreateShaOnlyEntry(sha256, "BmsonSong", "old");
            ChartFile chart = ChartTestValues.Empty(ChartFileKind.Bmson) with
            {
                Path = Path.Combine(Path.GetDirectoryName(tempDbPath)!, "song.bmson"),
                Md5 = "abababababababababababababababab",
                Sha256 = sha256
            };
            table.entries = [entry,
                new BMSTableEntry { md5 = chart.Md5, folder = "Other", title = "Other" },
                new BMSTableEntry { md5 = chart.Md5, folder = entry.folder, title = "History", is_removed = true }];
            workspace = CreateSavedDetailWorkspace(tempDbPath, table, out playlist, out library);

            await SaveDetailMemoAsync(workspace, entry, "new", chart);

            using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), tempDbPath).OpenSongDbReadOnly();
            List<BMSTableEntry> rows = [.. db.Table<BMSTableEntry>().Where(row => row.playlist_id == table.playlist_id)];
            Assert.AreEqual(3, rows.Count);
            Assert.IsTrue(rows.Any(row => row.folder == "Other" && !row.is_removed && row.md5 == chart.Md5));
            Assert.IsTrue(rows.Any(row => row.folder == entry.folder && row.is_removed && row.md5 == chart.Md5));
            BMSTableEntry edited = rows.Single(row => row.folder == entry.folder && !row.is_removed);
            Assert.AreEqual(chart.Md5, edited.md5);
            Assert.AreEqual(sha256, edited.sha256);
            Assert.AreEqual("new", edited.memo);
        }
        finally
        {
            if (workspace != null)
            {
                workspace.CancelDetailBuilds();
                await workspace.WaitForDetailBuildIdleAsync();
            }
            playlist?.RequestShutdown("url-completion-edit-fixture");
            library?.RequestShutdown("url-completion-edit-fixture");
            DeleteTempSongDbDirectory(tempDbPath);
        }
    }

    /// <summary>MD5なしのSHA256行をJSON経由で再読込し、hashとタイトルが外部形式への変換で失われません。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void BMSTableEntry_ToJsonObject_RoundTripsSha256()
    {
        TestablePlaylistEntry entry = CreateShaOnlyEntry("5656565656565656565656565656565656565656565656565656565656565656", "ShaRoundTrip", "memo");

        var reloaded = new BMSTableEntry(entry.ToJsonObject());

        Assert.AreEqual(entry.sha256, reloaded.sha256);
        Assert.AreEqual(entry.title, reloaded.title);
    }

    /// <summary>元譜面MD5のnullを空配列・空文字としてJSONへ正規化し、保存互換形式にnullを残しません。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void BMSTableEntry_ToJsonObject_NormalizesNullOrgMd5ToEmpty()
    {
        TestablePlaylistEntry entry = CreateShaOnlyEntry("6767676767676767676767676767676767676767676767676767676767676767", "OrgEmpty", "memo");
        entry.Org_md5 = null;

        JObject json = entry.ToJsonObject();

        CollectionAssert.AreEqual(Array.Empty<string>(), ((JArray)json["org_md5s"]!).Values<string>().ToArray());
        Assert.AreEqual(string.Empty, (string?)json["org_md5"]);
        Assert.AreEqual(string.Empty, entry.org_md5);
    }

    /// <summary>旧保存形式の文字列nullを元譜面なしとしてJSON出力し、文字列をhash候補へ誤解釈しません。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public void BMSTableEntry_ParsesStringNullOrgMd5AsEmpty()
    {
        TestablePlaylistEntry entry = CreateShaOnlyEntry("7878787878787878787878787878787878787878787878787878787878787878", "OrgStringNull", "memo");
        entry.SetOrgMd5Raw("null");

        JObject json = entry.ToJsonObject();

        CollectionAssert.AreEqual(Array.Empty<string>(), ((JArray)json["org_md5s"]!).Values<string>().ToArray());
        Assert.AreEqual(string.Empty, (string?)json["org_md5"]);
    }

    /// <summary>bmsonのmemo編集後もMD5・SHA256・元譜面MD5を新DB読取へ保存し、BMS専用処理で情報を落としません。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task DetailEdit_BmsonPlaylistEntry_PersistsBothHashesAndOrgMd5()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDbPath = CreateEmptySongDbPath(databaseScope);
        PlaylistWorkspaceViewModel? workspace = null;
        TestBmsPlaylist? playlist = null;
        TestBmsLibrary? library = null;
        try
        {
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, tempDbPath);
            BMSTable table = CreateTable(4004, "BmsonTable");
            ChartFile song = ChartTestValues.Empty(ChartFileKind.Bmson) with
            {
                Path = Path.Combine(migrationWorkspace.RootDirectory, "playlist-bmson-test", "song.bmson"),
                Folder = string.Empty,
                RawTitle = "BmsonSong",
                RawArtist = "Artist",
                Level = 12,
                Md5 = "99999999999999999999999999999999",
                Sha256 = "8989898989898989898989898989898989898989898989898989898989898989"
            };
            var entry = new BMSTableEntry((song))
            {
                folder = string.Empty,
                playlist_id = table.playlist_id,
                Org_md5 = ["abababababababababababababababab"]
            };

            table.entries = [entry];
            workspace = CreateSavedDetailWorkspace(tempDbPath, table, out playlist, out library);
            await SaveDetailMemoAsync(workspace, entry, "saved memo");

            using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), tempDbPath).OpenSongDbReadOnly();
            BMSTableEntry storedEntry = db.Table<BMSTableEntry>().Single(row => row.playlist_id == table.playlist_id && row.sha256 == entry.sha256);
            Assert.AreEqual("saved memo", storedEntry.memo);
            Assert.AreEqual("99999999999999999999999999999999", storedEntry.md5);
            Assert.AreEqual("8989898989898989898989898989898989898989898989898989898989898989", storedEntry.sha256);
            CollectionAssert.AreEqual(new[] { "abababababababababababababababab" }, storedEntry.Org_md5);
        }
        finally
        {
            if (workspace != null)
            {
                workspace.CancelDetailBuilds();
                await workspace.WaitForDetailBuildIdleAsync();
            }
            playlist?.RequestShutdown("url-completion-edit-fixture");
            library?.RequestShutdown("url-completion-edit-fixture");
            DeleteTempSongDbDirectory(tempDbPath);
        }
    }

    /// <summary>
    /// 保証：通常ローカル表の5編集属性を実保存Taskの終端まで待ち、entry・編集/同期/再作成row・新DB・新playlistへ反映する。
    /// Aの未編集属性と識別子、B全属性を保持する。実効URLの確定と必要LR2出力は既存ケースへ分担する。
    /// </summary>
    [TestMethod]
    [DataRow(nameof(PlaylistDetailRow.Level), "12.5", 12.5)]
    [DataRow(nameof(PlaylistDetailRow.Level), "2", 2d)]
    [DataRow(nameof(PlaylistDetailRow.Level), "", null)]
    [DataRow(nameof(PlaylistDetailRow.Url), "https://example.com/edited-main", 2d)]
    [DataRow(nameof(PlaylistDetailRow.Url_diff), "https://example.com/edited-diff", 2d)]
    [DataRow(nameof(PlaylistDetailRow.comment), "edited comment", 2d)]
    [DataRow(nameof(PlaylistDetailRow.memo), "edited memo", 2d)]
    public async Task DetailEdit_LocalAttributesPersistThroughFreshPlaylistAndPresentation(string propertyName, string text, double? expectedLevel)
    {
        string songDbPath = CreateEmptySongDbPath(databaseScope);
        TestBmsPlaylist? playlist = null;
        TestBmsPlaylist? reloaded = null;
        TestBmsLibrary? library = null;
        PlaylistWorkspaceViewModel? workspace = null;
        try
        {
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            BMSTable table = CreateTable(4101, "LocalAttributes");
            BMSTableEntry entryA = CreateEntry(new string('a', 32), "A");
            BMSTableEntry entryB = CreateEntry(new string('b', 32), "B");
            entryA.level = 2;
            entryA.Url = new Uri("https://example.com/a-main");
            entryA.Url_diff = new Uri("https://example.com/a-diff");
            entryA.comment = "a comment";
            entryA.memo = "a memo";
            entryB.level = 3;
            entryB.Url = new Uri("https://example.com/b-main");
            entryB.Url_diff = new Uri("https://example.com/b-diff");
            entryB.comment = "b comment";
            entryB.memo = "b memo";
            table.entries = [entryA, entryB];
            BMSTableEntry expectedA = entryA.CreatePlaylistReloadSnapshot();
            BMSTableEntry expectedB = entryB.CreatePlaylistReloadSnapshot();
            switch (propertyName)
            {
                case nameof(PlaylistDetailRow.Level): expectedA.level = expectedLevel; break;
                case nameof(PlaylistDetailRow.Url): expectedA.Url = new Uri("https://example.com/edited-main"); break;
                case nameof(PlaylistDetailRow.Url_diff): expectedA.Url_diff = new Uri("https://example.com/edited-diff"); break;
                case nameof(PlaylistDetailRow.comment): expectedA.comment = "edited comment"; break;
                case nameof(PlaylistDetailRow.memo): expectedA.memo = "edited memo"; break;
                default: throw new AssertFailedException("未承認の編集属性です。");
            }
            workspace = CreateSavedDetailWorkspace(songDbPath, table, out playlist, out library);
            var sourceA = new PlaylistDetailSourceRow(entryA, resolvedChart: null);
            var sourceB = new PlaylistDetailSourceRow(entryB, resolvedChart: null);
            PlaylistDetailRow editedRow = sourceA.CreateViewRow();
            workspace.DetailViewState.Source.Rows = [sourceA, sourceB];
            var context = new MainChartListCellEditContext(editedRow, propertyName,
                ChartOperationSourceScope.PlaylistOwned, MainViewOperationSection.Playlist);
            workspace.BeginDetailEdit(context);
            Assert.IsTrue(workspace.DetailViewState.Source.IsPlaylistCellEditing);
            await workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(context, text, commit: true));
            Assert.IsFalse(workspace.DetailViewState.Source.IsPlaylistCellEditing);

            void AssertEntry(BMSTableEntry actual, bool isA)
            {
                Assert.AreEqual(table.playlist_id, actual.playlist_id);
                Assert.AreEqual(new string(isA ? 'a' : 'b', 32), actual.md5);
                Assert.AreEqual(isA ? "A" : "B", actual.title);
                Assert.AreEqual("TestArtist", actual.artist);
                Assert.AreEqual(string.Empty, actual.folder);
                Assert.AreEqual(isA && propertyName == nameof(PlaylistDetailRow.Level) ? expectedLevel : isA ? 2d : 3d, actual.level);
                Assert.AreEqual(new Uri(isA && propertyName == nameof(PlaylistDetailRow.Url) ? "https://example.com/edited-main"
                    : isA ? "https://example.com/a-main" : "https://example.com/b-main"), actual.Url);
                Assert.AreEqual(new Uri(isA && propertyName == nameof(PlaylistDetailRow.Url_diff) ? "https://example.com/edited-diff"
                    : isA ? "https://example.com/a-diff" : "https://example.com/b-diff"), actual.Url_diff);
                Assert.AreEqual(isA && propertyName == nameof(PlaylistDetailRow.comment) ? "edited comment" : isA ? "a comment" : "b comment", actual.comment);
                Assert.AreEqual(isA && propertyName == nameof(PlaylistDetailRow.memo) ? "edited memo" : isA ? "a memo" : "b memo", actual.memo);
                Assert.IsTrue(JToken.DeepEquals((isA ? expectedA : expectedB).ToJsonObject(), actual.ToJsonObject()),
                    "固定入力の未編集属性と識別子を保持します。");
            }
            void AssertRow(PlaylistDetailRow row, bool isA)
            {
                AssertEntry(row.Entry, isA);
                Assert.AreEqual(isA && propertyName == nameof(PlaylistDetailRow.Level) ? expectedLevel?.ToString() ?? string.Empty : isA ? "2" : "3", row.Level);
                Assert.AreEqual(row.Entry.Url, row.Url);
                Assert.AreEqual(row.Entry.Url_diff, row.Url_diff);
                Assert.AreEqual(row.Entry.comment, row.comment);
                Assert.AreEqual(row.Entry.memo, row.memo);
                Assert.AreEqual(row.Entry.level, row.EntryLevelSortKey);
                Assert.AreEqual(row.Entry.level, row.Chart.Level);
                Assert.AreEqual(row.Level, row.Chart.LevelText);
            }
            AssertEntry(entryA, isA: true);
            AssertEntry(entryB, isA: false);
            AssertRow(editedRow, isA: true);
            Assert.AreEqual(2, workspace.DetailViewState.Source.Rows.Count);
            CollectionAssert.AreEquivalent(new[] { new string('a', 32), new string('b', 32) },
                workspace.DetailViewState.Source.Rows.Select(source => source.Entry.md5).ToArray());
            foreach (PlaylistDetailSourceRow source in workspace.DetailViewState.Source.Rows)
            {
                AssertRow(source.CreateViewRow(), source.Entry.md5 == entryA.md5);
            }
            Assert.AreEqual("a memo", sourceA.memo, "旧不変入力を確定表示へ書き換えません。");
            Assert.AreEqual(2d, sourceA.EntryValue.Level);
            AssertRow(sourceB.CreateViewRow(), isA: false);
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
            {
                BMSTableEntry[] stored = [.. db.Table<BMSTableEntry>().Where(entry => entry.playlist_id == table.playlist_id)];
                Assert.AreEqual(2, stored.Length);
                CollectionAssert.AreEquivalent(new[] { new string('a', 32), new string('b', 32) }, stored.Select(entry => entry.md5).ToArray());
                foreach (BMSTableEntry entry in stored) { AssertEntry(entry, entry.md5 == entryA.md5); }
            }
            reloaded = new TestBmsPlaylist(new BmsPlaylistLibraryBindings(library), songDbPath, () => CustomFolderOutputSettingsSnapshot.CreateCurrent(testSettings), playlistUrlCompletionOptionsProvider: () => PlaylistUrlCompletionOptionsSnapshot.CreateCurrent(testSettings), beatorajaBmtOptionsProvider: () => BeatorajaBmtOptionsSnapshot.CreateCurrent(testSettings), uiScheduler: new TestUiScheduler(() => null));
            // 保存読戻しの保証に不要な起動時の出力・全表同期を通さず、実repositoryと新playlistのhydration ownerで読む。
            // 期待値はreaderへ渡さず、同期読込の終端後に新しいentry・表示rowを照合する。
            reloaded.BMSTables = new ObservableCollection<BMSTable>(new PlaylistPersistenceRepository(databaseScope, songDbPath).LoadPlaylistHeaders());
            BMSTable freshTable = reloaded.BMSTables.Single(item => item.playlist_id == table.playlist_id);
            Assert.AreNotSame(table, freshTable);
            Assert.IsFalse(freshTable.ArePlaylistEntriesLoaded);
            reloaded.EnsurePlaylistEntriesLoaded(freshTable, "detail_attribute_readback");
            Assert.IsTrue(freshTable.ArePlaylistEntriesLoaded);
            Assert.AreEqual(2, freshTable.entries.Count);
            CollectionAssert.AreEquivalent(new[] { new string('a', 32), new string('b', 32) }, freshTable.entries.Select(entry => entry.md5).ToArray());
            foreach (BMSTableEntry entry in freshTable.entries)
            {
                AssertEntry(entry, entry.md5 == entryA.md5);
                AssertRow(new PlaylistDetailSourceRow(entry, resolvedChart: null).CreateViewRow(), entry.md5 == entryA.md5);
            }
        }
        finally
        {
            if (workspace != null)
            {
                workspace.CancelDetailBuilds();
                await workspace.WaitForDetailBuildIdleAsync();
            }
            reloaded?.RequestShutdown("detail-attribute-fixture");
            playlist?.RequestShutdown("detail-attribute-fixture");
            library?.RequestShutdown("detail-attribute-fixture");
            DeleteTempSongDbDirectory(songDbPath);
        }
    }

    /// <summary>
    /// 保存済みの現行項目へ無効URIを確定要求し、実Taskの終端後も編集行・source・正本・新DBが元URLと未編集属性を保ち、編集状態を解放することを確認します。
    /// </summary>
    /// <remarks>URI検査前の受付を実playlistへ通し、早期例外による見かけの非保存を除きます。正常保存とURL材料化は既存の実保存系列、取消時の解放はPlaylistViewPipelineTestsが分担します。</remarks>
    [TestMethod]
    [DataRow(nameof(PlaylistDetailRow.Url))]
    [DataRow(nameof(PlaylistDetailRow.Url_diff))]
    public async Task DetailEdit_InvalidUriPreservesSavedEntryAndReleasesEditing(string propertyName)
    {
        const int playlistId = 4102;
        const string originalUrl = "https://example.com/original-main";
        const string originalDiffUrl = "https://example.com/original-diff";
        string songDbPath = CreateEmptySongDbPath(databaseScope);
        TestBmsPlaylist? playlist = null;
        TestBmsLibrary? library = null;
        PlaylistWorkspaceViewModel? workspace = null;
        try
        {
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            BMSTable table = CreateTable(playlistId, "InvalidUri");
            table.is_external_sync = false;
            BMSTableEntry entry = CreateEntry(new string('c', 32), "Original");
            entry.level = 7;
            entry.Url = new Uri(originalUrl);
            entry.Url_diff = new Uri(originalDiffUrl);
            entry.comment = "original comment";
            entry.memo = "original memo";
            table.entries = [entry];
            workspace = CreateSavedDetailWorkspace(songDbPath, table, out playlist, out library);
            var source = new PlaylistDetailSourceRow(entry, resolvedChart: null);
            PlaylistDetailRow editedRow = source.CreateViewRow();
            workspace.DetailViewState.Source.Rows = [source];
            var context = new MainChartListCellEditContext(editedRow, propertyName,
                ChartOperationSourceScope.PlaylistOwned, MainViewOperationSection.Playlist);

            Assert.IsTrue(playlist.ContainsCurrentDetailEntry(entry));
            Assert.IsTrue(workspace.CanBeginDetailEdit(context));
            workspace.BeginDetailEdit(context);
            Assert.IsTrue(workspace.DetailViewState.Source.IsPlaylistCellEditing);
            await workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(context, "not a URI", commit: true));
            Assert.IsFalse(workspace.DetailViewState.Source.IsPlaylistCellEditing);

            void AssertEntry(BMSTableEntry actual)
            {
                Assert.AreEqual(playlistId, actual.playlist_id);
                Assert.AreEqual(new string('c', 32), actual.md5);
                Assert.AreEqual("Original", actual.title);
                Assert.AreEqual("TestArtist", actual.artist);
                Assert.AreEqual(string.Empty, actual.folder);
                Assert.AreEqual(7d, actual.level);
                Assert.AreEqual(new Uri(originalUrl), actual.Url);
                Assert.AreEqual(new Uri(originalDiffUrl), actual.Url_diff);
                Assert.AreEqual("original comment", actual.comment);
                Assert.AreEqual("original memo", actual.memo);
            }
            void AssertRow(PlaylistDetailRow actual)
            {
                AssertEntry(actual.Entry);
                Assert.AreEqual("7", actual.Level);
                Assert.AreEqual(new Uri(originalUrl), actual.Url);
                Assert.AreEqual(new Uri(originalDiffUrl), actual.Url_diff);
                Assert.AreEqual("original comment", actual.comment);
                Assert.AreEqual("original memo", actual.memo);
            }
            void AssertHeader(BMSTable actual)
            {
                Assert.AreEqual(playlistId, actual.playlist_id);
                Assert.AreEqual("InvalidUri", actual.name);
                Assert.AreEqual("I", actual.symbol);
                Assert.AreEqual("InvalidUri", actual.Output_dir);
                Assert.IsFalse(actual.is_external_sync);
            }

            AssertEntry(entry);
            AssertRow(editedRow);
            Assert.AreEqual(1, workspace.DetailViewState.Source.Rows.Count);
            Assert.AreSame(source, workspace.DetailViewState.Source.Rows.Single());
            Assert.AreEqual(new Uri(originalUrl), source.Url);
            AssertRow(source.CreateViewRow());
            Assert.AreEqual(1, playlist.BMSTables.Count);
            BMSTable currentTable = playlist.BMSTables.Single();
            AssertHeader(currentTable);
            Assert.AreEqual(1, currentTable.entries.Count);
            BMSTableEntry currentEntry = currentTable.entries.Single();
            Assert.AreSame(entry, currentEntry);
            AssertEntry(currentEntry);
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
            {
                // 操作後の正本を期待値に使わず、専用DBの全件数と保存入力を独立に照合します。
                BMSTable[] storedTables = [.. db.Table<BMSTable>()];
                BMSTableEntry[] storedEntries = [.. db.Table<BMSTableEntry>()];
                Assert.AreEqual(1, storedTables.Length);
                Assert.AreEqual(1, storedEntries.Length);
                AssertHeader(storedTables.Single());
                AssertEntry(storedEntries.Single());
            }
        }
        finally
        {
            if (workspace != null)
            {
                workspace.CancelDetailBuilds();
                await workspace.WaitForDetailBuildIdleAsync();
            }
            playlist?.RequestShutdown("invalid-uri-edit-fixture");
            library?.RequestShutdown("invalid-uri-edit-fixture");
            DeleteTempSongDbDirectory(songDbPath);
        }
    }

    /// <summary>memo編集中の正規URL補完を保存へ反映し、ローカルURL1/2の空欄解除と別属性保存後にも明示の新候補を適用できます。外部同期表はURLを材料化しません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DetailDraft_NormalUrlCompletionThenMemoCommitUsesLatestInput(bool external)
    {
        string path = CreateEmptySongDbPath(databaseScope);
        PlaylistPersistenceRepository.EnsureSchema(databaseScope, path);
        PlaylistWorkspaceViewModel? workspace = null;
        TestBmsPlaylist? playlist = null;
        TestBmsLibrary? library = null;
        try
        {
            testSettings.OperationModeLR2DB = false;
            testSettings.EnablePlaylistUrlCompletion = true;
            testSettings.EnableStellaFullPlaylistUrlCompletion = false;
            testSettings.OverwritePlaylistUrlsWithCompletion = false;
            testSettings.PlaylistMd5UrlMappingTsvUri = "https://example.com/playlist-draft.tsv";
            string candidateMain = "https://example.com/completed";
            string candidateDiff = "https://example.com/completed-diff";
            library = new TestBmsLibrary(databaseScope, path, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null), settings: testSettings);
            playlist = new TestBmsPlaylist(databaseScope, path, null, null, null, () => PlaylistUrlCompletionOptionsSnapshot.CreateCurrent(testSettings), () => BeatorajaBmtOptionsSnapshot.CreateCurrent(testSettings), () => CustomFolderOutputSettingsSnapshot.CreateCurrent(testSettings), null, (_, _) => Task.FromResult($"md5\turl_diff\turl\r\naaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\t{candidateDiff}\t{candidateMain}"), (_, _) => Task.FromResult("[]"), uiScheduler: new TestUiScheduler(() => null));
            BMSTable table = CreateTable(6201, "draft completion"); table.is_external_sync = external;
            table.entries = [CreateEntry(new string('a', 32), "draft entry")];
            playlist.BMSTables = new ObservableCollection<BMSTable>([table]);
            playlist.CommitBMSTableWithEntriesToDB(table);
            TestBmsPlaylist store = playlist; TestBmsLibrary catalog = library;
            workspace = SharedPlaylistWorkspaceFixture.CreateDetailWorkspace(out _, playlistStoreProvider: () => store,
                playlistLibraryProvider: () => catalog);
            workspace.SetDetailDataSource(new PlaylistDetailDataSource(catalog, store, new MainChartRowProjectionOwner()));
            workspace.RequestDetailSelection(table);
            await workspace.RequestDetailRefreshTask(MainViewUpdateMode.PlaylistFilterSelected,
                MainViewUpdateMode.PlaylistFilterSelected, MainViewUpdateMode.PlaylistFilterSelected, false, default);
            var rows = (PlaylistDetailVirtualView)workspace.DetailViewState.View.Rows;
            var oldRow = (PlaylistDetailRow)rows[0];
            int reloads = 0;
            workspace.PlaylistDetailReloadRefreshRequested += (_, _) => reloads++;
            var work = new List<string>();
            workspace.DetailWorkObserver = work.Add;
            var context = new MainChartListCellEditContext(oldRow, nameof(PlaylistDetailRow.memo),
                ChartOperationSourceScope.PlaylistOwned, MainViewOperationSection.Playlist);
            workspace.BeginDetailEdit(context);
            oldRow.memo = "memo draft";
            await ScheduleUrlCompletionRefreshAsync(store, "draft_overlap");
            Assert.AreSame(oldRow, rows[0]);
            Assert.AreEqual("memo draft", oldRow.memo);
            Assert.AreEqual(new Uri("https://example.com/completed"), oldRow.Url);
            Assert.AreNotEqual("memo draft", oldRow.Entry.memo);
            await workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(context, "memo draft", commit: true));
            Assert.AreSame(oldRow, rows[0]);
            Assert.AreEqual("memo draft", oldRow.memo);
            Assert.AreEqual(new Uri("https://example.com/completed"), oldRow.Url);
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), path).OpenSongDbReadOnly())
            {
                Assert.AreEqual("memo draft", db.ExecuteScalar<string>("SELECT memo FROM playlist_entry;"));
                string? savedUrl = db.ExecuteScalar<string?>("SELECT url FROM playlist_entry;");
                if (external) { Assert.IsTrue(string.IsNullOrEmpty(savedUrl)); }
                else { Assert.AreEqual("https://example.com/completed", savedUrl); }
            }
            Uri expectedMain = new("https://example.com/completed");
            if (!external)
            {
                // 同じ表示sourceを維持し、通常の編集で別属性を保存します。fixtureの再構築で局所更新の保証を弱めません。
                async Task SaveCurrentMemoAsync(string value)
                {
                    var memoContext = new MainChartListCellEditContext(oldRow, nameof(PlaylistDetailRow.memo),
                        ChartOperationSourceScope.PlaylistOwned, MainViewOperationSection.Playlist);
                    workspace.BeginDetailEdit(memoContext);
                    await workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(memoContext, value, commit: true));
                }
                foreach (string property in new[] { nameof(PlaylistDetailRow.Url), nameof(PlaylistDetailRow.Url_diff) })
                {
                    var urlContext = new MainChartListCellEditContext(oldRow, property,
                        ChartOperationSourceScope.PlaylistOwned, MainViewOperationSection.Playlist);
                    workspace.BeginDetailEdit(urlContext);
                    await workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(urlContext, string.Empty, commit: true));
                    Assert.IsNull(property == nameof(PlaylistDetailRow.Url) ? oldRow.Url : oldRow.Url_diff);
                    await SaveCurrentMemoAsync("memo after clear " + property);
                    Assert.IsNull(property == nameof(PlaylistDetailRow.Url) ? oldRow.Url : oldRow.Url_diff);
                    using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), path).OpenSongDbReadOnly())
                    {
                        string? saved = db.ExecuteScalar<string?>(property == nameof(PlaylistDetailRow.Url)
                            ? "SELECT url FROM playlist_entry;" : "SELECT url_diff FROM playlist_entry;");
                        Assert.IsTrue(string.IsNullOrEmpty(saved));
                    }
                    candidateMain = "https://example.com/reapplied-main-" + property;
                    candidateDiff = "https://example.com/reapplied-diff-" + property;
                    testSettings.PlaylistMd5UrlMappingTsvUri = "https://example.com/reapply-" + property + ".tsv";
                    await ScheduleUrlCompletionRefreshAsync(store, "explicit_after_clear");
                    Uri expected = new(property == nameof(PlaylistDetailRow.Url) ? candidateMain : candidateDiff);
                    Assert.AreEqual(expected, property == nameof(PlaylistDetailRow.Url) ? oldRow.Url : oldRow.Url_diff);
                    Assert.AreEqual(expected, property == nameof(PlaylistDetailRow.Url) ? oldRow.Entry.EffectiveUrl : oldRow.Entry.EffectiveUrlDiff);
                    await SaveCurrentMemoAsync("memo draft");
                    using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), path).OpenSongDbReadOnly())
                    {
                        string? saved = db.ExecuteScalar<string?>(property == nameof(PlaylistDetailRow.Url)
                            ? "SELECT url FROM playlist_entry;" : "SELECT url_diff FROM playlist_entry;");
                        Assert.AreEqual(expected.AbsoluteUri, saved);
                    }
                    if (property == nameof(PlaylistDetailRow.Url)) { expectedMain = expected; }
                }
            }
            testSettings.EnablePlaylistUrlCompletion = false;
            await ScheduleUrlCompletionRefreshAsync(store, "draft_overlap_disable");
            Assert.AreEqual("memo draft", oldRow.memo);
            Assert.AreEqual(external ? null : expectedMain, oldRow.Url);
            Assert.AreEqual(0, reloads);
            Assert.AreEqual(0, work.Count(kind => kind == "playlist_dependency_index_entry"));
            Assert.AreEqual(0, work.Count(kind => kind == "playlist_order_buffer"));
        }
        finally
        {
            if (workspace != null) { workspace.CancelDetailBuilds(); await workspace.WaitForDetailBuildIdleAsync(); workspace.Dispose(); }
            playlist?.RequestShutdown("draft_url_fixture"); library?.RequestShutdown("draft_url_fixture");
            DeleteTempSongDbDirectory(path);
        }
    }

    /// <summary>
    /// 条件：プロパティの編集セッションを作成した後に、利用者操作でないURL補完の反映が項目版を進める。
    /// 期待結果：名前だけの保存が競合とならず成功し、DBの名前が更新され、補完した実行時のURLは保存で失われず、DBへ保存もされない。
    /// 検出する誤り：補完の反映による項目版の進行を編集の競合とみなして例外にする誤り、保存で補完値を失う誤り、実行時の補完をDBへ書く誤り。
    /// </summary>
    /// <remarks>所属・解決キーの変更を引き続き拒否する保証は、PlaylistWorkspaceActionWorkflowTests の古い編集セッションの拒否ケースの entries / reference が担います。</remarks>
    [TestMethod]
    public async Task PropertySave_AfterUrlCompletionCommitSucceedsAndKeepsRuntimeUrls()
    {
        string path = CreateEmptySongDbPath(databaseScope);
        PlaylistPersistenceRepository.EnsureSchema(databaseScope, path);
        TestBmsPlaylist? playlist = null;
        TestBmsLibrary? library = null;
        PlaylistWorkspaceViewModel? workspace = null;
        try
        {
            testSettings.OperationModeLR2DB = false;
            testSettings.EnablePlaylistUrlCompletion = true;
            testSettings.EnableStellaFullPlaylistUrlCompletion = false;
            testSettings.OverwritePlaylistUrlsWithCompletion = false;
            testSettings.PlaylistMd5UrlMappingTsvUri = "https://example.com/property-save.tsv";
            const string completedMain = "https://example.com/property-completed";
            const string completedDiff = "https://example.com/property-completed-diff";
            playlist = new TestBmsPlaylist(databaseScope, path, null, null, null, () => PlaylistUrlCompletionOptionsSnapshot.CreateCurrent(testSettings), () => BeatorajaBmtOptionsSnapshot.CreateCurrent(testSettings), () => CustomFolderOutputSettingsSnapshot.CreateCurrent(testSettings), null, (_, _) => Task.FromResult($"md5\turl_diff\turl\r\naaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\t{completedDiff}\t{completedMain}"), (_, _) => Task.FromResult("[]"), uiScheduler: new TestUiScheduler(() => null));
            BMSTable table = CreateTable(6301, "property completion");
            table.entries = [CreateEntry(new string('a', 32), "property entry")];
            playlist.BMSTables = new ObservableCollection<BMSTable>([table]);
            playlist.CommitBMSTableWithEntriesToDB(table);
            library = new TestBmsLibrary(databaseScope, path, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null), settings: testSettings);
            TestBmsPlaylist store = playlist; TestBmsLibrary catalog = library;
            var service = new PlaylistPropertySaveService(() => store, () => null!, () => new CustomFolderOutputSettingsSnapshot());
            // 保存後の公開先（概要・候補の更新）を実workspaceへ接続し、保存の全終端を通します。
            workspace = SharedPlaylistWorkspaceFixture.CreateDetailWorkspace(out _, playlistStoreProvider: () => store,
                playlistLibraryProvider: () => catalog, propertySaveService: service);
            using PlaylistPropertyEditSession session = await service.CreateEditSessionAsync(table)
                ?? throw new AssertFailedException("Playlist edit session was not created.");
            int entriesRevisionBefore = table.PlaylistEntriesRevision;
            int lookupRevisionBefore = table.EntryLookupRevision;

            await ScheduleUrlCompletionRefreshAsync(store, "property_save_overlap");

            Assert.AreNotEqual(entriesRevisionBefore, table.PlaylistEntriesRevision, "実際の補完反映が項目版を進めること。");
            Assert.AreEqual(lookupRevisionBefore, table.EntryLookupRevision, "補完は所属と解決キーの版を進めない。");
            Assert.AreEqual(new Uri(completedMain), table.entries[0].EffectiveUrl);
            session.Values.Name = "renamed after completion";
            (PlaylistPropertySaveCommit? commit, PlaylistPropertyValidationError? validationError) = await service.TrySaveAsync(session, session.Values);

            Assert.IsNotNull(commit);
            Assert.IsNull(validationError);
            Assert.IsNull(commit.Exception);
            Assert.AreEqual("renamed after completion", table.name);
            Assert.AreEqual(new Uri(completedMain), table.entries[0].EffectiveUrl, "補完した実行時のURLを保存で失わない。");
            Assert.AreEqual(new Uri(completedDiff), table.entries[0].EffectiveUrlDiff);
            using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), path).OpenSongDbReadOnly();
            Assert.AreEqual("renamed after completion", db.ExecuteScalar<string>("SELECT name FROM playlist WHERE playlist_id = 6301;"));
            Assert.IsTrue(string.IsNullOrEmpty(db.ExecuteScalar<string?>("SELECT url FROM playlist_entry;")), "実行時の補完はDBへ保存しない。");
        }
        finally
        {
            if (workspace != null) { workspace.CancelDetailBuilds(); await workspace.WaitForDetailBuildIdleAsync(); workspace.Dispose(); }
            playlist?.RequestShutdown("property_save_completion_fixture"); library?.RequestShutdown("property_save_completion_fixture");
            DeleteTempSongDbDirectory(path);
        }
    }

    private ApplicationPathSnapshot CreateCompletionProfile() =>
        ApplicationPathSnapshot.FromExecutablePath(CaseWorkspace.GetPath("completion-profile/BeMusicSeeker.exe"));

    private static string GetOnlyCompletionCacheFile(ApplicationPathSnapshot profile, string kindDirectory) =>
        Directory.GetFiles(Path.Combine(profile.ExternalCacheDirectoryPath, kindDirectory)).Single();

    private TestBmsPlaylist CreateCompletionPlaylist(string databasePath, ApplicationPathSnapshot profile,
        Func<PlaylistUrlCompletionOptionsSnapshot> getOptions,
        Func<Uri, CancellationToken, Task<string>>? tsvFetcher = null,
        Func<Uri, CancellationToken, Task<string>>? stellaFetcher = null)
    {
        return new TestBmsPlaylist(databaseScope, databasePath, null, null, null, getOptions,
            () => new BeatorajaBmtOptionsSnapshot(), () => new CustomFolderOutputSettingsSnapshot(),
            playlistUrlCompletionTsvContentFetcher: tsvFetcher,
            playlistUrlCompletionStellaContentFetcher: stellaFetcher,
            uiScheduler: new TestUiScheduler(() => null),
            externalDataCache: new ExternalDataCache(profile.ExternalCacheDirectoryPath));
    }

    private static (BMSTableEntry Tsv, BMSTableEntry Stella) SetCompletionEntries(TestBmsPlaylist playlist)
    {
        BMSTable table = CreateTable(5003, "CompletionSourceTable");
        BMSTableEntry tsv = CreateEntry("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "TsvSong");
        BMSTableEntry stella = CreateEntry("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "StellaSong");
        table.entries = [tsv, stella];
        playlist.BMSTables = new ObservableCollection<BMSTable>([table]);
        return (tsv, stella);
    }

    private static async Task ScheduleUrlCompletionRefreshAsync(BMSPlaylist playlist, string reason)
    {
        Task scheduledWork = Task.CompletedTask;
        bool schedulerCalled = false;
        playlist.StartupBackgroundTaskScheduler = (operation, requestReason, dependency, work) =>
        {
            scheduledWork = work();
            schedulerCalled = true;
            return true;
        };

        playlist.SchedulePlaylistUrlCompletionRefresh(reason);

        Assert.IsTrue(schedulerCalled);
        await scheduledWork;
    }

    private static BMSTableEntry CreateEntry(string md5, string title)
    {
        ChartFile file = ChartTestValues.Empty();
        file = file with { Md5 = md5, Path = title + ".bms", Title = title, RawTitle = title, Artist = "TestArtist", RawArtist = "TestArtist", Genre = "TestGenre", Mode = 7 };
        return new BMSTableEntry(file)
        {
            folder = string.Empty
        };
    }

    private static TestablePlaylistEntry CreateShaOnlyEntry(string sha256, string title, string memo)
    {
        var entry = new TestablePlaylistEntry
        {
            folder = string.Empty,
            memo = memo
        };
        entry.SetSha256(sha256);
        entry.SetTitle(title);
        return entry;
    }

    private static BMSTable CreateTable(int playlistId, string name)
    {
        return new BMSTable
        {
            playlist_id = playlistId,
            name = name,
            symbol = name.Substring(0, 1),
            Output_dir = name
        };
    }

    /// <summary>実編集 writer の待機中に live entry・日時・版・別表示行へ draft が漏れず、解放後だけ確定値が届くことを確認します。</summary>
    [TestMethod]
    public async Task DetailEdit_WaitingWriterKeepsDraftOutsideLiveEntry()
    {
        string songDbPath = CreateEmptySongDbPath(databaseScope);
        TestBmsPlaylist? playlist = null;
        TestBmsLibrary? library = null;
        PlaylistWorkspaceViewModel? workspace = null;
        Task? reader = null;
        Task? edit = null;
        var readerHeld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var editFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songDbPath);
            BMSTable table = CreateTable(4199, "DraftIsolation");
            BMSTableEntry entry = CreateEntry(new string('d', 32), "draft");
            entry.memo = "before";
            table.entries = [entry];
            workspace = CreateSavedDetailWorkspace(songDbPath, table, out playlist, out library);
            var source = new PlaylistDetailSourceRow(entry, resolvedChart: null);
            PlaylistDetailRow row = source.CreateViewRow();
            workspace.DetailViewState.Source.Rows = [source];
            var context = new MainChartListCellEditContext(row, nameof(PlaylistDetailRow.memo),
                ChartOperationSourceScope.PlaylistOwned, MainViewOperationSection.Playlist);
            DateTime date = table.last_update;
            int revision = table.PlaylistEntriesRevision;
            reader = Task.Run(() =>
            {
                using (table.ReaderWriterLock.GetReaderGuard())
                {
                    readerHeld.TrySetResult();
                    SpinWait.SpinUntil(() => table.ReaderWriterLock.WaitingWriteCount > 0 || editFinished.Task.IsCompleted);
                    Assert.IsTrue(table.ReaderWriterLock.WaitingWriteCount > 0);
                    Assert.AreEqual("before", entry.memo);
                    Assert.AreEqual(date, table.last_update);
                    Assert.AreEqual(revision, table.PlaylistEntriesRevision);
                    Assert.AreEqual("before", source.CreateViewRow().memo);
                }
            });
            await readerHeld.Task;
            workspace.BeginDetailEdit(context);
            edit = workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(context, "saved", commit: true));
            _ = edit.ContinueWith(_ => editFinished.TrySetResult(), TaskScheduler.Default);
            await Task.WhenAll(reader, edit);
            Assert.AreEqual("saved", entry.memo);
            Assert.AreEqual("saved", row.memo);
        }
        finally
        {
            editFinished.TrySetResult();
            try { if (reader != null) { await reader; } }
            finally
            {
                try { if (edit != null) { await edit; } }
                finally
                {
                    workspace?.Dispose();
                    playlist?.RequestShutdown("draft-isolation");
                    library?.RequestShutdown("draft-isolation");
                    DeleteTempSongDbDirectory(songDbPath);
                }
            }
        }
    }

    /// <summary>既存の保存fixtureを組み立て、実Task合流後に解放するplaylistとlibraryの所有者を返す。</summary>
    private PlaylistWorkspaceViewModel CreateSavedDetailWorkspace(string songDbPath, BMSTable table,
        out TestBmsPlaylist playlist, out TestBmsLibrary library)
    {
        testSettings.OperationModeLR2DB = false;
        library = new TestBmsLibrary(databaseScope, songDbPath, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null), () => BmsLibraryOptionsSnapshot.CreateCurrent(testSettings));
        playlist = new TestBmsPlaylist(new BmsPlaylistLibraryBindings(library), songDbPath, () => CustomFolderOutputSettingsSnapshot.CreateCurrent(testSettings), playlistUrlCompletionOptionsProvider: () => PlaylistUrlCompletionOptionsSnapshot.CreateCurrent(testSettings), beatorajaBmtOptionsProvider: () => BeatorajaBmtOptionsSnapshot.CreateCurrent(testSettings), uiScheduler: new TestUiScheduler(() => null));
        playlist.BMSTables = new ObservableCollection<BMSTable>([table]);
        playlist.CommitBMSTableWithEntriesToDB(table);
        TestBmsPlaylist acceptedPlaylist = playlist;
        TestBmsLibrary acceptedLibrary = library;
        PlaylistWorkspaceViewModel workspace = SharedPlaylistWorkspaceFixture.CreateDetailWorkspace(out _,
            playlistStoreProvider: () => acceptedPlaylist, playlistLibraryProvider: () => acceptedLibrary);
        workspace.SetDetailDataSource(new PlaylistDetailDataSource(acceptedLibrary, acceptedPlaylist, new MainChartRowProjectionOwner()));
        return workspace;
    }

    private static async Task SaveDetailMemoAsync(PlaylistWorkspaceViewModel workspace,
        BMSTableEntry entry, string memo, ChartFile? chart = null)
    {
        var source = new PlaylistDetailSourceRow(entry, chart);
        PlaylistDetailRow row = source.CreateViewRow();
        workspace.DetailViewState.Source.Rows = [source];
        var context = new MainChartListCellEditContext(row, nameof(PlaylistDetailRow.memo),
            ChartOperationSourceScope.PlaylistOwned, MainViewOperationSection.Playlist);
        workspace.BeginDetailEdit(context);
        await workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(context, memo, commit: true));
        Assert.AreEqual(memo, entry.memo);
    }

    /// <summary>呼出し元と同じDB所有者でテスト対象と保存入力を準備します。</summary>
    /// <param name="databaseScope">呼出し元と接続・書込み排他を共有するfixtureのDB所有者。</param>
    private string CreateEmptySongDbPath(ApplicationDatabaseScope databaseScope)
    {
        string tempDirectory = Path.Combine(CaseWorkspace.RootDirectory, "PlaylistUrlCompletionTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        string tempDbPath = Path.Combine(tempDirectory, "song.db");
        using (LR2SongDBExtended _ = databaseScope.OpenSongWrite(tempDbPath))
        {
        }
        return tempDbPath;
    }

    private static void DeleteTempSongDbDirectory(string songDbPath)
    {
        if (string.IsNullOrWhiteSpace(songDbPath))
        {
            return;
        }
        string directoryPath = Path.GetDirectoryName(songDbPath)!;
        if (!string.IsNullOrWhiteSpace(directoryPath) && Directory.Exists(directoryPath))
        {
            Directory.Delete(directoryPath, recursive: true);
        }
    }


    private sealed class TestablePlaylistEntry : BMSTableEntry
    {
        public void SetOrgMd5Raw(string value)
        {
            org_md5 = value;
        }

        public void SetSha256(string value)
        {
            sha256 = value;
        }


        public void SetTitle(string value)
        {
            title = value;
        }
    }

}
