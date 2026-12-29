using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.Views.Dialogs;

namespace BeMusicSeeker.ViewModels;

/// <summary>URL取得行の種別です。表示の書式は種別から読取り時に現在の資源で選び、取消後の再送でも保持します。</summary>
internal enum PlaylistUrlAcquisitionKind
{
    /// <summary>URL候補の取得です。</summary>
    UrlDownload,

    /// <summary>選択した譜面の自動収集です。</summary>
    ExternalPackageLookup
}

/// <summary>一つの取得操作の件数、取消可否と、その時点で稼働中の収集作業を表示へ渡します。</summary>
internal sealed class PlaylistUrlDownloadStatusSnapshot : EventArgs
{
    internal static PlaylistUrlDownloadStatusSnapshot Inactive { get; } = new(false, 0, 0, string.Empty, false, PlaylistUrlAcquisitionKind.UrlDownload);

    /// <summary>生の対象名と件数を保持し、並行する実作業を通知時点の変更不能な一覧にします。</summary>
    internal PlaylistUrlDownloadStatusSnapshot(
        bool isActive,
        int totalCount,
        int completedCount,
        string currentDisplayName,
        bool canCancel,
        PlaylistUrlAcquisitionKind kind,
        IReadOnlyList<PlaylistCollectionActivity> activities = null,
        long executionId = 0)
    {
        IsActive = isActive;
        TotalCount = isActive ? Math.Max(0, totalCount) : 0;
        CompletedCount = isActive ? Math.Max(0, completedCount) : 0;
        CurrentDisplayName = isActive ? currentDisplayName ?? string.Empty : string.Empty;
        CanCancel = isActive && canCancel;
        Kind = kind;
        ExecutionId = executionId;
        Activities = isActive && kind == PlaylistUrlAcquisitionKind.ExternalPackageLookup && activities is { Count: > 0 }
            ? Array.AsReadOnly(activities.ToArray()) : [];
    }

    internal bool IsActive { get; }

    internal int TotalCount { get; }

    internal int CompletedCount { get; }

    internal string CurrentDisplayName { get; }

    internal bool CanCancel { get; }

    /// <summary>この進捗を生んだ一回の取得を識別します。</summary>
    internal long ExecutionId { get; }

    /// <summary>取得行の種別です。表示用の書式は保持しません。</summary>
    internal PlaylistUrlAcquisitionKind Kind { get; }

    /// <summary>自動収集で進行中の実作業。通常URLの取得と終端通知では空です。</summary>
    internal IReadOnlyList<PlaylistCollectionActivity> Activities { get; }
}

internal sealed class PlaylistUrlContextMenuAvailability
{
    internal PlaylistUrlContextMenuAvailability(
        bool isPlaylistContext,
        bool isBulkContext,
        bool canOpenUrl,
        bool canOpenDiffUrl,
        bool canFindExternalPackage)
    {
        IsPlaylistContext = isPlaylistContext;
        IsBulkContext = isBulkContext;
        CanOpenUrl = canOpenUrl;
        CanOpenDiffUrl = canOpenDiffUrl;
        CanFindExternalPackage = canFindExternalPackage;
    }

    internal bool IsPlaylistContext { get; }

    internal bool IsBulkContext { get; }

    internal bool CanOpenUrl { get; }

    internal bool CanOpenDiffUrl { get; }

    internal bool CanFindExternalPackage { get; }
}

public sealed partial class PlaylistWorkspaceViewModel
{
    private const int PlaylistUrlDownloadLargeSelectionWarningThreshold = 50;

    private enum PlaylistUrlAcquisitionConfirmationKind
    {
        SelectedUrls,
        ExternalPackages
    }

    private enum PlaylistUrlAcquisitionNotificationKind
    {
        SelectedUrlsNoTargets,
        ExternalPackagesNoTargets,
        UnownedDiffsNoTargets,
        UnownedExternalPackagesNoTargets,
        ExternalPackagesNoSources,
        InstallUnavailable,
        CollectionBusy
    }

    private readonly object playlistUrlAcquisitionSync = new();

    private readonly Func<Action, Task> playlistUrlAcquisitionPresentationScheduler;


    private readonly Func<DroppedInstallBatchRequest, bool> playlistUrlInstallSink;

    private readonly Action<Uri> playlistUrlBrowserOpenSink;

    private readonly Func<BMSLibrary, bool, PlaylistCollectionAdmission> playlistCollectionAdmission;

    private readonly Func<BMSLibrary, IPlaylistManualInstallSession> playlistManualInstallSessionFactory;

    private long playlistCollectionProgressRevision;

    private bool playlistCollectionFinalizing;

    private IReadOnlyList<PlaylistCollectionActivity> playlistCollectionActivities = [];

    internal event Action PlaylistUrlInstallTreeExpansionRequested;

    private bool playlistUrlAcquisitionAccepted;

    private bool playlistUrlCellBusyNoticeShowing;

    private CancellationTokenSource playlistUrlAcquisitionCancellation;

    private long playlistUrlAcquisitionExecutionId;

    private readonly CancellationTokenSource playlistUrlShutdownCancellation = new();

    private readonly HashSet<Task> playlistUrlTasks = [];

    /// <summary>表示終了後の導入引渡しと未受理入力の回収も含め、新規取得を閉じ全要求を取り消します。</summary>
    internal void RequestPlaylistUrlShutdown()
    {
        lock (playlistUrlAcquisitionSync)
        {
            playlistUrlShutdownCancellation.Cancel();
            if (playlistUrlAcquisitionCancellation != null && playlistUrlAcquisitionKind == PlaylistUrlAcquisitionKind.ExternalPackageLookup)
            {
                UpdatePlaylistUrlDownloadStatus(true, playlistUrlAcquisitionTotalCount, playlistUrlAcquisitionCompletedCount,
                    string.Empty, playlistUrlAcquisitionKind);
            }
        }
        NotifyPlaylistUrlAcquisitionAvailability();
    }

