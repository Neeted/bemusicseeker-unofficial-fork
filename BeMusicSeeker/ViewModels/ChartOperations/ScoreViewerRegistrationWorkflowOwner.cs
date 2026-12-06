#nullable enable

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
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
internal sealed record ScoreViewerRegistrationProgress(ScoreViewerRegistrationPhase Phase, int Processed, int Total, bool CanCancel);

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
    private ScoreViewerRegistrationProgress? progress;

    /// <summary>共通の譜面ファイル受付を使い、登録用コピー中のライブラリ変更を防ぎます。</summary>
    /// <param name="gateway">登録先との通信窓口。</param>
    /// <param name="interaction">確認・結果通知・ブラウザー起動の窓口。</param>
    /// <param name="showSingleTargetConfirmationProvider">単一譜面の確認を表示する設定の取得先。</param>
    /// <param name="warningLog">失敗・拒否の記録先。例外を伴わない拒否では例外に null を渡します。</param>
    /// <param name="chartFileOperations">コピー中に保持する、構成で共通の譜面ファイル受付。</param>
    internal ScoreViewerRegistrationWorkflowOwner(
        IScoreViewerRegistrationGateway gateway,
        IScoreViewerRegistrationInteraction interaction,
        Func<bool> showSingleTargetConfirmationProvider,
        Action<Exception?, string> warningLog,
        ChartFileOperationSynchronizer chartFileOperations)
    {
        this.gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        this.interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
        this.showSingleTargetConfirmationProvider = showSingleTargetConfirmationProvider
            ?? throw new ArgumentNullException(nameof(showSingleTargetConfirmationProvider));
        this.warningLog = warningLog ?? throw new ArgumentNullException(nameof(warningLog));
        this.chartFileOperations = chartFileOperations ?? throw new ArgumentNullException(nameof(chartFileOperations));
    }

    /// <summary>進捗を更新したスレッドから通知します。購読側は必要なスレッドへ配送して <see cref="Progress"/> を読み直します。</summary>
    internal event Action? ProgressChanged;

    /// <summary>現在の登録進捗です。進捗行を表示する操作がなければ null です。</summary>
    internal ScoreViewerRegistrationProgress? Progress
    {
        get { lock (syncRoot) { return progress; } }
    }

    /// <summary>実行中の登録に後続処理の中断を求めます。開始済みの要求の結果は回収します。</summary>
    internal void Cancel()
    {
        bool changed;
        lock (syncRoot) { changed = CancelUnsafe(); }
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

    /// <summary>受付済みの登録の結果確定、一時領域回収、進捗の終端まで待ちます。</summary>
    internal Task WaitForIdleAsync()
    {
        lock (syncRoot) { return active?.Completion.Task ?? Task.CompletedTask; }
    }

    /// <summary>
    /// クリック時に固定した対象を開くか登録します。パスを持たない単一行を開く操作は登録の受付を共有しません。
    /// 登録が実行中、またはコピー用の共通受付が競合中ならその場で一回通知します。
    /// </summary>
    /// <param name="decision">クリック時点の対象。</param>
    /// <param name="logName">失敗の記録へ添える入口名。</param>
    /// <returns>確定した結果。受付拒否、対象なし、操作全体の失敗では null。</returns>
    internal async Task<ScoreViewerRegistrationResult?> RunAsync(ScoreViewerMenuDecision? decision, string logName)
    {
        if (admissionClosed || decision == null || decision.Mode == ScoreViewerMenuMode.Hidden || decision.Targets.Count == 0)
        {
            return null;
        }

        RegistrationOperation? operation = null;
        ScoreViewerRegistrationResult? result = null;
        try
        {
            ScoreViewerTarget first = decision.Targets[0];
            if (decision.Mode == ScoreViewerMenuMode.Open && string.IsNullOrWhiteSpace(first.Path))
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

            result = await RunFileTargetsAsync(decision, operation, lease);
            if (admissionClosed) { return result; }

            await interaction.PresentResultAsync(result, shutdown.Token);
            if (!admissionClosed && decision.Mode == ScoreViewerMenuMode.Register && result.HasNoNewRegistration)
            {
                await interaction.PresentNoNewRegistrationAsync(shutdown.Token);
            }
            if (!admissionClosed && !result.WasCancelled && decision.Mode == ScoreViewerMenuMode.Open && result.LastViewUrl is string url)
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
        ScoreViewerMenuDecision decision,
        RegistrationOperation operation,
        IDisposable lease)
    {
        var batch = new CopyBatch(decision.Targets.Count);
        try
        {
            await Task.Run(() =>
            {
                using (lease)
                {
                    Copy(decision, operation, batch);
                }
            });

            if (!operation.IsCancelled && batch.CopiedCount > 0)
            {
                await Task.Run(() => Query(decision, operation, batch));
                if (!operation.IsCancelled && batch.Items.Any(item => item?.IsUploadCandidate == true))
                {
                    var plan = new ScoreViewerRegistrationPlan([.. batch.Items.OfType<ScoreViewerRegistrationItem>()], decision.Mode);
                    bool confirmed = await interaction.ConfirmUploadAsync(plan, showSingleTargetConfirmationProvider(), shutdown.Token);
                    await Task.Run(() => CompleteUploads(operation, batch, plan.UploadCandidateCount, confirmed));
                }
            }
        }
        finally
        {
            if (batch.Root != null)
            {
                await Task.Run(() => TempDirectoryPublisher.TryDeleteManagedPath(batch.Root, logWarning: (message, ex) => warningLog(ex, message)));
            }
        }

        bool wasCancelled = FinishProcessing(operation);
        return new ScoreViewerRegistrationResult(
            [.. batch.Items.OfType<ScoreViewerRegistrationItem>().Where(item => !item.IsUploadCandidate)],
            wasCancelled);
    }

    private void Copy(ScoreViewerMenuDecision decision, RegistrationOperation operation, CopyBatch batch)
    {
        if (operation.IsCancelled) { return; }
        int count = decision.Targets.Count;
        SetProgress(operation, ScoreViewerRegistrationPhase.Copy, 0, count);
        if (operation.IsCancelled) { return; }
        if (decision.Mode == ScoreViewerMenuMode.Open && CompleteIfSingleSourceUnavailable(decision.Targets[0], batch))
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
            ScoreViewerTarget target = decision.Targets[index];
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

    private void Query(ScoreViewerMenuDecision decision, RegistrationOperation operation, CopyBatch batch)
    {
        if (operation.IsCancelled) { return; }
        SetProgress(operation, ScoreViewerRegistrationPhase.Query, 0, batch.CopiedCount);
        int processed = 0;
        for (int index = 0; index < batch.Paths.Length && !operation.IsCancelled; index++)
        {
            if (batch.Paths[index] == null) { continue; }
            ScoreViewerTarget target = decision.Targets[index];
            try
            {
                batch.Items[index] = gateway.IsRegistered(target.Hash)
                    ? ScoreViewerRegistrationItem.AlreadyRegistered(target, target.Hash, ViewUrl + target.Hash)
                    : ScoreViewerRegistrationItem.NeedsUpload(target, target.Hash);
            }
            catch (Exception ex)
            {
                warningLog(ex, "score_viewer_status_failed md5=" + target.Hash);
                batch.Items[index] = ScoreViewerRegistrationItem.StatusCheckFailed(target, target.Hash, ex);
            }
            SetProgress(operation, ScoreViewerRegistrationPhase.Query, ++processed, batch.CopiedCount);
        }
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
                batch.Items[index] = Upload(item, copyPath);
                SetProgress(operation, ScoreViewerRegistrationPhase.Upload, ++processed, total);
            }
            else
            {
                batch.Items[index] = ScoreViewerRegistrationItem.UploadDeclined(item.Target, item.Hash);
            }
        }
    }

    private ScoreViewerRegistrationItem Upload(ScoreViewerRegistrationItem item, string copyPath)
    {
        try
        {
            ScoreViewerUploadResponse response = gateway.Upload(copyPath);
            if (response?.Accepted == true)
            {
                string hash = string.IsNullOrWhiteSpace(response.Hash) ? item.Hash : response.Hash;
                return ScoreViewerRegistrationItem.Uploaded(item.Target, hash, ViewUrl + hash);
            }
            string? status = response?.Status;
            string failureMessage = string.IsNullOrWhiteSpace(status)
                ? "Unexpected Score Viewer upload response."
                : "Score Viewer upload status: " + status;
            warningLog(null, "score_viewer_upload_rejected md5=" + item.Hash + " status=" + (status ?? string.Empty));
            return ScoreViewerRegistrationItem.UploadFailed(item.Target, item.Hash, failureMessage);
        }
        catch (Exception ex)
        {
            warningLog(ex, "score_viewer_upload_failed md5=" + item.Hash);
            return ScoreViewerRegistrationItem.UploadFailed(item.Target, item.Hash, ex.Message, ex);
        }
    }

    private RegistrationOperation? TryAdmit()
    {
        lock (syncRoot)
        {
            if (admissionClosed || active != null) { return null; }
            return active = new RegistrationOperation();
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
            progress = new ScoreViewerRegistrationProgress(phase, processed, total, !operation.IsCancelled);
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

    private sealed class RegistrationOperation
    {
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
    }
}
