using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using Livet;
using Ribbit.Logging;

namespace BeMusicSeeker.ViewModels;

/// <summary>既存の処理通知から共通行を投影し、独立した処理を同時に表示します。</summary>
public sealed partial class OperationProgressHubViewModel : ViewModel
{
    private PlaylistUrlDownloadStatusSnapshot playlistUrlDownloadStatus = PlaylistUrlDownloadStatusSnapshot.Inactive;
    private PlaylistUrlDownloadStatusSnapshot latestPlaylistUrlDownloadStatus = PlaylistUrlDownloadStatusSnapshot.Inactive;
    private MaintenanceWorkflowProgress maintenanceProgress;
    private ChartMaintenanceKind maintenanceKind;
    private FolderAutoRenameProgressSnapshot renameProgress;
    private Lr2SongDbSyncRuntimeStatus latestLr2SongDbSyncStatus = Lr2SongDbSyncStatusMapper.CreateNone();
    private DuplicateMaintenanceProgressSnapshot duplicateMaintenanceProgress;
    private bool duplicateMaintenanceProgressSourceAttached;
    private StartupUpdateProgressSnapshot startupUpdateProgress = StartupUpdateProgressSnapshot.Inactive;
    private bool startupUpdateProgressSourceAttached;
    private ScoreViewerRegistrationWorkflowOwner scoreViewerRegistration;
    private ChartDeletionProgressOwner chartDeletion;
    private bool workflowProgressSourcesAttached;
    private bool playlistProgressSourcesAttached;
    private long startupBackgroundOperationToken;
    private long startupBackgroundOriginGeneration;
    private StartupAdditionalProgressSnapshot additionalProgress;
    private int rowsPresentationFailureActive;
    private readonly ConcurrentDictionary<string, (long Version, PlaylistSyncProgressSnapshot Snapshot)> playlistUiUpdates = new();
    private long playlistUiVersionSeed;
    private Action<Action> dispatchPlaylistProgressAction;
    private Func<bool> isShellClosing;
    private readonly Dictionary<string, StartupBackgroundTaskProgressSnapshot> backgroundStatuses = new();
    private readonly Dictionary<string, PlaylistSyncProgressSnapshot> playlistStatuses = new();
    private long backgroundGeneration;
    private bool isReapplyingLanguagePresentation;
    private readonly Dictionary<OperationProgressRequest, ChartInfoBackfillEntry> chartInfoBackfillEntries = new();
    private readonly ConcurrentDictionary<OperationProgressRequest, ChartInfoWorkflowProgressSnapshot> pendingChartInfoBackfillCounts = new();
    private Action<Action> dispatchChartInfoBackfillProgressAction;
    private int chartInfoBackfillFlushPosted;
    private long chartInfoBackfillEntrySequence;

    /// <summary>実行行を持たないまま保持する件数の上限です。通知順の入れ違いを吸収するだけの小さな有界値です。</summary>
    private const int MaxIdleChartInfoBackfillEntries = 16;

    /// <summary>親操作の段階数と完了条件の正本を取得します。</summary>
    public StartupProgressWorkflowOwner StartupProgress { get; }

    /// <summary>親進捗の正本と表示更新を接続します。</summary>
    internal OperationProgressHubViewModel(StartupProgressWorkflowOwner startupProgress, TimeProvider installProgressClock = null)
    {
        this.installProgressClock = installProgressClock ?? TimeProvider.System;
        StartupProgress = startupProgress ?? throw new ArgumentNullException(nameof(startupProgress));
        StartupProgress.PropertyChanged += StartupProgressPropertyChanged;
    }

    /// <summary>処理管理主体の進捗を、それぞれ独立した表示行へ接続します。</summary>
    internal void AttachWorkflowProgressSources(PackageInstallWorkflowOwner packageInstallWorkflow,
        ChartMaintenanceWorkflowOwner maintenanceRescanWorkflow, FolderAutoRenameWorkflowOwner folderAutoRenameWorkflow)
    {
        ArgumentNullException.ThrowIfNull(packageInstallWorkflow);
        ArgumentNullException.ThrowIfNull(maintenanceRescanWorkflow);
        ArgumentNullException.ThrowIfNull(folderAutoRenameWorkflow);
        if (workflowProgressSourcesAttached)
        {
            throw new InvalidOperationException("Workflow progress sources are already attached.");
        }

        workflowProgressSourcesAttached = true;
        packageInstallWorkflow.StatusChanged += UpdateDropInstallStatus;
        maintenanceRescanWorkflow.ProgressChanged += status =>
        {
            maintenanceProgress = status;
            // 処理する時点の実行中の種類ではなく、進捗を生んだ実行の種類で表示名を選びます。
            maintenanceKind = maintenanceRescanWorkflow.PublishedProgressKind;
            RaiseRowsChanged();
        };
        folderAutoRenameWorkflow.ProgressChanged += status => { renameProgress = status; RaiseRowsChanged(); };
    }

    /// <summary>
    /// 重複保守（フォルダ統合・同一フォルダ内の重複削除）の実行中の事実を、件数のない一行へ接続します。
    /// 通知は管理主体が操作の呼出し文脈（標準構成ではUIスレッド）で行うため、受信時に配送し直しません。
    /// </summary>
    internal void AttachDuplicateMaintenanceProgressSource(DuplicateMaintenanceWorkflowOwner duplicateMaintenanceWorkflow)
    {
        ArgumentNullException.ThrowIfNull(duplicateMaintenanceWorkflow);
        if (duplicateMaintenanceProgressSourceAttached)
        {
            throw new InvalidOperationException("Duplicate maintenance progress source is already attached.");
        }

        duplicateMaintenanceProgressSourceAttached = true;
        duplicateMaintenanceWorkflow.ProgressChanged += status => { duplicateMaintenanceProgress = status; RaiseRowsChanged(); };
    }

    /// <summary>
    /// 起動時の更新ZIPの取得を、取消操作つきの一行へ接続します。
    /// 管理主体がUIスレッドで変更不能な表示値を発行し、最新の値だけを保持して行を作るため、受信時に配送し直しません。
    /// </summary>
    internal void AttachStartupUpdateProgressSource(StartupUpdateWorkflowOwner startupUpdateWorkflow)
    {
        ArgumentNullException.ThrowIfNull(startupUpdateWorkflow);
        if (startupUpdateProgressSourceAttached)
        {
            throw new InvalidOperationException("Startup update progress source is already attached.");
        }

        startupUpdateProgressSourceAttached = true;
        startupUpdateWorkflow.ProgressChanged += snapshot =>
        {
            startupUpdateProgress = snapshot ?? StartupUpdateProgressSnapshot.Inactive;
            RaiseRowsChanged();
        };
    }

