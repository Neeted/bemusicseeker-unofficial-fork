#nullable enable

using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.ViewModels;

/// <summary>譜面ビューア登録の進捗に表示する作業段階です。</summary>
internal enum ScoreViewerRegistrationPhase
{
    Copy,
    Query,
    Upload,
}

/// <summary>登録の一段階の進捗です。処理済み件数にはその段階で失敗した対象も含めます。</summary>
/// <param name="Phase">現在の作業段階。</param>
/// <param name="Processed">処理済み件数。</param>
/// <param name="Total">現在の作業段階の対象件数。</param>
/// <param name="CanCancel">利用者が後続処理を中断できるかどうか。</param>
/// <param name="ExecutionId">進捗を生んだ登録操作の識別。</param>
internal sealed record ScoreViewerRegistrationProgress(ScoreViewerRegistrationPhase Phase, int Processed, int Total, bool CanCancel, long ExecutionId);

/// <summary>既存の除外を読み込めず、公開一覧の準備を完了できなかったことを伝えます。</summary>
internal sealed class ScoreViewerExclusionStorageException(Exception innerException)
    : IOException("Unable to load Score Viewer registration exclusions.", innerException);

/// <summary>譜面ビューア登録の受付、元譜面の確保、通信と終端を一つの操作として所有します。</summary>
internal sealed class ScoreViewerRegistrationWorkflowOwner
{
    private const string ViewUrl = "https://bms-score-viewer.pages.dev/view?md5=";
    private readonly IScoreViewerRegistrationGateway gateway;
    private readonly IScoreViewerRegistrationInteraction interaction;
    private readonly Func<bool> showSingleTargetConfirmationProvider;
    private readonly Action<Exception?, string> warningLog;
    private readonly ChartFileOperationSynchronizer chartFileOperations;
    private readonly object syncRoot = new();
    private readonly CancellationTokenSource shutdown = new();
    private volatile bool admissionClosed;
    private RegistrationOperation? active;
    private long executionId;
    private Task<ScoreViewerRegistrationCatalogueSnapshot>? cataloguePreparation;
    private ScoreViewerRegistrationProgress? progress;

    /// <summary>共通の譜面ファイル受付を使い、登録用コピー中のライブラリ変更を防ぎます。</summary>
    /// <param name="gateway">登録先との通信窓口。</param>
    /// <param name="interaction">確認・結果通知・ブラウザー起動の窓口。</param>
    /// <param name="showSingleTargetConfirmationProvider">単一譜面の確認を表示する設定の取得先。</param>
    /// <param name="warningLog">失敗・拒否の記録先。例外を伴わない拒否では例外に null を渡します。</param>
    /// <param name="chartFileOperations">コピー中に保持する、構成で共通の譜面ファイル受付。</param>
    /// <param name="catalogue">プロファイル寿命で共有する登録済み情報と永続除外。</param>
    internal ScoreViewerRegistrationWorkflowOwner(
        IScoreViewerRegistrationGateway gateway,
        IScoreViewerRegistrationInteraction interaction,
        Func<bool> showSingleTargetConfirmationProvider,
        Action<Exception?, string> warningLog,
        ChartFileOperationSynchronizer chartFileOperations,
        ScoreViewerRegistrationCatalogue catalogue)
    {
        this.gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        this.interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
        this.showSingleTargetConfirmationProvider = showSingleTargetConfirmationProvider
            ?? throw new ArgumentNullException(nameof(showSingleTargetConfirmationProvider));
        this.warningLog = warningLog ?? throw new ArgumentNullException(nameof(warningLog));
        this.chartFileOperations = chartFileOperations ?? throw new ArgumentNullException(nameof(chartFileOperations));
        Catalogue = catalogue ?? throw new ArgumentNullException(nameof(catalogue));
    }

    /// <summary>全入口が読む、プロファイル寿命の登録済み情報と永続除外です。</summary>
    internal ScoreViewerRegistrationCatalogue Catalogue { get; }

