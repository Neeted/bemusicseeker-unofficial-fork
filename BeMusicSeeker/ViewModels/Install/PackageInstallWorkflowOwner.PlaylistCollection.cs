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
    /// <summary>次の問い合わせ前に、ライブラリの現在の所持MD5を確認します。</summary>
    bool IsOwned(string md5);

    /// <summary>選択譜面を段階ごとに処理します。収集の最終受付では取得済みの全配布物も渡します。</summary>
    Task<PlaylistCollectionInstallResult> ApplyAsync(IReadOnlyList<PlaylistCollectionInstallChoice> choices, bool keepUnresolved, CancellationToken token,
        IReadOnlyCollection<PlaylistCollectionArtifact> acquired = null);
}

/// <summary>受付時点の既所持、実終端で所持する選択MD5、今回登録され現存する未所持の保留、および段階の失敗です。</summary>
internal sealed record PlaylistCollectionInstallResult(IReadOnlySet<string> Owned, IReadOnlySet<string> AlreadyOwned, IReadOnlySet<string> Pending, bool Busy, bool Failed)
{
    /// <summary>この受付に参加した作品のうち、同梱譜面も含めて実終端までに新たに所持した実MD5です。</summary>
    internal IReadOnlySet<string> NewlyOwnedPackageMd5s { get; init; } = FrozenSet<string>.Empty;
    /// <summary>この受付に参加した作品のうち、同梱譜面も含めて実終端に保留されている未所持の実MD5です。</summary>
    internal IReadOnlySet<string> PendingPackageMd5s { get; init; } = FrozenSet<string>.Empty;
}

internal sealed partial class PackageInstallWorkflowOwner
{
    /// <summary>新規認定・自動確定の条件を捕捉し、取得と導入の間で私有入力を保持するセッションを作成します。ネットワーク処理中に変更権限は取得しません。</summary>
    internal IPlaylistCollectionInstallSession CreatePlaylistCollectionSession(BMSLibrary library) =>
        new CollectionSession(this, library ?? throw new ArgumentNullException(nameof(library)));

    /// <summary>取得物全体を通常導入へ引き渡すための検査セッションを開始します。</summary>
    internal IPlaylistManualInstallSession CreatePlaylistManualInstallSession(BMSLibrary library) =>
        new CollectionSession(this, library ?? throw new ArgumentNullException(nameof(library)), keepWholeInput: true);

    // 同じ変更受付のtokenを渡した処理の取消だけを区別する。再生停止・同期・回収等が独自に中断した事実は残す。
    private static bool IsOnlyCollectionCancellation(PlaylistCollectionInstallBatch batch, CancellationToken executionToken,
        PackageInstallCommandResult command, Exception failure)
    {
        if (!batch.Token.IsCancellationRequested || !executionToken.IsCancellationRequested || batch.WriteAdmissionRefused
            || (failure != null && !IsExecutionCancellation(failure))) { return false; }
        return command == null || (!command.SynchronizationIncomplete && command.InputCleanupFailures.Count == 0
            && command.SessionReceipts.All(receipt => !receipt.HasRequiredFailure && receipt.CleanupFailure == null
                && !receipt.HasUnrestoredExistingDestination && receipt.DestinationTypeConflicts.Count == 0)
            && (command.EstimationFailure == null || IsExecutionCancellation(command.EstimationFailure))
            && command.WorkflowFailures.All(IsExecutionCancellation));

        bool IsExecutionCancellation(Exception error) => error switch
        {
            OperationCanceledException cancelled => cancelled.CancellationToken == executionToken && cancelled.InnerException == null,
            AggregateException aggregate => aggregate.InnerExceptions.Count > 0 && aggregate.InnerExceptions.All(IsExecutionCancellation),
            _ => false
        };
    }

    private sealed class CollectionSession(PackageInstallWorkflowOwner owner, BMSLibrary library, bool keepWholeInput = false)
        : IPlaylistCollectionInstallSession, IPlaylistManualInstallSession
    {
        private readonly PlaylistCollectionInstallPolicy policy = library.CaptureCollectionInstallPolicy();
        private readonly ConcurrentDictionary<string, byte> inputs = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> recovery = new(StringComparer.OrdinalIgnoreCase);
        public bool IsOwned(string md5) => library.GetOwnedChartHashIndexSnapshot().ContainsMd5(md5);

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
            return Task.Run(() => library.InspectCollectionFile(path, Retain, token, policy, borrowedFileName, previouslyOpenedArchives, keepWholeInput));
        }

