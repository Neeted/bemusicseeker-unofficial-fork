using System.Collections.Specialized;
using System.ComponentModel;
using System.Reflection;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using static BeMusicSeeker.TestSupport.Components.PlaylistCatalogViewTestSupport;

namespace BeMusicSeeker.Tests;

/// <summary>
/// プレイリスト詳細の未所持行の本体候補（BASE列・並べ替え・絞込み・メニュー・ツールチップ）が、実譜面・実SQLite・実の詳細データ元・ワークスペースを通して、
/// 元行の判定として一覧へ届き、索引の設置・所持譜面の確定・全置換のたびに配送済みの索引へ収束することを確認します。照合規則そのものは索引の試験で確認します。
/// </summary>
/// <remarks>
/// 行の記号は A=未所持で候補あり、N=未所持で候補なし、O=所持です。添字は表の基準順で、0は所持行、1・3・4・5が A（題名は Song・Song・Song・Ballad）、
/// 2・6が N（題名は Nothing と空白だけ）、7以降は背景の所持行です。URL1・URL2は A の行ごとに「URL2が絶対」「URL2が相対」「両方なし」「URL1だけ」と変えます。
/// </remarks>
[TestClass]
public sealed class PlaylistDetailBaseCandidateTests
{
    private static readonly Uri AbsoluteUrl = new("https://example.test/diff");

    private static readonly string[] CandidateFolders = [@"C:\BaseCandidates\F1", @"C:\BaseCandidates\F2", @"C:\BaseCandidates\F3", @"C:\BaseCandidates\F4", @"C:\BaseCandidates\F5"];

    private static readonly int[] AvailableRows = [1, 3, 4, 5];

    private static int sequence;

    /// <summary>
    /// 判定は URL1・URL2 の有無に依存せず、未所持で候補のある行だけが Available、候補のない行（題名の比較キーが空を含む）と索引が未構築の間の未所持行は None、所持行は Owned になる。
    /// 設置の後に変わった行（Available）の表示だけが通知され、状態が変わらない行（None・所持行）には通知がない。右クリックメニューの候補が1件以上の行と Available の行は同じになる。
    /// URL条件の残存、所持行の誤判定、未構築での例外、状態が変わらない行への通知、メニューと列の食い違いを検出する。
    /// </summary>
    [TestMethod]
    public async Task BaseCandidateState_ClassifiesRowsIndependentOfUrlsAndAgreesWithMenu()
    {
        await using Fixture fixture = CreateFixture(16);
        ApplyCandidateCharts(fixture);
        await fixture.Refresh();
        BMSTableEntry[] entries = Entries(fixture);
        PlaylistDetailRow[] rows = RealizeAll(fixture, entries);
        var notifications = new List<(int Index, string? Name)>();
        for (int index = 0; index < rows.Length; index++)
        {
            int captured = index;
            rows[index].PropertyChanged += (_, args) => notifications.Add((captured, args.PropertyName));
        }

        // 索引が未構築の間は、未所持行は None、所持行は Owned で、例外にならない。
        CollectionAssert.AreEqual(ExpectedStates(16, none: true), States(fixture, entries));
        Assert.IsTrue(rows.All(row => fixture.Workspace.CaptureBaseCandidates(row).Count == 0));

        await Install(fixture);

        CollectionAssert.AreEqual(ExpectedStates(16, none: false), States(fixture, entries));
        CollectionAssert.AreEquivalent(AvailableRows, notifications.Select(item => item.Index).Distinct().ToArray(), "状態が変わった行だけを通知する。");
        Assert.AreEqual(AvailableRows.Length, notifications.Count, "変わった行へ一回ずつ通知する。");
        foreach (int index in AvailableRows)
        {
            Assert.AreEqual("folder", rows[index].BaseCandidateIconText, index.ToString());
        }
        // 右クリックメニューの候補が1件以上の行と Available の行は同じ。
        for (int index = 0; index < rows.Length; index++)
        {
            Assert.AreEqual(AvailableRows.Contains(index), fixture.Workspace.CaptureBaseCandidates(rows[index]).Count > 0, "メニューの候補 添字" + index);
            Assert.AreEqual(AvailableRows.Contains(index) ? "folder" : string.Empty, rows[index].BaseCandidateIconText, "アイコン 添字" + index);
        }

        // 状態が変わらないままの照合（同じ索引の再配送）では、行の差替えも通知もない。
        notifications.Clear();
        await Install(fixture);
        Assert.AreEqual(0, notifications.Count);
    }

