using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.ViewModels;

internal sealed partial class RegularChartListOwner
{
    // 捕捉を始める前から要求終端までの差分だけを保持します。通知履歴を常駐させません。
    private List<CatalogCommitReceipt> normalBuildCommits;
    private List<ScoreSnapshotChange> normalBuildScoreChanges;
    private List<PlaylistReferenceCommitReceipt> normalBuildReferenceCommits;
    private readonly NormalLibraryPendingChanges cachedNormalChanges = new();
    // 初回sourceの捕捉からcache公開までだけ生存する構築要求です。公開済み/退役後の履歴は保持しません。
    private readonly HashSet<(BMSLibrary Library, List<PlaylistReferenceCommitReceipt> Commits)> normalReferenceCaptures = [];
    private BMSLibrary normalBuildLibrary;
    private (RegularChartListRequestLease Lease, RegularChartListPresentationResult Presentation)? pendingNormalPresentation;
    private readonly HashSet<string> normalBuildMd5Keys = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> normalBuildSha256Keys = new(StringComparer.OrdinalIgnoreCase);
    private Task pendingNormalDelivery = Task.CompletedTask;
    private readonly HashSet<Task> normalCandidateDeliveries = [];
    private int pendingNormalScoreRequiredVersion = -1;
    private int pendingNormalCatalogRequiredRevision = -1;
    private long pendingNormalReferenceRequiredRevision = -1;