    /// <summary>終了時に受理済みの全URL操作の実終端を待ちます。取得表示の終了は完了として扱いません。</summary>
    internal Task WaitForPlaylistUrlIdleAsync()
    {
        lock (playlistUrlAcquisitionSync) { return Task.WhenAll(playlistUrlTasks); }
    }

    private Task TrackPlaylistUrlTask(
        Func<Task> operation, bool isAcquisition = true, bool isCollection = false, bool warnIfBusy = false)
    {
        TaskCompletionSource completion = null;
        lock (playlistUrlAcquisitionSync)
        {
            if (playlistUrlShutdownCancellation.IsCancellationRequested) { return Task.CompletedTask; }
            bool busy = isAcquisition ? playlistUrlAcquisitionAccepted : playlistUrlAcquisitionCancellation != null;
            if (busy)
            {
                if (!warnIfBusy || playlistUrlCellBusyNoticeShowing) { return Task.CompletedTask; }
                playlistUrlCellBusyNoticeShowing = true;
            }
            else
            {
                completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                if (isAcquisition) { playlistUrlAcquisitionAccepted = true; }
                playlistUrlTasks.Add(completion.Task);
            }
        }
        if (completion == null) { return ShowPlaylistUrlCellBusyNoticeAsync(); }
        _ = CompletePlaylistUrlTaskAsync(operation, completion, isAcquisition, isCollection);
        return completion.Task;
    }

    private async Task ShowPlaylistUrlCellBusyNoticeAsync()
    {
        try
        {
            await ShowPlaylistUrlAcquisitionNotificationAsync(PlaylistUrlAcquisitionNotificationKind.CollectionBusy,
                cancellationToken: playlistUrlShutdownCancellation.Token).ConfigureAwait(true);
        }
        finally
        {
            lock (playlistUrlAcquisitionSync) { playlistUrlCellBusyNoticeShowing = false; }
        }
    }

    private async Task CompletePlaylistUrlTaskAsync(Func<Task> operation, TaskCompletionSource completion, bool isAcquisition, bool isCollection)
    {
        try
        {
            if (isAcquisition) { NotifyPlaylistUrlAcquisitionAvailability(); }
            try { await operation().ConfigureAwait(true); }
            finally
            {
                if (isAcquisition)
                {
                    lock (playlistUrlAcquisitionSync) { playlistUrlAcquisitionAccepted = false; }
                    NotifyPlaylistUrlAcquisitionAvailability();
                }
            }
            completion.TrySetResult();
        }
        // 収集本体は自分の取消を結果に計上する。別のtokenによる実故障は取消Taskへ変換しない。
        catch (OperationCanceledException exception) when (!isCollection || exception.CancellationToken == playlistUrlShutdownCancellation.Token)
        { completion.TrySetCanceled(exception.CancellationToken); }
        catch (Exception exception) { completion.TrySetException(exception); }
        finally { lock (playlistUrlAcquisitionSync) { playlistUrlTasks.Remove(completion.Task); } }
    }

    /// <summary>表や選択行の実取得を新たに受け付けられるかを返します。確認と処理の実終端まで無効です。</summary>
    public bool CanStartPlaylistUrlAcquisition
    {
        get
        {
            lock (playlistUrlAcquisitionSync)
            {
                return !playlistUrlAcquisitionAccepted
                    && !playlistUrlShutdownCancellation.IsCancellationRequested;
            }
        }
    }

    private bool CanOpenPlaylistUrlInBrowser
    {
        get
        {
            lock (playlistUrlAcquisitionSync)
            {
                return playlistUrlAcquisitionCancellation == null
                    && !playlistUrlShutdownCancellation.IsCancellationRequested;
            }
        }
    }

    private void NotifyPlaylistUrlAcquisitionAvailability()
    {
        try { RaisePropertyChanged(nameof(CanStartPlaylistUrlAcquisition)); }
        catch (Exception failure)
        {
            TryLogPlaylistDropSecondaryFailure(failure, "playlist_url_acquisition_availability_notification_failed");
        }
    }

    private int playlistUrlAcquisitionTotalCount;

    private int playlistUrlAcquisitionCompletedCount;

    private string playlistUrlAcquisitionCurrentDisplayName = string.Empty;

    private PlaylistUrlAcquisitionKind playlistUrlAcquisitionKind;

    internal event EventHandler<PlaylistUrlDownloadStatusSnapshot> PlaylistUrlDownloadStatusChanged;

    /// <summary>取得進捗を管理する実行中の処理があるかを返します。</summary>
    internal bool IsPlaylistUrlDownloadRunning
    {
        get
        {
            lock (playlistUrlAcquisitionSync)
            {
                return playlistUrlAcquisitionCancellation != null;
            }
        }
    }

