using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;

namespace BeMusicSeeker.TestSupport.Components;

/// <summary>実起動と終了のテストで、同じ順位XML・ローカルDB・順位workerの観測を使います。</summary>
internal static class IrStartupTestSupport
{
    internal sealed class StartupFixture : IAsyncDisposable
    {
        internal const string RankingTaskName = "ranking_refresh_deferred";
        internal const int PlayerId = 123;
        internal const string Hash = "abcdefabcdefabcdefabcdefabcdefab";
        internal const string CacheHash = "cccccccccccccccccccccccccccccccc";
        internal static readonly DateTime XmlUpdate = new(2026, 10, 10, 12, 0, 0);
        private const string ScorePlayerKey = "ir-startup";
        private readonly TestWorkspace workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        private readonly ApplicationDatabaseScope databaseScope;
        private readonly BmsLibraryDbGateway gateway;
        private readonly string scorePath;
        private readonly string irDirectory;
        private readonly ConcurrentBag<Task> scheduledWorkers = [];
        private readonly ConcurrentQueue<(string Status, bool Failed)> rankingReports = new();
        private readonly TaskCompletionSource<int> firstRankingStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource releaseFirstRanking = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>旧本人IRテーブルのない専有DBと順位XMLで実起動を準備し、順位workerの初回開始を制御できます。</summary>
        internal StartupFixture(ApplicationDatabaseScope databaseScope, ChartFileOperationSynchronizer? operationAdmission = null,
            IBmsLibraryDialogService? dialogService = null)
        {
            this.databaseScope = databaseScope;
            try
            {
                string root = workspace.RootDirectory;
                SongDbPath = Path.Combine(root, "song.db");
                string databaseDirectory = Directory.CreateDirectory(Path.Combine(root, "LR2files", "Database")).FullName;
                scorePath = Path.Combine(databaseDirectory, "score.db");
                using (LR2SongDBExtended db = databaseScope.OpenSongWrite(SongDbPath))
                {
                    db.RunInTransaction(() =>
                    {
                        db.CreateTable<LR2SongDB.song>();
                        db.CreateTable<LR2SongDB.folder>();
                        db.CreateTable<LR2SongDBExtended.install>();
                        db.Insert(new LR2SongDB.song { hash = Hash, path = Path.Combine(root, "owned.bms"), title = "Owned chart" });
                        db.Insert(new LR2SongDB.song { hash = CacheHash, path = Path.Combine(root, "new-cache.bms"), title = "New cache chart" });
                    });
                }
                using (LR2ScoreDBExtended db = databaseScope.OpenScoreWrite(scorePath))
                {
                    db.RunInTransaction(() =>
                    {
                        db.CreateTable<LR2ScoreDB.player>();
                        db.CreateTable<LR2ScoreDB.score>();
                        db.Insert(new LR2ScoreDB.player { id = ScorePlayerKey, irid = PlayerId });
                        db.Insert(new LR2ScoreDB.score
                        {
                            hash = Hash,
                            perfect = 450,
                            great = 100,
                            totalnotes = 650,
                            rate = 76,
                            rank = RankType.A,
                            clear = ClearType.HARD
                        });
                    });
                }
                gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), SongDbPath, scorePath);
                irDirectory = Directory.CreateDirectory(Path.Combine(root, "Ir")).FullName;
                WriteRankingXml(Hash, XmlUpdate, (PlayerId, 800, 200));
                WriteRankingXml(CacheHash, XmlUpdate, (PlayerId, 800, 200));
                var options = new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = true,
                    LR2RootPath = root,
                    UpdateLr2IrRankingCacheOnStartup = true,
                    PendingInstallEstimateMaxParallelPackages = 1
                };
                var lr2Owner = new Lr2ConfigOwner(TestLr2ConfigFactory.CreateLr2Config(root));
                Library = new TestBmsLibrary(databaseScope, SongDbPath, lr2Owner, scorePath, null, () => options,
                    TestBmsFactory.IsolatedApplicationPaths,
                    uiScheduler: new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher), operationAdmission: operationAdmission,
                    dialogService: dialogService);
                Library.StartupBackgroundTaskScheduler = (name, _, _, work) =>
                {
                    if (name != RankingTaskName) { return false; }
                    scheduledWorkers.Add(Task.Run(work));
                    return true;
                };
                Library.StartupBackgroundTaskReporter = (name, status, _, failed, _) =>
                {
                    if (name == RankingTaskName) { rankingReports.Enqueue((status, failed)); }
                };
                Library.StartupExecutionProgressReporterFactory = name => name == RankingTaskName ? HoldFirstRankingExecution : null;
            }
            catch (Exception primaryFailure)
            {
                try { workspace.Dispose(); }
                catch (Exception cleanupFailure) { throw new AggregateException(primaryFailure, cleanupFailure); }
                throw;
            }
        }

        internal TestBmsLibrary Library { get; }

        internal string SongDbPath { get; }

        internal Task<int> FirstRankingStarted => firstRankingStarted.Task;

        /// <summary>必須起動を呼び出し、受理された背景処理は既存のスケジューラーに渡します。</summary>
        internal Task InitializeAsync() => Task.Run(() => Library.InitializeStartup(null));

        /// <summary>実開始した初回の順位処理を、XMLの準備へ進めます。</summary>
        internal void ReleaseRanking() => releaseFirstRanking.TrySetResult();

        /// <summary>必須初期化がスケジューラーへ渡した実workerの終端を待ちます。</summary>
        internal Task WaitForWorkersAsync() => Task.WhenAll(scheduledWorkers.ToArray());

        internal (string Status, bool Failed)[] TerminalReports
            => rankingReports.Where(report => report.Status is not ("queued" or "start")).ToArray();

        /// <summary>LR2の順位キャッシュと同じ末尾形式で、指定した参加者のXMLを用意します。</summary>
        internal void WriteRankingXml(string hash, DateTime updatedAt, params (int Id, int Perfect, int Great)[] players)
        {
            // 旧LR2キャッシュの末尾は、更新日時の直後に閉じタグとLFだけが続きます。
            var xml = new StringBuilder("<ranking>\n");
            foreach ((int id, int perfect, int great) in players)
            {
                xml.Append(CultureInfo.InvariantCulture, $"<score><id>{id}</id><clear>2</clear><notes>1000</notes><combo>300</combo><pg>{perfect}</pg><gr>{great}</gr><minbp>20</minbp></score>\n");
            }
            xml.Append(CultureInfo.InvariantCulture, $"</ranking>\n<lastupdate>{updatedAt:yyyy-MM-dd HH:mm:ss}</lastupdate>\n");
            string path = RankingXmlPath(hash);
            File.WriteAllText(path, xml.ToString(), Encoding.UTF8);
            File.SetLastWriteTime(path, updatedAt.AddHours(1));
        }

        /// <summary>順位フォルダを残して個別キャッシュだけを取り除きます。</summary>
        internal void DeleteRankingXml(string hash) => File.Delete(RankingXmlPath(hash));

        /// <summary>通常起動で所有譜面として読めるsong.db行を追加します。</summary>
        internal void AddOwnedChart(string hash)
        {
            using LR2SongDBExtended db = databaseScope.OpenSongWrite(SongDbPath);
            db.Insert(new LR2SongDB.song { hash = hash, path = Path.Combine(workspace.RootDirectory, hash + ".bms"), title = hash });
        }

        /// <summary>次の取得で使う実LR2 score.dbの成績を追加・置換します。</summary>
        internal void SetLocalScores(params LR2ScoreDB.score[] scores)
        {
            using LR2ScoreDBExtended db = databaseScope.OpenScoreWrite(scorePath);
            db.RunInTransaction(() =>
            {
                foreach (LR2ScoreDB.score score in scores) { db.InsertOrReplace(score); }
            });
        }

        /// <summary>次の取得に使うプレイヤーIDと、正常空のscore表を準備します。</summary>
        internal void UseEmptyScoreTable(int playerId)
        {
            using LR2ScoreDBExtended db = databaseScope.OpenScoreWrite(scorePath);
            db.RunInTransaction(() =>
            {
                db.Execute("UPDATE player SET irid = ? WHERE id = ?", playerId, ScorePlayerKey);
                db.DeleteAll<LR2ScoreDB.score>();
            });
        }

        /// <summary>次の選択済みscore.dbの読取りを実SQLで失敗させます。</summary>
        internal void BreakScoreSelect()
        {
            using LR2ScoreDBExtended db = databaseScope.OpenScoreWrite(scorePath);
            db.Execute("DROP TABLE score");
        }

        private string RankingXmlPath(string hash) => Path.Combine(irDirectory, hash + ".xml");

        /// <summary>選択中のプレイヤーが前回保存した順位を、起動前にも準備します。</summary>
        internal void SeedSavedRanking(string hash, Lr2IrRanking ranking)
        {
            using (LR2SongDBExtended db = gateway.OpenSongDb()) { BmsLibraryDbGateway.EnsureIrDataSchema(db); }
            gateway.UpsertIrData([new LR2SongDBExtended.ir_data
            {
                hash = hash, lr2id = PlayerId, rank = ranking.Rank, players_num = ranking.PlayersNum,
                lastupdate = ranking.LastUpdate
            }]);
        }

        /// <summary>順位表の列名を変更し、実読取りを失敗させます。</summary>
        internal void BreakSavedRankingSelect()
        {
            using LR2SongDBExtended db = gateway.OpenSongDb();
            db.Execute("ALTER TABLE ir_data RENAME COLUMN rank TO unavailable_rank");
        }

        /// <summary>列名を戻して同じ保存済み順位を再取得できるようにします。</summary>
        internal void RestoreSavedRankingSelect()
        {
            using LR2SongDBExtended db = gateway.OpenSongDb();
            db.Execute("ALTER TABLE ir_data RENAME COLUMN unavailable_rank TO rank");
        }

        /// <summary>型変換せず順位表の保存値を比較します。</summary>
        internal string? CaptureRawRankingDatabase()
        {
            using LR2SongDBExtended db = gateway.OpenSongDbReadOnly();
            return db.ExecuteScalar<string>("""
                SELECT group_concat(value, ';') FROM (
                    SELECT quote(hash)||','||quote(rank)||','||quote(players_num)||','||quote(lr2id)||','||
                           quote(lastupdate)||','||quote(lastcacheupdate) AS value
                        FROM ir_data ORDER BY lr2id, hash
                )
                """);
        }

        /// <summary>選択したプレイヤーに両方のXML結果が確定済みであることを実DBで調べます。</summary>
        internal void AssertRankingCacheCommitted()
        {
            LR2SongDBExtended.ir_data[] rows = gateway.LoadIrData(PlayerId).ToArray();
            CollectionAssert.AreEquivalent(new[] { Hash, CacheHash }, rows.Select(row => row.hash).ToArray());
            foreach (LR2SongDBExtended.ir_data row in rows)
            {
                Assert.AreEqual(1, row.rank);
                Assert.AreEqual(1, row.players_num);
                Assert.AreEqual(XmlUpdate, row.lastupdate);
            }
        }

        private void HoldFirstRankingExecution(int version, bool running)
        {
            if (running && firstRankingStarted.TrySetResult(version))
            {
                releaseFirstRanking.Task.GetAwaiter().GetResult();
            }
        }

        public async ValueTask DisposeAsync()
        {
            try { Library.RequestShutdown("ranking-fixture-cleanup"); }
            finally
            {
                ReleaseRanking();
                try { await WaitForWorkersAsync(); }
                finally { workspace.Dispose(); }
            }
        }
    }
}