    /// <summary>確定rootの対象だけを入力・行・派生順序へ反映し、同じbatchを受ける構築中要求にも渡します。</summary>
    /// <remarks>
    /// 全置換を含むbatchも渡します。全置換後の入力で作った一覧と構築中要求は後続の差分を必要とし、参照の変更は再送されないためです。
    /// 全置換前の入力を持つ通常一覧は、差分を当てずに再表示を待ちます。
    /// </remarks>
    private void ApplyIncrementalCatalogNotification(BMSLibrary library, NormalLibraryRefreshNotificationBatch batch)
    {
        var displayed = mainChartList.Rows as ChartListVirtualView;
        lock (syncRoot)
        {
            foreach ((BMSLibrary Library, List<PlaylistReferenceCommitReceipt> Commits) capture in normalReferenceCaptures)
            { if (ReferenceEquals(capture.Library, library)) { capture.Commits.AddRange(batch.ReferenceCommits); } }
            if (normalBuildCommits != null && ReferenceEquals(normalBuildLibrary, library))
            {
                normalBuildCommits.AddRange(batch.CatalogCommits);
                normalBuildReferenceCommits.AddRange(batch.ReferenceCommits);
                normalBuildMd5Keys.UnionWith(batch.ChangedDetailMd5s);
                normalBuildSha256Keys.UnionWith(batch.ChangedDetailSha256s);
            }
            if (virtualSourceRows != null && ReferenceEquals(virtualSourceRows.Library, library)
                && !ReferenceEquals(virtualSourceRows, displayed?.NormalInput))
            {
                foreach (NormalLibraryPendingChanges.Step step in cachedNormalChanges.Advance(virtualSourceRows, batch.CatalogCommits, batch.ReferenceCommits))
                {
                    if (step.Catalog != null) { InvalidateCatalogOrderKeysUnsafe(step.Before, step.Catalog, step.After); }
                    else if (step.ReferenceTokens.Count > 0) { InvalidateReferenceOrderKeys(); }
                    else { AdvanceUnchangedReferenceOrderKeys(step.Before.References.Revision, step.After.References.Revision); }
                    virtualSourceRows = step.After;
                    if (step.Catalog != null) { ApplyCommittedRowCache(step.After, step.Catalog); }
                }
                if (cachedNormalChanges.IsReplaced) { ClearVirtualSourceRowsUnsafe(); }
            }
        }
        if (mainChartList.Rows is ChartListVirtualView view && view.NormalInput is NormalLibrarySourceRows input
            && ReferenceEquals(input.Library, library))
        {
            using IDisposable selection = view.PreserveSelection();
            OwnedChartToken selected = view.GetNormalTokenAt(mainChartList.SelectedIndex);
            bool referenceValuesChanged = false;
            bool ready = view.TryApplyLibraryChanges(batch.CatalogCommits, batch.ReferenceCommits,
                (row, source) => UpdateNormalRow(library, row, source), out bool changed, InvalidateCatalogOrderKeysUnsafe,
                () => { referenceValuesChanged = true; InvalidateReferenceOrderKeys(); }, ApplyCommittedRowCache);
            if (!referenceValuesChanged) { AdvanceUnchangedReferenceOrderKeys(input.References.Revision, view.NormalInput.References.Revision); }
            mainChartList.RowProjection.CaptureVersions(library);
            changed |= view.RefreshKeyDependencies(batch.ChangedDetailMd5s, batch.ChangedDetailSha256s,
                row => row.RefreshDisplayForDataDependency(MainViewDataDependency.ChartInfo));
            changed |= view.RefreshTokens(batch.InstallDestinationChangedCharts.Select(chart => chart.Token).Where(token => token != null),
                row => row.RefreshDisplayForDataDependency(MainViewDataDependency.InstallDestination));
            if (!ReferenceEquals(mainChartList.Rows, view)) { return; }
            if (selected != null) { mainChartList.SelectedIndex = view.IndexOfNormalToken(selected); }
            if (changed) { view.PublishOrderChanged(); }
            lock (syncRoot)
            {
                if (ReferenceEquals(mainChartList.Rows, view) && ReferenceEquals(virtualSourceRowsLibrary, library))
                {
                    // 再表示を待つ旧い入力は次の一覧の元データにせず、再表示用に作られた別の入力とその保留も残す。
                    if (!view.IsAwaitingReplacement)
                    {
                        virtualSourceRows = view.NormalInput;
                        cachedNormalChanges.Clear();
                    }
                }
            }
            if (!ready && !view.IsAwaitingReplacement) { QueueLatestNormalLibraryRefreshNotification("normal_reference_boundary", library); }
        }
        else if (mainChartList.Rows is ChartListVirtualView subset && ReferenceEquals(subset.ScoreLibrary, library))
        {
            using IDisposable selection = subset.PreserveSelection();
            int selected = subset.GetSubsetSourceIndexAt(mainChartList.SelectedIndex);
            // 全置換は対象集合を作り直すため、旧い対象集合へは独立に進む参照の変更だけを反映する。
            bool ready = subset.TryApplySubsetLibraryChanges(batch.ResetsPriorNotifications ? [] : batch.CatalogCommits, batch.ReferenceCommits, out bool changed, InvalidateReferenceOrderKeys);
            mainChartList.RowProjection.CaptureVersions(library);
            changed |= subset.RefreshKeyDependencies(batch.ChangedDetailMd5s, batch.ChangedDetailSha256s,
                row => row.RefreshDisplayForDataDependency(MainViewDataDependency.ChartInfo));
            if (!ready) { QueueLatestNormalLibraryRefreshNotification("subset_reference_boundary", library); }
            if (selected >= 0) { mainChartList.SelectedIndex = subset.IndexOfSubsetSourceIndex(selected); }
            if (changed) { subset.PublishOrderChanged(); }
            mainChartList.UpdateSummaryText(subset);
        }
        if (cachedNormalChanges.HasPending) { QueueLatestNormalLibraryRefreshNotification("cached_normal_reference_boundary", library); }
    }

    /// <summary>この元集合の参照表示が実際に変わった場合だけ、依存する整列cacheを失効させます。</summary>
    private void InvalidateReferenceOrderKeys()
    {
        lock (syncRoot)
        {
            _ = PruneCacheUnsafe(sortCache, MainViewDataDependency.ReferenceTables);
            _ = PruneCacheUnsafe(virtualOrderCache, MainViewDataDependency.ReferenceTables);
            _ = PruneCacheUnsafe(virtualSubsetOrderCache, MainViewDataDependency.ReferenceTables);
        }
    }

    /// <summary>対象値が不変だった実rangeの適用だけを証拠に、既存順序を再整列せず共有します。</summary>
    private void AdvanceUnchangedReferenceOrderKeys(long before, long after)
    {
        if (before == after) { return; }
        lock (syncRoot)
        {
            foreach (NormalLibrarySortCacheKey key in virtualOrderCache.Keys.Where(key => key.ReferenceTablesGeneration == before
                && MainViewRefreshDecisionService.GetSortColumnDependency(key.ColumnName) == MainViewDataDependency.ReferenceTables).ToArray())
            {
                ChartListOrder order = virtualOrderCache[key];
                virtualOrderCache.Remove(key);
                virtualOrderCache[key.WithReferenceRevision(after)] = order;
            }
        }
    }