    /// <summary>右クリック時の有効行を固定し、単体は元URLをブラウザーへ、複数行は確認付き一括取得へ渡します。</summary>
    /// <param name="rows">選択順の有効行。空の場合は何もしません。</param>
    /// <param name="isDiffUrl">差分URLを使う場合はtrue。</param>
    /// <returns>ブラウザー配送または一括取得の終端まで待つTask。</returns>
    internal Task RunPlaylistUrlActionAsync(IEnumerable<object> rows, bool isDiffUrl)
    {
        List<object> rowSnapshot = [.. (rows ?? []).Where(row => row != null)];
        if (rowSnapshot.Count == 0) { return Task.CompletedTask; }
        if (rowSnapshot.Count == 1)
        {
            return TrackPlaylistUrlTask(() => OpenPlaylistUrlInBrowserAsync(isDiffUrl
                ? GridRowResolver.GetUrlDiff(rowSnapshot[0])
                : GridRowResolver.GetUrl(rowSnapshot[0])), isAcquisition: false);
        }
        return TrackPlaylistUrlTask(() => RunPlaylistUrlBatchCoreAsync(
            PlaylistContextMenuTargetResolver.BuildPlaylistUrlTargets(rowSnapshot, isDiffUrl), isDiffUrl));
    }

    /// <summary>実取得の受付後に選択行のMD5とURLを固定し、確認後に収集から導入・回収の終端まで待ちます。</summary>
    internal Task RunPlaylistExternalPackageLookupAsync(IEnumerable<object> rows)
        => TrackPlaylistUrlTask(async () =>
        {
            BMSLibrary library = getPlaylistLibrary();
            if (!await CanConfirmPlaylistCollectionAsync(library).ConfigureAwait(true)) { return; }
            (List<PlaylistCollectionTarget> targets, int excludedRows) = PlaylistContextMenuTargetResolver.BuildPlaylistCollectionTargets(rows);
            await RunPlaylistCollectionAsync(targets, excludedRows, library).ConfigureAwait(true);
        }, isCollection: true);

    /// <summary>選択行の取得と単体ブラウザー配送を、現在の受付状態と候補から判定します。</summary>
    internal PlaylistUrlContextMenuAvailability CapturePlaylistUrlContextMenuAvailability(
        object contextRow,
        IEnumerable<object> effectiveRows)
    {
        bool isPlaylistContext = GridRowResolver.IsPlaylistRow(contextRow);
        if (!isPlaylistContext)
        {
            return new PlaylistUrlContextMenuAvailability(
                isPlaylistContext: false,
                isBulkContext: false,
                canOpenUrl: false,
                canOpenDiffUrl: false,
                canFindExternalPackage: false);
        }

        List<object> rowSnapshot = [.. (effectiveRows ?? []).Where(row => row != null)];
        bool isBulkContext = rowSnapshot.Count > 1;
        bool canStartAcquisition = CanStartPlaylistUrlAcquisition;
        bool canOpenInBrowser = CanOpenPlaylistUrlInBrowser;
        bool canOpenUrl = isBulkContext
            ? canStartAcquisition
                && PlaylistContextMenuTargetResolver.BuildPlaylistUrlTargets(rowSnapshot, isDiffUrl: false).Count > 0
            : canOpenInBrowser
                && GridRowResolver.GetUrl(contextRow) is Uri url
                && url.IsAbsoluteUri;
        bool canOpenDiffUrl = isBulkContext
            ? canStartAcquisition
                && PlaylistContextMenuTargetResolver.BuildPlaylistUrlTargets(rowSnapshot, isDiffUrl: true).Count > 0
            : canOpenInBrowser
                && GridRowResolver.GetUrlDiff(contextRow) is Uri diffUrl
                && diffUrl.IsAbsoluteUri;
        bool canFindExternalPackage = canStartAcquisition
            && rowSnapshot.Any(row => PlaylistContextMenuTargetResolver.GetCollectionMd5(row) != null);

        return new PlaylistUrlContextMenuAvailability(
            isPlaylistContext,
            isBulkContext,
            canOpenUrl,
            canOpenDiffUrl,
            canFindExternalPackage);
    }

    /// <summary>セルの受付後にURLを読みます。競合で受付できない場合は警告を一回表示します。</summary>
    internal Task RunSinglePlaylistUrlAsync(object row, bool isDiffUrl)
        => RunSinglePlaylistUrlAsync(() => PlaylistContextMenuTargetResolver.CaptureManualUrlTarget(row, isDiffUrl));

    /// <summary>固定済みの対象で単体セルと同じ取得条件を使い、操作の実終端まで待ちます。</summary>
    internal Task RunSinglePlaylistUrlAsync(PlaylistManualUrlTarget input)
        => RunSinglePlaylistUrlAsync(() => input);

    private Task RunSinglePlaylistUrlAsync(Func<PlaylistManualUrlTarget> capture)
    {
        PlaylistUrlAcquisitionOptionsSnapshot options = GetPlaylistUrlAcquisitionOptions();
        return TrackPlaylistUrlTask(() =>
        {
            PlaylistManualUrlTarget input = capture();
            return options.ShouldAutoInstall
                ? RunSinglePlaylistUrlCoreAsync(input, options)
                : OpenPlaylistUrlInBrowserAsync(input?.Url);
        }, isAcquisition: options.ShouldAutoInstall, warnIfBusy: true);
    }

    private async Task RunSinglePlaylistUrlCoreAsync(PlaylistManualUrlTarget input, PlaylistUrlAcquisitionOptionsSnapshot options)
    {
        if (input?.Url is not { IsAbsoluteUri: true } url || !PlaylistUrlAcquisitionWorkflow.IsHttpOrHttpsUri(url)) { return; }

        using CancellationTokenSource cancellation = BeginPlaylistUrlAcquisition(1, url.ToString(), PlaylistUrlAcquisitionKind.UrlDownload);
        if (cancellation == null) { return; }
        ManualPlaylistAcquisition result;
        try
        {
            result = await AcquireManualPlaylistUrlsAsync([input], options, cancellation).ConfigureAwait(false);
        }
        finally { EndPlaylistUrlAcquisition(cancellation); }

        if (result.Request != null)
        {
            await QueuePlaylistUrlInstallRequestAsync(result.Request, result.CleanupFailures).ConfigureAwait(true);
        }
        else
        {
            cancellation.Token.ThrowIfCancellationRequested();
            if (result.Blocked == 0 && !result.UnsupportedScheme)
            {
                await OpenPlaylistUrlInBrowserAsync(url, cancellation.Token).ConfigureAwait(true);
            }
        }
    }

