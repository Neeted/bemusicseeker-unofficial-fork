using System.Collections.Immutable;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using Newtonsoft.Json.Linq;
using Ribbit.Net;
using SQLite;
using static BeMusicSeeker.TestSupport.Components.BmsPlaylistTestSupport;
using static BeMusicSeeker.TestSupport.Components.PlaylistRecommendedTableTestSupport;
using static BeMusicSeeker.TestSupport.Components.PlaylistTestFixture;

namespace BeMusicSeeker.Tests;


/// <summary>内蔵難度表・推薦表の生成と、選択スコアの読取り・保存・通知接続を検証する。</summary>
/// <remarks>数学の独立期待値はWalkureRecommendationMathTestsが担う。ここではURI方針と実DB・共通登録・再読込みを通し、生成結果の所属や保存・取消時の状態を観測する。</remarks>
[TestClass]
public sealed class PlaylistRecommendedTableOwnerTests
{
    // MSTestが各ケースの実行前に必ず注入します。
    public TestContext TestContext { get; set; } = null!;

    private TestWorkspace? ownedCaseWorkspace;

    /// <summary>返却されたfixtureの終端まで、ケースが専有媒体の親領域を保持します。</summary>
    private TestWorkspace CaseWorkspace => ownedCaseWorkspace ?? throw new InvalidOperationException("ケースの媒体は初期化後に使用します。");

    /// <summary>ケース専有領域を開始し、既存の相対pathの存在条件を維持します。</summary>
    [TestInitialize]
    public void InitializeCaseWorkspace() => ownedCaseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

    /// <summary>ケース本文のfinallyとfixtureの終端後に外側の媒体を回収します。</summary>
    [TestCleanup]
    public void CleanupCaseWorkspace() => ownedCaseWorkspace?.Dispose();

    private readonly ApplicationDatabaseScope databaseScope = new();

    /// <summary>通信不能でも4推定・3推薦を生成し、共通登録と別主体のSQLite再読込みで名称・所属・非空行・レベルを保持する。推定の再同期では手動名・出力設定を保持し、通信依存・採番後の所属欠落・保存経路の漏れを検出する。</summary>
    [TestMethod]
    public async Task LocalTables_CompleteWithUnavailableNetworkWithoutSendingRequests()
    {
        string directory = NewDirectory();
        using var handler = new UnavailableNetworkHandler();
        using var client = new HttpClient(handler);
        TestBmsPlaylist? writer = null, reader = null;
        try
        {
            string songPath = CreateTempSongDbPath(databaseScope, directory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songPath);
            int scoreReads = 0;
            writer = new TestBmsPlaylist(databaseScope, songPath, null, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(), () => new BeatorajaBmtOptionsSnapshot(), () => new CustomFolderOutputSettingsSnapshot { OperationModeLR2DB = false }, recommendationScoreReader: _ =>
                {
                    scoreReads++;
                    return Task.FromResult(ReadWalkureInput("standard"));
                }, uiScheduler: new TestUiScheduler(() => null));
            var external = new PlaylistExternalSyncOwner(new AppHttpClient(client, TimeProvider.System), CreateOwner(_ =>
            {
                scoreReads++;
                return Task.FromResult(ReadWalkureInput("standard"));
            }), (_, _) => { }, () => false, _ => { });
            List<BMSTable> generated = [];
            // スコア不要の4推定と、同じ原スコアを使う3推薦方針の登録・復元接続を一巡する。
            string[] queries = ["table.estimation?type=easy", "table.estimation?type=normal", "table.estimation?type=hard",
                "table.estimation?type=fc", "table.recommended", "table.recommended?base=failed", "table.recommended?failed=noplay"];
            for (int index = 0; index < queries.Length; index++)
            {
                BMSTable table = await external.LoadExternalTableAsync(new Uri("bmseeker:" + queries[index]));
                Assert.IsTrue(table.entries.Count > 0);
                Assert.IsTrue(table.entries.All(entry => ReferenceEquals(table, entry.parent)));
                Assert.IsTrue(table.ArePlaylistEntriesLoaded);
                if (index < 4)
                {
                    Assert.AreEqual(0, scoreReads);
                }
                generated.Add(table);
            }
            await writer.ExternalSyncOwner.RegistrateExternalTablesAsync(generated, false, "local-table-registration-test");
            Assert.AreEqual(7, writer.BMSTables.Count);
            Assert.IsTrue(generated.All(table => table.playlist_id > 0 && table.entries.All(entry => entry.playlist_id == table.playlist_id)));
            reader = new TestBmsPlaylist(databaseScope, songPath, null, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(), () => new BeatorajaBmtOptionsSnapshot(), () => new CustomFolderOutputSettingsSnapshot { OperationModeLR2DB = false }, settings: TestSettingsFactory.CreateIsolatedSettings(), uiScheduler: new TestUiScheduler(() => null));
            await reader.ReloadTablesAsync(exportBeatorajaBmt: false);
            foreach (BMSTable original in generated)
            {
                BMSTable hydrated = reader.BMSTables.Single(table => table.playlist_id == original.playlist_id);
                reader.EnsurePlaylistEntriesLoaded(hydrated, "local-table-registration-test");
                AssertRegisteredContent(original, hydrated);
            }
            Assert.AreEqual(3, scoreReads);
            Assert.AreEqual(0, handler.Requests);

            BMSTable estimation = writer.BMSTables.Single(table => table.Page_url == new Uri("bmseeker:table.estimation?type=easy"));
            estimation.name = "手動の推定名";
            estimation.symbol = "USER";
            estimation.custom_folder_output_base_name = "UserBase";
            estimation.is_bmt_output = false;
            int? id = estimation.playlist_id;
            writer.CommitBMSTableWithEntriesToDB(estimation);
            PlaylistExternalSyncOwner.PlaylistReloadTargetResult refreshed = (await writer.ExternalSyncOwner.ReloadPlaylistTargetsAsync([estimation])).Single();
            Assert.IsTrue(refreshed.Succeeded);
            BMSTable applied = writer.BMSTables.Single(table => table.playlist_id == id);
            Assert.AreEqual("手動の推定名", applied.name);
            Assert.AreEqual("USER", applied.symbol);
            Assert.AreEqual("UserBase", applied.custom_folder_output_base_name);
            Assert.IsFalse(applied.is_bmt_output);
            Assert.IsTrue(applied.entries.All(entry => ReferenceEquals(applied, entry.parent) && entry.playlist_id == id));
            await reader.ReloadTablesAsync(exportBeatorajaBmt: false);
            BMSTable saved = reader.BMSTables.Single(table => table.playlist_id == id);
            reader.EnsurePlaylistEntriesLoaded(saved, "local-estimation-resync-test");
            AssertRegisteredContent(applied, saved);
            Assert.AreEqual("UserBase", saved.custom_folder_output_base_name);
            Assert.IsFalse(saved.is_bmt_output);
            Assert.AreEqual(3, scoreReads);
        }
        finally
        {
            reader?.RequestShutdown("local-tables-test-complete");
            writer?.RequestShutdown("local-tables-test-complete");
            Directory.Delete(directory, true);
        }
    }