    /// <summary>参照境界を含めて採用したカタログ差分だけを既存行cacheへ渡します。保留中の新hashを表示へ先行適用しません。</summary>
    private void ApplyCommittedRowCache(NormalLibrarySourceRows input, CatalogCommitReceipt commit)
    {
        rowCache.ApplyChanges(commit.Changes.Where(change => change.After != null).Select(change => change.After),
            commit.Changes.Where(change => change.After == null).Select(change => change.Token),
            (row, chart) =>
            {
                if (mainChartList.Rows is ChartListVirtualView view && view.IsRealizedNormalRow(chart.Token, row)) { return; }
                if (input.TryGetRow(chart.Token, out ChartListSourceRow source))
                { mainChartList.RowProjection.ConfigureLibraryRow(input.Library, row, source); }
            });
    }

    /// <summary>カタログ版やSourceChangedではなく、キャッシュが使用する順序キーの実変更だけで失効させます。</summary>
    private void InvalidateCatalogOrderKeysUnsafe(NormalLibrarySourceRows before, CatalogCommitReceipt commit, NormalLibrarySourceRows after)
    {
        bool membershipChanged = !ReferenceEquals(before.Snapshot.MembershipOrderIdentity, commit.Snapshot.MembershipOrderIdentity)
            && (before.IncludeBmsonRows || commit.Changes.Any(change => change.Before?.Kind == ChartFileKind.Bms || change.After?.Kind == ChartFileKind.Bms)
                || commit.OrderChangedTokens.Any(token => commit.Snapshot.TryGetChart(token, out ChartFile chart, out _) && chart.Kind == ChartFileKind.Bms));
        bool Affects(string column)
        {
            if (membershipChanged) { return true; }
            MainViewDataDependency dependency = MainViewRefreshDecisionService.GetSortColumnDependency(column);
            bool maintenanceChanged = commit.Changes.Any(change => change.Before?.ResourceHealthMaintenanceSnapshot != change.After?.ResourceHealthMaintenanceSnapshot
                || change.Before?.WAVHealth != change.After?.WAVHealth || change.Before?.BGAHealth != change.After?.BGAHealth
                || change.Before?.MovieHealth != change.After?.MovieHealth || change.Before?.EncodingName != change.After?.EncodingName);
            bool warningsChanged = maintenanceChanged || commit.Changes.Any(change => change.Before != null && change.After != null
                && (change.Before.ResourceHealthWarningsIgnored != change.After.ResourceHealthWarningsIgnored
                    || !change.Before.Warnings.SequenceEqual(change.After.Warnings)));
            if (dependency == MainViewDataDependency.Warning && warningsChanged)
            { return true; }
            foreach (CatalogChartChange change in commit.Changes)
            {
                if (!before.IncludeBmsonRows && change.After?.Kind == ChartFileKind.Bmson) { continue; }
                if (change.Before == null || change.After == null) { return true; }
                if (ChartListOrder.CompareKeys(ChartListOrder.CaptureKey(before.Project(change.Before), column),
                    ChartListOrder.CaptureKey(after.Project(change.After), column), System.ComponentModel.ListSortDirection.Ascending) != 0)
                { return true; }
            }
            return false;
        }
        foreach (NormalLibrarySortCacheKey key in virtualOrderCache.Keys.ToArray())
        { if (Affects(key.ColumnName)) { virtualOrderCache.Remove(key); } }
        foreach (NormalLibrarySortCacheKey key in sortCache.Keys.ToArray())
        { if (Affects(key.ColumnName)) { sortCache.Remove(key); } }
        foreach (VirtualChartSubsetSortCacheKey key in virtualSubsetOrderCache.Keys.ToArray())
        { if (Affects(key.ColumnName)) { virtualSubsetOrderCache.Remove(key); } }

    }

