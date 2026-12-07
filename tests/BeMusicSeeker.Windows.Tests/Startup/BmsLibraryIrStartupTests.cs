using System.Collections.Concurrent;
using System.ComponentModel;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Components.IrStartupTestSupport;

namespace BeMusicSeeker.Tests;

/// <summary>実起動から順位XMLの保存・公開と、競合する終了処理を検証します。</summary>
[TestClass]
[TestCategory("Windows.Library")]
public sealed class BmsLibraryIrStartupTests
{
    private readonly ApplicationDatabaseScope databaseScope = new();

    /// <summary>実起動の既存譜面・順位XMLのみの譜面をAAA・90%で公開し、通常検索とランプ集計が同じ成績を採用します。</summary>
    /// <remarks>個々の採用条件はサービス試験に分担し、配信された実snapshotが既存の検索と集計に達することを確認します。</remarks>
    [TestMethod]
    public async Task InitializeStartup_RankingCacheDerivedValuesReachNormalSearchAndLampAggregation()
    {
        await using var fixture = new StartupFixture(databaseScope);
        await fixture.InitializeAsync();
        await AwaitRankingStartAsync(fixture);
        using var table = new MainChartListViewModel(action => action());
        using PlaylistWorkspaceViewModel workspace = RegularChartListOwnerTestSupport.CreateWorkspaceForOwner(table);
        using RegularChartListOwner owner = RegularChartListOwnerTestSupport.CreateOwner(table, workspace);
        owner.AttachNormalLibraryRefreshSource(fixture.Library);
        await owner.DeliverPendingLibraryChangesAsync(fixture.Library, CancellationToken.None);
        Assert.IsTrue(owner.TryApplyVirtualNormalLibrary(new RegularVirtualNormalLibraryApplyRequest
        {
            Library = fixture.Library,
            ModeFilter = ChartModeFilter.All,
            KeywordFilter = "rank:AAA",
            SortColumnName = nameof(LibraryChartRow.Title),
            SortDirection = ListSortDirection.Ascending,
            ColumnSelection = new MainChartListColumnSelection(new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.STANDARD), false, 0,
                MainViewUpdateMode.FullScanAllChartsFilterSelected, System.Windows.Visibility.Collapsed, new PlaylistSummaryColumnSettings()),
            Mode = MainViewUpdateMode.FullScanAllChartsFilterSelected
        }).WasCommitted);
        Assert.AreEqual(0, table.Rows.Count, "更新前のAとスコア未取得はAAA検索へ入りません。");

        fixture.ReleaseRanking();
        await fixture.WaitForWorkersAsync();
        await owner.DeliverPendingLibraryChangesAsync(fixture.Library, CancellationToken.None);

        CollectionAssert.AreEqual(new[] { ("done", false) }, fixture.TerminalReports);
        string[] hashes = [StartupFixture.Hash, StartupFixture.CacheHash];
        BMSLibrary.ScoreSnapshot snapshot = fixture.Library.CaptureScoreSnapshotForView();
        foreach (string hash in hashes)
        {
            BMSScore adopted = snapshot.ScoresByHash[hash];
            Assert.AreEqual(1800, adopted.score);
            Assert.AreEqual(1000, adopted.totalnotes);
            Assert.AreEqual(RankType.AAA, adopted.rank);
            Assert.AreEqual(90, adopted.rate);
            ChartScoreSnapshot projected = fixture.Library.ResolveChartScoreSnapshot(ChartFileKind.Bms, hash + ".bms", hash, null, snapshot);
            Assert.AreEqual(RankType.AAA, projected.Rank);
            Assert.AreEqual(90, projected.Rate);
        }
        LibraryChartRow[] rows = table.Rows.Cast<LibraryChartRow>().ToArray();
        CollectionAssert.AreEquivalent(hashes, rows.Select(row => row.hash).ToArray());
        Assert.IsTrue(rows.All(row => row.rank == RankType.AAA && row.rate == 90));

