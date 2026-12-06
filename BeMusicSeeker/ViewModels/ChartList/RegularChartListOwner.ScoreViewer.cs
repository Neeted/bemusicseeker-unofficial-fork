using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.ViewModels;

internal sealed partial class RegularChartListOwner
{
    private readonly ScoreViewerRegistrationWorkflowOwner scoreViewerRegistration;
    private ScoreViewerViewPreparation scoreViewerPreparation;
    private ScoreViewerRegistrationCatalogue normalBuildScoreViewerCatalogue;

    // 取得Taskはプロファイルで共有し、表示の利用権はライブラリの接続ごとに交換します。
    private sealed record ScoreViewerViewPreparation(RegularChartNavigationRequest Navigation, BMSLibrary Library, Task Catalogue);

    private Task PrepareScoreViewerNavigationAsync(RegularChartNavigationRequest navigation)
    {
        ScoreViewerViewPreparation preparation;
        lock (syncRoot)
        {
            if (scoreViewerRegistration == null || normalLibraryRefreshSource == null || !IsCurrentNavigationUnsafe(navigation))
            { return Task.CompletedTask; }

            preparation = new(navigation, normalLibraryRefreshSource, scoreViewerRegistration.PrepareCatalogueAsync());
            scoreViewerPreparation = preparation;
        }
        return PresentScoreViewerNavigationAsync(preparation);
    }

    private async Task PresentScoreViewerNavigationAsync(ScoreViewerViewPreparation preparation)
    {
        bool readyAtEntry = false;
        await DispatchNavigationAsync(preparation.Navigation, () =>
        {
            if (!IsCurrentScoreViewerPreparation(preparation)) { return Task.CompletedTask; }
            bool keywordRefresh = playlistWorkspace.RequestPlaylistSummaryMode(enabled: false);
            readyAtEntry = preparation.Catalogue.IsCompletedSuccessfully;
            bool needsEmptyTable = playlistWorkspace.IsPlaylistSummaryMode || playlistWorkspace.IsPlaylistDetailViewActive
                || mainChartList.Rows is not ChartListVirtualView { IsScoreViewerUnregistered: true } displayed
                || !ReferenceEquals(displayed.NormalInput?.Library, preparation.Library);
            if (needsEmptyTable && !TryApplyScoreViewerPreparationRows(preparation)) { return Task.CompletedTask; }
            if (!IsCurrentScoreViewerPreparation(preparation)) { return Task.CompletedTask; }

            mainChartList.SetScoreViewerCataloguePresentation(loading: !readyAtEntry, failed: false);
            return PresentScoreViewerSelection(preparation, refreshRequested: readyAtEntry, keywordRefresh);
        }).ConfigureAwait(false);
        if (readyAtEntry) { return; }
        Exception failure = null;
        try { await preparation.Catalogue.ConfigureAwait(false); }
        catch (Exception exception) { failure = exception; }
        await DispatchNavigationAsync(preparation.Navigation, () =>
        {
            if (!IsCurrentScoreViewerPreparation(preparation)) { return Task.CompletedTask; }
            mainChartList.SetScoreViewerCataloguePresentation(loading: false, failed: failure != null);
            if (failure == null) { return PresentScoreViewerSelection(preparation, refreshRequested: true); }
            logWarning("score_viewer_catalogue_preparation_failed: " + failure);
            return Task.CompletedTask;
        }).ConfigureAwait(false);
    }

    // カタログ取得を待つ間も、通常一覧と同じ採用でプレイリストの表・詳細を退役させます。
    private bool TryApplyScoreViewerPreparationRows(ScoreViewerViewPreparation preparation)
    {
        PlaylistSourceRetirementRequest retirement;
        lock (syncRoot)
        {
            if (disposed || !ReferenceEquals(scoreViewerPreparation, preparation)) { return false; }
            retirement = playlistWorkspace.PrepareDetailSourceRetirementWithoutPublishing();
        }
        playlistWorkspace.PublishDetailSourceRetirement(retirement);

        const MainViewUpdateMode mode = MainViewUpdateMode.ScoreViewerUnregisteredFilterSelected;
        var stopwatch = Stopwatch.StartNew();
        MainChartListColumnSelection columns = mainChartList.ResolveColumnSettingForViewUpdate(mode, mode);
        var rowsRequest = new MainChartListRowsApplyRequest
        {
            Rows = Array.Empty<object>(),
            ColumnsSettings = columns.ColumnsSettings,
            SelectionPolicy = MainChartListSelectionPolicy.Reset,
            Summary = MainChartListSummaryUpdate.Explicit(string.Empty),
            ColumnSettingReuse = columns.Reused,
            ColumnPreparationMs = columns.ElapsedMs,
            TerminalStageStartMs = stopwatch.ElapsedMilliseconds,
            Stopwatch = stopwatch,
            OperationContextMode = mode
        };
        PlaylistMainTablePresentationCommit playlistPresentation = null;
        PlaylistSourceClearCommitResult detailSourceClear = null;
        return mainChartList.ApplyPresentation(rowsRequest, commitRows =>
        {
            lock (syncRoot)
            {
                if (disposed || !ReferenceEquals(scoreViewerPreparation, preparation)) { return false; }
                commitRows();
                playlistPresentation = playlistWorkspace.CommitMainTablePresentationWithoutNotification(
                    columns, playlistDetailActive: false, playlistSummaryActive: false);
                detailSourceClear = playlistWorkspace.CommitDetailSourceClearForRegularView(retirement);
                mainChartList.CommitAppliedColumnMode(columns.AppliedMode);
                return true;
            }
        }, () => PublishRegularPlaylistPresentation(playlistPresentation, detailSourceClear)).WasApplied;
    }