        private void Retain(string path) => inputs.TryAdd(path, 0);

        public DroppedInstallBatchRequest CreateInstallRequest(IReadOnlyList<PlaylistManualDownload> downloads, Action<string, Exception> reportCleanupFailure)
        {
            string[] paths = [.. downloads.Select(download => download.Artifact.InstallSource)];
            string[] roots = [.. downloads.Select(download => download.Artifact.InstallSourceRoot).Distinct(StringComparer.OrdinalIgnoreCase)];
            if (roots.Any(root => !inputs.ContainsKey(root))) { throw new InvalidOperationException("Playlist URL input is not owned by this session."); }
            var request = new DroppedInstallBatchRequest(paths, downloads.Select(download => download.FileName), roots, ReclaimInput, reportCleanupFailure);
            foreach (string root in roots) { inputs.TryRemove(root, out _); }
            return request;
        }

        private static void ReclaimInput(string path)
        {
            TempDirectoryPublisher.TryDeleteManagedPath(path, logWarning: (_, failure) => throw failure);
        }

        public async Task<PlaylistCollectionInstallResult> ApplyAsync(IReadOnlyList<PlaylistCollectionInstallChoice> choices, bool keepUnresolved, CancellationToken token,
            IReadOnlyCollection<PlaylistCollectionArtifact> acquired = null)
        {
            var batch = new PlaylistCollectionInstallBatch(choices.ToArray(), keepUnresolved, token, policy, acquired);
            // キューには照合済みの入力を示す。複数の実コピーの採否は、変更受付の内側で所持を確認して決める。
            var request = new DroppedInstallBatchRequest(batch.Choices.SelectMany(c => c.Chart.FindChartCopies(c.Md5))
                .Concat(acquired?.SelectMany(artifact => artifact.Packages) ?? [])
                .Select(p => p.path).Distinct(StringComparer.OrdinalIgnoreCase))
            { Collection = batch };
            Task terminal = Task.CompletedTask;
            bool busy = false;
            bool cancelledBeforeAdmission = token.IsCancellationRequested;
            if (request.PathCount > 0 && !cancelledBeforeAdmission)
            {
                DroppedInstallIngressAcquisitionResult acceptance = owner.AcquireAndTryEnqueue(() => DroppedInstallIngressAcquisitionResult.Success(request), library, task => terminal = task);
                busy = !acceptance.Succeeded;
                await terminal.ConfigureAwait(false);
            }
            PackageInstallCommandResult command = batch.CommandResult;
            if (command != null)
            {
                foreach (LibraryMutationSessionReceipt receipt in command.SessionReceipts)
                {
                    recovery.UnionWith(receipt.RecoveryCandidatePaths);
                    // 未公開の保留行も元パスを参照し得るため、実際にこのバッチへ渡した作品の範囲を保持する。
                    if (receipt.HasDurableFinalizationFailure || receipt.ManualRecoveryRequired)
                    { recovery.UnionWith(batch.InstallInputPaths); }
                }
            }
            PlaylistCollectionInstallState state = batch.TerminalState ?? library.ReadCollectionInstallState(batch);
            HashSet<string> owned = state.Owned;
            if (command == null) { batch.AlreadyOwned.UnionWith(owned); }
            // キューの取消・世代差替えでもidleへ戻る。収集元による実行前の取消だけを通常の終端にする。
            bool stoppedBeforeExecution = request.PathCount > 0 && !busy && command == null && !cancelledBeforeAdmission && !batch.CancelledBeforeExecutionByCaller;
            bool failed = stoppedBeforeExecution || batch.WriteAdmissionRefused || batch.Failure != null || command?.HasRequiredFailure == true || command?.CompletedWithCleanupFailure == true
                || command?.DestinationTypeConflicts.Count > 0 || command?.UnprocessedPackages.Count > 0;
            return new(owned, batch.AlreadyOwned, state.Pending, busy, failed)
            { NewlyOwnedPackageMd5s = state.NewlyOwnedPackageMd5s, PendingPackageMd5s = state.PendingPackageMd5s };
        }

        public void Dispose() => library.ReleaseCollectionInputs(inputs.Keys, recovery);
    }
}
