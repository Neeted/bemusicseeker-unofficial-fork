using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Properties;
using Livet;
using Livet.Commands;

namespace BeMusicSeeker.ViewModels;

/// <summary>
/// Identifies which playlist surface a lamp viewer navigation intent targets.
/// </summary>
internal enum PlaylistLampViewerNavigationScope
{
    /// <summary>Navigate to one normal playlist folder.</summary>
    Folder,

    /// <summary>Navigate to the playlist table root across its normal folders.</summary>
    Overall
}

/// <summary>
/// Carries a lamp viewer category intent while preserving whether it targets one folder
/// or the complete normal-folder playlist table.
/// </summary>
internal sealed class PlaylistLampViewerNavigationRequest
{
    private PlaylistLampViewerNavigationRequest(
        string playlistId,
        PlaylistLampViewerNavigationScope scope,
        string folderName,
        PlaylistLampSegmentKind kind,
        PlaylistLampClearCategory? clearCategory,
        PlaylistLampRankCategory? rankCategory)
    {
        PlaylistId = playlistId ?? string.Empty;
        Scope = scope;
        FolderName = folderName;
        Kind = kind;
        ClearCategory = clearCategory;
        RankCategory = rankCategory;
    }

    /// <summary>Stable playlist identity used to re-resolve the active table.</summary>
    internal string PlaylistId { get; }

    /// <summary>Whether the request targets a folder or the complete table root.</summary>
    internal PlaylistLampViewerNavigationScope Scope { get; }

    /// <summary>
    /// Normal folder identity for a folder request. Overall requests intentionally leave
    /// this value unused; <see cref="Scope"/> is the route discriminator.
    /// </summary>
    internal string FolderName { get; }

    /// <summary>Semantic graph kind.</summary>
    internal PlaylistLampSegmentKind Kind { get; }

    /// <summary>Clear category when <see cref="Kind"/> is clear.</summary>
    internal PlaylistLampClearCategory? ClearCategory { get; }

    /// <summary>DJ-level category when <see cref="Kind"/> is rank.</summary>
    internal PlaylistLampRankCategory? RankCategory { get; }

    /// <summary>Creates a folder-scoped viewer request from the core segment intent.</summary>
    /// <param name="request">Core segment intent carrying a normal folder.</param>
    /// <returns>The folder-scoped presentation intent.</returns>
    internal static PlaylistLampViewerNavigationRequest ForFolder(
        PlaylistLampSegmentInvocationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new PlaylistLampViewerNavigationRequest(
            request.PlaylistId,
            PlaylistLampViewerNavigationScope.Folder,
            request.FolderName,
            request.Kind,
            request.ClearCategory,
            request.RankCategory);
    }

    /// <summary>Creates an overall table-scoped viewer request.</summary>
    /// <param name="playlistId">Stable playlist identity.</param>
    /// <param name="kind">Semantic graph kind.</param>
    /// <param name="clearCategory">Clear category for a clear request.</param>
    /// <param name="rankCategory">DJ-level category for a rank request.</param>
    /// <returns>The overall presentation intent.</returns>
    internal static PlaylistLampViewerNavigationRequest ForOverall(
        string playlistId,
        PlaylistLampSegmentKind kind,
        PlaylistLampClearCategory? clearCategory,
        PlaylistLampRankCategory? rankCategory)
    {
        if (string.IsNullOrWhiteSpace(playlistId))
        {
            throw new ArgumentException("playlistId is required.", nameof(playlistId));
        }
        if (kind == PlaylistLampSegmentKind.Clear
            ? !clearCategory.HasValue || rankCategory.HasValue
            : !rankCategory.HasValue || clearCategory.HasValue)
        {
            throw new ArgumentException("The category must match the graph kind.", nameof(kind));
        }
        return new PlaylistLampViewerNavigationRequest(
            playlistId,
            PlaylistLampViewerNavigationScope.Overall,
            folderName: null,
            kind,
            clearCategory,
            rankCategory);
    }
}

/// <summary>
/// Owns the dispatcher-bound projection of one playlist lamp aggregation session.
/// </summary>
internal sealed class PlaylistLampViewerViewModel : ViewModel, IDisposable
{
    private readonly Dispatcher dispatcher;

    private readonly PlaylistLampViewerSession session;

    private readonly Action<PlaylistLampViewerNavigationRequest> navigationRequestSink;

    private readonly ObservableCollection<PlaylistLampViewerSegmentViewModel> clearSegments = [];

    private readonly ObservableCollection<PlaylistLampViewerSegmentViewModel> rankSegments = [];

    private readonly ObservableCollection<PlaylistLampViewerFolderRowViewModel> folderRows = [];

