using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.Serialization;
using System.Threading;
using System.Windows;
using BeMusicSeeker.Models;
using BeMusicSeeker.Views;
using Livet;

namespace BeMusicSeeker.ViewModels;

/// <summary>
/// Owns main chart-list binding state while the shell keeps refresh orchestration during the transition.
/// </summary>
public sealed class MainChartListViewModel : ViewModel
{
    private MainChartListSummaryUpdate adoptedSummary = MainChartListSummaryUpdate.Explicit(string.Empty);

    /// <summary>画面の寿命内だけ、採用済み件数の言語変更を購読します。</summary>
    internal void AttachLanguagePresentation()
    {
        DetachLanguagePresentation();
        ResourceService.Current.PropertyChanged += LanguageResourcesChanged;
        RefreshSummaryLanguage();
    }

    /// <summary>画面の退役に合わせて件数表示の購読を解除します。</summary>
    internal void DetachLanguagePresentation()
        => ResourceService.Current.PropertyChanged -= LanguageResourcesChanged;

    private void LanguageResourcesChanged(object sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ResourceService.Resources)) { RefreshSummaryLanguage(); }
    }

    /// <summary>採用時に正規化した数値だけを使い、一覧の再列挙・再検索をせず翻訳します。</summary>
    internal void RefreshSummaryLanguage()
    {
        if (adoptedSummary.Kind != MainChartListSummaryKind.NormalCounts) { return; }
        string next = FormatSummaryText(adoptedSummary.RowCount, adoptedSummary.DistinctFolderCount);
        if (summaryText == next) { return; }
        summaryText = next;
        RaisePropertyChanged(nameof(SummaryText));
    }
    private const long ColumnSettingSlowLogThresholdMs = 100L;

    private readonly Action<Action> dispatchPresentationAction;

    private readonly Action<string> log;

    private readonly IMainChartColumnSettingsStore columnSettingsStore;

    internal MainChartRowProjectionOwner RowProjection { get; } = new();

    private IList rows = new List<object>();

    private int selectedIndex;

    private CustomTableColumnSettings columnsSettings;

    private string summaryText = string.Empty;

    private MainChartListSortPresentation sortParameters;

    private MainChartListSortTarget sortTarget;

    private long rowsCommitGeneration;

    /// <summary>実際に現在採用されている行世代です。操作の成功は当該Taskの結果と併せて判定します。</summary>
    internal long RowsGeneration => Interlocked.Read(ref rowsCommitGeneration);

    private readonly object presentationMetadataSyncRoot = new();

    private MainChartListCompletion lastCompletion;

    private MainViewUpdateMode? lastAppliedColumnMode;

    private MainChartListCellEditContext pendingCellEditContext;

    private MainChartListCellEditContext activeCellEditContext;

    private MainChartListOperationContext operationContext = MainChartListOperationContext.Library;

    internal MainChartListViewModel()
        : this(action => action(), _ => { }, new InMemoryMainChartColumnSettingsStore())
    {
    }

    internal MainChartListViewModel(
        Action<Action> dispatchPresentationAction,
        Action<string> log = null,
        IMainChartColumnSettingsStore columnSettingsStore = null)
    {
        this.dispatchPresentationAction = dispatchPresentationAction
            ?? throw new ArgumentNullException(nameof(dispatchPresentationAction));
        this.log = log ?? (_ => { });
        this.columnSettingsStore = columnSettingsStore
            ?? new InMemoryMainChartColumnSettingsStore();
    }

    internal MainChartListCompletion LastCompletion
    {
        get
        {
            lock (presentationMetadataSyncRoot)
            {
                return lastCompletion;
            }
        }
    }

    internal MainViewUpdateMode? LastAppliedColumnMode
    {
        get
        {
            lock (presentationMetadataSyncRoot)
            {
                return lastAppliedColumnMode;
            }
        }
    }

    /// <summary>
    /// Raised after a terminal workflow commits the table's applied column mode.
    /// </summary>
    internal event Action<MainViewUpdateMode> AppliedColumnModeCommitted;

    internal void CommitAppliedColumnMode(MainViewUpdateMode? mode)
    {
        if (!mode.HasValue)
        {
            return;
        }
        lock (presentationMetadataSyncRoot)
        {
            lastAppliedColumnMode = mode.Value;
        }
        AppliedColumnModeCommitted?.Invoke(mode.Value);
    }

    internal MainChartListColumnSelection ResolveColumnSettingForViewUpdate(
        MainViewUpdateMode mode,
        MainViewUpdateMode currentTreeMode)
    {
        var stopwatch = Stopwatch.StartNew();
        MainViewUpdateMode resolvedMode = ChartListRefreshCoordinator.ResolveMainColumnSettingMode(mode, currentTreeMode);
        PlaylistSummaryColumnSettings playlistSummaryColumnsSettings =
            columnSettingsStore.GetPlaylistSummary(ensureCompatibility: false);
        if (CanReuseColumnSetting(
            resolvedMode,
            IsColumnSettingTargetReady(resolvedMode),
            playlistSummaryColumnsSettings != null,
            isInit: false))
        {
            return new MainChartListColumnSelection(
                ColumnsSettings,
                reused: true,
                stopwatch.ElapsedMilliseconds,
                appliedMode: resolvedMode,
                ResolvePlaylistColumnSettingsVisibility(resolvedMode),
                playlistSummaryColumnsSettings);
        }
        return LoadColumnSetting(resolvedMode, currentTreeMode);
    }

    internal MainChartListColumnSelection LoadColumnSetting(
        MainViewUpdateMode mode,
        MainViewUpdateMode currentTreeMode,
        bool isInit = false)
    {
        var stopwatch = Stopwatch.StartNew();
        long stageStartMs = stopwatch.ElapsedMilliseconds;
        if (mode == MainViewUpdateMode.TreeViewFilterNotChanged)
        {
            mode = ChartListRefreshCoordinator.ResolveMainColumnSettingMode(mode, currentTreeMode);
        }
        long normalizeMs = stopwatch.ElapsedMilliseconds - stageStartMs;

        CustomTableColumnSettings columns = ColumnsSettings;
        Visibility visibility = Visibility.Collapsed;
        bool handled = true;
        string caseLabel = "none";
        stageStartMs = stopwatch.ElapsedMilliseconds;
        switch (mode)
        {
            case MainViewUpdateMode.PlaylistFilterSelected:
            case MainViewUpdateMode.PlaylistNotOwnedFilterSelected:
                caseLabel = "playlist";
                columns = columnSettingsStore.GetMain(CustomTableColumnSettings.ViewKind.PLAYLIST, isInit);
                visibility = Visibility.Visible;
                break;
            case MainViewUpdateMode.FolderFilterSelected:
            case MainViewUpdateMode.ScoreViewerUnregisteredFilterSelected:
                caseLabel = "standard";
                columns = columnSettingsStore.GetMain(CustomTableColumnSettings.ViewKind.STANDARD, isInit);
                break;
            case MainViewUpdateMode.UnregisteredFilterSelected:
                caseLabel = "unregistered";
                columns = columnSettingsStore.GetMain(CustomTableColumnSettings.ViewKind.UNREGISTERED, isInit);
                break;
            case MainViewUpdateMode.ZeroNoteFilterSelected:
                caseLabel = "zero-note";
                columns = columnSettingsStore.GetMain(CustomTableColumnSettings.ViewKind.ZERO_NOTE, isInit);
                break;
            case MainViewUpdateMode.ChartInfoParseErrorFilterSelected:
                caseLabel = "chart-info-parse-error";
                columns = columnSettingsStore.GetMain(CustomTableColumnSettings.ViewKind.CHART_INFO_PARSE_ERROR, isInit);
                break;
            case MainViewUpdateMode.FileMissingFilterSelected:
            case MainViewUpdateMode.FileMissingIgnoredFilterSelected:
            case MainViewUpdateMode.WavMissingFilterSelected:
            case MainViewUpdateMode.FullScanAllChartsFilterSelected:
            case MainViewUpdateMode.NewlyInstalledFolderSelected:
                caseLabel = "fullscan";
                columns = columnSettingsStore.GetMain(CustomTableColumnSettings.ViewKind.FULLSCAN, isInit);
                break;
            case MainViewUpdateMode.DuplicateFilterSelected:
            case MainViewUpdateMode.SplitPlacementFilterSelected:
            case MainViewUpdateMode.AudioDuplicateFilterSelected:
                caseLabel = "duplicate";
                columns = columnSettingsStore.GetMain(CustomTableColumnSettings.ViewKind.DUPLICATE, isInit);
                break;
            case MainViewUpdateMode.GarbledFilterSelected:
            case MainViewUpdateMode.GarbleFixedFilterSelected:
                caseLabel = "encoding";
                columns = columnSettingsStore.GetMain(CustomTableColumnSettings.ViewKind.ENCODING, isInit);
                break;
            case MainViewUpdateMode.PendingInstallFolderSelected:
                caseLabel = "install";
                columns = columnSettingsStore.GetMain(CustomTableColumnSettings.ViewKind.INSTALL, isInit);
                break;
            case MainViewUpdateMode.PlayHistorySelected:
                caseLabel = "play-history";
                columns = columnSettingsStore.GetMain(CustomTableColumnSettings.ViewKind.PLAY_HISTORY, isInit);
                break;
            default:
                handled = false;
                break;
        }
        long caseEnsureAssignMs = stopwatch.ElapsedMilliseconds - stageStartMs;

        stageStartMs = stopwatch.ElapsedMilliseconds;
        PlaylistSummaryColumnSettings playlistSummaryColumnsSettings = columnSettingsStore.GetPlaylistSummary(ensureCompatibility: true);
        long playlistSummaryEnsureMs = stopwatch.ElapsedMilliseconds - stageStartMs;
        long elapsedMs = stopwatch.ElapsedMilliseconds;
        if (elapsedMs >= ColumnSettingSlowLogThresholdMs)
        {
            log("column_setting_slow mode=" + mode
                + " case=" + caseLabel
                + " isInit=" + isInit
                + " totalMs=" + elapsedMs
                + " normalizeMs=" + normalizeMs
                + " caseEnsureAssignMs=" + caseEnsureAssignMs
                + " playlistSummaryEnsureMs=" + playlistSummaryEnsureMs
                + " thresholdMs=" + ColumnSettingSlowLogThresholdMs);
        }
        return new MainChartListColumnSelection(
            columns,
            reused: false,
            elapsedMs,
            handled ? mode : null,
            visibility,
            playlistSummaryColumnsSettings);
    }

    private bool CanReuseColumnSetting(
        MainViewUpdateMode resolvedMode,
        bool targetSettingsReady,
        bool playlistSummarySettingsReady,
        bool isInit)
    {
        return !isInit
            && LastAppliedColumnMode == resolvedMode
            && targetSettingsReady
            && playlistSummarySettingsReady;
    }

    private static Visibility ResolvePlaylistColumnSettingsVisibility(MainViewUpdateMode mode)
    {
        return mode is MainViewUpdateMode.PlaylistFilterSelected or MainViewUpdateMode.PlaylistNotOwnedFilterSelected
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private bool IsColumnSettingTargetReady(MainViewUpdateMode mode)
    {
        return TryResolveColumnViewKind(mode, out CustomTableColumnSettings.ViewKind viewKind)
            && columnSettingsStore.IsMainReady(viewKind);
    }

    private static bool TryResolveColumnViewKind(
        MainViewUpdateMode mode,
        out CustomTableColumnSettings.ViewKind viewKind)
    {
        viewKind = mode switch
        {
            MainViewUpdateMode.PlaylistFilterSelected or MainViewUpdateMode.PlaylistNotOwnedFilterSelected => CustomTableColumnSettings.ViewKind.PLAYLIST,
            MainViewUpdateMode.FolderFilterSelected or MainViewUpdateMode.ScoreViewerUnregisteredFilterSelected => CustomTableColumnSettings.ViewKind.STANDARD,
            MainViewUpdateMode.UnregisteredFilterSelected => CustomTableColumnSettings.ViewKind.UNREGISTERED,
            MainViewUpdateMode.ZeroNoteFilterSelected => CustomTableColumnSettings.ViewKind.ZERO_NOTE,
            MainViewUpdateMode.ChartInfoParseErrorFilterSelected => CustomTableColumnSettings.ViewKind.CHART_INFO_PARSE_ERROR,
            MainViewUpdateMode.FileMissingFilterSelected or MainViewUpdateMode.FileMissingIgnoredFilterSelected or MainViewUpdateMode.WavMissingFilterSelected or MainViewUpdateMode.FullScanAllChartsFilterSelected or MainViewUpdateMode.NewlyInstalledFolderSelected => CustomTableColumnSettings.ViewKind.FULLSCAN,
            MainViewUpdateMode.DuplicateFilterSelected or MainViewUpdateMode.SplitPlacementFilterSelected or MainViewUpdateMode.AudioDuplicateFilterSelected => CustomTableColumnSettings.ViewKind.DUPLICATE,
            MainViewUpdateMode.GarbledFilterSelected or MainViewUpdateMode.GarbleFixedFilterSelected => CustomTableColumnSettings.ViewKind.ENCODING,
            MainViewUpdateMode.PendingInstallFolderSelected => CustomTableColumnSettings.ViewKind.INSTALL,
            MainViewUpdateMode.PlayHistorySelected => CustomTableColumnSettings.ViewKind.PLAY_HISTORY,
            _ => default
        };
        return mode is MainViewUpdateMode.PlaylistFilterSelected
            or MainViewUpdateMode.PlaylistNotOwnedFilterSelected
            or MainViewUpdateMode.FolderFilterSelected
            or MainViewUpdateMode.ScoreViewerUnregisteredFilterSelected
            or MainViewUpdateMode.UnregisteredFilterSelected
            or MainViewUpdateMode.ZeroNoteFilterSelected
            or MainViewUpdateMode.ChartInfoParseErrorFilterSelected
            or MainViewUpdateMode.FileMissingFilterSelected
            or MainViewUpdateMode.FileMissingIgnoredFilterSelected
            or MainViewUpdateMode.WavMissingFilterSelected
            or MainViewUpdateMode.FullScanAllChartsFilterSelected
            or MainViewUpdateMode.NewlyInstalledFolderSelected
            or MainViewUpdateMode.DuplicateFilterSelected
            or MainViewUpdateMode.SplitPlacementFilterSelected
            or MainViewUpdateMode.AudioDuplicateFilterSelected
            or MainViewUpdateMode.GarbledFilterSelected
            or MainViewUpdateMode.GarbleFixedFilterSelected
            or MainViewUpdateMode.PendingInstallFolderSelected
            or MainViewUpdateMode.PlayHistorySelected;
    }

    internal void CommitCompletion(MainChartListCompletion completion)
    {
        lock (presentationMetadataSyncRoot)
        {
            lastCompletion = completion;
        }
    }

    /// <summary>
    /// Raised immediately before a different row collection replaces the active main-table rows.
    /// </summary>
    internal event EventHandler RowsReplacing;

    /// <summary>選択維持policyの行差替えで、Binding公開前の選択捕捉と公開後の復元を画面へ委ねます。</summary>
    internal event EventHandler<MainChartListSelectionRestoration> RowsSelectionPreserving;

    internal event EventHandler RowsReplacementCanceled;

    internal event EventHandler RowsReplacementPublishFailed;

    /// <summary>
    /// Raised when the table asks the shell workflow to rebuild rows using a new sort.
    /// </summary>
    internal event EventHandler<MainChartListSortRequestedEventArgs> SortRequested;

    /// <summary>現在文脈の編集能力をpureに評価します。照会でも使うため、購読側は編集開始・受付保存を行いません。</summary>
    internal event EventHandler<MainChartListCellEditBeginningEventArgs> CellEditBeginningRequested;

    internal event EventHandler<MainChartListCellEditContext> CellEditStarted;

    internal event EventHandler<MainChartListCellEditEndedEventArgs> CellEditEndedRequested;

    /// <summary>
    /// Raised on the UI thread when provider-backed visible cells need repainting without replacing rows.
    /// </summary>
    internal event EventHandler DisplayRefreshRequested;

    internal event EventHandler OperationContextChanged;

    internal void PrepareRowsReplacement()
    {
        RowsReplacing?.Invoke(this, EventArgs.Empty);
    }

    internal void CancelRowsReplacement()
    {
        RowsReplacementCanceled?.Invoke(this, EventArgs.Empty);
    }

    internal void FailRowsReplacementPublish()
    {
        RowsReplacementPublishFailed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Gets or sets the rows currently displayed by the main chart table.
    /// </summary>
    public IList Rows
    {
        get => rows;
        set
        {
            if (!ReferenceEquals(rows, value))
            {
                PrepareRowsReplacement();
                DisposeRows(rows);
                ReplaceRowsWithoutNotification(value ?? new List<object>());
                RaisePropertyChanged(nameof(Rows));
                RaisePropertyChanged(nameof(CanRegisterDisplayedScoreViewerCharts));
            }
        }
    }

    private void ReplaceRowsWithoutNotification(IList nextRows)
    {
        if (rows is ChartListVirtualView { IsScoreViewerUnregistered: true } previous)
        { previous.CollectionChanged -= ScoreViewerRowsChanged; }
        rows = nextRows;
        if (rows is ChartListVirtualView { IsScoreViewerUnregistered: true } current)
        { current.CollectionChanged += ScoreViewerRowsChanged; }
    }

    private void ScoreViewerRowsChanged(object sender, NotifyCollectionChangedEventArgs args)
        => RaisePropertyChanged(nameof(CanRegisterDisplayedScoreViewerCharts));

    /// <summary>表へ採用済みの譜面ビューア登録候補が一行以上あるかを返します。</summary>
    public bool CanRegisterDisplayedScoreViewerCharts => IsScoreViewerViewSelected
        && Rows is ChartListVirtualView { IsScoreViewerUnregistered: true, Count: > 0 };

    /// <summary>譜面ビューア未登録画面のツールバーを表示する選択かを返します。</summary>
    public bool IsScoreViewerViewSelected { get; private set; }

    /// <summary>公開一覧と除外情報の取得を待つ状態かを返します。</summary>
    public bool IsScoreViewerCatalogueLoading { get; private set; }

    /// <summary>一覧取得の失敗を、取得済みの候補0件と区別して表示します。</summary>
    public bool HasScoreViewerCataloguePreparationFailed { get; private set; }

    /// <summary>現在のツリー選択を未登録画面の表示へ反映します。</summary>
    internal void SetScoreViewerViewSelected(bool selected)
    {
        if (IsScoreViewerViewSelected == selected) { return; }
        IsScoreViewerViewSelected = selected;
        RaisePropertyChanged(nameof(IsScoreViewerViewSelected));
        RaisePropertyChanged(nameof(CanRegisterDisplayedScoreViewerCharts));
    }

    /// <summary>現在の選択で採用した公開一覧の準備状態を公開します。</summary>
    internal void SetScoreViewerCataloguePresentation(bool loading, bool failed)
    {
        if (IsScoreViewerCatalogueLoading == loading && HasScoreViewerCataloguePreparationFailed == failed) { return; }
        IsScoreViewerCatalogueLoading = loading;
        HasScoreViewerCataloguePreparationFailed = failed;
        RaisePropertyChanged(nameof(IsScoreViewerCatalogueLoading));
        RaisePropertyChanged(nameof(HasScoreViewerCataloguePreparationFailed));
    }

    /// <summary>
    /// Gets or sets the selected row index in the main chart table.
    /// </summary>
    public int SelectedIndex
    {
        get => selectedIndex;
        set
        {
            if (selectedIndex != value)
            {
                selectedIndex = value;
                RaisePropertyChanged(nameof(SelectedIndex));
            }
        }
    }

    /// <summary>
    /// Gets or sets the column settings used by the main chart table and its header menus.
    /// </summary>
    public CustomTableColumnSettings ColumnsSettings
    {
        get => columnsSettings;
        set
        {
            if (ReferenceEquals(columnsSettings, value))
            {
                return;
            }

            columnsSettings = value;
            RaisePropertyChanged(nameof(ColumnsSettings));
            RaisePropertyChanged(nameof(RowDragKind));
        }
    }

    /// <summary>
    /// Gets the drag behavior derived from the active main chart-table column settings.
    /// </summary>
    public CustomTableRowDragKind RowDragKind => ResolveRowDragKind(ColumnsSettings);

    /// <summary>
    /// 主一覧の集計文言を取得または明示設定します。直接の設定は通常件数の再整形入力を解除します。
    /// </summary>
    public string SummaryText
    {
        get => summaryText;
        set
        {
            string next = value ?? string.Empty;
            adoptedSummary = MainChartListSummaryUpdate.Explicit(next);
            if (summaryText != next)
            {
                summaryText = next;
                RaisePropertyChanged(nameof(SummaryText));
            }
        }
    }

    /// <summary>
    /// Gets the sort currently presented by the main chart table.
    /// </summary>
    public MainChartListSortPresentation SortParameters => sortParameters;

    /// <summary>
    /// Gets the immutable operation context for the rows currently presented by the main chart table.
    /// </summary>
    internal MainChartListOperationContext CurrentOperationContext => Volatile.Read(ref operationContext);

    /// <summary>実際に表示している一覧が導入保留区分かを返します。操作バーの表示に使用します。</summary>
    public bool IsPendingInstallViewActive => CurrentOperationContext.OperationSection == MainViewOperationSection.InstallPending;

    /// <summary>
    /// Updates the operation context synchronously with the shell's selected main-view mode.
    /// </summary>
    internal void SetOperationContext(MainViewUpdateMode mode)
    {
        Volatile.Write(ref operationContext, MainChartListOperationContext.FromMode(mode));
    }

    internal bool CommitOperationContextWithoutNotification(MainViewUpdateMode mode)
    {
        MainChartListOperationContext previous = CurrentOperationContext;
        var next = MainChartListOperationContext.FromMode(mode);
        Volatile.Write(ref operationContext, next);
        return previous.OperationSection != next.OperationSection
            || previous.SourceScope != next.SourceScope;
    }

    internal void PublishOperationContextChanged(bool changed)
    {
        if (changed)
        {
            RaisePropertyChanged(nameof(IsPendingInstallViewActive));
            OperationContextChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Updates the active sort presentation when the shell changes between regular and play-history views.
    /// </summary>
    /// <param name="value">The active sort parameters.</param>
    /// <param name="target">The workflow that owns the active sort.</param>
    internal void SetSortPresentation(MainChartListSortPresentation value, MainChartListSortTarget target)
    {
        dispatchPresentationAction(() => SetSortPresentationCore(value, target));
    }

    private void SetSortPresentationCore(MainChartListSortPresentation value, MainChartListSortTarget target)
    {
        bool changed = sortTarget != target
            || !AreSameSortParameters(sortParameters, value);
        sortTarget = target;
        sortParameters = value;
        if (changed)
        {
            RaisePropertyChanged(nameof(SortParameters));
        }
    }

    /// <summary>
    /// Captures a table sort interaction together with the workflow currently presented by the child owner.
    /// </summary>
    /// <param name="columnName">The requested sort member.</param>
    /// <param name="direction">The requested direction.</param>
    internal void RequestSort(string columnName, ListSortDirection direction)
    {
        if (string.IsNullOrWhiteSpace(columnName))
        {
            return;
        }
        SortRequested?.Invoke(this, new MainChartListSortRequestedEventArgs(columnName, direction, sortTarget));
    }

    /// <summary>現在文脈の編集可否だけを照会し、受付中・編集中のセルを変更しません。</summary>
    internal bool CanBeginCellEdit(object row, string propertyName)
    {
        return EvaluateCellEdit(CreateCellEditContext(row, propertyName));
    }

    /// <summary>照会と同じ判断を実開始時に再評価し、受理したセルだけを開始通知へ引き渡します。</summary>
    internal bool TryBeginCellEdit(object row, string propertyName)
    {
        return TryBeginCellEditCore(CreateCellEditContext(row, propertyName));
    }

    private MainChartListCellEditContext CreateCellEditContext(object row, string propertyName)
    {
        MainChartListOperationContext context = CurrentOperationContext;
        return new MainChartListCellEditContext(
            row,
            propertyName,
            context.SourceScope,
            context.OperationSection);
    }

    private bool TryBeginCellEditCore(MainChartListCellEditContext context)
    {
        bool accepted = EvaluateCellEdit(context);
        pendingCellEditContext = accepted ? context : null;
        return accepted;
    }

    private bool EvaluateCellEdit(MainChartListCellEditContext context)
    {
        if (context == null)
        {
            return false;
        }
        var request = new MainChartListCellEditBeginningEventArgs(context);
        CellEditBeginningRequested?.Invoke(this, request);
        return request.Accepted;
    }

    internal void NotifyCellEditStarted(object row, string propertyName)
    {
        if (IsSameCellEdit(pendingCellEditContext, row, propertyName))
        {
            activeCellEditContext = pendingCellEditContext;
            pendingCellEditContext = null;
            CellEditStarted?.Invoke(this, activeCellEditContext);
        }
    }

    /// <summary>同じ編集の開始範囲へ確定入力と捕捉済み原文を一回だけ配送し、配送前に活動中の要求を解放します。</summary>
    internal void RequestCellEditEnded(object row, string propertyName, string text, bool commit, string originalText = null)
    {
        if (IsSameCellEdit(activeCellEditContext, row, propertyName))
        {
            MainChartListCellEditContext context = activeCellEditContext;
            activeCellEditContext = null;
            var request = new MainChartListCellEditEndedEventArgs(context, text, commit, originalText);
            CellEditEndedRequested?.Invoke(this, request);
        }
    }

    private static bool IsSameCellEdit(
        MainChartListCellEditContext context,
        object row,
        string propertyName)
    {
        return context != null
            && ReferenceEquals(context.Row, row)
            && string.Equals(context.PropertyName, propertyName, StringComparison.Ordinal);
    }

    /// <summary>
    /// Requests repaint of the existing main-table rows while preserving the ItemsSource and selection.
    /// </summary>
    internal void RequestDisplayRefresh()
    {
        EventHandler handler = DisplayRefreshRequested;
        if (handler == null)
        {
            return;
        }

        dispatchPresentationAction(() => handler(this, EventArgs.Empty));
    }

    /// <summary>
    /// Replaces main chart-table rows and optionally refreshes the normal row-count summary.
    /// </summary>
    /// <param name="nextRows">Rows that should be shown by the main chart table.</param>
    /// <param name="updateSummary">true to update the normal chart-list summary.</param>
    public void SetRows(IList nextRows, bool updateSummary)
    {
        Rows = nextRows;
        if (updateSummary)
        {
            UpdateSummaryText(nextRows);
        }
    }

    /// <summary>
    /// Replaces main chart-table rows using a known distinct-folder count for summary generation.
    /// </summary>
    /// <param name="nextRows">Rows that should be shown by the main chart table.</param>
    /// <param name="distinctFolderCount">Distinct folder count for the visible row set.</param>
    /// <param name="updateSummary">true to update the normal chart-list summary.</param>
    public void SetRows(IList nextRows, int distinctFolderCount, bool updateSummary)
    {
        Rows = nextRows;
        if (updateSummary)
        {
            UpdateSummaryText(nextRows?.Count ?? 0, distinctFolderCount);
        }
    }

    /// <summary>
    /// 通常一覧の行から件数を捕捉し、行集合を保持せず言語再整形できる数値へ正規化します。
    /// </summary>
    /// <param name="rowsForSummary">表示件数とフォルダ数の入力です。nullは明示的に集計を解除します。</param>
    public void UpdateSummaryText(IList rowsForSummary)
    {
        if (rowsForSummary == null)
        {
            SummaryText = string.Empty;
            return;
        }

        if (rowsForSummary is IChartListViewMetadata metadata)
        {
            UpdateSummaryText(metadata.RowCount, metadata.DistinctFolderCount);
            return;
        }

        UpdateSummaryText(rowsForSummary.Count, CountDistinctFoldersForRows(rowsForSummary));
    }

    /// <summary>
    /// 採用する通常一覧の件数を保持して表示し、以後の言語変更で同じ数値を再整形します。
    /// </summary>
    /// <param name="rowCount">表示する譜面件数。</param>
    /// <param name="distinctFolderCount">表示するフォルダ数。不明値の扱いは既存の書式に従います。</param>
    public void UpdateSummaryText(int rowCount, int distinctFolderCount)
    {
        SummaryText = FormatSummaryText(rowCount, distinctFolderCount);
        adoptedSummary = MainChartListSummaryUpdate.NormalCounts(rowCount, distinctFolderCount);
    }

    /// <summary>
    /// Applies one main chart-list terminal state transition without shell callbacks.
    /// </summary>
    internal MainChartListRowsApplyResult ApplyRows(MainChartListRowsApplyRequest request)
    {
        MainChartListPreparedRowsApply prepared = PrepareRowsApply(request);
        MainChartListRowsCommit commit;
        try
        {
            commit = CommitPreparedRows(prepared);
        }
        catch
        {
            CancelPreparedRowsApply(prepared);
            throw;
        }

        return PublishRowsCommit(commit);
    }

    internal MainChartListRowsTransition PrepareRowsTransition(MainChartListRowsApplyRequest request)
    {
        return new MainChartListRowsTransition(this, PrepareRowsApply(request));
    }

    internal MainChartListPresentationApplyResult ApplyPresentation(
        MainChartListRowsApplyRequest request,
        Func<Action, bool> tryCommitPresentation,
        Action publishRelated)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }
        if (tryCommitPresentation == null)
        {
            throw new ArgumentNullException(nameof(tryCommitPresentation));
        }
        if (publishRelated == null)
        {
            throw new ArgumentNullException(nameof(publishRelated));
        }

        MainChartListRowsTransition transition = PrepareRowsTransition(request);
        ExceptionDispatchInfo preTransferException = null;
        Exception commitException = null;
        bool applied = false;
        try
        {
            applied = tryCommitPresentation(transition.CommitOwnership);
        }
        catch (Exception ex)
        {
            if (!transition.OwnershipTransferred)
            {
                preTransferException = ExceptionDispatchInfo.Capture(ex);
            }
            else
            {
                commitException = ex;
                applied = true;
            }
        }

        if (!applied)
        {
            if (transition.OwnershipTransferred)
            {
                commitException = new InvalidOperationException("The main chart-list presentation callback returned false after ownership transfer.");
                applied = true;
            }
            else
            {
                transition.Cancel();
                preTransferException?.Throw();
                return MainChartListPresentationApplyResult.Stale();
            }
        }
        else if (!transition.OwnershipTransferred)
        {
            transition.Cancel();
            throw new InvalidOperationException("The main chart-list presentation callback returned true without transferring ownership.");
        }

        var publishExceptions = new List<Exception>();
        if (commitException != null)
        {
            publishExceptions.Add(commitException);
        }
        MainChartListRowsApplyResult rowsApply = default;
        try
        {
            rowsApply = transition.Complete();
        }
        catch (Exception ex)
        {
            publishExceptions.Add(ex);
        }
        try
        {
            publishRelated();
        }
        catch (Exception ex)
        {
            publishExceptions.Add(ex);
        }
        if (publishExceptions.Count > 0)
        {
            throw new MainChartListPresentationPublishException(
                new AggregateException(publishExceptions),
                rowsApply);
        }
        return MainChartListPresentationApplyResult.Applied(rowsApply);
    }

    private MainChartListPreparedRowsApply PrepareRowsApply(MainChartListRowsApplyRequest request)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }
        if (request.Rows == null)
        {
            throw new ArgumentNullException(nameof(request.Rows));
        }
        if (request.Stopwatch == null)
        {
            throw new ArgumentNullException(nameof(request.Stopwatch));
        }
        if (request.ColumnsSettings == null)
        {
            throw new ArgumentNullException(nameof(request.ColumnsSettings));
        }

        MainChartListSummaryUpdate nextSummary = NormalizeSummary(request.Summary);
        string nextSummaryText = ResolveSummaryText(nextSummary);
        int nextSelectedIndex = request.SelectionPolicy == MainChartListSelectionPolicy.Reset
            ? -1
            : selectedIndex;
        bool rowsChanged = !ReferenceEquals(rows, request.Rows);
        bool columnsChanged = !ReferenceEquals(columnsSettings, request.ColumnsSettings);
        bool summaryChanged = summaryText != nextSummaryText;
        bool selectionChanged = selectedIndex != nextSelectedIndex;

        long prepareSwapMs = 0L;
        bool rowsReplacementPrepared = rowsChanged && request.RowsAlreadyPrepared;
        if (rowsChanged && !request.RowsAlreadyPrepared)
        {
            long prepareStartMs = request.Stopwatch.ElapsedMilliseconds;
            try
            {
                PrepareRowsReplacement();
            }
            catch (Exception prepareException)
            {
                try
                {
                    CancelRowsReplacement();
                }
                catch (Exception cleanupException)
                {
                    throw new AggregateException(prepareException, cleanupException);
                }
                throw;
            }
            prepareSwapMs = request.Stopwatch.ElapsedMilliseconds - prepareStartMs;
            rowsReplacementPrepared = true;
        }

        return new MainChartListPreparedRowsApply(
            request,
            nextSummaryText,
            nextSelectedIndex,
            rowsChanged,
            columnsChanged,
            summaryChanged,
            selectionChanged,
            rowsReplacementPrepared,
            prepareSwapMs)
        { NextSummary = nextSummary };
    }

    private MainChartListRowsCommit CommitPreparedRows(MainChartListPreparedRowsApply prepared)
    {
        return CommitPreparedRowsCore(prepared, disposePreviousRows: true);
    }

    internal MainChartListRowsCommit CommitPreparedRowsWithoutDisposal(MainChartListPreparedRowsApply prepared)
    {
        return CommitPreparedRowsCore(prepared, disposePreviousRows: false);
    }

    private MainChartListRowsCommit CommitPreparedRowsCore(
        MainChartListPreparedRowsApply prepared,
        bool disposePreviousRows)
    {
        if (prepared == null)
        {
            throw new ArgumentNullException(nameof(prepared));
        }
        if (prepared.Committed)
        {
            throw new InvalidOperationException("The prepared main chart-list rows were already committed.");
        }

        MainChartListRowsApplyRequest request = prepared.Request;
        long columnSettingStartMs = request.Stopwatch.ElapsedMilliseconds;
        long columnSettingMs = request.ColumnPreparationMs
            + request.Stopwatch.ElapsedMilliseconds
            - columnSettingStartMs;

        long setViewStartMs = request.Stopwatch.ElapsedMilliseconds;
        IList previousRows = null;
        if (prepared.RowsChanged)
        {
            previousRows = rows;
            if (disposePreviousRows)
            {
                DisposeRows(previousRows);
                previousRows = null;
            }
            ReplaceRowsWithoutNotification(request.Rows);
        }
        columnsSettings = request.ColumnsSettings;
        selectedIndex = prepared.NextSelectedIndex;
        summaryText = prepared.NextSummaryText;
        adoptedSummary = prepared.NextSummary;
        bool operationContextChanged = request.OperationContextMode.HasValue
            && CommitOperationContextWithoutNotification(request.OperationContextMode.Value);
        prepared.Committed = true;
        long commitGeneration = Interlocked.Increment(ref rowsCommitGeneration);

        return new MainChartListRowsCommit(
            prepared,
            columnSettingMs,
            request.Stopwatch.ElapsedMilliseconds - setViewStartMs,
            previousRows,
            commitGeneration,
            operationContextChanged);
    }

    internal void DisposeCommittedRows(MainChartListRowsCommit commit)
    {
        if (commit == null)
        {
            throw new ArgumentNullException(nameof(commit));
        }
        if (commit.PreviousRowsPendingDisposal == null)
        {
            return;
        }

        IList previousRows = commit.PreviousRowsPendingDisposal;
        commit.PreviousRowsPendingDisposal = null;
        var disposeExceptions = new List<Exception>();
        if (previousRows is IChartListViewMetadata metadata)
        {
            try
            {
                metadata.DisposeRealizedRows();
            }
            catch (Exception ex)
            {
                disposeExceptions.Add(ex);
            }
        }
        else
        {
            foreach (object row in previousRows)
            {
                if (row is not IDisposable disposable)
                {
                    continue;
                }
                try
                {
                    disposable.Dispose();
                }
                catch (Exception ex)
                {
                    disposeExceptions.Add(ex);
                }
            }
        }
        if (disposeExceptions.Count > 0)
        {
            throw new AggregateException("One or more previous main chart rows failed to dispose.", disposeExceptions);
        }
    }

    internal MainChartListRowsApplyResult PublishRowsCommit(MainChartListRowsCommit commit)
    {
        if (commit == null)
        {
            throw new ArgumentNullException(nameof(commit));
        }
        if (commit.Published)
        {
            throw new InvalidOperationException("The main chart-list rows commit was already published.");
        }

        MainChartListPreparedRowsApply prepared = commit.Prepared;
        MainChartListRowsApplyRequest request = prepared.Request;
        long columnSettingMs = commit.ColumnSettingMs;
        long setViewNotificationStartMs = request.Stopwatch.ElapsedMilliseconds;
        long columnNotificationMs = 0L;
        var publishExceptions = new List<Exception>();
        MainChartListSelectionRestoration selectionRestoration = null;
        if (prepared.RowsChanged && request.SelectionPolicy == MainChartListSelectionPolicy.Preserve && IsCurrentRowsCommit(commit))
        {
            selectionRestoration = new(request.Rows);
            TryPublish(() => RowsSelectionPreserving?.Invoke(this, selectionRestoration), publishExceptions);
        }
        if (prepared.RowsChanged && IsCurrentRowsCommit(commit))
        {
            TryPublish(() => RaisePropertyChanged(nameof(Rows)), publishExceptions);
            if (IsScoreViewerViewSelected)
            { TryPublish(() => RaisePropertyChanged(nameof(CanRegisterDisplayedScoreViewerCharts)), publishExceptions); }
        }
        if (prepared.ColumnsChanged && IsCurrentRowsCommit(commit))
        {
            long columnNotificationStartMs = request.Stopwatch.ElapsedMilliseconds;
            TryPublish(() => RaisePropertyChanged(nameof(ColumnsSettings)), publishExceptions);
            if (IsCurrentRowsCommit(commit))
            {
                TryPublish(() => RaisePropertyChanged(nameof(RowDragKind)), publishExceptions);
            }
            columnNotificationMs = request.Stopwatch.ElapsedMilliseconds - columnNotificationStartMs;
            columnSettingMs += columnNotificationMs;
        }
        if (prepared.SummaryChanged && IsCurrentRowsCommit(commit))
        {
            TryPublish(() => RaisePropertyChanged(nameof(SummaryText)), publishExceptions);
        }
        if (prepared.SelectionChanged && IsCurrentRowsCommit(commit))
        {
            TryPublish(() => RaisePropertyChanged(nameof(SelectedIndex)), publishExceptions);
        }
        if (selectionRestoration != null && IsCurrentRowsCommit(commit))
        {
            TryPublish(selectionRestoration.Restore, publishExceptions);
        }
        if (commit.OperationContextChanged && IsCurrentRowsCommit(commit))
        {
            TryPublish(() => PublishOperationContextChanged(changed: true), publishExceptions);
        }
        if (publishExceptions.Count > 0 && prepared.RowsReplacementPrepared)
        {
            TryPublish(FailRowsReplacementPublish, publishExceptions);
        }

        commit.Published = true;
        long setViewMs = commit.CommitSetViewMs
            + request.Stopwatch.ElapsedMilliseconds
            - setViewNotificationStartMs
            - columnNotificationMs;
        long columnStageMs = request.Stopwatch.ElapsedMilliseconds - request.TerminalStageStartMs;
        var result = new MainChartListRowsApplyResult(
            prepared.PrepareSwapMs,
            columnSettingMs,
            setViewMs,
            columnStageMs,
            request.ColumnSettingReuse,
            commit.Generation);
        if (publishExceptions.Count > 0)
        {
            throw new AggregateException(
                "One or more main chart-list presentation notifications failed.",
                publishExceptions);
        }
        return result;
    }

    private static void TryPublish(Action publish, ICollection<Exception> exceptions)
    {
        try
        {
            publish();
        }
        catch (Exception ex)
        {
            exceptions.Add(ex);
        }
    }

    private bool IsCurrentRowsCommit(MainChartListRowsCommit commit)
    {
        return commit.Generation == Interlocked.Read(ref rowsCommitGeneration);
    }

    internal void CancelPreparedRowsApply(MainChartListPreparedRowsApply prepared)
    {
        if (prepared?.RowsReplacementPrepared == true && !prepared.Committed)
        {
            CancelRowsReplacement();
        }
    }

    private static CustomTableRowDragKind ResolveRowDragKind(CustomTableColumnSettings settings)
    {
        return CustomTableRowDragKind.PlaylistDropCandidateRows;
    }

    private static bool AreSameSortParameters(
        MainChartListSortPresentation left,
        MainChartListSortPresentation right)
    {
        return left == null
            ? right == null
            : right != null
                && left.ColumnsName == right.ColumnsName
                && left.Direction == right.Direction;
    }

    private string ResolveSummaryText(MainChartListSummaryUpdate summary)
    {
        return summary.Kind switch
        {
            MainChartListSummaryKind.Preserve => summaryText,
            MainChartListSummaryKind.NormalRows => FormatSummaryText(
                summary.Rows.Count,
                summary.Rows is IChartListViewMetadata metadata
                    ? metadata.DistinctFolderCount
                    : CountDistinctFoldersForRows(summary.Rows)),
            MainChartListSummaryKind.NormalCounts => FormatSummaryText(summary.RowCount, summary.DistinctFolderCount),
            MainChartListSummaryKind.Explicit => summary.Text,
            _ => throw new ArgumentOutOfRangeException(nameof(summary)),
        };
    }

    private MainChartListSummaryUpdate NormalizeSummary(MainChartListSummaryUpdate summary)
        => summary.Kind switch
        {
            MainChartListSummaryKind.Preserve => adoptedSummary,
            MainChartListSummaryKind.NormalRows => MainChartListSummaryUpdate.NormalCounts(summary.Rows.Count,
                summary.Rows is IChartListViewMetadata metadata ? metadata.DistinctFolderCount
                    : CountDistinctFoldersForRows(summary.Rows)),
            _ => summary
        };

    private static string FormatSummaryText(int rowCount, int distinctFolderCount)
    {
        string text = "[" + rowCount + BeMusicSeeker.Properties.Resources.Num_songs;
        if (distinctFolderCount > 1)
        {
            return text + " / " + distinctFolderCount + BeMusicSeeker.Properties.Resources.Num_folders + "]";
        }
        return text + "]";
    }

    private static int CountDistinctFoldersForRows(IEnumerable rowsToCount)
    {
        if (rowsToCount == null)
        {
            return -1;
        }

        return rowsToCount.Cast<object>()
            .Select(GetSummaryFolderName)
            .Where(folder => !string.IsNullOrWhiteSpace(folder))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
    }

    private static string GetSummaryFolderName(object row)
    {
        if (row is PlaylistDetailRow playlistDetailRow)
        {
            return playlistDetailRow.Folder;
        }
        if (row is LibraryChartRow libraryChartRow)
        {
            return libraryChartRow.Folder;
        }
        return string.Empty;
    }

    /// <summary>
    /// Disposes realized or materialized row objects using the same contract as the legacy root chart-list setter.
    /// </summary>
    /// <param name="rowsToDispose">Rows that are about to leave the main chart table.</param>
    internal static void DisposeRows(IEnumerable rowsToDispose)
    {
        if (rowsToDispose == null)
        {
            return;
        }

        if (rowsToDispose is IChartListViewMetadata metadata)
        {
            metadata.DisposeRealizedRows();
            return;
        }

        foreach (object row in rowsToDispose)
        {
            if (row is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }
}

internal sealed class MainChartListOperationContext
{
    internal static MainChartListOperationContext Library { get; } = new(
        MainViewOperationSection.Library,
        ChartOperationSourceScope.Library);

    internal MainChartListOperationContext(
        MainViewOperationSection operationSection,
        ChartOperationSourceScope sourceScope)
    {
        OperationSection = operationSection;
        SourceScope = sourceScope;
    }

    internal MainViewOperationSection OperationSection { get; }

    internal ChartOperationSourceScope SourceScope { get; }

    internal static MainChartListOperationContext FromMode(MainViewUpdateMode mode)
    {
        MainViewOperationSection section = mode switch
        {
            MainViewUpdateMode.PendingInstallFolderSelected => MainViewOperationSection.InstallPending,
            MainViewUpdateMode.NewlyInstalledFolderSelected => MainViewOperationSection.InstallInstalled,
            MainViewUpdateMode.PlaylistFilterSelected or MainViewUpdateMode.PlaylistNotOwnedFilterSelected => MainViewOperationSection.Playlist,
            MainViewUpdateMode.FullScanAllChartsFilterSelected or MainViewUpdateMode.FileMissingFilterSelected or MainViewUpdateMode.FileMissingIgnoredFilterSelected or MainViewUpdateMode.WavMissingFilterSelected => MainViewOperationSection.FullScanCheck,
            MainViewUpdateMode.ChartInfoParseErrorFilterSelected => MainViewOperationSection.ChartInfoParseError,
            MainViewUpdateMode.PlayHistorySelected => MainViewOperationSection.PlayHistory,
            _ => MainViewOperationSection.Library,
        };
        ChartOperationSourceScope sourceScope = section switch
        {
            MainViewOperationSection.InstallPending => ChartOperationSourceScope.PendingPackage,
            MainViewOperationSection.InstallInstalled => ChartOperationSourceScope.NewlyInstalledPackage,
            _ => ChartOperationSourceScope.Library,
        };
        return new MainChartListOperationContext(section, sourceScope);
    }
}

internal sealed class MainChartListCellEditContext : EventArgs
{
    internal MainChartListCellEditContext(
        object row,
        string propertyName,
        ChartOperationSourceScope sourceScope,
        MainViewOperationSection operationSection)
    {
        Row = row;
        PropertyName = propertyName ?? string.Empty;
        SourceScope = sourceScope;
        OperationSection = operationSection;
    }

    internal object Row { get; }

    internal string PropertyName { get; }

    internal ChartOperationSourceScope SourceScope { get; }

    internal MainViewOperationSection OperationSection { get; }
}

internal sealed class MainChartListCellEditBeginningEventArgs : EventArgs
{
    internal MainChartListCellEditBeginningEventArgs(MainChartListCellEditContext context)
    {
        Context = context ?? throw new ArgumentNullException(nameof(context));
    }

    internal MainChartListCellEditContext Context { get; }

    internal bool Accepted { get; set; }
}

internal sealed class MainChartListCellEditEndedEventArgs : EventArgs
{
    /// <summary>開始時の文脈・原文と終端入力を保持します。原文を持たない直接要求は省略できますが行から補完しません。</summary>
    internal MainChartListCellEditEndedEventArgs(MainChartListCellEditContext context, string text, bool commit, string originalText = null)
    {
        Context = context ?? throw new ArgumentNullException(nameof(context));
        OriginalText = originalText;
        Text = text ?? string.Empty;
        Commit = commit;
    }

    internal MainChartListCellEditContext Context { get; }

    internal string Text { get; }

    /// <summary>編集部品が開始時に捕捉した原文です。行の現在値から再構成しません。</summary>
    internal string OriginalText { get; }

    internal bool Commit { get; }
}

/// <summary>
/// Identifies which root workflow owns a sort interaction shown by the shared main table.
/// </summary>
internal enum MainChartListSortTarget
{
    /// <summary>
    /// The normal library or playlist-detail table presentation workflow.
    /// </summary>
    Regular,

    /// <summary>
    /// The play-history workflow.
    /// </summary>
    PlayHistory
}

/// <summary>
/// Carries one main-table sort interaction from the child owner to the existing build orchestration.
/// </summary>
internal sealed class MainChartListSortRequestedEventArgs : EventArgs
{
    internal MainChartListSortRequestedEventArgs(
        string columnName,
        ListSortDirection direction,
        MainChartListSortTarget target,
        long ownerRevision = 0L)
    {
        ColumnName = columnName ?? string.Empty;
        Direction = direction;
        Target = target;
        OwnerRevision = ownerRevision;
    }

    /// <summary>
    /// Gets the requested sort member.
    /// </summary>
    internal string ColumnName { get; }

    /// <summary>
    /// Gets the requested direction.
    /// </summary>
    internal ListSortDirection Direction { get; }

    /// <summary>
    /// Gets the workflow that was active when the interaction occurred.
    /// </summary>
    internal MainChartListSortTarget Target { get; }

    /// <summary>
    /// Gets the owning workflow revision, or zero before the request reaches its owner.
    /// </summary>
    internal long OwnerRevision { get; }
}

internal enum MainChartListSelectionPolicy
{
    Preserve,
    Reset
}

internal enum MainChartListSummaryKind
{
    Preserve,
    NormalRows,
    NormalCounts,
    Explicit
}

internal readonly struct MainChartListSummaryUpdate
{
    private MainChartListSummaryUpdate(
        MainChartListSummaryKind kind,
        IList rows,
        int rowCount,
        int distinctFolderCount,
        string text)
    {
        Kind = kind;
        Rows = rows;
        RowCount = rowCount;
        DistinctFolderCount = distinctFolderCount;
        Text = text ?? string.Empty;
    }

    internal MainChartListSummaryKind Kind { get; }

    internal IList Rows { get; }

    internal int RowCount { get; }

    internal int DistinctFolderCount { get; }

    internal string Text { get; }

    internal static MainChartListSummaryUpdate Preserve() => new(MainChartListSummaryKind.Preserve, null, 0, 0, string.Empty);

    internal static MainChartListSummaryUpdate NormalRows(IList rows) => new(
        MainChartListSummaryKind.NormalRows,
        rows ?? throw new ArgumentNullException(nameof(rows)),
        0,
        0,
        string.Empty);

    internal static MainChartListSummaryUpdate NormalCounts(int rowCount, int distinctFolderCount) => new(
        MainChartListSummaryKind.NormalCounts,
        null,
        rowCount,
        distinctFolderCount,
        string.Empty);

    internal static MainChartListSummaryUpdate Explicit(string text) => new(
        MainChartListSummaryKind.Explicit,
        null,
        0,
        0,
        text);
}

internal sealed class MainChartListRowsApplyRequest
{
    internal IList Rows { get; set; }

    internal CustomTableColumnSettings ColumnsSettings { get; set; }

    internal MainChartListSelectionPolicy SelectionPolicy { get; set; }

    internal MainChartListSummaryUpdate Summary { get; set; }

    internal bool ColumnSettingReuse { get; set; }

    internal long ColumnPreparationMs { get; set; }

    internal long TerminalStageStartMs { get; set; }

    internal Stopwatch Stopwatch { get; set; }

    internal bool RowsAlreadyPrepared { get; set; }

    internal MainViewUpdateMode? OperationContextMode { get; set; }
}

internal sealed class MainChartListPreparedRowsApply
{
    /// <summary>採用後に行集合を保持しない、数値または明示文言へ正規化した集計です。</summary>
    internal MainChartListSummaryUpdate NextSummary { get; init; }
    internal MainChartListPreparedRowsApply(
        MainChartListRowsApplyRequest request,
        string nextSummaryText,
        int nextSelectedIndex,
        bool rowsChanged,
        bool columnsChanged,
        bool summaryChanged,
        bool selectionChanged,
        bool rowsReplacementPrepared,
        long prepareSwapMs)
    {
        Request = request;
        NextSummaryText = nextSummaryText;
        NextSelectedIndex = nextSelectedIndex;
        RowsChanged = rowsChanged;
        ColumnsChanged = columnsChanged;
        SummaryChanged = summaryChanged;
        SelectionChanged = selectionChanged;
        RowsReplacementPrepared = rowsReplacementPrepared;
        PrepareSwapMs = prepareSwapMs;
    }

    internal MainChartListRowsApplyRequest Request { get; }

    internal string NextSummaryText { get; }

    internal int NextSelectedIndex { get; }

    internal bool RowsChanged { get; }

    internal bool ColumnsChanged { get; }

    internal bool SummaryChanged { get; }

    internal bool SelectionChanged { get; }

    internal bool RowsReplacementPrepared { get; }

    internal long PrepareSwapMs { get; }

    internal bool Committed { get; set; }
}

internal readonly struct MainChartListColumnSelection
{
    internal MainChartListColumnSelection(
        CustomTableColumnSettings columnsSettings,
        bool reused,
        long elapsedMs,
        MainViewUpdateMode? appliedMode,
        Visibility playlistColumnSettingsVisibility,
        PlaylistSummaryColumnSettings playlistSummaryColumnsSettings)
    {
        ColumnsSettings = columnsSettings;
        Reused = reused;
        ElapsedMs = elapsedMs;
        AppliedMode = appliedMode;
        PlaylistColumnSettingsVisibility = playlistColumnSettingsVisibility;
        PlaylistSummaryColumnsSettings = playlistSummaryColumnsSettings;
    }

    internal CustomTableColumnSettings ColumnsSettings { get; }

    internal bool Reused { get; }

    internal long ElapsedMs { get; }

    internal MainViewUpdateMode? AppliedMode { get; }

    internal Visibility PlaylistColumnSettingsVisibility { get; }

    internal PlaylistSummaryColumnSettings PlaylistSummaryColumnsSettings { get; }
}

internal sealed class MainChartListRowsCommit
{
    internal MainChartListRowsCommit(
        MainChartListPreparedRowsApply prepared,
        long columnSettingMs,
        long commitSetViewMs,
        IList previousRowsPendingDisposal,
        long generation,
        bool operationContextChanged)
    {
        Prepared = prepared;
        ColumnSettingMs = columnSettingMs;
        CommitSetViewMs = commitSetViewMs;
        PreviousRowsPendingDisposal = previousRowsPendingDisposal;
        Generation = generation;
        OperationContextChanged = operationContextChanged;
    }

    internal MainChartListPreparedRowsApply Prepared { get; }

    internal long ColumnSettingMs { get; }

    internal long CommitSetViewMs { get; }

    internal long Generation { get; }

    internal bool OperationContextChanged { get; }

    internal IList PreviousRowsPendingDisposal { get; set; }

    internal bool Published { get; set; }
}

internal sealed class MainChartListRowsTransition
{
    private readonly MainChartListViewModel owner;
    private readonly MainChartListPreparedRowsApply prepared;
    private MainChartListRowsCommit commit;
    private bool canceled;
    private bool completed;

    internal MainChartListRowsTransition(
        MainChartListViewModel owner,
        MainChartListPreparedRowsApply prepared)
    {
        this.owner = owner ?? throw new ArgumentNullException(nameof(owner));
        this.prepared = prepared ?? throw new ArgumentNullException(nameof(prepared));
    }

    internal bool OwnershipTransferred => commit != null;

    internal void CommitOwnership()
    {
        ThrowIfFinished();
        if (commit != null)
        {
            throw new InvalidOperationException("The main chart-list rows transition already transferred ownership.");
        }
        commit = owner.CommitPreparedRowsWithoutDisposal(prepared);
    }

    internal void Cancel()
    {
        ThrowIfFinished();
        if (commit != null)
        {
            throw new InvalidOperationException("A committed main chart-list rows transition cannot be canceled.");
        }
        owner.CancelPreparedRowsApply(prepared);
        canceled = true;
    }

    internal MainChartListRowsApplyResult Complete()
    {
        ThrowIfFinished();
        if (commit == null)
        {
            throw new InvalidOperationException("The main chart-list rows transition must transfer ownership before completion.");
        }

        completed = true;
        MainChartListRowsApplyResult result = default;
        var exceptions = new List<Exception>();
        TryComplete(() => result = owner.PublishRowsCommit(commit), exceptions);
        TryComplete(() => owner.DisposeCommittedRows(commit), exceptions);
        if (exceptions.Count > 0)
        {
            throw new AggregateException("The main chart-list rows transition committed ownership but completion failed.", exceptions);
        }
        return result;
    }

    private void ThrowIfFinished()
    {
        if (canceled)
        {
            throw new InvalidOperationException("The main chart-list rows transition was canceled.");
        }
        if (completed)
        {
            throw new InvalidOperationException("The main chart-list rows transition was completed.");
        }
    }

    private static void TryComplete(Action action, ICollection<Exception> exceptions)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            exceptions.Add(ex);
        }
    }
}

