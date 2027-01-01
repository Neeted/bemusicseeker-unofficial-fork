using System.Collections;
using System.ComponentModel;
using System.Reflection;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using static BeMusicSeeker.TestSupport.Components.PlaylistCatalogViewTestSupport;

namespace BeMusicSeeker.Tests;


/// <summary>実譜面・SQLite・保守確定・単一配送から実 playlist source/view までを検証します。候補条件の網羅は model 系列へ分担します。</summary>
[TestClass]
public sealed class PlaylistCatalogViewChangeTests
{
    public TestContext? TestContext { get; set; }

    /// <summary>実プレイリスト詳細で所持・未所持行を丸め前の BP% で整列し、BP だけの更新と解析ノーツだけの更新が既存表示行を局所再配置することを確認します。</summary>
    [TestMethod]
    public async Task BpPercent_RepositionsOwnedAndMissingRowsAfterEitherInputChanges()
    {
        await using var fixture = new Fixture(2, regularDelivery: true, oracleScores: true,
            prepareTable: (_, entries) => entries[0].title = "A missing", modelUiScheduler: new TestUiScheduler(() => null));
        ChartFile[] charts = fixture.Library.BmsCharts.ToArray();
        fixture.Library.BmsCharts = [charts[1]];
        // 解析済みの旧ノーツ数を投影まで渡し、新しい値は未所持譜面の実解析から配送します。
        var details = (CatalogChartInfoOwner)(typeof(BMSLibrary).GetField("catalogChartInfoOwner", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetValue(fixture.Library) ?? throw new AssertFailedException("譜面詳細の通知主体が取得できません。"));
        details.UpsertIndex(charts.Select((chart, index) => new ChartDetails { md5 = chart.Md5, sha256 = chart.Sha256, notes = 1000 + index }),
            "bp_percent_playlist_initial_notes");
        ReloadBp(10);
        await fixture.DrainLibraryChanges();
        fixture.Workspace.RequestPlaylistDetailSort(nameof(PlaylistDetailRow.BpRatio), ListSortDirection.Ascending);
        await fixture.Refresh();

        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        var owned = (PlaylistDetailRow)rows[0];
        var missing = (PlaylistDetailRow)rows[1];
        Assert.AreEqual("entry 1", owned.Entry.title);
        Assert.AreEqual("A missing", missing.Entry.title);
        Assert.IsTrue(owned.IsOwned);
        Assert.IsFalse(missing.IsOwned);
        Assert.AreEqual(10d / 1001, owned.BpRatio);
        Assert.AreEqual(.01d, missing.BpRatio);

        ReloadBp(11);
        await fixture.DrainLibraryChanges();
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreSame(missing, rows[0]);
        Assert.AreSame(owned, rows[1]);
        Assert.AreEqual(.01d, missing.BpRatio);
        Assert.AreEqual(11d / 1001, owned.BpRatio);

        int scoreVersion = fixture.Library.ScoreSnapshotVersion;
        long catalogRevision = fixture.Library.CatalogRevision;
        ChartInfoInlineBuildResult built = fixture.Library.BuildAndPersistInlineChartInfoForInstalledCharts("bp_percent_playlist_changed_notes", [charts[0]]);
        Assert.AreEqual(1, built.SuccessCount);
        await fixture.DrainLibraryChanges();
        Assert.AreEqual(scoreVersion, fixture.Library.ScoreSnapshotVersion);
        Assert.AreEqual(catalogRevision, fixture.Library.CatalogRevision);
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreSame(owned, rows[0]);
        Assert.AreSame(missing, rows[1]);
        Assert.AreEqual(11d / 1001, owned.BpRatio);
        Assert.AreEqual(10d, missing.BpRatio);

        void ReloadBp(int bp)
        {
            string scorePath = fixture.Library.CaptureScoreSnapshotForView().ScoreDbPath;
            using (LR2ScoreDBExtended db = fixture.DatabaseScope.OpenScoreWrite(scorePath))
            { db.Execute("UPDATE score SET minbp = ? WHERE hash = ?", bp, fixture.ScoreHashes[1]); }
            fixture.Library.InitializeScoresOnly(null);
        }
    }

    /// <summary>実配送Taskが未終端ならdraft/Pと次編集の開始拒否を保持し、整列延期flag解除・選択復元中もgateを保ちます。成功と配送失敗の実終端後は同値を含む次の明示編集を受理します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DetailEdit_WaitsForRequiredDeliveryAndCleansUpOnFailure(bool failPresentation)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool gate = false;
        var failure = new InvalidOperationException("required entry presentation failed");
        await using var fixture = new Fixture(16, entryDeliveryScheduler: async action =>
        {
            action();
            if (!gate) { return; }
            entered.TrySetResult();
            await release.Task;
            if (failPresentation) { throw failure; }
        }, modelUiScheduler: new TestUiScheduler(() => null));
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        var row = (PlaylistDetailRow)rows[0];
        var context = new MainChartListCellEditContext(row, nameof(PlaylistDetailRow.Level), ChartOperationSourceScope.PlaylistOwned, MainViewOperationSection.Playlist);
        var nextContext = new MainChartListCellEditContext((PlaylistDetailRow)rows[1], nameof(PlaylistDetailRow.Level),
            ChartOperationSourceScope.PlaylistOwned, MainViewOperationSection.Playlist);
        bool cleanupObserved = false;
        EventHandler cleanup = (_, _) =>
        {
            if (fixture.Workspace.DetailViewState.Source.IsPlaylistCellEditing) { return; }
            cleanupObserved = true;
            Assert.IsFalse(fixture.Workspace.CanBeginDetailEdit(nextContext), "sourceの整列延期flag解除後も編集Taskのcleanup終端までは次を開始しません。");
        };
        ((ICustomTableSelectionIdentitySource)rows).SelectionUpdateCompleted += cleanup;
        fixture.Workspace.BeginDetailEdit(context);
        row.Level = "12.5";
        gate = true;
        Task edit = fixture.Workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(context, "12.5", true));
        Exception? testFailure = null;
        try
        {
            try
            {
                await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, edit, "entry-required-delivery");
                Assert.IsFalse(edit.IsCompleted);
                Assert.IsFalse(fixture.Workspace.CanBeginDetailEdit(nextContext));
                Assert.IsTrue(fixture.Workspace.DetailViewState.Source.IsPlaylistCellEditing);
                Assert.AreEqual(12.5, row.Entry.level);
                Assert.AreEqual("12.5", row.Level, "必要配送の実終端まではdraftを閉じません。");
                Assert.IsFalse(fixture.Playlist.TryEnterPlaylistMutation(out IDisposable rejected));
                rejected?.Dispose();
            }
            finally { gate = false; release.TrySetResult(); }
            if (failPresentation) { Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => edit)); }
            else { await edit; }
            Assert.IsTrue(cleanupObserved);
            Assert.IsTrue(fixture.Workspace.CanBeginDetailEdit(nextContext));
            Assert.AreEqual("12.5", row.Level);
            Assert.IsFalse(fixture.Workspace.DetailViewState.Source.IsPlaylistCellEditing);
            await fixture.Workspace.WaitForDetailBuildIdleAsync();
            Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
            Assert.IsTrue(fixture.Playlist.TryEnterPlaylistMutation(out IDisposable next)); next.Dispose();
            fixture.Workspace.BeginDetailEdit(context); row.Level = "12.5";
            await fixture.Workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(context, "12.5", true));
            Assert.AreEqual("12.5", row.Level, "同値の明示保存へ以前の表示失敗を持ち越しません。");
            Assert.IsTrue(fixture.Workspace.CanBeginDetailEdit(context), "同値保存の終端でも次の明示編集を受理します。");
            fixture.Workspace.BeginDetailEdit(context); row.Level = "13";
            await fixture.Workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(context, "13", true));
            Assert.AreEqual("13", row.Level);
        }
        catch (Exception exception) { testFailure = exception; throw; }
        finally
        {
            gate = false; release.TrySetResult();
            try { await edit; }
            catch (Exception cleanupFailure) when (testFailure != null || ReferenceEquals(cleanupFailure, failure))
            { if (testFailure != null) { testFailure.Data["DetailEditCleanupFailure"] = cleanupFailure; } }
            finally { ((ICustomTableSelectionIdentitySource)rows).SelectionUpdateCompleted -= cleanup; }
        }
    }

    /// <summary>譜面情報の新SHA参照捕捉中に別版を確定して旧entry投影を保留し、その間の明示編集を局所確定します。後着参照で確定memoを旧値へ戻さず、譜面情報と参照値も回収します。</summary>
    [TestMethod]
    public async Task DetailEdit_DelayedReferenceProjectionKeepsCommittedEntryValues()
    {
        await using var fixture = new Fixture(16, prepareTable: (_, entries) => entries[0].sha256 = null, modelUiScheduler: new TestUiScheduler(() => null));
        ChartFile chart = fixture.Library.BmsCharts[0];
        fixture.Library.BmsCharts = fixture.Library.BmsCharts.Skip(1).ToList();
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        var target = (PlaylistDetailRow)rows[15];
        Assert.AreEqual("entry 0", target.Entry.title);
        Assert.IsNull(target.ChartNotes);
        bool changedReference = false;
        fixture.PauseDelivery = true;
        fixture.Workspace.DetailWorkObserver = kind =>
        {
            if (kind != "playlist_source_projection" || changedReference) { return; }
            changedReference = true;
            using LibraryFileMutationLease lease = fixture.Playlist.AcquirePlaylistMutationLease("reference_during_detail_projection");
            using LibraryFileMutationCapability capability = lease.CreateMutationCapability();
            fixture.Playlist.CommitPlaylistHeaderEdits(new Dictionary<BMSTable, PlaylistHeaderEdit>
            { [target.Entry.parent] = new() { Fields = PlaylistHeaderFields.Symbol, Symbol = "AFTER" } }, capability);
        };
        fixture.Library.BuildAndPersistInlineChartInfoForInstalledCharts("pending_reference_detail", [chart]);
        while (!changedReference && fixture.DeliverOne()) { }
        Assert.IsTrue(changedReference);
        Assert.IsNull(target.ChartNotes, "新SHA参照の捕捉版へ未到達の投影はまだ公開しません。");
        var context = new MainChartListCellEditContext(target, nameof(PlaylistDetailRow.memo), ChartOperationSourceScope.PlaylistMissing, MainViewOperationSection.Playlist);
        fixture.Workspace.BeginDetailEdit(context); target.memo = "saved after reference capture";
        await fixture.Workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(context, "saved after reference capture", true));
        Assert.AreEqual("saved after reference capture", target.memo);
        Assert.IsFalse(fixture.Workspace.DetailViewState.Source.IsPlaylistCellEditing);
        Assert.IsNull(target.ChartNotes);
        fixture.Deliver();
        Assert.AreEqual("saved after reference capture", target.memo);
        Assert.AreEqual(1, target.ChartNotes);
        Assert.AreEqual("AFTER", target.RefTablesSymbols);
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
    }

    /// <summary>別の明示sortを採用準備で保持しても、現在行への編集は必要な局所反映・cleanupで終端します。後発候補を解放した後も確定memoを保ち、候補採用待ちへの完了引継ぎを検出します。</summary>
    [TestMethod]
    public async Task DetailEdit_IndependentSortDoesNotDelayCellCompletion()
    {
        await using var fixture = new Fixture(16, modelUiScheduler: new TestUiScheduler(() => null));
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        var row = (PlaylistDetailRow)rows[0];
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler block = (_, _) =>
        { entered.TrySetResult(); release.Task.GetAwaiter().GetResult(); };
        fixture.MainTable.RowsReplacing += block;
        fixture.Workspace.RequestPlaylistDetailSort(nameof(PlaylistDetailRow.Title), ListSortDirection.Descending);
        Task sort = fixture.Refresh();
        Task? edit = null;
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, sort, "independent-sort-presentation");
            var context = new MainChartListCellEditContext(row, nameof(PlaylistDetailRow.memo), ChartOperationSourceScope.PlaylistOwned, MainViewOperationSection.Playlist);
            fixture.Workspace.BeginDetailEdit(context); row.memo = "saved independently";
            edit = fixture.Workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(context, "saved independently", true));
            await edit;
            Assert.IsFalse(sort.IsCompleted);
            Assert.AreEqual("saved independently", row.memo);
            Assert.IsFalse(fixture.Workspace.DetailViewState.Source.IsPlaylistCellEditing);
            Assert.IsTrue(fixture.Playlist.TryEnterPlaylistMutation(out IDisposable next)); next.Dispose();
        }
        finally
        {
            release.TrySetResult();
            if (edit != null) { await edit; }
            await sort;
            fixture.MainTable.RowsReplacing -= block;
        }
        PlaylistDetailSourceRow current = fixture.Workspace.DetailViewState.Source.Rows.Single(value => ReferenceEquals(value.Entry, row.Entry));
        Assert.AreEqual("saved independently", current.memo);
    }

    /// <summary>変更が届かない並べ替え・検索・解除は、要求用の依存索引を作らず、元集合を保ったまま新しい条件の一覧を採用します。元集合の索引は最初の採用より前に揃います。</summary>
    [TestMethod]
    public async Task SortAndFilterRequests_WithoutArrivingChangesDoNotBuildDependencyIndex()
    {
        await using var fixture = new Fixture(16, modelUiScheduler: new TestUiScheduler(() => null));
        var work = new List<string>();
        fixture.Workspace.DetailWorkObserver = work.Add;
        int indexedBeforeAdoption = -1;
        EventHandler record = (_, _) => indexedBeforeAdoption = IndexEntries();
        fixture.MainTable.RowsReplacing += record;
        try { await fixture.Refresh(); }
        finally { fixture.MainTable.RowsReplacing -= record; }
        Assert.AreEqual(16, indexedBeforeAdoption);
        Assert.AreEqual(16, IndexEntries());
        Assert.AreEqual(16, IndexWrites());
        string[] ascending = [.. Enumerable.Range(0, 16).Select(index => "entry " + index)];
        string[] descending = [.. ascending.Reverse()];
        CollectionAssert.AreEqual(ascending, Titles());
        List<PlaylistDetailSourceRow> source = fixture.Workspace.DetailViewState.Source.Rows;

        fixture.Workspace.RequestPlaylistDetailSort(nameof(PlaylistDetailRow.Title), ListSortDirection.Descending);
        await RefreshWithoutIndexing(descending);
        fixture.Workspace.RequestPlaylistDetailFilter(MainViewUpdateMode.KeywordFilterUpdated, new("title:target", ChartModeFilter.All));
        await RefreshWithoutIndexing(["entry 0"]);
        fixture.Workspace.RequestPlaylistDetailFilter(MainViewUpdateMode.KeywordFilterUpdated, ChartListFilterSnapshot.Default);
        await RefreshWithoutIndexing(descending);

        int IndexEntries() => work.Count(kind => kind == "playlist_dependency_index_entry");
        int IndexWrites() => work.Count(kind => kind == "playlist_dependency_index_write");
        string[] Titles() => [.. fixture.Workspace.DetailViewState.View.Rows.Cast<PlaylistDetailRow>().Select(row => row.Entry.title)];
        async Task RefreshWithoutIndexing(string[] expected)
        {
            IList previous = fixture.Workspace.DetailViewState.View.Rows;
            work.Clear();
            await fixture.Refresh();
            Assert.AreEqual(0, IndexEntries());
            Assert.AreEqual(0, IndexWrites());
            Assert.AreNotSame(previous, fixture.Workspace.DetailViewState.View.Rows);
            Assert.AreSame(source, fixture.Workspace.DetailViewState.Source.Rows);
            CollectionAssert.AreEqual(expected, Titles());
        }
    }

    /// <summary>並べ替えの採用直前に届いた変更は、要求用の索引を最初に必要とした時点で一度だけ作って反映します。索引の入口が異なる種類ごとに、値・順序・続く削除を確認します。</summary>
    [TestMethod]
    [DataRow("catalog")]
    [DataRow("score")]
    [DataRow("reference")]
    [DataRow("entry")]
    public async Task BuildingSort_ChangesArrivingBeforeAdoptionBuildDependencyIndexOnce(string kind)
    {
        await using var fixture = new Fixture(16, oracleScores: kind == "score", modelUiScheduler: new TestUiScheduler(() => null));
        await fixture.Refresh();
        BMSTable table = fixture.Playlist.BMSTables[0];
        BMSTableEntry[] entries = [.. table.entries];
        IList previous = fixture.Workspace.DetailViewState.View.Rows;
        var before = (PlaylistDetailRow)(previous[0] ?? throw new AssertFailedException("表示行がありません。"));
        Assert.AreSame(entries[0], before.Entry);
        Assert.AreEqual("A target", before.Title);
        Assert.AreNotEqual(ScoreSnapshotTestSupport.RankingDate(40), before.rankingLastupdate);
        Assert.AreNotEqual("DURING", before.RefTablesSymbols);
        Assert.AreEqual("entry memo", before.memo);
        var work = new List<string>();
        fixture.Workspace.DetailWorkObserver = work.Add;
        var indexed = new List<int>();
        EventHandler change = (_, _) =>
        {
            if (indexed.Count == 2) { return; }
            indexed.Add(IndexEntries());
            if (indexed.Count == 1) { CommitFirstChange(); }
            else { Assert.IsTrue(fixture.Playlist.RemoveEntriesBMSTable([entries[5]], table)); }
        };
        fixture.MainTable.RowsReplacing += change;
        fixture.Workspace.RequestPlaylistDetailSort(nameof(PlaylistDetailRow.Title), ListSortDirection.Descending);
        Task refresh = fixture.Refresh();
        try { await refresh; }
        finally { fixture.MainTable.RowsReplacing -= change; }

        CollectionAssert.AreEqual(new[] { 0, 16 }, indexed, "最初の変更までは作らず、反映時に要求の全行を登録します。");
        Assert.AreEqual(16, IndexEntries(), "続く変更では作り直しません。");
        IList adopted = fixture.Workspace.DetailViewState.View.Rows;
        Assert.AreNotSame(previous, adopted);
        IEnumerable<int> order = Enumerable.Range(1, 15).Reverse().Where(index => index != 5);
        order = kind == "catalog" ? order.Prepend(0) : order.Append(0);
        PlaylistDetailRow[] rows = [.. adopted.Cast<PlaylistDetailRow>()];
        CollectionAssert.AreEqual(order.Select(index => entries[index]).ToArray(), rows.Select(row => row.Entry).ToArray());
        Assert.AreEqual(15, fixture.Workspace.DetailViewState.Source.Rows.Count);
        PlaylistDetailRow target = rows.Single(row => ReferenceEquals(row.Entry, entries[0]));
        switch (kind)
        {
            case "catalog": Assert.AreEqual("Z changed", target.Title); break;
            case "score": Assert.AreEqual(ScoreSnapshotTestSupport.RankingDate(40), target.rankingLastupdate); break;
            case "reference": Assert.AreEqual("DURING", target.RefTablesSymbols); break;
            default: Assert.AreEqual("saved during sort", target.memo); break;
        }

        int IndexEntries() => work.Count(value => value == "playlist_dependency_index_entry");
        void CommitFirstChange()
        {
            switch (kind)
            {
                case "catalog":
                    fixture.WriteFirst("Z changed");
                    fixture.Library.AssignEncoding([fixture.Library.BmsCharts[0]], "utf-8");
                    break;
                case "score":
                    fixture.ChangeRankings((0, 40));
                    break;
                case "reference":
                    using (LibraryFileMutationLease lease = fixture.Playlist.AcquirePlaylistMutationLease("reference_during_sort"))
                    using (LibraryFileMutationCapability capability = lease.CreateMutationCapability())
                    {
                        fixture.Playlist.CommitPlaylistHeaderEdits(new Dictionary<BMSTable, PlaylistHeaderEdit>
                        { [table] = new() { Fields = PlaylistHeaderFields.Symbol, Symbol = "DURING" } }, capability);
                    }
                    break;
                default:
                    fixture.Playlist.CommitBMSTableEntry(entries[0], new(nameof(PlaylistDetailRow.memo), "saved during sort"), null);
                    break;
            }
        }
    }

    /// <summary>旧編集の保存後配送中に別表を表示し、旧cleanup後も新表示を保ちます。summary経由ではsourceの編集flagを解除して通常score整列を進め、保存gateだけは旧Task終端まで維持します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DetailEdit_ReplacedDisplayKeepsNewTableRows(bool viaSummary)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool hold = false;
        await using var fixture = new Fixture(3, oracleScores: viaSummary, entryDeliveryScheduler: async action =>
        {
            // 旧entry配送だけを保留し、同じUI schedulerを使う別表の採用は通します。
            if (hold) { hold = false; entered.TrySetResult(); await release.Task; }
            action();
        }, modelUiScheduler: new TestUiScheduler(() => null));
        var other = new BMSTable
        {
            playlist_id = 4190,
            name = "Other",
            is_external_sync = false,
            entries = viaSummary
                ? [new BMSTableEntry { md5 = fixture.Library.BmsCharts[0].Md5, title = "Other first", memo = "new display" },
                    new BMSTableEntry { md5 = fixture.Library.BmsCharts[1].Md5, title = "Other second", memo = "new second" }]
                : [new BMSTableEntry { md5 = new string('e', 32), title = "Other row", memo = "new display" }]
        };
        fixture.Playlist.BMSTables.Add(other); fixture.Playlist.CommitBMSTableWithEntriesToDB(other);
        await fixture.Refresh();
        PlaylistDetailRow old = fixture.Workspace.DetailViewState.View.Rows[0] as PlaylistDetailRow ?? throw new AssertFailedException();
        var context = new MainChartListCellEditContext(old, nameof(PlaylistDetailRow.memo), ChartOperationSourceScope.PlaylistOwned, MainViewOperationSection.Playlist);
        fixture.Workspace.BeginDetailEdit(context); old.memo = "old target saved"; hold = true;
        Task edit = fixture.Workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(context, "old target saved", true));
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, edit, "old-view-entry-delivery");
            if (viaSummary)
            {
                fixture.Workspace.RequestSummarySelection();
                await fixture.Workspace.WaitForPlaylistSummaryDataBuildIdleAsync();
                Assert.IsTrue(fixture.Workspace.IsPlaylistSummaryMode);
                Assert.IsNull(fixture.Workspace.DetailViewState.Source.CurrentTable, "実summary採用で旧sourceをClearします。");
                Assert.IsFalse(fixture.Workspace.DetailViewState.Source.IsPlaylistCellEditing);
            }
            fixture.Workspace.RequestDetailSelection(other);
            if (viaSummary) { fixture.Workspace.RequestPlaylistDetailSort(nameof(PlaylistDetailRow.rankingLastupdate), ListSortDirection.Ascending); }
            await fixture.Refresh();
            IList rows = fixture.Workspace.DetailViewState.View.Rows;
            PlaylistDetailRow current = rows[0] as PlaylistDetailRow ?? throw new AssertFailedException();
            Assert.AreSame(other.entries[0], current.Entry);
            var next = new MainChartListCellEditContext(current, nameof(PlaylistDetailRow.memo), ChartOperationSourceScope.PlaylistOwned, MainViewOperationSection.Playlist);
            Assert.IsFalse(fixture.Workspace.CanBeginDetailEdit(next));
            if (viaSummary)
            {
                Assert.IsFalse(fixture.Workspace.DetailViewState.Source.IsPlaylistCellEditing, "新sourceの通常整列を先行保存gateで延期しません。");
                fixture.ChangeRankings((0, 40)); fixture.Deliver();
                Assert.IsFalse(edit.IsCompleted);
                Assert.AreSame(current, rows[1]);
                Assert.AreEqual(10, current.score);
                Assert.AreEqual(ScoreSnapshotTestSupport.RankingDate(40), current.rankingLastupdate);
                PlaylistDetailRow firstAfterScore = rows[0] as PlaylistDetailRow
                    ?? throw new AssertFailedException("score配送後の先頭に詳細行がありません。");
                Assert.AreSame(other.entries[1], firstAfterScore.Entry);
                Assert.IsFalse(fixture.Workspace.CanBeginDetailEdit(next));
            }
            hold = false; release.TrySetResult(); await edit;
            Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
            Assert.AreSame(current, rows[viaSummary ? 1 : 0]);
            Assert.AreEqual("new display", current.memo);
            Assert.AreEqual("old target saved", old.Entry.memo);
            Assert.IsFalse(fixture.Workspace.DetailViewState.Source.IsPlaylistCellEditing);
            Assert.IsTrue(fixture.Workspace.CanBeginDetailEdit(next));
        }
        finally { hold = false; release.TrySetResult(); await edit; }
    }

    /// <summary>
    /// 計算を分ける件数の表でも、各行は自分の項目と、そのハッシュに対応する所持譜面・成績・参照だけから作られ、項目の順に並ぶ。
    /// 所持・未所持、重複したハッシュ、SHA-256だけの項目、譜面と異なる項目側の SHA-256 を混ぜ、位置のずれ、値の混入、照会の漏れを検出する。
    /// </summary>
    [TestMethod]
    public async Task LargeTable_BuildsEachRowFromItsOwnEntryInCapturedOrder()
    {
        const int count = IndexedWork.ParallelThreshold + 8;
        string sharedMd5 = new('d', 32), sharedSha256 = new('e', 64);
        static string OtherSha256(int index) => "f" + index.ToString("x63");
        (string Md5, string Sha256)[] charts = [];
        await using var fixture = new Fixture(3, oracleScores: true, modelUiScheduler: new TestUiScheduler(() => null),
            prepareTable: (prepared, entries) =>
            {
                charts = [.. entries.Select(entry => (entry.md5, entry.sha256))];
                prepared.symbol = "D";
                entries.Clear();
                for (int index = 0; index < count; index++)
                {
                    (string? md5, string? sha256) = (index % 8) switch
                    {
                        0 => (charts[0].Md5, charts[0].Sha256),
                        1 => (charts[1].Md5, null),
                        2 => (null, charts[0].Sha256),
                        3 => (index.ToString("x32"), null),
                        4 => (sharedMd5, null),
                        5 => (null, index.ToString("x64")),
                        6 => (null, sharedSha256),
                        _ => ((string?, string?))(charts[2].Md5, OtherSha256(index))
                    };
                    bool candidate = index % 8 == 3;
                    // 取込みは同じフォルダ内の同じハッシュを除くため、8件ごとにフォルダを分ける。
                    entries.Add(new BMSTableEntry
                    {
                        md5 = md5,
                        sha256 = sha256,
                        title = candidate ? "A target" : "entry " + index,
                        artist = candidate ? "fixture artist" : "entry artist",
                        memo = "memo " + index,
                        comment = "comment " + index,
                        level = index,
                        folder = "g" + index / 8
                    });
                }
            });
        var reference = new BMSTable
        {
            playlist_id = 4189,
            name = "Reference",
            symbol = "R",
            is_external_sync = false,
            Folder_order = ["reference"],
            entries =
            [
                new BMSTableEntry { md5 = charts[1].Md5, title = "r0", folder = "reference" },
                new BMSTableEntry { md5 = sharedMd5, title = "r1", folder = "reference" },
                new BMSTableEntry { sha256 = sharedSha256, title = "r2", folder = "reference" },
                new BMSTableEntry { sha256 = OtherSha256(15), title = "r3", folder = "reference" }
            ]
        };
        fixture.Playlist.BMSTables.Add(reference);
        fixture.Playlist.CommitBMSTableWithEntriesToDB(reference);
        ChartFile analyzed = fixture.Library.BmsCharts.Single(chart => chart.Md5 == charts[1].Md5);
        fixture.Library.BuildAndPersistInlineChartInfoForInstalledCharts("large_table", [analyzed]);
        fixture.Workspace.SchedulePlaylistLibraryIndexPrewarm("large_table");
        await fixture.Workspace.GetPlaylistLibraryIndexPrewarmTask();
        BMSTable table = fixture.Playlist.BMSTables[0];
        Assert.AreEqual(count, table.entries.Count, "前提: 重複除去で項目が減っていない。");
        Assert.AreEqual(0, fixture.Workspace.DetailViewState.Source.Rows?.Count ?? 0, "前提: 元集合は未作成。");

        await fixture.Refresh();

        PlaylistDetailSourceRow[] rows = [.. fixture.Workspace.DetailViewState.Source.Rows ?? []];
        CollectionAssert.AreEqual(table.entries.ToArray(), rows.Select(row => row.Entry).ToArray());
        string titleA = "A target", titleB = "B background 001", titleC = "B background 002";
        string[] expected = Enumerable.Range(0, count).Select(index =>
        {
            (bool owned, string md5, string sha256, string title, int? score, string symbols, PlaylistBaseCandidateState candidate) = (index % 8) switch
            {
                0 or 2 => (true, charts[0].Md5, charts[0].Sha256, titleA, (int?)10, "D", PlaylistBaseCandidateState.Owned),
                1 => (true, charts[1].Md5, charts[1].Sha256, titleB, 30, "D R", PlaylistBaseCandidateState.Owned),
                3 => (false, index.ToString("x32"), "", titleA, null, "D", PlaylistBaseCandidateState.Available),
                4 => (false, sharedMd5, "", "entry " + index, null, "D R", PlaylistBaseCandidateState.None),
                5 => (false, "", index.ToString("x64"), "entry " + index, null, "D", PlaylistBaseCandidateState.None),
                6 => (false, "", sharedSha256, "entry " + index, null, "D R", PlaylistBaseCandidateState.None),
                _ => (true, charts[2].Md5, charts[2].Sha256, titleC, 20, "D", PlaylistBaseCandidateState.Owned)
            };
            string number = index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return ("memo " + number, "comment " + number, number, owned, md5, sha256, title, score, symbols, candidate).ToString();
        }).ToArray();
        CollectionAssert.AreEqual(expected, rows.Select(row => (row.memo, row.comment, row.Level, row.IsOwned, row.hash, row.sha256,
            row.Title, row.score, row.RefTablesSymbols, row.BaseCandidateState).ToString()).ToArray());
        Assert.IsTrue(rows.Where((_, index) => index % 8 == 1).All(row => row.ChartNotes == 1));
        Assert.IsTrue(rows.Where(row => !row.IsOwned).All(row => row.ChartNotes == null));
        Assert.AreEqual("R", fixture.Workspace.DetailViewState.Source.Dependencies.ReferenceInput.Resolve(null, OtherSha256(15)).Symbols,
            "所持譜面と異なる項目側の SHA-256 も捕捉する。");
    }

    /// <summary>別表Bへの実workspace追加・property保存・削除と参照選択を同drainでAへ反映します。背景E/Hだけを増やし、必須出力以外の参照・投影・順序仕事が増えないことを確認します。</summary>
    [TestMethod]
    public async Task OtherTableEntryAndHeaderCommits_UpdateReferenceSearchAndSortLocally()
    {
        string q = "NEW_REFERENCE_SYMBOL_ONLY";
        while (TestRunDirectory.RootDirectory.Contains(q, StringComparison.OrdinalIgnoreCase))
        {
            q += "_";
        }
        Assert.IsFalse(TestRunDirectory.RootDirectory.Contains(q, StringComparison.OrdinalIgnoreCase));
        int[] small = await MeasureOtherTableReferenceFlow(16, q);
        int[] large = await MeasureOtherTableReferenceFlow(128, q);
        CollectionAssert.AreEqual(small, large, "変更数・表示依存が同じ実add/deleteではE/Hを増やしてもSQL・参照・投影の仕事量を増やしません。");
    }

    /// <summary>参照symbolだけに一致する同じ検索語で、背景規模ごとの実変更と局所仕事量を観測します。</summary>
    /// <param name="background">表示表と別表に準備する背景entry数。</param>
    /// <param name="q">実行rootと大小無視で一致せず、旧NEWのsort比較関係を保つNEW接頭辞の共通検索語。</param>
    private async Task<int[]> MeasureOtherTableReferenceFlow(int background, string q)
    {
        using var sql = new SqliteStatementObservation();
        await using var fixture = new Fixture(background, initializeEntryWriteConnection: sql.Attach, modelUiScheduler: new TestUiScheduler(() => null));
        var reference = new BMSTable
        {
            playlist_id = 4189,
            name = "Reference before",
            symbol = "REF",
            is_external_sync = false,
            Folder_order = ["background", "added"],
            entries = [.. Enumerable.Range(0, background).Select(index => new BMSTableEntry
            { md5 = (index + 500).ToString("x32"), title = "unrelated " + index, folder = "background" })]
        };
        fixture.Playlist.BMSTables.Add(reference);
        fixture.Playlist.CommitBMSTableWithEntriesToDB(reference);
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        var target = (PlaylistDetailRow)rows[0];
        var retained = (PlaylistDetailRow)rows[1];
        fixture.MainTable.SelectedIndex = 1;
        var modelWork = new List<string>(); var viewWork = new List<string>();
        fixture.Library.PlaylistReferenceWorkObserver = modelWork.Add;
        fixture.Workspace.DetailWorkObserver = viewWork.Add;
        int sqlStart = sql.Statements.Count;
        await fixture.Workspace.AddRowsToFolderAsync([target], reference, PlaylistFolderNode.CreateFolder("added"));
        fixture.Deliver();
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        // 正規登録済みのprimary表A（symbol空）も同じMD5 bucketに属し、空要素を含む既存joinを保つ。
        Assert.AreEqual(" REF", target.RefTablesSymbols);
        Assert.IsTrue(target.RefTablesNames.Contains("Reference before", StringComparison.Ordinal));
        Assert.AreSame(retained, rows[1]); Assert.AreEqual(1, fixture.MainTable.SelectedIndex);
        Assert.AreEqual(0, modelWork.Count(kind => kind is "reference_entry_captured" or "reference_entry_indexed"));
        Assert.AreEqual(1, modelWork.Count(kind => kind == "reference_bucket_update"));
        Assert.AreEqual(1, viewWork.Count(kind => kind == "playlist_reference_projection"));
        Assert.AreEqual(0, viewWork.Count(kind => kind is "playlist_dependency_index_entry" or "playlist_order_buffer"));
        Assert.AreEqual(2, rows.RealizedRowCount);
        SqliteStatementObservation.SqliteObservedStatement[] addSql = sql.Statements.Skip(sqlStart).Where(statement => statement.Sql.Contains("playlist_entry", StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert.IsTrue(addSql.Any(statement => statement.Sql.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase)));
        Assert.AreEqual(0, addSql.Sum(statement => statement.FullScanSteps));
        var workCounts = new List<int> { addSql.Length, addSql.Sum(statement => statement.RowCount), addSql.Sum(statement => statement.VmSteps),
            modelWork.Count, viewWork.Count(kind => kind is "playlist_reference_projection" or "playlist_order_write" or "playlist_detail_materialized"), rows.RealizedRowCount };
        Assert.IsTrue(viewWork.Count(kind => kind == "playlist_order_access") <= 4 * Math.Ceiling(Math.Log2(background)) + 4);

        var service = new PlaylistPropertySaveService(() => fixture.Playlist, () => null!,
            () => new CustomFolderOutputSettingsSnapshot());
        service.PlaylistPropertyCatalogChanged += (_, _) => { };
        service.PlaylistPropertySummaryDataRefreshRequested += (_, _) => { };
        var draft = new MainChartListCellEditContext(target, nameof(PlaylistDetailRow.memo),
            ChartOperationSourceScope.PlaylistOwned, MainViewOperationSection.Playlist);
        fixture.Workspace.BeginDetailEdit(draft); target.memo = "unsaved reference draft";
        using (PlaylistPropertyEditSession session = await service.CreateEditSessionAsync(reference)
            ?? throw new AssertFailedException("Property session was not created."))
        {
            session.Values.Name = "Reference after"; session.Values.Symbol = q;
            PlaylistPropertySaveCommit commit = (await service.TrySaveAsync(session, session.Values)).Commit
                ?? throw new AssertFailedException("Property save was not accepted.");
            Assert.IsNotNull(commit); Assert.IsNull(commit.Exception);
        }
        fixture.Deliver();
        Assert.AreEqual(" " + q, target.RefTablesSymbols);
        Assert.IsTrue(target.RefTablesNames.Contains("Reference after", StringComparison.Ordinal));
        Assert.AreEqual("unsaved reference draft", target.memo);
        Assert.AreEqual("entry memo", target.Entry.memo);
        await fixture.Workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(draft, "unsaved reference draft", commit: false));
        fixture.Workspace.InitializePlaylistDetailFilter(new ChartListFilterSnapshot(q, ChartModeFilter.All));
        fixture.Workspace.RequestPlaylistDetailSort(nameof(PlaylistDetailRow.RefTablesSymbols), ListSortDirection.Ascending);
        await fixture.Refresh();
        Assert.AreEqual(1, fixture.Workspace.DetailViewState.View.Rows.Count);
        fixture.Library.SynchronizeReferenceBMSTables([target.Entry.parent]); fixture.Deliver();
        Assert.AreEqual(0, fixture.Workspace.DetailViewState.View.Rows.Count);
        fixture.Library.SynchronizeReferenceBMSTables([target.Entry.parent, reference]); fixture.Deliver();
        Assert.AreEqual(1, fixture.Workspace.DetailViewState.View.Rows.Count);
        BMSTableEntry added = reference.entries.Single(entry => entry.folder == "added");
        modelWork.Clear(); viewWork.Clear(); sqlStart = sql.Statements.Count;
        await fixture.Workspace.DeleteSelectedEntriesAsync([new PlaylistDetailSourceRow(added, target.Chart).CreateViewRow()]);
        fixture.Deliver();
        Assert.AreEqual(0, fixture.Workspace.DetailViewState.View.Rows.Count);
        Assert.AreEqual("[0" + Resources.Num_songs + "]", fixture.MainTable.SummaryText);
        Assert.AreEqual(background, target.Entry.parent.entries.Count);
        Assert.AreEqual("entry memo", target.Entry.memo);
        SqliteStatementObservation.SqliteObservedStatement[] deleteSql = sql.Statements.Skip(sqlStart).Where(statement => statement.Sql.Contains("playlist_entry", StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert.IsTrue(deleteSql.Any(statement => statement.Sql.StartsWith("DELETE", StringComparison.OrdinalIgnoreCase)));
        Assert.AreEqual(0, deleteSql.Sum(statement => statement.FullScanSteps));
        workCounts.AddRange([deleteSql.Length, deleteSql.Sum(statement => statement.RowCount), deleteSql.Sum(statement => statement.VmSteps), modelWork.Count,
            viewWork.Count(kind => kind is "playlist_reference_projection" or "playlist_order_write" or "playlist_detail_materialized")]);
        sql.ThrowIfCallbackFailed();
        return [.. workCounts];
    }

    /// <summary>初回参照捕捉後・依存索引構築前の更新を実投影gateで配送し、採用時に同じ差分を反映します。採用前中止では候補を公開しません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReferenceCommit_DuringInitialProjectionIsBufferedBeforeDependencyRegistration(bool cancel)
    {
        await using var fixture = new Fixture(16, modelUiScheduler: new TestUiScheduler(() => null));
        BMSTable table = fixture.Playlist.BMSTables[0];
        var captured = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int visits = 0;
        fixture.Workspace.DetailWorkObserver = kind =>
        {
            if (kind != "playlist_source_projection" || Interlocked.Increment(ref visits) != 1) { return; }
            captured.TrySetResult(); release.Task.GetAwaiter().GetResult();
        };
        Task refresh = fixture.Refresh();
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(captured.Task, refresh, "first playlist projection");
            using LibraryFileMutationLease lease = fixture.Playlist.AcquirePlaylistMutationLease("reference_during_projection");
            using LibraryFileMutationCapability capability = lease.CreateMutationCapability();
            fixture.Playlist.CommitPlaylistHeaderEdits(new Dictionary<BMSTable, PlaylistHeaderEdit>
            { [table] = new() { Fields = PlaylistHeaderFields.Name | PlaylistHeaderFields.Symbol, Name = "Updated during build", Symbol = "DURING" } }, capability);
            fixture.Deliver();
            if (cancel) { fixture.Workspace.CancelDetailBuilds(); }
            release.TrySetResult(); await refresh;
            if (cancel)
            {
                Assert.AreEqual(0, fixture.Workspace.DetailViewState.Source.Rows.Count);
                Assert.AreEqual(0, fixture.Workspace.DetailViewState.View.Rows.Count);
                return;
            }
            Assert.AreEqual(16, fixture.Workspace.DetailViewState.Source.Rows.Count);
            Assert.IsTrue(fixture.Workspace.DetailViewState.Source.Rows.All(row => row.RefTablesSymbols == "DURING"));
            if (fixture.Workspace.DetailViewState.View.Rows[0] is not PlaylistDetailRow adopted)
            { throw new AssertFailedException("Playlist detail row was not adopted."); }
            Assert.AreEqual("DURING", adopted.RefTablesSymbols);
        }
        finally { release.TrySetResult(); await refresh; fixture.Workspace.DetailWorkObserver = null; }
    }

    /// <summary>同条件要求でも未配送参照を待ち、配送callbackと実Completionを区別します。要求取消は共有drainを取り消しません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReferenceCommit_SameViewWaitsForActualDeliveryAndCancellationKeepsSharedDrain(bool cancel)
    {
        await using var fixture = new Fixture(16, regularDelivery: true, modelUiScheduler: new TestUiScheduler(() => null));
        await fixture.DrainLibraryChanges(); await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        var target = (PlaylistDetailRow)rows[0];
        BMSTable table = target.Entry.parent;
        using (LibraryFileMutationLease lease = fixture.Playlist.AcquirePlaylistMutationLease("reference_same_view"))
        using (LibraryFileMutationCapability capability = lease.CreateMutationCapability())
        {
            fixture.Playlist.CommitPlaylistHeaderEdits(new Dictionary<BMSTable, PlaylistHeaderEdit>
            { [table] = new() { Fields = PlaylistHeaderFields.Symbol, Symbol = "PENDING" } }, capability);
        }
        Task shared = fixture.GetLibraryDelivery();
        Task refresh = fixture.Refresh();
        ScheduledScoreOperation? operation = null;
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(fixture.DeliveryRequested.Task, refresh, "reference delivery request");
            operation = await fixture.DeliveryScheduler.NextAsync();
            Assert.IsFalse(refresh.IsCompleted);
            operation.Run();
            Assert.AreEqual("PENDING", target.RefTablesSymbols);
            Assert.IsFalse(refresh.IsCompleted, "callbackだけでは生成元UI操作の終端ではありません。");
            if (cancel) { fixture.Workspace.CancelDetailBuilds(); await refresh; }
            Assert.IsFalse(shared.IsCompleted);
            operation.Complete(); await shared; await refresh;
            Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        }
        finally
        {
            operation?.Abort();
            while (fixture.DeliveryScheduler.TryTake(out ScheduledScoreOperation? queued)) { queued.Abort(); }
            fixture.Workspace.CancelDetailBuilds(); await refresh;
            try { await shared; } catch (TaskCanceledException) { }
        }
    }

    /// <summary>別表の実DB読込み後、参照入力の捕捉をgateで遅延させます。開いているAのentryを変えずにhydrationの公開だけでREFと検索を更新します。</summary>
    [TestMethod]
    public async Task OtherTableHydration_UpdatesExistingDetailAfterDelayedReferenceCapture()
    {
        await using var fixture = new Fixture(16, modelUiScheduler: new TestUiScheduler(() => null));
        var reference = new BMSTable { playlist_id = 4189, name = "Late reference", symbol = "LATE", entries = [] };
        fixture.Playlist.BMSTables.Add(reference); fixture.Playlist.CommitBMSTableWithEntriesToDB(reference);
        BMSTableEntry entry = fixture.Playlist.BMSTables[0].entries[0];
        using (LR2SongDBExtended db = fixture.DatabaseScope.OpenSongWrite(fixture.SongDb))
        { db.Execute("INSERT INTO playlist_entry(playlist_id,md5,title,folder,is_removed) VALUES(?,?,?,?,?);", reference.playlist_id, entry.md5, "hydrated", "late", 0); }
        reference.MarkEntriesNotLoaded();
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        var target = (PlaylistDetailRow)rows[0];
        Assert.AreEqual(string.Empty, target.RefTablesSymbols);
        var captured = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Library.PlaylistReferenceWorkObserver = kind =>
        { if (kind == "reference_entry_captured") { captured.TrySetResult(); release.Task.GetAwaiter().GetResult(); } };
        var hydration = Task.Run(() => fixture.Playlist.EnsurePlaylistEntriesLoaded(reference, "delayed_reference_hydration"));
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(captured.Task, hydration, "hydrated reference capture");
            Assert.AreEqual(string.Empty, target.RefTablesSymbols);
            Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
            release.TrySetResult(); await hydration; fixture.Deliver();
            // primary表Aの空symbolと、hydrationしたBのsymbolを正本表順で結合する。
            Assert.AreEqual(" LATE", target.RefTablesSymbols);
            Assert.IsTrue(GridKeywordSearchQuery.Parse("LATE").MatchesPlaylistDetail(fixture.Workspace.DetailViewState.Source.Rows[0]));
            Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        }
        finally { release.TrySetResult(); await hydration; fixture.Library.PlaylistReferenceWorkObserver = null; }
    }

    /// <summary>新hashをRで一回捕捉して元entryを保留し、既存r→R、新依存挿入、後続R→Sの順で公開します。Rの値をSへ付け替えて後続変更を失う実装を検出します。</summary>
    [TestMethod]
    public async Task NewEntryReferenceCapture_InsertsDependencyAtExactBoundaryBeforeFollowingCommit()
    {
        await using var fixture = new Fixture(16, modelUiScheduler: new TestUiScheduler(() => null));
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        BMSTable table = fixture.Playlist.BMSTables[0];
        const string md5 = "ffffffffffffffffffffffffffffffff";
        fixture.PauseDelivery = true;
        var work = new List<string>(); fixture.Library.PlaylistReferenceWorkObserver = work.Add;
        Assert.IsTrue(fixture.Playlist.AddPlaylistEntriesToFolderBMSTable(
            [new BMSTableEntry { md5 = md5, title = "new reference dependency" }], table, string.Empty));
        Assert.AreEqual(16, rows.Count, "新keyの捕捉Rへ既存入力が届く前は元receiptを公開しません。");
        using (LibraryFileMutationLease lease = fixture.Playlist.AcquirePlaylistMutationLease("following_reference_commit"))
        using (LibraryFileMutationCapability capability = lease.CreateMutationCapability())
        {
            fixture.Playlist.CommitPlaylistHeaderEdits(new Dictionary<BMSTable, PlaylistHeaderEdit>
            { [table] = new() { Fields = PlaylistHeaderFields.Symbol, Symbol = "AFTER" } }, capability);
        }
        Assert.AreEqual(1, work.Count(kind => kind == "reference_lookup"), "新依存一keyだけを一回捕捉します。");
        fixture.Deliver();
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreEqual(17, rows.Count);
        PlaylistDetailSourceRow added = fixture.Workspace.DetailViewState.Source.Rows.Single(row => row.hash == md5);
        Assert.AreEqual("AFTER", added.RefTablesSymbols);
        Assert.AreEqual("AFTER", rows.Cast<PlaylistDetailRow>().Single(row => row.hash == md5).RefTablesSymbols);
        Assert.AreEqual(1, work.Count(kind => kind == "reference_lookup"));
        Assert.AreEqual("[17" + Resources.Num_songs + "]", fixture.MainTable.SummaryText);
    }

    /// <summary>背景16/128件のwarm一件保守で未変更行・Rows・選択・未訪問行を保持し、旧入力は変えず対象値と専門警告を配送します。</summary>
    [TestMethod]
    [DataRow(16, false)]
    [DataRow(128, false)]
    [DataRow(16, true)]
    public async Task MaintenanceCommit_UpdatesOnlyDependentPlaylistInputs(int count, bool bmson)
    {
        await using var fixture = new Fixture(count, bmson, modelUiScheduler: new TestUiScheduler(() => null));
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        var first = (PlaylistDetailRow)rows[0];
        var unrelated = (PlaylistDetailRow)rows[1];
        PlaylistDetailSourceRow old = fixture.Workspace.DetailViewState.Source.Rows[0];
        fixture.MainTable.SelectedIndex = 1;
        var work = new List<string>();
        fixture.Workspace.DetailWorkObserver = work.Add;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        MaintenanceWorkflowResult result = fixture.Library.RescanResourceHealthCharts([old.OwnedCurrent]);
        watch.Stop();
        Assert.IsTrue(result.HasUpdates);
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreSame(first, rows[0]);
        Assert.AreSame(unrelated, rows[1]);
        Assert.AreEqual(1, fixture.MainTable.SelectedIndex);
        Assert.AreEqual(2, rows.RealizedRowCount);
        Assert.IsNull(old.WAVHealth);
        Assert.AreEqual(0, first.WAVHealth);
        Assert.IsFalse(first.HasHighlightedWarning, "資源欠損は通常一覧と同じく行全体を強調しません。");
        StringAssert.Contains(first.WarningTooltipText, string.Format(BeMusicSeeker.Properties.Resources.Warning_WavFilesNotFound, 0, 0, 1));
        Assert.IsFalse(string.IsNullOrWhiteSpace(first.WarningDigestText));
        Assert.AreEqual(1, work.Count(value => value == "playlist_source_projection"));
        Assert.AreEqual(0, work.Count(value => value == "playlist_dependency_index_entry"),
            "初回構築の逆引きを採用し、warm更新で背景entryを再列挙しません。");
        Assert.AreEqual(1, work.Count(value => value == "playlist_dependency_index_write"));
        Assert.AreEqual(1, fixture.Workspace.DetailViewState.Source.Rows.Count(row => row.WAVHealth == 0));
        Assert.IsNull(((PlaylistDetailRow)rows[count - 1]).WAVHealth);
        TestContext?.WriteLine("playlist count={0} bmson={1} warm_commit_delivery_ms={2:F3}", count, bmson, watch.Elapsed.TotalMilliseconds);
    }

    /// <summary>文字列更新と24/48・5の実カタログ確定を配送し、検索とmodeによる非表示からの加入・離脱を確認します。表固有level・memo・DBは保持します。</summary>
    [TestMethod]
    public async Task MetadataCommit_ReevaluatesHiddenDependenciesAndKeepsEntryValues()
    {
        await using var fixture = new Fixture(3, regularDelivery: true, modelUiScheduler: new TestUiScheduler(() => null));
        await fixture.DrainLibraryChanges();
        fixture.Workspace.InitializePlaylistDetailFilter(new ChartListFilterSnapshot("changed", ChartModeFilter._24KEYS | ChartModeFilter._48KEYS));
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        Assert.AreEqual(0, rows.Count);
        PlaylistDetailSourceRow target = fixture.Workspace.DetailViewState.Source.Rows[0];
        fixture.WriteFirst("Z changed");
        fixture.Library.AssignEncoding([target.OwnedCurrent], "utf-8");
        await fixture.DrainLibraryChanges();
        Assert.AreEqual(0, rows.Count, "検索に一致しても未選択modeの間は非表示を保ちます。");
        CatalogOwnedCollectionOwner catalog = OwnedChartCollectionTestSupport.GetOwnedCollectionOwner(fixture.Library);
        var gateway = new BmsLibraryDbGateway(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.SongDb);
        ChartFile current = fixture.Library.BmsCharts.Single(chart => ReferenceEquals(chart.Token, target.OwnedCurrent.Token));
        foreach (int mode in new[] { 24, 5, 48, 5, 24 })
        {
            current = current with { Mode = mode };
            gateway.UpsertSongs([current]);
            Assert.IsTrue(catalog.ApplyCommittedChartUpsert([current], out _));
            await fixture.DrainLibraryChanges();
            Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
            Assert.AreEqual(mode == 5 ? 0 : 1, rows.Count);
            if (mode != 5) { Assert.AreEqual(mode, ((PlaylistDetailRow)rows[0]).mode); }
        }
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreEqual(1, rows.Count);
        var row = (PlaylistDetailRow)rows[0];
        Assert.AreEqual("Z changed", row.Title);
        Assert.AreEqual("fixture artist", row.Artist);
        Assert.AreEqual("2.5", row.Level);
        Assert.AreEqual("entry memo", row.memo);
        // 追加・差替えの確定は識別を発行し直すため、最後に確定した現在値のtokenを採用していることを確認します。
        Assert.AreSame(fixture.Library.BmsCharts.Single(chart => chart.Path == current.Path).Token, row.Chart.Token);
        using LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.SongDb).OpenSongDbReadOnly();
        Assert.AreEqual("entry memo", db.ExecuteScalar<string>("SELECT memo FROM playlist_entry WHERE title = 'entry 0';"));
        Assert.AreEqual(2.5, db.ExecuteScalar<double>("SELECT level FROM playlist_entry WHERE title = 'entry 0';"));
    }

    /// <summary>MEMO空欄とその否定の初回集合を、実MEMO保存後の局所更新でも維持します。空欄への戻しで再加入・離脱することとDB確定を確認します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MemoBlankRegex_InitialAndCommittedUpdatesUseSamePredicate(bool negated)
    {
        await using var fixture = new Fixture(2, prepareTable: (_, entries) => entries[0].memo = string.Empty, modelUiScheduler: new TestUiScheduler(() => null));
        fixture.Workspace.InitializePlaylistDetailFilter(new ChartListFilterSnapshot((negated ? "-" : string.Empty) + "memo:re:^$", ChartModeFilter.All));
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        BMSTableEntry[] entries = fixture.Playlist.BMSTables.Single().entries.ToArray();
        Assert.AreEqual(1, rows.Count);
        Assert.AreSame(entries[negated ? 1 : 0], ((PlaylistDetailRow)rows[0]).Entry);
        fixture.Playlist.CommitBMSTableEntry(entries[0], new(nameof(PlaylistDetailRow.memo), "saved memo"), null);
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreEqual(negated ? 2 : 0, rows.Count);
        using (LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.SongDb).OpenSongDbReadOnly())
        { Assert.AreEqual("saved memo", db.ExecuteScalar<string>("SELECT memo FROM playlist_entry WHERE title = 'entry 0';")); }
        fixture.Playlist.CommitBMSTableEntry(entries[0], new(nameof(PlaylistDetailRow.memo), string.Empty), null);
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreEqual(1, rows.Count);
        Assert.AreSame(entries[negated ? 1 : 0], ((PlaylistDetailRow)rows[0]).Entry);
        using (LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.SongDb).OpenSongDbReadOnly())
        { Assert.AreEqual(string.Empty, db.ExecuteScalar<string>("SELECT memo FROM playlist_entry WHERE title = 'entry 0';")); }
    }

    /// <summary>TITLE正規表現の実表示後にMEMOをDB確定しても集合を変えず、実題名確定では同じ要求式から離脱・再加入します。MEMOだけ一致する非表示行の混入と局所更新時の式変質を検出します。</summary>
    [TestMethod]
    [DataRow(@"title:re:^\d$", "1", "A")]
    [DataRow(@"title:re:^\D$", "A", "1")]
    public async Task TitleRegex_EntryMemoCommitsPreserveMembershipAndMetadataChangesReevaluate(
        string expression, string matchingTitle, string otherTitle)
    {
        await using var fixture = new Fixture(2, prepareTable: (_, entries) => entries[1].memo = otherTitle, modelUiScheduler: new TestUiScheduler(() => null));
        fixture.WriteFirst(matchingTitle);
        fixture.Library.AssignEncoding([fixture.Library.BmsCharts[0]], "utf-8");
        fixture.Workspace.InitializePlaylistDetailFilter(new ChartListFilterSnapshot(expression, ChartModeFilter.All));
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        Assert.AreEqual(1, rows.Count);
        var target = (PlaylistDetailRow)rows[0];
        Assert.AreEqual(matchingTitle, target.Title);
        if (fixture.Workspace.DetailViewState.View.CurrentIdentity is not PlaylistRequestIdentity initialIdentity)
        { throw new AssertFailedException("初回表示の検索要求が採用されていません。"); }
        PlaylistPresentationIdentity presentation = initialIdentity.PresentationIdentity;
        var context = new MainChartListCellEditContext(target, nameof(PlaylistDetailRow.memo),
            ChartOperationSourceScope.PlaylistOwned, MainViewOperationSection.Playlist);
        fixture.Workspace.BeginDetailEdit(context);
        await fixture.Workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(context, "changed memo", commit: true));
        BMSTableEntry hidden = fixture.Playlist.BMSTables.Single().entries[1];
        fixture.Playlist.CommitBMSTableEntry(hidden, new(nameof(PlaylistDetailRow.memo), matchingTitle), null);
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreEqual(1, rows.Count);
        Assert.AreSame(target, rows[0]);
        Assert.AreEqual("changed memo", target.memo);
        using (LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.SongDb).OpenSongDbReadOnly())
        {
            Assert.AreEqual("changed memo", db.ExecuteScalar<string>("SELECT memo FROM playlist_entry WHERE title = 'entry 0';"));
            Assert.AreEqual(matchingTitle, db.ExecuteScalar<string>("SELECT memo FROM playlist_entry WHERE title = 'entry 1';"));
        }
        fixture.WriteFirst(otherTitle);
        fixture.Library.AssignEncoding([fixture.Library.BmsCharts[0]], "utf-8");
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreEqual(0, rows.Count);
        fixture.WriteFirst(matchingTitle);
        fixture.Library.AssignEncoding([fixture.Library.BmsCharts[0]], "utf-8");
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreEqual(1, rows.Count);
        Assert.AreSame(target.Entry, ((PlaylistDetailRow)rows[0]).Entry);
        Assert.AreEqual(matchingTitle, ((PlaylistDetailRow)rows[0]).Title);
        Assert.AreEqual(presentation, fixture.Workspace.DetailViewState.View.CurrentIdentity?.PresentationIdentity);
    }

    /// <summary>背景件数・実体化済み件数を増やしても、一件の題名移動は順序木の探索経路だけを訪問します。</summary>
    [TestMethod]
    [DataRow(16)]
    [DataRow(128)]
    public async Task MetadataSortMove_PreservesRealizedEntriesWithLogarithmicOrderWork(int count)
    {
        await using var fixture = new Fixture(count, modelUiScheduler: new TestUiScheduler(() => null));
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        PlaylistDetailRow[] realized = rows.Cast<PlaylistDetailRow>().ToArray();
        var work = new List<string>();
        fixture.Workspace.DetailWorkObserver = work.Add;
        int publications = 0;
        realized[0].PropertyChanged += (_, _) =>
        {
            Assert.IsFalse(System.Threading.Monitor.IsEntered(fixture.Workspace.DetailViewState.SyncRoot));
            Assert.IsFalse(System.Threading.Monitor.IsEntered(fixture.Workspace.DetailBuildState.SyncRoot));
            Assert.AreEqual("Z changed", realized[0].Title);
            publications++;
        };
        rows.CollectionChanged += (_, _) =>
        {
            Assert.IsFalse(System.Threading.Monitor.IsEntered(fixture.Workspace.DetailViewState.SyncRoot));
            Assert.IsFalse(System.Threading.Monitor.IsEntered(fixture.Workspace.DetailBuildState.SyncRoot));
            Assert.AreSame(realized[0], rows[count - 1]);
        };
        fixture.WriteFirst("Z changed");
        fixture.Library.AssignEncoding([fixture.Workspace.DetailViewState.Source.Rows[0].OwnedCurrent], "utf-8");
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreSame(realized[0], rows[count - 1]);
        Assert.AreEqual(count, rows.RealizedRowCount);
        Assert.IsTrue(publications > 0);
        Assert.AreEqual(0, work.Count(kind => kind == "playlist_order_buffer"));
        Assert.IsTrue(work.Count(kind => kind == "playlist_order_access") <= 6 * Math.Ceiling(Math.Log2(count)) + 6);
        Assert.IsTrue(work.Count(kind => kind == "playlist_order_write") <= 3);
        Assert.IsTrue(work.Count(kind => kind == "playlist_notification_buffer") <= 3);
        for (int index = 1; index < count; index++) { Assert.AreSame(realized[index], rows[index - 1]); }
    }

    /// <summary>順位workerのA/B更新を対象行に届け、memo draftと旧順序を保ってCompleteDetailEditのfinally後だけB/U/Aへ再配置します。</summary>
    [TestMethod]
    [DataRow(16)]
    [DataRow(128)]
    public async Task RankingChanges_PatchDependentEntriesAndDeferPositionUntilDraftEnds(int count)
    {
        await using var fixture = new Fixture(count, regularDelivery: true, oracleScores: true, modelUiScheduler: new TestUiScheduler(() => null));
        await fixture.DrainLibraryChanges();
        fixture.Workspace.RequestPlaylistDetailSort(nameof(PlaylistDetailRow.rankingLastupdate), ListSortDirection.Ascending);
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        var target = (PlaylistDetailRow)rows[0];
        var other = (PlaylistDetailRow)rows[1];
        var context = new MainChartListCellEditContext(target, nameof(PlaylistDetailRow.memo),
            ChartOperationSourceScope.PlaylistOwned, MainViewOperationSection.Playlist);
        fixture.Workspace.BeginDetailEdit(context);
        target.memo = "unsaved draft";
        var work = new List<string>();
        fixture.Workspace.DetailWorkObserver = work.Add;
        long revision = fixture.Library.CatalogRevision;
        fixture.ChangeRankings((0, 40), (1, 5));
        await fixture.DrainLibraryChanges();
        Assert.AreEqual(revision, fixture.Library.CatalogRevision);
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreSame(target, rows[0]);
        Assert.AreEqual(ScoreSnapshotTestSupport.RankingDate(40), target.rankingLastupdate);
        Assert.AreEqual("unsaved draft", target.memo);
        Assert.AreEqual("entry memo", target.Entry.memo);
        Assert.AreEqual(2, work.Count(kind => kind == "playlist_source_projection"));
        Assert.AreEqual(0, work.Count(kind => kind == "playlist_dependency_index_entry"));
        Assert.AreEqual(2, rows.RealizedRowCount);
        await fixture.Workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(context, "unsaved draft", commit: false));
        Assert.IsTrue(fixture.Workspace.CanBeginDetailEdit(context), "score更新を伴う編集取消の実終端でも開始gateを解除します。");
        Assert.AreSame(target, rows[2]);
        Assert.AreSame(other, rows[1]);
        Assert.AreEqual("entry 1", ((PlaylistDetailRow)rows[0]).Entry.title);
        Assert.AreEqual(30, ((PlaylistDetailRow)rows[0]).score);
        Assert.AreEqual("entry memo", target.memo);
        using (LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.SongDb).OpenSongDbReadOnly())
        { Assert.AreEqual("entry memo", db.ExecuteScalar<string>("SELECT memo FROM playlist_entry WHERE title = 'entry 0';")); }
        Assert.AreEqual(ScoreSnapshotTestSupport.RankingDate(40), target.rankingLastupdate);
        Assert.IsTrue(work.Count(kind => kind == "playlist_order_access") <= 12 * Math.Ceiling(Math.Log2(count)) + 12);
        Assert.AreEqual(0, work.Count(kind => kind == "playlist_order_buffer"));
    }

    /// <summary>正常な成績再読込みで記録が消えた所持/未所持行は個人成績を消去し、同じIDの順位・draft・編集中の位置を保持します。ID変更では前の順位も消去します。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ScoreReload_MissingRecordKeepsRankingUntilPlayerChangesAndDefersOrderUntilDraftEnds(bool owned)
    {
        await using var fixture = new Fixture(16, regularDelivery: true, oracleScores: true, modelUiScheduler: new TestUiScheduler(() => null));
        if (!owned) { fixture.Library.BmsCharts = fixture.Library.BmsCharts.Where(chart => chart.Md5 != fixture.ScoreHashes[1]).ToList(); }
        DateTime savedRankingDate = ScoreSnapshotTestSupport.RankingDate(30);
        await fixture.DrainLibraryChanges();
        fixture.Workspace.RequestPlaylistDetailSort(nameof(PlaylistDetailRow.score), ListSortDirection.Descending);
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        var target = (PlaylistDetailRow)rows[0];
        var other = (PlaylistDetailRow)rows[1];
        Assert.AreEqual("entry 1", target.Entry.title);
        Assert.AreEqual(owned, target.IsOwned);
        Assert.AreEqual(ClearType.HARD, target.clear);
        Assert.AreEqual(RankType.AA, target.rank);
        Assert.AreEqual(30, target.score); Assert.AreEqual(15d, target.rate); Assert.AreEqual(.15, target.rateDouble);
        Assert.AreEqual(100, target.totalnotes); Assert.AreEqual(7, target.minbp); Assert.AreEqual(24, target.maxcombo);
        Assert.AreEqual("  30/1000", target.rankingString);
        Assert.AreEqual(savedRankingDate, target.rankingLastupdate);
        var context = new MainChartListCellEditContext(target, nameof(PlaylistDetailRow.memo),
            owned ? ChartOperationSourceScope.PlaylistOwned : ChartOperationSourceScope.PlaylistMissing, MainViewOperationSection.Playlist);
        fixture.Workspace.BeginDetailEdit(context);
        target.memo = "unsaved draft";
        var work = new List<string>(); fixture.Workspace.DetailWorkObserver = work.Add;
        long revision = fixture.Library.CatalogRevision;
        fixture.RemoveScoreAndReload(1);
        await fixture.DrainLibraryChanges();
        Assert.IsTrue(fixture.Library.ScoreSnapshotReady);
        Assert.AreEqual(revision, fixture.Library.CatalogRevision);
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreSame(target, rows[0]); Assert.AreSame(other, rows[1]);
        Assert.AreEqual("unsaved draft", target.memo); Assert.AreEqual("entry memo", target.Entry.memo);
        Assert.AreEqual(owned ? ClearType.NO_PLAY : ClearType.NO_SONG, target.clear);
        Assert.AreEqual(RankType.INVALID, target.rank);
        Assert.IsNull(target.score); Assert.IsNull(target.rate); Assert.IsNull(target.rateDouble);
        Assert.IsNull(target.totalnotes); Assert.IsNull(target.minbp); Assert.IsNull(target.maxcombo);
        Assert.AreEqual("  30/1000", target.rankingString);
        Assert.AreEqual(savedRankingDate, target.rankingLastupdate);
        Assert.AreEqual(30, target.Chart.Score.Ranking);
        Assert.AreEqual(1000, target.Chart.Score.RankingNum);
        Assert.IsNull(target.Chart.Score.Score);
        Assert.AreEqual(0, work.Count(kind => kind is "playlist_dependency_index_entry" or "playlist_order_buffer"));
        Assert.AreEqual(2, rows.RealizedRowCount);
        await fixture.Workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(context, "unsaved draft", commit: false));
        Assert.AreSame(other, rows[0]); Assert.AreSame(target, rows[rows.Count - 1]);
        Assert.AreEqual("entry memo", target.memo);
        fixture.ReloadForDifferentPlayer();
        await fixture.DrainLibraryChanges();
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreSame(target, rows[rows.Count - 1]);
        Assert.AreEqual(string.Empty, target.rankingString);
        Assert.IsNull(target.rankingLastupdate);
        Assert.IsNull(target.Chart.Score.Ranking);
        Assert.IsNull(target.Chart.Score.RankingNum);
        Assert.IsNull(target.score);
        Assert.AreEqual(fixture.Library.ScoreSnapshotVersion, fixture.Workspace.DetailViewState.Source.LastBuiltScoreSnapshotVersion);
    }

    /// <summary>実DBの記録消去をscore-only通知から適用し、所持/未所持の未プレイ検索加入と旧score検索離脱を確認します。非表示sourceの旧成績保持も検出します。</summary>
    [TestMethod]
    [DataRow(true, true)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(false, false)]
    public async Task ScoreReload_MissingRecordUpdatesFilterMembership(bool owned, bool includeMissing)
    {
        await using var fixture = new Fixture(3, regularDelivery: true, oracleScores: true, modelUiScheduler: new TestUiScheduler(() => null));
        if (!owned) { fixture.Library.BmsCharts = fixture.Library.BmsCharts.Where(chart => chart.Md5 != fixture.ScoreHashes[1]).ToList(); }
        await fixture.DrainLibraryChanges();
        fixture.Workspace.InitializePlaylistDetailFilter(new ChartListFilterSnapshot(
            includeMissing ? owned ? "clear:NP" : "clear:nosong" : "score:>=20", ChartModeFilter.All));
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        Assert.AreEqual(!includeMissing, rows.Cast<PlaylistDetailRow>().Any(row => row.Entry.title == "entry 1"));
        int beforeCount = rows.Count;
        fixture.RemoveScoreAndReload(1);
        await fixture.DrainLibraryChanges();
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreEqual(includeMissing, rows.Cast<PlaylistDetailRow>().Any(row => row.Entry.title == "entry 1"));
        Assert.AreEqual(beforeCount + (includeMissing ? 1 : -1), rows.Count);
    }

    /// <summary>非所持entryの詳細独立通知を実解析・DB確定から配送し、全source再構築なしでノーツ数一件だけを反映します。</summary>
    [TestMethod]
    [DataRow(16)]
    [DataRow(128)]
    public async Task ChartInfoChange_PatchesOnlyUnownedDependentEntry(int count)
    {
        await using var fixture = new Fixture(count, modelUiScheduler: new TestUiScheduler(() => null));
        ChartFile file = fixture.Library.BmsCharts[0];
        fixture.Library.BmsCharts = fixture.Library.BmsCharts.Skip(1).ToList();
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        // fixtureのTitle順はB background群の後に未所持entry 0が一件だけ続きます。
        var target = (PlaylistDetailRow)rows[count - 1];
        Assert.AreEqual("entry 0", target.Entry.title);
        Assert.IsFalse(target.IsOwned);
        Assert.AreEqual(1, fixture.Workspace.DetailViewState.Source.Rows.Count(row =>
            StringComparer.OrdinalIgnoreCase.Equals(row.hash, file.Md5)
            || StringComparer.OrdinalIgnoreCase.Equals(row.sha256, file.Sha256)),
            "背景entryは異なるhashで、今回の詳細キーに依存するsourceは未所持の一行だけです。");
        var other = (PlaylistDetailRow)rows[0];
        Assert.IsNull(target.ChartNotes);
        var work = new List<string>();
        fixture.Workspace.DetailWorkObserver = work.Add;
        long revision = fixture.Library.CatalogRevision;
        // 成功時の詳細indexとparse-failure解除の公開を、実UIの予約→drainと同じ一batchで受け取ります。
        fixture.BatchNotificationsOnDelivery = true;
        ChartInfoInlineBuildResult built = fixture.Library.BuildAndPersistInlineChartInfoForInstalledCharts("playlist_detail_test", [file]);
        Assert.AreEqual(1, built.SuccessCount);
        Assert.AreEqual(0, built.ParseFailedCount);
        fixture.Deliver();
        using (LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.SongDb).OpenSongDbReadOnly())
        { Assert.AreEqual(1, db.ExecuteScalar<int>("SELECT notes FROM chart_info WHERE sha256 = ?;", file.Sha256)); }
        Assert.AreEqual(revision, fixture.Library.CatalogRevision);
        Assert.AreEqual(1, target.ChartNotes);
        Assert.AreEqual("2.5", target.Level);
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreSame(other, rows[0]);
        Assert.AreEqual(1, work.Count(kind => kind == "playlist_source_projection"));
        Assert.AreEqual(1, work.Count(kind => kind == "playlist_dependency_index_write"));
        Assert.AreEqual(0, work.Count(kind => kind == "playlist_dependency_index_entry"));
        Assert.AreEqual(0, work.Count(kind => kind == "playlist_order_buffer"));
        Assert.AreEqual(2, rows.RealizedRowCount, "対象と既訪問の背景一行だけを保持し、未訪問行を実体化しません。");
    }

    /// <summary>workerが登録した詳細投影のUI採用を保留し、通常配送が先行消費した後の再開で再適用・追加通知・背景実体化を行いません。</summary>
    [TestMethod]
    public async Task ChartInfoPatch_NormalDeliveryConsumesRegisteredProjectionBeforeUiApply()
    {
        bool hold = false;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = new Fixture(16, entryDeliveryScheduler: async action =>
        {
            if (hold) { entered.TrySetResult(); await release.Task; }
            action();
        }, modelUiScheduler: new TestUiScheduler(() => null));
        ChartFile file = fixture.Library.BmsCharts[0];
        fixture.Library.BmsCharts = fixture.Library.BmsCharts.Skip(1).ToList();
        fixture.Workspace.RequestPlaylistDetailSort(nameof(PlaylistDetailRow.ChartNotes), ListSortDirection.Ascending);
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        BMSTable table = fixture.Playlist.BMSTables[0];
        int oldPosition = rows.IndexOfSelectionIdentity(table.entries[0]);
        var target = (PlaylistDetailRow)rows[oldPosition];
        var background = (PlaylistDetailRow)rows[rows.IndexOfSelectionIdentity(table.entries[1])];
        Assert.IsNull(target.ChartNotes);
        fixture.PauseDelivery = true;
        fixture.BatchNotificationsOnDelivery = true;
        ChartInfoInlineBuildResult built = fixture.Library.BuildAndPersistInlineChartInfoForInstalledCharts("detail-patch-before-ui-apply", [file]);
        Assert.AreEqual(1, built.SuccessCount);
        using (LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.SongDb).OpenSongDbReadOnly())
        { Assert.AreEqual(1, db.ExecuteScalar<int>("SELECT notes FROM chart_info WHERE sha256 = ?;", file.Sha256)); }
        PlaylistRequestIdentity before = fixture.Workspace.DetailViewState.View.CurrentIdentity ?? throw new AssertFailedException();
        var request = new PlaylistBuildRequest
        {
            RequestVersion = fixture.Workspace.DetailBuildState.RequestVersion,
            Identity = PlaylistRequestFactory.CreateIdentity(before.Table, before.SelectionScope, before.FolderName, before.FilterType,
                before.KeywordFilter, before.ModeFilter, fixture.Workspace.CapturePlaylistDetailSortParameters(), fixture.Library.CatalogRevision,
                before.Table.PlaylistEntriesRevision, fixture.Library.GetScoreSnapshotForDiagnostics().Version, fixture.Library.ChartInfoIndexVersion, true)
        };
        var work = new List<string>();
        fixture.Workspace.DetailWorkObserver = work.Add;
        int notifications = 0;
        rows.CollectionChanged += (_, _) => notifications++;
        hold = true;
        Task<bool> patch = Task.Run(() => fixture.Workspace.TryPatchDetailSourceChartInfo(request, CancellationToken.None, out _, out _, out _, out _));
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, patch, "detail-patch-ui-apply-pending");
            Assert.IsNull(target.ChartNotes, "UI採用前は登録した新情報を表示へ先取りしません。");
            Assert.AreSame(target, rows[oldPosition]);
            fixture.Deliver();
            Assert.AreEqual(1, target.ChartNotes);
            Assert.AreSame(target, rows[15]);
            int published = notifications, realized = rows.RealizedRowCount, workCount = work.Count;
            release.TrySetResult();
            Assert.IsTrue(await patch);
            Assert.AreEqual(published, notifications);
            Assert.AreEqual(realized, rows.RealizedRowCount);
            Assert.AreEqual(workCount, work.Count, "先行consumerの反映版を採用し、順序・投影を再処理しません。");
            Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
            Assert.AreSame(background, rows[0]);
            Assert.AreEqual(2, rows.RealizedRowCount);
        }
        finally { hold = false; release.TrySetResult(); await patch; }
    }

    /// <summary>未配送catalogを必要とするentry追加を保留したまま別表を開いても、その後の配送で旧表entryが混入しません。</summary>
    [TestMethod]
    public async Task DeferredEntryCommit_DoesNotLeakIntoLaterTable()
    {
        await using var fixture = new Fixture(3, modelUiScheduler: new TestUiScheduler(() => null));
        await fixture.Refresh();
        BMSTable oldTable = fixture.Workspace.DetailViewState.Source.CurrentTable;
        fixture.PauseDelivery = true;
        fixture.WriteFirst("Z changed");
        fixture.Library.AssignEncoding([fixture.Library.BmsCharts[0]], "utf-8");
        Assert.IsTrue(fixture.Playlist.AddPlaylistEntriesToFolderBMSTable(
            [new BMSTableEntry { md5 = new string('f', 32), title = "old table added" }], oldTable, string.Empty));
        var otherTable = new BMSTable
        {
            playlist_id = 4190,
            name = "other",
            entries =
            [new BMSTableEntry { md5 = new string('e', 32), title = "other entry", folder = string.Empty }]
        };
        fixture.Playlist.BMSTables.Add(otherTable);
        fixture.Playlist.CommitBMSTableWithEntriesToDB(otherTable);
        fixture.Workspace.RequestDetailSelection(otherTable);
        // 別表の初回捕捉はすでにcatalog新版です。旧表保留はこの入力へ移しません。
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        var row = (PlaylistDetailRow)rows[0];
        fixture.Deliver();
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreEqual(1, rows.Count);
        Assert.AreSame(row, rows[0]);
        Assert.AreSame(otherTable.entries[0], row.Entry);
        Assert.AreEqual(1, fixture.Workspace.DetailViewState.Source.Rows.Count);
    }

    /// <summary>別表の実全保存で、現在開いている表のRows・入力・実体化を作り直しません。局所entry操作の接続は別ケースが担います。</summary>
    [TestMethod]
    public async Task UnrelatedTableFullSave_PreservesCurrentPresentation()
    {
        await using var fixture = new Fixture(3, modelUiScheduler: new TestUiScheduler(() => null));
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        var row = (PlaylistDetailRow)rows[0];
        var other = new BMSTable
        {
            playlist_id = 4191,
            name = "other",
            entries =
            [new BMSTableEntry { md5 = new string('e', 32), title = "unrelated", folder = string.Empty }]
        };
        fixture.Playlist.BMSTables.Add(other);
        var work = new List<string>();
        fixture.Workspace.DetailWorkObserver = work.Add;
        fixture.Playlist.CommitBMSTableWithEntriesToDB(other);
        await fixture.Workspace.WaitForDetailBuildIdleAsync();
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreSame(row, rows[0]);
        Assert.AreEqual(0, work.Count(kind => kind == "playlist_source_projection"));
        Assert.AreEqual(0, work.Count(kind => kind == "playlist_order_buffer"));
    }

    /// <summary>同一receiptの後半が未配送catalogを要するとき、前半のfolder変更も表示へ先行適用しません。</summary>
    [TestMethod]
    public async Task EntryReceipt_WaitsAtomicallyForAllRequiredLookups()
    {
        await using var fixture = new Fixture(3, modelUiScheduler: new TestUiScheduler(() => null));
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        var first = (PlaylistDetailRow)rows[0];
        BMSTable table = first.Entry.parent;
        string originalFolder = first.Folder;
        fixture.PauseDelivery = true;
        fixture.WriteFirst("Z changed");
        fixture.Library.AssignEncoding([first.Chart], "utf-8");
        Assert.IsTrue(fixture.Playlist.AddPlaylistEntriesToFolderBMSTable(
            [first.Entry, new BMSTableEntry { md5 = new string('f', 32), title = "new member" }], table, "moved"));
        Assert.AreEqual("moved", first.Entry.folder);
        Assert.AreEqual(originalFolder, first.Folder);
        Assert.AreEqual(3, rows.Count);
        fixture.Deliver();
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreEqual("moved", first.Folder);
        Assert.AreEqual(4, rows.Count);
        Assert.AreEqual(4, fixture.Workspace.DetailViewState.Source.Rows.Count);
    }

    /// <summary>少数削除のsource位置更新は末尾一件だけで、表示の明示sortと同値EntryOrderを維持します。</summary>
    [TestMethod]
    [DataRow(16)]
    [DataRow(128)]
    public async Task EntryRemoval_ChangesOnlyAffectedSourcePositions(int count)
    {
        await using var fixture = new Fixture(count, modelUiScheduler: new TestUiScheduler(() => null));
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        var first = (PlaylistDetailRow)rows[0];
        var next = (PlaylistDetailRow)rows[1];
        var work = new List<string>();
        fixture.Workspace.DetailWorkObserver = work.Add;
        Assert.IsTrue(fixture.Playlist.RemoveEntriesBMSTable([first.Entry], first.Entry.parent));
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreSame(next, rows[0]);
        Assert.AreEqual(count - 1, rows.Count);
        Assert.AreEqual("[" + (count - 1) + Resources.Num_songs + "]", fixture.MainTable.SummaryText);
        Assert.AreEqual(1, work.Count(kind => kind == "playlist_dependency_position_write"));
        Assert.AreEqual(0, work.Count(kind => kind == "playlist_order_buffer"));
        Assert.IsTrue(work.Count(kind => kind == "playlist_order_access") <= 4 * Math.Ceiling(Math.Log2(count)) + 4);
        fixture.Workspace.RequestPlaylistDetailSort(nameof(PlaylistDetailRow.Title), ListSortDirection.Ascending);
        await fixture.Refresh();
        if (fixture.Workspace.DetailViewState.View.Rows[0] is not PlaylistDetailRow adopted)
        { throw new AssertFailedException("Playlist detail row was not adopted."); }
        Assert.AreSame(next.Entry, adopted.Entry);
    }

    /// <summary>大文字小文字と数値表記が既存比較器で同値ならEntryOrderを保ち、実キー変更時だけ対象参照を移動します。</summary>
    [TestMethod]
    [DataRow(nameof(PlaylistDetailRow.Title))]
    [DataRow(nameof(PlaylistDetailRow.Folder))]
    public void LocalSort_UsesSemanticEqualityAndConfirmedEntryOrder(string column)
    {
        var table = new BMSTable();
        var input = Enumerable.Range(0, 3).Select(index => new PlaylistDetailSourceRow(
            new BMSTableEntry { md5 = index.ToString("x32"), title = "same", folder = "2", parent = table },
            null, entryOrder: index)).ToList();
        PlaylistRequestIdentity identity = PlaylistRequestFactory.CreateIdentity(table, PlaylistDetailSelectionScope.OrdinaryRoot, null,
            PlaylistDetailFilter.PlaylistFilter, string.Empty, ChartModeFilter.All,
            new ChartListSortParameters { ColumnsName = column, Direction = ListSortDirection.Ascending }, 0, 0, 0, 0, true);
        var rows = new PlaylistDetailVirtualView(input, identity: identity);
        var first = (PlaylistDetailRow)rows[0];
        var middle = (PlaylistDetailRow)rows[1];
        var last = (PlaylistDetailRow)rows[2];
        PlaylistEntryValue equal = column == nameof(PlaylistDetailRow.Title)
            ? input[1].EntryValue with { Title = "SAME" } : input[1].EntryValue with { Folder = "02" };
        var equalRow = new PlaylistDetailSourceRow(input[1].Entry, null, entryValue: equal, entryOrder: 1);
        rows.ApplyChange(input[1], equalRow, identity, false);
        rows.PublishChanges();
        Assert.AreSame(first, rows[0]); Assert.AreSame(middle, rows[1]); Assert.AreSame(last, rows[2]);
        PlaylistEntryValue changed = column == nameof(PlaylistDetailRow.Title) ? equal with { Title = "a" } : equal with { Folder = "1" };
        var changedRow = new PlaylistDetailSourceRow(input[1].Entry, null, entryValue: changed, entryOrder: 1);
        rows.ApplyChange(equalRow, changedRow, identity, false);
        rows.PublishChanges();
        Assert.AreSame(middle, rows[0]); Assert.AreSame(first, rows[1]); Assert.AreSame(last, rows[2]);
    }

    /// <summary>
    /// 挿入・同値の置換・移動・除去の後も、選択・UI Automation・表示行の位置照会が現在の並びと一致し、除去した項目は-1になることを確認します。
    /// 照会を挟まずに続けて変更する場合も含め、古い位置のまま照会・置換・除去する誤りと、作成直後の照会での無駄な探索を検出します。
    /// </summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void LocalChanges_LocateEveryEntryAtItsCurrentPosition(bool locateAfterEachChange)
    {
        var table = new BMSTable();
        PlaylistDetailSourceRow Row(string title, long order)
            => new(new BMSTableEntry { md5 = order.ToString("x32"), title = title, parent = table }, null, entryOrder: order);
        PlaylistDetailSourceRow Renamed(PlaylistDetailSourceRow row, string title)
            => new(row.Entry, null, entryValue: row.EntryValue with { Title = title }, entryOrder: row.EntryOrder);
        PlaylistDetailSourceRow b = Row("b", 0), d = Row("d", 1), f = Row("f", 2), h = Row("h", 3);
        PlaylistDetailSourceRow[] all = [b, d, f, h, Row("a", 4)];
        PlaylistRequestIdentity identity = PlaylistRequestFactory.CreateIdentity(table, PlaylistDetailSelectionScope.OrdinaryRoot, null,
            PlaylistDetailFilter.PlaylistFilter, string.Empty, ChartModeFilter.All,
            new ChartListSortParameters { ColumnsName = nameof(PlaylistDetailRow.Title), Direction = ListSortDirection.Ascending }, 0, 0, 0, 0, true);
        var work = new List<string>();
        var rows = new PlaylistDetailVirtualView([b, d, f, h], work.Add, identity);
        object removedRow = rows[0], lastRow = rows[3];

        void AssertPositions(params long[] expected)
        {
            Assert.AreEqual(expected.Length, rows.Count);
            for (int index = 0; index < expected.Length; index++)
            {
                object? entry = rows.GetSelectionIdentity(index);
                Assert.AreSame(all[expected[index]].Entry, entry);
                Assert.AreEqual(index, rows.IndexOfSelectionIdentity(entry));
                Assert.AreEqual(index, rows.IndexOfAutomationIdentity(entry));
            }
        }
        void Change(PlaylistDetailSourceRow? before, PlaylistDetailSourceRow? after, params long[] expected)
        {
            rows.ApplyChange(before, after, identity, deferPosition: false);
            rows.PublishChanges();
            if (locateAfterEachChange) { AssertPositions(expected); }
        }
        Assert.AreEqual(4, work.Count(kind => kind == "playlist_order_buffer"));
        AssertPositions(0, 1, 2, 3);
        Assert.AreEqual(0, work.Count(kind => kind == "playlist_order_access"), "作成時の位置が正しい間は並び順を探索しません。");

        Change(null, all[4], 4, 0, 1, 2, 3);
        Change(d, Renamed(d, "D"), 4, 0, 1, 2, 3);
        Change(f, Renamed(f, "0"), 2, 4, 0, 1, 3);
        Change(b, null, 2, 4, 1, 3);

        AssertPositions(2, 4, 1, 3);
        Assert.AreEqual(3, rows.IndexOf(lastRow));
        Assert.AreEqual(-1, rows.IndexOf(removedRow));
        Assert.AreEqual(-1, rows.IndexOfSelectionIdentity(b.Entry));
        Assert.AreEqual(-1, rows.IndexOfAutomationIdentity(b.Entry));
        Assert.AreEqual(-1, rows.IndexOfSelectionIdentity(null));
        Assert.AreEqual(-1, rows.IndexOfAutomationIdentity(null));
        Assert.AreEqual("D", ((PlaylistDetailRow)rows[2]).Title);
    }

    /// <summary>正規セル保存のLevel確定差分は同じRowsで並びを変え、memo確定差分は依存keyword所属だけを外します。</summary>
    [TestMethod]
    [DataRow(16)]
    [DataRow(128)]
    public async Task EntryEdits_UpdateLevelOrderAndMemoFilterLocally(int count)
    {
        await using var fixture = new Fixture(count, modelUiScheduler: new TestUiScheduler(() => null));
        fixture.Workspace.InitializePlaylistDetailFilter(new ChartListFilterSnapshot("memo", ChartModeFilter.All));
        fixture.Workspace.RequestPlaylistDetailSort(nameof(PlaylistDetailRow.Level), ListSortDirection.Ascending);
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        var target = (PlaylistDetailRow)rows[0];
        var next = (PlaylistDetailRow)rows[1];
        int selectionDepth = 0, orderNotifications = 0;
        rows.SelectionUpdateStarting += (_, _) => { Assert.AreEqual(0, selectionDepth); selectionDepth++; };
        rows.SelectionUpdateCompleted += (_, _) => { Assert.AreEqual(1, selectionDepth); selectionDepth--; };
        rows.CollectionChanged += (_, _) => { Assert.AreEqual(1, selectionDepth, "順序通知は選択scope内へ含めます。"); orderNotifications++; };
        var work = new List<string>();
        fixture.Workspace.DetailWorkObserver = work.Add;
        var level = new MainChartListCellEditContext(target, nameof(PlaylistDetailRow.Level),
            ChartOperationSourceScope.PlaylistOwned, MainViewOperationSection.Playlist);
        fixture.Workspace.BeginDetailEdit(level);
        target.Level = "4";
        await fixture.Workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(level, "4", commit: true));
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreSame(target, rows[count - 1]);
        Assert.AreSame(next, rows[0]);
        Assert.AreEqual("4", target.Level);
        var memo = new MainChartListCellEditContext(target, nameof(PlaylistDetailRow.memo),
            ChartOperationSourceScope.PlaylistOwned, MainViewOperationSection.Playlist);
        fixture.Workspace.BeginDetailEdit(memo);
        target.memo = "removed from query";
        await fixture.Workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(memo, "removed from query", commit: true));
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreEqual(count - 1, rows.Count);
        Assert.AreSame(next, rows[0]);
        Assert.AreEqual(-1, rows.IndexOf(target));
        Assert.AreEqual(0, selectionDepth); Assert.AreEqual(2, orderNotifications);
        Assert.AreEqual(1, rows.RealizedRowCount, "削除したtarget以外の背景を実体化しません。");
        Assert.AreEqual(0, work.Count(kind => kind == "playlist_detail_materialized"));
        Assert.AreEqual(2, work.Count(kind => kind == "playlist_source_projection"));
        Assert.AreEqual(0, work.Count(kind => kind == "playlist_dependency_index_entry"));
        Assert.AreEqual(0, work.Count(kind => kind == "playlist_order_buffer"));
        Assert.IsTrue(work.Count(kind => kind == "playlist_order_access") <= 10 * Math.Ceiling(Math.Log2(count)) + 10);
    }

    /// <summary>実改名操作の公開後にroot表示を再構築せず、選択folder自身の改名時だけ新選択を評価します。明示folder順はtree、詳細Folder列は自然順です。</summary>
    [TestMethod]
    [DataRow(16, false)]
    [DataRow(128, false)]
    [DataRow(16, true)]
    [DataRow(128, true)]
    public async Task WorkspaceRenameFolder_UsesReceiptAndRefreshesOnlyRemappedSelection(int count, bool selectedFolder)
    {
        await using var fixture = new Fixture(count, firstFolder: "source", modelUiScheduler: new TestUiScheduler(() => null));
        BMSTable table = fixture.Playlist.BMSTables.Single();
        if (selectedFolder) { fixture.Workspace.RequestDetailSelection(table, PlaylistFolderNode.CreateFolder("source")); }
        fixture.Workspace.RequestPlaylistDetailSort(nameof(PlaylistDetailRow.Folder), ListSortDirection.Ascending);
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        var target = (PlaylistDetailRow)rows[selectedFolder ? 0 : count - 1];
        PlaylistDetailRow? background = selectedFolder ? null : (PlaylistDetailRow)rows[0];
        int reloads = 0;
        Task reload = Task.CompletedTask;
        fixture.Workspace.PlaylistDetailReloadRefreshRequested += (_, _) => { reloads++; reload = fixture.Refresh(); };
        var work = new List<string>();
        fixture.Workspace.DetailWorkObserver = work.Add;
        var published = new List<(string[] Nodes, int Saved)>();
        table.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(BMSTable.FolderNodes)) { return; }
            using LR2SongDBExtended database = new BmsLibraryDbGateway(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.SongDb).OpenSongDbReadOnly();
            published.Add((table.FolderNodes.Where(node => !node.IsSpecial).Select(node => node.FolderName).ToArray(),
                database.ExecuteScalar<int>("SELECT count(*) FROM playlist_entry WHERE folder='a';")));
        };
        await fixture.Workspace.RenameFolderAsync(table, PlaylistFolderNode.CreateFolder("source"), "a");
        await reload;
        Assert.IsTrue(published.Count > 0, "改名の確定構成通知が操作終端までに届きます。");
        foreach ((string[] Nodes, int Saved) value in published) { CollectionAssert.AreEqual(new[] { "background", "a" }, value.Nodes); Assert.AreEqual(1, value.Saved); }
        CollectionAssert.AreEqual(new[] { "background", "a" }, table.folder_list.ToArray());
        Assert.AreEqual("a", table.entries[0].folder);
        Assert.AreEqual(1, work.Count(kind => kind == "playlist_source_projection"));
        if (selectedFolder)
        {
            Assert.AreEqual(1, reloads);
            Assert.AreEqual("a", fixture.Workspace.CapturePlaylistDetailSelection().FolderName);
            Assert.AreEqual(1, fixture.Workspace.DetailViewState.View.Rows.Count);
            if (fixture.Workspace.DetailViewState.View.Rows[0] is not PlaylistDetailRow adopted)
            { throw new AssertFailedException("Renamed folder was not presented."); }
            Assert.AreSame(target.Entry, adopted.Entry);
            Assert.AreEqual("a", adopted.Folder);
            Assert.AreEqual(1, work.Count(kind => kind == "playlist_dependency_index_entry"));
            Assert.AreEqual(1, work.Count(kind => kind == "playlist_order_buffer"));
        }
        else
        {
            Assert.AreEqual(0, reloads);
            Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
            Assert.AreSame(target, rows[0]);
            Assert.AreSame(background, rows[1]);
            Assert.AreEqual(2, rows.RealizedRowCount);
            Assert.AreEqual("a", target.Folder);
            Assert.AreEqual(0, work.Count(kind => kind == "playlist_dependency_index_entry"));
            Assert.AreEqual(0, work.Count(kind => kind == "playlist_order_buffer"));
            Assert.IsTrue(work.Count(kind => kind == "playlist_order_access") <= 6 * Math.Ceiling(Math.Log2(count)) + 6);
        }
    }

    /// <summary>実delete/dropを局所反映し、同表移動後の新entryでMEMO保存しても参照だけに一致するfilterと表示を保持します。16→128の背景では移動・保存を別区間で観測します。</summary>
    [TestMethod]
    [DataRow(16, false)]
    [DataRow(128, false)]
    [DataRow(16, true)]
    [DataRow(128, true)]
    public async Task WorkspaceDeleteOrDrop_DoesNotRequestDuplicateDetailRefresh(int count, bool drop)
    {
        const string referenceSymbol = "MOVE_REF";
        await using var fixture = new Fixture(count, firstFolder: "source", prepareTable: drop ? (prepared, entries) =>
        {
            prepared.symbol = referenceSymbol;
            // source/targetの双方に別譜面を残し、空folder用dummyを作らず同表移動を検証する。
            entries[1].folder = "source";
        }
        : null, modelUiScheduler: new TestUiScheduler(() => null));
        if (drop) { fixture.Workspace.InitializePlaylistDetailFilter(new ChartListFilterSnapshot(referenceSymbol, ChartModeFilter.All)); }
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        var first = (PlaylistDetailRow)rows[0];
        var next = (PlaylistDetailRow)rows[1];
        BMSTable table = first.Entry.parent;
        int reloads = 0;
        fixture.Workspace.PlaylistDetailReloadRefreshRequested += (_, _) => reloads++;
        var work = new List<string>();
        var modelWork = new List<string>();
        fixture.Workspace.DetailWorkObserver = work.Add;
        fixture.Library.PlaylistReferenceWorkObserver = modelWork.Add;
        if (drop)
        {
            Assert.AreEqual(count, rows.Count);
            Assert.AreEqual(referenceSymbol, first.RefTablesSymbols);
            Assert.AreEqual(table.name, first.RefTablesNames);
            await fixture.Workspace.AddRowsToFolderAsync([first], table, PlaylistFolderNode.CreateFolder("background"));
            fixture.Deliver();
            Assert.AreEqual(count, rows.Count);
            if (rows[0] is not PlaylistDetailRow adopted) { throw new AssertFailedException("Dropped entry was not presented."); }
            Assert.AreEqual("background", adopted.Entry.folder);
            Assert.AreEqual(first.Entry.md5, adopted.Entry.md5);
            Assert.AreNotSame(first.Entry, adopted.Entry);
            Assert.IsFalse(table.ContainsEntry(first.Entry));
            Assert.IsTrue(table.ContainsEntry(adopted.Entry));
            Assert.AreSame(next, rows[1]);
            Assert.AreEqual(referenceSymbol, adopted.RefTablesSymbols);
            Assert.AreEqual(table.name, adopted.RefTablesNames);
            using (LR2SongDBExtended db = fixture.DatabaseScope.OpenSongWrite(fixture.SongDb))
            { Assert.AreEqual("background", db.ExecuteScalar<string>("SELECT folder FROM playlist_entry WHERE title = 'entry 0';")); }
            Assert.AreEqual(1, work.Count(kind => kind == "playlist_source_projection"));
            Assert.AreEqual(1, work.Count(kind => kind == "playlist_detail_materialized"));
            Assert.AreEqual(2, rows.RealizedRowCount);
            Assert.AreEqual(0, modelWork.Count(kind => kind is "reference_lookup" or "reference_entry_captured" or "reference_entry_indexed"));
            Assert.AreEqual(0, reloads);
            Assert.AreEqual(0, work.Count(kind => kind is "playlist_dependency_index_entry" or "playlist_order_buffer"));
            Assert.IsTrue(work.Count(kind => kind == "playlist_order_access") <= 10 * Math.Ceiling(Math.Log2(count)) + 10);

            work.Clear(); modelWork.Clear();
            var memo = new MainChartListCellEditContext(adopted, nameof(PlaylistDetailRow.memo),
                ChartOperationSourceScope.PlaylistOwned, MainViewOperationSection.Playlist);
            fixture.Workspace.BeginDetailEdit(memo);
            adopted.memo = "saved after folder move";
            await fixture.Workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(memo, "saved after folder move", commit: true));
            fixture.Deliver();
            // filter語は参照symbolだけに存在する。後続の実保存でも欠落して表示から外れてはならない。
            Assert.AreEqual(referenceSymbol, adopted.RefTablesSymbols);
            Assert.AreEqual(table.name, adopted.RefTablesNames);
            Assert.AreEqual(count, rows.Count);
            Assert.AreSame(adopted, rows[0]);
            Assert.AreSame(next, rows[1]);
            Assert.AreEqual("source", next.Folder);
            Assert.AreEqual("entry memo", next.memo);
            Assert.AreEqual("saved after folder move", adopted.Entry.memo);
            using (LR2SongDBExtended db = fixture.DatabaseScope.OpenSongWrite(fixture.SongDb))
            {
                Assert.AreEqual("background", db.ExecuteScalar<string>("SELECT folder FROM playlist_entry WHERE title = 'entry 0';"));
                Assert.AreEqual("saved after folder move", db.ExecuteScalar<string>("SELECT memo FROM playlist_entry WHERE title = 'entry 0';"));
                Assert.AreEqual(count, db.ExecuteScalar<int>("SELECT COUNT(*) FROM playlist_entry WHERE playlist_id = ?;", table.playlist_id));
            }
            Assert.AreEqual(1, work.Count(kind => kind == "playlist_source_projection"));
            Assert.AreEqual(0, work.Count(kind => kind == "playlist_detail_materialized"));
            Assert.AreEqual(2, rows.RealizedRowCount);
            Assert.AreEqual(0, modelWork.Count(kind => kind is "reference_lookup" or "reference_entry_captured" or "reference_entry_indexed"));
        }
        else
        {
            object survivor = rows.GetSelectionIdentity(2);
            int starts = 0, completions = 0, changes = 0;
            rows.SelectionUpdateStarting += (_, _) => starts++;
            rows.SelectionUpdateCompleted += (_, _) =>
            {
                completions++;
                if (rows.IndexOfSelectionIdentity(first.Entry) < 0)
                {
                    Assert.AreEqual(-1, rows.IndexOfSelectionIdentity(next.Entry));
                    Assert.AreEqual(0, rows.IndexOfSelectionIdentity(survivor));
                }
            };
            rows.CollectionChanged += (_, _) => { changes++; Assert.AreEqual(starts - 1, completions); };
            await fixture.Workspace.DeleteSelectedEntriesAsync([first, next]);
            Assert.AreEqual(count - 2, rows.Count);
            Assert.AreSame(survivor, rows.GetSelectionIdentity(0));
            Assert.AreEqual(starts, completions);
            Assert.AreEqual(2, changes);
            Assert.AreEqual(0, work.Count(kind => kind == "playlist_detail_materialized"));
            Assert.AreEqual(0, rows.RealizedRowCount);
            Assert.IsFalse(table.ContainsEntry(first.Entry));
            Assert.IsFalse(table.ContainsEntry(next.Entry));
        }
        Assert.AreEqual(0, reloads);
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreEqual(0, work.Count(kind => kind == "playlist_dependency_index_entry"));
        Assert.AreEqual(0, work.Count(kind => kind == "playlist_order_buffer"));
        Assert.IsTrue(work.Count(kind => kind == "playlist_order_access") <= 10 * Math.Ceiling(Math.Log2(count)) + 10);
    }

    /// <summary>実workspace削除の2→1ではMD5/SHA入力を保持し、最後の依存が消えた終端だけ解放します。別表のowner値と捕捉済み旧入力は残ります。</summary>
    [TestMethod]
    public async Task EntryDeletion_ReleasesOnlyLastReferenceDependencyAndPreservesOldInput()
    {
        await using var fixture = new Fixture(3, prepareTable: (prepared, entries) =>
        {
            prepared.symbol = "DETAIL";
            entries[1].md5 = entries[0].md5;
            entries[1].sha256 = entries[0].sha256;
            // 正規取込みは同folder内の同hashを重複排除するため、二つの実依存を別folderへ置く。
            entries[1].folder = "duplicate";
        }, modelUiScheduler: new TestUiScheduler(() => null));
        BMSTable table = fixture.Playlist.BMSTables[0];
        string md5 = table.entries[0].md5;
        string sha256 = table.entries[0].sha256;
        var owner = new BMSTable
        {
            playlist_id = 4189,
            name = "Retained reference",
            symbol = "KEEP",
            is_external_sync = false,
            entries = [new BMSTableEntry { md5 = md5, sha256 = sha256, title = "md5 owner" },
                new BMSTableEntry { sha256 = sha256, title = "sha owner" }]
        };
        fixture.Playlist.BMSTables.Add(owner);
        fixture.Playlist.CommitBMSTableWithEntriesToDB(owner);
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        var first = (PlaylistDetailRow)rows[0];
        var second = (PlaylistDetailRow)rows[1];
        var retained = (PlaylistDetailRow)rows[2];
        List<PlaylistDetailSourceRow> source = fixture.Workspace.DetailViewState.Source.Rows;
        PlaylistDetailDependencies dependencies = fixture.Workspace.DetailViewState.Source.Dependencies
            ?? throw new AssertFailedException("Detail dependencies were not adopted.");
        ChartListReferenceInput oldInput = dependencies.ReferenceInput
            ?? throw new AssertFailedException("Reference input was not adopted.");
        PlaylistReferenceDisplay oldMd5 = oldInput.Resolve(md5, null);
        PlaylistReferenceDisplay oldSha = oldInput.Resolve(null, sha256);
        Assert.IsTrue(oldMd5.Names.Contains(owner.name, StringComparison.Ordinal));
        Assert.AreEqual("KEEP", oldSha.Symbols);

        await fixture.Workspace.DeleteSelectedEntriesAsync([first]); fixture.Deliver();
        Assert.AreEqual(2, rows.Count);
        Assert.AreSame(second, rows[0]);
        Assert.AreSame(retained, rows[1]);
        Assert.AreEqual(oldMd5.Symbols, dependencies.ReferenceInput.Resolve(md5, null).Symbols);
        Assert.AreEqual(oldMd5.Names, dependencies.ReferenceInput.Resolve(md5, null).Names);
        Assert.AreEqual(oldSha.Symbols, dependencies.ReferenceInput.Resolve(null, sha256).Symbols);
        Assert.AreEqual(oldSha.Names, dependencies.ReferenceInput.Resolve(null, sha256).Names);

        await fixture.Workspace.DeleteSelectedEntriesAsync([second]); fixture.Deliver();
        Assert.AreEqual(1, rows.Count);
        Assert.AreSame(retained, rows[0]);
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreSame(source, fixture.Workspace.DetailViewState.Source.Rows);
        Assert.AreSame(dependencies, fixture.Workspace.DetailViewState.Source.Dependencies);
        Assert.AreSame(source, dependencies.Rows);
        Assert.AreEqual(string.Empty, dependencies.ReferenceInput.Resolve(md5, null).Symbols);
        Assert.AreEqual(string.Empty, dependencies.ReferenceInput.Resolve(md5, null).Names);
        Assert.AreEqual(string.Empty, dependencies.ReferenceInput.Resolve(null, sha256).Symbols);
        Assert.AreEqual(string.Empty, dependencies.ReferenceInput.Resolve(null, sha256).Names);
        PlaylistReferenceReadSnapshot snapshot = fixture.Library.CapturePlaylistReferenceReadSnapshot(
            [new(PlaylistEntryLookupKeyKind.Md5, md5), new(PlaylistEntryLookupKeyKind.Sha256, sha256)]);
        Assert.AreEqual("KEEP", snapshot.Values[new(PlaylistEntryLookupKeyKind.Md5, md5)].Symbols);
        Assert.AreEqual("KEEP", snapshot.Values[new(PlaylistEntryLookupKeyKind.Sha256, sha256)].Symbols);
        Assert.AreSame(oldMd5, oldInput.Resolve(md5, null));
        Assert.AreSame(oldSha, oldInput.Resolve(null, sha256));
        Assert.IsTrue(oldInput.Resolve(md5, null).Names.Contains(owner.name, StringComparison.Ordinal));
    }

    /// <summary>初回捕捉でbucketが不在でも有効な入力です。後続の実MEMO保存は追加lookupせず、空表示と採用中sourceを保持します。</summary>
    [TestMethod]
    public async Task MemoSave_WithCapturedAbsentReferenceBucketDoesNotRecapture()
    {
        await using var fixture = new Fixture(3, modelUiScheduler: new TestUiScheduler(() => null));
        fixture.Library.SynchronizeReferenceBMSTables([]);
        fixture.Deliver();
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        var target = (PlaylistDetailRow)rows[0];
        PlaylistDetailDependencies dependencies = fixture.Workspace.DetailViewState.Source.Dependencies
            ?? throw new AssertFailedException("Detail dependencies were not adopted.");
        ChartListReferenceInput input = dependencies.ReferenceInput
            ?? throw new AssertFailedException("Reference input was not adopted.");
        Assert.IsTrue(input.IsCaptured);
        PlaylistReferenceReadSnapshot absent = fixture.Library.CapturePlaylistReferenceReadSnapshot(
            [new(PlaylistEntryLookupKeyKind.Md5, target.hash), new(PlaylistEntryLookupKeyKind.Sha256, target.sha256)]);
        Assert.AreEqual(0, absent.Values.Count);
        var modelWork = new List<string>();
        fixture.Library.PlaylistReferenceWorkObserver = modelWork.Add;
        var memo = new MainChartListCellEditContext(target, nameof(PlaylistDetailRow.memo),
            ChartOperationSourceScope.PlaylistOwned, MainViewOperationSection.Playlist);
        fixture.Workspace.BeginDetailEdit(memo);
        target.memo = "saved with no reference";
        await fixture.Workspace.CompleteDetailEdit(new MainChartListCellEditEndedEventArgs(memo, "saved with no reference", commit: true));
        fixture.Deliver();
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreSame(dependencies, fixture.Workspace.DetailViewState.Source.Dependencies);
        Assert.AreSame(target, rows[0]);
        Assert.AreEqual(3, rows.Count);
        Assert.AreEqual(string.Empty, target.RefTablesSymbols);
        Assert.AreEqual(string.Empty, target.RefTablesNames);
        Assert.AreEqual("saved with no reference", target.Entry.memo);
        using (LR2SongDBExtended db = fixture.DatabaseScope.OpenSongWrite(fixture.SongDb))
        { Assert.AreEqual("saved with no reference", db.ExecuteScalar<string>("SELECT memo FROM playlist_entry WHERE title = 'entry 0';")); }
        Assert.AreEqual(0, modelWork.Count(kind => kind == "reference_lookup"));
    }

    /// <summary>別々に確定したA/Bの順位のうち二件目の通常通知を保留しても、単一drainが両方を適用します。初回と逆順の確定で同条件要求・局所仕事量・選択を確認します。</summary>
    [TestMethod]
    [DataRow(16, false)]
    [DataRow(128, false)]
    [DataRow(16, true)]
    [DataRow(128, true)]
    public async Task RankingRanges_DelayedSecondWakeAndSameConditionRequestCoverBothKeys(int count, bool reverseCommit)
    {
        await using var fixture = new Fixture(count, regularDelivery: true, oracleScores: true, modelUiScheduler: new TestUiScheduler(() => null));
        await fixture.DrainLibraryChanges();
        fixture.Workspace.RequestPlaylistDetailSort(nameof(PlaylistDetailRow.rankingLastupdate), ListSortDirection.Ascending);
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        var a = (PlaylistDetailRow)rows[0];
        var u = (PlaylistDetailRow)rows[1];
        var b = (PlaylistDetailRow)rows[2];
        fixture.MainTable.SelectedIndex = 1;
        long catalog = fixture.Library.CatalogRevision;
        var work = new List<string>();
        var scoreWork = new List<string>();
        fixture.Workspace.DetailWorkObserver = work.Add;
        fixture.Library.ScoreSnapshotWorkObserver = scoreWork.Add;
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        PropertyChangedEventHandler gate = (_, args) =>
        {
            if (args.PropertyName == nameof(BMSLibrary.ScoreSnapshotVersion))
            { reached.TrySetResult(); release.Wait(); }
        };
        await fixture.ChangeRankingsAsync(reverseCommit ? (1, 5) : (0, 40));
        // 二件目は版とreceiptの確定後、通常のwakeだけを保留します。
        fixture.Library.PropertyChanged += gate;
        Task? producer = null;
        Task? refresh = null;
        try
        {
            producer = fixture.ChangeRankingsAsync(reverseCommit ? (0, 40) : (1, 5));
            await Task.WhenAny(reached.Task, producer);
            Assert.IsTrue(reached.Task.IsCompletedSuccessfully, "二件目の順位が確定されました。");
            Assert.AreEqual(ScoreSnapshotTestSupport.RankingDate(10), a.rankingLastupdate);
            Assert.AreEqual(ScoreSnapshotTestSupport.RankingDate(30), b.rankingLastupdate);
            refresh = fixture.Refresh();
            await fixture.DeliveryRequested.Task;
            Assert.IsFalse(refresh.IsCompleted, "配送終端前に同条件要求を最新版として完了しません。");
            await fixture.DrainLibraryChanges();
            await refresh;
            release.Set();
            await producer;
            await fixture.DrainLibraryChanges();
            CollectionAssert.AreEqual(new[] { b, u, a }, rows.Cast<PlaylistDetailRow>().Take(3).ToArray());
            Assert.AreEqual(10, a.score); Assert.AreEqual(30, b.score); Assert.AreEqual(20, u.score);
            Assert.AreEqual(ScoreSnapshotTestSupport.RankingDate(40), a.rankingLastupdate);
            Assert.AreEqual(ScoreSnapshotTestSupport.RankingDate(5), b.rankingLastupdate);
            Assert.AreEqual(ScoreSnapshotTestSupport.RankingDate(20), u.rankingLastupdate);
            Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
            Assert.AreEqual(1, fixture.MainTable.SelectedIndex);
            Assert.AreEqual(3, rows.RealizedRowCount);
            Assert.AreEqual(catalog, fixture.Library.CatalogRevision);
            Assert.AreEqual(fixture.Library.GetScoreSnapshotForDiagnostics().Version,
                fixture.Workspace.DetailViewState.Source.LastBuiltScoreSnapshotVersion);
            Assert.AreEqual(2, work.Count(kind => kind == "playlist_source_projection"));
            Assert.AreEqual(2, work.Count(kind => kind == "playlist_dependency_index_write"));
            Assert.AreEqual(0, work.Count(kind => kind is "playlist_dependency_index_entry" or "playlist_order_buffer"));
            Assert.AreEqual(0, work.Count(kind => kind == "playlist_detail_materialized"));
            Assert.AreEqual(2, scoreWork.Count(kind => kind == "score_projection_lookup"));
            Assert.AreEqual(2, scoreWork.Count(kind => kind == "score_projection_value_copied"));
            Assert.AreEqual(0, scoreWork.Count(kind => kind is "score_lookup_source_enumerated" or "score_lookup_reference_copied"));
            Assert.IsTrue(work.Count(kind => kind == "playlist_order_access") <= 12 * Math.Ceiling(Math.Log2(count)) + 12);
            Assert.AreEqual(work.Count(kind => kind == "playlist_order_access"), work.Count(kind => kind == "playlist_order_comparison"));
            Assert.IsTrue(work.Count(kind => kind == "playlist_notification_buffer") <= 6);
        }
        finally
        {
            fixture.Library.PropertyChanged -= gate;
            release.Set();
            if (producer != null) { await producer; }
            fixture.Workspace.CancelDetailBuilds();
            if (refresh != null) { await refresh; }
        }
    }

    /// <summary>表とフォルダで順位差分は成績検索の集合を変えず、実成績の再読込みで初めて非表示Aが加入してBが離脱します。順位差分と検索更新の両方で同じ一覧を維持します。</summary>
    [TestMethod]
    [DataRow(16, false)]
    [DataRow(128, false)]
    [DataRow(16, true)]
    [DataRow(128, true)]
    public async Task RankingAndScoreChanges_ReorderThenUpdateFilterMembershipInRootAndFolder(int count, bool folder)
    {
        await using var fixture = new Fixture(count, firstFolder: folder ? "source" : null, regularDelivery: true, oracleScores: true, modelUiScheduler: new TestUiScheduler(() => null));
        await fixture.DrainLibraryChanges();
        if (folder) { fixture.Workspace.RequestDetailSelection(fixture.Playlist.BMSTables.Single(), PlaylistFolderNode.CreateFolder("source")); }
        fixture.Workspace.InitializePlaylistDetailFilter(new ChartListFilterSnapshot("score:>=20", ChartModeFilter.All));
        fixture.Workspace.RequestPlaylistDetailSort(nameof(PlaylistDetailRow.rankingLastupdate), ListSortDirection.Ascending);
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        Assert.AreEqual(folder ? 3 : count, fixture.Workspace.DetailViewState.Source.Rows.Count);
        Assert.AreEqual(2, rows.Count);
        var u = (PlaylistDetailRow)rows[0];
        var work = new List<string>(); fixture.Workspace.DetailWorkObserver = work.Add;
        fixture.ChangeRankings((0, 40), (1, 5));
        await fixture.DrainLibraryChanges();
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreEqual(2, rows.Count);
        Assert.AreEqual("entry 1", ((PlaylistDetailRow)rows[0]).Entry.title);
        Assert.AreSame(u, rows[1]);
        Assert.AreEqual(2, work.Count(kind => kind == "playlist_source_projection"));
        Assert.AreEqual(0, work.Count(kind => kind is "playlist_dependency_index_entry" or "playlist_order_buffer"));
        fixture.ReloadScores((0, 40), (1, 5));
        await fixture.DrainLibraryChanges();
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreSame(u, rows[0]);
        Assert.AreEqual(2, rows.Count);
        Assert.AreEqual("entry 2", ((PlaylistDetailRow)rows[0]).Entry.title);
        Assert.AreEqual("entry 0", ((PlaylistDetailRow)rows[1]).Entry.title);
        Assert.AreEqual(40, ((PlaylistDetailRow)rows[1]).score);
        Assert.AreEqual(fixture.Library.GetScoreSnapshotForDiagnostics().Version,
            fixture.Workspace.DetailViewState.Source.LastBuiltScoreSnapshotVersion);
    }

    /// <summary>実drainのfanout失敗、正常配送だがworkspace未反映、port欠落を要求失敗へ収束させ、score新版のreuseと永久待機を防ぎます。</summary>
    [TestMethod]
    [DataRow("apply_failure")]
    [DataRow("uncovered")]
    [DataRow("no_port")]
    [DataRow("reject")]
    [DataRow("abort")]
    public async Task ScoreRanges_DeliveryTerminalFailureDoesNotAdoptUncoveredSource(string failure)
    {
        await using var fixture = new Fixture(16, regularDelivery: true, oracleScores: true, connectDelivery: failure != "no_port", modelUiScheduler: new TestUiScheduler(() => null));
        await fixture.DrainLibraryChanges(); await fixture.Refresh();
        IList rows = fixture.Workspace.DetailViewState.View.Rows;
        int before = fixture.Workspace.DetailViewState.Source.LastBuiltScoreSnapshotVersion;
        fixture.FailWorkspaceDelivery = failure == "apply_failure";
        fixture.SkipWorkspaceDelivery = failure == "uncovered";
        fixture.DeliveryScheduler.Reject = failure == "reject";
        fixture.ChangeRankings((0, 40));
        Task refresh = fixture.Refresh();
        if (failure != "no_port")
        {
            await fixture.DeliveryRequested.Task;
            if (failure == "abort")
            {
                ScheduledScoreOperation operation = await fixture.DeliveryScheduler.NextAsync();
                operation.Abort();
            }
            else if (failure == "reject")
            {
                // 拒否時は受理operationが存在しません。portが返した同じTaskの失敗を観測し、再配送を要求しません。
                Task delivery = fixture.RequestedLibraryDelivery
                    ?? throw new AssertFailedException("配送portの実終端Taskが捕捉されていません。");
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await delivery);
                Assert.AreEqual(0, fixture.DeliveryScheduler.Count);
            }
            else
            {
                try { await fixture.DrainLibraryChanges(); }
                catch (InvalidOperationException) when (failure == "apply_failure") { }
            }
        }
        if (failure == "abort")
        { await Assert.ThrowsExactlyAsync<TaskCanceledException>(async () => await refresh); }
        else { await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await refresh); }
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreEqual(before, fixture.Workspace.DetailViewState.Source.LastBuiltScoreSnapshotVersion);
        Assert.AreEqual(failure == "no_port" ? 0 : 1, fixture.DeliveryRequests, "同じ必要位置で配送要求を再試行しません。");
        await fixture.Workspace.WaitForDetailBuildIdleAsync();
    }

    /// <summary>所持Aの順位変更と未所持Aへの順位追加は対象行だけを再投影し、Uの参照・選択・背景未実体化を保持します。lookup列挙/複写と全source索引・順序bufferは作りません。</summary>
    [TestMethod]
    [DataRow(16, true)]
    [DataRow(128, true)]
    [DataRow(16, false)]
    [DataRow(128, false)]
    public async Task RankingDelta_OneKeyKeepsBackgroundWorkIndependent(int count, bool owned)
    {
        await using var fixture = new Fixture(count, regularDelivery: true, oracleScores: true,
            modelUiScheduler: new TestUiScheduler(() => null), firstRankingMissing: !owned);
        if (!owned) { fixture.Library.BmsCharts = fixture.Library.BmsCharts.Skip(1).ToArray(); }
        await fixture.DrainLibraryChanges();
        fixture.Workspace.RequestPlaylistDetailSort(nameof(PlaylistDetailRow.rankingLastupdate), ListSortDirection.Ascending);
        await fixture.Refresh();
        var rows = (PlaylistDetailVirtualView)fixture.Workspace.DetailViewState.View.Rows;
        var a = (PlaylistDetailRow)rows[0]; var u = (PlaylistDetailRow)rows[1];
        Assert.AreEqual("entry 0", a.Entry.title);
        Assert.AreEqual(owned, a.IsOwned);
        Assert.AreEqual(owned ? "  10/1000" : string.Empty, a.rankingString);
        Assert.AreEqual(owned ? ScoreSnapshotTestSupport.RankingDate(10) : (DateTime?)null, a.rankingLastupdate);
        Assert.AreEqual(ScoreSnapshotTestSupport.RankingDate(20), u.rankingLastupdate);
        var background = (PlaylistDetailRow)rows[count - 1];
        fixture.MainTable.SelectedIndex = count - 1;
        var work = new List<string>(); var model = new List<string>();
        fixture.Workspace.DetailWorkObserver = work.Add; fixture.Library.ScoreSnapshotWorkObserver = model.Add;
        fixture.ChangeRankings((0, 40)); await fixture.DrainLibraryChanges();
        Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
        Assert.AreSame(u, rows[0]); Assert.AreSame(a, rows[2]); Assert.AreEqual(10, a.score);
        Assert.AreEqual("  40/1000", a.rankingString);
        Assert.AreEqual(ScoreSnapshotTestSupport.RankingDate(40), a.rankingLastupdate);
        Assert.AreEqual(ScoreSnapshotTestSupport.RankingDate(20), u.rankingLastupdate);
        Assert.AreEqual(count - 1, fixture.MainTable.SelectedIndex);
        Assert.AreSame(background, rows[count - 1]);
        Assert.AreEqual(3, rows.RealizedRowCount);
        Assert.AreEqual(1, work.Count(kind => kind == "playlist_source_projection"));
        Assert.AreEqual(1, work.Count(kind => kind == "playlist_dependency_index_write"));
        Assert.AreEqual(1, model.Count(kind => kind == "score_projection_lookup"));
        Assert.AreEqual(1, model.Count(kind => kind == "score_projection_value_copied"));
        Assert.AreEqual(0, model.Count(kind => kind is "score_lookup_source_enumerated" or "score_lookup_reference_copied"));
        Assert.AreEqual(0, work.Count(kind => kind is "playlist_dependency_index_entry" or "playlist_order_buffer" or "playlist_detail_materialized"));
        Assert.IsTrue(work.Count(kind => kind == "playlist_order_access") <= 6 * Math.Ceiling(Math.Log2(count)) + 6);
        Assert.AreEqual(work.Count(kind => kind == "playlist_order_access"), work.Count(kind => kind == "playlist_order_comparison"));
    }

    /// <summary>callback実行と実Completionを分け、要求取消/接続交換は他consumerの共有drainを取消さず、旧結果を再採用しません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ScoreRange_CancelOrReplaceRequestDoesNotCancelSharedDelivery(bool replace)
    {
        await using var fixture = new Fixture(16, regularDelivery: true, oracleScores: true, modelUiScheduler: new TestUiScheduler(() => null));
        await fixture.DrainLibraryChanges(); await fixture.Refresh();
        IList rows = fixture.Workspace.DetailViewState.View.Rows;
        if (rows[0] is not PlaylistDetailRow old)
        { throw new AssertFailedException("Playlist detail row was not materialized."); }
        fixture.ChangeRankings((0, 40));
        Task shared = fixture.GetLibraryDelivery();
        Task refresh = fixture.Refresh();
        ScheduledScoreOperation? operation = null;
        try
        {
            await fixture.DeliveryRequested.Task;
            operation = await fixture.DeliveryScheduler.NextAsync();
            if (replace) { fixture.Workspace.SetDetailDataSource(new FakePlaylistDetailDataSource()); }
            else
            {
                operation.Run();
                Assert.IsFalse(refresh.IsCompleted, "fanout後も実UI操作Completionまで要求を完了しません。");
                fixture.Workspace.CancelDetailBuilds();
            }
            await refresh;
            Assert.IsFalse(shared.IsCompleted, "要求側の取消は共有drainを取り消しません。");
            if (replace) { operation.Run(); }
            operation.Complete();
            await shared;
            Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
            Assert.AreEqual(ScoreSnapshotTestSupport.RankingDate(replace ? 10 : 40), old.rankingLastupdate);
        }
        finally
        {
            if (operation?.IsCompleted == false) { operation.Abort(); }
            while (fixture.DeliveryScheduler.TryTake(out ScheduledScoreOperation? queued)) { queued.Abort(); }
            fixture.Workspace.CancelDetailBuilds();
            await refresh;
            try { await shared; } catch (TaskCanceledException) { }
        }
    }

    /// <summary>A配送のcallback後/実Completion前にBが別確定した場合だけ、新しい必要位置へ次の単一drainを要求できます。</summary>
    [TestMethod]
    public async Task ScoreRanges_NewCommitAfterFanoutWaitsForNewRegisteredRange()
    {
        await using var fixture = new Fixture(16, regularDelivery: true, oracleScores: true, modelUiScheduler: new TestUiScheduler(() => null));
        await fixture.DrainLibraryChanges();
        fixture.Workspace.RequestPlaylistDetailSort(nameof(PlaylistDetailRow.rankingLastupdate), ListSortDirection.Ascending);
        await fixture.Refresh();
        IList rows = fixture.Workspace.DetailViewState.View.Rows;
        var secondRequest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.LibraryDeliveryRequested += count => { if (count == 2) { secondRequest.TrySetResult(); } };
        fixture.ChangeRankings((0, 40));
        Task refresh = fixture.Refresh();
        ScheduledScoreOperation? first = null;
        ScheduledScoreOperation? second = null;
        try
        {
            await fixture.DeliveryRequested.Task;
            first = await fixture.DeliveryScheduler.NextAsync();
            first.Run();
            fixture.ChangeRankings((1, 5));
            first.Complete();
            await secondRequest.Task;
            second = await fixture.DeliveryScheduler.NextAsync();
            Assert.IsFalse(refresh.IsCompleted);
            Assert.IsTrue(fixture.Workspace.DetailViewState.Source.LastBuiltScoreSnapshotVersion < fixture.Library.GetScoreSnapshotForDiagnostics().Version);
            Assert.AreEqual(ScoreSnapshotTestSupport.RankingDate(30), fixture.Workspace.DetailViewState.Source.Rows.Single(row => row.Entry.title == "entry 1").rankingLastupdate,
                "Bのrange配送前はB旧値のままで、そのsourceへB確定位置を付けません。");
            second.Run(); second.Complete();
            await refresh;
            Assert.AreSame(rows, fixture.Workspace.DetailViewState.View.Rows);
            CollectionAssert.AreEqual(new[] { "entry 1", "entry 2", "entry 0" }, rows.Cast<PlaylistDetailRow>().Take(3).Select(row => row.Entry.title).ToArray());
            Assert.AreEqual(2, fixture.DeliveryRequests);
            Assert.AreEqual(fixture.Library.GetScoreSnapshotForDiagnostics().Version,
                fixture.Workspace.DetailViewState.Source.LastBuiltScoreSnapshotVersion);
        }
        finally
        {
            first?.Abort(); second?.Abort();
            while (fixture.DeliveryScheduler.TryTake(out ScheduledScoreOperation? queued)) { queued.Abort(); }
            fixture.Workspace.CancelDetailBuilds();
            await refresh;
        }
    }

}
