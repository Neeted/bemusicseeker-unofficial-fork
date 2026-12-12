using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Components.BmzPlayHistoryTestFixture;

namespace BeMusicSeeker.Tests;

/// <summary>BMZの保存形式から実取得・期間・行検索を通し、一覧と統計の対象の差を検証します。</summary>
[TestClass]
public sealed class BmzPlayHistoryTests
{
    /// <summary>同期取得と日付・検索・表示先の変更を通し、同秒の行、日境界、コース、外部累計の二重加算を検出します。</summary>
    [TestMethod]
    public void AcquiredHistory_ProjectsPeriodRowsAndProfileTotalsAfterFilesAreMoved()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var fixture = new BmzPlayHistoryTestFixture(workspace);
        var scope = new ApplicationDatabaseScope();
        string songDbPath = PlaylistTestFixture.CreateTempSongDbPath(scope, workspace.RootDirectory);
        var options = new BmsLibraryOptionsSnapshot
        {
            ScoreSource = ActiveScoreSource.Bmz,
            BmzDataDirectory = fixture.DataDirectory,
            BmzProfileId = ProfileId
        };
        var library = new TestBmsLibrary(scope, songDbPath, null, null, fileMutationService: null,
            dialogService: new BmsLibraryInitializationTestSupport.RecordingDialogService(),
            uiScheduler: new TestUiScheduler(() => null), optionsSnapshotProvider: () => options)
        {
            BmsCharts = []
        };
        try
        {
            var playlist = new TestBmsPlaylist(scope, songDbPath);
            byte[] scoreBefore = File.ReadAllBytes(fixture.ScoreDbPath);
            byte[] libraryBefore = File.ReadAllBytes(fixture.LibraryDbPath);
            byte[] replayBefore = File.ReadAllBytes(fixture.ReplayPath);
            string[] filesBefore = Directory.GetFiles(fixture.DataDirectory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();

            library.InitializeScoresOnly(null);

            BMSLibrary.ScoreSnapshot acquired = library.CaptureScoreSnapshotForView();
            Assert.AreEqual(ScoreTableLoadStatus.Loaded, acquired.LoadStatus);
            Assert.AreEqual(ActiveScoreSource.Bmz, acquired.ActiveScoreSource);
            BmzPlayHistoryReadResult? history = acquired.PlayHistorySnapshot.Bmz;
            Assert.IsNotNull(history);
            Assert.AreEqual(Lr2PlayHistorySchemaStatus.Installed, history.SchemaStatus);
            Assert.AreEqual(fixture.ScoreDbPath, history.SourceProfile.SourcePath);
            Assert.IsFalse(history.Diagnostics.Any(diagnostic => diagnostic.IsUnexpectedFailure));
            BmzPlayHistoryStatistics? statistics = history.Statistics;
            Assert.IsNotNull(statistics);
            Assert.AreEqual<(long?, long?, long?)>((59, 840, 1430), statistics.GetTotals(null, null));
            Assert.AreEqual<(long?, long?, long?)>((1, 1, 61), statistics.GetTotals(DayStartEpochSeconds - 86_400, DayStartEpochSeconds));
            Assert.AreEqual<(long?, long?, long?)>((1, 2, 61), statistics.GetTotals(DayEndEpochSeconds, DayEndEpochSeconds + 86_400));

            CollectionAssert.AreEqual(scoreBefore, File.ReadAllBytes(fixture.ScoreDbPath));
            CollectionAssert.AreEqual(libraryBefore, File.ReadAllBytes(fixture.LibraryDbPath));
            CollectionAssert.AreEqual(replayBefore, File.ReadAllBytes(fixture.ReplayPath));
            CollectionAssert.AreEqual(filesBefore, Directory.GetFiles(fixture.DataDirectory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray());
            File.Move(fixture.ScoreDbPath, workspace.GetPath("moved-score.db"));
            File.Move(fixture.ReplayPath, workspace.GetPath("moved-replay.toml"));

            var owner = new PlayHistoryWorkflowOwner();
            var period = PlayHistoryPeriodRequest.CreateDay(2026, 11, 26, Zone);
            var source = PlayHistoryReadSourceContext.FromSnapshot(acquired);
            PlayHistoryViewState all = Build();
            AssertDayCards(all, "1");
            CollectionAssert.AreEqual(new long[] { 11, 12, 13, 14 }, all.ProjectedRows.Select(row => row.HistoryId).Order().ToArray());

            BmzPlayHistoryRecord first = history.Rows.Single(row => row.HistoryId == 11);
            BmzPlayHistoryRecord second = history.Rows.Single(row => row.HistoryId == 12);
            Assert.AreEqual(DayStartEpochSeconds, first.PlayedAt);
            Assert.AreEqual(first.PlayedAt, second.PlayedAt);
            Assert.AreEqual(ChartSha256, first.Sha256);
            Assert.AreEqual(first.Sha256, second.Sha256);
            Assert.AreEqual((3, 7, 11, 15, 19, 23), (first.Perfect, first.Great, first.Good, first.Bad, first.Poor, first.EmptyPoor));
            Assert.AreEqual(120, first.ScoredNotes);
            Assert.AreEqual(30, first.PlaytimeSeconds);
            Assert.AreEqual(61, second.PlaytimeSeconds);
            Assert.AreEqual(ClearType.FAILED, second.PlayClear);
            Assert.IsNull(second.NewExscore);
            Assert.IsNull(second.NewClear);
            Assert.IsNull(second.NewBp);
            Assert.IsNull(second.NewCombo);
            BmzPlayHistoryRecord battle = history.Rows.Single(row => row.HistoryId == 13);
            Assert.AreEqual(10, battle.PlaytimeSeconds);
            StringAssert.Contains(battle.Option, "Dx");
            StringAssert.Contains(battle.Option, "Battle");
            Assert.IsNull(history.Rows.Single(row => row.HistoryId == 14).PlaytimeSeconds);

            PlayHistoryViewState searched = Build(keyword: "sha256:" + MissingChartSha256);
            PlayHistoryRow missing = searched.ProjectedRows.Single();
            Assert.AreEqual(14L, missing.HistoryId);
            Assert.IsNull(missing.ResolvedChart);
            AssertDayCards(searched, "0");

            var table = new BMSTable
            {
                playlist_id = 10,
                name = "Timed BMZ charts",
                entries = [new BMSTableEntry { playlist_id = 10, sha256 = ChartSha256 }]
            };
            playlist.BMSTables = [table];
            PlayHistoryViewState targeted = Build(PlayHistoryDisplayTargetItem.FromPlaylist(table));
            CollectionAssert.AreEqual(new long[] { 11, 12, 13 }, targeted.ProjectedRows.Select(row => row.HistoryId).Order().ToArray());
            AssertDayCards(targeted, "1");

            PlayHistoryViewState allTime = Build(requestedPeriod: PlayHistoryPeriodRequest.All());
            Assert.AreEqual("59", CardValue(allTime, Resources.Play_history_summary_play_count));
            Assert.AreEqual("840", CardValue(allTime, Resources.Play_history_summary_judge_count));
            Assert.AreEqual("23:50", CardValue(allTime, Resources.Play_history_summary_playtime));
            Assert.AreSame(history, library.CaptureScoreSnapshotForView().PlayHistorySnapshot.Bmz);
            Assert.IsFalse(File.Exists(fixture.ScoreDbPath));
            Assert.IsFalse(File.Exists(fixture.ReplayPath));

            PlayHistoryViewState Build(PlayHistoryDisplayTargetItem? target = null, string keyword = "", PlayHistoryPeriodRequest? requestedPeriod = null)
            {
                target ??= PlayHistoryDisplayTargetItem.All;
                long targetRevision = owner.AdvanceDisplayTargetRevision(target.Identity);
                PlayHistoryViewRequest request = owner.BeginRequest(requestedPeriod ?? period, keyword, target.Identity, targetRevision);
                PlayHistoryReadWorkflowResult result = owner.BuildReadView(new PlayHistoryReadWorkflowRequest(
                    request, source, keyword, target, summaryFilterTexts: null), library, playlist);
                Assert.IsTrue(result.Built);
                Assert.AreEqual(PlayHistoryProvider.Bmz, result.Presentation.State.Provider);
                return result.Presentation.State;
            }
        }
        finally { library.RequestShutdown("bmz-history-projection-test"); }
    }

    /// <summary>曲長のない旧FAILEDで時間を欠損とし、明示中断0秒と空期間0秒から区別します。</summary>
    [TestMethod]
    public void Read_SeparatesUnknownDurationFromRecordedZeroAndNoPlays()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var fixture = new BmzPlayHistoryTestFixture(workspace);
        var scope = new ApplicationDatabaseScope();
        var reader = new BmzPlayHistoryReader(scope);
        long playedAt = DayStartEpochSeconds + 90;

        // この期間の旧FAILEDには、譜面情報も終了時刻もありません。
        BmzPlayHistoryStatistics? first = reader.Read(null, fixture.ScoreDbPath).Statistics;
        Assert.IsNotNull(first);
        Assert.AreEqual<(long?, long?, long?)>((1, 3, null), first.GetTotals(playedAt, playedAt + 1));
        Assert.AreEqual<(long?, long?, long?)>((0, 0, 0), first.GetTotals(playedAt + 1, playedAt + 2));

        using (SQLiteConnectionEx db = scope.OpenProviderConnection(fixture.ScoreDbPath))
        {
            db.Execute("""
                INSERT INTO score_kaleid_plays (score_history_id, evidence_json)
                VALUES (14, '{"ended_at":0,"manually_stopped":true,"finished_early":false}')
                """);
        }
        BmzPlayHistoryReadResult second = reader.Read(null, fixture.ScoreDbPath);
        Assert.AreEqual(0, second.Rows.Single(row => row.HistoryId == 14).PlaytimeSeconds);
        Assert.IsNotNull(second.Statistics);
        Assert.AreEqual<(long?, long?, long?)>((1, 3, 0), second.Statistics.GetTotals(playedAt, playedAt + 1));
    }

    private static void AssertDayCards(PlayHistoryViewState state, string scoreUpdates)
    {
        Assert.AreEqual("8", CardValue(state, Resources.Play_history_summary_play_count));
        Assert.AreEqual("163", CardValue(state, Resources.Play_history_summary_judge_count));
        Assert.AreEqual("2:28", CardValue(state, Resources.Play_history_summary_playtime));
        Assert.AreEqual(scoreUpdates, CardValue(state, Resources.Play_history_summary_score_update));
    }

    private static string CardValue(PlayHistoryViewState state, string label)
    {
        var summary = PlayHistoryPeriodSummary.FromRows(state.ProjectedRows, state.SummaryOverride);
        return PlayHistoryPresentationState.CreateSummaryCards(summary, state.Provider).Single(card => card.Label == label).Value;
    }
}