    /// <summary>候補の値へ既知の差分を適用します。未配送区間は要求ごと保持し、配送が再開するまで再構築しません。</summary>
    private bool PrepareNormalCandidateUnsafe(RegularChartListRequestLease lease, RegularChartListPresentationResult presentation)
    {
        if (presentation.CreateRowsRequest().Rows is not ChartListVirtualView view) { return true; }
        if (view.NormalInput != null)
        {
            if (!view.TryApplyLibraryChanges(normalBuildCommits ?? [], normalBuildReferenceCommits ?? [],
                    (row, source) => UpdateNormalRow(view.NormalInput.Library, row, source), out _)
                || !view.IsCatalogInputCurrent || view.NormalInput.References.Revision < CaptureRequiredReferenceRevision(view.NormalInput.Library))
            {
                pendingNormalPresentation = (lease, presentation);
                return false;
            }
            view.RefreshKeyDependencies(normalBuildMd5Keys, normalBuildSha256Keys, null);
        }
        if (view.NormalInput == null && view.ReferenceLibrary != null
            && (!view.TryApplySubsetLibraryChanges(normalBuildCommits ?? [], normalBuildReferenceCommits ?? [], out _)
                || view.ReferencePosition < CaptureRequiredReferenceRevision(view.ReferenceLibrary)))
        {
            pendingNormalPresentation = (lease, presentation);
            return false;
        }
        if (view.NormalInput == null) { view.RefreshKeyDependencies(normalBuildMd5Keys, normalBuildSha256Keys, null); }
        if (!view.TryApplyScoreChanges(normalBuildScoreChanges ?? [], out _)
            || view.ScoreLibrary != null && view.ScorePosition < view.ScoreLibrary.ScoreSnapshotVersion)
        {
            pendingNormalPresentation = (lease, presentation);
            return false;
        }
        return true;
    }

    /// <summary>必要位置だけを検査します。捕捉値や処理済み位置を最新番号へ付け替えません。</summary>
    private static long CaptureRequiredReferenceRevision(BMSLibrary library)
        => library?.CapturePlaylistReferenceReadSnapshot([]).Revision ?? 0;

    /// <summary>候補が必要とする確定位置ごとに一回だけ既存drainを要求し、その成否を要求の終端へ接続します。</summary>
    private void StartPendingLibraryChangeDelivery()
    {
        (RegularChartListRequestLease Lease, RegularChartListPresentationResult Presentation) pending;
        BMSLibrary library;
        int requiredScore, requiredCatalog;
        long requiredReference;
        lock (syncRoot)
        {
            if (!pendingNormalPresentation.HasValue || !pendingNormalDelivery.IsCompleted) { return; }
            pending = pendingNormalPresentation.Value;
            if (!IsCurrentUnsafe(pending.Lease)) { return; }
            library = normalBuildLibrary;
            if (library == null) { return; }
            requiredScore = library.ScoreSnapshotVersion;
            requiredCatalog = library.CatalogRevision;
            requiredReference = CaptureRequiredReferenceRevision(library);
            if (requiredScore <= pendingNormalScoreRequiredVersion && requiredCatalog <= pendingNormalCatalogRequiredRevision
                && requiredReference <= pendingNormalReferenceRequiredRevision) { return; }
            pendingNormalScoreRequiredVersion = requiredScore;
            pendingNormalCatalogRequiredRevision = requiredCatalog;
            pendingNormalReferenceRequiredRevision = requiredReference;
        }
        Task delivery = CompletePendingLibraryChangeDeliveryAsync(pending.Lease, pending.Presentation,
            library, requiredScore, requiredCatalog, requiredReference);
        lock (syncRoot)
        {
            if (!delivery.IsCompleted) { normalCandidateDeliveries.Add(delivery); }
            if (IsCurrentUnsafe(pending.Lease)) { pendingNormalDelivery = delivery; }
        }
        _ = RemoveCompletedCandidateDeliveryAsync(delivery);
    }

    private async Task RemoveCompletedCandidateDeliveryAsync(Task delivery)
    {
        try { await delivery.ConfigureAwait(false); }
        finally { lock (syncRoot) { normalCandidateDeliveries.Remove(delivery); } }
    }

