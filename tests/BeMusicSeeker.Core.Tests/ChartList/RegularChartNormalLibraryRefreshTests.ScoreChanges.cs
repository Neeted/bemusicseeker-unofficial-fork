using System.Collections.Concurrent;
using System.ComponentModel;
using System.Reflection;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Components.RegularChartListOwnerTestSupport;
using static BeMusicSeeker.TestSupport.Components.RegularChartRefreshViewTestFixture;

namespace BeMusicSeeker.Tests;


public sealed partial class RegularChartNormalLibraryRefreshTests
{
    /// <summary>通常の全件と専用元集合で、同じ1.00%の行を丸め前の数値で整列し、BP版と解析版が独立して表示・現在順・再利用順を更新することを実配送で確認します。変更後の方向の切替も、行の中で変わった現在値に従います。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void BpPercent_ReordersCurrentAndCachedViewsForEitherInput(bool subset)
    {
        WithTemporarySongDb(path => RunAsync(path).GetAwaiter().GetResult());

        async Task RunAsync(string path)
        {
            using var fixture = new RegularScoreDeliveryTestFixture(path, count: 2);
            ChartFile[] charts = fixture.Library.BmsCharts.Select((chart, index) => chart with
            {
                Title = index == 0 ? "Zulu" : "Alpha",
                Sha256 = new string(index == 0 ? 'a' : 'b', 64)
            }).ToArray();
            fixture.Library.BmsCharts = charts;
            // 解析の確定値を使用し、parserやDBの出力検証は既存の解析・導入テストへ分担します。
            var details = (CatalogChartInfoOwner)(typeof(BMSLibrary).GetField("catalogChartInfoOwner", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(fixture.Library) ?? throw new AssertFailedException("譜面詳細の通知主体が取得できません。"));
            ChartDetails Info(int index, int notes) => new() { md5 = charts[index].Md5, sha256 = charts[index].Sha256, notes = notes };
            details.UpsertIndex([Info(0, 1001), Info(1, 1000)], "bp_percent_initial_notes");
            ReloadBp(0, 10);
            ReloadBp(1, 10);
            await DeliverReferencesAsync(fixture);

            var columns = new MainChartListColumnSelection(new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.STANDARD), false, 0,
                MainViewUpdateMode.FullScanAllChartsFilterSelected, System.Windows.Visibility.Collapsed, new PlaylistSummaryColumnSettings());
            const string sortColumn = nameof(LibraryChartRow.BpRatio);

            (ChartListVirtualView View, bool CacheHit) BuildSorted(ListSortDirection direction = ListSortDirection.Ascending)
            {
                if (subset)
                {
                    RegularVirtualChartSubsetApplyResult result = fixture.Owner.TryApplyVirtualChartSubset(new RegularVirtualChartSubsetApplyRequest
                    {
                        Library = fixture.Library,
                        SourceCharts = charts,
                        SourceProjectionMode = ChartListSourceProjectionMode.OwnerBacked,
                        SubsetName = "bp_percent",
                        TreeMode = MainViewUpdateMode.FullScanAllChartsFilterSelected,
                        Mode = MainViewUpdateMode.FullScanAllChartsFilterSelected,
                        ModeFilter = ChartModeFilter.All,
                        SortColumnName = sortColumn,
                        SortDirection = direction,
                        ColumnSelection = columns,
                        Stopwatch = System.Diagnostics.Stopwatch.StartNew()
                    });
                    Assert.IsTrue(result.WasCommitted);
                    return (result.RowsView, result.SortCacheHit);
                }

                RegularVirtualNormalLibraryApplyResult normal = fixture.Owner.TryApplyVirtualNormalLibrary(new RegularVirtualNormalLibraryApplyRequest
                {
                    Library = fixture.Library,
                    Mode = MainViewUpdateMode.FullScanAllChartsFilterSelected,
                    ModeFilter = ChartModeFilter.All,
                    SortColumnName = sortColumn,
                    SortDirection = direction,
                    ColumnSelection = columns,
                    Stopwatch = System.Diagnostics.Stopwatch.StartNew()
                });
                Assert.IsTrue(normal.WasCommitted);
                return (normal.RowsView, normal.SortCacheHit);
            }

            void ReloadBp(int index, int bp)
            {
                string scorePath = fixture.Library.CaptureScoreSnapshotForView().ScoreDbPath;
                using (LR2ScoreDBExtended db = fixture.Library.DatabaseScope.OpenScoreWrite(scorePath))
                { db.Execute("UPDATE score SET minbp = ? WHERE hash = ?", bp, fixture.Hashes[index]); }
                fixture.Library.InitializeScoresOnly(null);
            }

            static void AssertOrder(ChartListVirtualView view, string first, double firstRatio, string second, double secondRatio)
            {
                CollectionAssert.AreEqual(new[] { (first, (double?)firstRatio), (second, (double?)secondRatio) },
                    view.Cast<LibraryChartRow>().Select(row => (row.Title, row.BpRatio)).ToArray());
            }

            (ChartListVirtualView View, bool CacheHit) initial = BuildSorted();
            Assert.IsFalse(initial.CacheHit);
            AssertOrder(initial.View, "Zulu", 10d / 1001, "Alpha", .01d);
            AssertOrder(BuildSorted(ListSortDirection.Descending).View, "Alpha", .01d, "Zulu", 10d / 1001);
            (ChartListVirtualView View, bool CacheHit) cached = BuildSorted();
            Assert.IsTrue(cached.CacheHit);
            ReloadBp(0, 11);
            await DeliverReferencesAsync(fixture);
            Assert.AreSame(cached.View, fixture.Table.Rows);
            AssertOrder(cached.View, "Alpha", .01d, "Zulu", 11d / 1001);
            AssertOrder(BuildSorted(ListSortDirection.Descending).View, "Zulu", 11d / 1001, "Alpha", .01d);
            (ChartListVirtualView View, bool CacheHit) rescored = BuildSorted();
            Assert.IsFalse(rescored.CacheHit);
            AssertOrder(rescored.View, "Alpha", .01d, "Zulu", 11d / 1001);
            Assert.IsTrue(BuildSorted().CacheHit);

            ChartListVirtualView beforeNotes = fixture.View;
            int scoreVersion = fixture.Library.ScoreSnapshotVersion;
            long catalogRevision = fixture.Library.CatalogRevision;
            details.UpsertIndex([Info(1, 1)], "bp_percent_changed_notes");
            await DeliverReferencesAsync(fixture);
            Assert.AreEqual(scoreVersion, fixture.Library.ScoreSnapshotVersion);
            Assert.AreEqual(catalogRevision, fixture.Library.CatalogRevision);
            Assert.AreSame(beforeNotes, fixture.Table.Rows);
            AssertOrder(beforeNotes, "Zulu", 11d / 1001, "Alpha", 10d);
            AssertOrder(BuildSorted(ListSortDirection.Descending).View, "Alpha", 10d, "Zulu", 11d / 1001);
            (ChartListVirtualView View, bool CacheHit) renoted = BuildSorted();
            Assert.IsFalse(renoted.CacheHit);
            AssertOrder(renoted.View, "Zulu", 11d / 1001, "Alpha", 10d);
            Assert.IsTrue(BuildSorted().CacheHit);
        }
    }