    /// <summary>取得用の正規化をせず、元の絶対HTTP(S) URLを既存のUI配送で開き、配送先の失敗も呼出元へ返します。</summary>
    private Task OpenPlaylistUrlInBrowserAsync(Uri url, CancellationToken cancellationToken = default)
    {
        if (url == null || !url.IsAbsoluteUri || !PlaylistUrlAcquisitionWorkflow.IsHttpOrHttpsUri(url))
        {
            return Task.CompletedTask;
        }
        return playlistUrlAcquisitionPresentationScheduler(() =>
        {
            playlistUrlShutdownCancellation.Token.ThrowIfCancellationRequested();
            cancellationToken.ThrowIfCancellationRequested();
            playlistUrlBrowserOpenSink(url);
        });
    }

    /// <summary>固定済みの選択行URLを確認し、一つの取り込み操作として実行します。</summary>
    internal Task RunPlaylistUrlBatchAsync(IReadOnlyList<PlaylistManualUrlTarget> targets, bool isDiffUrl)
        => TrackPlaylistUrlTask(() => RunPlaylistUrlBatchCoreAsync(targets, isDiffUrl));

    private async Task RunPlaylistUrlBatchCoreAsync(IReadOnlyList<PlaylistManualUrlTarget> targets, bool isDiffUrl, string scope = null)
    {
        if (targets.Count == 0)
        {
            await ShowPlaylistUrlAcquisitionNotificationAsync(scope == null
                ? PlaylistUrlAcquisitionNotificationKind.SelectedUrlsNoTargets
                : PlaylistUrlAcquisitionNotificationKind.UnownedDiffsNoTargets);
            return;
        }
        if (targets.Count >= PlaylistUrlDownloadLargeSelectionWarningThreshold)
        {
            playlistUrlAcquisitionWorkflow.LogDownload(
                "playlist_url_download large_selection_warning count="
                    + targets.Count
                    + " threshold="
                    + PlaylistUrlDownloadLargeSelectionWarningThreshold);
        }
        if (!await ConfirmPlaylistUrlAcquisitionAsync(
            targets.Count,
            isDiffUrl,
            PlaylistUrlAcquisitionConfirmationKind.SelectedUrls,
            scope))
        {
            return;
        }

        using CancellationTokenSource cancellation = BeginPlaylistUrlAcquisition(targets.Count, string.Empty, PlaylistUrlAcquisitionKind.UrlDownload);
        if (cancellation == null) { return; }
        ManualPlaylistAcquisition result;
        try
        {
            result = await AcquireManualPlaylistUrlsAsync(targets, GetPlaylistUrlAcquisitionOptions(), cancellation).ConfigureAwait(false);
        }
        finally { EndPlaylistUrlAcquisition(cancellation); }

        if (result.Request != null)
        {
            await QueuePlaylistUrlInstallRequestAsync(result.Request, result.CleanupFailures).ConfigureAwait(true);
        }
        int acceptedCount = result.Request?.PathCount ?? 0;
        await ShowPlaylistUrlAcquisitionSummaryAsync(string.Format(
            BeMusicSeeker.Properties.Resources.Msg_SelectedPlaylistUrlDownloadResult, targets.Count,
            acceptedCount, result.BrowserFallback, result.Blocked, result.Duplicate, result.Failed, result.Canceled),
            acceptedCount > 0).ConfigureAwait(true);
    }

    private sealed record ManualPlaylistAcquisition(
        DroppedInstallBatchRequest Request, List<Exception> CleanupFailures,
        int BrowserFallback, int Blocked, int Duplicate, int Failed, int Canceled, bool UnsupportedScheme);

    private async Task<ManualPlaylistAcquisition> AcquireManualPlaylistUrlsAsync(IReadOnlyList<PlaylistManualUrlTarget> targets,
        PlaylistUrlAcquisitionOptionsSnapshot options, CancellationTokenSource cancellation)
    {
        var cleanupFailures = new List<Exception>();
        var downloads = new List<PlaylistManualDownload>();
        var accepted = new HashSet<PlaylistCollectionArtifact>();
        int browserFallback = 0, blocked = 0, duplicate = 0, failed = 0, canceled = 0;
        bool unsupportedScheme = false;
        string displayName = targets.Count == 1 ? targets[0].Url.ToString() : string.Empty;
        IPlaylistManualInstallSession install = playlistManualInstallSessionFactory?.Invoke(getPlaylistLibrary())
            ?? throw new InvalidOperationException("Playlist URL install session is not composed.");
        DroppedInstallBatchRequest request = null;
        Exception operationFailure = null;
        var workflow = new PlaylistCollectionWorkflow(playlistUrlAcquisitionWorkflow, null, install, options,
            progress => UpdatePlaylistUrlDownloadStatus(true, targets.Count, progress.Completed, displayName,
                PlaylistUrlAcquisitionKind.UrlDownload));
        try
        {
            UpdatePlaylistUrlDownloadStatus(true, targets.Count, 0, displayName, PlaylistUrlAcquisitionKind.UrlDownload);
            IReadOnlyList<PlaylistManualUrlResult> results = await Task.Run(() => workflow.RunManualAsync(targets, cancellation.Token)).ConfigureAwait(false);
            foreach (PlaylistManualUrlResult result in results)
            {
                if (result == null) { canceled++; continue; }
                unsupportedScheme |= result.UnsupportedScheme;
                switch (result.Kind)
                {
                    case PlaylistUrlDownloadResultKind.Downloaded:
                        if (accepted.Add(result.Download.Artifact)) { downloads.Add(result.Download); }
                        else { duplicate++; }
                        break;
                    case PlaylistUrlDownloadResultKind.BlockedBySizeLimit: blocked++; break;
                    case PlaylistUrlDownloadResultKind.Failed: failed++; break;
                    default: browserFallback++; break;
                }
            }
            if (downloads.Count > 0)
            {
                request = install.CreateInstallRequest(downloads, (_, failure) => cleanupFailures.Add(failure));
            }
        }
        catch (Exception failure) { operationFailure = failure; }

        var failures = new List<Exception>();
        try { await workflow.ReclaimManualStagingAsync().ConfigureAwait(false); }
        catch (Exception failure) { failures.Add(failure); }
        try { install.Dispose(); }
        catch (Exception failure) { failures.Add(failure); }
        if (operationFailure != null || failures.Count > 0)
        {
            if (request != null) { await Task.Run(request.TryAbandonUnconsumedSources).ConfigureAwait(false); }
            failures.AddRange(cleanupFailures);
            if (operationFailure != null)
            {
                if (failures.Count == 0) { ExceptionDispatchInfo.Throw(operationFailure); }
                failures.Insert(0, operationFailure);
            }
            throw new AggregateException(failures);
        }
        return new(request, cleanupFailures, browserFallback, blocked, duplicate, failed, canceled, unsupportedScheme);
    }