        var lampScores = PlaylistLampScoreSnapshot.FromBmsLibrarySnapshot(snapshot);
        PlaylistLampAggregationResult result = new PlaylistLampAggregationService().Aggregate(new PlaylistLampAggregationRequest(
            "ir-derived-values", ["folder"], hashes.Select(hash => new PlaylistLampEntrySnapshot("folder", hash, true, md5: hash)), lampScores));
        Assert.AreEqual(2, result.RankSegments.Single(segment => segment.RankCategory == PlaylistLampRankCategory.AAA).Count);
        Assert.AreEqual(0, result.RankSegments.Where(segment => segment.RankCategory != PlaylistLampRankCategory.AAA).Sum(segment => segment.Count));
    }

    /// <summary>準備した順位は現行モデルだけが保存します。モデル退役・終了時は実workerが終わるまで終了を阻害し、準備結果を破棄します。</summary>
    /// <remarks>順位workerがXML準備後に取得した実受付を通知で観測し、その直後に退役・終了を要求します。</remarks>
    [TestMethod]
    [DataRow("current")]
    [DataRow("retired")]
    [DataRow("shutdown")]
    public async Task RankingCache_CommitsPreparedResultOnlyWhileModelIsCurrent(string state)
    {
        await using var fixture = new StartupFixture(databaseScope);
        await fixture.InitializeAsync();
        await AwaitRankingStartAsync(fixture);
        BMSLibrary.ScoreSnapshot before = fixture.Library.GetScoreSnapshotForDiagnostics();
        string? databaseBefore = fixture.CaptureRawRankingDatabase();
        ChartFileOperationSynchronizer admission = fixture.Library.OperationAdmission;
        Assert.IsTrue(admission.CanEnter);

        var commitAdmissionStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void HoldCommitAdmission(object? sender, EventArgs args)
        {
            if (admission.IsActive && commitAdmissionStarted.TrySetResult())
            {
                releaseCommit.Task.GetAwaiter().GetResult();
            }
        }
        admission.AvailabilityChanged += HoldCommitAdmission;
        try
        {
            fixture.ReleaseRanking();
            Task worker = fixture.WaitForWorkersAsync();
            await TestUiDispatcherHost.AwaitNotificationAsync(commitAdmissionStarted.Task, worker, "順位準備後の保存受付");
            Assert.AreEqual(databaseBefore, fixture.CaptureRawRankingDatabase());
            if (state == "retired") { fixture.Library.RequestStop("replaced_pair"); }
            if (state == "shutdown") { fixture.Library.RequestShutdown("ranking-test"); }
            Assert.AreEqual(state == "shutdown", admission.IsAdmissionClosed);
            Assert.IsTrue(fixture.Library.HasShutdownBlockingWork);
            Assert.IsFalse(worker.IsCompleted);
            Assert.AreEqual(databaseBefore, fixture.CaptureRawRankingDatabase());

            releaseCommit.TrySetResult();
            await worker;

            if (state == "current")
            {
                fixture.AssertRankingCacheCommitted();
                Assert.AreEqual(1, fixture.Library.ResolveChartScoreSnapshot(
                    ChartFileKind.Bms, "new-cache.bms", StartupFixture.CacheHash, null).Ranking);
                CollectionAssert.AreEqual(new[] { ("done", false) }, fixture.TerminalReports);
            }
            else
            {
                Assert.AreEqual(databaseBefore, fixture.CaptureRawRankingDatabase());
                Assert.AreSame(before, fixture.Library.GetScoreSnapshotForDiagnostics());
                CollectionAssert.AreEqual(new[] { ("cancelled", false) }, fixture.TerminalReports);
            }
            Assert.AreEqual(state != "shutdown", admission.CanEnter);
            Assert.IsFalse(fixture.Library.HasShutdownBlockingWork);
            AssertRankingRequestCompleted(fixture.Library);
        }
        finally
        {
            admission.AvailabilityChanged -= HoldCommitAdmission;
            releaseCommit.TrySetResult();
            fixture.ReleaseRanking();
            await fixture.WaitForWorkersAsync();
        }
    }

    /// <summary>連続する順位要求は受付時のreporterと要求世代で開始・終端を通知し、次reporterの例外を局所化します。</summary>
    /// <remarks>初回の報告を保持したまま次の通常スコア再読込みを受理し、実workerの終端後に両方の報告と保存を確認します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RankingRefresh_UsesAcceptanceReporterForNextRequestAndIsolatesPublicationFailure(bool failNextPublication)
    {
        await using var fixture = new StartupFixture(databaseScope);
        var reports = new ConcurrentQueue<(int Callback, int Version, bool Running)>();
        var firstStarted = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int captures = 0;
        fixture.Library.StartupExecutionProgressReporterFactory = name =>
        {
            if (name != StartupFixture.RankingTaskName) { return null; }
            int callback = Interlocked.Increment(ref captures);
            return (version, running) =>
            {
                reports.Enqueue((callback, version, running));
                if (callback == 1 && running)
                {
                    firstStarted.TrySetResult(version);
                    release.Task.GetAwaiter().GetResult();
                }
                if (callback == 2 && failNextPublication)
                {
                    throw new InvalidOperationException("controlled progress publication failure");
                }
            };
        };

        try
        {
            await fixture.InitializeAsync();
            await TestUiDispatcherHost.AwaitNotificationAsync(firstStarted.Task, fixture.WaitForWorkersAsync(), "初回順位実行報告");
            int firstVersion = await firstStarted.Task;
            await Task.Run(() => fixture.Library.InitializeScoresOnly(null));
            int nextVersion = fixture.Library.RankingRefreshRequestedVersion;
            Assert.IsTrue(nextVersion > firstVersion);
            release.TrySetResult();
            await fixture.WaitForWorkersAsync();

            CollectionAssert.AreEqual(new[] { (1, firstVersion, true), (1, firstVersion, false), (2, nextVersion, true), (2, nextVersion, false) },
                reports.ToArray());
            fixture.AssertRankingCacheCommitted();
            Assert.AreEqual(nextVersion, fixture.Library.RankingRefreshCompletedVersion);
            Assert.IsFalse(fixture.Library.ScoreHydrationRunning);
            Assert.IsFalse(fixture.Library.HasShutdownBlockingWork);
            AssertRankingRequestCompleted(fixture.Library);
        }
        finally
        {
            release.TrySetResult();
            await fixture.WaitForWorkersAsync();
        }
    }

    /// <summary>順位DBの読取り失敗で保存済み行と現在の成績snapshotを保持し、障害を除いた次の要求では採用します。</summary>
    /// <remarks>既存の実DB読取りを不正行で失敗させ、終端報告・保存値・成績lookupを実workerの終了後に確認します。</remarks>
    [TestMethod]
    public async Task InitializeStartup_SavedRankingReadFailurePreservesCacheAndAllowsNextRequest()
    {
        await using var fixture = new StartupFixture(databaseScope);
        await fixture.InitializeAsync();
        await AwaitRankingStartAsync(fixture);
        BMSLibrary.ScoreSnapshot before = fixture.Library.GetScoreSnapshotForDiagnostics();
        int requestedVersion = fixture.Library.RankingRefreshRequestedVersion;
        fixture.CorruptSavedRanking();
        string? databaseBefore = fixture.CaptureRawRankingDatabase();
        Assert.IsNotNull(databaseBefore);

        fixture.ReleaseRanking();
        await fixture.WaitForWorkersAsync();

        CollectionAssert.AreEqual(new[] { ("failed", true) }, fixture.TerminalReports);
        Assert.AreSame(before, fixture.Library.GetScoreSnapshotForDiagnostics());
        Assert.AreEqual(687, fixture.Library.ResolveChartScoreSnapshot(
            ChartFileKind.Bms, "owned.bms", StartupFixture.Hash, null).Score);
        Assert.IsNull(fixture.Library.ResolveChartScoreSnapshot(
            ChartFileKind.Bms, "new-cache.bms", StartupFixture.CacheHash, null).Score);
        Assert.AreEqual(databaseBefore, fixture.CaptureRawRankingDatabase());
        Assert.AreEqual(requestedVersion, fixture.Library.RankingRefreshCompletedVersion);
        AssertRankingRequestCompleted(fixture.Library);
        Assert.IsTrue(fixture.Library.OperationAdmission.CanEnter);

        fixture.RestoreSavedRanking();
        await Task.Run(() => fixture.Library.InitializeScoresOnly(null));
        await fixture.WaitForWorkersAsync();

        CollectionAssert.AreEqual(new[] { ("failed", true), ("done", false) }, fixture.TerminalReports);
        ChartScoreSnapshot current = fixture.Library.ResolveChartScoreSnapshot(ChartFileKind.Bms, "new-cache.bms", StartupFixture.CacheHash, null);
        Assert.AreEqual(1800, current.Score);
        Assert.AreEqual(1, current.Ranking);
        Assert.AreEqual(1, current.RankingNum);
        fixture.AssertRankingCacheCommitted();
        Assert.IsTrue(fixture.Library.RankingRefreshRequestedVersion > requestedVersion);
        AssertRankingRequestCompleted(fixture.Library);
    }

    /// <summary>順位公開には確定済みのsnapshotが見え、版または変更通知が失敗してもDB・lookup・購読・要求終端を保ちます。</summary>
    /// <remarks>通知callback内で実受付を試し、L解放と閲覧可能な状態を記録してworkerの終了後に確認します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InitializeStartup_RankingNotificationFailurePreservesCommittedSnapshot(bool failSnapshot)
    {
        await using var fixture = new StartupFixture(databaseScope);
        await fixture.InitializeAsync();
        await AwaitRankingStartAsync(fixture);
        var observations = new ConcurrentQueue<(int Version, int SnapshotVersion, bool Ready, int Subscriptions, int? Score, bool AdmissionFree)>();
        void RecordAndFail()
        {
            BMSLibrary.ScoreSnapshot snapshot = fixture.Library.GetScoreSnapshotForDiagnostics();
            bool admitted = fixture.Library.OperationAdmission.TryEnter(out IDisposable lease);
            lease?.Dispose();
            observations.Enqueue((fixture.Library.ScoreSnapshotVersion, snapshot.Version, fixture.Library.ScoreSnapshotReady,
                fixture.Library.ScoreSubscriptionCount, fixture.Library.ResolveChartScoreSnapshot(
                    ChartFileKind.Bms, "new-cache.bms", StartupFixture.CacheHash, null).Score, admitted));
            throw new InvalidOperationException("controlled score publication failure");
        }
        PropertyChangedEventHandler handler = failSnapshot
            ? ScoreSnapshotTestSupport.CreateChangeHandler(fixture.Library, _ => RecordAndFail())
            : (_, args) =>
            {
                if (args.PropertyName == nameof(BMSLibrary.ScoreSnapshotVersion)) { RecordAndFail(); }
            };
        fixture.Library.PropertyChanged += handler;
        try
        {
            fixture.ReleaseRanking();
            await fixture.WaitForWorkersAsync();

            CollectionAssert.AreEqual(new[] { ("done", false) }, fixture.TerminalReports);
            fixture.AssertRankingCacheCommitted();
            (int Version, int SnapshotVersion, bool Ready, int Subscriptions, int? Score, bool AdmissionFree) observation = observations.Single();
            Assert.AreEqual(observation.Version, observation.SnapshotVersion);
            Assert.IsTrue(observation.Ready);
            Assert.AreEqual(2, observation.Subscriptions);
            Assert.AreEqual(1800, observation.Score);
            Assert.IsTrue(observation.AdmissionFree, "順位をL解放後に公開します。");
            Assert.AreEqual(1800, fixture.Library.ResolveChartScoreSnapshot(
                ChartFileKind.Bms, "new-cache.bms", StartupFixture.CacheHash, null).Score);
            Assert.AreEqual(fixture.Library.GetBMSScores().Count, fixture.Library.ScoreSubscriptionCount);
            AssertRankingRequestCompleted(fixture.Library);
        }
        finally
        {
            fixture.Library.PropertyChanged -= handler;
            fixture.ReleaseRanking();
            await fixture.WaitForWorkersAsync();
        }
    }

    private static Task AwaitRankingStartAsync(StartupFixture fixture)
        => TestUiDispatcherHost.AwaitNotificationAsync(fixture.FirstRankingStarted, fixture.WaitForWorkersAsync(), "順位worker開始");

    private static void AssertRankingRequestCompleted(BMSLibrary library)
    {
        Assert.IsFalse(library.RankingRefreshRunning);
        Assert.AreEqual(library.RankingRefreshRequestedVersion, library.RankingRefreshCompletedVersion);
    }
}