    /// <summary>
    /// 譜面ビューアの登録を一行に接続します。作業スレッドからの件数通知は一件のUI投入にまとめます。
    /// 描画時点の正本を読み、遅れて実行した投入で終了済みの表示値を復元しません。
    /// </summary>
    internal void AttachScoreViewerRegistrationProgressSource(ScoreViewerRegistrationWorkflowOwner workflow, IUiScheduler uiScheduler)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        ArgumentNullException.ThrowIfNull(uiScheduler);
        if (scoreViewerRegistration != null)
        {
            throw new InvalidOperationException("Chart viewer registration progress source is already attached.");
        }

        scoreViewerRegistration = workflow;
        Action queueRefresh = CreateCoalescedRefresh(uiScheduler, "ScoreViewerRegistrationProgress");
        workflow.ProgressChanged += queueRefresh;
        if (workflow.Progress != null) { queueRefresh(); }
    }

    /// <summary>
    /// 右クリックの譜面削除を、取消操作つきの一行に接続します。
    /// 削除は対象ごとに通知するため、譜面ビューアの登録と同じく一件のUI投入にまとめ、描画時点の正本を読みます。
    /// </summary>
    internal void AttachChartDeletionProgressSource(ChartDeletionProgressOwner deletionProgress, IUiScheduler uiScheduler)
    {
        ArgumentNullException.ThrowIfNull(deletionProgress);
        ArgumentNullException.ThrowIfNull(uiScheduler);
        if (chartDeletion != null)
        {
            throw new InvalidOperationException("Chart deletion progress source is already attached.");
        }

        chartDeletion = deletionProgress;
        Action queueRefresh = CreateCoalescedRefresh(uiScheduler, "ChartDeletionProgress");
        deletionProgress.ProgressChanged += queueRefresh;
        if (deletionProgress.Progress != null) { queueRefresh(); }
    }

    /// <summary>作業スレッドからの通知を未実行の一件のUI投入へまとめる処理を作ります。</summary>
    private Action CreateCoalescedRefresh(IUiScheduler uiScheduler, string operationName)
    {
        int posted = 0;
        return QueueRefresh;

        void QueueRefresh()
        {
            if (Interlocked.Exchange(ref posted, 1) != 0) { return; }
            try
            {
                if (uiScheduler.Schedule(Refresh, UiSchedulePriority.Background)?.IsAccepted == true) { return; }
            }
            catch (Exception exception) { ReportPresentationFailureOnce(exception, operationName); }
            Volatile.Write(ref posted, 0);
        }

        void Refresh()
        {
            // 通知中の進捗変化は次の投入で拾い、その前の通知は最新の正本を読むことで集約します。
            Volatile.Write(ref posted, 0);
            RaiseRowsChanged();
        }
    }

    /// <summary>
    /// プレイリストの生産元別通知を、その画面の排出先へ接続します。
    /// URL取得と自動収集では最後に受信した通知だけを、親子行へまとめて反映します。
    /// </summary>
    internal void AttachPlaylistProgressSources(PlaylistWorkspaceViewModel playlistWorkspace,
        Action<Action> dispatchPresentationAction, Func<bool> shellClosingPredicate)
    {
        ArgumentNullException.ThrowIfNull(playlistWorkspace);
        ArgumentNullException.ThrowIfNull(dispatchPresentationAction);
        ArgumentNullException.ThrowIfNull(shellClosingPredicate);
        if (playlistProgressSourcesAttached)
        {
            throw new InvalidOperationException("Playlist progress sources are already attached.");
        }

        dispatchPlaylistProgressAction = dispatchPresentationAction;
        isShellClosing = shellClosingPredicate;
        playlistProgressSourcesAttached = true;
        playlistWorkspace.PlaylistSyncProgressChanged += PlaylistWorkspacePlaylistSyncProgressChanged;
        playlistWorkspace.PlaylistUrlDownloadStatusChanged += (_, snapshot) =>
        {
            // 作業側で直列に発行される通知も、UIへの即時反映と予約の違いで適用順が逆転し得ます。
            Volatile.Write(ref latestPlaylistUrlDownloadStatus, snapshot);
            dispatchPlaylistProgressAction(() =>
            {
                if (isShellClosing() || !ReferenceEquals(snapshot, Volatile.Read(ref latestPlaylistUrlDownloadStatus)))
                {
                    return;
                }

                UpdatePlaylistUrlDownloadStatus(snapshot);
            });
        };
    }

    /// <summary>受信した親の件数と実作業の一覧をまとめて置換し、終了した作業を表示から取り除きます。</summary>
    internal void UpdatePlaylistUrlDownloadStatus(PlaylistUrlDownloadStatusSnapshot snapshot)
    {
        bool hadActivities = playlistUrlDownloadStatus.Activities.Count > 0;
        playlistUrlDownloadStatus = snapshot ?? PlaylistUrlDownloadStatusSnapshot.Inactive;
        RaiseRowsChanged(hadActivities || playlistUrlDownloadStatus.Activities.Count > 0);
    }

    /// <summary>
    /// 譜面情報の補完の件数通知を、UIスレッドへ集約して反映する投入先を接続します。
    /// 件数は作業スレッドから譜面ごとに届くため、通知ごとに投入せず最新値だけを保持します。接続前は呼出しスレッドで直接反映します。
    /// </summary>
    internal void AttachChartInfoBackfillProgressSource(Action<Action> dispatchPresentationAction)
    {
        ArgumentNullException.ThrowIfNull(dispatchPresentationAction);
        dispatchChartInfoBackfillProgressAction = dispatchPresentationAction;
    }

    /// <summary>
    /// 譜面情報の補完の件数通知を受け取ります。どのスレッドからでも呼べ、要求ごとの最新値を保持して、
    /// 未反映の投入がなければ一件だけ投入します。購読者の故障で補完を止めず、既存の表示故障の診断規則に従います。
    /// </summary>
    internal void UpdateChartInfoBackfillProgress(ChartInfoWorkflowProgressSnapshot snapshot)
    {
        try
        {
            if (snapshot?.Request == null) { return; }
            Action<Action> dispatch = dispatchChartInfoBackfillProgressAction;
            if (dispatch == null)
            {
                ApplyChartInfoBackfillCounts(snapshot);
                return;
            }

            pendingChartInfoBackfillCounts[snapshot.Request] = snapshot;
            if (Interlocked.Exchange(ref chartInfoBackfillFlushPosted, 1) != 0) { return; }
            try { dispatch(FlushChartInfoBackfillCounts); }
            catch
            {
                // 投入できなかった保留分は次の通知で再投入できるよう、投入済みの印を戻します。
                Volatile.Write(ref chartInfoBackfillFlushPosted, 0);
                throw;
            }
        }
        catch (Exception exception) { ReportPresentationFailureOnce(exception, "ChartInfoBackfillProgress"); }
    }

    private void FlushChartInfoBackfillCounts()
    {
        // 先に印を戻すため、取り出し後に届いた通知は新しい投入として反映されます。
        Volatile.Write(ref chartInfoBackfillFlushPosted, 0);
        if (isShellClosing?.Invoke() == true)
        {
            pendingChartInfoBackfillCounts.Clear();
            return;
        }

        foreach (OperationProgressRequest request in pendingChartInfoBackfillCounts.Keys.ToArray())
        {
            if (pendingChartInfoBackfillCounts.TryRemove(request, out ChartInfoWorkflowProgressSnapshot latest))
            {
                ApplyChartInfoBackfillCounts(latest);
            }
        }
    }

    /// <summary>同じ要求の件数だけを保持します。行は汎用の実行通知がある間だけ存在するため、ここでは行を作りません。</summary>
    private void ApplyChartInfoBackfillCounts(ChartInfoWorkflowProgressSnapshot snapshot)
    {
        ChartInfoBackfillEntry entry = GetChartInfoBackfillEntry(snapshot.Request);
        entry.Counts = snapshot;
        if (entry.IsRunning) { RaiseRowsChanged(); }
    }

    private ChartInfoBackfillEntry GetChartInfoBackfillEntry(OperationProgressRequest request)
    {
        if (chartInfoBackfillEntries.TryGetValue(request, out ChartInfoBackfillEntry entry)) { return entry; }
        // 実行通知が来ない要求（開始前に破棄された要求や終端後に遅れた件数）の保持を有界に保ちます。
        while (chartInfoBackfillEntries.Count(pair => !pair.Value.IsRunning) >= MaxIdleChartInfoBackfillEntries)
        {
            chartInfoBackfillEntries.Remove(chartInfoBackfillEntries.Where(pair => !pair.Value.IsRunning)
                .MinBy(pair => pair.Value.Sequence).Key);
        }

        entry = new ChartInfoBackfillEntry(++chartInfoBackfillEntrySequence);
        chartInfoBackfillEntries[request] = entry;
        return entry;
    }

    /// <summary>
    /// 補完の汎用の実行通知で行の存在を決めます。表示世代が変わっても、その要求の終端まで行を保持します。
    /// 補完は受理済みの継続で新しい操作に置き換えられず、実行中は他の操作を拒否するため、待つ理由と残り量を示し続けます。
    /// </summary>
    private void UpdateChartInfoBackfillExecution(StartupBackgroundTaskProgressSnapshot status)
    {
        if (status.Request == null) { return; }
        if (status.IsRunning)
        {
            // 受理済みの補完は、待機中に表示世代が更新された後に開始することがあります。開始と終了は所有者のtry/finallyで対になり、
            // 同じ配送のFIFOで届くため、世代によらず採用します。所属は要求の識別で決まり、旧世代なら独立行になります。
            GetChartInfoBackfillEntry(status.Request).IsRunning = true;
        }
        else if (!chartInfoBackfillEntries.Remove(status.Request)) { return; }

        RaiseRowsChanged();
    }

    private OperationProgressRow CreateChartInfoBackfillRow(OperationProgressRequest request, ChartInfoWorkflowProgressSnapshot counts)
    {
        string key = "background:chart_info_backfill:" + request.Version + ":" + GetRequestKey(request);
        string parentKey = GetRequestParentKey(request);
        string label = BeMusicSeeker.Properties.Resources.Statusbar_progress_phase_chart_info;
        if (counts == null || counts.TotalCount <= 0)
        {
            return new(key, label, string.Empty, IsIndeterminate: true, ParentKey: parentKey);
        }

        int processed = Math.Clamp(counts.ProcessedCount, 0, counts.TotalCount);
        return new(key, StartupProgressWorkflowOwner.FormatStartupProgressCountLabel(label, processed, counts.TotalCount, string.Empty),
            counts.CurrentPath, processed, counts.TotalCount, ParentKey: parentKey);
    }

    private sealed class ChartInfoBackfillEntry(long sequence)
    {
        internal long Sequence { get; } = sequence;
        internal bool IsRunning { get; set; }
        internal ChartInfoWorkflowProgressSnapshot Counts { get; set; }
    }

    /// <summary>現起動に属する追加仕事が実終端まで存続しているかを取得します。</summary>
    public bool IsStartupBackgroundInitializationActive => startupBackgroundOperationToken != 0;

    /// <summary>起動後グループの親ラベルを取得します。</summary>
    public string StartupBackgroundInitializationLabel => BeMusicSeeker.Properties.Resources.Statusbar_progress_startup_additional;

    /// <summary>既存の後続グループ開始境界で親行を表示します。</summary>
    internal void BeginStartupBackgroundInitializationPresentation(long operationToken, long generation)
    {
        startupBackgroundOperationToken = operationToken;
        startupBackgroundOriginGeneration = generation;
        additionalProgress = null;
        RaiseRowsChanged();
    }

    /// <summary>受付主体の段階集計を投影します。旧操作・世代・遅延した通知は採用しません。</summary>
    internal void UpdateAdditionalProgress(StartupAdditionalProgressSnapshot snapshot)
    {
        if (snapshot.OperationToken == 0 || snapshot.Generation != backgroundGeneration || snapshot.Generation != startupBackgroundOriginGeneration
            || snapshot.OperationToken != startupBackgroundOperationToken
            || (additionalProgress != null && snapshot.Revision <= additionalProgress.Revision)) { return; }
        additionalProgress = snapshot;
        if (snapshot.IsComplete) { startupBackgroundOperationToken = 0; }
        RaiseRowsChanged();
    }

    /// <summary>新しい操作が開始されたとき旧後続グループ親行を消します。</summary>
    internal void ResetStartupBackgroundInitializationPresentation() { startupBackgroundOperationToken = 0; RaiseRowsChanged(); }

    /// <summary>LR2専用状態を他の行と同時に反映します。</summary>
    internal void UpdateLr2SongDbSyncStatus(Lr2SongDbSyncRuntimeStatus status)
    {
        latestLr2SongDbSyncStatus = status ?? Lr2SongDbSyncStatusMapper.CreateNone();
        RaiseRowsChanged();
    }

    private void StartupProgressPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        // 言語変更の再適用では、行の再通知を最後の一回にまとめます。
        if (isReapplyingLanguagePresentation) { return; }
        RaiseRowsChanged();
    }

    /// <summary>
    /// 画面の購読寿命に従い、進捗行の言語変更だけを接続します。二重に呼んでも購読は一つです。
    /// 言語変更の通知はUIスレッドで受ける前提で、受信時にdispatchせず起動進捗の再適用と行の再通知を行います。
    /// </summary>
    internal void AttachLanguagePresentation()
    {
        DetachLanguagePresentation();
        ResourceService.Current.PropertyChanged += LanguageResourcesChanged;
    }

    /// <summary>画面の退役後に表示担当を残さないよう購読を解除します。</summary>
    internal void DetachLanguagePresentation()
    {
        ResourceService.Current.PropertyChanged -= LanguageResourcesChanged;
    }

    /// <summary>
    /// 資源差替えの通知で、行を現在の資源から読み直せるよう再通知します。
    /// 任意の表示更新のため、再適用や通知の例外は呼出元へ伝播させず、既存の表示故障の診断規則に従います。
    /// </summary>
    private void LanguageResourcesChanged(object sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(ResourceService.Resources) || isShellClosing?.Invoke() == true)
        {
            return;
        }

        isReapplyingLanguagePresentation = true;
        try
        {
            try { StartupProgress.ReapplyPresentationForLanguageChange(); }
            catch (Exception exception) { ReportPresentationFailureOnce(exception, "StartupProgress"); }
        }
        finally { isReapplyingLanguagePresentation = false; }
        RaiseRowsChanged(playlistUrlDownloadStatus.Activities.Count > 0);
    }

    /// <summary>再取得の逆順終了通知を投入前に除外し、件数と対象を同じ採用値から表示します。</summary>
    private void PlaylistWorkspacePlaylistSyncProgressChanged(object sender, PlaylistSyncProgressChangedEventArgs request)
    {
        string key = GetPlaylistKey(request?.Snapshot);
        long version = Interlocked.Increment(ref playlistUiVersionSeed);
        (long Version, PlaylistSyncProgressSnapshot Snapshot) update = (Version: version, Snapshot: request?.Snapshot);
        // 更新関数は競合で再実行され得るため、ここでは採用だけを決め、表示配送は外で行います。
        (long Version, PlaylistSyncProgressSnapshot Snapshot) accepted = playlistUiUpdates.AddOrUpdate(key, update, (_, previous) =>
            IsProcessedPlaylistReload(previous.Snapshot) && previous.Snapshot.IsActive
                && update.Snapshot?.IsActive == true
                && update.Snapshot.CompletedTableCount < previous.Snapshot.CompletedTableCount
                ? previous : update);
        if (accepted.Version != version) { return; }
        dispatchPlaylistProgressAction(() =>
        {
            if (!playlistUiUpdates.TryGetValue(key, out (long Version, PlaylistSyncProgressSnapshot Snapshot) current) || current.Version != version || isShellClosing())
            {
                return;
            }

            if (request?.Snapshot?.Request is { } origin && origin.Generation != backgroundGeneration)
            {
                playlistUiUpdates.TryRemove(new(key, update));
                return;
            }
            if (request?.Snapshot?.IsActive == true)
            {
                playlistStatuses[key] = request.Snapshot;
            }
            else
            {
                playlistStatuses.Remove(key);
                playlistUiUpdates.TryRemove(new(key, update));
            }

            RaiseRowsChanged();
            if (request?.Snapshot?.IsActive != true)
            {
                playlistUiUpdates.TryRemove(new(key, update));
            }
        });
    }

    /// <summary>独立処理を固定の意味順で同時に表示する共通行一覧を取得します。</summary>
    public IReadOnlyList<OperationProgressRow> Rows
    {
        get
        {
            var rows = new List<OperationProgressRow>();
            if (StartupProgress.IsActive)
            {
                string label = StartupProgressWorkflowOwner.FormatStartupProgressCountLabel(StartupProgress.Label,
                    (int)StartupProgress.Value, (int)StartupProgress.Maximum, string.Empty);
                rows.Add(new("startup", label, StartupProgress.SubLabel,
                    StartupProgress.Value, StartupProgress.Maximum));
            }

            rows.AddRange(StartupProgress.DetailRows);
            if (IsStartupBackgroundInitializationActive)
            {
                int total = additionalProgress?.Total ?? 0;
                int terminated = additionalProgress?.Terminated ?? 0;
                rows.Add(new("startup_background", StartupProgressWorkflowOwner.FormatStartupProgressCountLabel(
                    StartupBackgroundInitializationLabel, terminated, total, string.Empty), string.Empty,
                    terminated, Math.Max(1, total), IsIndeterminate: false));
            }

            foreach (StartupBackgroundTaskProgressSnapshot status in backgroundStatuses.Values.OrderBy(x => x.Name, StringComparer.Ordinal).ThenBy(x => x.Version))
            {
                if (HasDedicatedPresentation(status, rows))
                {
                    continue;
                }

                rows.Add(new("background:" + status.Name + ":" + status.Version + (status.Request == null ? string.Empty : ":" + GetRequestKey(status.Request)),
                    GetBackgroundTaskLabel(status.Name), string.Empty, IsIndeterminate: true,
                    ParentKey: GetBackgroundParentKey(status)));
            }
            foreach (KeyValuePair<OperationProgressRequest, ChartInfoBackfillEntry> pair in chartInfoBackfillEntries.Where(pair => pair.Value.IsRunning))
            {
                rows.Add(CreateChartInfoBackfillRow(pair.Key, pair.Value.Counts));
            }
            if (startupUpdateProgress.IsActive)
            {
                rows.Add(CreateStartupUpdateRow(startupUpdateProgress));
            }
            if (scoreViewerRegistration?.Progress is { } registration)
            {
                rows.Add(CreateScoreViewerRegistrationRow(registration));
            }
            if (chartDeletion?.Progress is { } deletion)
            {
                rows.Add(CreateChartDeletionRow(deletion));
            }
            if (playlistUrlDownloadStatus.IsActive)
            {
                PlaylistUrlDownloadStatusSnapshot status = playlistUrlDownloadStatus;
                rows.Add(new("url", string.Format(status.Kind == PlaylistUrlAcquisitionKind.ExternalPackageLookup
                    ? BeMusicSeeker.Properties.Resources.Playlist_external_package_lookup_progress_label_format
                    : BeMusicSeeker.Properties.Resources.Playlist_url_download_progress_label_format,
                    Math.Max(0, status.CompletedCount), Math.Max(0, status.TotalCount)), status.CurrentDisplayName,
                    Math.Max(0, status.CompletedCount), Math.Max(1, status.TotalCount), status.TotalCount <= 0,
                    status.CanCancel ? OperationProgressAction.CancelUrlDownload : OperationProgressAction.None)
                { ExecutionId = status.ExecutionId });
            }
            AddInstallRows(rows);
            foreach (KeyValuePair<string, PlaylistSyncProgressSnapshot> pair in playlistStatuses.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                PlaylistSyncProgressSnapshot status = pair.Value;
                (string format, string single) = GetPlaylistProgressLabels(status.Kind);
                int completed = Math.Clamp(status.CompletedTableCount, 0, Math.Max(1, status.TotalTableCount));
                string target = GetPlaylistProgressTarget(status);
                string detail = IsProcessedPlaylistReload(status)
                    ? status.CompletedTableCount > 0 && !string.IsNullOrWhiteSpace(target)
                        ? string.Format(BeMusicSeeker.Properties.Resources.Playlist_reload_last_processed_label_format, target) : string.Empty
                    : target;
                rows.Add(new("playlist:" + pair.Key, status.TotalTableCount > 0
                    ? string.Format(format, completed, status.TotalTableCount) : single,
                    detail,
                    completed, Math.Max(1, status.TotalTableCount), status.TotalTableCount <= 0,
                    ParentKey: GetRequestParentKey(status.Request)));
            }
            if (maintenanceProgress is { IsCompleted: false } maintenance)
            {
                int total = Math.Max(0, maintenance.TotalCount);
                int processed = Math.Clamp(maintenance.ProcessedCount, 0, Math.Max(1, total));
                string maintenanceLabelFormat = maintenanceKind == ChartMaintenanceKind.Encoding
                    ? BeMusicSeeker.Properties.Resources.Maintenance_encoding_progress_label_format
                    : BeMusicSeeker.Properties.Resources.Maintenance_rescan_progress_label_format;
                rows.Add(new("maintenance", string.Format(maintenanceLabelFormat,
                    processed, total), maintenance.CurrentPath ?? string.Empty, processed, Math.Max(1, total), total <= 0,
                    maintenance.IsCanceled ? OperationProgressAction.None : OperationProgressAction.CancelMaintenance)
                { ExecutionId = maintenance.ExecutionGeneration });
            }
            if (renameProgress is { IsCompleted: false } rename)
            {
                rows.Add(CreateFolderRenameRow(rename));
            }
            if (duplicateMaintenanceProgress is { IsActive: true } duplicateMaintenance)
            {
                rows.Add(new("duplicate_maintenance", BeMusicSeeker.Properties.Resources.Statusbar_progress_task_duplicate_maintenance,
                    duplicateMaintenance.TargetPath ?? string.Empty, IsIndeterminate: true));
            }
            if (latestLr2SongDbSyncStatus.HasWarningStatus)
            {
                Lr2SongDbSyncRuntimeStatus status = latestLr2SongDbSyncStatus;
                rows.Add(new("lr2", status.StatusText, status.ProgressText, status.ProgressValue, status.ProgressMaximum,
                    status.Kind == Lr2SongDbSyncStatusKind.Running && !status.HasProgress,
                    OperationProgressAction.None, status.Detail,
                    ParentKey: GetLr2ParentKey(),
                    HasGauge: status.HasProgress || status.Kind == Lr2SongDbSyncStatusKind.Running));
            }
            // 分類は保持し、表示されていない親への見かけの所属だけを外します。
            var visibleParents = rows.Where(row => !row.IsChild).Select(row => row.Key).ToHashSet(StringComparer.Ordinal);
            rows = rows.Select(row => row.IsChild && !visibleParents.Contains(row.ParentKey)
                ? row with { ParentKey = string.Empty } : row).ToList();
            // 親と子の所属を先に決め、件数の変化で表示順を入れ替えません。
            rows = rows.OrderBy(GetRowGroup).ThenBy(row => row.IsChild ? 1 : 0)
                .ThenBy(GetChildOrder).ThenBy(row => row.Key, StringComparer.Ordinal).ToList();
            return rows;
        }
    }

    /// <summary>高さを制限した領域に表示する自動収集の子行です。既知長と受信量をバイト単位でゲージに反映します。</summary>
    public IReadOnlyList<OperationProgressRow> PlaylistCollectionRows =>
        [.. playlistUrlDownloadStatus.Activities.Select(CreatePlaylistCollectionRow)];

    private static OperationProgressRow CreatePlaylistCollectionRow(PlaylistCollectionActivity activity)
    {
        const double BytesPerMebibyte = 1024d * 1024d;
        string label = activity.Stage switch
        {
            PlaylistCollectionStage.Lookup => Properties.Resources.Playlist_collection_lookup,
            PlaylistCollectionStage.Estimate => Properties.Resources.Playlist_collection_estimate,
            PlaylistCollectionStage.Install => Properties.Resources.Playlist_collection_install,
            PlaylistCollectionStage.Download when activity.TotalBytes is long total => string.Format(
                Properties.Resources.Playlist_collection_download_known, activity.ReceivedBytes / BytesPerMebibyte, total / BytesPerMebibyte),
            PlaylistCollectionStage.Download => string.Format(
                Properties.Resources.Playlist_collection_download_unknown, activity.ReceivedBytes / BytesPerMebibyte),
            _ => throw new ArgumentOutOfRangeException(nameof(activity))
        };
        string detail = string.IsNullOrEmpty(activity.Source) ? activity.DisplayName
            : string.IsNullOrEmpty(activity.DisplayName) ? activity.Source : activity.Source + " · " + activity.DisplayName;
        bool knownLength = activity.Stage == PlaylistCollectionStage.Download && activity.TotalBytes.HasValue;
        return new("collection:" + activity.Key, label, detail, knownLength ? activity.ReceivedBytes : 0,
            Math.Max(1, activity.TotalBytes.GetValueOrDefault()), !knownLength, ParentKey: "url");
    }

    /// <summary>更新ZIPの取得の行を現在の資源で作ります。転送中は受信済み量と合計、検証後は初期化待ちを示し、取消を受け付けた後は操作だけを外します。</summary>
    private static OperationProgressRow CreateStartupUpdateRow(StartupUpdateProgressSnapshot status)
    {
        OperationProgressAction action = status.CanCancel ? OperationProgressAction.CancelStartupUpdate : OperationProgressAction.None;
        if (status.Phase == StartupUpdateProgressPhase.WaitingForInitialization)
        {
            return new("update", BeMusicSeeker.Properties.Resources.Statusbar_progress_update_waiting_initialization, status.FileName,
                1, 1, Action: action, HasGauge: false);
        }

        long total = Math.Max(0, status.TotalBytes);
        long received = Math.Clamp(status.ReceivedBytes, 0, total);
        return new("update", string.Format(BeMusicSeeker.Properties.Resources.Statusbar_progress_update_download_format,
                FileSizeHelper.GetReadableFileSize(received), FileSizeHelper.GetReadableFileSize(total)), status.FileName,
            received, Math.Max(1, total), total <= 0, action);
    }

    /// <summary>共通行の有無に応じてステータスバー全体を表示します。</summary>
    public bool HasRows => Rows.Count != 0;

    private static OperationProgressRow CreateScoreViewerRegistrationRow(ScoreViewerRegistrationProgress progress)
    {
        string format = progress.Phase switch
        {
            ScoreViewerRegistrationPhase.Copy => Properties.Resources.Statusbar_progress_score_viewer_registration_copy_format,
            ScoreViewerRegistrationPhase.Query => Properties.Resources.Statusbar_progress_score_viewer_registration_query_format,
            ScoreViewerRegistrationPhase.Upload => Properties.Resources.Statusbar_progress_score_viewer_registration_upload_format,
            _ => throw new ArgumentOutOfRangeException(nameof(progress))
        };
        return new("score_viewer_registration", string.Format(format, progress.Processed, progress.Total), string.Empty,
            progress.Processed, Math.Max(1, progress.Total),
            Action: progress.CanCancel ? OperationProgressAction.CancelScoreViewerRegistration : OperationProgressAction.None)
        { ExecutionId = progress.ExecutionId };
    }

    /// <summary>フォルダ自動改名の行を現在の資源で作ります。確認・改名・反映の段階を文言で区別し、総数のない段階は不定で示します。</summary>
    private static OperationProgressRow CreateFolderRenameRow(FolderAutoRenameProgressSnapshot progress)
    {
        int total = Math.Max(0, progress.TotalCount);
        int processed = Math.Clamp(progress.ProcessedCount, 0, Math.Max(1, total));
        string label = progress.Phase switch
        {
            FolderAutoRenameProgressPhase.Checking => total > 0
                ? string.Format(Properties.Resources.Statusbar_progress_folder_rename_checking_format, processed, total)
                : Properties.Resources.Statusbar_progress_folder_rename_checking,
            FolderAutoRenameProgressPhase.Applying => Properties.Resources.Statusbar_progress_folder_rename_applying,
            _ => Properties.Resources.Statusbar_progress_task_folder_rename + " " + processed + "/" + total
        };
        return new("rename", label, progress.CurrentPath ?? string.Empty, processed, Math.Max(1, total), total <= 0);
    }

    /// <summary>譜面削除の行を現在の資源で作ります。物理処理中だけ対象と取消を示し、反映中は取消できないことを段階名で示します。</summary>
    private static OperationProgressRow CreateChartDeletionRow(ChartDeletionProgress progress)
    {
        string label = progress.Phase == ChartDeletionPhase.Applying
            ? Properties.Resources.Statusbar_progress_chart_deletion_applying
            : string.Format(Properties.Resources.Statusbar_progress_chart_deletion_format, progress.Processed, progress.Total);
        return new("chart_deletion", label, progress.CurrentPath, progress.Processed, Math.Max(1, progress.Total),
            IsIndeterminate: progress.Phase == ChartDeletionPhase.Applying,
            Action: progress.CanCancel ? OperationProgressAction.CancelChartDeletion : OperationProgressAction.None)
        { ExecutionId = progress.ExecutionId };
    }

    /// <summary>操作種別から、件数ありの書式と件数なしの作業名を現在の資源で作ります。</summary>
    private static (string Format, string Single) GetPlaylistProgressLabels(PlaylistSyncProgressKind kind)
    {
        static (string, string) WithCount(string single) => (single + " {0}/{1}", single);
        static (string, string) Processed(string single) =>
            (string.Format(BeMusicSeeker.Properties.Resources.Playlist_reload_processed_label_format, single, "{0}", "{1}"), single);
        return kind switch
        {
            PlaylistSyncProgressKind.ExternalPlaylistSync => Processed(BeMusicSeeker.Properties.Resources.Statusbar_progress_task_external_playlist_sync),
            PlaylistSyncProgressKind.ManualPlaylistReload => Processed(BeMusicSeeker.Properties.Resources.Statusbar_progress_task_playlist_manual_reload),
            PlaylistSyncProgressKind.PropertyUpdate => WithCount(BeMusicSeeker.Properties.Resources.Statusbar_progress_task_playlist_property_update),
            PlaylistSyncProgressKind.ExternalPropertyInitialization => WithCount(BeMusicSeeker.Properties.Resources.Statusbar_progress_task_playlist_external_property_initialization),
            PlaylistSyncProgressKind.CustomFolderRepair => WithCount(BeMusicSeeker.Properties.Resources.Statusbar_progress_task_custom_folder_repair),
            PlaylistSyncProgressKind.BmtOutput => (BeMusicSeeker.Properties.Resources.Beatoraja_bmt_export_progress_label_format,
                BeMusicSeeker.Properties.Resources.Beatoraja_bmt_export_progress_single_label),
            PlaylistSyncProgressKind.CustomFolderOutput => (BeMusicSeeker.Properties.Resources.Custom_folder_output_progress_label_format,
                BeMusicSeeker.Properties.Resources.Custom_folder_output_progress_single_label),
            PlaylistSyncProgressKind.ExternalPlaylistImport => (BeMusicSeeker.Properties.Resources.Playlist_import_progress_label_format,
                BeMusicSeeker.Properties.Resources.Playlist_import_progress_single_label),
            PlaylistSyncProgressKind.BeatorajaTableUrlImport => (BeMusicSeeker.Properties.Resources.Beatoraja_table_url_import_progress_label_format,
                BeMusicSeeker.Properties.Resources.Beatoraja_table_url_import_progress_single_label),
            _ => (BeMusicSeeker.Properties.Resources.Playlist_sync_progress_label_format,
                BeMusicSeeker.Properties.Resources.Playlist_sync_progress_single_label)
        };
    }

    /// <summary>生の対象名・段階・取込みの段階から、詳細欄の対象を現在の資源で作ります。対象がなければURIを使います。</summary>
    private static string GetPlaylistProgressTarget(PlaylistSyncProgressSnapshot status)
    {
        string name = status.CustomFolderStage switch
        {
            CustomFolderProgressStage.Output => BeMusicSeeker.Properties.Resources.Custom_folder_output_progress_single_label,
            CustomFolderProgressStage.DbSync => BeMusicSeeker.Properties.Resources.Custom_folder_db_sync_progress_single_label,
            _ => status.CurrentTableName ?? string.Empty
        };
        string phase = GetImportPhaseText(status.Kind, status.ImportPhase);
        string detail = string.IsNullOrWhiteSpace(phase) ? name
            : string.IsNullOrWhiteSpace(name) ? phase : phase + ": " + name;
        return !string.IsNullOrWhiteSpace(detail) ? detail : status.CurrentUri?.ToString() ?? string.Empty;
    }

    private static string GetImportPhaseText(PlaylistSyncProgressKind kind, PlaylistImportProgressPhase phase)
    {
        bool beatoraja = kind == PlaylistSyncProgressKind.BeatorajaTableUrlImport;
        return phase switch
        {
            PlaylistImportProgressPhase.CheckUrls => BeMusicSeeker.Properties.Resources.Beatoraja_table_url_import_progress_phase_check_urls,
            PlaylistImportProgressPhase.LoadTables => beatoraja
                ? BeMusicSeeker.Properties.Resources.Beatoraja_table_url_import_progress_phase_load_tables
                : BeMusicSeeker.Properties.Resources.Playlist_import_progress_phase_load_tables,
            PlaylistImportProgressPhase.RestoreBmt => BeMusicSeeker.Properties.Resources.Beatoraja_table_url_import_progress_phase_restore_bmt,
            PlaylistImportProgressPhase.CheckDuplicates => BeMusicSeeker.Properties.Resources.Playlist_import_progress_phase_check_duplicates,
            PlaylistImportProgressPhase.RegisterPlaylists => beatoraja
                ? BeMusicSeeker.Properties.Resources.Beatoraja_table_url_import_progress_phase_register_playlists
                : BeMusicSeeker.Properties.Resources.Playlist_import_progress_phase_register_playlists,
            PlaylistImportProgressPhase.UpdateReferences => beatoraja
                ? BeMusicSeeker.Properties.Resources.Beatoraja_table_url_import_progress_phase_update_references
                : BeMusicSeeker.Properties.Resources.Playlist_import_progress_phase_update_references,
            PlaylistImportProgressPhase.ApplyBmtSort => BeMusicSeeker.Properties.Resources.Beatoraja_table_url_import_progress_phase_apply_bmt_sort,
            PlaylistImportProgressPhase.Finish => beatoraja
                ? BeMusicSeeker.Properties.Resources.Beatoraja_table_url_import_progress_phase_finish
                : BeMusicSeeker.Properties.Resources.Playlist_import_progress_phase_finish,
            _ => string.Empty
        };
    }

    private static bool IsProcessedPlaylistReload(PlaylistSyncProgressSnapshot snapshot) =>
        snapshot?.Source is "external_playlist_sync" or "playlist_manual_reload";

    private static string GetPlaylistKey(PlaylistSyncProgressSnapshot snapshot) =>
        (snapshot?.Source ?? "playlist") + ":" + (snapshot?.OperationId ?? 0) + (snapshot?.Request == null ? string.Empty : ":" + GetRequestKey(snapshot.Request));

    private static string GetRequestKey(OperationProgressRequest request) => request == null ? string.Empty
        : request.Generation + ":" + request.OperationToken + ":" + request.Source + ":" + request.Version;

    /// <summary>操作開始時に旧世代の表示通知を排除します。</summary>
    internal void BeginBackgroundProgressGeneration(long generation)
    {
        backgroundGeneration = generation;
        backgroundStatuses.Clear();
        foreach (string key in playlistStatuses.Where(pair => pair.Value.Request != null && pair.Value.Request.Generation != generation)
            .Select(pair => pair.Key).ToArray()) { playlistStatuses.Remove(key); }
        RaiseRowsChanged();
    }

    /// <summary>スケジューラーの実行境界を表示へ反映し、旧世代を拒否します。</summary>
    internal void UpdateBackgroundTaskProgress(StartupBackgroundTaskProgressSnapshot status)
    {
        if (status.Name == "chart_info_backfill")
        {
            UpdateChartInfoBackfillExecution(status);
            return;
        }

        if (status.Generation != backgroundGeneration)
        {
            return;
        }

        string key = status.Name + ":" + status.Version + (status.Request == null ? string.Empty : ":" + GetRequestKey(status.Request));
        if (status.IsRunning)
        {
            backgroundStatuses[key] = status;
        }
        else
        {
            backgroundStatuses.Remove(key);
        }

        RaiseRowsChanged();
    }

    private bool HasDedicatedPresentation(StartupBackgroundTaskProgressSnapshot status, IReadOnlyList<OperationProgressRow> rows)
    {
        if (status.Name == "lr2_song_db_sync")
        {
            return latestLr2SongDbSyncStatus.Kind == Lr2SongDbSyncStatusKind.Running;
        }
        if (playlistStatuses.Values.Any(value => value.Request != null && value.Request == status.Request))
        {
            return true;
        }
        return StartupProgress.IsExecutionProgressPartOfStartup(status.Request)
            && rows.Any(row => row.Key == "task:" + status.Name);
    }

    private static string GetBackgroundTaskLabel(string name) => name switch
    {
        "score_hydration_deferred" => BeMusicSeeker.Properties.Resources.Statusbar_progress_phase_score_hydration,
        "ranking_refresh" or "ranking_refresh_deferred" => BeMusicSeeker.Properties.Resources.Statusbar_progress_phase_ranking_refresh,
        "chart_info_hydration" => BeMusicSeeker.Properties.Resources.Statusbar_progress_phase_chart_info_load,
        "playlist_entries_hydration" => BeMusicSeeker.Properties.Resources.Statusbar_progress_phase_playlist_loading,
        "maintenance_hydration" => BeMusicSeeker.Properties.Resources.Statusbar_progress_phase_maintenance,
        "installable_maintenance" => BeMusicSeeker.Properties.Resources.Statusbar_progress_phase_installable_maintenance,
        "lr2_song_db_sync" => BeMusicSeeker.Properties.Resources.Statusbar_progress_phase_lr2_song_db_sync,
        "playlist_ref_apply" => BeMusicSeeker.Properties.Resources.Statusbar_progress_phase_playlist_ref,
        "external_playlist_sync" => BeMusicSeeker.Properties.Resources.Statusbar_progress_task_external_playlist_sync,
        "external_table_catalog" => BeMusicSeeker.Properties.Resources.Statusbar_progress_task_external_table_catalog,
        "playlist_library_index_prewarm" => BeMusicSeeker.Properties.Resources.Statusbar_progress_task_playlist_index,
        "playlist_virtual_order_prewarm" => BeMusicSeeker.Properties.Resources.Statusbar_progress_task_chart_list_preparation,
        "playlist_url_completion" => BeMusicSeeker.Properties.Resources.Statusbar_progress_task_playlist_url_completion,
        "library_folder_tree_refresh" => BeMusicSeeker.Properties.Resources.Statusbar_progress_task_folder_tree,
        "playlist_bmt_output" => BeMusicSeeker.Properties.Resources.Statusbar_progress_task_bmt_output,
        "playlist_custom_folder_output_repair" => BeMusicSeeker.Properties.Resources.Statusbar_progress_task_custom_folder_repair,
        _ when name.StartsWith("beatoraja_bmt_", StringComparison.Ordinal) => BeMusicSeeker.Properties.Resources.Statusbar_progress_task_bmt_output,
        _ => BeMusicSeeker.Properties.Resources.Statusbar_progress_phase_background
    };


    private int GetRowGroup(OperationProgressRow row)
    {
        string key = row.IsChild ? row.ParentKey : row.Key;
        if (key == "startup")
        {
            return 0;
        }

        if (key is "startup_background" or "update")
        {
            return 1;
        }

        if (key == "url")
        {
            // 収集の親だけを、専用のスクロール領域にある子行のすぐ上に配置します。
            return playlistUrlDownloadStatus.Kind == PlaylistUrlAcquisitionKind.ExternalPackageLookup ? 9 : 2;
        }

        if (key == "install")
        {
            return 3;
        }

        if (key is "estimate" or "install_estimated")
        {
            return 4;
        }

        if (key.StartsWith("playlist:", StringComparison.Ordinal))
        {
            return 5;
        }

        if (key == "maintenance")
        {
            return 6;
        }

        if (key == "rename")
        {
            return 7;
        }

        return 8;
    }

    private static int GetChildOrder(OperationProgressRow row)
    {
        if (!row.IsChild)
        {
            return 0;
        }
        string[] parts = row.Key.Split(':');
        string name = parts.Length > 1 ? parts[1] : row.Key;
        if (parts[0] == "library")
        {
            return name switch { "DatabaseLoad" => 10, "FileEnumeration" => 20, "FileDiff" => 30, "Lr2FolderFileCheck" => 40, _ => 50 };
        }
        // 専用通知へ切り替わっても、同じ仕事の意味順はスケジューラー行と一致させます。
        return name switch
        {
            "score_hydration_deferred" => 100,
            "ranking_refresh_deferred" or "ranking_refresh" => 110,
            "chart_info_hydration" => 120,
            "chart_info_backfill" => 130,
            "playlist_entries_hydration" => 140,
            "playlist_ref_apply" => 150,
            "external_playlist_sync" or "playlist" => 160,
            "external_table_catalog" => 170,
            "playlist_url_completion" => 180,
            "library_folder_tree_refresh" => 190,
            "maintenance_hydration" => 200,
            "installable_maintenance" => 210,
            "playlist_custom_folder_output_repair" or "custom_folder_repair" => 220,
            "bmt" or "playlist_bmt_output" => 230,
            _ when name.StartsWith("beatoraja_bmt_", StringComparison.Ordinal) => 230,
            "lr2_song_db_sync" or "lr2" => 240,
            "playlist_library_index_prewarm" => 250,
            "playlist_virtual_order_prewarm" => 260,
            _ => 300
        };
    }

    private string GetLr2ParentKey()
    {
        if (latestLr2SongDbSyncStatus.Kind != Lr2SongDbSyncStatusKind.Running)
        {
            return string.Empty;
        }
        return GetRequestParentKey(latestLr2SongDbSyncStatus.Request);
    }

    private string GetBackgroundParentKey(StartupBackgroundTaskProgressSnapshot status) => GetRequestParentKey(status?.Request);

    private string GetRequestParentKey(OperationProgressRequest request)
    {
        if (request == null || request.OperationToken == 0)
        {
            return string.Empty;
        }
        if (StartupProgress.IsExecutionProgressPartOfStartup(request))
        {
            return "startup";
        }
        return IsStartupBackgroundInitializationActive
            && request.OperationToken == startupBackgroundOperationToken
            && request.Generation == startupBackgroundOriginGeneration
            && StartupBackgroundTaskSchedulerOwner.IsPostInitializationTask(
                request.Source.StartsWith("scheduler:", StringComparison.Ordinal) ? request.Source[10..] : request.Source)
            && request.Source is not "ranking_refresh_deferred" and not "score_hydration_deferred"
            ? "startup_background" : string.Empty;
    }

    private void RaiseRowsChanged(bool collectionRowsChanged = false)
    {
        // 同じ表示故障が進捗の高頻度通知ごとに同期ログを増やさないよう、
        // 表示通知が回復するまでの連続した故障区間を一回だけ診断します。
        bool completed = RaisePresentationPropertyChanged(nameof(Rows))
            & (!collectionRowsChanged || RaisePresentationPropertyChanged(nameof(PlaylistCollectionRows)))
            & RaisePresentationPropertyChanged(nameof(HasRows))
            & RaisePresentationPropertyChanged(nameof(IsStartupBackgroundInitializationActive));
        if (completed) { Interlocked.Exchange(ref rowsPresentationFailureActive, 0); }
    }

    private bool RaisePresentationPropertyChanged(string propertyName)
    {
        try
        {
            RaisePropertyChanged(propertyName);
            return true;
        }
        catch (Exception exception)
        {
            ReportPresentationFailureOnce(exception, propertyName);
            return false;
        }
    }

    // 連続した表示故障の元原因を、回復するまで一回だけ局所診断します。
    private void ReportPresentationFailureOnce(Exception exception, string propertyName)
    {
        if (Interlocked.Exchange(ref rowsPresentationFailureActive, 1) == 0)
        {
            try { NLogWrapper.FileLogger?.Warn(exception, "operation progress presentation property=" + propertyName); }
            catch { /* 任意表示の診断失敗を再通知しません。 */ }
        }
    }

}
