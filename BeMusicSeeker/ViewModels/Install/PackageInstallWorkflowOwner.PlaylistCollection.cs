using System;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.ViewModels;

/// <summary>一回のURL取得で実譜面を検査し、展開済み入力を所有します。</summary>
internal interface IPlaylistUrlInputInspection : IDisposable
{
    /// <summary>呼出時に管理ファイルの所有を受け取り、実譜面を探します。異なる取得物は並列に確認できます。</summary>
    Task<PlaylistCollectionArtifact> InspectAsync(string downloadedFilePath, CancellationToken token);
    /// <summary>不変の管理原本を借用し、実効ファイル名で検査します。</summary>
    /// <remarks>同じセッション・原本で先に成立した書庫を渡すと、実デコーダの一致した結果を再利用します。原本の回収は呼出元が担います。</remarks>
    Task<PlaylistCollectionArtifact> InspectBorrowedAsync(string physicalPath, string effectiveFileName, CancellationToken token,
        IReadOnlyCollection<PlaylistCollectionArtifact> previouslyOpenedArchives = null);
}

/// <summary>展開済みの全作品を通常導入へ渡します。</summary>
internal interface IPlaylistManualInstallSession : IPlaylistUrlInputInspection
{
    /// <summary>採用した展開済み入力の所有を受付要求に移します。</summary>
    DroppedInstallBatchRequest CreateInstallRequest(IReadOnlyList<PlaylistManualDownload> downloads, Action<string, Exception> reportCleanupFailure);
}

/// <summary>実照合した対象譜面を自動収集の受付に渡します。</summary>
internal interface IPlaylistCollectionInstallSession : IPlaylistUrlInputInspection
{
    /// <summary>通信前に一度だけ再生を停止し、通信を開始できる場合はtrueを返します。</summary>
    Task<bool> PrepareAsync(CancellationToken token);

    /// <summary>次の問い合わせ前に、ライブラリの現在の所持MD5を確認します。</summary>
    bool IsOwned(string md5);

    /// <summary>選択譜面を段階ごとに処理し、別の追加本体を待つ譜面は次の受付で再判定する対象として返します。最終受付では取得済みの全配布物を処理します。</summary>
    Task<PlaylistCollectionInstallResult> ApplyAsync(IReadOnlyList<PlaylistCollectionInstallChoice> choices, bool keepUnresolved, CancellationToken token,
        IReadOnlyCollection<PlaylistCollectionArtifact> acquired = null);
}

/// <summary>受付時点の既所持、実終端で所持する選択MD5、今回登録され現存する未所持の保留、および段階の失敗です。</summary>
internal sealed record PlaylistCollectionInstallResult(IReadOnlySet<string> Owned, IReadOnlySet<string> AlreadyOwned, IReadOnlySet<string> Pending, Exception Failure = null)
{
    /// <summary>この受付に参加した作品のうち、同梱譜面も含めて実終端までに新たに所持した実MD5です。</summary>
    internal IReadOnlySet<string> NewlyOwnedPackageMd5s { get; init; } = FrozenSet<string>.Empty;
    /// <summary>この受付に参加した作品のうち、同梱譜面も含めて実終端に保留されている未所持の実MD5です。</summary>
    internal IReadOnlySet<string> PendingPackageMd5s { get; init; } = FrozenSet<string>.Empty;
    /// <summary>別の本体が先に選ばれたため、今回の配置確定後に導入先を再判定する選択MD5です。</summary>
    internal IReadOnlySet<string> DeferredBodyMd5s { get; init; } = FrozenSet<string>.Empty;
}

/// <summary>収集の事前検査または実受付の結果です。</summary>
internal enum PlaylistCollectionAdmissionStatus
{
    /// <summary>終了・閉鎖・未接続のため受付を行いません。</summary>
    Unavailable,
    /// <summary>先着した操作が受付を保持しています。</summary>
    Busy,
    /// <summary>事前検査に通過したか、実受付を取得しました。</summary>
    Ready
}

/// <summary>実受付が成立した場合に限り、呼出元が終端まで所有するセッションを返します。</summary>
internal readonly record struct PlaylistCollectionAdmission(
    PlaylistCollectionAdmissionStatus Status, IPlaylistCollectionInstallSession Session = null);