    private async Task RunPlaylistCollectionAsync(IReadOnlyList<PlaylistCollectionTarget> targets, int excludedRows,
        BMSLibrary library, string scope = null)
    {
        if (targets.Count == 0)
        {
            if (scope == null)
            {
                await ShowPlaylistUrlAcquisitionNotificationAsync(PlaylistUrlAcquisitionNotificationKind.ExternalPackagesNoTargets).ConfigureAwait(true);
            }
            else
            {
                await ShowPlaylistUrlAcquisitionNotificationAsync(
                    PlaylistUrlAcquisitionNotificationKind.UnownedExternalPackagesNoTargets, excludedRows).ConfigureAwait(true);
            }
            return;
        }
        PlaylistUrlAcquisitionOptionsSnapshot options = GetPlaylistUrlAcquisitionOptions();
        if (options.EnabledCollectionSources.Count == 0)
        {
            await ShowPlaylistUrlAcquisitionNotificationAsync(PlaylistUrlAcquisitionNotificationKind.ExternalPackagesNoSources).ConfigureAwait(true);
            return;
        }
        if (!await ConfirmPlaylistUrlAcquisitionAsync(targets.Count, isDiffUrl: false,
            PlaylistUrlAcquisitionConfirmationKind.ExternalPackages, scope, excludedRows).ConfigureAwait(true))
        {
            return;
        }

        if (playlistUrlShutdownCancellation.IsCancellationRequested) { return; }
        PlaylistCollectionAdmission admission = AdmitPlaylistCollection(library, checkOnly: false);
        if (!await AcceptPlaylistCollectionStatusAsync(admission.Status).ConfigureAwait(true)) { return; }

        IPlaylistCollectionInstallSession install = admission.Session
            ?? throw new InvalidOperationException("Playlist collection admission returned no session.");
        using CancellationTokenSource cancellation = BeginPlaylistUrlAcquisition(targets.Count,
            string.Empty, PlaylistUrlAcquisitionKind.ExternalPackageLookup);
        PlaylistCollectionExecution execution;
        try
        {
            execution = await Task.Run(() => RunPlaylistCollectionWithSessionAsync(targets, options, install, cancellation))
                .ConfigureAwait(true);
        }
        finally
        {
            if (cancellation != null) { EndPlaylistUrlAcquisition(cancellation); }
        }
        if (!playlistUrlShutdownCancellation.IsCancellationRequested && execution.Result is PlaylistCollectionResult result)
        {
            await ShowPlaylistCollectionSummaryAsync(result, hasOperationFailure: execution.Failure != null).ConfigureAwait(true);
        }
        if (execution.Failure != null) { ExceptionDispatchInfo.Throw(execution.Failure); }
    }

    private Task ShowPlaylistCollectionSummaryAsync(PlaylistCollectionResult result, bool hasOperationFailure)
    {
        PlaylistCollectionMissingBreakdown missing = result.Missing;
        int additional = result.AdditionalInstalled + result.AdditionalPending;
        bool hasSuccess = result.AlreadyOwned + result.Installed + result.Pending + additional > 0;
        if (hasOperationFailure && !hasSuccess && missing.Total == 0 && result.Canceled == 0 && !result.InstallFailed)
        {
            return Task.CompletedTask;
        }

        var lines = new List<string>
        {
            string.Format(Resources.Msg_PlaylistCollectionResultCounts,
                result.Total, result.AlreadyOwned, result.Installed, result.Pending, missing.Total, result.Canceled)
        };
        if (additional > 0)
        {
            lines.Add(string.Format(Resources.Msg_PlaylistCollectionResultAdditional, result.AdditionalInstalled, result.AdditionalPending));
        }
        if (missing.Total > 0)
        {
            lines.Add(string.Format(Resources.Msg_PlaylistCollectionResultMissing,
                missing.NoCandidate, missing.SizeLimit, missing.Unavailable, missing.Content, missing.UnsupportedScheme));
        }
        if (result.StoppedHosts.Count > 0)
        {
            lines.Add(string.Format(Resources.Msg_PlaylistCollectionResultStoppedHosts, string.Join(", ", result.StoppedHosts)));
        }
        if (result.InstallFailed) { lines.Add(Resources.Msg_PlaylistCollectionResultInstallFailed); }

        return ShowPlaylistUrlAcquisitionSummaryAsync(string.Join(Environment.NewLine, lines), hasSuccess);
    }