    private Task PresentScoreViewerSelection(ScoreViewerViewPreparation preparation, bool refreshRequested, bool keywordRefresh = false)
    {
        if (!IsCurrentScoreViewerPreparation(preparation)) { return Task.CompletedTask; }
        var request = new RegularChartMaintenanceNavigationPresentationRequestedEventArgs(
            MainViewUpdateMode.ScoreViewerUnregisteredFilterSelected, null, keywordRefresh, refreshRequested)
        { Navigation = preparation.Navigation };
        (MaintenanceNavigationPresentationRequested
            ?? throw new InvalidOperationException("Regular chart maintenance navigation presentation is not composed."))(this, request);
        return request.Presentation;
    }

    private bool IsCurrentScoreViewerPreparation(ScoreViewerViewPreparation preparation)
    {
        lock (syncRoot) { return !disposed && ReferenceEquals(scoreViewerPreparation, preparation); }
    }

    private bool IsScoreViewerCataloguePrepared(RegularChartNavigationRequest navigation, BMSLibrary library)
    {
        lock (syncRoot)
        {
            return scoreViewerPreparation is { } preparation && ReferenceEquals(preparation.Navigation, navigation)
                && ReferenceEquals(preparation.Library, library) && preparation.Catalogue.IsCompletedSuccessfully;
        }
    }

    private static bool IsScoreViewerCandidate(ChartListSourceRow row, ScoreViewerRegistrationCatalogueSnapshot catalogue)
        => row.Kind == ChartFileKind.Bms && RightClickActionSettingsSerializer.IsValidMd5(row.Hash) && !catalogue.Contains(row.Hash);

    private void ScoreViewerCatalogueChanged(string md5)
    {
        RegularChartNavigationRequest navigation;
        BMSLibrary library;
        lock (syncRoot)
        {
            if (disposed) { return; }
            navigation = currentNavigation;
            library = normalLibraryRefreshSource;
            // UI配送より先に構築中候補へキーを記録し、古いsnapshotで絞った行を採用前に除きます。
            if (normalBuildCommits != null && ReferenceEquals(normalBuildScoreViewerCatalogue, scoreViewerRegistration.Catalogue))
            { normalBuildMd5Keys.Add(md5); }
            if (navigation != null && scoreViewerPreparation == null) { return; }
        }
        StartViewPreparation((_, _) => DispatchNavigationAsync(navigation, () =>
        {
            if (mainChartList.Rows is not ChartListVirtualView { IsScoreViewerUnregistered: true } view
                || !ReferenceEquals(view.NormalInput?.Library, library))
            { return Task.CompletedTask; }
            using IDisposable selection = view.PreserveSelection();
            OwnedChartToken selected = view.GetNormalTokenAt(mainChartList.SelectedIndex);
            if (view.RefreshKeyDependencies([md5], [], null))
            {
                if (selected != null) { mainChartList.SelectedIndex = view.IndexOfNormalToken(selected); }
                view.PublishOrderChanged();
                mainChartList.UpdateSummaryText(view);
            }
            return Task.CompletedTask;
        }), runOnWorker: false, acceptNavigation: false).ObserveFault("scoreViewerCandidateRefresh");
    }

    /// <summary>操作した表へ採用済みの譜面を表示順で固定して、共通の登録ワークフローへ渡します。</summary>
    internal Task RegisterDisplayedScoreViewerChartsAsync(IList displayedRows)
    {
        if (displayedRows is not ChartListVirtualView { IsScoreViewerUnregistered: true, Count: > 0 } view
            || !ReferenceEquals(mainChartList.Rows, view))
        { return Task.CompletedTask; }
        lock (syncRoot)
        {
            if (disposed || scoreViewerPreparation is not { } preparation
                || !ReferenceEquals(preparation.Library, view.NormalInput?.Library)
                || !preparation.Catalogue.IsCompletedSuccessfully)
            { return Task.CompletedTask; }
        }
        IReadOnlyList<ScoreViewerTarget> targets = view.CaptureScoreViewerTargets();
        return scoreViewerRegistration.RunDisplayedAsync(targets);
    }
}