    private async Task CompletePendingLibraryChangeDeliveryAsync(RegularChartListRequestLease lease,
        RegularChartListPresentationResult presentation, BMSLibrary library, int requiredScore, int requiredCatalog, long requiredReference)
    {
        try
        {
            await DeliverPendingLibraryChangesAsync(library, lease.Token).ConfigureAwait(false);
            lease.Token.ThrowIfCancellationRequested();
            bool ran = false;
            // UI上の処理で例外を投げると、本番のDispatcherでは処理内の例外がCompletionへ入らず未処理例外としてアプリの終了へ広がる。
            // 範囲不足は未採用の私有候補の失敗なので、処理内では記録だけして戻り、下の既存の失敗経路で閉じる。
            string coverageFailure = null;
            IUiScheduledOperation operation = normalLibraryRefreshUiScheduler.Schedule(() =>
            {
                ran = true;
                lock (syncRoot)
                {
                    if (!IsCurrentUnsafe(lease) || normalBuildCommits == null || !ReferenceEquals(normalBuildLibrary, library)) { return; }
                    if (presentation.CreateRowsRequest().Rows is not ChartListVirtualView view
                        || !view.TryApplyScoreChanges(normalBuildScoreChanges ?? [], out _)
                        || view.ScorePosition < requiredScore)
                    { coverageFailure = "The delivered score range does not cover the candidate input."; return; }
                    if (view.NormalInput != null)
                    {
                        _ = view.TryApplyLibraryChanges(normalBuildCommits ?? [], normalBuildReferenceCommits ?? [],
                            (row, source) => UpdateNormalRow(library, row, source), out _);
                        if (view.NormalInput.Snapshot.CatalogRevision < requiredCatalog || view.HasPendingReferenceChanges
                            || view.NormalInput.References.Revision < requiredReference)
                        { coverageFailure = "The delivered catalog range does not cover the candidate input."; return; }
                    }
                    else if (!view.TryApplySubsetLibraryChanges(normalBuildCommits ?? [], normalBuildReferenceCommits ?? [], out _)
                        || view.ReferencePosition < requiredReference)
                    { coverageFailure = "The delivered reference range does not cover the subset input."; return; }
                }
                _ = TryCommitCore(lease, presentation);
            }, UiSchedulePriority.Normal);
            if (operation?.IsAccepted != true)
            { throw new InvalidOperationException(operation?.RejectionReason ?? "The candidate continuation was rejected."); }
            using CancellationTokenRegistration registration = lease.Token.Register(operation.Abort);
            await operation.Completion.ConfigureAwait(false);
            if (operation.IsAborted) { throw new OperationCanceledException("The candidate continuation was aborted."); }
            if (!ran) { throw new InvalidOperationException("The candidate continuation completed without execution."); }
            if (coverageFailure != null) { throw new InvalidOperationException(coverageFailure); }
            // 別の実確定で必要位置が進んだ場合だけ、次の登録済みrangeを待てる。
            bool advanced;
            lock (syncRoot)
            {
                advanced = IsCurrentUnsafe(lease) && pendingNormalPresentation.HasValue
                    && (library.ScoreSnapshotVersion > requiredScore || library.CatalogRevision > requiredCatalog
                        || CaptureRequiredReferenceRevision(library) > requiredReference);
                if (advanced) { pendingNormalDelivery = Task.CompletedTask; }
            }
            if (advanced) { StartPendingLibraryChangeDelivery(); }
        }
        catch (Exception exception)
        {
            presentation.Completion?.TrySetException(exception);
            CancellationTokenSource cancellation = null;
            lock (syncRoot)
            {
                if (IsCurrentUnsafe(lease))
                {
                    cancellation = currentCancellation;
                    currentCancellation = null;
                    regularRequestActive = false;
                    pendingNormalPresentation = null;
                    normalBuildCommits = null;
                    normalBuildScoreChanges = null;
                    normalBuildReferenceCommits = null;
                    normalBuildLibrary = null;
                    normalBuildMd5Keys.Clear();
                    normalBuildSha256Keys.Clear();
                }
            }
            CancelAndDispose(cancellation);
            logWarning("normal_library_candidate delivery_failed exception=" + exception.GetType().Name + " message=" + exception.Message);
        }
    }

    /// <summary>行に生値を複写せず、同じ確定snapshotから取得した不変譜面へ表示を接続し直します。</summary>
    private void UpdateNormalRow(BMSLibrary library, LibraryChartRow row, ChartListSourceRow source)
    {
        row.UpdateSourceProjection(source.CapturedChart);
        mainChartList.RowProjection.ConfigureLibraryRow(library, row, source);
        row.RefreshDisplayForDataDependency(MainViewDataDependency.SourceMembership);
    }