    private Task<bool> CanConfirmPlaylistCollectionAsync(BMSLibrary library)
        => AcceptPlaylistCollectionStatusAsync(AdmitPlaylistCollection(library, checkOnly: true).Status);

    private PlaylistCollectionAdmission AdmitPlaylistCollection(BMSLibrary library, bool checkOnly)
        => playlistCollectionAdmission?.Invoke(library, checkOnly) ?? (library == null
            ? new(PlaylistCollectionAdmissionStatus.Unavailable)
            : throw new InvalidOperationException("Playlist collection install session is not composed."));

    private async Task<bool> AcceptPlaylistCollectionStatusAsync(PlaylistCollectionAdmissionStatus status)
    {
        if (status == PlaylistCollectionAdmissionStatus.Busy && !playlistUrlShutdownCancellation.IsCancellationRequested)
        {
            await ShowPlaylistUrlAcquisitionNotificationAsync(PlaylistUrlAcquisitionNotificationKind.CollectionBusy).ConfigureAwait(true);
        }
        return status == PlaylistCollectionAdmissionStatus.Ready;
    }

    private async Task<PlaylistCollectionExecution> RunPlaylistCollectionWithSessionAsync(IReadOnlyList<PlaylistCollectionTarget> targets,
        PlaylistUrlAcquisitionOptionsSnapshot options, IPlaylistCollectionInstallSession install, CancellationTokenSource cancellation)
    {
        var execution = new PlaylistCollectionExecution(null, null);
        try
        {
            if (cancellation != null)
            {
                UpdatePlaylistUrlDownloadStatus(true, targets.Count, 0, string.Empty, PlaylistUrlAcquisitionKind.ExternalPackageLookup);
                if (await install.PrepareAsync(cancellation.Token).ConfigureAwait(false))
                {
                    var workflow = new PlaylistCollectionWorkflow(playlistUrlAcquisitionWorkflow, playlistExternalPackageLookupService,
                        install, options, progress => UpdatePlaylistCollectionStatus(cancellation, progress));
                    execution = await workflow.RunAsync(targets, cancellation.Token, playlistUrlShutdownCancellation.Token).ConfigureAwait(false);
                }
                else if (cancellation.IsCancellationRequested)
                {
                    execution = new(new PlaylistCollectionResult(targets.Count, 0, 0, 0, targets.Count, 0, 0, default, [], false), null);
                }
            }
        }
        catch (Exception failure) { execution = new PlaylistCollectionExecution(null, failure); }

        try { install.Dispose(); }
        catch (Exception cleanupFailure)
        {
            Exception failure = execution.Failure == null
                ? cleanupFailure
                : new AggregateException(execution.Failure, cleanupFailure);
            execution = execution with { Failure = failure };
        }
        return execution;
    }

    private void UpdatePlaylistCollectionStatus(CancellationTokenSource cancellation, PlaylistCollectionProgress progress)
    {
        lock (playlistUrlAcquisitionSync)
        {
            if (!ReferenceEquals(cancellation, playlistUrlAcquisitionCancellation) || progress.Revision <= playlistCollectionProgressRevision)
            {
                return;
            }
            playlistCollectionProgressRevision = progress.Revision;
            playlistCollectionActivities = progress.Activities;
            playlistCollectionFinalizing = progress.IsFinalizing;
            UpdatePlaylistUrlDownloadStatus(true, playlistUrlAcquisitionTotalCount, progress.Completed,
                string.Empty, PlaylistUrlAcquisitionKind.ExternalPackageLookup);
        }
    }

    /// <summary>取消可能な段階にある現在の取得を取り消します。</summary>
    internal void CancelPlaylistUrlDownload() => CancelPlaylistUrlDownloadCore(null);

    /// <summary>表示した取得と現在の取得が一致し、取消可能な場合に取り消します。</summary>
    internal void CancelPlaylistUrlDownload(long executionId) => CancelPlaylistUrlDownloadCore(executionId);

    private void CancelPlaylistUrlDownloadCore(long? executionId)
    {
        lock (playlistUrlAcquisitionSync)
        {
            CancellationTokenSource cancellation = playlistUrlAcquisitionCancellation;
            if ((executionId.HasValue && executionId.Value != playlistUrlAcquisitionExecutionId)
                || !CanCancelPlaylistUrlDownload()) { return; }
            cancellation.Cancel();
            playlistUrlAcquisitionWorkflow.LogDownload(
                "playlist_url_download cancel_requested completed="
                    + playlistUrlAcquisitionCompletedCount
                    + " total="
                    + playlistUrlAcquisitionTotalCount
                    + " current="
                    + PlaylistUrlAcquisitionWorkflow.SanitizeDownloadLogValue(playlistUrlAcquisitionCurrentDisplayName));
            UpdatePlaylistUrlDownloadStatus(
                true,
                playlistUrlAcquisitionTotalCount,
                playlistUrlAcquisitionCompletedCount,
                playlistUrlAcquisitionCurrentDisplayName,
                kind: playlistUrlAcquisitionKind);
        }
    }

    // 手動取得は全件確定で、自動収集は最終受付で取消を閉じ、表示と要求に同じ状態を使います。
    private bool CanCancelPlaylistUrlDownload() => playlistUrlAcquisitionCancellation?.IsCancellationRequested == false
        && (playlistUrlAcquisitionKind == PlaylistUrlAcquisitionKind.ExternalPackageLookup
            ? !playlistCollectionFinalizing
            : playlistUrlAcquisitionCompletedCount < playlistUrlAcquisitionTotalCount);