internal readonly struct MainChartListRowsApplyResult
{
    internal MainChartListRowsApplyResult(
        long prepareSwapMs,
        long columnSettingMs,
        long setViewMs,
        long columnStageMs,
        bool columnSettingReuse,
        long generation = 0)
    {
        PrepareSwapMs = prepareSwapMs;
        ColumnSettingMs = columnSettingMs;
        SetViewMs = setViewMs;
        ColumnStageMs = columnStageMs;
        ColumnSettingReuse = columnSettingReuse;
        Generation = generation;
    }

    /// <summary>この結果を作った実行の行採用世代です。後発の現在世代を取り直しません。</summary>
    internal long Generation { get; }

    internal long PrepareSwapMs { get; }

    internal long ColumnSettingMs { get; }

    internal long SetViewMs { get; }

    internal long ColumnStageMs { get; }

    internal bool ColumnSettingReuse { get; }
}

internal readonly struct MainChartListCompletion
{
    internal MainChartListCompletion(long requestId, long endTimestamp, int threadId, MainViewUpdateMode mode, long elapsedMs)
    {
        RequestId = requestId;
        EndTimestamp = endTimestamp;
        ThreadId = threadId;
        Mode = mode;
        ElapsedMs = elapsedMs;
    }

    internal long RequestId { get; }

    internal long EndTimestamp { get; }

    internal int ThreadId { get; }

    internal MainViewUpdateMode Mode { get; }

    internal long ElapsedMs { get; }
}