internal sealed partial class PackageInstallWorkflowOwner
{
    /// <summary>事前検査ではLを観測し、実受付ではL、LR2連携時のPの順に取得します。収集終端までセッションが両方を所有します。</summary>
    internal PlaylistCollectionAdmission AdmitPlaylistCollection(BMSLibrary library, bool checkOnly = false)
    {
        long expectedGeneration = Interlocked.Read(ref generation);
        bool IsUnavailable() => library == null || !IsCurrentGeneration(expectedGeneration, library)
            || library.IsShutdownRequested || chartFileOperations.IsAdmissionClosed;

        if (IsUnavailable()) { return new(PlaylistCollectionAdmissionStatus.Unavailable); }
        if (checkOnly)
        {
            if (chartFileOperations.CanEnter) { return new(PlaylistCollectionAdmissionStatus.Ready); }
            return new(IsUnavailable() ? PlaylistCollectionAdmissionStatus.Unavailable : PlaylistCollectionAdmissionStatus.Busy);
        }

        if (!chartFileOperations.TryEnter(out IDisposable operationLease))
        {
            return new(IsUnavailable() ? PlaylistCollectionAdmissionStatus.Unavailable : PlaylistCollectionAdmissionStatus.Busy);
        }

        IDisposable playlistLease = null;
        try
        {
            if (IsUnavailable()) { return new(PlaylistCollectionAdmissionStatus.Unavailable); }
            ChartFileOperationSynchronizer playlistAdmission = library.GetCollectionPlaylistAdmission();
            if (playlistAdmission != null && !playlistAdmission.TryEnter(out playlistLease))
            {
                return new(IsUnavailable() || playlistAdmission.IsAdmissionClosed
                    ? PlaylistCollectionAdmissionStatus.Unavailable : PlaylistCollectionAdmissionStatus.Busy);
            }
            if (IsUnavailable() || playlistAdmission?.IsAdmissionClosed == true)
            {
                return new(PlaylistCollectionAdmissionStatus.Unavailable);
            }

            var session = new CollectionSession(this, library, expectedGeneration, operationLease, playlistLease);
            operationLease = null;
            playlistLease = null;
            return new(PlaylistCollectionAdmissionStatus.Ready, session);
        }
        finally
        {
            playlistLease?.Dispose();
            operationLease?.Dispose();
        }
    }

    /// <summary>取得と検査を行い、採用した展開済み入力を一つの通常導入要求へ移すセッションです。</summary>
    internal IPlaylistManualInstallSession CreatePlaylistManualInstallSession(BMSLibrary library) =>
        new ManualInstallSession(library ?? throw new ArgumentNullException(nameof(library)));

    // 同じ変更受付のtokenを渡した処理の取消だけを区別する。回収等が独自に中断した事実は残す。
    private static bool IsOnlyCollectionCancellation(CancellationToken token, PackageInstallCommandResult command, Exception failure)
    {
        if (!token.IsCancellationRequested || (failure != null && !IsExecutionCancellation(failure))) { return false; }
        return command == null || (command.InputCleanupFailures.Count == 0
            && command.SessionReceipts.All(receipt => !receipt.HasRequiredFailure && receipt.CleanupFailure == null
                && !receipt.HasUnrestoredExistingDestination)
            && (command.EstimationFailure == null || IsExecutionCancellation(command.EstimationFailure))
            && command.WorkflowFailures.All(IsExecutionCancellation));

        bool IsExecutionCancellation(Exception error) => error switch
        {
            OperationCanceledException cancelled => cancelled.CancellationToken == token && cancelled.InnerException == null,
            AggregateException aggregate => aggregate.InnerExceptions.Count > 0 && aggregate.InnerExceptions.All(IsExecutionCancellation),
            _ => false
        };
    }

    private abstract class InputInspection(BMSLibrary library, bool keepWholeInput) : IPlaylistUrlInputInspection
    {
        protected BMSLibrary Library { get; } = library;
        protected PlaylistCollectionInstallPolicy Policy { get; } = library.CaptureCollectionInstallPolicy();
        protected ConcurrentDictionary<string, byte> Inputs { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<PlaylistCollectionArtifact> InspectAsync(string downloadedFilePath, CancellationToken token)
            => Inspect(downloadedFilePath, null, token, null);

        public Task<PlaylistCollectionArtifact> InspectBorrowedAsync(string physicalPath, string effectiveFileName, CancellationToken token,
            IReadOnlyCollection<PlaylistCollectionArtifact> previouslyOpenedArchives = null)
        {
            ArgumentNullException.ThrowIfNull(effectiveFileName);
            return Inspect(physicalPath, effectiveFileName, token, previouslyOpenedArchives);
        }

        private Task<PlaylistCollectionArtifact> Inspect(string path, string borrowedFileName, CancellationToken token,
            IReadOnlyCollection<PlaylistCollectionArtifact> previouslyOpenedArchives)
        {
            if (!TempDirectoryPublisher.IsManagedPath(path)) { throw new ArgumentException(nameof(path)); }
            if (!File.Exists(path)) { throw new FileNotFoundException(null, path); }
            if (borrowedFileName == null) { Retain(path); }
            return Task.Run(() => Library.InspectCollectionFile(path, Retain, token, Policy, borrowedFileName, previouslyOpenedArchives, keepWholeInput));
        }

        private void Retain(string path) => Inputs.TryAdd(path, 0);

        public abstract void Dispose();
    }