    private static void AssertRegisteredContent(BMSTable original, BMSTable hydrated)
    {
        Assert.AreEqual(original.name, hydrated.name);
        Assert.AreEqual(original.org_name, hydrated.org_name);
        Assert.AreEqual(original.symbol, hydrated.symbol);
        Assert.IsTrue(hydrated.ArePlaylistEntriesLoaded);
        Assert.IsTrue(hydrated.entries.Count > 0);
        Assert.IsTrue(hydrated.entries.All(entry => ReferenceEquals(hydrated, entry.parent) && entry.playlist_id == hydrated.playlist_id));
        CollectionAssert.AreEquivalent(original.entries.Select(entry => (entry.md5, entry.title, entry.folder, entry.level)).ToArray(),
            hydrated.entries.Select(entry => (entry.md5, entry.title, entry.folder, entry.level)).ToArray());
        CollectionAssert.AreEquivalent(original.folder_list.ToArray(), hydrated.folder_list.ToArray());
    }

    private sealed class UnavailableNetworkHandler : HttpMessageHandler
    {
        internal int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromException<HttpResponseMessage>(new HttpRequestException("network is unavailable"));
        }
    }

    /// <summary>4推定方針はスコアなしでモデル保存★を使い、通常譜面すべてと両分類・未定義nullを生成して手動名を保持する。段位の混入・再換算・スコア要求を検出する。</summary>
    [TestMethod]
    // モデル保存値を再換算しない。FCだけ正常な未定義nullも確認する。
    [DataRow("easy", .73)]
    [DataRow("normal", 2.56)]
    [DataRow("hard", 4.34)]
    [DataRow("fc", 23.40)]
    public async Task LoadWalkureTable_EstimationUsesStoredStarsWithoutScores(string type, double expected)
    {
        int reads = 0;
        PlaylistRecommendedTableOwner owner = CreateOwner(_ => { reads++; throw new InvalidOperationException(); });
        BMSTable table = await owner.LoadWalkureTableAsync(new Uri("bmseeker:table.estimation?type=" + type + "&name=ignored&unknown=x"));
        Assert.AreEqual(0, reads);
        Assert.AreEqual(expected, table.entries.Single(row => row.md5 == "621ad2a006a4d39a57749c5f8dcc11b6").level);
        Assert.AreEqual(WalkureRecommendationModel.Bundled.Entries.Where(row => !row.IsCourse)
            .Select(row => row.Md5).Distinct().Count(), table.entries.Select(row => row.md5).Distinct().Count());
        BMSTableEntry[] dual = table.entries.Where(row => row.md5 == "a4a9c721a726435eaf37b62b1768b4e1").ToArray();
        Assert.AreEqual(2, dual.Length);
        Assert.IsTrue(dual.Any(row => row.folder.StartsWith("INSANE", StringComparison.Ordinal)));
        Assert.IsTrue(dual.Any(row => row.folder.StartsWith("Overjoy", StringComparison.Ordinal)));
        Assert.IsTrue(table.entries.All(row => row.md5.Length == 32));
        Assert.IsTrue(table.entries.All(row => string.IsNullOrEmpty(row.artist) && string.IsNullOrEmpty(row.url)));
        if (type == "fc")
        {
            Assert.IsTrue(table.entries.Where(row => row.md5 == "ac29456828fbd27bb27bd99d52a666c4").All(row => row.level == null));
        }
        BMSTable renamed = await owner.LoadWalkureTableAsync(new Uri("bmseeker:table.estimation?type=" + type),
            new BMSTable { name = "手動の推定表名", org_name = "元の推定表名" });
        Assert.AreEqual("手動の推定表名", renamed.name);
        Assert.AreEqual(table.org_name, renamed.org_name);
        Assert.AreEqual(0, reads);
    }

    /// <summary>非bmseeker・未対応経路・未対応推定種類・排他的方針の同時指定はスコア読取り前に拒否する。不正要求での読取りと方針の暗黙置換を検出する。</summary>
    [TestMethod]
    // URI種別、経路、推定種類、同時指定できない方針の順に拒否条件を分ける。
    [DataRow("https://example.invalid/table.json")]
    [DataRow("bmseeker:table.unsupported")]
    [DataRow("bmseeker:table.estimation?type=unsupported")]
    [DataRow("bmseeker:table.recommended?base=failed&failed=noplay")]
    public async Task LoadWalkureTable_RejectsUnsupportedInputBeforeReading(string uri)
    {
        int reads = 0;
        PlaylistRecommendedTableOwner owner = CreateOwner(_ => { reads++; throw new InvalidOperationException(); });
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => owner.LoadWalkureTableAsync(new Uri(uri)));
        Assert.AreEqual(0, reads);
    }

    /// <summary>未設定・読取り失敗・正常だが観測なしの3状態では推薦生成を失敗させる。未設定だけは一括同期が型で判別できる専用型、他の2状態は `InvalidOperationException` そのもので失敗する。架空の実力や古いスコアへの置換と、未設定以外の失敗を専用型へ含める誤りを検出する。</summary>
    [TestMethod]
    // 正常な空DBも未設定・読取り障害とは別入力として失敗を確認する。
    [DataRow(ScoreTableLoadStatus.NotConfigured)]
    [DataRow(ScoreTableLoadStatus.Failed)]
    [DataRow(ScoreTableLoadStatus.Loaded)]
    public async Task LoadWalkureTable_MissingFailedOrEmptyScoresFail(object statusValue)
    {
        var status = (ScoreTableLoadStatus)statusValue;
        PlaylistRecommendedTableOwner owner = CreateOwner(_ => Task.FromResult(new WalkureScoreInput(status, ImmutableDictionary<string, WalkureLamp>.Empty)));
        InvalidOperationException failure = status == ScoreTableLoadStatus.NotConfigured
            ? await Assert.ThrowsAsync<InvalidOperationException>(() => owner.LoadWalkureTableAsync(new Uri("bmseeker:table.recommended")))
            : await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => owner.LoadWalkureTableAsync(new Uri("bmseeker:table.recommended")));
        Assert.AreEqual(status == ScoreTableLoadStatus.NotConfigured, failure is RecommendationScoreNotConfiguredException);
        if (status == ScoreTableLoadStatus.NotConfigured)
        {
            Assert.AreEqual(Resources.Error_RecommendationScoreNotConfigured, failure.Message);
        }
    }

    /// <summary>
    /// 同期ONの外部表・内蔵推定表・おすすめ表を実SQLiteに保存し、おすすめ表のスコア状態だけを切り替えて同期する。
    /// 対象を自動選択する一括同期でスコア未設定のおすすめ表だけを、既存のDB・行・参照・出力対象外のまま見送り、操作全体の集約失敗から除く。
    /// 見送った対象は失敗のまま専用型の例外を保持し、診断へ同じ例外を渡し、他の2表は成功して反映される。
    /// 名指しの再同期、読込み失敗、観測なしは集約失敗に含む。読取りは一操作で1回に限る。
    /// 検出する誤り: 未設定が全体失敗として再送出される、他の表の同期が妨げられる、名指しや未設定以外まで見送る、保持すべき表の変更・出力、追加の読取り。
    /// </summary>
    [TestMethod]
    [TestCategory("Playlist")]
    // 一括・未設定だけが見送り、名指し・読込み失敗・観測なしは全体の失敗に含める。
    [DataRow("notconfigured-batch")]
    [DataRow("notconfigured-named")]
    [DataRow("failed-batch")]
    [DataRow("empty-batch")]
    public async Task UpdateBmsTablesInternalAsync_ScoreNotConfiguredSkipsOnlyRecommendedInAutomaticBatch(string scenario)
    {
        string directory = NewDirectory();
        try
        {
            string songPath = CreateTempSongDbPath(databaseScope, directory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songPath);
            var repository = new PlaylistPersistenceRepository(databaseScope, songPath);
            var aggregate = new PlaylistAggregatePersistenceOwner(repository, new ReaderWriterLockSlimWrapper(), new TestUiScheduler(() => null));
            WalkureScoreInput input = ReadWalkureInput("standard");
            int reads = 0, updating = 0;
            PlaylistRecommendedTableOwner recommended = CreateOwner(_ => { Interlocked.Increment(ref reads); return Task.FromResult(input); });
            var warnings = new System.Collections.Concurrent.ConcurrentQueue<(Exception? Exception, string Message)>();
            var reOutputTables = new List<BMSTable>();
            var exportedTables = new List<BMSTable>();
            var external = new PlaylistExternalSyncOwner(AppHttpClient.Shared, recommended, (exception, message) => warnings.Enqueue((exception, message)), () => false, _ => { },
                playlistAggregatePersistenceOwner: aggregate, isActiveTable: aggregate.IsActive,
                enterPlaylistUpdating: () => updating++, exitPlaylistUpdating: () => updating--,
                exportBeatorajaBmts: (tables, _, _) => { exportedTables.AddRange(tables); return Task.CompletedTask; },
                reOutputCustomFoldersAfterReload: (tables, _, _) => reOutputTables.AddRange(tables));

            // ケース所有のローカルファイルを外部表の取得元にし、保存後にデータだけを変更して同期で新しい行が入るようにする。
            string header = Path.Combine(directory, "header.json"), data = Path.Combine(directory, "data.json");
            File.WriteAllText(header, "{\"name\":\"External\",\"symbol\":\"E\",\"data_url\":\"data.json\"}");
            File.WriteAllText(data, "[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"Before\",\"level\":\"1\"}]");
            BMSTable externalTable = await external.LoadExternalTableAsync(new Uri(header));
            BMSTable estimation = await external.LoadExternalTableAsync(new Uri("bmseeker:table.estimation?type=easy"));
            BMSTable recommendedTable = await external.LoadExternalTableAsync(new Uri("bmseeker:table.recommended"));
            BMSTable[] tables = [externalTable, estimation, recommendedTable];
            Assert.IsTrue(externalTable.EnableExternalSync());
            foreach (BMSTable table in tables) { table.is_bmt_output = false; Assert.IsTrue(table.is_external_sync); }
            aggregate.SetActiveCollection(null, new System.Collections.ObjectModel.ObservableCollection<BMSTable>(tables));
            aggregate.ReplaceTablesWithEntries(tables);
            int recommendedId = recommendedTable.playlist_id ?? throw new InvalidOperationException("おすすめ表のIDが採番されていません。");
            int externalId = externalTable.playlist_id ?? throw new InvalidOperationException("外部表のIDが採番されていません。");
            BMSTable beforeHeader = repository.LoadPlaylistHeaders().Single(table => table.playlist_id == recommendedId);
            string[] beforeRows = [.. repository.LoadPersistedPlaylistEntries(recommendedId, false).Select(entry => entry.md5 + "|" + entry.folder + "|" + entry.level).Order(StringComparer.Ordinal)];
            Assert.IsTrue(beforeRows.Length > 0);
            File.WriteAllText(data, "[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"Before\",\"level\":\"1\"},{\"md5\":\"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\",\"title\":\"Added\",\"level\":\"2\"}]");

            input = scenario switch
            {
                "failed-batch" => new WalkureScoreInput(ScoreTableLoadStatus.Failed, ImmutableDictionary<string, WalkureLamp>.Empty, "read failed"),
                "empty-batch" => new WalkureScoreInput(ScoreTableLoadStatus.Loaded, ImmutableDictionary<string, WalkureLamp>.Empty),
                _ => new WalkureScoreInput(ScoreTableLoadStatus.NotConfigured, ImmutableDictionary<string, WalkureLamp>.Empty)
            };
            reads = 0;
            bool skipExpected = scenario == "notconfigured-batch";
            PlaylistExternalSyncOwner.PlaylistReloadOperationResult result = scenario == "notconfigured-named"
                ? await external.ReloadPlaylistTargetsAsync(tables, cancellationToken: TestContext.CancellationToken)
                : await external.UpdateBMSTablesInternalAsync(reloadExtPlaylist: true, cancellationToken: TestContext.CancellationToken);

            Assert.AreEqual(1, reads);
            Assert.AreEqual(0, updating);
            Assert.AreEqual(3, result.Count);
            PlaylistExternalSyncOwner.PlaylistReloadTargetResult recommendedResult = result.Single(target => ReferenceEquals(target.SourceTable, recommendedTable));
            PlaylistExternalSyncOwner.PlaylistReloadTargetResult externalResult = result.Single(target => ReferenceEquals(target.SourceTable, externalTable));
            PlaylistExternalSyncOwner.PlaylistReloadTargetResult estimationResult = result.Single(target => ReferenceEquals(target.SourceTable, estimation));
            Assert.IsTrue(externalResult.Succeeded, externalResult.Exception?.ToString());
            Assert.IsTrue(estimationResult.Succeeded, estimationResult.Exception?.ToString());
            Assert.AreEqual(2, repository.LoadPersistedPlaylistEntries(externalId, true).Count);
            Assert.IsTrue(reOutputTables.Any(table => table.playlist_id == externalId));

            // おすすめ表は見送り・失敗のどちらでもDB・行・参照・出力対象を変えない。
            Assert.IsFalse(recommendedResult.Succeeded);
            Assert.IsNull(recommendedResult.UpdateReceipt);
            Assert.IsFalse(recommendedResult.StatePersisted);
            Assert.AreSame(recommendedTable, recommendedResult.ResultTable);
            Assert.IsTrue(aggregate.IsActive(recommendedTable));
            BMSTable afterHeader = repository.LoadPlaylistHeaders().Single(table => table.playlist_id == recommendedId);
            Assert.AreEqual(beforeHeader.name, afterHeader.name);
            Assert.AreEqual(beforeHeader.org_name, afterHeader.org_name);
            Assert.AreEqual(beforeHeader.last_update, afterHeader.last_update);
            Assert.AreEqual(beforeHeader.header_sha256, afterHeader.header_sha256);
            Assert.AreEqual(beforeHeader.data_sha256, afterHeader.data_sha256);
            CollectionAssert.AreEqual(beforeRows, repository.LoadPersistedPlaylistEntries(recommendedId, false).Select(entry => entry.md5 + "|" + entry.folder + "|" + entry.level).Order(StringComparer.Ordinal).ToArray());
            Assert.IsFalse(reOutputTables.Any(table => table.playlist_id == recommendedId));
            Assert.IsFalse(exportedTables.Any(table => table.playlist_id == recommendedId));

            if (skipExpected)
            {
                // 見送りは集約と同期Taskの失敗だけから除き、対象の失敗・原因・診断は残す。
                Assert.IsNull(result.Exception);
                result.ThrowIfFailed();
                Assert.IsNull(result.OperationException);
                Assert.IsInstanceOfType<RecommendationScoreNotConfiguredException>(recommendedResult.Exception);
                Assert.IsInstanceOfType<InvalidOperationException>(recommendedResult.Exception);
                Assert.AreEqual(Resources.Error_RecommendationScoreNotConfigured, recommendedResult.Exception.Message);
                Assert.IsTrue(warnings.Any(entry => ReferenceEquals(entry.Exception, recommendedResult.Exception)));
            }
            else
            {
                Assert.IsNotNull(result.Exception);
                Assert.IsTrue(new AggregateException(result.Exception).Flatten().InnerExceptions.Any(failure => ReferenceEquals(failure, recommendedResult.Exception)));
                Exception? surfaced = null;
                try { result.ThrowIfFailed(); } catch (Exception failure) { surfaced = failure; }
                Assert.AreSame(recommendedResult.Exception, surfaced);
                Assert.AreEqual(scenario == "notconfigured-named", recommendedResult.Exception is RecommendationScoreNotConfiguredException);
                Assert.IsInstanceOfType<InvalidOperationException>(recommendedResult.Exception);
            }
        }
        finally { Directory.Delete(directory, true); }
    }

    /// <summary>旧mode・id・filter・nameと未知パラメーターを受理して同じ推薦を生成し、保存prefixを完成所属・明示順へ一度適用して出力設定を保ち、名称を自動名へ戻す。URI互換の誤拒否と属性だけのprefix復元を検出する。</summary>
    [TestMethod]
    public async Task LoadWalkureTable_RecommendedPreservesBasePropertiesAndIgnoresLegacyParameters()
    {
        PlaylistRecommendedTableOwner owner = CreateOwner();
        var original = new BMSTable
        {
            name = "手動名 ★999.00",
            org_name = "旧取得元名 ★0.00",
            compat_prefix = "BASE ",
            playlist_id = 17,
            symbol = "BASE",
            Output_dir = "original-output",
            ignore_folder_output = LR2SongDBExtended.playlist.CustomFolderType.UserFolder,
            is_external_sync = false,
            custom_folder_output_base_name = "base-output",
            bmt_sort = 4,
            is_bmt_output = true
        };
        BMSTable baseline = await owner.LoadWalkureTableAsync(new Uri("bmseeker:table.recommended"), original);
        Assert.AreEqual(baseline.org_name, baseline.name);
        StringAssert.Contains(baseline.name, "★" + (ReadWalkureCase("mixed")["rating"]?.Value<double>("playerStarRating")
            ?? throw new FormatException()).ToString("F2", System.Globalization.CultureInfo.InvariantCulture));
        // 旧readonly/updateと未知modeは同じ計算を受理し、その他の旧パラメーターも結果を変えない。
        foreach (string query in new[] { "mode=readonly&id=999&name=other", "mode=update&filter=hard", "mode=unknown&unknown=x" })
        {
            BMSTable result = await owner.LoadWalkureTableAsync(new Uri("bmseeker:table.recommended?" + query), original);
            Assert.AreEqual(baseline.data_sha256, result.data_sha256);
            Assert.AreEqual(baseline.org_name, result.org_name);
            Assert.AreEqual(result.org_name, result.name);
            Assert.AreEqual(original.compat_prefix, result.compat_prefix);
            Assert.AreEqual(original.playlist_id, result.playlist_id);
            Assert.AreEqual(original.symbol, result.symbol);
            Assert.AreEqual(original.ignore_folder_output, result.ignore_folder_output);
            Assert.AreEqual(original.is_external_sync, result.is_external_sync);
            Assert.AreEqual(original.Output_dir, result.Output_dir);
            Assert.AreEqual(original.custom_folder_output_base_name, result.custom_folder_output_base_name);
            Assert.AreEqual(original.bmt_sort, result.bmt_sort);
            Assert.AreEqual(original.is_bmt_output, result.is_bmt_output);
        }
        Assert.AreEqual("R★", baseline.org_symbol);
        CollectionAssert.AreEqual(new[] { "BASE EASY", "BASE NORMAL", "BASE HARD", "BASE FC" }, baseline.Folder_order.ToArray());
        Assert.IsTrue(baseline.entries.All(entry => entry.is_removed || new[] { "BASE EASY", "BASE NORMAL", "BASE HARD", "BASE FC" }.Contains(entry.folder)));
    }

    /// <summary>保存prefix付き推薦を実スコアDBのA/B選択変更から通常reloadし、独立649所属・明示順・DB・gzipと次の未変更skipを確認します。任意workは子予約分も実終端まで回収します。</summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task ReloadPlaylistTargetsAsync_SavedRecommendedPrefixSurvivesSelectedScoreDatabaseChange()
    {
        string directory = NewDirectory();
        BMSLibrary? library = null;
        TestBmsPlaylist? playlist = null;
        Task? operation = null;
        using var cancellation = new CancellationTokenSource();
        var releaseWork = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var acceptedWork = new System.Collections.Concurrent.ConcurrentQueue<(string Owner, string Name, Task Work)>();
        Exception? failure = null;

        bool ScheduleOwned(string owner, string name, Func<Task> work)
        {
            var task = Task.Run(async () =>
            {
                await releaseWork.Task.ConfigureAwait(false);
                await work().ConfigureAwait(false);
            });
            acceptedWork.Enqueue((owner, name, task));
            return true;
        }

        async Task<T> Observe<T>(Task<T> task)
        {
            operation = task;
            return await task;
        }

        static string Membership(string md5, string folder, double? probability)
            => md5 + ":" + folder + ":" + (probability ?? throw new FormatException("Missing recommendation probability"))
                .ToString("R", System.Globalization.CultureInfo.InvariantCulture);

        static string LampFolder(string lamp) => lamp switch
        {
            "easy" => "EASY",
            "normal" => "NORMAL",
            "hard" => "HARD",
            "fullCombo" => "FC",
            _ => throw new FormatException("Unknown independent target lamp: " + lamp)
        };

        try
        {
            string songPath = CreateTempSongDbPath(databaseScope, directory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songPath);
            string scoreA = Path.Combine(directory, "player-a", "score.db"), scoreB = Path.Combine(directory, "player-b", "score.db");
            WalkureScoreInput inputA = ReadWalkureInput("mixed"), inputB = ReadWalkureInput("standard");
            using (LR2SongDBExtended db = databaseScope.OpenSongWrite(songPath))
            {
                db.RunInTransaction(() =>
                {
                    db.CreateTable<LR2SongDBExtended.chart_info>();
                    foreach (string md5 in inputA.Scores.Keys.Concat(inputB.Scores.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        db.Insert(ChartInfoStorageMapping.ToStorage(new ChartDetails { md5 = md5, sha256 = BMSTable.ComputeSha256Hex(md5) }),
                            typeof(LR2SongDBExtended.chart_info));
                    }
                });
            }
            foreach ((string path, WalkureScoreInput input) in new[] { (scoreA, inputA), (scoreB, inputB) })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new FormatException());
                using var db = new SQLiteConnection(path);
                db.RunInTransaction(() =>
                {
                    db.Execute("CREATE TABLE score (sha256 TEXT, mode INTEGER, clear INTEGER, epg INTEGER, lpg INTEGER, egr INTEGER, lgr INTEGER, notes INTEGER, combo INTEGER, minbp INTEGER, playcount INTEGER, clearcount INTEGER)");
                    foreach ((string md5, WalkureLamp lamp) in input.Scores)
                    {
                        // beatoraja保存clear値を原観測へ明示対応し、推薦reader自体は代替しない。
                        int clear = lamp switch
                        {
                            WalkureLamp.Failed => 2,
                            WalkureLamp.Easy => 4,
                            WalkureLamp.Normal => 5,
                            WalkureLamp.Hard => 6,
                            WalkureLamp.FullCombo => 8,
                            _ => throw new FormatException("Unexpected score fixture lamp: " + lamp)
                        };
                        db.Execute("INSERT INTO score VALUES (?,0,?,0,0,0,0,0,0,0,1,1)", BMSTable.ComputeSha256Hex(md5), clear);
                    }
                });
            }
            BmsLibraryOptionsSnapshot options = new() { ScoreSource = ActiveScoreSource.Beatoraja, BeatorajaScoreDbPath = scoreA };
            library = NewLibrary(databaseScope, songPath, null, () => options);
            library.StartupBackgroundTaskScheduler = (name, _, _, work) => ScheduleOwned("library", name, work);
            string bmtDirectory = Path.Combine(directory, "bmt");
            Directory.CreateDirectory(bmtDirectory);
            Settings settings = TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.EnablePlaylistUrlCompletion = false;
                values.OperationModeLR2DB = false;
            });
            playlist = new TestBmsPlaylist(new BmsPlaylistLibraryBindings(library), songPath, () => new CustomFolderOutputSettingsSnapshot { OperationModeLR2DB = false }, playlistUrlCompletionOptionsProvider: () => new PlaylistUrlCompletionOptionsSnapshot(), beatorajaBmtOptionsProvider: () => new BeatorajaBmtOptionsSnapshot
            {
                EnableBeatorajaBmtOutput = true,
                BeatorajaBmtTablePath = bmtDirectory,
                BeatorajaBmtHashOutputMode = nameof(BeatorajaBmtHashOutputMode.Original)
            }, settings: settings, uiScheduler: new TestUiScheduler(() => null));
            playlist.StartupBackgroundTaskScheduler = (name, _, _, work) => ScheduleOwned("playlist", name, work);
            Uri source = new("bmseeker:table.recommended");
            BMSTable original = await Observe(playlist.ExternalSyncOwner.LoadExternalTableAsync(source, cancellationToken: cancellation.Token));
            original = await Observe(playlist.ExternalSyncOwner.RegistrateExternalTableAsync(original, false, "saved-prefix-seed", cancellation.Token));
            original.symbol = "CUSTOM";
            original.Output_dir = "SavedRecommendations";
            original.custom_folder_output_base_name = "SavedBase";
            original.bmt_sort = 7;
            original.is_bmt_output = true;
            playlist.CommitPlaylistHeaderEdits(new Dictionary<BMSTable, PlaylistHeaderEdit>
            {
                [original] = new() { Fields = PlaylistHeaderFields.CompatPrefix, CompatPrefix = "KEEP " }
            }, capability: null);
            string[] expectedOrder = ["KEEP EASY", "KEEP NORMAL", "KEEP HARD", "KEEP FC"];
            CollectionAssert.AreEqual(expectedOrder, original.Folder_order.ToArray());
            Assert.IsTrue(original.entries.All(entry => entry.is_removed || expectedOrder.Contains(entry.folder)));
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songPath).OpenSongDbReadOnly())
            {
                Assert.AreEqual("KEEP ", db.Table<BMSTable>().Single().compat_prefix);
                CollectionAssert.AreEqual(expectedOrder, db.Table<BMSTable>().Single().Folder_order.ToArray());
                Assert.IsTrue(db.Table<LR2SongDBExtended.playlist_entry>().All(entry => entry.is_removed || expectedOrder.Contains(entry.folder)));
            }
            operation = playlist.BmtOutput.ExportTablesAsync([original], "saved-prefix-seed-output");
            await operation;
            string bmtPath = Path.Combine(bmtDirectory, BMSTable.ComputeSha256Hex(source.AbsoluteUri) + ".bmt");
            Assert.IsTrue(File.Exists(bmtPath));
            Assert.IsTrue(File.Exists(Path.Combine(bmtDirectory, BmtTableExportService.ManifestFileName)));
            string sentinel = Path.Combine(bmtDirectory, "unmanaged.bmt");
            byte[] sentinelBytes = [17, 29, 43];
            File.WriteAllBytes(sentinel, sentinelBytes);
            string hashA = original.data_sha256, headerHashA = original.header_sha256;
            int? id = original.playlist_id;

            options = new BmsLibraryOptionsSnapshot { ScoreSource = ActiveScoreSource.Beatoraja, BeatorajaScoreDbPath = scoreB };
            BMSTable unqualifiedB = await Observe(CreateOwner(library.ReadRecommendationScoresAsync)
                .LoadWalkureTableAsync(source, cancellationToken: cancellation.Token));
            PlaylistExternalSyncOwner.PlaylistReloadOperationResult changed = await Observe(playlist.ExternalSyncOwner
                .ReloadPlaylistTargetsAsync([original], reason: "saved-prefix-score-b", cancellationToken: cancellation.Token));
            changed.ThrowIfFailed();
            PlaylistExternalSyncOwner.PlaylistReloadTargetResult result = changed.Single();
            BMSTable current = playlist.BMSTables.Single();
            Assert.IsTrue(result.Succeeded && result.Updated && result.StatePersisted && result.NeedsBmtExport);
            Assert.AreSame(current, result.ResultTable);
            Assert.AreNotSame(original, current);
            Assert.AreNotEqual(hashA, current.data_sha256);
            Assert.AreNotEqual(headerHashA, current.header_sha256);
            Assert.AreEqual(unqualifiedB.data_sha256, current.data_sha256);
            Assert.AreEqual(unqualifiedB.header_sha256, current.header_sha256);

            var report = JObject.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "Walkure", "legacy-player-report.json")));
            JToken[] candidates = ((JArray)(report["recommendations"] ?? throw new FormatException()))
                .Where(row => row.Value<string>("entryType") == "chart").ToArray();
            Assert.AreEqual(649, candidates.Length);
            string[] expectedRows = candidates.Select(row => Membership(row.Value<string>("hash") ?? throw new FormatException(),
                "KEEP " + LampFolder(row.Value<string>("targetClearLamp") ?? throw new FormatException()), row.Value<double>("recommendationProbabilityPercent"))).ToArray();
            string expectedName = string.Format(Resources.RecommendFormat, Resources.Recommended_standard, "6.60");

            void AssertHeader(BMSTable table)
            {
                Assert.AreEqual(id, table.playlist_id);
                Assert.AreEqual(source, table.Page_url);
                Assert.AreEqual("KEEP ", table.compat_prefix);
                Assert.AreEqual("CUSTOM", table.symbol);
                Assert.AreEqual("SavedRecommendations", table.Output_dir);
                Assert.AreEqual("SavedBase", table.custom_folder_output_base_name);
                Assert.AreEqual(7, table.bmt_sort);
                Assert.IsTrue(table.is_bmt_output);
                Assert.AreEqual(expectedName, table.name);
                Assert.AreEqual(expectedName, table.org_name);
                Assert.AreEqual(unqualifiedB.header_sha256, table.header_sha256);
                Assert.AreEqual(unqualifiedB.data_sha256, table.data_sha256);
                CollectionAssert.AreEqual(expectedOrder, table.Folder_order.ToArray());
            }

            AssertHeader(current);
            CollectionAssert.AreEquivalent(expectedRows, current.entries.Where(entry => !entry.is_removed)
                .Select(entry => Membership(entry.md5, entry.folder, entry.level)).ToArray());
            void AssertDatabase(DateTime lastUpdate)
            {
                using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songPath).OpenSongDbReadOnly();
                BMSTable persisted = db.Table<BMSTable>().Single();
                AssertHeader(persisted);
                Assert.AreEqual(lastUpdate, persisted.last_update);
                CollectionAssert.AreEquivalent(expectedRows, db.Table<LR2SongDBExtended.playlist_entry>().Where(entry => !entry.is_removed)
                    .Select(entry => Membership(entry.md5, entry.folder, entry.level)).ToArray());
            }
            AssertDatabase(current.last_update);
            // 新しいgzip readerで実媒体を読み、保存prefixを除いた固定lamp/tag対応を独立reportへ適用する。
            JObject bmt = BeatorajaBmtTableImportService.ReadCachedTableData(bmtPath);
            Assert.AreEqual(source.OriginalString, bmt.Value<string>("url"));
            Assert.AreEqual(expectedName, bmt.Value<string>("name"));
            Assert.AreEqual("CUSTOM", bmt.Value<string>("tag"));
            var folders = (JArray)(bmt["folder"] ?? throw new FormatException());
            CollectionAssert.AreEqual(new[] { "CUSTOMEASY", "CUSTOMNORMAL", "CUSTOMHARD" }, folders.Select(folder => folder.Value<string>("name")).ToArray());
            CollectionAssert.AreEquivalent(candidates.Select(row => row.Value<string>("hash") + ":CUSTOM"
                    + LampFolder(row.Value<string>("targetClearLamp") ?? throw new FormatException())).ToArray(),
                folders.SelectMany(folder => ((JArray)(folder["songs"] ?? throw new FormatException()))
                    .Select(song => song.Value<string>("md5") + ":" + folder.Value<string>("name"))).ToArray());
            CollectionAssert.AreEqual(sentinelBytes, File.ReadAllBytes(sentinel));
            byte[] bmtBytes = File.ReadAllBytes(bmtPath);
            DateTime bmtTime = File.GetLastWriteTimeUtc(bmtPath), lastUpdateB = current.last_update;
            var progress = new System.Collections.Concurrent.ConcurrentQueue<PlaylistSyncProgressSnapshot>();
            playlist.BmtOutput.ExportProgressReporter = progress.Enqueue;
            PlaylistExternalSyncOwner.PlaylistReloadOperationResult unchanged = await Observe(playlist.ExternalSyncOwner
                .ReloadPlaylistTargetsAsync([current], reason: "saved-prefix-same-score-b", cancellationToken: cancellation.Token));
            unchanged.ThrowIfFailed();
            PlaylistExternalSyncOwner.PlaylistReloadTargetResult repeated = unchanged.Single();
            Assert.IsTrue(repeated.Succeeded && !repeated.Updated && !repeated.StatePersisted && !repeated.NeedsBmtExport);
            AssertHeader(playlist.BMSTables.Single());
            AssertDatabase(lastUpdateB);
            Assert.IsFalse(progress.Any(snapshot => snapshot.IsActive));
            CollectionAssert.AreEqual(bmtBytes, File.ReadAllBytes(bmtPath));
            Assert.AreEqual(bmtTime, File.GetLastWriteTimeUtc(bmtPath));
            CollectionAssert.AreEqual(sentinelBytes, File.ReadAllBytes(sentinel));
        }
        catch (Exception ex) { failure = ex; throw; }
        finally
        {
            var cleanupFailures = new List<Exception>();
            try { cancellation.Cancel(); }
            catch (Exception ex) { cleanupFailures.Add(ex); }
            try
            {
                if (operation != null)
                {
                    try { await operation; }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                    catch (Exception ex) { if (!ReferenceEquals(ex, failure)) { cleanupFailures.Add(ex); } }
                }
            }
            finally { releaseWork.TrySetResult(); }
            // 主producer終端後、受理workの子予約も各batch終端後の空queueまで回収する。
            while (!acceptedWork.IsEmpty)
            {
                var batch = new List<(string Owner, string Name, Task Work)>();
                while (acceptedWork.TryDequeue(out (string Owner, string Name, Task Work) item)) { batch.Add(item); }
                foreach (IGrouping<string, (string Owner, string Name, Task Work)> group in batch.GroupBy(item => item.Owner + ":" + item.Name))
                {
                    var completion = Task.WhenAll(group.Select(item => item.Work));
                    try { await completion; }
                    catch (Exception ex) { cleanupFailures.Add(new InvalidOperationException("推薦prefixの受理work終了失敗: " + group.Key, completion.Exception ?? ex)); }
                }
            }
            if (playlist != null)
            {
                try
                {
                    playlist.RequestShutdown("saved-prefix-test-complete");
                    await playlist.WaitForPlaylistMutationIdleAsync();
                    Assert.IsFalse(playlist.HasShutdownBlockingWork);
                }
                catch (Exception ex) { cleanupFailures.Add(ex); }
            }
            if (library != null)
            {
                try
                {
                    library.RequestShutdown("saved-prefix-test-complete");
                    await library.OperationAdmission.WaitForIdleAsync();
                    Assert.IsFalse(library.HasShutdownBlockingWork);
                }
                catch (Exception ex) { cleanupFailures.Add(ex); }
            }
            try { Directory.Delete(directory, true); }
            catch (Exception ex) { cleanupFailures.Add(ex); }
            if (cleanupFailures.Count > 0)
            {
                var cleanupFailure = new AggregateException(cleanupFailures);
                if (failure == null) { throw cleanupFailure; }
                System.Diagnostics.Trace.WriteLine("推薦prefixのcleanup二次失敗: " + cleanupFailure);
            }
        }
    }

    /// <summary>3推薦方針は一回のスコア捕捉を共有して異なる独立期待★を生成し、次の操作で再捕捉する。表ごとの重複読取りと操作を跨いだキャッシュを検出する。</summary>
    [TestMethod]
    public async Task LoadExternalTableSnapshotsAsync_CapturesOnceAcrossPoliciesAndRefreshesNextOperation()
    {
        int reads = 0;
        WalkureScoreInput input = ReadWalkureInput("standard");
        PlaylistRecommendedTableOwner owner = CreateOwner(_ => { reads++; return Task.FromResult(input); });
        PlaylistExternalSyncOwner external = External(owner);
        BMSTable[] targets = [.. new[] { "", "?base=failed", "?failed=noplay" }.Select(query => new BMSTable
        { Page_url = new Uri("bmseeker:table.recommended" + query), name = "手動名", org_name = "旧取得元名" })];
        List<PlaylistExternalSyncOwner.PlaylistExternalTableLoadResult> results = await external.LoadExternalTableSnapshotsAsync(targets, true);
        Assert.AreEqual(1, reads);
        foreach ((PlaylistExternalSyncOwner.PlaylistExternalTableLoadResult? result, string? expectedCase) in results.Zip(new[] { "standard", "baseFailed", "omitFailed" }))
        {
            Assert.IsTrue(result.Succeeded);
            JObject independent = ReadWalkureCase(expectedCase);
            string star = (independent["rating"]?.Value<double>("playerStarRating") ?? throw new FormatException()).ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
            StringAssert.Contains(result.ExternalTable.org_name, "★" + star);
            Assert.AreEqual(result.ExternalTable.org_name, result.ExternalTable.name);
        }
        Assert.AreEqual(3, results.Select(row => row.ExternalTable.name).Distinct().Count());
        input = ReadWalkureInput("mixed");
        BMSTable next = await external.LoadExternalTableAsync(targets[0].Page_url);
        Assert.AreEqual(2, reads);
        Assert.AreNotEqual(results[0].ExternalTable.data_sha256, next.data_sha256);
        await external.LoadExternalTableAsync(new Uri("bmseeker:table.estimation?type=easy"));
        Assert.AreEqual(2, reads);
    }

    /// <summary>一回の読取り例外を3方針の対象失敗として共有し、次の操作では回復したスコアを読み直す。重複読取りと失敗の永続再利用を検出する。</summary>
    [TestMethod]
    public async Task LoadExternalTableSnapshotsAsync_SharesReadFailureWithoutCachingAcrossOperations()
    {
        int reads = 0;
        bool fail = true;
        PlaylistRecommendedTableOwner owner = CreateOwner(_ => { reads++; return fail ? Task.FromException<WalkureScoreInput>(new IOException("read failed")) : Task.FromResult(ReadWalkureInput()); });
        PlaylistExternalSyncOwner external = External(owner);
        BMSTable[] targets = [.. new[] { "", "?base=failed", "?failed=noplay" }.Select(query => new BMSTable { Page_url = new Uri("bmseeker:table.recommended" + query) })];
        List<PlaylistExternalSyncOwner.PlaylistExternalTableLoadResult> results = await external.LoadExternalTableSnapshotsAsync(targets, false);
        Assert.AreEqual(1, reads);
        Assert.IsTrue(results.All(result => !result.Succeeded && result.Exception is IOException));
        fail = false;
        await external.LoadExternalTableAsync(targets[0].Page_url);
        Assert.AreEqual(2, reads);
    }

    /// <summary>既存クリア別名を推薦用の5段階へ集約し、未プレイは観測から除く。補助・EXHARD・満点の意味を誤分類する変換を検出する。</summary>
    [TestMethod]
    // 未プレイは観測なし、FAILEDの別名・HARDの別名・FCの別名は同じ推薦ランプへ集約する。
    [DataRow(ClearType.NO_PLAY, null)]
    [DataRow(ClearType.FAILED, WalkureLamp.Failed)]
    [DataRow(ClearType.INVALID, WalkureLamp.Failed)]
    [DataRow(ClearType.L_ASSIST, WalkureLamp.Failed)]
    [DataRow(ClearType.EASY, WalkureLamp.Easy)]
    [DataRow(ClearType.CLEAR, WalkureLamp.Normal)]
    [DataRow(ClearType.HARD, WalkureLamp.Hard)]
    [DataRow(ClearType.EX_HARD, WalkureLamp.Hard)]
    [DataRow(ClearType.FC, WalkureLamp.FullCombo)]
    [DataRow(ClearType.PA, WalkureLamp.FullCombo)]
    [DataRow(ClearType.MAX, WalkureLamp.FullCombo)]
    public void RecommendationScores_NormalizeExistingClearSemantics(ClearType clear, object? expected)
        => Assert.AreEqual((WalkureLamp?)expected, BMSLibrary.NormalizeRecommendationLamp(clear));

    /// <summary>実LR2 DBから段位・rank0・オプション履歴を読み、DB変更後は新しい観測を返して旧観測と表示用スコアを変えない。古い読取り・段位除外・グローバル状態への混入を検出する。</summary>
    [TestMethod]
    public async Task RecommendationScores_ReadFreshLr2IncludingCourseAndRankZeroWithoutUpdatingGlobalScores()
    {
        string directory = NewDirectory();
        BMSLibrary? library = null;
        try
        {
            string songPath = PlaylistTestFixture.CreateTempSongDbPath(databaseScope, directory);
            string scorePath = Path.Combine(directory, "score.db");
            WalkureRecommendationModel model = WalkureRecommendationModel.Bundled;
            string course = model.Entries.First(row => row.IsCourse).Md5;
            using (var db = new SQLiteConnection(scorePath))
            {
                db.RunInTransaction(() =>
                {
                    db.CreateTable<BMSScore>(); db.CreateTable<LR2ScoreDB.player>();
                    db.Insert(new LR2ScoreDB.player { id = "player", irid = 0 });
                    db.Insert(new BMSScore { hash = model.Entries[0].Md5, clear = ClearType.EASY, op_history = ClearTypeStorageConverter.OptionHistoryEasy });
                    db.Insert(new BMSScore { hash = model.Entries[1].Md5, clear = ClearType.EASY, op_history = 0 });
                    db.Insert(new BMSScore { hash = course, clear = ClearType.HARD });
                });
            }

            library = NewLibrary(databaseScope, songPath, scorePath, () => new BmsLibraryOptionsSnapshot());
            var binding = new BmsPlaylistLibraryBindings(library);
            WalkureScoreInput first = await binding.ReadRecommendationScoresAsync(CancellationToken.None);
            Assert.AreEqual(ScoreTableLoadStatus.Loaded, first.Status);
            Assert.AreEqual(WalkureLamp.Easy, first.Scores[model.Entries[0].Md5]);
            Assert.AreEqual(WalkureLamp.Failed, first.Scores[model.Entries[1].Md5]);
            Assert.AreEqual(WalkureLamp.Hard, first.Scores[course]);
            Assert.AreEqual(0, library.GetBMSScores().Count);
            using (var db = new SQLiteConnection(scorePath))
            {
                db.Execute("UPDATE score SET clear=3 WHERE hash=?", model.Entries[0].Md5);
            }

            WalkureScoreInput next = await binding.ReadRecommendationScoresAsync(CancellationToken.None);
            Assert.AreEqual(WalkureLamp.Normal, next.Scores[model.Entries[0].Md5]);
            Assert.AreEqual(WalkureLamp.Easy, first.Scores[model.Entries[0].Md5]);
            BMSTable table = await CreateOwner(binding.ReadRecommendationScoresAsync).LoadWalkureTableAsync(new Uri("bmseeker:table.recommended"));
            Assert.IsTrue(table.entries.All(row => row.md5.Length == 32));
            Assert.AreEqual(0, library.GetBMSScores().Count);
        }
        finally { library?.RequestShutdown("test_cleanup"); Directory.Delete(directory, true); }
    }

    /// <summary>実beatoraja DBのモード0を保存hash情報でMD5へ解決し、DB更新・プレイヤー切替・LR2への復帰を選択設定に従って読む。別モード混入と旧DB固定・表示スコア変更を検出する。</summary>
    [TestMethod]
    public async Task RecommendationScores_SelectsBeatorajaModeZeroAndExistingHashInformation()
    {
        string directory = NewDirectory();
        BMSLibrary? library = null;
        try
        {
            string songPath = PlaylistTestFixture.CreateTempSongDbPath(databaseScope, directory);
            string scorePath = Path.Combine(directory, "score.db");
            ImmutableArray<WalkureModelEntry> entries = WalkureRecommendationModel.Bundled.Entries;
            using (LR2SongDBExtended db = databaseScope.OpenSongWrite(songPath))
            {
                db.RunInTransaction(() =>
                {
                    db.CreateTable<LR2SongDBExtended.chart_info>();
                    db.Insert(ChartInfoStorageMapping.ToStorage(new BeMusicSeeker.Models.ChartDetails { md5 = entries[0].Md5, sha256 = new string('a', 64) }), typeof(LR2SongDBExtended.chart_info));
                    db.Insert(ChartInfoStorageMapping.ToStorage(new BeMusicSeeker.Models.ChartDetails { md5 = entries[1].Md5, sha256 = new string('b', 64) }), typeof(LR2SongDBExtended.chart_info));
                });
            }

            using (var db = new SQLiteConnection(scorePath))
            {
                db.RunInTransaction(() =>
                {
                    db.Execute("CREATE TABLE score (sha256 TEXT, mode INTEGER, clear INTEGER, epg INTEGER, lpg INTEGER, egr INTEGER, lgr INTEGER, notes INTEGER, combo INTEGER, minbp INTEGER, playcount INTEGER, clearcount INTEGER)");
                    db.Execute("INSERT INTO score VALUES (?,0,5,0,0,0,0,0,0,0,1,1)", new string('a', 64));
                    db.Execute("INSERT INTO score VALUES (?,0,2,0,0,0,0,0,0,0,1,0)", new string('b', 64));
                    db.Execute("INSERT INTO score VALUES (?,10000,8,0,0,0,0,0,0,0,1,1)", new string('b', 64));
                    db.Execute("INSERT INTO score VALUES (?,0,8,0,0,0,0,0,0,0,1,1)", new string('c', 64));
                });
            }

            BmsLibraryOptionsSnapshot options = new() { ScoreSource = ActiveScoreSource.Beatoraja, BeatorajaScoreDbPath = scorePath };
            library = NewLibrary(databaseScope, songPath, null, () => options);
            WalkureScoreInput input = await library.ReadRecommendationScoresAsync(CancellationToken.None);
            Assert.AreEqual(ScoreTableLoadStatus.Loaded, input.Status, input.FailureMessage);
            Assert.AreEqual(2, input.Scores.Count);
            Assert.AreEqual(WalkureLamp.Normal, input.Scores[entries[0].Md5]);
            Assert.AreEqual(WalkureLamp.Failed, input.Scores[entries[1].Md5]);
            Assert.AreEqual(0, library.GetBMSScores().Count);
            PlaylistRecommendedTableOwner owner = CreateOwner(library.ReadRecommendationScoresAsync);
            await owner.LoadWalkureTableAsync(new Uri("bmseeker:table.recommended"));
            using (var db = new SQLiteConnection(scorePath))
            {
                db.Execute("UPDATE score SET clear=6 WHERE sha256=? AND mode=0", new string('a', 64));
            }

            WalkureScoreInput next = await library.ReadRecommendationScoresAsync(CancellationToken.None);
            Assert.AreEqual(WalkureLamp.Hard, next.Scores[entries[0].Md5]);
            string secondPlayerDirectory = Path.Combine(directory, "second-player");
            Directory.CreateDirectory(secondPlayerDirectory);
            string secondPlayerScore = Path.Combine(secondPlayerDirectory, "score.db");
            File.Copy(scorePath, secondPlayerScore);
            using (var db = new SQLiteConnection(secondPlayerScore))
            {
                db.RunInTransaction(() => db.Execute("UPDATE score SET clear=8 WHERE sha256=? AND mode=0", new string('a', 64)));
            }
            options = new BmsLibraryOptionsSnapshot { ScoreSource = ActiveScoreSource.Beatoraja, BeatorajaScoreDbPath = secondPlayerScore };
            Assert.AreEqual(WalkureLamp.FullCombo, (await library.ReadRecommendationScoresAsync(CancellationToken.None)).Scores[entries[0].Md5]);
            options = new BmsLibraryOptionsSnapshot { ScoreSource = ActiveScoreSource.Beatoraja, BeatorajaScoreDbPath = scorePath };
            Assert.AreEqual(WalkureLamp.Hard, (await library.ReadRecommendationScoresAsync(CancellationToken.None)).Scores[entries[0].Md5]);
            options = new BmsLibraryOptionsSnapshot();
            Assert.AreEqual(ScoreTableLoadStatus.NotConfigured, (await library.ReadRecommendationScoresAsync(CancellationToken.None)).Status);
        }
        finally { library?.RequestShutdown("test_cleanup"); Directory.Delete(directory, true); }
    }

    private static PlaylistExternalSyncOwner External(PlaylistRecommendedTableOwner owner)
        => new(AppHttpClient.Shared, owner, (_, _) => { }, () => false, _ => { });
    /// <summary>呼出し元と同じDB所有者でテスト対象と保存入力を準備します。</summary>
    /// <param name="databaseScope">ライブラリの読取りと接続寿命を共有するDB所有者。</param>
    private static BMSLibrary NewLibrary(ApplicationDatabaseScope databaseScope, string songPath, string? scorePath, Func<BmsLibraryOptionsSnapshot> options)
        => new(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songPath, null, scorePath, null, new UnexpectedBmsLibraryDialogService(), null, options, new TestUiScheduler(() => null), TestBmsFactory.IsolatedApplicationPaths, TestEverythingClients.Unavailable,
            new BmsRootRegistrationStore(TestSettingsFactory.CreateIsolatedSettings(settings => settings.OperationModeLR2DB = false), () => null));
    private string NewDirectory()
    {
        string directory = Path.Combine(CaseWorkspace.RootDirectory, nameof(PlaylistRecommendedTableOwnerTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory); return directory;
    }

}