    /// <summary>永続除外と公開一覧を準備します。取得中は合流し、失敗は次の明示要求で再試行します。</summary>
    internal Task<ScoreViewerRegistrationCatalogueSnapshot> PrepareCatalogueAsync()
    {
        lock (syncRoot)
        {
            if (admissionClosed)
            {
                return Task.FromCanceled<ScoreViewerRegistrationCatalogueSnapshot>(new CancellationToken(canceled: true));
            }
            if (cataloguePreparation?.IsCompletedSuccessfully == true)
            {
                return Task.FromResult(Catalogue.Snapshot);
            }
            if (cataloguePreparation?.IsCompleted != false)
            {
                cataloguePreparation = Task.Run(PrepareCatalogueCoreAsync);
            }
            return cataloguePreparation;
        }
    }

    private async Task<ScoreViewerRegistrationCatalogueSnapshot> PrepareCatalogueCoreAsync()
    {
        try
        {
            shutdown.Token.ThrowIfCancellationRequested();
            Catalogue.LoadExclusions();
        }
        catch (Exception ex) when (IsExclusionStorageFailure(ex))
        {
            warningLog(ex, "score_viewer_exclusions_load_failed");
            throw new ScoreViewerExclusionStorageException(ex);
        }

        shutdown.Token.ThrowIfCancellationRequested();
        FrozenSet<string> hashes = await gateway.GetPublicHashesAsync(shutdown.Token).ConfigureAwait(false);
        Catalogue.PublishPublicHashes(hashes);
        return Catalogue.Snapshot;
    }

    /// <summary>進捗を更新したスレッドから通知します。購読側は必要なスレッドへ配送して <see cref="Progress"/> を読み直します。</summary>
    internal event Action? ProgressChanged;

    /// <summary>現在の登録進捗です。進捗行を表示する操作がなければ null です。</summary>
    internal ScoreViewerRegistrationProgress? Progress
    {
        get { lock (syncRoot) { return progress; } }
    }

    /// <summary>実行中の登録に後続処理の中断を求めます。開始済みの要求の結果は回収します。</summary>
    internal void Cancel() => CancelCore(null);

    /// <summary>表示した登録操作がまだ中断可能な場合に、後続処理の中断を求めます。</summary>
    internal void Cancel(long expectedExecutionId) => CancelCore(expectedExecutionId);

    private void CancelCore(long? expectedExecutionId)
    {
        bool changed;
        lock (syncRoot)
        {
            if (expectedExecutionId.HasValue && (active?.ExecutionId != expectedExecutionId || progress?.CanCancel != true)) { return; }
            changed = CancelUnsafe();
        }
        if (changed) { PublishProgressChanged(); }
    }

    /// <summary>新規操作を不可逆に閉じ、受付済みの登録を中断し、未表示のダイアログも取り消します。</summary>
    internal void CloseAdmission()
    {
        bool changed;
        lock (syncRoot)
        {
            if (admissionClosed) { return; }
            admissionClosed = true;
            changed = CancelUnsafe();
        }
        shutdown.Cancel();
        if (changed) { PublishProgressChanged(); }
    }