    private sealed class ManualInstallSession(BMSLibrary library) : InputInspection(library, keepWholeInput: true), IPlaylistManualInstallSession
    {

        public DroppedInstallBatchRequest CreateInstallRequest(IReadOnlyList<PlaylistManualDownload> downloads, Action<string, Exception> reportCleanupFailure)
        {
            string[] paths = [.. downloads.Select(download => download.Artifact.InstallSource)];
            string[] roots = [.. downloads.Select(download => download.Artifact.InstallSourceRoot).Distinct(StringComparer.OrdinalIgnoreCase)];
            if (roots.Any(root => !Inputs.ContainsKey(root))) { throw new InvalidOperationException("Playlist URL input is not owned by this session."); }
            var request = new DroppedInstallBatchRequest(paths, downloads.Select(download => download.FileName), roots, ReclaimInput, reportCleanupFailure);
            foreach (string root in roots) { Inputs.TryRemove(root, out _); }
            return request;
        }

        private static void ReclaimInput(string path)
        {
            TempDirectoryPublisher.TryDeleteManagedPath(path, logWarning: (_, failure) => throw failure);
        }

        public override void Dispose()
        {
            if (!Inputs.IsEmpty) { Library.ReleaseCollectionInputs(Inputs.Keys, []); }
        }
    }

