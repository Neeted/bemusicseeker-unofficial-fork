using System.Collections.Concurrent;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using SQLite;

namespace BeMusicSeeker.Tests;

/// <summary>保存成績の実再読込みで、失敗時の非成功投影と次の通常要求への接続を確認します。</summary>
[TestClass]
public sealed class BmsLibrarySavedScoreAvailabilityTests
{
    /// <summary>通常成績と単曲履歴のSELECTをそれぞれ壊し、成功側の公開と、両側とも正常な0件を区別します。</summary>
    [TestMethod]
    public void InitializeScoresOnly_BmzPublishesEachSuccessfulSideAndDistinguishesEmptyFromFailure()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var fixture = new BmzPlayHistoryTestFixture(workspace);
        var scope = new ApplicationDatabaseScope();
        var dialogs = new RecordingDialogs();
        BmsLibraryOptionsSnapshot options = CreateBmzOptions(fixture);
        TestBmsLibrary library = CreateBmzLibrary(workspace, scope, dialogs, () => options);
        try
        {
            library.InitializeScoresOnly(null);
            Assert.AreEqual(180, ReadBmzChartScore(library).Score);
            Assert.AreEqual(0, ReadBmzChartScore(library, BmzPlayHistoryTestFixture.ZeroSha256).Score);
            Assert.AreEqual(0, ReadBmzChartScore(library, BmzPlayHistoryTestFixture.ZeroSha256).MinBp);
            Assert.IsNull(ReadBmzChartScore(library, BmzPlayHistoryTestFixture.LampOnlySha256).Score);

            Execute("ALTER TABLE score_best RENAME TO unavailable_best");
            library.InitializeScoresOnly(null);
            BMSLibrary.ScoreSnapshot failedScore = library.CaptureScoreSnapshotForView();
            Assert.AreEqual(ScoreTableLoadStatus.Failed, failedScore.LoadStatus);
            Assert.IsNull(ReadBmzChartScore(library).Score);
            BmzPlayHistoryReadResult? goodHistory = failedScore.PlayHistorySnapshot.Bmz;
            Assert.IsNotNull(goodHistory);
            Assert.AreEqual(Lr2PlayHistorySchemaStatus.Installed, goodHistory.SchemaStatus);
            Assert.AreEqual(13, goodHistory.Rows.Single(row => row.HistoryId == 11).PlayExscore);
            Assert.AreEqual(1, dialogs.Messages.Count);

            Execute("ALTER TABLE unavailable_best RENAME TO score_best");
            Execute("ALTER TABLE score_history RENAME COLUMN fast_empty_poor TO unavailable_fast_empty_poor");
            library.InitializeScoresOnly(null);
            BMSLibrary.ScoreSnapshot goodScore = library.CaptureScoreSnapshotForView();
            Assert.AreEqual(ScoreTableLoadStatus.Loaded, goodScore.LoadStatus);
            Assert.AreEqual(180, ReadBmzChartScore(library).Score);
            BmzPlayHistoryReadResult? failedHistory = goodScore.PlayHistorySnapshot.Bmz;
            Assert.IsNotNull(failedHistory);
            Assert.AreEqual(Lr2PlayHistorySchemaStatus.Unreadable, failedHistory.SchemaStatus);
            Assert.HasCount(0, failedHistory.Rows);
            Assert.IsTrue(failedHistory.Diagnostics.Any(item => item.IsUnexpectedFailure));
            Assert.IsNull(failedHistory.Statistics);
            Assert.AreEqual(1, dialogs.Messages.Count);

            Execute("ALTER TABLE score_history RENAME COLUMN unavailable_fast_empty_poor TO fast_empty_poor");
            Execute("DELETE FROM score_history");
            Execute("DELETE FROM score_best");
            Execute("DELETE FROM chart_select_counts");
            Execute("DELETE FROM score_unrecorded_plays");
            Execute("DELETE FROM imported_daily_stats");
            Execute("DELETE FROM imported_player_stats");
            Execute("DELETE FROM imported_lr2_player");
            Execute("""
                UPDATE player_stats SET play_count = 0, playtime_seconds = 0, fast_pgreat = 0, slow_pgreat = 0,
                    fast_great = 0, slow_great = 0, fast_good = 0, slow_good = 0, fast_bad = 0, slow_bad = 0,
                    fast_poor = 0, slow_poor = 0, fast_empty_poor = 0, slow_empty_poor = 0
                """);
            library.InitializeScoresOnly(null);
            BMSLibrary.ScoreSnapshot empty = library.CaptureScoreSnapshotForView();
            Assert.AreEqual(ScoreTableLoadStatus.Loaded, empty.LoadStatus);
            Assert.AreEqual(ClearType.NO_PLAY, ReadBmzChartScore(library).Clear);
            BmzPlayHistoryReadResult? emptyHistory = empty.PlayHistorySnapshot.Bmz;
            Assert.IsNotNull(emptyHistory);
            Assert.AreEqual(Lr2PlayHistorySchemaStatus.Installed, emptyHistory.SchemaStatus);
            Assert.HasCount(0, emptyHistory.Rows);
            Assert.IsFalse(emptyHistory.Diagnostics.Any(item => item.IsUnexpectedFailure));
            Assert.IsNotNull(emptyHistory.Statistics);
            Assert.AreEqual<(long?, long?, long?)>((0, 0, 0), emptyHistory.Statistics.GetTotals(null, null));

            options = options with { BmzProfileId = string.Empty };
            string unselectedDb = Path.Combine(fixture.DataDirectory, "profiles", "score.db");
            library.InitializeScoresOnly(null);
            BMSLibrary.ScoreSnapshot unconfigured = library.CaptureScoreSnapshotForView();
            Assert.AreEqual(ActiveScoreSource.Bmz, unconfigured.ActiveScoreSource);
            Assert.AreEqual(ScoreTableLoadStatus.NotConfigured, unconfigured.LoadStatus);
            Assert.AreEqual(string.Empty, unconfigured.ScoreDbPath);
            Assert.IsFalse(unconfigured.PlayHistorySnapshot.Bmz?.Diagnostics.Any(item => item.IsUnexpectedFailure) == true);
            Assert.IsFalse(File.Exists(unselectedDb));
            Assert.AreEqual(1, dialogs.Messages.Count);
        }
        finally { library.RequestShutdown("bmz-history-availability-test"); }

