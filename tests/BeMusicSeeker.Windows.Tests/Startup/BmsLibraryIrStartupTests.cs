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

    /// <summary>実起動・配信後も一覧と成績検索・ランプ集計はローカル成績を使い、順位欄だけにXMLの順位と日時を表示します。</summary>
    /// <remarks>個人成績の上書き、順位だけの譜面への架空の0点生成、本人不在の更新日消失を検出します。</remarks>
    [TestMethod]
    public async Task InitializeStartup_PublishesXmlRankingAlongsideLocalScoresAndUnplayedCharts()
    {
        await using var fixture = new StartupFixture(databaseScope);
        const string higherHash = "dddddddddddddddddddddddddddddddd";
        const string zeroHash = "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee";
        const string absentHash = "ffffffffffffffffffffffffffffffff";
        foreach (string hash in new[] { higherHash, zeroHash, absentHash }) { fixture.AddOwnedChart(hash); }
        fixture.SetLocalScores(
            new LR2ScoreDB.score { hash = higherHash, perfect = 1000, totalnotes = 1200, rank = RankType.AA, clear = ClearType.HARD },
            new LR2ScoreDB.score { hash = zeroHash, totalnotes = 1000, rank = RankType.F, clear = ClearType.FAILED });
        fixture.WriteRankingXml(higherHash, StartupFixture.XmlUpdate, (456, 950, 0), (StartupFixture.PlayerId, 800, 200));
        fixture.WriteRankingXml(zeroHash, StartupFixture.XmlUpdate, (456, 50, 0), (StartupFixture.PlayerId, 0, 0));
        fixture.WriteRankingXml(StartupFixture.CacheHash, StartupFixture.XmlUpdate, (456, 50, 0), (StartupFixture.PlayerId, 0, 0));
        fixture.WriteRankingXml(absentHash, StartupFixture.XmlUpdate, (456, 50, 0));
        await fixture.InitializeAsync();
        await AwaitRankingStartAsync(fixture);
        using var table = new MainChartListViewModel(action => action());
        using PlaylistWorkspaceViewModel workspace = RegularChartListOwnerTestSupport.CreateWorkspaceForOwner(table);
        using RegularChartListOwner owner = RegularChartListOwnerTestSupport.CreateOwner(table, workspace);
        owner.AttachNormalLibraryRefreshSource(fixture.Library);
        await owner.DeliverPendingLibraryChangesAsync(fixture.Library, CancellationToken.None);
        LibraryChartRow[] ApplySearch(string keyword)
        {
            Assert.IsTrue(owner.TryApplyVirtualNormalLibrary(new RegularVirtualNormalLibraryApplyRequest
            {
                Library = fixture.Library,
                ModeFilter = ChartModeFilter.All,
                KeywordFilter = keyword,
                SortColumnName = nameof(LibraryChartRow.Title),
                SortDirection = ListSortDirection.Ascending,
                ColumnSelection = new MainChartListColumnSelection(new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.STANDARD), false, 0,
                    MainViewUpdateMode.FullScanAllChartsFilterSelected, System.Windows.Visibility.Collapsed, new PlaylistSummaryColumnSettings()),
                Mode = MainViewUpdateMode.FullScanAllChartsFilterSelected
            }).WasCommitted);
            return table.Rows.Cast<LibraryChartRow>().ToArray();
        }
        Assert.IsTrue(ApplySearch(string.Empty).All(row => row.rankingString.Length == 0));

        fixture.ReleaseRanking();
        await fixture.WaitForWorkersAsync();
        await owner.DeliverPendingLibraryChangesAsync(fixture.Library, CancellationToken.None);

        CollectionAssert.AreEqual(new[] { ("done", false) }, fixture.TerminalReports);
        string[] hashes = [StartupFixture.Hash, higherHash, zeroHash, StartupFixture.CacheHash, absentHash];
        var rows = table.Rows.Cast<LibraryChartRow>().ToDictionary(row => row.hash);
        CollectionAssert.AreEquivalent(hashes, rows.Keys.ToArray());
        Assert.AreEqual(ClearType.HARD, rows[StartupFixture.Hash].clear);
        Assert.AreEqual(1000, rows[StartupFixture.Hash].score);
        Assert.AreEqual(RankType.A, rows[StartupFixture.Hash].rank);
        Assert.AreEqual("1/1", rows[StartupFixture.Hash].rankingString);
        Assert.AreEqual(2000, rows[higherHash].score);
        Assert.AreEqual("2/2", rows[higherHash].rankingString, "ローカルの自己ベストがXMLより上でもIR内の本人順位を使います。");
        Assert.AreEqual(0, rows[zeroHash].score);
        Assert.AreEqual(RankType.F, rows[zeroHash].rank);
        Assert.AreEqual("2/2", rows[zeroHash].rankingString);
        foreach (string hash in new[] { StartupFixture.CacheHash, absentHash })
        {
            Assert.AreEqual(ClearType.NO_PLAY, rows[hash].clear);
            Assert.IsNull(rows[hash].score);
            Assert.AreEqual(string.Empty, rows[hash].RankDisplayText);
        }
        Assert.AreEqual("2/2", rows[StartupFixture.CacheHash].rankingString);
        Assert.AreEqual(string.Empty, rows[absentHash].rankingString);
        Assert.AreEqual(StartupFixture.XmlUpdate, rows[absentHash].rankingLastupdate);

        BMSLibrary.ScoreSnapshot snapshot = fixture.Library.CaptureScoreSnapshotForView();
        Assert.AreEqual(new Lr2IrRanking(-1, 1, StartupFixture.XmlUpdate), snapshot.RankingsByHash[absentHash]);
        CollectionAssert.AreEquivalent(new[] { StartupFixture.Hash, higherHash, zeroHash }, snapshot.ScoresByHash.Keys.ToArray());
        Assert.IsEmpty(ApplySearch("rank:AAA"));
        CollectionAssert.AreEqual(new[] { zeroHash }, ApplySearch("score:0 rank:F").Select(row => row.hash).ToArray());
        CollectionAssert.AreEquivalent(new[] { StartupFixture.CacheHash, absentHash }, ApplySearch("score:undefined rank:undefined clear:NP").Select(row => row.hash).ToArray());

        var lampScores = PlaylistLampScoreSnapshot.FromBmsLibrarySnapshot(snapshot);
        PlaylistLampAggregationResult result = new PlaylistLampAggregationService().Aggregate(new PlaylistLampAggregationRequest(
            "local-score-aggregation", ["folder"], hashes.Select(hash => new PlaylistLampEntrySnapshot("folder", hash, true, md5: hash)), lampScores));
        Assert.AreEqual(2, result.ClearSegments.Single(segment => segment.ClearCategory == PlaylistLampClearCategory.HARD).Count);
        Assert.AreEqual(2, result.ClearSegments.Single(segment => segment.ClearCategory == PlaylistLampClearCategory.NP).Count);
        Assert.AreEqual(1, result.RankSegments.Single(segment => segment.RankCategory == PlaylistLampRankCategory.F).Count);
        Assert.AreEqual(2, result.RankSegments.Single(segment => segment.RankCategory == PlaylistLampRankCategory.NP).Count);
    }

    /// <summary>有効なIDならscoreが正常空でも順位を採用し、同一DB・IDの再取得と個別XML消失では保存順位を維持します。</summary>
    [TestMethod]
    public async Task InitializeStartup_EmptyLocalScoresAdoptPlayerRankingAndRetainItAfterXmlDeletion()
    {
        await using var fixture = new StartupFixture(databaseScope);
        fixture.UseEmptyScoreTable(StartupFixture.PlayerId);
        var saved = new Lr2IrRanking(3, 20, StartupFixture.XmlUpdate.AddDays(-1));
        fixture.SeedSavedRanking(StartupFixture.CacheHash, saved);
        fixture.DeleteRankingXml(StartupFixture.CacheHash);
        await fixture.InitializeAsync();
        await AwaitRankingStartAsync(fixture);
        fixture.ReleaseRanking();
        await fixture.WaitForWorkersAsync();

        BMSLibrary.ScoreSnapshot initial = fixture.Library.CaptureScoreSnapshotForView();
        Assert.AreEqual(ScoreTableLoadStatus.Loaded, initial.LoadStatus);
        Assert.IsEmpty(initial.Scores);
        var refreshed = new Lr2IrRanking(1, 1, StartupFixture.XmlUpdate);
        Assert.AreEqual(saved, initial.RankingsByHash[StartupFixture.CacheHash]);
        Assert.AreEqual(refreshed, initial.RankingsByHash[StartupFixture.Hash]);
        fixture.DeleteRankingXml(StartupFixture.Hash);
        string? databaseBefore = fixture.CaptureRawRankingDatabase();
        await Task.Run(() => fixture.Library.InitializeScoresOnly(null));
        await fixture.WaitForWorkersAsync();

        BMSLibrary.ScoreSnapshot reloaded = fixture.Library.CaptureScoreSnapshotForView();
        Assert.AreEqual(ScoreTableLoadStatus.Loaded, reloaded.LoadStatus);
        Assert.IsEmpty(reloaded.Scores);
        Assert.AreEqual(saved, reloaded.RankingsByHash[StartupFixture.CacheHash]);
        Assert.AreEqual(refreshed, reloaded.RankingsByHash[StartupFixture.Hash]);
        Assert.IsNull(fixture.Library.ResolveChartScoreSnapshot(ChartFileKind.Bms, "new-cache.bms", StartupFixture.CacheHash, null).Score);
        Assert.AreEqual(databaseBefore, fixture.CaptureRawRankingDatabase());
    }

    /// <summary>実score.db再取得でIDが0・別人または読取り失敗になると、以前の本人順位を新しい取得結果へ持ち越しません。</summary>
    [TestMethod]
    [DataRow("zero")]
    [DataRow("different")]
    [DataRow("failed")]
    public async Task InitializeScoresOnly_DropsRankingWhenPlayerIsUnavailableOrChanged(string next)
    {
        var dialogs = new BmsLibraryInitializationTestSupport.RecordingDialogService();
        await using var fixture = new StartupFixture(databaseScope, dialogService: dialogs);
        await fixture.InitializeAsync();
        await AwaitRankingStartAsync(fixture);
        fixture.ReleaseRanking();
        await fixture.WaitForWorkersAsync();
        Assert.AreEqual(new Lr2IrRanking(1, 1, StartupFixture.XmlUpdate),
            fixture.Library.CaptureScoreSnapshotForView().RankingsByHash[StartupFixture.CacheHash]);
        fixture.DeleteRankingXml(StartupFixture.CacheHash);
        if (next == "failed") { fixture.BreakScoreSelect(); }
        else { fixture.UseEmptyScoreTable(next == "zero" ? 0 : 456); }

        var published = new ConcurrentQueue<BMSLibrary.ScoreSnapshot>();
        PropertyChangedEventHandler record = (_, args) =>
        {
            if (args.PropertyName == nameof(BMSLibrary.ScoreSnapshotVersion)) { published.Enqueue(fixture.Library.CaptureScoreSnapshotForView()); }
        };
        fixture.Library.PropertyChanged += record;
        try
        {
            await Task.Run(() => fixture.Library.InitializeScoresOnly(null));
            await fixture.WaitForWorkersAsync();
        }
        finally { fixture.Library.PropertyChanged -= record; }

        Assert.IsEmpty(published.First().RankingsByHash, "新しいローカル成績の採用時点で前回のプレイヤーの順位を外します。");
        BMSLibrary.ScoreSnapshot reloaded = fixture.Library.CaptureScoreSnapshotForView();
        Assert.AreEqual(next == "failed" ? ScoreTableLoadStatus.Failed : ScoreTableLoadStatus.Loaded, reloaded.LoadStatus);
        Assert.IsEmpty(reloaded.Scores);
        Assert.IsFalse(reloaded.RankingsByHash.ContainsKey(StartupFixture.CacheHash));
        Assert.AreEqual(string.Empty, fixture.Library.ResolveChartScoreSnapshot(ChartFileKind.Bms, "new-cache.bms", StartupFixture.CacheHash, null).RankingString);
        if (next == "different")
        {
            Assert.AreEqual(new Lr2IrRanking(-1, 1, StartupFixture.XmlUpdate), reloaded.RankingsByHash[StartupFixture.Hash]);
        }
        else { Assert.IsEmpty(reloaded.RankingsByHash); }
        Assert.HasCount(next == "failed" ? 1 : 0, dialogs.Posted);
        fixture.AssertRankingCacheCommitted();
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

    /// <summary>準備済みの旧順位要求は新しい要求の受理後に保存・公開せず、新要求が受付時のreporterの例外を局所化して確定します。</summary>
    /// <remarks>取得済みのスコアはそのままで、旧要求の保存受付後に次の順位要求だけを受理します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RankingRefresh_SupersedesPreparedRequestAndUsesNextAcceptanceReporter(bool failNextPublication)
    {
        await using var fixture = new StartupFixture(databaseScope);
        BMSLibrary library = fixture.Library;
        ChartFileOperationSynchronizer admission = library.OperationAdmission;
        var reports = new ConcurrentQueue<(int Callback, int Version, bool Running)>();
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var commitAdmissionStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var nextStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseNext = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int captures = 0;
        library.StartupExecutionProgressReporterFactory = name =>
        {
            if (name != StartupFixture.RankingTaskName) { return null; }
            int callback = Interlocked.Increment(ref captures);
            return (version, running) =>
            {
                reports.Enqueue((callback, version, running));
                if (callback == 1 && running)
                {
                    firstStarted.TrySetResult();
                }
                if (callback == 2 && running)
                {
                    nextStarted.TrySetResult();
                    releaseNext.Task.GetAwaiter().GetResult();
                }
                if (callback == 2 && failNextPublication)
                {
                    throw new InvalidOperationException("controlled progress publication failure");
                }
            };
        };

        void HoldCommitAdmission(object? sender, EventArgs args)
        {
            // 初回順位処理の開始後だけを対象にし、必須起動が取得した受付と区別します。
            if (firstStarted.Task.IsCompletedSuccessfully && admission.IsActive && commitAdmissionStarted.TrySetResult())
            {
                releaseCommit.Task.GetAwaiter().GetResult();
            }
        }
        admission.AvailabilityChanged += HoldCommitAdmission;
        try
        {
            await fixture.InitializeAsync();
            Task worker = fixture.WaitForWorkersAsync();
            await TestUiDispatcherHost.AwaitNotificationAsync(commitAdmissionStarted.Task, worker, "初回順位準備後の保存受付");
            int firstVersion = library.RankingRefreshRequestedVersion;
            BMSLibrary.ScoreSnapshot before = library.CaptureScoreSnapshotForView();
            int notificationBefore = library.NormalLibraryRefreshNotificationVersion;
            string? databaseBefore = fixture.CaptureRawRankingDatabase();

            DateTime renewed = StartupFixture.XmlUpdate.AddDays(1);
            fixture.WriteRankingXml(StartupFixture.CacheHash, renewed, (456, 950, 0), (StartupFixture.PlayerId, 800, 200));
            library.ScheduleInitializationFollowUp(new LibraryInitializationFollowUp("ranking_superseded_test", false, 0));
            int nextVersion = library.RankingRefreshRequestedVersion;
            Assert.AreEqual(firstVersion + 1, nextVersion);
            releaseCommit.TrySetResult();

            await TestUiDispatcherHost.AwaitNotificationAsync(nextStarted.Task, worker, "次の順位要求の準備前");
            CollectionAssert.AreEqual(new[] { ("cancelled", false) }, fixture.TerminalReports);
            Assert.AreEqual(databaseBefore, fixture.CaptureRawRankingDatabase());
            Assert.AreSame(before, library.CaptureScoreSnapshotForView());
            Assert.AreEqual(notificationBefore, library.NormalLibraryRefreshNotificationVersion);
            releaseNext.TrySetResult();
            await fixture.WaitForWorkersAsync();

            CollectionAssert.AreEqual(new[] { (1, firstVersion, true), (1, firstVersion, false), (2, nextVersion, true), (2, nextVersion, false) },
                reports.ToArray());
            CollectionAssert.AreEqual(new[] { ("cancelled", false), ("done", false) }, fixture.TerminalReports);
            var expected = new Lr2IrRanking(2, 2, renewed);
            BMSLibrary.ScoreSnapshot after = library.CaptureScoreSnapshotForView();
            Assert.AreEqual(expected, after.RankingsByHash[StartupFixture.CacheHash]);
            Assert.AreEqual(before.SourceGeneration, after.SourceGeneration);
            using (LR2SongDBExtended db = databaseScope.OpenSongReadOnly(fixture.SongDbPath))
            {
                LR2SongDBExtended.ir_data saved = db.Query<LR2SongDBExtended.ir_data>(
                    "SELECT rank, players_num, lastupdate FROM ir_data WHERE lr2id = ? AND hash = ?",
                    StartupFixture.PlayerId, StartupFixture.CacheHash).Single();
                Assert.AreEqual(expected, new Lr2IrRanking(saved.rank, saved.players_num, saved.lastupdate));
            }
            Assert.AreEqual(nextVersion, library.RankingRefreshCompletedVersion);
            Assert.IsFalse(library.ScoreHydrationRunning);
            Assert.IsFalse(library.HasShutdownBlockingWork);
            AssertRankingRequestCompleted(library);
        }
        finally
        {
            admission.AvailabilityChanged -= HoldCommitAdmission;
            releaseCommit.TrySetResult();
            releaseNext.TrySetResult();
            await fixture.WaitForWorkersAsync();
        }
    }

    /// <summary>順位DBの読取り失敗で保存済み行と現在の成績snapshotを保持し、障害を除いた次の要求では採用します。</summary>
    /// <remarks>列名の変更で実DB読取りを失敗させ、終端報告・保存値・成績lookupを実workerの終了後に確認します。</remarks>
    [TestMethod]
    public async Task InitializeStartup_SavedRankingReadFailurePreservesCacheAndAllowsNextRequest()
    {
        await using var fixture = new StartupFixture(databaseScope);
        await fixture.InitializeAsync();
        await AwaitRankingStartAsync(fixture);
        BMSLibrary.ScoreSnapshot before = fixture.Library.GetScoreSnapshotForDiagnostics();
        int requestedVersion = fixture.Library.RankingRefreshRequestedVersion;
        fixture.SeedSavedRanking(StartupFixture.CacheHash, new Lr2IrRanking(20, 100, StartupFixture.XmlUpdate.AddDays(-1)));
        string? databaseBefore = fixture.CaptureRawRankingDatabase();
        Assert.IsNotNull(databaseBefore);
        fixture.BreakSavedRankingSelect();

        fixture.ReleaseRanking();
        await fixture.WaitForWorkersAsync();

        CollectionAssert.AreEqual(new[] { ("failed", true) }, fixture.TerminalReports);
        Assert.AreSame(before, fixture.Library.GetScoreSnapshotForDiagnostics());
        Assert.AreEqual(1000, fixture.Library.ResolveChartScoreSnapshot(
            ChartFileKind.Bms, "owned.bms", StartupFixture.Hash, null).Score);
        Assert.IsNull(fixture.Library.ResolveChartScoreSnapshot(
            ChartFileKind.Bms, "new-cache.bms", StartupFixture.CacheHash, null).Score);
        Assert.AreEqual(requestedVersion, fixture.Library.RankingRefreshCompletedVersion);
        AssertRankingRequestCompleted(fixture.Library);
        Assert.IsTrue(fixture.Library.OperationAdmission.CanEnter);

        fixture.RestoreSavedRankingSelect();
        Assert.AreEqual(databaseBefore, fixture.CaptureRawRankingDatabase());
        await Task.Run(() => fixture.Library.InitializeScoresOnly(null));
        await fixture.WaitForWorkersAsync();

        CollectionAssert.AreEqual(new[] { ("failed", true), ("done", false) }, fixture.TerminalReports);
        ChartScoreSnapshot current = fixture.Library.ResolveChartScoreSnapshot(ChartFileKind.Bms, "new-cache.bms", StartupFixture.CacheHash, null);
        Assert.IsNull(current.Score);
        Assert.AreEqual(1, current.Ranking);
        Assert.AreEqual(1, current.RankingNum);
        fixture.AssertRankingCacheCommitted();
        Assert.IsTrue(fixture.Library.RankingRefreshRequestedVersion > requestedVersion);
        AssertRankingRequestCompleted(fixture.Library);
    }

    /// <summary>順位公開には確定済みのsnapshotが見え、版または変更通知が失敗してもDB・lookup・要求終端を保ちます。</summary>
    /// <remarks>通知callback内で実受付を試し、L解放と閲覧可能な状態を記録してworkerの終了後に確認します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InitializeStartup_RankingNotificationFailurePreservesCommittedSnapshot(bool failSnapshot)
    {
        await using var fixture = new StartupFixture(databaseScope);
        await fixture.InitializeAsync();
        await AwaitRankingStartAsync(fixture);
        var observations = new ConcurrentQueue<(int Version, int SnapshotVersion, bool Ready, string Ranking, bool AdmissionFree)>();
        void RecordAndFail()
        {
            BMSLibrary.ScoreSnapshot snapshot = fixture.Library.GetScoreSnapshotForDiagnostics();
            bool admitted = fixture.Library.OperationAdmission.TryEnter(out IDisposable lease);
            lease?.Dispose();
            observations.Enqueue((fixture.Library.ScoreSnapshotVersion, snapshot.Version, fixture.Library.ScoreSnapshotReady,
                fixture.Library.ResolveChartScoreSnapshot(ChartFileKind.Bms, "new-cache.bms", StartupFixture.CacheHash, null).RankingString, admitted));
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
            (int Version, int SnapshotVersion, bool Ready, string Ranking, bool AdmissionFree) observation = observations.Single();
            Assert.AreEqual(observation.Version, observation.SnapshotVersion);
            Assert.IsTrue(observation.Ready);
            Assert.AreEqual("1/1", observation.Ranking);
            Assert.IsTrue(observation.AdmissionFree, "順位をL解放後に公開します。");
            Assert.AreEqual("1/1", fixture.Library.ResolveChartScoreSnapshot(
                ChartFileKind.Bms, "new-cache.bms", StartupFixture.CacheHash, null).RankingString);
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