    private sealed class CollectionSession(PackageInstallWorkflowOwner owner, BMSLibrary library, long generation,
        IDisposable operationLease, IDisposable playlistLease) : InputInspection(library, keepWholeInput: false), IPlaylistCollectionInstallSession
    {
        private readonly HashSet<string> destinationTypeRefusedSourcePaths = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> recovery = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(Action Notification, Exception Failure, int NoticeCount)> terminalNotifications = [];
        private readonly LibraryFileMutationCapability operationCapability = owner.chartFileOperations.CreateMutationCapability(operationLease);
        private readonly LibraryFileMutationCapability playlistCapability = playlistLease == null
            ? null : library.Lr2Synchronization.PlaylistOperationAdmission.CreateMutationCapability(playlistLease);

        public async Task<bool> PrepareAsync(CancellationToken token)
        {
            if (!CanStartWork(token)) { return false; }
            await owner.playback.StopPlaybackForMutationAsync().ConfigureAwait(false);
            return CanStartWork(token);
        }

        private bool CanStartWork(CancellationToken token) => !token.IsCancellationRequested
            && owner.IsCurrentGeneration(generation, Library) && !Library.IsShutdownRequested;

        public bool IsOwned(string md5) => Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(md5);

        public async Task<PlaylistCollectionInstallResult> ApplyAsync(IReadOnlyList<PlaylistCollectionInstallChoice> choices, bool keepUnresolved, CancellationToken token,
            IReadOnlyCollection<PlaylistCollectionArtifact> acquired = null)
        {
            var batch = new PlaylistCollectionInstallBatch(choices, keepUnresolved, Policy, acquired, destinationTypeRefusedSourcePaths);
            // 報告には照合済みの入力を示す。複数の実コピーの採否は現在の所持を確認してモデルで決める。
            string[] paths = [.. choices.SelectMany(choice => choice.Chart.FindChartCopies(choice.Md5))
                .Concat(acquired?.SelectMany(artifact => artifact.Packages) ?? [])
                .Select(package => package.path).Distinct(StringComparer.OrdinalIgnoreCase)];
            PackageInstallCommandResult command = null;
            Exception failure = null;
            if (paths.Length > 0 && CanStartWork(token))
            {
                using LibraryFileMutationCapability combined = playlistCapability == null
                    ? null : operationCapability.WithPlaylistCapability(playlistCapability);
                LibraryFileMutationCapability authority = combined ?? operationCapability;
                (command, failure) = await owner.ExecuteInstallBatchAsync(Library, authority, sealProgress: null,
                    notices => CanStartWork(token)
                        ? Library.InstallChartPackagesAutoWithProgressAsync(paths, token, progressWriter: null, notices,
                            reportAtTerminal: true, capability: authority, collection: batch)
                        : null,
                    messages => owner.DeferInstallNotices(generation, Library, messages, DeferNotification)).ConfigureAwait(false);

                recovery.UnionWith(batch.DeferredPendingRecoveryPaths);
                bool cancelled = IsOnlyCollectionCancellation(token, command, failure);
                if (cancelled) { failure = null; }
                if ((cancelled && command != null) || batch.DeferredPendingRecoveryPaths.Count > 0)
                {
                    // 取消による未処理分は故障報告から除き、確定した各receiptと復旧用入力は引き継ぐ。
                    command = new PackageInstallCommandResult(command?.RegisteredPackages, command?.SessionReceipt,
                        cancelled ? null : command?.EstimationFailure, command?.EstimatedInstallReceipt,
                        cancelled ? null : command?.UnprocessedPackages, cancelled ? null : command?.WorkflowFailures,
                        cancelled ? null : command?.InputCleanupFailures, command?.CollectionPendingReceipt,
                        batch.DeferredPendingRecoveryPaths);
                }
                if (command != null)
                {
                    foreach (LibraryMutationSessionReceipt receipt in command.SessionReceipts)
                    {
                        destinationTypeRefusedSourcePaths.UnionWith(receipt.ItemFailures.Where(item => item.IsDestinationTypeConflictRefusal)
                            .Select(item => item.Target.SourcePath));
                        recovery.UnionWith(receipt.RecoveryCandidatePaths);
                        // 未公開の保留行も元パスを参照し得る。
                        if (receipt.HasDurableFinalizationFailure || receipt.ManualRecoveryRequired)
                        { recovery.UnionWith(batch.InstallInputPaths); }
                    }
                }
            }
            Exception receiptFailure = command?.SessionReceipts.Select(receipt => receipt.PrimaryFailure).FirstOrDefault(error => error != null);
            if (failure != null && receiptFailure != null && !ReferenceEquals(failure, receiptFailure)
                && !(failure is AggregateException aggregate && aggregate.Flatten().InnerExceptions.Contains(receiptFailure)))
            {
                // 取消で後段を止めても、確定済み段階に記録された実故障を先に報告する。
                failure = new AggregateException(receiptFailure, failure);
            }
            if (command != null || failure != null)
            {
                owner.DeferInstallTerminal(generation, Library, Guid.Empty, paths, command, failure, DeferNotification);
            }
            if (failure == null && (receiptFailure != null || command?.HasRequiredFailure == true
                || command?.UnprocessedPackages.Count > 0))
            {
                failure = receiptFailure ?? new InvalidOperationException("Playlist collection install failed.");
            }
            PlaylistCollectionInstallState state;
            try { state = Library.ReadCollectionInstallState(batch, atExecutionTerminal: command != null); }
            catch (Exception stateFailure) when (failure != null) { throw new AggregateException(failure, stateFailure); }
            if (command == null) { batch.AlreadyOwned.UnionWith(state.Owned); }
            return new(state.Owned, batch.AlreadyOwned, state.Pending, failure)
            { NewlyOwnedPackageMd5s = state.NewlyOwnedPackageMd5s, PendingPackageMd5s = state.PendingPackageMd5s, DeferredBodyMd5s = batch.DeferredBodyMd5s };
        }

        private void DeferNotification(Action notification, Exception failure, int noticeCount)
            => terminalNotifications.Add((notification, failure, noticeCount));

        public override void Dispose()
        {
            try
            {
                if (!Inputs.IsEmpty) { Library.ReleaseCollectionInputs(Inputs.Keys, recovery); }
            }
            finally
            {
                playlistCapability?.Dispose();
                operationCapability.Dispose();
                playlistLease?.Dispose();
                operationLease.Dispose();
                FileDbMutationReport.LogCollectionRecoveryPaths(recovery);
                foreach ((Action Notification, Exception Failure, int NoticeCount) terminal in terminalNotifications)
                {
                    owner.DispatchInstallTerminal(generation, Library, terminal);
                }
                terminalNotifications.Clear();
            }
        }
    }
}
