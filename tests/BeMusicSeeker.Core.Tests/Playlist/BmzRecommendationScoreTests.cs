using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;

namespace BeMusicSeeker.Tests;

/// <summary>プレイリストの推薦がBMZの通常成績だけを読み直す境界を確認します。</summary>
[TestClass]
public sealed class BmzRecommendationScoreTests
{
    /// <summary>推薦対象のMD5を所持譜面または保存済み譜面詳細のSHA-256に対応付けます。DB更新後は新しいランプを返し、先の推薦結果と通常表示用の公開版・履歴を維持します。</summary>
    [TestMethod]
    public async Task ReadRecommendationScoresAsync_ReadsCurrentBmzLampsWithoutPublishingScoresOrHistory()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var data = new BmzScoreTestData(workspace);
        var databaseScope = new ApplicationDatabaseScope();
        string songPath = PlaylistTestFixture.CreateTempSongDbPath(databaseScope, workspace.RootDirectory);
        WalkureModelEntry[] entries = WalkureRecommendationModel.Bundled.Entries.Where(entry => !entry.IsCourse).Take(2).ToArray();
        string ownedMd5 = entries[0].Md5;
        string savedMd5 = entries[1].Md5;
        using (LR2SongDBExtended db = databaseScope.OpenSongWrite(songPath))
        {
            db.CreateTable<LR2SongDBExtended.chart_info>();
            db.Insert(ChartInfoStorageMapping.ToStorage(new ChartDetails
            {
                md5 = savedMd5,
                sha256 = BmzScoreTestData.LampOnlySha256
            }), typeof(LR2SongDBExtended.chart_info));
        }

        var options = new BmsLibraryOptionsSnapshot
        {
            ScoreSource = ActiveScoreSource.Bmz,
            BmzDataDirectory = data.DataDirectory,
            BmzProfileId = BmzScoreTestData.ProfileId
        };
        var library = new TestBmsLibrary(databaseScope, songPath, getLR2Config: null, _lr2ScoreDB: null,
            fileMutationService: null, dialogService: new UnexpectedBmsLibraryDialogService(),
            uiScheduler: new TestUiScheduler(() => null), optionsSnapshotProvider: () => options);
        try
        {
            ChartFile chart = ChartTestValues.Empty(ChartFileKind.Bmson) with
            {
                Path = workspace.GetPath("owned.bmson"),
                Md5 = ownedMd5,
                Sha256 = BmzScoreTestData.ChartSha256
            };
            library.BmsonCharts = [chart];
            library.InitializeScoresOnly(null);
            BMSLibrary.ScoreSnapshot before = library.CaptureScoreSnapshotForView();
            Assert.IsNotNull(before);
            Assert.IsNotNull(before.PlayHistorySnapshot);
            int version = before.Version;
            long generation = before.SourceGeneration;
            ScorePlayHistorySnapshot history = before.PlayHistorySnapshot;
            Assert.AreEqual(ClearType.HARD, library.ResolveChartScoreSnapshot(chart.Kind, chart.Path, chart.Md5, chart.Sha256).Clear);

            var binding = new BmsPlaylistLibraryBindings(library);
            WalkureScoreInput first = await binding.ReadRecommendationScoresAsync(CancellationToken.None);
            Assert.AreEqual(ScoreTableLoadStatus.Loaded, first.Status, first.FailureMessage);
            Assert.AreEqual(WalkureLamp.Hard, first.Scores[ownedMd5]);
            Assert.AreEqual(WalkureLamp.Easy, first.Scores[savedMd5]);

            using (SQLiteConnectionEx db = databaseScope.OpenProviderConnection(data.ScoreDbPath))
            {
                const string updateLamp = """
                    UPDATE score_best SET clear_type = 'FullCombo'
                    WHERE chart_sha256 = ? AND ln_policy = 'AutoCn' AND rule_mode = 'Beatoraja' AND double_option = 'Off'
                    """;
                Assert.AreEqual(1, db.Execute(updateLamp, BmzScoreTestData.ChartSha256));
            }

            WalkureScoreInput next = await binding.ReadRecommendationScoresAsync(CancellationToken.None);

            Assert.AreEqual(ScoreTableLoadStatus.Loaded, next.Status, next.FailureMessage);
            Assert.AreEqual(WalkureLamp.FullCombo, next.Scores[ownedMd5]);
            Assert.AreEqual(WalkureLamp.Easy, next.Scores[savedMd5]);
            Assert.AreEqual(WalkureLamp.Hard, first.Scores[ownedMd5]);
            BMSLibrary.ScoreSnapshot after = library.CaptureScoreSnapshotForView();
            Assert.IsNotNull(after);
            Assert.AreEqual(version, library.ScoreSnapshotVersion);
            Assert.AreEqual(generation, after.SourceGeneration);
            Assert.AreSame(history, after.PlayHistorySnapshot);
            Assert.AreEqual(ClearType.HARD, library.ResolveChartScoreSnapshot(chart.Kind, chart.Path, chart.Md5, chart.Sha256).Clear);
            Assert.AreEqual(0, databaseScope.ActiveConnectionCount);
            Assert.AreEqual(0, databaseScope.SqliteCloseFailureCount);
        }
        finally { library.RequestShutdown("bmz-recommendation-score-test"); }
    }
}