    /// <summary>明示要求の検索条件を固定し、配送差分にも同じ判定を使用します。</summary>
    private static Func<ChartListSourceRow, bool> CreateNormalFilter(RegularVirtualNormalLibraryApplyRequest request)
    {
        RegularNormalLibraryTreeFilter tree = request.TreeFilter;
        ScoreViewerRegistrationCatalogue scoreViewerCatalogue = request.ScoreViewerCatalogue;
        var query = GridKeywordSearchQuery.Parse(request.KeywordFilter);
        HashSet<int?> modes = request.ModeFilter == ChartModeFilter.All ? null
            : RegularChartListFilterService.CreateModeFilterValueSet(request.ModeFilter);
        return row => (tree == null || tree.Matches(row))
            && (scoreViewerCatalogue == null || IsScoreViewerCandidate(row, scoreViewerCatalogue.Snapshot))
            && (!query.HasTokens || query.MatchesChartListSourceRow(row))
            && (modes == null || modes.Contains(row.Mode));
    }

    private static Func<ChartListSourceRow, bool> CreateSubsetFilter(string keyword, ChartModeFilter mode)
    {
        var query = GridKeywordSearchQuery.Parse(keyword);
        HashSet<int?> modes = mode == ChartModeFilter.All ? null : RegularChartListFilterService.CreateModeFilterValueSet(mode);
        return row => (!query.HasTokens || query.MatchesChartListSourceRow(row)) && (modes == null || modes.Contains(row.Mode));
    }

    /// <summary>scoreの実変更キーを表示・構築中要求へ渡し、無関係な入力を取消しません。</summary>
    private void ApplyScoreChanges(BMSLibrary library, IReadOnlyList<ScoreSnapshotChange> changes)
    {
        if (changes.Count == 0) { return; }
        ChartListVirtualView view;
        bool showing;
        lock (syncRoot)
        {
            bool building = normalBuildCommits != null && ReferenceEquals(normalBuildLibrary, library);
            view = mainChartList.Rows as ChartListVirtualView;
            showing = view != null && ReferenceEquals(view.ScoreLibrary, library);
            if (building)
            {
                normalBuildScoreChanges.AddRange(changes);
            }
            _ = PruneCacheUnsafe(sortCache, MainViewDataDependency.Score);
            _ = PruneCacheUnsafe(virtualOrderCache, MainViewDataDependency.Score);
            _ = PruneCacheUnsafe(virtualSubsetOrderCache, MainViewDataDependency.Score);
            if (virtualSourceRows != null && ReferenceEquals(virtualSourceRows.Library, library)
                && !ReferenceEquals(virtualSourceRows, view?.NormalInput)
                && !virtualSourceRows.TryApplyScoreChanges(changes))
            { throw new InvalidOperationException("A score change range has a gap before the cached input."); }
        }
        if (showing)
        {
            using IDisposable selection = view.PreserveSelection();
            OwnedChartToken selected = view.GetNormalTokenAt(mainChartList.SelectedIndex);
            int subsetSelected = view.GetSubsetSourceIndexAt(mainChartList.SelectedIndex);
            if (!view.TryApplyScoreChanges(changes, out bool changed))
            { throw new InvalidOperationException("A score change range has a gap before the displayed input."); }
            if (ReferenceEquals(mainChartList.Rows, view))
            {
                if (selected != null) { mainChartList.SelectedIndex = view.IndexOfNormalToken(selected); }
                else if (subsetSelected >= 0) { mainChartList.SelectedIndex = view.IndexOfSubsetSourceIndex(subsetSelected); }
                if (changed) { view.PublishOrderChanged(); }
                mainChartList.UpdateSummaryText(view);
                mainChartList.RequestDisplayRefresh();
            }
        }
        else
        {
            foreach (ScoreSnapshotChange change in changes)
            {
                foreach (LibraryChartRow row in rowCache.GetRowsForScoreKeys(change.Md5Keys, change.Sha256Keys))
                { row.RefreshDisplayForDataDependency(MainViewDataDependency.Score); }
            }
        }
    }
}