    private readonly ObservableCollection<IReadOnlyList<PlaylistLampViewerStatistic>> statisticGroups = [];

    private readonly ObservableCollection<PlaylistLampViewerStatistic> supplementaryStatistics = [];

    private readonly TaskCompletionSource<PlaylistLampAggregationResult> firstPresentable =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private PlaylistLampViewerSegmentViewModel selectedSegment;

    private PlaylistLampAggregationResult result;

    private DateTime? selectedAsOfDate;

    private ViewModelCommand latestCommand;

    private int disposed;

    private bool isCountMode;

    private int maximumFolderCount;

    /// <summary>Creates a dispatcher-bound viewer projection over one session.</summary>
    /// <param name="playlistId">Stable playlist identity.</param>
    /// <param name="playlistName">Current playlist display name.</param>
    /// <param name="session">The immutable aggregation session.</param>
    /// <param name="dispatcher">Dispatcher that owns the viewer window.</param>
    /// <param name="navigationRequestSink">Sink for accepted folder or overall category intents.</param>
    internal PlaylistLampViewerViewModel(
        string playlistId,
        string playlistName,
        PlaylistLampViewerSession session,
        Dispatcher dispatcher,
        Action<PlaylistLampViewerNavigationRequest> navigationRequestSink)
    {
        if (string.IsNullOrWhiteSpace(playlistId))
        {
            throw new ArgumentException("playlistId is required.", nameof(playlistId));
        }
        PlaylistId = playlistId;
        PlaylistName = playlistName ?? string.Empty;
        this.session = session ?? throw new ArgumentNullException(nameof(session));
        this.dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        this.navigationRequestSink = navigationRequestSink;
        result = session.Current;
        selectedAsOfDate = result?.Query?.SelectedLocalDate;
        session.ResultChanged += SessionResultChanged;
        ResourceService.Current.PropertyChanged += ResourceServicePropertyChanged;
        ApplyResult(session.Generation, result);
    }

    /// <summary>Stable playlist identity.</summary>
    public string PlaylistId { get; }

    /// <summary>Current playlist display name.</summary>
    public string PlaylistName { get; }

    /// <summary>
    /// 現在表示している score の local as-of date。null は Latest/current です。
    /// DatePicker のカレンダー選択だけがこの値を変更します。
    /// </summary>
    public DateTime? SelectedAsOfDate
    {
        get => selectedAsOfDate;
        set
        {
            DateTime? normalized = value.HasValue
                ? DateTime.SpecifyKind(value.Value.Date, DateTimeKind.Unspecified)
                : null;
            if (Nullable.Equals(selectedAsOfDate, normalized))
            {
                return;
            }
            selectedAsOfDate = normalized;
            RaisePropertyChanged(nameof(SelectedAsOfDate));
            _ = session.UpdateSelectedAsOfDateAsync(normalized);
        }
    }

    /// <summary>窓内だけで保持する曲数表示。初期値は割合で、集計や選択には影響しません。</summary>
    public bool IsCountMode
    {
        get => isCountMode;
        set
        {
            if (isCountMode == value || !IsGraphVisible)
            {
                return;
            }
            isCountMode = value;
            RaisePropertyChanged(nameof(IsCountMode));
            RaisePropertyChanged(nameof(IsPercentageMode));
            RaisePropertyChanged(nameof(FolderBarScale));
        }
    }

    /// <summary>割合表示の排他的な選択状態。</summary>
    public bool IsPercentageMode
    {
        get => !isCountMode;
        set
        {
            if (value)
            {
                IsCountMode = false;
            }
        }
    }

    /// <summary>曲数表示で使う最大フォルダの所属件数です。割合表示では各行の件数を使います。</summary>
    public double FolderBarScale => isCountMode ? maximumFolderCount : 0d;

    /// <summary>全体バーの分母となる所属件数です。</summary>
    public double OverallBarScale => result?.Statistics?.TotalCount ?? 0;

    /// <summary>Latest/current score snapshotへ戻す command。</summary>
    public ViewModelCommand LatestCommand => latestCommand ??= new ViewModelCommand(
        () => SelectedAsOfDate = null);

    /// <summary>historical DatePicker の最古選択可能日。</summary>
    public DateTime? AsOfDateStart => result?.HistoricalDateRange?.EarliestLocalDate;

    /// <summary>historical DatePicker の最新選択可能日。</summary>
    public DateTime? AsOfDateEnd => result?.HistoricalDateRange?.LatestLocalDate;

    /// <summary>history row があり DatePicker を選択できるかどうか。</summary>
    public bool IsAsOfDateSelectionEnabled => result?.HistoricalDateRange?.HasHistoricalDates == true;

