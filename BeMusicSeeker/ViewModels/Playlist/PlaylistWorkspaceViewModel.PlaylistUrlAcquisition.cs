using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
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
        IReadOnlyList<PlaylistCollectionActivity> activities = null)
    {
        IsActive = isActive;
        TotalCount = isActive ? Math.Max(0, totalCount) : 0;
        CompletedCount = isActive ? Math.Max(0, completedCount) : 0;
        CurrentDisplayName = isActive ? currentDisplayName ?? string.Empty : string.Empty;
        CanCancel = isActive && canCancel;
        Kind = kind;
        Activities = isActive && kind == PlaylistUrlAcquisitionKind.ExternalPackageLookup && activities is { Count: > 0 }
            ? Array.AsReadOnly(activities.ToArray()) : [];
    }

    internal bool IsActive { get; }

    internal int TotalCount { get; }

    internal int CompletedCount { get; }

    internal string CurrentDisplayName { get; }

    internal bool CanCancel { get; }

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
        SelectedUrlsBlockedByInstallQueue,
        ExternalPackagesNoTargets,
        InstallUnavailable
    }

    private readonly object playlistUrlAcquisitionSync = new();

    private readonly Func<Action, Task> playlistUrlAcquisitionPresentationScheduler;


    private readonly Func<DroppedInstallBatchRequest, bool> playlistUrlInstallSink;

    private readonly Action<Uri> playlistUrlBrowserOpenSink;

    private readonly Func<BMSLibrary, IPlaylistCollectionInstallSession> playlistCollectionInstallSessionFactory;

    private long playlistCollectionProgressRevision;

    private IReadOnlyList<PlaylistCollectionActivity> playlistCollectionActivities = [];

    internal event Action PlaylistUrlInstallTreeExpansionRequested;

    private int playlistUrlAcquisitionRunning;

    private CancellationTokenSource playlistUrlAcquisitionCancellation;

    private readonly CancellationTokenSource playlistUrlShutdownCancellation = new();

    private readonly HashSet<Task> playlistUrlTasks = [];

    /// <summary>表示終了後の導入引渡しと未受理入力の回収も含め、新規取得を閉じ全要求を取り消します。</summary>
    internal void RequestPlaylistUrlShutdown()
    {
        lock (playlistUrlAcquisitionSync)
        {
            playlistUrlShutdownCancellation.Cancel();
            if (playlistUrlAcquisitionRunning != 0 && playlistUrlAcquisitionKind == PlaylistUrlAcquisitionKind.ExternalPackageLookup)
            {
                UpdatePlaylistUrlDownloadStatus(true, playlistUrlAcquisitionTotalCount, playlistUrlAcquisitionCompletedCount,
                    string.Empty, canCancel: false, playlistUrlAcquisitionKind);
            }
        }
    }

    /// <summary>終了時に受理済みの全URL操作の実終端を待ちます。取得表示の終了は完了として扱いません。</summary>
    internal Task WaitForPlaylistUrlIdleAsync()
    {
        lock (playlistUrlAcquisitionSync) { return Task.WhenAll(playlistUrlTasks); }
    }

    private Task TrackPlaylistUrlTask(Func<Task> operation)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (playlistUrlAcquisitionSync)
        {
            if (playlistUrlShutdownCancellation.IsCancellationRequested) { return Task.CompletedTask; }
            playlistUrlTasks.Add(completion.Task);
        }
        _ = CompletePlaylistUrlTaskAsync(operation, completion);
        return completion.Task;
    }

    private async Task CompletePlaylistUrlTaskAsync(Func<Task> operation, TaskCompletionSource completion)
    {
        try { await operation().ConfigureAwait(false); completion.TrySetResult(); }
        catch (OperationCanceledException exception) { completion.TrySetCanceled(exception.CancellationToken); }
        catch (Exception exception) { completion.TrySetException(exception); }
        finally { lock (playlistUrlAcquisitionSync) { playlistUrlTasks.Remove(completion.Task); } }
    }

    private int playlistUrlAcquisitionTotalCount;

    private int playlistUrlAcquisitionCompletedCount;

    private string playlistUrlAcquisitionCurrentDisplayName = string.Empty;

    private PlaylistUrlAcquisitionKind playlistUrlAcquisitionKind;

    internal event EventHandler<PlaylistUrlDownloadStatusSnapshot> PlaylistUrlDownloadStatusChanged;

    internal bool IsPlaylistUrlDownloadRunning
    {
        get
        {
            lock (playlistUrlAcquisitionSync)
            {
                return playlistUrlAcquisitionRunning != 0;
            }
        }
    }

    /// <summary>右クリック時の有効行を固定し、単体は元URLをブラウザーへ、複数行は確認付き一括取得へ渡します。</summary>
    /// <param name="rows">選択順の有効行。空の場合は何もしません。</param>
    /// <param name="isDiffUrl">差分URLを使う場合はtrue。</param>
    /// <returns>ブラウザー配送または一括取得の終端まで待つTask。</returns>
    internal Task RunPlaylistUrlActionAsync(IEnumerable<object> rows, bool isDiffUrl)
    {
        if (IsPlaylistUrlDownloadRunning)
        {
            return Task.CompletedTask;
        }
        List<object> rowSnapshot = [.. (rows ?? []).Where(row => row != null)];
        if (rowSnapshot.Count <= 1)
        {
            Uri url = rowSnapshot.Count == 0
                ? null
                : isDiffUrl
                    ? GridRowResolver.GetUrlDiff(rowSnapshot[0])
                    : GridRowResolver.GetUrl(rowSnapshot[0]);
            return OpenPlaylistUrlInBrowserAsync(url);
        }
        return RunPlaylistUrlBatchAsync(
            PlaylistContextMenuTargetResolver.BuildPlaylistUrlTargets(rowSnapshot, isDiffUrl),
            isDiffUrl);
    }

    /// <summary>選択行のMD5とURLを固定し、確認後に収集から導入・回収の終端まで待ちます。</summary>
    internal Task RunPlaylistExternalPackageLookupAsync(IEnumerable<object> rows)
    {
        List<PlaylistCollectionTarget> targets = PlaylistContextMenuTargetResolver.BuildPlaylistCollectionTargets(rows);
        return TrackPlaylistUrlTask(() => RunPlaylistCollectionAsync(targets));
    }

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
        bool isDownloadRunning = IsPlaylistUrlDownloadRunning;
        bool canOpenUrl = isBulkContext
            ? !isDownloadRunning
                && PlaylistContextMenuTargetResolver.BuildPlaylistUrlTargets(rowSnapshot, isDiffUrl: false).Count > 0
            : !isDownloadRunning
                && GridRowResolver.GetUrl(contextRow) is Uri url
                && url.IsAbsoluteUri;
        bool canOpenDiffUrl = isBulkContext
            ? !isDownloadRunning
                && PlaylistContextMenuTargetResolver.BuildPlaylistUrlTargets(rowSnapshot, isDiffUrl: true).Count > 0
            : !isDownloadRunning
                && GridRowResolver.GetUrlDiff(contextRow) is Uri diffUrl
                && diffUrl.IsAbsoluteUri;
        bool canFindExternalPackage = !isDownloadRunning
            && rowSnapshot.Any(row => !string.IsNullOrWhiteSpace(GridRowResolver.GetPlaylistExternalPackageLookupMd5(row)));

        return new PlaylistUrlContextMenuAvailability(
            isPlaylistContext,
            isBulkContext,
            canOpenUrl,
            canOpenDiffUrl,
            canFindExternalPackage);
    }

    /// <summary>URLセルの単体クリックとして、自動導入条件に応じた取得またはブラウザー配送を行います。</summary>
    /// <param name="url">セルの元URL。</param>
    /// <returns>取得・導入引渡しまたはブラウザー配送の終端まで待つTask。</returns>
    internal Task RunSinglePlaylistUrlAsync(Uri url)
    {
        if (url == null || !url.IsAbsoluteUri || IsPlaylistUrlDownloadRunning)
        {
            return Task.CompletedTask;
        }

        return TrackPlaylistUrlTask(() => RunSinglePlaylistUrlCoreAsync(url));
    }

    private async Task RunSinglePlaylistUrlCoreAsync(Uri url)
    {
        if (url == null || !url.IsAbsoluteUri)
        {
            return;
        }
        if (!PlaylistUrlAcquisitionWorkflow.IsHttpOrHttpsUri(url))
        {
            return;
        }
        Uri normalizedUrl = PlaylistUrlAcquisitionWorkflow.NormalizeDownloadUri(url);
        CancellationToken requestCancellation = playlistUrlShutdownCancellation.Token;
        if (!PlaylistUrlAcquisitionWorkflow.IsHttpOrHttpsUri(normalizedUrl))
        {
            return;
        }
        PlaylistUrlAcquisitionOptionsSnapshot options = GetPlaylistUrlAcquisitionOptions();
        if (options.ShouldAutoInstall)
        {
            using CancellationTokenSource cancellation = BeginPlaylistUrlAcquisition(1, url.ToString(), PlaylistUrlAcquisitionKind.UrlDownload);
            if (cancellation == null) { return; }
            requestCancellation = cancellation.Token;
            PlaylistUrlDownloadResult result = await DownloadSinglePlaylistUrlCandidateWithStatusAsync(url, cancellation, options).ConfigureAwait(false);
            if (result.Kind == PlaylistUrlDownloadResultKind.Downloaded
                && playlistUrlAcquisitionWorkflow.IsStagedFileReady(result.FilePath))
            {
                // 取得成功後の導入拒否は、URL 解決失敗によるブラウザ fallback とは別の終端。
                await QueuePlaylistUrlInstallPathsAsync([result.FilePath]).ConfigureAwait(true);
                return;
            }
            if (result.Kind == PlaylistUrlDownloadResultKind.BlockedBySizeLimit)
            {
                return;
            }
            if (result.Kind == PlaylistUrlDownloadResultKind.Failed
                && result.IsUnsupportedScheme)
            {
                return;
            }
        }

        await OpenPlaylistUrlInBrowserAsync(url, requestCancellation).ConfigureAwait(true);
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

    internal Task RunPlaylistUrlBatchAsync(IEnumerable<Uri> urls, bool isDiffUrl)
        => TrackPlaylistUrlTask(() => RunPlaylistUrlBatchCoreAsync(urls, isDiffUrl));

    private async Task RunPlaylistUrlBatchCoreAsync(IEnumerable<Uri> urls, bool isDiffUrl)
    {
        if (IsPlaylistUrlDownloadRunning)
        {
            return;
        }
        List<Uri> targets = [.. (urls ?? []).Where(url => url != null && url.IsAbsoluteUri)];
        if (targets.Count == 0)
        {
            await ShowPlaylistUrlAcquisitionNotificationAsync(
                PlaylistUrlAcquisitionNotificationKind.SelectedUrlsNoTargets);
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
            PlaylistUrlAcquisitionConfirmationKind.SelectedUrls))
        {
            return;
        }

        var downloadedPaths = new List<string>();
        var downloadedKeys = new HashSet<string>(StringComparer.Ordinal);
        int browserFallbackCount = 0;
        int blockedBySizeLimitCount = 0;
        int duplicateCount = 0;
        int failedCount = 0;
        int canceledCount = 0;
        using CancellationTokenSource cancellation = BeginPlaylistUrlAcquisition(targets.Count, string.Empty, PlaylistUrlAcquisitionKind.UrlDownload);
        if (cancellation == null)
        {
            return;
        }
        // 取得の開始時に設定値を捕捉し、途中で設定が変わっても全対象へ同じ値を使う。
        PlaylistUrlAcquisitionOptionsSnapshot options = GetPlaylistUrlAcquisitionOptions();
        try
        {
            for (int i = 0; i < targets.Count; i++)
            {
                if (cancellation.IsCancellationRequested)
                {
                    canceledCount = targets.Count - i;
                    break;
                }
                Uri target = targets[i];
                UpdatePlaylistUrlDownloadStatus(
                    true,
                    targets.Count,
                    i,
                    target.ToString(),
                    canCancel: true,
                    kind: PlaylistUrlAcquisitionKind.UrlDownload);
                PlaylistUrlDownloadResult result;
                try
                {
                    result = await playlistUrlAcquisitionWorkflow.DownloadCandidateAsync(
                        target,
                        downloadedKeys,
                        cancellationToken: cancellation.Token,
                        options: options).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    canceledCount = targets.Count - i;
                    break;
                }
                switch (result.Kind)
                {
                    case PlaylistUrlDownloadResultKind.Downloaded when playlistUrlAcquisitionWorkflow.IsStagedFileReady(result.FilePath):
                        downloadedPaths.Add(result.FilePath);
                        break;
                    case PlaylistUrlDownloadResultKind.BlockedBySizeLimit:
                        blockedBySizeLimitCount++;
                        break;
                    case PlaylistUrlDownloadResultKind.Duplicate:
                        duplicateCount++;
                        break;
                    case PlaylistUrlDownloadResultKind.Failed:
                        failedCount++;
                        break;
                    default:
                        browserFallbackCount++;
                        break;
                }
                UpdatePlaylistUrlDownloadStatus(true, targets.Count, i + 1, target.ToString(), !cancellation.IsCancellationRequested, PlaylistUrlAcquisitionKind.UrlDownload);
                if (cancellation.IsCancellationRequested)
                {
                    canceledCount = targets.Count - i - 1;
                    break;
                }
            }
        }
        catch (Exception exception)
        {
            await ReclaimPlaylistUrlInputsAsync(downloadedPaths, exception).ConfigureAwait(false);
            throw;
        }
        finally
        {
            EndPlaylistUrlAcquisition(cancellation);
        }

        await QueuePlaylistUrlInstallPathsAsync(downloadedPaths).ConfigureAwait(true);
        await ShowPlaylistUrlAcquisitionSummaryAsync(string.Format(
            BeMusicSeeker.Properties.Resources.Msg_SelectedPlaylistUrlDownloadResult,
            targets.Count,
            downloadedPaths.Count,
            browserFallbackCount,
            blockedBySizeLimitCount,
            duplicateCount,
            failedCount,
            canceledCount), downloadedPaths.Count > 0).ConfigureAwait(true);
    }

    private async Task RunPlaylistCollectionAsync(IReadOnlyList<PlaylistCollectionTarget> targets)
    {
        if (IsPlaylistUrlDownloadRunning) { return; }
        if (targets.Count == 0)
        {
            await ShowPlaylistUrlAcquisitionNotificationAsync(PlaylistUrlAcquisitionNotificationKind.ExternalPackagesNoTargets).ConfigureAwait(true);
            return;
        }
        if (!await ConfirmPlaylistUrlAcquisitionAsync(targets.Count, isDiffUrl: false,
            PlaylistUrlAcquisitionConfirmationKind.ExternalPackages).ConfigureAwait(true))
        {
            return;
        }

        using CancellationTokenSource cancellation = BeginPlaylistUrlAcquisition(targets.Count,
            string.Empty, PlaylistUrlAcquisitionKind.ExternalPackageLookup);
        if (cancellation == null) { return; }
        PlaylistCollectionExecution execution;
        try
        {
            PlaylistUrlAcquisitionOptionsSnapshot options = GetPlaylistUrlAcquisitionOptions();
            UpdatePlaylistUrlDownloadStatus(true, targets.Count, 0, string.Empty, true, PlaylistUrlAcquisitionKind.ExternalPackageLookup);
            BMSLibrary library = getPlaylistLibrary();
            execution = await Task.Run(() => RunPlaylistCollectionWithSessionAsync(targets, options, library, cancellation))
                .ConfigureAwait(true);
        }
        finally
        {
            EndPlaylistUrlAcquisition(cancellation);
        }
        if (!playlistUrlShutdownCancellation.IsCancellationRequested && execution.Result is PlaylistCollectionResult result)
        {
            if (result.Busy)
            {
                await ShowPlaylistUrlAcquisitionNotificationAsync(PlaylistUrlAcquisitionNotificationKind.InstallUnavailable).ConfigureAwait(true);
            }
            if (execution.Failure == null || result.AlreadyOwned + result.Installed + result.Pending + result.Canceled > 0)
            {
                await ShowPlaylistUrlAcquisitionSummaryAsync(string.Format(
                    BeMusicSeeker.Properties.Resources.Msg_PlaylistCollectionResult,
                    result.Total, result.AlreadyOwned, result.Installed, result.Pending, result.Missing, result.Canceled),
                    true).ConfigureAwait(true);
            }
        }
        if (execution.Failure != null) { ExceptionDispatchInfo.Throw(execution.Failure); }
    }

    private async Task<PlaylistCollectionExecution> RunPlaylistCollectionWithSessionAsync(IReadOnlyList<PlaylistCollectionTarget> targets,
        PlaylistUrlAcquisitionOptionsSnapshot options, BMSLibrary library, CancellationTokenSource cancellation)
    {
        if (cancellation.IsCancellationRequested)
        {
            return new PlaylistCollectionExecution(new PlaylistCollectionResult(targets.Count, 0, 0, 0, 0, targets.Count, false), null);
        }
        IPlaylistCollectionInstallSession install = playlistCollectionInstallSessionFactory?.Invoke(library)
            ?? throw new InvalidOperationException("Playlist collection install session is not composed.");
        PlaylistCollectionExecution execution;
        try
        {
            var workflow = new PlaylistCollectionWorkflow(playlistUrlAcquisitionWorkflow, playlistExternalPackageLookupService,
                install, options, progress => UpdatePlaylistCollectionStatus(cancellation, progress));
            execution = await workflow.RunAsync(targets, cancellation.Token).ConfigureAwait(false);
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
            UpdatePlaylistUrlDownloadStatus(true, playlistUrlAcquisitionTotalCount, progress.Completed,
                string.Empty, !cancellation.IsCancellationRequested, PlaylistUrlAcquisitionKind.ExternalPackageLookup);
        }
    }

    internal void CancelPlaylistUrlDownload()
    {
        lock (playlistUrlAcquisitionSync)
        {
            CancellationTokenSource cancellation = playlistUrlAcquisitionCancellation;
            if (playlistUrlAcquisitionRunning == 0
                || cancellation == null
                || cancellation.IsCancellationRequested)
            {
                return;
            }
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
                canCancel: false,
                kind: playlistUrlAcquisitionKind);
        }
    }

    private async Task<PlaylistUrlDownloadResult> DownloadSinglePlaylistUrlCandidateWithStatusAsync(Uri url, CancellationTokenSource cancellation, PlaylistUrlAcquisitionOptionsSnapshot options)
    {
        string displayName = url?.ToString() ?? string.Empty;
        PlaylistUrlDownloadResult result = null;
        try
        {
            UpdatePlaylistUrlDownloadStatus(true, 1, 0, displayName, canCancel: true, kind: PlaylistUrlAcquisitionKind.UrlDownload);
            result = await playlistUrlAcquisitionWorkflow.DownloadCandidateAsync(url, cancellationToken: cancellation.Token, options: options).ConfigureAwait(false);
            cancellation.Token.ThrowIfCancellationRequested();
            UpdatePlaylistUrlDownloadStatus(true, 1, 1, displayName, canCancel: false, kind: PlaylistUrlAcquisitionKind.UrlDownload);
            return result;
        }
        catch (Exception exception)
        {
            if (result?.Kind == PlaylistUrlDownloadResultKind.Downloaded)
            {
                await ReclaimPlaylistUrlInputsAsync([result.FilePath], exception).ConfigureAwait(false);
            }
            throw;
        }
        finally
        {
            EndPlaylistUrlAcquisition(cancellation);
        }
    }

    private CancellationTokenSource BeginPlaylistUrlAcquisition(int totalCount, string currentDisplayName, PlaylistUrlAcquisitionKind kind)
    {
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(playlistUrlShutdownCancellation.Token);
        lock (playlistUrlAcquisitionSync)
        {
            if (playlistUrlAcquisitionRunning != 0 || playlistUrlShutdownCancellation.IsCancellationRequested)
            {
                cancellation.Dispose();
                return null;
            }
            playlistUrlAcquisitionTotalCount = Math.Max(0, totalCount);
            playlistUrlAcquisitionCompletedCount = 0;
            playlistUrlAcquisitionCurrentDisplayName = currentDisplayName ?? string.Empty;
            playlistUrlAcquisitionKind = kind;
            playlistCollectionProgressRevision = 0;
            playlistCollectionActivities = [];
            playlistUrlAcquisitionCancellation = cancellation;
            playlistUrlAcquisitionRunning = 1;
            return cancellation;
        }
    }

    // 回収失敗で取得・導入・公開の失敗を隠さず、両方の原因を保持する。
    private async Task ReclaimPlaylistUrlInputsAsync(IReadOnlyList<string> paths, Exception operationFailure)
    {
        try
        {
            await playlistUrlAcquisitionWorkflow.ReclaimStagedFilesAsync(paths).ConfigureAwait(false);
        }
        catch (Exception cleanupFailure) when (operationFailure != null)
        {
            throw new AggregateException(operationFailure, cleanupFailure);
        }
    }

    private void EndPlaylistUrlAcquisition(CancellationTokenSource cancellation)
    {
        lock (playlistUrlAcquisitionSync)
        {
            if (!ReferenceEquals(playlistUrlAcquisitionCancellation, cancellation)) { return; }
            playlistCollectionActivities = [];
            playlistUrlAcquisitionCancellation = null;
            playlistUrlAcquisitionRunning = 0;
            UpdatePlaylistUrlDownloadStatus(false, 0, 0, string.Empty, canCancel: false, kind: PlaylistUrlAcquisitionKind.UrlDownload);
        }
    }

    private void UpdatePlaylistUrlDownloadStatus(
        bool isActive,
        int totalCount,
        int completedCount,
        string currentDisplayName,
        bool canCancel,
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
                    canCancel && playlistUrlAcquisitionCancellation?.IsCancellationRequested == false,
                    kind,
                    playlistCollectionActivities));
        }
    }

    private PlaylistUrlAcquisitionOptionsSnapshot GetPlaylistUrlAcquisitionOptions()
    {
        return playlistUrlAcquisitionOptionsProvider();
    }

    private async Task<bool> ConfirmPlaylistUrlAcquisitionAsync(
        int targetCount,
        bool isDiffUrl,
        PlaylistUrlAcquisitionConfirmationKind kind)
    {
        string message;
        string warningMessage = null;
        if (kind == PlaylistUrlAcquisitionConfirmationKind.ExternalPackages)
        {
            message = string.Format(
                BeMusicSeeker.Properties.Resources.Confirm_SelectedPlaylistExternalPackageLookup,
                targetCount);
            warningMessage = BeMusicSeeker.Properties.Resources.Warn_SelectedPlaylistExternalPackageLookup;
        }
        else
        {
            string urlKind = isDiffUrl
                ? BeMusicSeeker.Properties.Resources.Diff_URL
                : BeMusicSeeker.Properties.Resources.Original_URL;
            message = string.Format(
                BeMusicSeeker.Properties.Resources.Confirm_SelectedPlaylistUrlDownload,
                targetCount,
                urlKind);
            if (targetCount >= PlaylistUrlDownloadLargeSelectionWarningThreshold)
            {
                warningMessage = string.Format(
                    BeMusicSeeker.Properties.Resources.Warn_SelectedPlaylistUrlDownloadLargeSelection,
                    PlaylistUrlDownloadLargeSelectionWarningThreshold);
            }
        }

        CancellationToken confirmationToken = kind == PlaylistUrlAcquisitionConfirmationKind.ExternalPackages
            ? playlistUrlShutdownCancellation.Token : default;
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

    private async Task ShowPlaylistUrlAcquisitionNotificationAsync(
        PlaylistUrlAcquisitionNotificationKind kind)
    {
        try
        {
            string message = kind switch
            {
                PlaylistUrlAcquisitionNotificationKind.SelectedUrlsNoTargets
                    => BeMusicSeeker.Properties.Resources.Warn_SelectedPlaylistUrlDownloadNoTargets,
                PlaylistUrlAcquisitionNotificationKind.SelectedUrlsBlockedByInstallQueue
                    => BeMusicSeeker.Properties.Resources.Warn_SelectedPlaylistUrlDownloadBlockedByInstallQueue,
                PlaylistUrlAcquisitionNotificationKind.ExternalPackagesNoTargets
                    => BeMusicSeeker.Properties.Resources.Warn_SelectedPlaylistExternalPackageLookupNoTargets,
                PlaylistUrlAcquisitionNotificationKind.InstallUnavailable
                    => BeMusicSeeker.Properties.Resources.Warn_PackageInstallUnavailable,
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
            };
            UiDialogResult result = await playlistWorkspaceDialogService.ShowMessageAsync(
                UiMessageRequest.CreateWarning(
                    message,
                    BeMusicSeeker.Properties.Resources.Warning))
                .ConfigureAwait(true);
            ThrowIfPlaylistUrlDialogNotShown(result, "Playlist URL acquisition notification");
        }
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

    private async Task QueuePlaylistUrlInstallPathsAsync(IEnumerable<string> paths)
    {
        string[] pathSnapshot = [.. (paths ?? [])
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Where(path => playlistUrlAcquisitionWorkflow.IsStagedFileReady(path))];
        if (pathSnapshot.Length == 0)
        {
            return;
        }
        var cleanupFailures = new List<Exception>();
        var request = new DroppedInstallBatchRequest(pathSnapshot, pathSnapshot, pathSnapshot,
            playlistUrlAcquisitionWorkflow.ReclaimStagedFile, (_, failure) => cleanupFailures.Add(failure));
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