    private CancellationTokenSource BeginPlaylistUrlAcquisition(int totalCount, string currentDisplayName, PlaylistUrlAcquisitionKind kind)
    {
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(playlistUrlShutdownCancellation.Token);
        lock (playlistUrlAcquisitionSync)
        {
            if (playlistUrlShutdownCancellation.IsCancellationRequested)
            {
                cancellation.Dispose();
                return null;
            }
            playlistUrlAcquisitionTotalCount = Math.Max(0, totalCount);
            playlistUrlAcquisitionCompletedCount = 0;
            playlistUrlAcquisitionCurrentDisplayName = currentDisplayName ?? string.Empty;
            playlistUrlAcquisitionKind = kind;
            playlistCollectionProgressRevision = 0;
            playlistCollectionFinalizing = false;
            playlistCollectionActivities = [];
            playlistUrlAcquisitionExecutionId++;
            playlistUrlAcquisitionCancellation = cancellation;
            return cancellation;
        }
    }

    // 回収失敗で取得・導入・公開の失敗を隠さず、両方の原因を保持する。
    private void EndPlaylistUrlAcquisition(CancellationTokenSource cancellation)
    {
        lock (playlistUrlAcquisitionSync)
        {
            if (!ReferenceEquals(playlistUrlAcquisitionCancellation, cancellation)) { return; }
            playlistCollectionActivities = [];
            playlistUrlAcquisitionCancellation = null;
            UpdatePlaylistUrlDownloadStatus(false, 0, 0, string.Empty, PlaylistUrlAcquisitionKind.UrlDownload);
        }
    }

    private void UpdatePlaylistUrlDownloadStatus(
        bool isActive,
        int totalCount,
        int completedCount,
        string currentDisplayName,
        PlaylistUrlAcquisitionKind kind)
    {
        lock (playlistUrlAcquisitionSync)
        {
            if (isActive)
            {
                playlistUrlAcquisitionTotalCount = Math.Max(0, totalCount);
                playlistUrlAcquisitionCompletedCount = Math.Max(0, completedCount);
                playlistUrlAcquisitionCurrentDisplayName = currentDisplayName ?? string.Empty;
                playlistUrlAcquisitionKind = kind;
            }
            else
            {
                playlistUrlAcquisitionTotalCount = 0;
                playlistUrlAcquisitionCompletedCount = 0;
                playlistUrlAcquisitionCurrentDisplayName = string.Empty;
                playlistUrlAcquisitionKind = PlaylistUrlAcquisitionKind.UrlDownload;
            }
            PublishPlaylistProgressEvent(
                PlaylistUrlDownloadStatusChanged,
                new PlaylistUrlDownloadStatusSnapshot(
                    isActive,
                    totalCount,
                    completedCount,
                    currentDisplayName,
                    CanCancelPlaylistUrlDownload(),
                    kind,
                    playlistCollectionActivities,
                    playlistUrlAcquisitionExecutionId));
        }
    }

    private PlaylistUrlAcquisitionOptionsSnapshot GetPlaylistUrlAcquisitionOptions()
    {
        return playlistUrlAcquisitionOptionsProvider();
    }

    private async Task<bool> ConfirmPlaylistUrlAcquisitionAsync(
        int targetCount,
        bool isDiffUrl,
        PlaylistUrlAcquisitionConfirmationKind kind,
        string scope,
        int excludedRows = 0)
    {
        string message;
        scope ??= BeMusicSeeker.Properties.Resources.Playlist_acquisition_scope_selected_rows;
        if (kind == PlaylistUrlAcquisitionConfirmationKind.ExternalPackages)
        {
            message = string.Format(
                BeMusicSeeker.Properties.Resources.Confirm_SelectedPlaylistExternalPackageLookup,
                targetCount,
                scope);
            message = AppendCollectionExcludedRows(message, excludedRows);
        }
        else
        {
            string urlKind = isDiffUrl
                ? BeMusicSeeker.Properties.Resources.Diff_URL
                : BeMusicSeeker.Properties.Resources.Original_URL;
            message = string.Format(
                BeMusicSeeker.Properties.Resources.Confirm_SelectedPlaylistUrlDownload,
                targetCount,
                urlKind,
                scope);
        }

        string warningMessage = targetCount >= PlaylistUrlDownloadLargeSelectionWarningThreshold
            ? string.Format(BeMusicSeeker.Properties.Resources.Warn_PlaylistAcquisitionLargeSelection,
                PlaylistUrlDownloadLargeSelectionWarningThreshold)
            : null;
        CancellationToken confirmationToken = playlistUrlShutdownCancellation.Token;
        UiDialogResult result = await playlistWorkspaceDialogService.ConfirmAsync(
            UiConfirmationRequest.CreateDefault(
                message,
                BeMusicSeeker.Properties.Resources.Confirm,
                warningMessage), confirmationToken)
            .ConfigureAwait(true);
        if (confirmationToken.IsCancellationRequested) { return false; }
        return ToPlaylistUrlConfirmationDecision(
            result,
            kind == PlaylistUrlAcquisitionConfirmationKind.ExternalPackages
                ? "Playlist URL external package lookup confirmation"
                : "Playlist URL download confirmation");
    }

    private static string AppendCollectionExcludedRows(string message, int excludedRows)
        => excludedRows > 0
            ? message + Environment.NewLine + string.Format(BeMusicSeeker.Properties.Resources.Msg_PlaylistCollectionExcludedRows, excludedRows)
            : message;