    /// <summary>Localized native-window title.</summary>
    public string WindowTitle => string.Format(
        CultureInfo.CurrentCulture,
        Resources.PlaylistLampViewer_title_format,
        PlaylistName);

    /// <summary>Current aggregation state. The state is consumed by owner lifecycle, not shown as routine status text.</summary>
    public PlaylistLampViewerState State => result?.State ?? PlaylistLampViewerState.Loading;

    /// <summary>補助行へ表示する情報源と利用可否の文字列です。</summary>
    public string ScoreSourceText
    {
        get
        {
            if (IsFailure) { return Unavailable; }
            PlaylistLampScoreSnapshot snapshot = result?.ScoreSnapshot;
            string source = snapshot?.LampSource switch
            {
                PlaylistLampScoreSource.Lr2 => Resources.PlaylistLampViewer_source_lr2,
                PlaylistLampScoreSource.Beatoraja => Resources.PlaylistLampViewer_source_beatoraja,
                PlaylistLampScoreSource.Bmz => Resources.PlayerNameBmz,
                _ => Resources.PlaylistLampViewer_source_none
            };
            if (snapshot?.Health == PlaylistLampScoreHealth.Failed)
            {
                return string.Format(
                    CultureInfo.CurrentCulture,
                    Resources.PlaylistLampViewer_source_status_format,
                    source,
                    Resources.PlaylistLampViewer_source_failed);
            }
            return source;
        }
    }

    /// <summary>スコアに依存するグラフと統計値を利用できるかを示します。</summary>
    public bool IsScoreDataAvailable => result?.ScoreDataAvailable == true;

    /// <summary>Whether the current ready result is score-degraded.</summary>
    public bool IsDegraded => State == PlaylistLampViewerState.Ready && !IsScoreDataAvailable;

    /// <summary>Whether an aggregation failure is being displayed.</summary>
    public bool IsFailure => State == PlaylistLampViewerState.Failed;

    /// <summary>Whether the source playlist has been deleted.</summary>
    public bool IsDeleted => State == PlaylistLampViewerState.Deleted;

    /// <summary>Whether the result contains no active chart entries.</summary>
    public bool IsEmpty => State == PlaylistLampViewerState.Empty;

    /// <summary>Whether graph controls can be displayed.</summary>
    public bool IsGraphVisible => (State is PlaylistLampViewerState.Ready or PlaylistLampViewerState.Empty)
        && IsScoreDataAvailable;

    /// <summary>Whether folder rows are available to display.</summary>
    public bool HasFolderRows => folderRows.Count > 0;

    /// <summary>Current global clear-lamp segments in semantic order.</summary>
    public ObservableCollection<PlaylistLampViewerSegmentViewModel> ClearSegments => clearSegments;

    /// <summary>Current global DJ-level segments in semantic order.</summary>
    public ObservableCollection<PlaylistLampViewerSegmentViewModel> RankSegments => rankSegments;

    /// <summary>Current global clear segments with positive display width.</summary>
    public IEnumerable<PlaylistLampViewerSegmentViewModel> PositiveClearSegments
        => clearSegments.Where(segment => segment.HasPositiveWidth);

    /// <summary>Current global DJ-level segments with positive display width.</summary>
    public IEnumerable<PlaylistLampViewerSegmentViewModel> PositiveRankSegments
        => rankSegments.Where(segment => segment.HasPositiveWidth);

    /// <summary>Current normal-folder rows in source order.</summary>
    public ObservableCollection<PlaylistLampViewerFolderRowViewModel> FolderRows => folderRows;

    /// <summary>所持、プレイ、スコアの順に並ぶ統計群です。スコア利用不可時は所持群だけを残します。</summary>
    public ObservableCollection<IReadOnlyList<PlaylistLampViewerStatistic>> StatisticGroups => statisticGroups;

    /// <summary>情報源とローカル壁時計のプレイリスト最終更新を表示する補助項目です。</summary>
    public ObservableCollection<PlaylistLampViewerStatistic> SupplementaryStatistics => supplementaryStatistics;

    /// <summary>Currently selected folder segment in this window.</summary>
    public PlaylistLampViewerSegmentViewModel SelectedSegment => selectedSegment;

    /// <summary>Latest immutable result accepted by this projection.</summary>
    internal PlaylistLampAggregationResult CurrentResult => result;

    /// <summary>
    /// 対象表の削除が現在世代で受理されたとき、ビューアDispatcherで通知します。
    /// 所有者は対象窓だけを閉じ、他の窓を維持します。
    /// </summary>
    internal event EventHandler<PlaylistLampAggregationResultChangedEventArgs> TerminalResultChanged;

