using System.Collections.Concurrent;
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
        private readonly TestWorkspace workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        private readonly BmsLibraryDbGateway gateway;
        private readonly ConcurrentBag<Task> scheduledWorkers = [];
        private readonly ConcurrentQueue<(string Status, bool Failed)> rankingReports = new();
        private readonly TaskCompletionSource<int> firstRankingStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource releaseFirstRanking = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>旧本人IRテーブルのない専有DBと順位XMLで実起動を準備し、順位workerの初回開始を制御できます。</summary>
        internal StartupFixture(ApplicationDatabaseScope databaseScope, ChartFileOperationSynchronizer? operationAdmission = null)
        {
            try
            {
                string root = workspace.RootDirectory;
                SongDbPath = Path.Combine(root, "song.db");
                string databaseDirectory = Directory.CreateDirectory(Path.Combine(root, "LR2files", "Database")).FullName;
                string scorePath = Path.Combine(databaseDirectory, "score.db");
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
                        db.Insert(new LR2ScoreDB.player { id = "ir-startup", irid = PlayerId });
                        db.Insert(new LR2ScoreDB.score
                        {
                            hash = Hash,
                            perfect = 321,
                            great = 45,
                            totalnotes = 500,
                            rate = 68,
                            rank = RankType.A,
                            clear = ClearType.HARD
                        });
                    });
                }
                gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), SongDbPath, scorePath);
                string irDirectory = Directory.CreateDirectory(Path.Combine(root, "Ir")).FullName;
                string rankingXml = """
                    <root>
                    <ranking>
                            <score>
                            <id>123</id>
                            <clear>4</clear>
                            <notes>1000</notes>
                            <combo>300</combo>
                            <pg>800</pg>
                            <gr>200</gr>
                            <minbp>20</minbp>
                            </score>
                    </ranking>
                    <lastupdate>2026-10-10 12:00:00</lastupdate>
                    </root>
                    """;
                File.WriteAllText(Path.Combine(irDirectory, Hash + ".xml"), rankingXml, Encoding.UTF8);
                File.WriteAllText(Path.Combine(irDirectory, CacheHash + ".xml"), rankingXml, Encoding.UTF8);
                var options = new BmsLibraryOptionsSnapshot
                {
                    OperationModeLR2DB = true,
                    LR2RootPath = root,
                    UpdateLr2IrRankingCacheOnStartup = true,
                    PendingInstallEstimateMaxParallelPackages = 1
                };
                var lr2Owner = new Lr2ConfigOwner(TestLr2ConfigFactory.CreateLr2Config(root));
                Library = new TestBmsLibrary(databaseScope, SongDbPath, lr2Owner, scorePath, null, () => options,
                    TestBmsFactory.MissingEverythingBridge,
                    uiScheduler: new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher), operationAdmission: operationAdmission);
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

        /// <summary>保存済みの有効行と、順位の実体化を妨げる不正MD5行を準備します。</summary>
        internal void CorruptSavedRanking()
        {
            gateway.UpsertIrData([new LR2IRData(CacheHash)
            {
                lr2id = PlayerId, rank = 20, players_num = 100, pg = 200, gr = 20,
                lastupdate = new DateTime(2026, 10, 1)
            }]);
            using LR2SongDBExtended db = gateway.OpenSongDb();
            db.Execute("INSERT INTO ir_data (hash, lr2id) VALUES ('unmaterializable-hash', ?)", PlayerId);
        }

        /// <summary>読取りを妨げる行だけを除き、有効な保存済みサンプルを次の要求へ渡します。</summary>
        internal void RestoreSavedRanking()
        {
            using LR2SongDBExtended db = gateway.OpenSongDb();
            db.Execute("DELETE FROM ir_data WHERE hash = 'unmaterializable-hash'");
        }

        /// <summary>不正行を含め、型変換せず順位表の保存値を比較します。</summary>
        internal string? CaptureRawRankingDatabase()
        {
            using LR2SongDBExtended db = gateway.OpenSongDbReadOnly();
            return db.ExecuteScalar<string>("""
                SELECT group_concat(value, ';') FROM (
                    SELECT quote(hash)||','||quote(rank)||','||quote(players_num)||','||quote(lr2id)||','||
                           quote(clear)||','||quote(notes)||','||quote(combo)||','||quote(pg)||','||quote(gr)||','||
                           quote(minbp)||','||quote(average)||','||quote(sigma)||','||quote(lastupdate)||','||quote(lastcacheupdate) AS value
                        FROM ir_data ORDER BY lr2id, hash
                )
                """);
        }

        /// <summary>選択したプレイヤーに両方のXML結果が確定済みであることを実DBで調べます。</summary>
        internal void AssertRankingCacheCommitted()
        {
            LR2IRData[] rows = gateway.LoadIrData(PlayerId).ToArray();
            CollectionAssert.AreEquivalent(new[] { Hash, CacheHash }, rows.Select(row => row.hash).ToArray());
            foreach (LR2IRData row in rows)
            {
                Assert.AreEqual(800, row.pg);
                Assert.AreEqual(200, row.gr);
                Assert.AreEqual(1, row.rank);
                Assert.AreEqual(1, row.players_num);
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