    private async Task ShowPlaylistUrlAcquisitionNotificationAsync(
        PlaylistUrlAcquisitionNotificationKind kind, int excludedRows = 0, CancellationToken cancellationToken = default)
    {
        try
        {
            string message = kind switch
            {
                PlaylistUrlAcquisitionNotificationKind.SelectedUrlsNoTargets
                    => BeMusicSeeker.Properties.Resources.Warn_SelectedPlaylistUrlDownloadNoTargets,
                PlaylistUrlAcquisitionNotificationKind.ExternalPackagesNoTargets
                    => BeMusicSeeker.Properties.Resources.Warn_SelectedPlaylistExternalPackageLookupNoTargets,
                PlaylistUrlAcquisitionNotificationKind.UnownedDiffsNoTargets
                    => BeMusicSeeker.Properties.Resources.Warn_UnownedPlaylistDiffsNoTargets,
                PlaylistUrlAcquisitionNotificationKind.UnownedExternalPackagesNoTargets
                    => AppendCollectionExcludedRows(BeMusicSeeker.Properties.Resources.Warn_UnownedPlaylistCollectionNoTargets, excludedRows),
                PlaylistUrlAcquisitionNotificationKind.ExternalPackagesNoSources
                    => BeMusicSeeker.Properties.Resources.Warn_PlaylistCollectionNoSources,
                PlaylistUrlAcquisitionNotificationKind.InstallUnavailable
                    => BeMusicSeeker.Properties.Resources.Warn_PackageInstallUnavailable,
                PlaylistUrlAcquisitionNotificationKind.CollectionBusy
                    => BeMusicSeeker.Properties.Resources.Warn_LibraryOperationBusy,
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
            };
            UiDialogResult result = await playlistWorkspaceDialogService.ShowMessageAsync(
                UiMessageRequest.CreateWarning(
                    message,
                    BeMusicSeeker.Properties.Resources.Warning), cancellationToken)
                .ConfigureAwait(true);
            ThrowIfPlaylistUrlDialogNotShown(result, "Playlist URL acquisition notification");
        }
        catch (OperationCanceledException failure) when (cancellationToken.IsCancellationRequested
            && failure.CancellationToken == cancellationToken)
        { }
        catch (Exception failure)
        {
            TryLogPlaylistDropSecondaryFailure(failure, "playlist_url_acquisition_notification_failed");
        }
    }

    private async Task ShowPlaylistUrlAcquisitionSummaryAsync(string message, bool hasSuccess)
    {
        try
        {
            UiDialogResult result = await playlistWorkspaceDialogService.ShowMessageAsync(
                UiMessageRequest.CreateInformation(
                    message,
                    BeMusicSeeker.Properties.Resources.Information,
                    hasSuccess))
                .ConfigureAwait(true);
            ThrowIfPlaylistUrlDialogNotShown(result, "Playlist URL acquisition summary");
        }
        catch (Exception failure)
        {
            TryLogPlaylistDropSecondaryFailure(failure, "playlist_url_acquisition_summary_failed");
        }
    }

    private static bool ToPlaylistUrlConfirmationDecision(UiDialogResult result, string routeName)
    {
        if (result == null)
        {
            throw new InvalidOperationException(routeName + " returned no dialog result.");
        }
        return result.Status switch
        {
            UiDialogStatus.Accepted => true,
            UiDialogStatus.Rejected or UiDialogStatus.CancelledByUser => false,
            UiDialogStatus.ClosedByUser => result.IsPositive,
            _ => throw CreatePlaylistUrlDialogDisplayException(routeName, result)
        };
    }

    private static void ThrowIfPlaylistUrlDialogNotShown(UiDialogResult result, string routeName)
    {
        if (result == null)
        {
            throw new InvalidOperationException(routeName + " returned no dialog result.");
        }
        if (result.Status is UiDialogStatus.Accepted or UiDialogStatus.CancelledByUser or UiDialogStatus.ClosedByUser)
        {
            return;
        }
        throw CreatePlaylistUrlDialogDisplayException(routeName, result);
    }

    private static InvalidOperationException CreatePlaylistUrlDialogDisplayException(
        string routeName,
        UiDialogResult result)
    {
        return new InvalidOperationException(
            routeName + " could not be displayed (" + result.Status + ").",
            result.Exception);
    }

    private async Task QueuePlaylistUrlInstallRequestAsync(DroppedInstallBatchRequest request, List<Exception> cleanupFailures)
    {
        bool accepted = false;
        Exception operationFailure = null;
        try
        {
            accepted = playlistUrlInstallSink(request);
            if (!accepted)
            {
                await ShowPlaylistUrlAcquisitionNotificationAsync(PlaylistUrlAcquisitionNotificationKind.InstallUnavailable).ConfigureAwait(true);
                return;
            }
            await playlistUrlInstallCompletionProvider().ConfigureAwait(false);
            await playlistUrlAcquisitionPresentationScheduler(() => PlaylistUrlInstallTreeExpansionRequested?.Invoke()).ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            operationFailure = exception;
            throw;
        }
        finally
        {
            if (!accepted)
            {
                // 拒否時のownerによる回収と受理前故障を、同じ要求の一回限りの処分へ集約します。
                await Task.Run(request.TryAbandonUnconsumedSources).ConfigureAwait(false);
                await request.WaitForDispositionAsync().ConfigureAwait(false);
            }
            // 受理後は待ち行列の実idleまで待った結果だけを確認し、導入へ移した入力を削除しません。
            if (cleanupFailures.Count > 0)
            {
                if (operationFailure != null) { cleanupFailures.Insert(0, operationFailure); }
                throw new AggregateException(cleanupFailures);
            }
        }

    }

}