    /// <summary>Starts the underlying session's first snapshot build.</summary>
    /// <returns>The session completion task.</returns>
    internal Task StartAsync(CancellationToken cancellationToken = default) => session.StartAsync(cancellationToken);

    /// <summary>
    /// Starts the session and waits until the first non-loading result is presented.
    /// </summary>
    /// <param name="cancellationToken">Cancellation used by owner shutdown.</param>
    /// <returns>The first ready, empty, degraded, deleted, or failed result.</returns>
    internal async Task<PlaylistLampAggregationResult> StartAndWaitForPresentableAsync(
        CancellationToken cancellationToken = default)
    {
        Task startTask = session.StartAsync(cancellationToken);
        try
        {
            PlaylistLampAggregationResult presentable = await firstPresentable.Task
                .WaitAsync(cancellationToken)
                .ConfigureAwait(true);
            await startTask.ConfigureAwait(true);
            return presentable;
        }
        catch
        {
            await startTask.ConfigureAwait(true);
            throw;
        }
    }

    /// <summary>Dispatches a segment invocation onto the owner workflow.</summary>
    /// <param name="segment">The clicked segment projection.</param>
    internal void InvokeSegment(PlaylistLampViewerSegmentViewModel segment)
    {
        if (segment == null || !segment.IsInvokable || State != PlaylistLampViewerState.Ready || !IsScoreDataAvailable)
        {
            return;
        }

        foreach (PlaylistLampViewerSegmentViewModel candidate in EnumerateSegments())
        {
            candidate.IsSelected = ReferenceEquals(candidate, segment);
        }
        selectedSegment = segment;
        RaisePropertyChanged(nameof(SelectedSegment));
        PlaylistLampViewerNavigationRequest request = segment.CreateInvocationRequest();
        if (request != null)
        {
            navigationRequestSink?.Invoke(request);
        }
    }