    /// <summary>受付済みの公開一覧準備と、登録の結果確定・保存・一時領域回収の終端まで待ちます。</summary>
    internal async Task WaitForIdleAsync()
    {
        Task registration;
        Task preparation;
        lock (syncRoot)
        {
            registration = active?.Completion.Task ?? Task.CompletedTask;
            preparation = cataloguePreparation ?? Task.CompletedTask;
        }
        // 準備の取消・失敗は、明示要求の呼出し元が受け取ります。
        await Task.WhenAll(registration, preparation).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <summary>
    /// クリック時に固定した対象を開くか登録します。パスを持たない単一行を開く操作は登録の受付を共有しません。
    /// 登録が実行中、またはコピー用の共通受付が競合中ならその場で一回通知します。
    /// </summary>
    /// <param name="decision">クリック時点の対象。</param>
    /// <param name="logName">失敗の記録へ添える入口名。</param>
    /// <returns>確定した結果。受付拒否、対象なし、操作全体の失敗では null。</returns>
    internal Task<ScoreViewerRegistrationResult?> RunAsync(ScoreViewerMenuDecision? decision, string logName)
    {
        if (decision == null || decision.Mode == ScoreViewerMenuMode.Hidden)
        {
            return Task.FromResult<ScoreViewerRegistrationResult?>(null);
        }
        return RunTargetsAsync(decision.Targets, decision.Mode, logName);
    }

    /// <summary>コピーできた表示譜面の件数を確認し、承諾後に送信直前の照会で未登録と確定した譜面を登録します。</summary>
    /// <param name="targets">押下時の表示順に固定し、同じMD5では最初のパスだけを残した所持譜面。</param>
    /// <returns>確定した結果。受付拒否、対象なし、操作全体の失敗では null。</returns>
    internal Task<ScoreViewerRegistrationResult?> RunDisplayedAsync(IReadOnlyList<ScoreViewerTarget> targets)
        => RunTargetsAsync(targets, ScoreViewerMenuMode.Register, "displayed_charts", registerDisplayed: true);

    private async Task<ScoreViewerRegistrationResult?> RunTargetsAsync(
        IReadOnlyList<ScoreViewerTarget> targets,
        ScoreViewerMenuMode mode,
        string logName,
        bool registerDisplayed = false)
    {
        if (admissionClosed || targets.Count == 0)
        {
            return null;
        }

        RegistrationOperation? operation = null;
        ScoreViewerRegistrationResult? result = null;
        try
        {
            ScoreViewerTarget first = targets[0];
            if (mode == ScoreViewerMenuMode.Open && string.IsNullOrWhiteSpace(first.Path))
            {
                if (admissionClosed) { return null; }
                var item = ScoreViewerRegistrationItem.HashOnly(first, first.Hash, ViewUrl + first.Hash);
                interaction.OpenViewer(item.ViewUrl);
                return new ScoreViewerRegistrationResult([item]);
            }

            operation = TryAdmit();
            if (operation == null)
            {
                if (!admissionClosed) { await interaction.PresentBusyAsync(libraryBusy: false, shutdown.Token); }
                return null;
            }

            if (!chartFileOperations.TryEnterScoreViewerCopy(out IDisposable lease))
            {
                End(operation);
                operation = null;
                if (!admissionClosed && !chartFileOperations.IsAdmissionClosed)
                {
                    await interaction.PresentBusyAsync(libraryBusy: true, shutdown.Token);
                }
                return null;
            }

            result = await RunFileTargetsAsync(targets, mode, registerDisplayed, operation, lease);
            if (admissionClosed) { return result; }

            await interaction.PresentResultAsync(result, shutdown.Token);
            if (!admissionClosed && mode == ScoreViewerMenuMode.Register && result.HasNoNewRegistration)
            {
                await interaction.PresentNoNewRegistrationAsync(shutdown.Token);
            }
            if (!admissionClosed && !result.WasCancelled && mode == ScoreViewerMenuMode.Open && result.LastViewUrl is string url)
            {
                interaction.OpenViewer(url);
            }
            return result;
        }
        catch (Exception ex)
        {
            warningLog(ex, "score_viewer_registration_failed route=" + (logName ?? string.Empty));
            if (admissionClosed) { return result; }
            try
            {
                await interaction.PresentFailureAsync(ex, shutdown.Token);
            }
            catch (Exception notificationException)
            {
                warningLog(notificationException, "score_viewer_notification_failed route=Score Viewer registration failure notification");
            }
            return null;
        }
        finally
        {
            if (operation != null) { End(operation); }
        }
    }

    private async Task<ScoreViewerRegistrationResult> RunFileTargetsAsync(
        IReadOnlyList<ScoreViewerTarget> targets,
        ScoreViewerMenuMode mode,
        bool registerDisplayed,
        RegistrationOperation operation,
        IDisposable lease)
    {
        var batch = new CopyBatch(targets.Count);
        bool exclusionsAccessed = false;
        bool storageFailed = false;
        try
        {
            await Task.Run(() =>
            {
                using (lease)
                {
                    Copy(targets, mode, operation, batch);
                }
            });

            if (!operation.IsCancelled && batch.CopiedCount > 0)
            {
                exclusionsAccessed = true;
                storageFailed = !await Task.Run(() => TryExclusionStorage(Catalogue.LoadExclusions, "load"));
                if (registerDisplayed)
                {
                    if (!operation.IsCancelled)
                    {
                        bool confirmed = await interaction.ConfirmDisplayedUploadAsync(batch.CopiedCount, shutdown.Token);
                        await Task.Run(() => CompleteDisplayedUploads(targets, operation, batch, confirmed));
                    }
                }
                else
                {
                    await Task.Run(() => Query(targets, operation, batch));
                    bool hasUploadCandidates = RefreshUploadCandidates(batch);
                    if (!operation.IsCancelled && hasUploadCandidates)
                    {
                        var plan = new ScoreViewerRegistrationPlan([.. batch.Items.OfType<ScoreViewerRegistrationItem>()], mode);
                        bool confirmed = await interaction.ConfirmUploadAsync(plan, showSingleTargetConfirmationProvider(), shutdown.Token);
                        await Task.Run(() => CompleteUploads(operation, batch, plan.UploadCandidateCount, confirmed));
                    }
                }
            }
        }
        finally
        {
            if (exclusionsAccessed)
            {
                storageFailed |= !await Task.Run(() => TryExclusionStorage(Catalogue.SaveExclusions, "save"));
            }
            if (batch.Root != null)
            {
                await Task.Run(() => TempDirectoryPublisher.TryDeleteManagedPath(batch.Root, logWarning: (message, ex) => warningLog(ex, message)));
            }
            if (storageFailed && !admissionClosed)
            {
                await PresentExclusionStorageWarningAsync();
            }
        }

        bool wasCancelled = FinishProcessing(operation);
        return new ScoreViewerRegistrationResult(
            [.. batch.Items.OfType<ScoreViewerRegistrationItem>().Where(item => !item.IsUploadCandidate)],
            wasCancelled);
    }

    private void Copy(
        IReadOnlyList<ScoreViewerTarget> targets, ScoreViewerMenuMode mode, RegistrationOperation operation, CopyBatch batch)
    {
        if (operation.IsCancelled) { return; }
        int count = targets.Count;
        SetProgress(operation, ScoreViewerRegistrationPhase.Copy, 0, count);
        if (operation.IsCancelled) { return; }
        if (mode == ScoreViewerMenuMode.Open && CompleteIfSingleSourceUnavailable(targets[0], batch))
        {
            SetProgress(operation, ScoreViewerRegistrationPhase.Copy, 1, count);
            return;
        }
        if (operation.IsCancelled) { return; }
        string root = TempDirectoryPublisher.Get("score-viewer");
        batch.Root = root;
        byte[] buffer = new byte[64 * 1024];
        for (int index = 0; index < count && !operation.IsCancelled; index++)
        {
            ScoreViewerTarget target = targets[index];
            try
            {
                // 同名譜面を別ディレクトリに置き、送信時のファイル名を保ちます。
                string folder = Path.Combine(root, index.ToString(CultureInfo.InvariantCulture));
                string copyPath = Path.Combine(folder, Path.GetFileName(target.Path));
                LongPathFileSystem.CreateDirectory(folder);
                CopyVerified(target, copyPath, buffer);
                batch.Paths[index] = copyPath;
                batch.CopiedCount++;
            }
            catch (Exception ex)
            {
                batch.Items[index] = CopyFailure(target, ex);
            }
            SetProgress(operation, ScoreViewerRegistrationPhase.Copy, index + 1, count);
        }
    }

    private bool CompleteIfSingleSourceUnavailable(ScoreViewerTarget target, CopyBatch batch)
    {
        try
        {
            // FileExists は読取り権限などの失敗も false にするため、単一行をMD5で開くのは欠落が分かった場合に限る。
            _ = LongPathFileSystem.GetAttributes(target.Path);
            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            batch.Items[0] = ScoreViewerRegistrationItem.HashOnly(target, target.Hash, ViewUrl + target.Hash);
        }
        catch (Exception ex)
        {
            batch.Items[0] = CopyFailure(target, ex);
        }
        return true;
    }

    private ScoreViewerRegistrationItem CopyFailure(ScoreViewerTarget target, Exception exception)
    {
        warningLog(exception, "score_viewer_copy_failed path=" + target.Path + " md5=" + target.Hash);
        return ScoreViewerRegistrationItem.CopyFailed(target, exception);
    }

    private static void CopyVerified(ScoreViewerTarget target, string copyPath, byte[] buffer)
    {
        using FileStream source = LongPathFileSystem.OpenRead(target.Path);
        using FileStream copy = LongPathFileSystem.Open(copyPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        int read;
        while ((read = source.Read(buffer)) != 0)
        {
            copy.Write(buffer.AsSpan(0, read));
            md5.AppendData(buffer.AsSpan(0, read));
        }
        if (!string.Equals(Convert.ToHexString(md5.GetHashAndReset()), target.Hash, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The copied chart does not match its selected MD5.");
        }
    }

    private void Query(IReadOnlyList<ScoreViewerTarget> targets, RegistrationOperation operation, CopyBatch batch)
    {
        if (operation.IsCancelled) { return; }
        SetProgress(operation, ScoreViewerRegistrationPhase.Query, 0, batch.CopiedCount);
        int processed = 0;
        for (int index = 0; index < batch.Paths.Length && !operation.IsCancelled; index++)
        {
            if (batch.Paths[index] == null) { continue; }
            if (!TryBeginRequest(operation)) { break; }
            batch.Items[index] = QueryCandidate(targets[index], batch, allowUnknownStatus: true);
            SetProgress(operation, ScoreViewerRegistrationPhase.Query, ++processed, batch.CopiedCount);
        }
    }

    private ScoreViewerRegistrationItem QueryCandidate(ScoreViewerTarget target, CopyBatch batch, bool allowUnknownStatus)
    {
        ScoreViewerChartStatus status;
        try
        {
            status = QueryAndRecord(target.Hash, batch.ConfirmedPrivate);
        }
        catch (Exception ex)
        {
            return StatusCheckFailure(target, ex);
        }

        return status switch
        {
            ScoreViewerChartStatus.Registered or ScoreViewerChartStatus.Private => AlreadyRegistered(target),
            ScoreViewerChartStatus.NotFound => ScoreViewerRegistrationItem.NeedsUpload(target, target.Hash),
            ScoreViewerChartStatus.Unknown when allowUnknownStatus
                => ScoreViewerRegistrationItem.NeedsUpload(target, target.Hash, unknownStatus: true),
            ScoreViewerChartStatus.Unknown => StatusCheckFailure(
                target, new InvalidDataException("The Score Viewer did not confirm the current chart status.")),
            _ => StatusCheckFailure(
                target, new ArgumentOutOfRangeException(nameof(status), status, "Unknown Score Viewer chart status.")),
        };
    }

    private ScoreViewerRegistrationItem StatusCheckFailure(ScoreViewerTarget target, Exception exception)
    {
        warningLog(exception, "score_viewer_status_failed md5=" + target.Hash);
        return ScoreViewerRegistrationItem.StatusCheckFailed(target, target.Hash, exception);
    }

    private ScoreViewerChartStatus QueryAndRecord(string hash, HashSet<string> confirmedPrivate)
    {
        ScoreViewerChartStatus status = gateway.QueryStatus(hash);
        if (status == ScoreViewerChartStatus.Private)
        {
            confirmedPrivate.Add(hash);
            Catalogue.Record(hash, ScoreViewerExclusionReason.Private);
        }
        else if (status == ScoreViewerChartStatus.Registered)
        {
            Catalogue.Record(hash);
        }
        return status;
    }

    private static ScoreViewerRegistrationItem AlreadyRegistered(ScoreViewerTarget target) =>
        ScoreViewerRegistrationItem.AlreadyRegistered(target, target.Hash, ViewUrl + target.Hash);

    private bool RefreshUploadCandidates(CopyBatch batch)
    {
        // 一覧の準備中に復旧した非公開記録も、確認する件数に反映します。
        ScoreViewerRegistrationCatalogueSnapshot snapshot = Catalogue.Snapshot;
        bool hasCandidates = false;
        for (int index = 0; index < batch.Items.Length; index++)
        {
            if (batch.Items[index] is not { IsUploadCandidate: true } item) { continue; }
            if (GetUploadBlockResult(batch, item, snapshot) is ScoreViewerRegistrationItem blocked)
            {
                batch.Items[index] = blocked;
            }
            else
            {
                hasCandidates = true;
            }
        }
        return hasCandidates;
    }

    private ScoreViewerRegistrationItem? GetUploadBlockResult(
        CopyBatch batch, ScoreViewerRegistrationItem item, ScoreViewerRegistrationCatalogueSnapshot snapshot)
    {
        if (batch.ConfirmedPrivate.Contains(item.Hash))
        {
            return AlreadyRegistered(item.Target);
        }
        if (item.Status != ScoreViewerRegistrationItemStatus.NeedsUploadAfterUnknownStatus
            || !snapshot.Exclusions.TryGetValue(item.Hash, out ScoreViewerExclusionReason reason)
            || reason != ScoreViewerExclusionReason.Private)
        {
            return null;
        }

        return StatusCheckFailure(
            item.Target, new InvalidDataException("The Score Viewer did not confirm the current status of a private chart."));
    }

    private void CompleteUploads(RegistrationOperation operation, CopyBatch batch, int total, bool confirmed)
    {
        if (operation.IsCancelled) { return; }
        if (confirmed) { SetProgress(operation, ScoreViewerRegistrationPhase.Upload, 0, total); }
        int processed = 0;
        for (int index = 0; index < batch.Paths.Length && !operation.IsCancelled; index++)
        {
            ScoreViewerRegistrationItem? item = batch.Items[index];
            if (item?.IsUploadCandidate != true || batch.Paths[index] is not string copyPath) { continue; }
            if (confirmed)
            {
                if (!TryBeginRequest(operation)) { break; }
                batch.Items[index] = GetUploadBlockResult(batch, item, Catalogue.Snapshot)
                    ?? Upload(operation, batch, item.Target, copyPath);
                SetProgress(operation, ScoreViewerRegistrationPhase.Upload, ++processed, total);
            }
            else
            {
                batch.Items[index] = ScoreViewerRegistrationItem.UploadDeclined(item.Target, item.Hash);
            }
        }
    }

    private void CompleteDisplayedUploads(
        IReadOnlyList<ScoreViewerTarget> targets, RegistrationOperation operation, CopyBatch batch, bool confirmed)
    {
        int processed = 0;
        for (int index = 0; index < batch.Paths.Length && !operation.IsCancelled; index++)
        {
            if (batch.Paths[index] is not string copyPath) { continue; }
            ScoreViewerTarget target = targets[index];
            if (!confirmed)
            {
                batch.Items[index] = ScoreViewerRegistrationItem.UploadDeclined(target, target.Hash);
                continue;
            }

            ScoreViewerRegistrationPhase phase = ScoreViewerRegistrationPhase.Query;
            SetProgress(operation, phase, processed, batch.CopiedCount);
            if (!TryBeginRequest(operation)) { break; }
            ScoreViewerRegistrationItem? result = QueryCandidate(target, batch, allowUnknownStatus: false);
            if (result.IsUploadCandidate)
            {
                if (operation.IsCancelled) { break; }
                phase = ScoreViewerRegistrationPhase.Upload;
                SetProgress(operation, phase, processed, batch.CopiedCount);
                if (!TryBeginRequest(operation)) { break; }
                result = Upload(operation, batch, target, copyPath);
                if (result == null) { break; }
            }

            batch.Items[index] = result;
            SetProgress(operation, phase, ++processed, batch.CopiedCount);
        }
    }

    // 中断と通信要求の受付順だけを確定し、応答待ちはロックの外で行います。
    private bool TryBeginRequest(RegistrationOperation operation)
    {
        lock (syncRoot) { return !operation.IsCancelled; }
    }

    private ScoreViewerRegistrationItem? Upload(
        RegistrationOperation operation, CopyBatch batch, ScoreViewerTarget target, string copyPath)
    {
        try
        {
            ScoreViewerUploadResponse response = gateway.Upload(copyPath);
            switch (response?.Outcome)
            {
                case ScoreViewerUploadOutcome.Accepted:
                    Catalogue.Record(target.Hash);
                    string hash = string.IsNullOrWhiteSpace(response.Hash) ? target.Hash : response.Hash;
                    return ScoreViewerRegistrationItem.Uploaded(target, hash, ViewUrl + hash);
                case ScoreViewerUploadOutcome.FileTooLarge:
                case ScoreViewerUploadOutcome.InvalidBms:
                    bool fileTooLarge = response.Outcome == ScoreViewerUploadOutcome.FileTooLarge;
                    Catalogue.Record(target.Hash, fileTooLarge ? ScoreViewerExclusionReason.FileTooLarge : ScoreViewerExclusionReason.InvalidBms);
                    warningLog(null, "score_viewer_upload_rejected md5=" + target.Hash + " status=" + response.Status);
                    return ScoreViewerRegistrationItem.Unsupported(target, fileTooLarge
                        ? ScoreViewerRegistrationItemStatus.FileTooLarge
                        : ScoreViewerRegistrationItemStatus.InvalidBms);
                case ScoreViewerUploadOutcome.AlreadyInDatabase:
                    if (!TryBeginRequest(operation)) { return null; }
                    if (QueryAndRecord(target.Hash, batch.ConfirmedPrivate) is ScoreViewerChartStatus.Registered or ScoreViewerChartStatus.Private)
                    {
                        return AlreadyRegistered(target);
                    }
                    break;
            }

            string? status = response?.Status;
            string failureMessage = string.IsNullOrWhiteSpace(status)
                ? "Unexpected Score Viewer upload response."
                : "Score Viewer upload status: " + status;
            warningLog(null, "score_viewer_upload_rejected md5=" + target.Hash + " status=" + (status ?? string.Empty));
            return ScoreViewerRegistrationItem.UploadFailed(target, target.Hash, failureMessage);
        }
        catch (Exception ex)
        {
            warningLog(ex, "score_viewer_upload_failed md5=" + target.Hash);
            return ScoreViewerRegistrationItem.UploadFailed(target, target.Hash, ex.Message, ex);
        }
    }

    private static bool IsExclusionStorageFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or InvalidDataException or DecoderFallbackException;

    private bool TryExclusionStorage(Action action, string phase)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex) when (IsExclusionStorageFailure(ex))
        {
            warningLog(ex, "score_viewer_exclusions_" + phase + "_failed");
            return false;
        }
    }

    private async Task PresentExclusionStorageWarningAsync()
    {
        try
        {
            await interaction.PresentExclusionStorageWarningAsync(shutdown.Token);
        }
        catch (Exception ex)
        {
            warningLog(ex, "score_viewer_notification_failed route=Score Viewer exclusion storage notification");
        }
    }

    private RegistrationOperation? TryAdmit()
    {
        lock (syncRoot)
        {
            if (admissionClosed || active != null) { return null; }
            return active = new RegistrationOperation(++executionId);
        }
    }

    private bool CancelUnsafe()
    {
        if (active == null || !active.AcceptsCancellation || active.IsCancelled) { return false; }
        active.IsCancelled = true;
        return DisableCancellationUnsafe();
    }

    private bool FinishProcessing(RegistrationOperation operation)
    {
        bool changed;
        lock (syncRoot)
        {
            operation.AcceptsCancellation = false;
            changed = DisableCancellationUnsafe();
        }
        if (changed) { PublishProgressChanged(); }
        return operation.IsCancelled;
    }

    private bool DisableCancellationUnsafe()
    {
        if (progress?.CanCancel != true) { return false; }
        progress = progress with { CanCancel = false };
        return true;
    }

    private void SetProgress(RegistrationOperation operation, ScoreViewerRegistrationPhase phase, int processed, int total)
    {
        lock (syncRoot)
        {
            progress = new ScoreViewerRegistrationProgress(phase, processed, total, !operation.IsCancelled, operation.ExecutionId);
        }
        PublishProgressChanged();
    }

    private void End(RegistrationOperation operation)
    {
        bool changed;
        lock (syncRoot)
        {
            operation.AcceptsCancellation = false;
            changed = progress != null;
            progress = null;
        }
        if (changed) { PublishProgressChanged(); }
        lock (syncRoot)
        {
            active = null;
            operation.Completion.SetResult();
        }
    }

    private void PublishProgressChanged()
    {
        foreach (Action handler in ProgressChanged?.GetInvocationList() ?? [])
        {
            try { handler(); }
            catch (Exception ex) { Debug.WriteLine(ex); }
        }
    }

    private sealed class RegistrationOperation(long executionId)
    {
        internal long ExecutionId { get; } = executionId;
        internal TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool AcceptsCancellation { get; set; } = true;
        internal volatile bool IsCancelled;
    }

    private sealed class CopyBatch(int count)
    {
        internal string? Root { get; set; }
        internal string?[] Paths { get; } = new string?[count];
        internal ScoreViewerRegistrationItem?[] Items { get; } = new ScoreViewerRegistrationItem?[count];
        internal int CopiedCount { get; set; }
        internal HashSet<string> ConfirmedPrivate { get; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