internal readonly struct MainChartListPresentationApplyResult
{
    private MainChartListPresentationApplyResult(bool wasApplied, MainChartListRowsApplyResult rowsApply)
    {
        WasApplied = wasApplied;
        RowsApply = rowsApply;
    }

    internal bool WasApplied { get; }

    internal MainChartListRowsApplyResult RowsApply { get; }

    internal static MainChartListPresentationApplyResult Stale() => new(false, default);

    internal static MainChartListPresentationApplyResult Applied(MainChartListRowsApplyResult rowsApply) => new(true, rowsApply);
}

internal sealed class MainChartListPresentationPublishException : Exception
{
    internal MainChartListRowsApplyResult RowsApply { get; }

    internal MainChartListPresentationPublishException()
    {
    }

    internal MainChartListPresentationPublishException(string message)
        : base(message)
    {
    }

    internal MainChartListPresentationPublishException(Exception innerException)
        : base("Main chart-list presentation was committed but publishing failed.", innerException)
    {
    }

    internal MainChartListPresentationPublishException(
        Exception innerException,
        MainChartListRowsApplyResult rowsApply)
        : this(innerException)
    {
        RowsApply = rowsApply;
    }

    internal MainChartListPresentationPublishException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    [System.Obsolete(DiagnosticId = "SYSLIB0051")]
    private MainChartListPresentationPublishException(SerializationInfo info, StreamingContext context)
        : base(info, context)
    {
    }
}