    /// <summary>表示の購読を一度解除し、sessionの新受付を停止します。実終端はDisposeAsyncで待ちます。</summary>
    public new void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }
        session.ResultChanged -= SessionResultChanged;
        ResourceService.Current.PropertyChanged -= ResourceServicePropertyChanged;
        firstPresentable.TrySetCanceled();
        TerminalResultChanged = null;
        session.Dispose();
    }

    /// <summary>
    /// 表示と受付を停止し、sessionが所有する全refresh・取消後片付けの実終端を待ちます。
    /// このprojectionは別の仕事台帳を持ちません。
    /// </summary>
    /// <returns>sessionの必須回収結果。</returns>
    internal ValueTask DisposeAsync()
    {
        Dispose();
        return session.DisposeAsync();
    }

    /// <summary>正本集合から対象表が消えたことを既存セッションへ通知します。</summary>
    internal void SessionDeleted() => session.NotifyDeleted();

    private void SessionResultChanged(object sender, PlaylistLampAggregationResultChangedEventArgs e)
    {
        if (e?.Result == null || Volatile.Read(ref disposed) != 0)
        {
            return;
        }
        void apply() => ApplyResult(e.Generation, e.Result);
        if (dispatcher.CheckAccess())
        {
            apply();
            return;
        }
        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            return;
        }
        try
        {
            dispatcher.BeginInvoke(DispatcherPriority.DataBind, apply);
        }
        catch (InvalidOperationException)
        {
            // Dispatcher shutdown races are terminal for a modeless child window.
        }
    }

    private void ApplyResult(long generation, PlaylistLampAggregationResult next)
    {
        if (next == null || Volatile.Read(ref disposed) != 0 || session.IsDisposed
            || generation != session.Generation || !ReferenceEquals(next, session.Current))
        {
            return;
        }
        if (!dispatcher.CheckAccess())
        {
            SessionResultChanged(this, new PlaylistLampAggregationResultChangedEventArgs(generation, next));
            return;
        }
        result = next;
        DateTime? nextSelectedAsOfDate = next.Query?.SelectedLocalDate;
        if (!Nullable.Equals(selectedAsOfDate, nextSelectedAsOfDate))
        {
            selectedAsOfDate = nextSelectedAsOfDate;
        }
        selectedSegment = null;
        clearSegments.Clear();
        rankSegments.Clear();
        folderRows.Clear();

        if (next.State is PlaylistLampViewerState.Ready or PlaylistLampViewerState.Empty
            && next.ScoreDataAvailable)
        {
            foreach (PlaylistLampSegment segment in FilterClearSegments(next))
            {
                clearSegments.Add(new PlaylistLampViewerSegmentViewModel(segment, PlaylistId, this));
            }
            foreach (PlaylistLampSegment segment in next.RankSegments ?? [])
            {
                rankSegments.Add(new PlaylistLampViewerSegmentViewModel(segment, PlaylistId, this));
            }
            foreach (PlaylistLampFolderRow row in next.FolderRows ?? [])
            {
                folderRows.Add(new PlaylistLampViewerFolderRowViewModel(row, PlaylistId, this));
            }
        }

        maximumFolderCount = folderRows.Select(row => row.Count).DefaultIfEmpty(0).Max();
        RefreshStatistics();
        if (next.State is not PlaylistLampViewerState.Loading)
        {
            firstPresentable.TrySetResult(next);
        }
        RaisePropertyChanged(string.Empty);
        if (next.State == PlaylistLampViewerState.Deleted)
        {
            TerminalResultChanged?.Invoke(
                this,
                new PlaylistLampAggregationResultChangedEventArgs(generation, next));
        }
    }

    private IEnumerable<PlaylistLampSegment> FilterClearSegments(PlaylistLampAggregationResult next)
    {
        return (next.ClearSegments ?? [])
            .Where(segment => next.ScoreSnapshot?.LampSource != PlaylistLampScoreSource.Lr2
                || (segment.ClearCategory is not PlaylistLampClearCategory.MAX
                    and not PlaylistLampClearCategory.EXHARD));
    }

    private void ResourceServicePropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ResourceService.Resources) || Volatile.Read(ref disposed) != 0)
        {
            return;
        }
        // 言語変更は表示だけを更新し、結果適用やグラフの再構築を起こしません。
        RefreshStatistics();
        foreach (PlaylistLampViewerSegmentViewModel segment in EnumerateSegments())
        {
            segment.RefreshLanguage();
        }
        RaisePropertyChanged(nameof(WindowTitle));
        RaisePropertyChanged(nameof(ScoreSourceText));
    }

    private void RefreshStatistics()
    {
        statisticGroups.Clear();
        supplementaryStatistics.Clear();
        PlaylistLampStatistics statistics = State == PlaylistLampViewerState.Failed ? null : result?.Statistics;
        statisticGroups.Add(new PlaylistLampViewerStatistic[]
        {
            new(Resources.PlaylistLampViewer_total, FormatCount(statistics?.TotalCount)),
            new(Resources.PlaylistLampViewer_owned, FormatCount(statistics?.OwnedCount)),
            new(Resources.PlaylistLampViewer_missing, FormatCount(statistics?.MissingCount)),
            new(Resources.PlaylistLampViewer_ownership_rate, FormatPercentage(statistics?.OwnershipPercentage))
        });
        if (IsScoreDataAvailable && (State is PlaylistLampViewerState.Ready or PlaylistLampViewerState.Empty))
        {
            statisticGroups.Add(new PlaylistLampViewerStatistic[]
            {
                new(Resources.PlaylistLampViewer_played, FormatCount(statistics?.PlayedCount)),
                new(Resources.PlaylistLampViewer_no_play, FormatCount(statistics?.UnplayedCount)),
                new(Resources.PlaylistLampViewer_play_rate, FormatPercentage(statistics?.PlayPercentage))
            });
            statisticGroups.Add(new PlaylistLampViewerStatistic[]
            {
                new(Resources.PlaylistLampViewer_average_ex_rate, FormatPercentage(statistics?.AverageExRatePercentage)),
                new(Resources.PlaylistLampViewer_clear_rate, FormatPercentage(statistics?.ClearPercentage))
            });
        }
        supplementaryStatistics.Add(new(Resources.PlaylistLampViewer_score_source, ScoreSourceText));
        // プレイリストの最終更新は playlist.last_update だけを表示し、スコアの情報源の更新時刻で代替しません。
        supplementaryStatistics.Add(new(Resources.PlaylistLampViewer_playlist_last_update, FormatTimestamp(statistics?.PlaylistLastUpdated)));
    }

    private static string FormatCount(int? value)
    {
        return value.HasValue
            ? value.Value.ToString("0", CultureInfo.InvariantCulture)
            : Unavailable;
    }

    private static string FormatPercentage(double? value)
    {
        return value.HasValue
            ? PlaylistLampViewerPercentageFormatter.Format(value.Value)
            : Unavailable;
    }

    private static string FormatTimestamp(DateTime? value)
    {
        return value.HasValue
            ? value.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : Unavailable;
    }

    private static string Unavailable => Resources.PlaylistLampViewer_unavailable;

    private IEnumerable<PlaylistLampViewerSegmentViewModel> EnumerateSegments()
    {
        foreach (PlaylistLampViewerSegmentViewModel segment in clearSegments)
        {
            yield return segment;
        }
        foreach (PlaylistLampViewerSegmentViewModel segment in rankSegments)
        {
            yield return segment;
        }
        foreach (PlaylistLampViewerFolderRowViewModel row in folderRows)
        {
            foreach (PlaylistLampViewerSegmentViewModel segment in row.ClearSegments)
            {
                yield return segment;
            }
            foreach (PlaylistLampViewerSegmentViewModel segment in row.RankSegments)
            {
                yield return segment;
            }
        }
    }
}