        void Execute(string statement)
        {
            using SQLiteConnectionEx db = scope.OpenProviderConnection(fixture.ScoreDbPath);
            db.Execute(statement);
        }
    }

    /// <summary>設定のプロファイルとBMZ本体のactive_profileが異なる時、許可取得の次の回から同じプロファイルの最新値と履歴を公開します。</summary>
    [TestMethod]
    public void InitializeScoresOnly_BmzUsesConfirmedProfileForBothSidesOnNextAcquisition()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var fixture = new BmzPlayHistoryTestFixture(workspace);
        var scope = new ApplicationDatabaseScope();
        var dialogs = new RecordingDialogs();
        BmsLibraryOptionsSnapshot options = CreateBmzOptions(fixture);
        const string alternateProfileId = "second-profile";
        string profiles = Path.Combine(fixture.DataDirectory, "profiles");
        string originalConfig = File.ReadAllText(Path.Combine(fixture.DataDirectory, "config.toml"));
        string alternateDirectory = Directory.CreateDirectory(Path.Combine(profiles, alternateProfileId)).FullName;
        string alternateDb = Path.Combine(alternateDirectory, "score.db");
        File.Copy(fixture.ScoreDbPath, alternateDb);
        string originalProfile = File.ReadAllText(Path.Combine(profiles, BmzPlayHistoryTestFixture.ProfileId, "profile.toml"));
        File.WriteAllText(Path.Combine(alternateDirectory, "profile.toml"),
            originalProfile.Replace(BmzPlayHistoryTestFixture.ProfileId, alternateProfileId, StringComparison.Ordinal));
        using (SQLiteConnectionEx db = scope.OpenProviderConnection(alternateDb))
        {
            db.Execute("""
                UPDATE score_best SET ex_score = 170
                WHERE chart_sha256 = ? AND ln_policy = 'AutoCn' AND rule_mode = 'Beatoraja' AND double_option = 'Off'
                """, BmzPlayHistoryTestFixture.ChartSha256);
            db.Execute("UPDATE score_history SET ex_score = 25, replay_path = '' WHERE id = 11");
        }

        TestBmsLibrary library = CreateBmzLibrary(workspace, scope, dialogs, () => options);
        try
        {
            library.InitializeScoresOnly(null);
            BMSLibrary.ScoreSnapshot before = library.CaptureScoreSnapshotForView();
            Assert.AreEqual(180, ReadBmzChartScore(library).Score);
            Assert.AreEqual(fixture.ScoreDbPath, before.PlayHistorySnapshot.ScoreDbPath);
            BmzPlayHistoryReadResult? firstHistory = before.PlayHistorySnapshot.Bmz;
            Assert.IsNotNull(firstHistory);
            Assert.AreEqual(13, firstHistory.Rows.Single(row => row.HistoryId == 11).PlayExscore);

            options = options with { BmzProfileId = alternateProfileId };
            File.Move(fixture.ScoreDbPath, workspace.GetPath("moved-original.db"));
            File.Move(fixture.ReplayPath, workspace.GetPath("moved-original.toml"));
            Assert.AreEqual(180, ReadBmzChartScore(library).Score);
            Assert.AreSame(firstHistory, library.CaptureScoreSnapshotForView().PlayHistorySnapshot.Bmz);

            library.InitializeScoresOnly(null);
            BMSLibrary.ScoreSnapshot after = library.CaptureScoreSnapshotForView();
            Assert.IsTrue(after.SourceGeneration > before.SourceGeneration);
            Assert.AreEqual(alternateDb, after.ScoreDbPath);
            Assert.AreEqual(alternateDb, after.PlayHistorySnapshot.ScoreDbPath);
            Assert.AreEqual(170, ReadBmzChartScore(library).Score);
            BmzPlayHistoryReadResult? secondHistory = after.PlayHistorySnapshot.Bmz;
            Assert.IsNotNull(secondHistory);
            BmzPlayHistoryRecord changed = secondHistory.Rows.Single(row => row.HistoryId == 11);
            Assert.AreEqual(25, changed.PlayExscore);
            Assert.AreEqual(61, changed.PlaytimeSeconds);
            Assert.AreEqual(30, firstHistory.Rows.Single(row => row.HistoryId == 11).PlaytimeSeconds);
            Assert.AreEqual(originalConfig, File.ReadAllText(Path.Combine(fixture.DataDirectory, "config.toml")));
            Assert.IsFalse(File.Exists(fixture.ScoreDbPath));
            Assert.IsFalse(File.Exists(fixture.ReplayPath));
            Assert.AreEqual(0, dialogs.Messages.Count);
        }
        finally { library.RequestShutdown("bmz-history-profile-test"); }
    }

    private static BmsLibraryOptionsSnapshot CreateBmzOptions(BmzPlayHistoryTestFixture fixture) => new()
    {
        ScoreSource = ActiveScoreSource.Bmz,
        BmzDataDirectory = fixture.DataDirectory,
        BmzProfileId = BmzPlayHistoryTestFixture.ProfileId
    };

    private static TestBmsLibrary CreateBmzLibrary(TestWorkspace workspace, ApplicationDatabaseScope scope, RecordingDialogs dialogs,
        Func<BmsLibraryOptionsSnapshot> options)
        => new(scope, PlaylistTestFixture.CreateTempSongDbPath(scope, workspace.RootDirectory), null, null,
            fileMutationService: null, dialogService: dialogs, uiScheduler: new TestUiScheduler(() => null),
            optionsSnapshotProvider: options)
        { BmsCharts = [] };

    private static ChartScoreSnapshot ReadBmzChartScore(TestBmsLibrary library, string sha256 = BmzPlayHistoryTestFixture.ChartSha256)
        => library.ResolveChartScoreSnapshot(ChartFileKind.Bmson, "fixture.bmson", "11111111111111111111111111111111", sha256);

    /// <summary>設定済みLR2・beatorajaの初回SELECT失敗はFailedと対象pathを保持して一度案内し、通常一覧をNO PLAYへ投影します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void InitializeScoresOnly_InitialFailureReportsOnceAndProjectsNoPlay(bool beatoraja)
    {
        using var fixture = new ScoreFixture(beatoraja, empty: false);
        fixture.BreakScoreSelect();

        fixture.Library.InitializeScoresOnly(null);

        BMSLibrary.ScoreSnapshot snapshot = fixture.Library.GetScoreSnapshotForDiagnostics();
        Assert.AreEqual(ScoreTableLoadStatus.Failed, snapshot.LoadStatus);
        Assert.AreEqual(fixture.ScorePath, snapshot.ScoreDbPath);
        Assert.AreEqual(beatoraja ? ActiveScoreSource.Beatoraja : ActiveScoreSource.Lr2, snapshot.ActiveScoreSource);
        Assert.IsFalse(fixture.Library.ScoreSnapshotReady);
        Assert.AreEqual(1, fixture.Dialogs.Messages.Count);
        Assert.AreEqual(Resources.Error_RecommendationScoreReadFailed, fixture.Dialogs.Messages.Single().Message);
        Assert.AreEqual(0, fixture.Dialogs.SyncShowCount, "モデルは失敗の案内を同期の表示で要求せず、解放後に投函します。");
        fixture.AssertNoPlayProjection();
    }

    /// <summary>同種別の別pathへ切り替えた読取りが失敗しても旧DBの値を混ぜず、切替先の失敗状態と一度の案内を維持します。</summary>
    [TestMethod]
    public void InitializeScoresOnly_ChangedBeatorajaPathFailureDoesNotRetainOtherDatabase()
    {
        using var fixture = new ScoreFixture(beatoraja: true, empty: false);
        fixture.Library.InitializeScoresOnly(null);
        Assert.AreEqual(20, fixture.Lookup().Score);
        fixture.SelectBrokenBeatorajaDatabase();

        fixture.Library.InitializeScoresOnly(null);

        BMSLibrary.ScoreSnapshot snapshot = fixture.Library.GetScoreSnapshotForDiagnostics();
        Assert.AreEqual(ScoreTableLoadStatus.Failed, snapshot.LoadStatus);
        Assert.AreEqual(fixture.ScorePath, snapshot.ScoreDbPath);
        Assert.AreEqual(ActiveScoreSource.Beatoraja, snapshot.ActiveScoreSource);
        Assert.IsFalse(fixture.Library.ScoreSnapshotReady);
        Assert.AreEqual(0, snapshot.Scores.Count);
        Assert.AreEqual(0, snapshot.ScoresBySha256.Count);
        Assert.AreEqual(1, fixture.Dialogs.Messages.Count);
        fixture.AssertNoPlayProjection();
    }

    /// <summary>LR2・beatorajaの未設定と正常空は失敗通知を出さず、NotConfiguredとLoadedを区別して通常一覧をNO PLAYへ投影します。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void InitializeScoresOnly_UnconfiguredAndEmptyDoNotReportFailure(bool beatoraja, bool configured)
    {
        using var fixture = new ScoreFixture(beatoraja, empty: true, configured: configured);

        fixture.Library.InitializeScoresOnly(null);

        Assert.AreEqual(configured ? ScoreTableLoadStatus.Loaded : ScoreTableLoadStatus.NotConfigured,
            fixture.Library.GetScoreSnapshotForDiagnostics().LoadStatus);
        Assert.AreEqual(configured, fixture.Library.ScoreSnapshotReady);
        Assert.AreEqual(0, fixture.Dialogs.Messages.Count);
        fixture.AssertNoPlayProjection();
    }

    /// <summary>同じLR2・beatoraja DBのSELECT失敗は旧成績を流用せず、一度警告してNO PLAYへ投影します。障害を除いた次の正常空を採用します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void InitializeScoresOnly_FailedReloadDropsOldResultAndNextSuccessAdoptsEmpty(bool beatoraja)
    {
        using var fixture = new ScoreFixture(beatoraja, empty: false);
        fixture.Library.InitializeScoresOnly(null);
        Assert.AreEqual(20, fixture.Lookup().Score);
        fixture.BreakScoreSelect();

        fixture.Library.InitializeScoresOnly(null);

        BMSLibrary.ScoreSnapshot failed = fixture.Library.GetScoreSnapshotForDiagnostics();
        Assert.AreEqual(ScoreTableLoadStatus.Failed, failed.LoadStatus);
        Assert.AreEqual(fixture.ScorePath, failed.ScoreDbPath);
        Assert.AreEqual(beatoraja ? ActiveScoreSource.Beatoraja : ActiveScoreSource.Lr2, failed.ActiveScoreSource);
        Assert.IsFalse(fixture.Library.ScoreSnapshotReady);
        Assert.AreEqual(1, fixture.Dialogs.Messages.Count);
        fixture.AssertNoPlayProjection();

        fixture.RestoreEmptyScoreTable();
        fixture.Library.InitializeScoresOnly(null);

        Assert.AreEqual(ScoreTableLoadStatus.Loaded, fixture.Library.GetScoreSnapshotForDiagnostics().LoadStatus);
        Assert.IsTrue(fixture.Library.ScoreSnapshotReady);
        fixture.AssertNoPlayProjection();
        Assert.AreEqual(1, fixture.Dialogs.Messages.Count);
    }

    /// <summary>実再読込みの失敗案内は非成功の投影とともに、親Lと初期化排他の解放後に既存警告文言で一度届きます。</summary>
    [TestMethod]
    public void InitializeScoresOnly_FailedReloadReportsAfterAdmissionAndInitializationLocksAreReleased()
    {
        using var fixture = new ScoreFixture(beatoraja: false, empty: false);
        fixture.Library.InitializeScoresOnly(null);
        fixture.BreakScoreSelect();
        var observations = new List<(bool AdmissionFree, bool LocksFree, bool Ready, int? Score)>();
        fixture.Dialogs.Observe = () =>
        {
            bool admitted = fixture.Library.OperationAdmission.TryEnter(out IDisposable lease);
            lease?.Dispose();
            observations.Add((admitted, !fixture.Library.IsWriteLockHeldInitializeAll && !fixture.Library.IsWriteLockHeldInitializeMin,
                fixture.Library.ScoreSnapshotReady, fixture.Lookup().Score));
        };

        fixture.Library.InitializeScoresOnly(null);

        Assert.AreEqual(1, observations.Count);
        Assert.AreEqual((true, true, false, (int?)null), observations.Single());
        Assert.AreEqual((Resources.Error_RecommendationScoreReadFailed, Resources.MessageBoxTitle_Warning,
            UiDialogButton.OK, UiDialogIcon.Exclamation), fixture.Dialogs.Messages.Single());
        Assert.AreEqual(0, fixture.Dialogs.SyncShowCount, "モデルは失敗の案内を同期の表示で要求しません。");
    }

    /// <summary>再読込み失敗は公開済みの成績を外し、一回のsnapshot公開と一度の案内で非成功を投影します。</summary>
    [TestMethod]
    public void InitializeScoresOnly_FailedReloadClearsPreviousScoresWithOnePublication()
    {
        using var fixture = new ScoreFixture(beatoraja: false, empty: false);
        fixture.Library.InitializeScoresOnly(null);
        Assert.AreEqual(1, fixture.Library.GetBMSScores().Count);
        BMSLibrary.ScoreSnapshot previous = fixture.Library.GetScoreSnapshotForDiagnostics();
        fixture.BreakScoreSelect();
        int publications = 0;
        System.ComponentModel.PropertyChangedEventHandler record = ScoreSnapshotTestSupport.CreateChangeHandler(fixture.Library, _ => publications++);
        fixture.Library.PropertyChanged += record;
        try
        {
            fixture.Library.InitializeScoresOnly(null);
            Assert.AreEqual(0, fixture.Library.GetBMSScores().Count);
            Assert.AreEqual(previous.Version + 1, fixture.Library.ScoreSnapshotVersion);
            Assert.IsFalse(fixture.Library.ScoreSnapshotReady);
            fixture.AssertNoPlayProjection();
            Assert.AreEqual(1, publications);
            Assert.AreEqual(1, fixture.Dialogs.Messages.Count);
        }
        finally { fixture.Library.PropertyChanged -= record; }
    }

    /// <summary>通常成績の失敗と履歴の利用可否を独立して採用し、失敗も次の許可取得まで固定します。</summary>
    [TestMethod]
    public void InitializeScoresOnly_BeatorajaScoreFailureKeepsHistoryAndHistoryFailureKeepsScore()
    {
        using var fixture = new ScoreFixture(beatoraja: true, empty: false);
        fixture.CreateHistory();
        fixture.BreakScoreSelect();
        fixture.Library.InitializeScoresOnly(null);
        BMSLibrary.ScoreSnapshot scoreFailed = fixture.Library.CaptureScoreSnapshotForView();
        Assert.AreEqual(ScoreTableLoadStatus.Failed, scoreFailed.LoadStatus);
        Assert.IsFalse(scoreFailed.PlayHistorySnapshot.Beatoraja.HasErrors);
        Assert.AreEqual(1, scoreFailed.PlayHistorySnapshot.Beatoraja.Rows.Count);
        Assert.IsFalse(scoreFailed.PlayHistorySnapshot.Beatoraja.PlayerSnapshotsAvailable);

        fixture.RestoreEmptyScoreTable();
        fixture.BreakHistory();
        fixture.Library.InitializeScoresOnly(null);
        BMSLibrary.ScoreSnapshot historyFailed = fixture.Library.CaptureScoreSnapshotForView();
        Assert.AreEqual(ScoreTableLoadStatus.Loaded, historyFailed.LoadStatus);
        Assert.IsTrue(historyFailed.PlayHistorySnapshot.Beatoraja.Diagnostics.Any(diagnostic => diagnostic.Code == "play_history_beatoraja_scorelog_missing"));
        Assert.AreEqual(Lr2PlayHistorySchemaStatus.Unreadable, historyFailed.PlayHistorySnapshot.Beatoraja.SchemaStatus);
        Assert.AreEqual(1, fixture.Dialogs.Messages.Count);
        fixture.CreateHistory();
        Assert.AreSame(historyFailed.PlayHistorySnapshot, fixture.Library.CaptureScoreSnapshotForView().PlayHistorySnapshot);
        fixture.Library.InitializeScoresOnly(null);
        Assert.AreEqual(1, fixture.Library.CaptureScoreSnapshotForView().PlayHistorySnapshot.Beatoraja.Rows.Count);
        Assert.IsFalse(fixture.Library.CaptureScoreSnapshotForView().PlayHistorySnapshot.Beatoraja.HasErrors);
    }

    /// <summary>IR・順位後続を無効にした条件で、起動が通常成績・全履歴を先行取得し、全再初期化本体はカタログ更新後も外部DBを再取得せず取得組・版を保持します。</summary>
    [TestMethod]
    public async Task InitializeStartup_AcquiresHistoryBeforeViewAndFullReinitializeKeepsCapturedBatch()
    {
        using var fixture = new ScoreFixture(beatoraja: true, empty: false);
        fixture.CreateHistory();
        fixture.Library.InitializeStartup(null);
        BMSLibrary.ScoreSnapshot startup = fixture.Library.CaptureScoreSnapshotForView();
        Assert.IsNotNull(startup);
        Assert.AreEqual(ScoreTableLoadStatus.Loaded, startup.LoadStatus);
        Assert.AreEqual(1, startup.PlayHistorySnapshot.Beatoraja.Rows.Count);
        Assert.AreEqual(100, startup.PlayHistorySnapshot.Beatoraja.Rows.Single().notes);
        await fixture.CompleteBackgroundWorkAsync();
        fixture.Library.BmsCharts = [ChartTestValues.Empty() with { Path = "different.bms", Md5 = new string('a', 32) }];
        Assert.AreEqual("different.bms", fixture.Library.BmsCharts.Single().Path);
        Assert.AreSame(startup.PlayHistorySnapshot, fixture.Library.CaptureScoreSnapshotForView().PlayHistorySnapshot);
        File.Move(fixture.ScorePath, fixture.ScorePath + ".moved");
        fixture.BreakHistory();
        int beforeFullNotification = fixture.Library.NormalLibraryRefreshNotificationVersion;
        int scoreNotifications = 0;
        System.ComponentModel.PropertyChangedEventHandler scoreNotification = (_, args) =>
        {
            if (args.PropertyName is nameof(BMSLibrary.ScoreSnapshotVersion) or nameof(BMSLibrary.ScoreSnapshotReady)) { scoreNotifications++; }
        };
        fixture.Library.PropertyChanged += scoreNotification;
        try
        {
            fixture.Library.Reinitialize();
            await fixture.CompleteBackgroundWorkAsync();
        }
        finally { fixture.Library.PropertyChanged -= scoreNotification; }
        // 仮のカタログ行は保存済みの空目録と走査結果で置き換わり、再初期化そのものの省略と区別します。
        Assert.AreEqual(0, fixture.Library.BmsCharts.Count);
        Assert.AreEqual(0, fixture.Library.GetNormalLibraryRefreshNotificationsAfter(beforeFullNotification).ScoreChanges.Count);
        Assert.AreEqual(0, scoreNotifications);
        BMSLibrary.ScoreSnapshot reinitialized = fixture.Library.CaptureScoreSnapshotForView();
        Assert.AreEqual(startup.Version, fixture.Library.ScoreSnapshotVersion);
        Assert.AreEqual(startup.Version, reinitialized.Version);
        Assert.AreSame(startup.PlayHistorySnapshot, reinitialized.PlayHistorySnapshot);
        Assert.AreEqual(startup.SourceGeneration, reinitialized.SourceGeneration);
        Assert.AreEqual(20, fixture.Lookup().Score);
        Assert.AreEqual(100, reinitialized.PlayHistorySnapshot.Beatoraja.Rows.Single().notes);
        Assert.AreEqual(0, fixture.Dialogs.Messages.Count);
    }

    private sealed class ScoreFixture : IDisposable
    {
        private readonly ApplicationDatabaseScope databaseScope = new();
        private const string Md5 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        private const string Sha256 = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        private readonly TestWorkspace workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        private string root => workspace.RootDirectory;
        private string scorePath;
        private readonly bool beatoraja;
        private readonly ConcurrentQueue<Func<Task>> backgroundWork = new();
        private BmsLibraryOptionsSnapshot options;
        internal TestBmsLibrary Library { get; }
        internal string ScorePath => scorePath;
        internal RecordingDialogs Dialogs { get; } = new();

        internal ScoreFixture(bool beatoraja, bool empty, bool configured = true)
        {
            try
            {
                this.beatoraja = beatoraja;
                Directory.CreateDirectory(root);
                string songPath = Path.Combine(root, "song.db");
                scorePath = Path.Combine(root, "score.db");
                using (LR2SongDBExtended db = databaseScope.OpenSongWrite(songPath)) { db.CreateTable<LR2SongDB.song>(); }
                using (SQLiteConnectionEx db = databaseScope.OpenProviderConnection(scorePath))
                {
                    if (beatoraja)
                    {
                        db.Execute("CREATE TABLE score (sha256 TEXT, mode INTEGER, clear INTEGER, epg INTEGER, lpg INTEGER, egr INTEGER, lgr INTEGER, notes INTEGER, combo INTEGER, minbp INTEGER, playcount INTEGER, clearcount INTEGER)");
                        if (!empty) { db.Execute("INSERT INTO score VALUES (?, 0, 4, 10, 0, 0, 0, 100, 10, 1, 1, 1)", Sha256); }
                    }
                    else
                    {
                        db.CreateTable<LR2ScoreDB.player>();
                        db.CreateTable<LR2ScoreDB.score>();
                        if (!empty) { db.Insert(new LR2ScoreDB.score { hash = Md5, perfect = 10, totalnotes = 100 }); }
                    }
                }
                options = new BmsLibraryOptionsSnapshot { ScoreSource = beatoraja ? ActiveScoreSource.Beatoraja : ActiveScoreSource.Lr2, BeatorajaScoreDbPath = configured ? scorePath : string.Empty };
                Library = new TestBmsLibrary(databaseScope, songPath, null, beatoraja || !configured ? null : scorePath,
                    fileMutationService: null, dialogService: Dialogs,
                    uiScheduler: new TestUiScheduler(() => null), optionsSnapshotProvider: () => options)
                { BmsCharts = [] };
                Library.StartupBackgroundTaskScheduler = (_, _, _, work) =>
                {
                    backgroundWork.Enqueue(work);
                    return true;
                };
            }
            catch
            {
                workspace.Dispose();
                throw;
            }
        }

        /// <summary>起動の後続workerを順に実行し、終端後に次の明示操作へ進めます。Taskを捨てて受付拒否を避けません。</summary>
        internal async Task CompleteBackgroundWorkAsync()
        {
            while (backgroundWork.TryDequeue(out Func<Task>? work)) { await work(); }
        }

        internal ChartScoreSnapshot Lookup() => Library.ResolveChartScoreSnapshot(ChartFileKind.Bms, "retained.bms", Md5, Sha256);

        internal void AssertNoPlayProjection()
        {
            var chart = new ChartFile(ChartFileKind.Bms, "retained.bms", Md5, Sha256,
                "Title", "Title", "Artist", "Genre", "Folder", string.Empty, string.Empty, null, null, null);
            var row = LibraryChartRow.FromChartFile(chart);
            row.SetScoreProjectionProvider(current => Library.ResolveChartScoreSnapshot(current.Kind, current.Path, current.Md5, current.Sha256),
                () => Library.ScoreSnapshotVersion);
            Assert.AreEqual(ClearType.NO_PLAY, row.Chart.Score.Clear);
            Assert.IsNull(row.Chart.Score.Score);
            Assert.IsNull(Lookup().Score);
        }

        internal void CreateHistory()
        {
            using SQLiteConnectionEx db = databaseScope.OpenProviderConnection(Path.Combine(root, "scorelog.db"));
            db.Execute("CREATE TABLE scorelog (sha256 TEXT, mode INTEGER, clear INTEGER, oldclear INTEGER, score INTEGER, oldscore INTEGER, combo INTEGER, oldcombo INTEGER, minbp INTEGER, oldminbp INTEGER, date INTEGER)");
            db.Execute("INSERT INTO scorelog VALUES (?, 0, 5, 4, 20, 10, 0, 0, 0, 1, 1000)", Sha256);
        }

        internal void BreakHistory() => File.Delete(Path.Combine(root, "scorelog.db"));

        internal void SelectBrokenBeatorajaDatabase()
        {
            scorePath = Path.Combine(root, "other-score.db");
            using (SQLiteConnectionEx db = databaseScope.OpenProviderConnection(scorePath)) { db.Execute("CREATE TABLE unrelated (id INTEGER)"); }
            options = new BmsLibraryOptionsSnapshot { ScoreSource = ActiveScoreSource.Beatoraja, BeatorajaScoreDbPath = scorePath };
        }

        internal void BreakScoreSelect()
        {
            using SQLiteConnectionEx db = databaseScope.OpenProviderConnection(scorePath);
            db.Execute("ALTER TABLE score RENAME TO retained_score");
            // 本番と同じ対象SELECTが実際に失敗する状態を確認し、単なる正常空を故障入力にしません。
            if (beatoraja) { Assert.ThrowsExactly<SQLiteException>(() => new BeatorajaScoreDbLoader(databaseScope).LoadModeZeroScores(scorePath)); }
            else
            {
                using LR2ScoreDBExtended read = databaseScope.OpenScoreReadOnly(scorePath);
                Assert.ThrowsExactly<SQLiteException>(() => read.Table<BMSScore>().ToList());
            }
        }

        internal void RestoreEmptyScoreTable()
        {
            using SQLiteConnectionEx db = databaseScope.OpenProviderConnection(scorePath);
            db.Execute("ALTER TABLE retained_score RENAME TO score");
            db.Execute("DELETE FROM score");
        }

        public void Dispose()
        {
            Library.RequestShutdown("saved-score-fixture-cleanup");
            workspace.Dispose();
        }
    }

    /// <summary>モデルが待たずに投函した通知を <see cref="Messages"/> へ、同期の表示を <see cref="SyncShowCount"/> へ分けて記録します。</summary>
    private sealed class RecordingDialogs : IBmsLibraryDialogService
    {
        internal List<(string Message, string Caption, UiDialogButton Button, UiDialogIcon Icon)> Messages { get; } = [];
        internal int SyncShowCount { get; private set; }
        internal Action? Observe { get; set; }
        public UiDialogDefaultResult Confirm(string messageBoxText, string caption, UiDialogButton button, UiDialogIcon icon,
            UiDialogDefaultResult defaultResult = UiDialogDefaultResult.None)
        {
            SyncShowCount++;
            return UiDialogDefaultResult.OK;
        }

        public void Post(IReadOnlyList<BMSLibrary.OperationDialogMessage> messages, Func<bool> shouldSuppress)
        {
            foreach (BMSLibrary.OperationDialogMessage message in messages)
            {
                Messages.Add((message.MessageBoxText, message.Caption, message.Button, message.Icon));
                Observe?.Invoke();
            }
        }
    }
}