    /// <summary>
    /// メニューの候補は、メニューを開いた未所持行のものを、一致譜面数の降順・同数はパスの昇順・先頭5件で返し、URL2の有無に依存しない。
    /// 所持行と索引が未構築の間は空になる。行が持つ比較キーで問い合わせ、メニューを開く操作は題名・作者を正規化しない。
    /// </summary>
    [TestMethod]
    public async Task MenuCandidates_UseContextRowIndependentOfUrl2()
    {
        await using Fixture fixture = CreateFixture(16);
        ApplyCandidateCharts(fixture);
        await fixture.Refresh();
        BMSTableEntry[] entries = Entries(fixture);
        PlaylistDetailRow[] rows = RealizeAll(fixture, entries);
        Assert.AreEqual(0, fixture.Workspace.CaptureBaseCandidates(rows[1]).Count, "索引が未構築の間は空。");

        await Install(fixture);
        int normalizations = 0;
        fixture.Workspace.DetailWorkObserver = kind => { if (kind == "playlist_base_candidate_key") { Interlocked.Increment(ref normalizations); } };

        string[] expected =
        [
            @"C:\BaseCandidates\F1|3", @"C:\BaseCandidates\F2|2", @"C:\BaseCandidates\F3|1",
            @"C:\BaseCandidates\F4|1", @"C:\BaseCandidates\F5|1"
        ];
        foreach (int index in new[] { 1, 3, 4 })
        {
            CollectionAssert.AreEqual(expected, fixture.Workspace.CaptureBaseCandidates(rows[index]).Select(candidate => candidate.Folder + "|" + candidate.ChartCount).ToArray(), "添字" + index);
        }
        CollectionAssert.AreEqual(new[] { @"C:\BaseCandidates\F7|1" }, fixture.Workspace.CaptureBaseCandidates(rows[5]).Select(candidate => candidate.Folder + "|" + candidate.ChartCount).ToArray());
        Assert.AreEqual(0, fixture.Workspace.CaptureBaseCandidates(rows[2]).Count);
        Assert.AreEqual(0, fixture.Workspace.CaptureBaseCandidates(rows[6]).Count, "題名の比較キーが空の項目は候補なし。");
        Assert.AreEqual(0, fixture.Workspace.CaptureBaseCandidates(rows[0]).Count, "所持行には候補を出さない。");
        Assert.AreEqual(0, fixture.Workspace.CaptureBaseCandidates(new object()).Count);
        Assert.AreEqual(0, normalizations, "メニューを開く操作は正規化しない。");
    }