/// <summary>Dispatcher-bound presentation projection for one graph segment.</summary>
internal sealed class PlaylistLampViewerSegmentViewModel : ViewModel
{
    private readonly PlaylistLampSegment segment;

    private readonly string playlistId;

    private readonly PlaylistLampViewerViewModel owner;

    private bool isSelected;

    /// <summary>Creates a segment projection.</summary>
    /// <param name="segment">Immutable aggregation segment.</param>
    /// <param name="playlistId">Stable playlist identity.</param>
    /// <param name="owner">Owning viewer projection.</param>
    internal PlaylistLampViewerSegmentViewModel(
        PlaylistLampSegment segment,
        string playlistId,
        PlaylistLampViewerViewModel owner)
    {
        this.segment = segment ?? throw new ArgumentNullException(nameof(segment));
        this.playlistId = playlistId ?? string.Empty;
        this.owner = owner ?? throw new ArgumentNullException(nameof(owner));
        CategoryKey = segment.ClearCategory?.ToString() ?? segment.RankCategory?.ToString() ?? string.Empty;
        PaletteKey = segment.ClearCategory is not null
            ? "Clear." + CategoryKey
            : "Rank." + CategoryKey;
    }

    /// <summary>Semantic segment kind.</summary>
    public PlaylistLampSegmentKind Kind => segment.Kind;

    /// <summary>同じ集計カテゴリを現在の表示言語で表すラベルです。</summary>
    public string Label => PlaylistLampViewerLabels.GetLabel(segment);

    /// <summary>Non-localized category identity for styling.</summary>
    public string CategoryKey { get; }

    /// <summary>Category identity scoped to the clear or rank graph palette.</summary>
    public string PaletteKey { get; }

    /// <summary>Chart count in this segment.</summary>
    public int Count => segment.Count;

    /// <summary>Folder denominator for this segment.</summary>
    public int Denominator => segment.Denominator;

    /// <summary>Percentage in the folder/global denominator.</summary>
    public double? Percentage => segment.Percentage;

    /// <summary>Positive segment width in percentage points.</summary>
    public double WidthPercentage => segment.PositiveWidthPercentage ?? 0d;

    /// <summary>Whether this segment has positive display width.</summary>
    public bool HasPositiveWidth => segment.PositiveWidthPercentage.HasValue;

    /// <summary>Whether this segment can publish a typed navigation request.</summary>
    public bool IsInvokable => segment.IsInvokable
        || (segment.FolderName == null
            && segment.Count > 0
            && segment.ScoreDataAvailable);

    /// <summary>Whether this segment should be materialized as a positive bar control.</summary>
    public Visibility BarVisibility => HasPositiveWidth ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>小さい正値を保ち、小数点を固定した翻訳済みの割合表示です。</summary>
    public string PercentageText => Percentage.HasValue
        ? PlaylistLampViewerPercentageFormatter.Format(Percentage.Value)
        : Resources.PlaylistLampViewer_unavailable;

    /// <summary>件数と割合を固定書式で埋め込む翻訳済みのツールチップ・読み上げ文です。</summary>
    public string DetailText => Percentage.HasValue
        ? string.Format(
            CultureInfo.InvariantCulture,
            Resources.PlaylistLampViewer_segment_detail_adaptive_format,
            Label,
            Count,
            PercentageText)
        : string.Format(
            CultureInfo.InvariantCulture,
            Resources.PlaylistLampViewer_segment_unavailable_detail_format,
            Label,
            Count,
            Resources.PlaylistLampViewer_unavailable);

    /// <summary>Localized automation name.</summary>
    public string AutomationName => DetailText;

    /// <summary>Localized selected-state automation status.</summary>
    public string SelectionStatus => IsSelected
        ? Resources.PlaylistLampViewer_selected
        : Resources.PlaylistLampViewer_not_selected;

    /// <summary>所有者の言語変更を同じ区間の表示へ通知し、集計値と選択を維持します。</summary>
    internal void RefreshLanguage()
    {
        RaisePropertyChanged(nameof(Label));
        RaisePropertyChanged(nameof(PercentageText));
        RaisePropertyChanged(nameof(DetailText));
        RaisePropertyChanged(nameof(AutomationName));
        RaisePropertyChanged(nameof(SelectionStatus));
    }