    /// <summary>score未準備からの通常初回表示は従来どおりNoScore入力を使い、表示のための新lookup構築・score確定・通知を開始しません。</summary>
    [TestMethod]
    public void NormalInitialView_DoesNotBuildOrPublishUnpreparedScores()
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb(path =>
        {
            var library = new TestBmsLibrary(databaseScope, path) { BmsCharts = [CreateTestableBmsFile(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path) ?? throw new InvalidOperationException(), "no-score.bms"))] };
            var table = new MainChartListViewModel();
            using RegularChartListOwner owner = CreateOwner(table, CreateWorkspaceForOwner(table));
            owner.AttachNormalLibraryRefreshSource(library);
            int notification = library.NormalLibraryRefreshNotificationVersion;
            var work = new List<string>();
            library.ScoreSnapshotWorkObserver = work.Add;
            try
            {
                Assert.IsFalse(library.ScoreSnapshotReady);
                Assert.IsTrue(owner.TryApplyVirtualNormalLibrary(new RegularVirtualNormalLibraryApplyRequest
                {
                    Library = library,
                    ModeFilter = ChartModeFilter.All,
                    SortColumnName = nameof(LibraryChartRow.rankingLastupdate),
                    SortDirection = ListSortDirection.Ascending,
                    ColumnSelection = new MainChartListColumnSelection(new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.STANDARD), false, 0,
                        MainViewUpdateMode.FullScanAllChartsFilterSelected, System.Windows.Visibility.Collapsed, new PlaylistSummaryColumnSettings()),
                    Mode = MainViewUpdateMode.FullScanAllChartsFilterSelected,
                    Stopwatch = System.Diagnostics.Stopwatch.StartNew()
                }).WasCommitted);
                LibraryChartRow row = table.Rows[0] as LibraryChartRow
                    ?? throw new AssertFailedException("初回表示の譜面行が生成されませんでした。");
                _ = row.score;
                Assert.IsFalse(library.ScoreSnapshotReady);
                Assert.AreEqual(0, library.ScoreSnapshotVersion);
                Assert.AreEqual(notification, library.NormalLibraryRefreshNotificationVersion);
                Assert.AreEqual(0, work.Count);
            }
            finally { library.ScoreSnapshotWorkObserver = null; library.RequestShutdown("unprepared_score_view"); }
        });
    }

    /// <summary>LR2成績の一致・変更・追加・消失をBMSとBMSONの表示、検索、EX順へ反映し、順位はBMSにだけ投影します。</summary>
    [TestMethod]
    public void ScoreReload_MixedChartFormatsUpdateFilteredRowsAndScoreOrder()
    {
        WithTemporarySongDb(path => RunAsync(path).GetAwaiter().GetResult());

        static async Task RunAsync(string path)
        {
            using var fixture = new RegularScoreDeliveryTestFixture(path, count: 4);
            ChartFile Bmson(int index, string title) => ChartTestValues.Empty(ChartFileKind.Bmson) with
            {
                Path = Path.ChangeExtension(path, title + ".bmson"),
                Title = title,
                Md5 = fixture.Hashes[index]
            };
            fixture.Library.BmsCharts = [fixture.Library.CaptureNormalLibraryChartSnapshot().BmsRows[2]];
            fixture.Library.BmsonCharts = [Bmson(0, "A"), Bmson(1, "B"), Bmson(3, "D")];
            fixture.ReloadScores((3, 26));
            await DeliverReferencesAsync(fixture);
            Assert.IsTrue(fixture.Build(keyword: "score:>=15", sortColumn: nameof(LibraryChartRow.score), includeBmsonRows: true));
            ChartListVirtualView rows = fixture.View;
            CollectionAssert.AreEqual(new[] { ("U", (int?)20), ("D", (int?)26), ("B", (int?)30) },
                rows.Cast<LibraryChartRow>().Select(row => (row.Title, row.score)).ToArray());
            var bms = (LibraryChartRow)rows[0];
            Assert.AreEqual(20, bms.ranking);
            Assert.IsNull(((LibraryChartRow)rows[2]).ranking);
            fixture.Table.SelectedIndex = 0;

            using (LR2ScoreDBExtended db = fixture.Library.DatabaseScope.OpenScoreWrite(fixture.Library.CaptureScoreSnapshotForView().ScoreDbPath))
            {
                db.Execute("DELETE FROM score WHERE hash = ?", fixture.Hashes[3]);
            }
            fixture.ReloadScores((0, 28), (1, 16));
            await DeliverReferencesAsync(fixture);
            Assert.AreSame(rows, fixture.Table.Rows);
            CollectionAssert.AreEqual(new[] { ("B", (int?)16), ("U", (int?)20), ("A", (int?)28) },
                rows.Cast<LibraryChartRow>().Select(row => (row.Title, row.score)).ToArray());
            Assert.AreSame(bms, rows[fixture.Table.SelectedIndex]);
        }
    }

    /// <summary>16/128のwarm元集合でAの順位だけを配送して再配置し、個人成績フィルター・選択とU同一性を保ちます。実lookup/投影/順序/確保の仕事量と実操作Completionを観測します。</summary>
    [TestMethod]
    [DataRow(16, false)]
    [DataRow(128, false)]
    [DataRow(16, true)]
    [DataRow(128, true)]
    public void RankingCommit_ChangesOnlyDependentInputAndWaitsForScheduledCompletion(int count, bool filtered)
    {
        WithTemporarySongDb(path => RunAsync(path).GetAwaiter().GetResult());
        async Task RunAsync(string path)
        {
            using var fixture = new RegularScoreDeliveryTestFixture(path, count);
            Assert.IsTrue(fixture.Build(keyword: filtered ? "score:>=10" : string.Empty));
            ChartListVirtualView rows = fixture.View;
            var affected = (LibraryChartRow)rows[0];
            var unrelated = (LibraryChartRow)rows[1];
            ChartFile unrelatedProjection = unrelated.Chart;
            fixture.Table.SelectedIndex = 1;
            int unrelatedNotifications = 0;
            unrelated.PropertyChanged += (_, _) => unrelatedNotifications++;
            var work = new ConcurrentDictionary<string, int>();
            fixture.Library.ScoreSnapshotWorkObserver = kind => work.AddOrUpdate(kind, 1, (_, old) => old + 1);
            fixture.Table.RowProjection.NormalInputWorkObserver = (kind, count) => work.AddOrUpdate(kind, count, (_, old) => old + count);
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            fixture.ChangeRankings((0, 40));
            Task delivery = fixture.Owner.DeliverPendingLibraryChangesAsync(fixture.Library, CancellationToken.None);
            ScheduledScoreOperation operation = await fixture.Scheduler.NextAsync();
            operation.Run();
            Assert.IsFalse(delivery.IsCompleted, "callback終了だけでは実scheduler Completionの成功を代用しません。");
            Assert.AreSame(rows, fixture.Table.Rows);
            Assert.AreSame(unrelated, rows[0]);
            Assert.AreEqual(0, fixture.Table.SelectedIndex);
            Assert.AreEqual(0, unrelatedNotifications);
            Assert.AreEqual(2, rows.RealizedRowCount, "背景の未訪問行を実体化しません。");
            Assert.AreEqual(filtered ? 3 : count, rows.Count);
            Assert.AreEqual(2, rows.IndexOfNormalToken(fixture.Library.CaptureNormalLibraryChartSnapshot().BmsRows[0].Token));
            Assert.IsTrue(work.GetValueOrDefault("score_projection_lookup") <= 2);
            Assert.IsTrue(work.GetValueOrDefault("score_projection_value_copied") <= 2);
            Assert.AreEqual(0, work.GetValueOrDefault("score_lookup_source_enumerated"));
            Assert.AreEqual(0, work.GetValueOrDefault("score_lookup_reference_copied"));
            Assert.AreEqual(0, work.GetValueOrDefault("projection_buffer"));
            Assert.AreEqual(0, work.GetValueOrDefault("order_buffer"));
            Assert.AreEqual(0, work.GetValueOrDefault("hash_dependency_visit"));
            Assert.IsTrue(work.GetValueOrDefault("source_visit") <= 4);
            Assert.IsTrue(work.GetValueOrDefault("order_key") <= 1);
            Assert.IsTrue(work.GetValueOrDefault("order_access") <= 64);
            Assert.IsTrue(work.GetValueOrDefault("order_compare") <= 64);
            operation.Complete();
            await delivery;
            Assert.AreSame(unrelatedProjection, unrelated.Chart, "依存しない行を全体score版で失効させません。");
            TestContext?.WriteLine("score warm count=" + count + " totalMs=" + stopwatch.ElapsedMilliseconds + " work="
                + string.Join(",", work.OrderBy(pair => pair.Key).Select(pair => pair.Key + ":" + pair.Value)));
            Assert.AreEqual(fixture.Library.ScoreSnapshotVersion, rows.ScorePosition);
            Assert.AreSame(affected, rows[2]);
            Assert.AreEqual(10, affected.score);
            Assert.AreEqual(40, affected.ranking);
            Assert.AreEqual(ScoreSnapshotTestSupport.RankingDate(40), affected.rankingLastupdate);
        }
    }

    /// <summary>独立した成績再読込みと順位更新を使い、一方の通常通知を止めたまま、未配送の全範囲を同条件要求へ反映します。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void ScoreAndRankingCommits_DelayedScoreWakeCoversBothVersionsBeforeReuse(bool filtered, bool localScoreFirst)
    {
        WithTemporarySongDb(path => RunAsync(path).GetAwaiter().GetResult());
        async Task RunAsync(string path)
        {
            using var fixture = new RegularScoreDeliveryTestFixture(path);
            Assert.IsTrue(fixture.Build(filtered));
            ChartListVirtualView rows = fixture.View;
            var unrelated = (LibraryChartRow)rows[filtered ? 0 : 1];
            fixture.Table.SelectedIndex = filtered ? 0 : 1;
            using var release = new ManualResetEventSlim();
            var committed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int localProducerThread = -1;
            PropertyChangedEventHandler gate = (_, args) =>
            {
                if (args.PropertyName == nameof(BMSLibrary.ScoreSnapshotVersion)
                    && Environment.CurrentManagedThreadId == Volatile.Read(ref localProducerThread))
                { committed.TrySetResult(); release.Wait(); }
            };
            fixture.Library.PropertyChanged += gate;
            Task? producer = null;
            try
            {
                if (!localScoreFirst) { await fixture.ChangeRankingsAsync((0, 40), (1, 5)); }
                producer = Task.Run(() =>
                {
                    Volatile.Write(ref localProducerThread, Environment.CurrentManagedThreadId);
                    fixture.ReloadScores((0, 40), (1, 5));
                });
                await Task.WhenAny(committed.Task, producer);
                Assert.IsTrue(committed.Task.IsCompletedSuccessfully, "成績差分を登録してから通常通知を保留します。");
                if (localScoreFirst) { await fixture.ChangeRankingsAsync((0, 40), (1, 5)); }
                Assert.IsTrue(rows.ScorePosition < fixture.Library.ScoreSnapshotVersion);
                Assert.IsFalse(fixture.Build(filtered), "同条件の既存入力は、未配送rangeを最新版へ付け替えて採用しません。");
                Assert.AreSame(rows, fixture.Table.Rows);
                Task delivery = fixture.Owner.DeliverPendingLibraryChangesAsync(fixture.Library, CancellationToken.None);
                ScheduledScoreOperation operation = await fixture.Scheduler.NextAsync();
                operation.Run(); operation.Complete();
                await delivery;
                ScheduledScoreOperation continuation = await fixture.Scheduler.NextAsync();
                continuation.Run(); continuation.Complete();
                ChartListVirtualView adopted = fixture.View;
                CollectionAssert.AreEqual(filtered ? new[] { "U", "A" } : new[] { "B", "U", "A" },
                    adopted.Cast<LibraryChartRow>().Select(row => row.Title).ToArray());
                Assert.AreEqual(fixture.Library.ScoreSnapshotVersion, adopted.ScorePosition);
                Assert.AreSame(unrelated, adopted[filtered ? 0 : 1]);
                Assert.AreEqual(filtered ? 0 : 1, fixture.Table.SelectedIndex);
                release.Set();
                await producer;
                await fixture.Owner.DeliverPendingLibraryChangesAsync(fixture.Library, CancellationToken.None);
                Assert.AreSame(adopted, fixture.Table.Rows);
                Assert.IsTrue(fixture.Build(filtered), "同条件要求へ未反映の比較/filterを最新版としてreuseしません。");
                CollectionAssert.AreEqual(filtered ? new[] { "U", "A" } : new[] { "B", "U", "A" },
                    fixture.Table.Rows.Cast<LibraryChartRow>().Select(row => row.Title).ToArray());
                Assert.AreSame(unrelated, fixture.View[filtered ? 0 : 1]);
            }
            finally
            {
                release.Set();
                fixture.Library.PropertyChanged -= gate;
                if (producer != null) { await producer; }
            }
        }
    }

    /// <summary>Aの初回投影後・Bの投影直前に実scoreを確定し、旧bの混合候補を採用しません。配送後は同じ候補へ変更キーだけを反映します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ScoreCandidate_FixesBaselineBeforeFirstProjectionAndPatchesBufferedRanges(bool filtered)
    {
        WithTemporarySongDb(path => VerifyScoreCandidateAsync(path, filtered, subset: false).GetAwaiter().GetResult());
    }

    /// <summary>配送Taskの成功と候補の必要位置coverを独立に確認します。既に配送済みのrangeを持たない旧候補は、番号補正・全再構築・同位置再試行をせず取消で終端します。</summary>
    /// <remarks>範囲不足の失敗はUIスケジューラー上の処理で例外にせず、継続側の既存の失敗経路で診断を残して閉じます。本番のDispatcher.BeginInvokeでは処理内の例外がCompletionへ入らず未処理例外になるため、処理が例外を投げずに戻ること、StopAsyncが完了することも確認します。この共有補助のfixtureはowner生成時に警告出力先を渡さないため、診断の出力は同じ失敗経路を通るカタログ範囲不足のケース（`CatalogCandidate_WithoutDeliveredRangeRejectsCandidateAndStops`）で確認します。</remarks>
    [TestMethod]
    public void ScoreCandidate_SuccessfulDeliveryWithoutRequiredRangeRejectsCandidateAndStops()
    {
        WithTemporarySongDb(path => RunAsync(path).GetAwaiter().GetResult());
        async Task RunAsync(string path)
        {
            using var fixture = new RegularScoreDeliveryTestFixture(path);
            Assert.IsTrue(fixture.Build());
            ChartListVirtualView displayed = fixture.View;
            Assert.IsTrue(ChartListOrder.TryCreate(displayed.NormalInput, nameof(LibraryChartRow.rankingLastupdate), ListSortDirection.Ascending, out ChartListOrder order));
            var oldCandidate = new ChartListVirtualView(displayed.NormalInput, order, LibraryChartRow.FromSourceRow,
                scorePosition: displayed.ScorePosition);
            fixture.ChangeRankings((0, 40));
            Task delivered = fixture.Owner.DeliverPendingLibraryChangesAsync(fixture.Library, CancellationToken.None);
            ScheduledScoreOperation operation = await fixture.Scheduler.NextAsync();
            operation.Run(); operation.Complete();
            await delivered;
            // 要求内rangeを持たない採用境界を直接試す。生産/配送の条件網羅は上の実順位公開/gate caseが担う。
            Assert.IsTrue(fixture.Owner.TryBeginVirtualRequest(fixture.Library, out RegularChartListRequestLease lease));
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using CancellationTokenRegistration registration = lease.Token.Register(() => cancelled.TrySetResult());
            Assert.IsFalse(fixture.Owner.TryCommitVirtual(lease, CreateVirtualTerminalInput(oldCandidate)).WasCommitted);
            Task noPending = fixture.Owner.DeliverPendingLibraryChangesAsync(fixture.Library, CancellationToken.None);
            await noPending;
            ScheduledScoreOperation continuation = await fixture.Scheduler.NextAsync();
            continuation.Run();
            Assert.IsFalse(continuation.Completion.IsFaulted, "範囲不足はUI上の処理の例外にせず、継続の失敗経路で閉じる。");
            continuation.Complete();
            await cancelled.Task;
            Assert.AreSame(displayed, fixture.Table.Rows);
            Assert.IsTrue(oldCandidate.ScorePosition < fixture.Library.ScoreSnapshotVersion);
            Assert.AreEqual(0, fixture.Scheduler.Count);
            await fixture.Owner.StopAsync();

        }
    }

    /// <summary>v1予約後に合流した実v2のfanout失敗を同じ配送Taskへ返し、候補を取消終端にします。同位置を再予約せず、実試行を超えるv3の確定時は未完了v1/v2も次配送へ渡します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ScoreDelivery_MergedRangeFailureDoesNotRetryAttemptedPosition(bool publishNewerRange)
    {
        WithTemporarySongDb(path => RunAsync(path).GetAwaiter().GetResult());
        async Task RunAsync(string path)
        {
            using var fixture = new RegularScoreDeliveryTestFixture(path);
            Assert.IsTrue(fixture.Build());
            ChartListVirtualView displayed = fixture.View;
            int initialScorePosition = displayed.ScorePosition;
            var unrelated = (LibraryChartRow)displayed[1];
            Assert.IsTrue(ChartListOrder.TryCreate(displayed.NormalInput, nameof(LibraryChartRow.rankingLastupdate), ListSortDirection.Ascending, out ChartListOrder order));
            var candidate = new ChartListVirtualView(displayed.NormalInput, order, LibraryChartRow.FromSourceRow,
                scorePosition: displayed.ScorePosition);
            Assert.IsTrue(fixture.Owner.TryBeginVirtualRequest(fixture.Library, out RegularChartListRequestLease lease));
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using CancellationTokenRegistration cancellation = lease.Token.Register(() => cancelled.TrySetResult());
            fixture.ChangeRankings((0, 40));
            Task delivery = fixture.Owner.DeliverPendingLibraryChangesAsync(fixture.Library, CancellationToken.None);
            ScheduledScoreOperation operation = await fixture.Scheduler.NextAsync();
            int firstVersion = fixture.Library.NormalLibraryRefreshNotificationVersion;
            fixture.ChangeRankings((1, 5));
            int mergedVersion = fixture.Library.NormalLibraryRefreshNotificationVersion;
            Assert.IsTrue(mergedVersion > firstVersion);
            Assert.AreSame(delivery, fixture.Owner.DeliverPendingLibraryChangesAsync(fixture.Library, CancellationToken.None));
            Assert.IsFalse(fixture.Owner.TryCommitVirtual(lease, CreateVirtualTerminalInput(candidate)).WasCommitted);
            var failure = new InvalidOperationException("merged score fanout failed");
            int attempts = 0;
            EventHandler<NormalLibraryRefreshAppliedEventArgs> fail = (_, args) =>
            {
                attempts++;
                Assert.AreEqual(mergedVersion, args.NotificationBatch.LatestVersion);
                Assert.AreEqual(2, args.NotificationBatch.ScoreChanges.Count);
                throw failure;
            };
            fixture.Owner.NormalLibraryRefreshApplied += fail;
            try { operation.Run(); }
            finally { fixture.Owner.NormalLibraryRefreshApplied -= fail; }
            Assert.AreEqual(1, attempts);
            Assert.IsFalse(delivery.IsCompleted, "適用失敗も実scheduler Completionまで同じ配送を所有します。");
            Assert.IsFalse(cancelled.Task.IsCompleted);
            Assert.AreSame(displayed, fixture.Table.Rows);
            if (publishNewerRange) { fixture.ChangeRankings((0, 45)); }
            Assert.AreEqual(0, fixture.Scheduler.Count, "実Completion前は追加wakeも同じ予約へ合流します。");
            operation.Complete();
            InvalidOperationException actual = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await delivery);
            Assert.AreSame(failure, actual);
            await cancelled.Task;
            Assert.AreSame(displayed, fixture.Table.Rows, "配送失敗の候補を採用しません。");
            if (publishNewerRange)
            {
                Assert.AreEqual(1, fixture.Scheduler.Count, "実試行v2を超える新しい実確定v3だけを予約します。");
                Task nextDelivery = fixture.Owner.DeliverPendingLibraryChangesAsync(fixture.Library, CancellationToken.None);
                Assert.AreNotSame(delivery, nextDelivery);
                ScheduledScoreOperation next = await fixture.Scheduler.NextAsync();
                int nextAttempts = 0;
                EventHandler<NormalLibraryRefreshAppliedEventArgs> observeNext = (_, args) =>
                {
                    nextAttempts++;
                    Assert.AreEqual(3, args.NotificationBatch.ScoreChanges.Count, "失敗したfanoutの未完了rangeも新位置の配送へ含めます。");
                    CollectionAssert.AreEqual(new[] { initialScorePosition, initialScorePosition + 1, initialScorePosition + 2 },
                        args.NotificationBatch.ScoreChanges.Select(change => change.BaseVersion).ToArray());
                    CollectionAssert.AreEqual(new[] { initialScorePosition + 1, initialScorePosition + 2, initialScorePosition + 3 },
                        args.NotificationBatch.ScoreChanges.Select(change => change.Version).ToArray());
                    CollectionAssert.AreEqual(new[] { fixture.Hashes[0], fixture.Hashes[1], fixture.Hashes[0] },
                        args.NotificationBatch.ScoreChanges.SelectMany(change => change.Md5Keys).ToArray());
                    Assert.IsTrue(args.NotificationBatch.LatestVersion > mergedVersion);
                };
                fixture.Owner.NormalLibraryRefreshApplied += observeNext;
                try { next.Run(); next.Complete(); }
                finally { fixture.Owner.NormalLibraryRefreshApplied -= observeNext; }
                await nextDelivery;
                Assert.AreEqual(1, nextAttempts);
                Assert.AreEqual(fixture.Library.ScoreSnapshotVersion, displayed.ScorePosition);
                // 順位だけの更新なので、並び替え前からのEXスコアを保ちます。
                CollectionAssert.AreEqual(new[] { ("B", (int?)5, (int?)30), ("U", (int?)20, (int?)20), ("A", (int?)45, (int?)10) },
                    displayed.Cast<LibraryChartRow>().Select(row => (row.Title, row.ranking, row.score)).ToArray());
            }
            Assert.AreEqual(0, fixture.Scheduler.Count, "新しい実確定がない同位置の配送を繰り返しません。");
            Assert.AreSame(unrelated, displayed[1]);
            await fixture.Owner.StopAsync();
        }
    }

    /// <summary>呼出元取消・受付後取消・適用例外を共有drainと区別し、実Completionまで受付を共有して停止を回収します。</summary>
    [TestMethod]
    [DataRow("caller_cancel")]
    [DataRow("abort")]
    [DataRow("apply_failure")]
    [DataRow("reject")]
    public void ScoreDelivery_FailureAndCancellationReachTerminalWithoutCancellingOtherWaiters(string outcome)
    {
        WithTemporarySongDb(path => RunAsync(path).GetAwaiter().GetResult());
        async Task RunAsync(string path)
        {
            using var fixture = new RegularScoreDeliveryTestFixture(path);
            Assert.IsTrue(fixture.Build());
            if (outcome == "reject") { fixture.Scheduler.Reject = true; }
            fixture.ChangeRankings((0, 40));
            if (outcome == "reject")
            {
                Task rejected = fixture.Owner.DeliverPendingLibraryChangesAsync(fixture.Library, CancellationToken.None);
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await rejected);
                return;
            }
            Task shared = fixture.Owner.DeliverPendingLibraryChangesAsync(fixture.Library, CancellationToken.None);
            ScheduledScoreOperation operation = await fixture.Scheduler.NextAsync();
            using var cancellation = new CancellationTokenSource();
            Task caller = fixture.Owner.DeliverPendingLibraryChangesAsync(fixture.Library, cancellation.Token);
            cancellation.Cancel();
            await Assert.ThrowsExactlyAsync<TaskCanceledException>(async () => await caller);
            Assert.IsFalse(shared.IsCompleted);
            if (outcome == "abort")
            {
                operation.Abort();
                await Assert.ThrowsExactlyAsync<TaskCanceledException>(async () => await shared);
            }
            else
            {
                EventHandler<NormalLibraryRefreshAppliedEventArgs> fail = (_, _) => throw new InvalidOperationException("score fanout failed");
                if (outcome == "apply_failure") { fixture.Owner.NormalLibraryRefreshApplied += fail; }
                try { operation.Run(); operation.Complete(); }
                finally { fixture.Owner.NormalLibraryRefreshApplied -= fail; }
                if (outcome == "apply_failure") { await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await shared); }
                else { await shared; Assert.AreEqual(fixture.Library.ScoreSnapshotVersion, fixture.View.ScorePosition); }
            }
        }
    }

}