    /// <summary>
    /// 同じ元行から作る複製（編集値・スコア/詳細・専門警告の差替え）は、判定と比較キーを引き継いで正規化を繰り返さない。
    /// 所持行の譜面を削除すると、他のフォルダに一致譜面が残るなら Available、残らないなら None で、その行は比較キーを一度だけ作る。
    /// 未所持行にその md5 の譜面が加わると、その行は Owned になり比較キーを作らない。複製による判定の消失・正規化の再実行・所持の誤判定を検出する。
    /// </summary>
    [TestMethod]
    public async Task CopiedAndSwitchedRows_KeepKeyAndResolveStateWithoutNormalizing()
    {
        await using Fixture fixture = CreateFixture(16, regularDelivery: true);
        await fixture.DrainLibraryChanges();
        CatalogOwnedCollectionOwner catalog = OwnedChartCollectionTestSupport.GetOwnedCollectionOwner(fixture.Library);
        ApplyCandidateCharts(fixture);
        await fixture.Refresh();
        await fixture.DrainLibraryChanges();
        await Install(fixture);
        BMSTableEntry[] entries = Entries(fixture);

        // 複製は判定と比較キーをそのまま引き継ぐ。
        PlaylistDetailSourceRow source = SourceRows(fixture)[entries[1]];
        Assert.AreEqual(PlaylistBaseCandidateState.Available, source.BaseCandidateState);
        Assert.IsNotNull(source.BaseCandidateKey);
        foreach (PlaylistDetailSourceRow copy in new[]
        {
            source.WithEditedValues(source.EntryValue with { Memo = "changed" }),
            source.WithEntryChartInfoAndScore(source.EntryChartInfo, null),
            source.WithResourceHealthProjection(ResourceHealthWarningProjection.Empty),
            source.WithReferenceDisplay(fixture.Workspace.DetailViewState.Source.Dependencies.ReferenceInput)
        })
        {
            Assert.AreEqual(PlaylistBaseCandidateState.Available, copy.BaseCandidateState);
            Assert.AreEqual(source.BaseCandidateKey, copy.BaseCandidateKey);
        }

        int normalizations = 0;
        fixture.Workspace.DetailWorkObserver = kind => { if (kind == "playlist_base_candidate_key") { Interlocked.Increment(ref normalizations); } };

        // 所持行の譜面を削除: 他のフォルダに一致譜面が残る間は Available。比較キーは一度だけ作る。
        ChartFile owned = fixture.Library.BmsCharts.Single(chart => chart.Path.EndsWith(@"\0.bms", StringComparison.Ordinal));
        catalog.ApplyMutation([OwnedChartRemoveRequest.FromChart(owned)], null);
        await fixture.DrainLibraryChanges();
        await fixture.Workspace.WaitForDetailBuildIdleAsync();
        Assert.AreEqual(PlaylistBaseCandidateState.Available, SourceRows(fixture)[entries[0]].BaseCandidateState);
        Assert.AreEqual(1, normalizations);

        // 一致譜面が残らなくなると、Available だった行は None になる。正規化は増えない。
        ChartFile[] candidates = [.. fixture.Library.BmsCharts.Where(chart => chart.Path.StartsWith(@"C:\BaseCandidates\", StringComparison.Ordinal))];
        catalog.ApplyMutation([.. candidates.Select(OwnedChartRemoveRequest.FromChart)], null);
        await fixture.DrainLibraryChanges();
        await fixture.Workspace.WaitForDetailBuildIdleAsync();
        Assert.AreEqual(PlaylistBaseCandidateState.None, SourceRows(fixture)[entries[0]].BaseCandidateState);
        Assert.AreEqual(PlaylistBaseCandidateState.None, SourceRows(fixture)[entries[1]].BaseCandidateState);
        Assert.AreEqual(1, normalizations);

        // 未所持行にその md5 の譜面を追加すると Owned。比較キーを作らない。
        ChartFile added = Candidate(@"C:\BaseCandidates\Owned") with { Md5 = entries[1].md5, Sha256 = "d" + new string('1', 63) };
        catalog.ApplyCommittedChartUpsert([added], out _);
        await fixture.DrainLibraryChanges();
        await fixture.Workspace.WaitForDetailBuildIdleAsync();
        PlaylistDetailSourceRow nowOwned = SourceRows(fixture)[entries[1]];
        Assert.AreEqual(PlaylistBaseCandidateState.Owned, nowOwned.BaseCandidateState);
        Assert.IsNull(nowOwned.BaseCandidateKey);
        Assert.AreEqual(1, normalizations);
    }

    /// <summary>
    /// ツールチップは、Available の行だけに、表示する時点の索引から引いた候補（最大5件）のフルパスを一行に一件ずつ（件数を含めず）出し、None・Owned の行には出さない。
    /// 所持譜面の確定の後・配送の前に候補が0件になった Available の行にも出さない。件数の混入、他の行への表示、古い判定でツールチップを出す誤りを検出する。
    /// </summary>
    [TestMethod]
    public async Task BaseColumnTooltip_ListsCurrentIndexCandidatesOnlyForAvailableRows()
    {
        await using Fixture fixture = CreateFixture(16, regularDelivery: true);
        await fixture.DrainLibraryChanges();
        ApplyCandidateCharts(fixture);
        await fixture.Refresh();
        await fixture.DrainLibraryChanges();
        await Install(fixture);
        BMSTableEntry[] entries = Entries(fixture);
        PlaylistDetailRow[] rows = RealizeAll(fixture, entries);

        string expected = string.Join(Environment.NewLine, CandidateFolders);
        Assert.AreEqual(expected, rows[1].BaseCandidateToolTipText);
        Assert.AreEqual(5, rows[1].BaseCandidateToolTipText!.Split(Environment.NewLine).Length);
        foreach (int index in new[] { 0, 2, 6, 7 })
        {
            Assert.IsNull(rows[index].BaseCandidateToolTipText, "None・Owned は表示しない 添字" + index);
        }
        CustomTableColumn column = CustomTableColumnFactory.CreateMainColumns(new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.PLAYLIST)).Single(item => item.Id == "BaseCandidate");
        Assert.AreEqual(expected, column.GetTooltip(rows[1]));

        // 確定の後・配送の前: 判定はまだ Available のままだが、表示する時点の索引では候補が0件なので出さない。
        CatalogOwnedCollectionOwner catalog = OwnedChartCollectionTestSupport.GetOwnedCollectionOwner(fixture.Library);
        ChartFile[] candidates = [.. fixture.Library.BmsCharts.Where(chart => chart.Path.StartsWith(@"C:\BaseCandidates\", StringComparison.Ordinal))];
        catalog.ApplyMutation([.. candidates.Select(OwnedChartRemoveRequest.FromChart)], null);
        Assert.AreEqual(PlaylistBaseCandidateState.Available, SourceRows(fixture)[entries[1]].BaseCandidateState);
        Assert.IsNull(rows[1].BaseCandidateToolTipText);
        Assert.AreEqual(0, fixture.Workspace.CaptureBaseCandidates(rows[1]).Count);
        await fixture.DrainLibraryChanges();
        Assert.AreEqual(PlaylistBaseCandidateState.None, SourceRows(fixture)[entries[1]].BaseCandidateState);
    }

    /// <summary>
    /// BASE列の並べ替えは、実列の並べ替え項目で、昇順は Available・None・Owned の順、降順は逆の順になり、同じ判定の中は昇順でも降順でも題名昇順・同題は表の基準順になる。
    /// 判定を列の値として使わない誤り、降順で同判定内の並びまで反転する誤り、列の並べ替え項目の取り違えを検出する。
    /// </summary>
    [TestMethod]
    public async Task SortByBaseColumn_OrdersAvailableNoneOwnedWithTitleAndEntryOrderTies()
    {
        await using Fixture fixture = CreateFixture(16);
        ApplyCandidateCharts(fixture);
        await fixture.Refresh();
        await Install(fixture);
        BMSTableEntry[] entries = Entries(fixture);
        string sortPath = BaseSortPath();

        await SortBy(fixture, sortPath, ListSortDirection.Ascending);
        CollectionAssert.AreEqual(BaseAscendingOrder(16), Order(fixture, entries));
        await SortBy(fixture, sortPath, ListSortDirection.Descending);
        CollectionAssert.AreEqual(BaseDescendingOrder(16), Order(fixture, entries));
    }

    /// <summary>
    /// 題名で並べ・絞込みなしの一覧へ索引を設置しても、行は移動も出入りもせず（Move・Add・Remove が0件）、状態が変わった実体化済みの行の表示だけが変わる（F1）。
    /// BASE昇順の一覧では A の行が先頭グループへ移り最終順が全件の並べ替えと一致し（F2）、<c>base:true</c> の絞込みでは A の行が加わり、<c>base:false</c> では同じ行が抜ける（F3）。
    /// 並べ替え・絞込みの対象でないのに行が動く誤りと、対象なのに追従しない誤りを検出する。
    /// </summary>
    [TestMethod]
    public async Task IndexInstall_ConvergesRowsWithoutMovingUnlessSortedOrFilteredByBase()
    {
        // F1: 題名で並べた絞込みなしの一覧。
        await using (Fixture fixture = CreateFixture(16))
        {
            ApplyCandidateCharts(fixture);
            await fixture.Refresh();
            BMSTableEntry[] entries = Entries(fixture);
            int[] before = Order(fixture, entries);
            PlaylistDetailRow[] rows = RealizeAll(fixture, entries);
            var collection = new List<NotifyCollectionChangedAction>();
            View(fixture).CollectionChanged += (_, args) => collection.Add(args.Action);
            await Install(fixture);
            Assert.AreEqual(0, collection.Count, "行は移動も出入りもしない。");
            CollectionAssert.AreEqual(before, Order(fixture, entries));
            Assert.IsTrue(AvailableRows.All(index => rows[index].BaseCandidateIconText == "folder"));
        }

        // F2: BASE昇順の一覧は、設置で A の行が先頭グループへ移動し、最終順が全件の並べ替えと一致する。
        await using (Fixture fixture = CreateFixture(16))
        {
            ApplyCandidateCharts(fixture);
            BMSTableEntry[] entries = Entries(fixture);
            fixture.Workspace.RequestPlaylistDetailSort(BaseSortPath(), ListSortDirection.Ascending);
            await fixture.Refresh();
            CollectionAssert.AreNotEqual(BaseAscendingOrder(16), Order(fixture, entries), "未構築の間は全行が None。");
            await Install(fixture);
            CollectionAssert.AreEqual(BaseAscendingOrder(16), Order(fixture, entries));
        }

        // F3: 絞込み。true は A の行が加わり、false は同じ行が抜ける。
        foreach ((string keyword, int[] cold, int[] installed) in new[]
        {
            ("base:true", Array.Empty<int>(), new[] { 5, 1, 3, 4 }),
            ("base:false", new[] { 6, 5, 2, 1, 3, 4 }, new[] { 6, 2 })
        })
        {
            await using Fixture fixture = CreateFixture(16);
            ApplyCandidateCharts(fixture);
            BMSTableEntry[] entries = Entries(fixture);
            fixture.Workspace.RequestPlaylistDetailFilter(MainViewUpdateMode.KeywordFilterUpdated, new ChartListFilterSnapshot(keyword, ChartModeFilter.All));
            await fixture.Refresh();
            CollectionAssert.AreEqual(cold, Order(fixture, entries), keyword + " 未構築");
            await Install(fixture);
            CollectionAssert.AreEqual(installed, Order(fixture, entries), keyword + " 設置後");
        }
    }

    /// <summary>
    /// 所持譜面の確定の後・配送の前は、表示・順・絞込みがまだ変わらず、配送の後に判定・並べ替え・絞込みが追従する（背景の所持譜面が16件でも128件でも同じ）。
    /// 追従の作業量は未所持行（比較キーを持つ行）の数と等しく背景の件数に依存せず、照合の中で題名・作者を正規化しない。
    /// 表示用の題名だけの確定（索引が変わらない確定）では照合の作業も通知もない。追従の後の順は同じ条件で作り直した全件の並べ替えと一致する。
    /// </summary>
    [TestMethod]
    [DataRow(16)]
    [DataRow(128)]
    public async Task CatalogCommits_ConvergeStateOrderAndFilterOnlyWhenIndexChanges(int backgroundCount)
    {
        await using Fixture fixture = CreateFixture(backgroundCount, regularDelivery: true);
        await fixture.DrainLibraryChanges();
        CatalogOwnedCollectionOwner catalog = OwnedChartCollectionTestSupport.GetOwnedCollectionOwner(fixture.Library);
        ApplyCandidateCharts(fixture);
        fixture.Workspace.RequestPlaylistDetailSort(BaseSortPath(), ListSortDirection.Ascending);
        await fixture.Refresh();
        await fixture.DrainLibraryChanges();
        await Install(fixture);
        BMSTableEntry[] entries = Entries(fixture);
        PlaylistDetailRow[] rows = RealizeAll(fixture, entries);
        CollectionAssert.AreEqual(BaseAscendingOrder(backgroundCount), Order(fixture, entries));
        var work = new List<string>();
        fixture.Workspace.DetailWorkObserver = kind => { lock (work) { work.Add(kind); } };
        int ReconcileCount() { lock (work) { return work.Count(kind => kind == "playlist_base_candidate_reconcile"); } }
        int NormalizeCount() { lock (work) { return work.Count(kind => kind == "playlist_base_candidate_key"); } }
        var changed = new List<int>();
        for (int index = 0; index < rows.Length; index++)
        {
            int captured = index;
            rows[index].PropertyChanged += (_, _) => changed.Add(captured);
        }
        const int unownedWithKey = 5;

        // 確定の後・配送の前: 表示・順は変わらない。
        ChartFile[] current = [.. fixture.Library.BmsCharts.Where(chart => chart.Path.StartsWith(@"C:\BaseCandidates\", StringComparison.Ordinal))];
        catalog.ApplyMutation([.. current.Select(OwnedChartRemoveRequest.FromChart)], null);
        CollectionAssert.AreEqual(BaseAscendingOrder(backgroundCount), Order(fixture, entries));
        Assert.AreEqual(0, changed.Count);
        Assert.AreEqual(0, ReconcileCount());

        // 配送の後: 一致譜面が全部消えるので全 A が None になり、並びも追従する。
        await fixture.DrainLibraryChanges();
        await fixture.Workspace.WaitForDetailBuildIdleAsync();
        CollectionAssert.AreEqual(ExpectedStates(backgroundCount, none: true), States(fixture, entries));
        int[] allNone = [6, 5, 2, 1, 3, 4, .. Enumerable.Range(0, 1), .. Enumerable.Range(7, backgroundCount - 7)];
        CollectionAssert.AreEqual(allNone, Order(fixture, entries));
        Assert.AreEqual(unownedWithKey, ReconcileCount(), "作業量は未所持行の数（背景の件数に依存しない）。");
        Assert.AreEqual(0, NormalizeCount(), "照合の中で正規化しない。");
        CollectionAssert.AreEquivalent(AvailableRows, changed.Distinct().ToArray());

        // 一致する所持譜面が加わると、Available へ戻る。
        changed.Clear();
        catalog.ApplyCommittedChartUpsert([Candidate(@"C:\BaseCandidates\Again"), Candidate(@"C:\BaseCandidates\Again", "Ballad")], out _);
        await fixture.DrainLibraryChanges();
        await fixture.Workspace.WaitForDetailBuildIdleAsync();
        CollectionAssert.AreEqual(ExpectedStates(backgroundCount, none: false), States(fixture, entries));
        CollectionAssert.AreEqual(BaseAscendingOrder(backgroundCount), Order(fixture, entries));
        Assert.AreEqual(2 * unownedWithKey, ReconcileCount());
        Assert.AreEqual(0, NormalizeCount());
        // 追従の後の順は、現在の元集合を全件並べ替えた順と一致する。
        List<PlaylistDetailSourceRow> sorted = PlaylistDetailSortEngine.Sort(fixture.Workspace.DetailViewState.Source.Rows, new ChartListSortParameters { ColumnsName = BaseSortPath(), Direction = ListSortDirection.Ascending }, out _);
        CollectionAssert.AreEqual(sorted.Select(row => Array.IndexOf(entries, row.Entry)).ToArray(), Order(fixture, entries));

        // 表示用の題名だけの確定は、索引を変えず、照合も通知もない。
        changed.Clear();
        ChartFile unchanged = fixture.Library.BmsCharts.First(chart => chart.Path.StartsWith(@"C:\BaseCandidates\Again", StringComparison.Ordinal));
        catalog.CommitCurrentValues([unchanged], (chart, _) => chart with { Title = "display only" });
        await fixture.DrainLibraryChanges();
        await fixture.Workspace.WaitForDetailBuildIdleAsync();
        Assert.AreEqual(2 * unownedWithKey, ReconcileCount(), "索引が変わらない確定では照合しない。");
        Assert.AreEqual(0, changed.Count);
    }

    /// <summary>
    /// 要求の候補が捕捉された後に索引を設置しても（「構築中」と「採用待ち」の二通り）、構築が収束した後に採用された一覧が、再更新なしで A の判定・順・絞込みになる。
    /// 構築開始時に読んだ古い索引のまま採用される誤りと、設置の完了を要求へ知らせない誤りを検出する。
    /// </summary>
    [TestMethod]
    [DataRow("building")]
    [DataRow("waiting_adoption")]
    public async Task PendingRequests_AdoptCandidatesReconciledToDeliveredIndex(string phase)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int schedulerCalls = 0;
        bool armed = false;
        Func<Action, Task>? scheduler = phase == "waiting_adoption"
            ? async action =>
            {
                // 要求の採用（要求を始めた後の最初の配送）だけを止め、以後の配送は素通しにする。
                if (Volatile.Read(ref armed) && Interlocked.Increment(ref schedulerCalls) == 1)
                {
                    entered.TrySetResult();
                    await release.Task;
                }
                action();
            }
        : null;
        await using var fixture = new Fixture(16, prepareTable: PrepareEntries, modelUiScheduler: new TestUiScheduler(() => null), entryDeliveryScheduler: scheduler);
        try
        {
            ApplyCandidateCharts(fixture);
            BMSTableEntry[] entries = Entries(fixture);
            fixture.Workspace.RequestPlaylistDetailSort(BaseSortPath(), ListSortDirection.Ascending);
            int projections = 0;
            if (phase == "building")
            {
                fixture.Workspace.DetailWorkObserver = kind =>
                {
                    if (kind == "playlist_source_projection" && Interlocked.Increment(ref projections) == 1)
                    {
                        entered.TrySetResult();
                        release.Task.Wait(TimeSpan.FromSeconds(30));
                    }
                };
            }
            Volatile.Write(ref armed, true);
            Task refresh = fixture.Refresh();
            await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, refresh, "base-candidate-request-gate");
            // 要求が候補を捕捉した後に索引を設置する。
            fixture.Workspace.SchedulePlaylistLibraryIndexPrewarm("base_candidate_test");
            await TestUiDispatcherHost.AwaitNotificationAsync(fixture.Workspace.GetPlaylistLibraryIndexPrewarmTask(), refresh, "base-candidate-prewarm");
            release.TrySetResult();
            await refresh;
            await fixture.Workspace.WaitForDetailBuildIdleAsync();
            CollectionAssert.AreEqual(ExpectedStates(16, none: false), States(fixture, entries));
            CollectionAssert.AreEqual(BaseAscendingOrder(16), Order(fixture, entries));
        }
        finally { release.TrySetResult(); }
    }

    /// <summary>
    /// 照合の前に作って保留していた投影（古い判定の行）を、照合の後に元集合へ差し替えても、行は古い判定へ戻らず、その元集合の反映済みの索引に従う。
    /// 差替えの入口で判定を引き直さず、保留中の古い判定が照合の結果を上書きする誤りを検出する。
    /// </summary>
    [TestMethod]
    public async Task HeldProjection_DoesNotRestoreStaleStateAfterReconcile()
    {
        await using Fixture fixture = CreateFixture(16);
        ApplyCandidateCharts(fixture);
        await fixture.Refresh();
        BMSTableEntry[] entries = Entries(fixture);
        PlaylistDetailSourceRow beforeInstall = SourceRows(fixture)[entries[1]];
        PlaylistDetailSourceRow stale = beforeInstall.WithEditedValues(beforeInstall.EntryValue with { Memo = "held" });
        Assert.AreEqual(PlaylistBaseCandidateState.None, stale.BaseCandidateState);

        await Install(fixture);
        PlaylistDetailSourceRow live = SourceRows(fixture)[entries[1]];
        Assert.AreEqual(PlaylistBaseCandidateState.Available, live.BaseCandidateState);

        // 保留の解放: 古い判定の投影を、照合の後の元集合へ差し替える。
        MethodInfo replace = typeof(PlaylistWorkspaceViewModel).GetMethod("ReplaceDetailProjection", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException();
        lock (fixture.Workspace.DetailBuildState.SyncRoot)
        {
            lock (fixture.Workspace.DetailViewState.SyncRoot)
            {
                replace.Invoke(fixture.Workspace, [fixture.Workspace.DetailViewState.Source.Dependencies, live, stale, null, null]);
            }
        }
        PlaylistDetailSourceRow replaced = SourceRows(fixture)[entries[1]];
        Assert.AreEqual("held", replaced.memo);
        Assert.AreEqual(PlaylistBaseCandidateState.Available, replaced.BaseCandidateState, "古い None へ戻らない。");
    }

    /// <summary>
    /// BASE昇順の一覧でセルを編集している間は、索引の設置で判定が変わった行の位置を変えず（表示は更新する）、編集の終了後に正しいグループへ移動する。
    /// 編集中に行が動いて編集が壊れる誤りと、編集の終了後も移動しない誤りを検出する。
    /// </summary>
    [TestMethod]
    public async Task CellEditPositionHold_DefersBaseOrderUntilEditEnds()
    {
        await using Fixture fixture = CreateFixture(16);
        ApplyCandidateCharts(fixture);
        BMSTableEntry[] entries = Entries(fixture);
        fixture.Workspace.RequestPlaylistDetailSort(BaseSortPath(), ListSortDirection.Ascending);
        await fixture.Refresh();
        int[] before = Order(fixture, entries);
        PlaylistDetailRow[] rows = RealizeAll(fixture, entries);
        var context = new MainChartListCellEditContext(rows[1], nameof(PlaylistDetailRow.memo), ChartOperationSourceScope.PlaylistMissing, MainViewOperationSection.Playlist);
        fixture.Workspace.BeginDetailEdit(context);
        Assert.IsTrue(fixture.Workspace.DetailViewState.Source.IsPlaylistCellEditing, "編集を開始している。");
        try
        {
            await Install(fixture);
            CollectionAssert.AreEqual(before, Order(fixture, entries), "編集中は位置を変えない。");
            Assert.AreEqual("folder", rows[1].BaseCandidateIconText, "表示は更新する。");
        }
        finally
        {
            await fixture.Workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(context, string.Empty, commit: false));
        }
        await fixture.Workspace.WaitForDetailBuildIdleAsync();
        CollectionAssert.AreEqual(BaseAscendingOrder(16), Order(fixture, entries), "編集の終了後に正しいグループへ移動する。");
    }

    /// <summary>
    /// 所持譜面の全置換で索引が破棄されると、詳細は既存の流れで作り直され、未所持行は次の設置まで None になり、次の設置で Available へ戻る。
    /// 破棄された索引の判定を持ち越す誤りと、作り直し後に設置が反映されない誤りを検出する。
    /// </summary>
    [TestMethod]
    public async Task FullReplacement_RowsStayNoneUntilNextInstall()
    {
        await using Fixture fixture = CreateFixture(16, regularDelivery: true);
        await fixture.DrainLibraryChanges();
        CatalogOwnedCollectionOwner catalog = OwnedChartCollectionTestSupport.GetOwnedCollectionOwner(fixture.Library);
        ApplyCandidateCharts(fixture);
        await fixture.Refresh();
        await fixture.DrainLibraryChanges();
        await Install(fixture);
        BMSTableEntry[] entries = Entries(fixture);
        CollectionAssert.AreEqual(ExpectedStates(16, none: false), States(fixture, entries));

        catalog.ReplaceCharts([.. fixture.Library.BmsCharts.Where(chart => !chart.Path.EndsWith(@"\0.bms", StringComparison.Ordinal))], []);
        Assert.IsNull(fixture.Library.BaseCandidateIndex, "全置換で索引は破棄される。");
        await fixture.DrainLibraryChanges();
        await fixture.Workspace.WaitForDetailBuildIdleAsync();
        await fixture.Refresh();
        await fixture.Workspace.WaitForDetailBuildIdleAsync();
        Assert.IsTrue(AvailableRows.All(index => SourceRows(fixture)[entries[index]].BaseCandidateState == PlaylistBaseCandidateState.None), "次の設置まで None。");

        await Install(fixture);
        // 全置換で添字0の所持行の譜面も外れ、その行は未所持として Available になる。
        string[] expected = ExpectedStates(16, none: false);
        expected[0] = "Available";
        CollectionAssert.AreEqual(expected, States(fixture, entries));
    }

    /// <summary>
    /// ライブラリを作り直して詳細データ元を交換すると、配送済みの索引は旧データ元のものを捨て、交換後に構築した元集合の未所持行は、
    /// 旧データ元では Available だった行も新しいデータ元の索引が設置・配送されるまで None になり（メニューの候補も空で食い違わない）、新しいデータ元の設置の後に Available へ収束する。
    /// 交換後の構築が旧データ元の索引で判定・並べ替え・絞込みを決める誤りと、交換後の設置が反映されない誤りを検出する。
    /// </summary>
    [TestMethod]
    public async Task DataSourceReplacement_RowsStayNoneUntilReplacementIndexInstalled()
    {
        await using Fixture fixture = CreateFixture(16);
        ApplyCandidateCharts(fixture);
        await fixture.Refresh();
        await Install(fixture);
        BMSTableEntry[] entries = Entries(fixture);
        CollectionAssert.AreEqual(ExpectedStates(16, none: false), States(fixture, entries));

        // 同じDBと同じ所持譜面（候補を含む）を持つ、作り直したライブラリへ交換する。新しいデータ元の索引は未構築。
        var replacement = new TestBmsLibrary(fixture.DatabaseScope, fixture.SongDb, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null))
        {
            BmsCharts = [.. fixture.Library.BmsCharts],
            BmsonCharts = []
        };
        try
        {
            fixture.Workspace.SetDetailDataSource(new PlaylistDetailDataSource(replacement, fixture.Playlist, new MainChartRowProjectionOwner()));
            await fixture.Refresh();
            await fixture.Workspace.WaitForDetailBuildIdleAsync();
            CollectionAssert.AreEqual(ExpectedStates(16, none: true), States(fixture, entries), "新しいデータ元の索引の設置まで None。");
            PlaylistDetailRow[] rows = RealizeAll(fixture, entries);
            Assert.IsTrue(rows.All(row => fixture.Workspace.CaptureBaseCandidates(row).Count == 0), "メニューの候補も空で、列と食い違わない。");
            Assert.IsTrue(rows.All(row => string.IsNullOrEmpty(row.BaseCandidateIconText)), "アイコンを出さない。");

            await Install(fixture);
            CollectionAssert.AreEqual(ExpectedStates(16, none: false), States(fixture, entries), "新しいデータ元の設置の後に収束する。");
            Assert.IsTrue(AvailableRows.All(index => fixture.Workspace.CaptureBaseCandidates(rows[index]).Count > 0));
        }
        finally
        {
            Task? prewarm = fixture.Workspace.GetPlaylistLibraryIndexPrewarmTask();
            if (prewarm != null) { await prewarm; }
            await fixture.Workspace.WaitForDetailBuildIdleAsync();
            replacement.RequestShutdown("playlist_base_candidate_test");
        }
    }

    private static Fixture CreateFixture(int count, bool regularDelivery = false)
        => new(count, regularDelivery: regularDelivery, prepareTable: PrepareEntries, modelUiScheduler: new TestUiScheduler(() => null));

    /// <summary>索引の準備（設置と画面への配送）の完了と、詳細の構築・配送の終端を待ちます。</summary>
    private static async Task Install(Fixture fixture)
    {
        fixture.Workspace.SchedulePlaylistLibraryIndexPrewarm("base_candidate_test");
        await fixture.Workspace.GetPlaylistLibraryIndexPrewarmTask();
        await fixture.Workspace.WaitForDetailBuildIdleAsync();
    }

    private static async Task SortBy(Fixture fixture, string path, ListSortDirection direction)
    {
        fixture.Workspace.RequestPlaylistDetailSort(path, direction);
        await fixture.Refresh();
        await fixture.Workspace.WaitForDetailBuildIdleAsync();
    }

    /// <summary>実列から取得したBASE列の並べ替え項目です。</summary>
    private static string BaseSortPath()
        => CustomTableColumnFactory.CreateMainColumns(new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.PLAYLIST))
            .Single(column => column.Id == "BaseCandidate").SortMemberPath;

    /// <summary>
    /// 添字0は所持行（題名・作者が一致し、URL2が絶対）、1・3・4・5は候補のある未所持行（URLの組み合わせを変える）、2は候補のない題名、6は題名が空白だけです。
    /// </summary>
    private static void PrepareEntries(BMSTable table, List<BMSTableEntry> entries)
    {
        entries[0].title = "Song";
        entries[0].artist = "abc";
        entries[0].Url_diff = AbsoluteUrl;
        Unowned(entries[1], 1, "Song", "abc", url: null, urlDiff: AbsoluteUrl);
        Unowned(entries[2], 2, "Nothing", "abc", url: null, urlDiff: AbsoluteUrl);
        Unowned(entries[3], 3, "Song", "abc", url: null, urlDiff: new Uri("diff/relative.zip", UriKind.Relative));
        Unowned(entries[4], 4, "Song", "abc", url: null, urlDiff: null);
        Unowned(entries[5], 5, "Ballad", "abc", url: AbsoluteUrl, urlDiff: null);
        Unowned(entries[6], 6, "  ", "abc", url: null, urlDiff: null);
    }

    private static void Unowned(BMSTableEntry entry, int number, string title, string artist, Uri? url, Uri? urlDiff)
    {
        entry.md5 = new string('9', 31) + number.ToString("x");
        entry.sha256 = null;
        entry.title = title;
        entry.artist = artist;
        entry.Url = url;
        entry.Url_diff = urlDiff;
    }

    private static BMSTableEntry[] Entries(Fixture fixture) => [.. fixture.Playlist.BMSTables.Single().entries];

    private static PlaylistDetailVirtualView View(Fixture fixture) => (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;

    /// <summary>表示の順に、表の添字を返します。行を実体化しません。</summary>
    private static int[] Order(Fixture fixture, BMSTableEntry[] entries)
    {
        PlaylistDetailVirtualView view = View(fixture);
        return [.. Enumerable.Range(0, view.Count).Select(index => Array.IndexOf(entries, (BMSTableEntry)view.GetSelectionIdentity(index)!))];
    }

    /// <summary>全行を実体化し、表の添字の順に返します。</summary>
    private static PlaylistDetailRow[] RealizeAll(Fixture fixture, BMSTableEntry[] entries)
    {
        PlaylistDetailVirtualView view = View(fixture);
        var rows = new PlaylistDetailRow[entries.Length];
        for (int index = 0; index < view.Count; index++)
        {
            var row = (PlaylistDetailRow)view[index];
            rows[Array.IndexOf(entries, row.Entry)] = row;
        }
        return rows;
    }

    private static Dictionary<BMSTableEntry, PlaylistDetailSourceRow> SourceRows(Fixture fixture)
        => fixture.Workspace.DetailViewState.Source.Rows.ToDictionary(row => row.Entry);

    /// <summary>元集合の判定を、表の添字の順の文字列（"Available" など）で返します。</summary>
    private static string[] States(Fixture fixture, BMSTableEntry[] entries)
    {
        Dictionary<BMSTableEntry, PlaylistDetailSourceRow> rows = SourceRows(fixture);
        return [.. entries.Select(entry => rows[entry].BaseCandidateState.ToString())];
    }

    /// <summary>期待する判定です。添字0と7以降は Owned、2・6は None、1・3・4・5は設置の後だけ Available です。</summary>
    private static string[] ExpectedStates(int count, bool none)
        => [.. Enumerable.Range(0, count).Select(index => index is 0 or >= 7 ? "Owned" : AvailableRows.Contains(index) && !none ? "Available" : "None")];

    /// <summary>BASE昇順: Available（題名昇順・同題は表の順）、None、Owned（題名昇順）。</summary>
    private static int[] BaseAscendingOrder(int count) => [5, 1, 3, 4, 6, 2, 0, .. Enumerable.Range(7, count - 7)];

    /// <summary>BASE降順: Owned、None、Available。どの判定の中も題名昇順・同題は表の順です。</summary>
    private static int[] BaseDescendingOrder(int count) => [0, .. Enumerable.Range(7, count - 7), 6, 2, 5, 1, 3, 4];

    /// <summary>
    /// 一致する所持譜面を、F1に3件・F2に2件・F3からF6に1件ずつ・題名 Ballad の譜面をF7に1件加えます。
    /// 項目（Song・abc）の候補は、F1・F2・F3・F4・F5の順で先頭5件になります。
    /// </summary>
    private static ChartFile[] ApplyCandidateCharts(Fixture fixture)
    {
        ChartFile[] charts =
        [
            .. Enumerable.Range(0, 3).Select(_ => Candidate(@"C:\BaseCandidates\F1")),
            .. Enumerable.Range(0, 2).Select(_ => Candidate(@"C:\BaseCandidates\F2")),
            Candidate(@"C:\BaseCandidates\F3"),
            Candidate(@"C:\BaseCandidates\F4"),
            Candidate(@"C:\BaseCandidates\F5"),
            Candidate(@"C:\BaseCandidates\F6"),
            Candidate(@"C:\BaseCandidates\F7", "Ballad")
        ];
        OwnedChartCollectionTestSupport.GetOwnedCollectionOwner(fixture.Library).ApplyCommittedChartUpsert(charts, out _);
        return charts;
    }

    private static ChartFile Candidate(string folder, string title = "Song")
    {
        int number = Interlocked.Increment(ref sequence);
        return ChartTestValues.Empty() with
        {
            Token = new OwnedChartToken(),
            Path = $@"{folder}\{number}.bms",
            Md5 = "c" + number.ToString("x31"),
            Sha256 = "c" + number.ToString("x63"),
            Title = title,
            RawTitle = title,
            Artist = "abc",
            RawArtist = "abc"
        };
    }
}