    /// <summary>Whether this segment is selected in the current viewer window.</summary>
    public bool IsSelected
    {
        get => isSelected;
        internal set
        {
            if (isSelected == value)
            {
                return;
            }
            isSelected = value;
            RaisePropertyChanged(nameof(IsSelected));
            RaisePropertyChanged(nameof(SelectionStatus));
        }
    }

    /// <summary>Creates the typed intent represented by this folder segment.</summary>
    /// <returns>The typed intent, or <see langword="null"/> for non-invokable segments.</returns>
    internal PlaylistLampViewerNavigationRequest CreateInvocationRequest()
    {
        if (segment.FolderName == null)
        {
            return IsInvokable
                ? PlaylistLampViewerNavigationRequest.ForOverall(
                    playlistId,
                    segment.Kind,
                    segment.ClearCategory,
                    segment.RankCategory)
                : null;
        }
        PlaylistLampSegmentInvocationRequest request = segment.CreateInvocationRequest(playlistId);
        return request == null
            ? null
            : PlaylistLampViewerNavigationRequest.ForFolder(request);
    }

    /// <summary>Invokes this segment through its owning viewer.</summary>
    internal void Invoke() => owner.InvokeSegment(this);
}

/// <summary>
/// 小数点と小数2桁の精度を固定し、小さい正の割合は翻訳済みの下限表現で表示します。
/// 元の割合を丸めて保存せず、通常値と同じ数値書式を使います。
/// </summary>
internal static class PlaylistLampViewerPercentageFormatter
{
    private const double MinimumTwoDecimalPositivePercentage = 0.005d;

    /// <summary>小数点と精度を固定し、小さい正値をゼロに見せずに翻訳済みの割合を整形します。</summary>
    /// <param name="percentage">百分率の数値。</param>
    /// <returns>固定小数点の割合、最小表示値未満の文言、または利用不可表示。</returns>
    internal static string Format(double percentage)
    {
        if (!double.IsFinite(percentage) || percentage < 0d)
        {
            return Resources.PlaylistLampViewer_unavailable;
        }

        if (percentage > 0d && percentage < MinimumTwoDecimalPositivePercentage)
        {
            string minimumPositive = string.Format(
                CultureInfo.InvariantCulture,
                Resources.PlaylistLampViewer_percentage_format,
                MinimumTwoDecimalPositivePercentage * 2d);
            return string.Format(
                CultureInfo.InvariantCulture,
                Resources.PlaylistLampViewer_percentage_less_than_format,
                minimumPositive);
        }

        return string.Format(
            CultureInfo.InvariantCulture,
            Resources.PlaylistLampViewer_percentage_format,
            percentage);
    }
}

/// <summary>Dispatcher-bound presentation projection for one normal folder row.</summary>
internal sealed class PlaylistLampViewerFolderRowViewModel : ViewModel
{
    /// <summary>Creates a folder-row projection.</summary>
    /// <param name="row">Immutable aggregation row.</param>
    /// <param name="playlistId">Stable playlist identity.</param>
    /// <param name="owner">Owning viewer projection.</param>
    internal PlaylistLampViewerFolderRowViewModel(
        PlaylistLampFolderRow row,
        string playlistId,
        PlaylistLampViewerViewModel owner)
    {
        ArgumentNullException.ThrowIfNull(row);
        FolderName = row.FolderName;
        Count = row.Count;
        OwnedCount = row.OwnedCount;
        MissingCount = row.MissingCount;
        ClearSegments = new ObservableCollection<PlaylistLampViewerSegmentViewModel>(
            (row.ClearSegments ?? [])
                .Where(segment => segment != null)
                .Where(segment => segment.ClearCategory is not PlaylistLampClearCategory.MAX
                    and not PlaylistLampClearCategory.EXHARD
                    || owner.CurrentResult?.ScoreSnapshot?.LampSource != PlaylistLampScoreSource.Lr2)
                .Select(segment => new PlaylistLampViewerSegmentViewModel(segment, playlistId, owner)));
        RankSegments = new ObservableCollection<PlaylistLampViewerSegmentViewModel>(
            (row.RankSegments ?? [])
                .Where(segment => segment != null)
                .Select(segment => new PlaylistLampViewerSegmentViewModel(segment, playlistId, owner)));
    }

    /// <summary>Normal folder display name.</summary>
    public string FolderName { get; }

    /// <summary>Folder chart count.</summary>
    public int Count { get; }

    /// <summary>Folder owned count.</summary>
    public int OwnedCount { get; }

    /// <summary>Folder missing count.</summary>
    public int MissingCount { get; }

    /// <summary>Clear segments in semantic order.</summary>
    public ObservableCollection<PlaylistLampViewerSegmentViewModel> ClearSegments { get; }

    /// <summary>DJ-level segments in semantic order.</summary>
    public ObservableCollection<PlaylistLampViewerSegmentViewModel> RankSegments { get; }

    /// <summary>Clear segments that occupy a positive-width bar.</summary>
    public IEnumerable<PlaylistLampViewerSegmentViewModel> PositiveClearSegments
        => ClearSegments.Where(segment => segment.HasPositiveWidth);

    /// <summary>DJ-level segments that occupy a positive-width bar.</summary>
    public IEnumerable<PlaylistLampViewerSegmentViewModel> PositiveRankSegments
        => RankSegments.Where(segment => segment.HasPositiveWidth);

    /// <summary>地域に依存せず桁区切りなしで表示するフォルダの譜面件数です。</summary>
    public string CountText => Count.ToString("0", CultureInfo.InvariantCulture);
}

/// <summary>統計と補助行で共用する、翻訳済みのラベルと書式済みの値です。</summary>
internal sealed class PlaylistLampViewerStatistic
{
    /// <summary>内容幅で表示する一つの項目を生成します。</summary>
    /// <param name="label">翻訳済みラベル。</param>
    /// <param name="value">数値・日時の固定書式で整形した値。</param>
    internal PlaylistLampViewerStatistic(string label, string value)
    {
        Label = label ?? string.Empty;
        Value = value ?? string.Empty;
    }

    /// <summary>翻訳済みラベルです。</summary>
    public string Label { get; }

    /// <summary>書式済みの値です。</summary>
    public string Value { get; }

    /// <summary>翻訳書式でラベルと値を連結した、補助行の表示と各項目の読み上げに使う全文です。</summary>
    public string DetailText => string.Format(
        CultureInfo.CurrentCulture,
        Resources.PlaylistLampViewer_statistic_detail_format,
        Label,
        Value);
}

/// <summary>Localized labels for semantic lamp categories.</summary>
internal static class PlaylistLampViewerLabels
{
    /// <summary>Gets a localized label for one immutable segment.</summary>
    /// <param name="segment">Immutable segment.</param>
    /// <returns>Localized category label.</returns>
    internal static string GetLabel(PlaylistLampSegment segment)
    {
        if (segment?.ClearCategory is { } clear)
        {
            return clear switch
            {
                PlaylistLampClearCategory.MAX => Resources.PlaylistLampViewer_clear_max,
                PlaylistLampClearCategory.PERFECT => Resources.PlaylistLampViewer_clear_perfect,
                PlaylistLampClearCategory.FC => Resources.PlaylistLampViewer_clear_fc,
                PlaylistLampClearCategory.EXHARD => Resources.PlaylistLampViewer_clear_exhard,
                PlaylistLampClearCategory.HARD => Resources.PlaylistLampViewer_clear_hard,
                PlaylistLampClearCategory.NORMAL => Resources.PlaylistLampViewer_clear_normal,
                PlaylistLampClearCategory.EASY => Resources.PlaylistLampViewer_clear_easy,
                PlaylistLampClearCategory.ASSIST => Resources.PlaylistLampViewer_clear_assist,
                PlaylistLampClearCategory.FAILED => Resources.PlaylistLampViewer_clear_failed,
                PlaylistLampClearCategory.NP => Resources.PlaylistLampViewer_clear_np,
                _ => string.Empty
            };
        }
        if (segment?.RankCategory is { } rank)
        {
            return rank switch
            {
                PlaylistLampRankCategory.AAA => Resources.PlaylistLampViewer_rank_aaa,
                PlaylistLampRankCategory.AA => Resources.PlaylistLampViewer_rank_aa,
                PlaylistLampRankCategory.A => Resources.PlaylistLampViewer_rank_a,
                PlaylistLampRankCategory.B => Resources.PlaylistLampViewer_rank_b,
                PlaylistLampRankCategory.C => Resources.PlaylistLampViewer_rank_c,
                PlaylistLampRankCategory.D => Resources.PlaylistLampViewer_rank_d,
                PlaylistLampRankCategory.E => Resources.PlaylistLampViewer_rank_e,
                PlaylistLampRankCategory.F => Resources.PlaylistLampViewer_rank_f,
                PlaylistLampRankCategory.NP => Resources.PlaylistLampViewer_rank_np,
                _ => string.Empty
            };
        }
        return string.Empty;
    }
}
