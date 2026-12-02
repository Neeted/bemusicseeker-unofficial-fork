using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.ViewModels;

/// <summary>一回の収集が所有する展開済み入力を、実受付の終端まで共有します。</summary>
internal interface IPlaylistCollectionInstallSession : IDisposable
{
    /// <summary>次の問い合わせ前に、ライブラリの現在の所持MD5を確認します。</summary>
    bool IsOwned(string md5);
    /// <summary>呼出時に管理ファイルの所有を受け取り、実譜面を探します。異なる取得物は並列に確認できます。</summary>
    Task<PlaylistCollectionArtifact> InspectAsync(string downloadedFilePath, CancellationToken token);
    /// <summary>この段階の全作品を一括で処理します。未確定のまま保持するか最終保留へ登録するかを指定します。</summary>
    Task<PlaylistCollectionInstallResult> ApplyAsync(IReadOnlyList<PlaylistCollectionInstallChoice> choices, bool keepUnresolved, CancellationToken token);
}

/// <summary>受付時点の既所持、実終端で所持する選択MD5、今回登録され現存する未所持の保留、および段階の失敗です。</summary>
internal sealed record PlaylistCollectionInstallResult(IReadOnlySet<string> Owned, IReadOnlySet<string> AlreadyOwned, IReadOnlySet<string> Pending, bool Busy, bool Failed);

internal sealed partial class PackageInstallWorkflowOwner
{
    /// <summary>新規認定・自動確定の条件を捕捉し、取得と導入の間で私有入力を保持するセッションを作成します。ネットワーク処理中に変更権限は取得しません。</summary>
    internal IPlaylistCollectionInstallSession CreatePlaylistCollectionSession(BMSLibrary library) =>
        new CollectionSession(this, library ?? throw new ArgumentNullException(nameof(library)));

    private sealed class CollectionSession(PackageInstallWorkflowOwner owner, BMSLibrary library) : IPlaylistCollectionInstallSession
    {
        private readonly PlaylistCollectionInstallPolicy policy = library.CaptureCollectionInstallPolicy();
        private readonly ConcurrentBag<string> inputs = [];
        private readonly HashSet<string> recovery = new(StringComparer.OrdinalIgnoreCase);
        public bool IsOwned(string md5) => library.GetOwnedChartHashIndexSnapshot().ContainsMd5(md5);

        public Task<PlaylistCollectionArtifact> InspectAsync(string downloadedFilePath, CancellationToken token)
        {
            if (!TempDirectoryPublisher.IsManagedPath(downloadedFilePath)) { throw new ArgumentException(nameof(downloadedFilePath)); }
            if (!File.Exists(downloadedFilePath)) { throw new FileNotFoundException(null, downloadedFilePath); }
            inputs.Add(downloadedFilePath);
            return Task.Run(() => library.InspectCollectionFile(downloadedFilePath, inputs.Add, token, policy));
        }

        public async Task<PlaylistCollectionInstallResult> ApplyAsync(IReadOnlyList<PlaylistCollectionInstallChoice> choices, bool keepUnresolved, CancellationToken token)
        {
            var batch = new PlaylistCollectionInstallBatch(choices.ToArray(), keepUnresolved, token, policy);
            // キューには照合済みの入力を示す。複数の実コピーの採否は、変更受付の内側で所持を確認して決める。
            var request = new DroppedInstallBatchRequest(batch.Choices.SelectMany(c => c.Chart.FindChartCopies(c.Md5))
                .Select(p => p.path).Distinct(StringComparer.OrdinalIgnoreCase))
            { Collection = batch };
            Task terminal = Task.CompletedTask;
            bool busy = false;
            if (request.PathCount > 0 && !token.IsCancellationRequested)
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
            (HashSet<string> owned, HashSet<string> pending) = batch.TerminalState ?? library.ReadCollectionInstallState(batch);
            if (command == null) { batch.AlreadyOwned.UnionWith(owned); }
            // 実行前取消・世代差替えでもqueueは正常にidleへ戻る。受付拒否と区別し、未実行を成功に数えない。
            bool stoppedBeforeExecution = request.PathCount > 0 && !busy && command == null;
            bool failed = stoppedBeforeExecution || batch.Failure != null || command?.HasRequiredFailure == true || command?.CompletedWithCleanupFailure == true
                || command?.DestinationTypeConflicts.Count > 0 || command?.UnprocessedPackages.Count > 0;
            return new(owned, batch.AlreadyOwned, pending, busy, failed);
        }

        public void Dispose() => library.ReleaseCollectionInputs(inputs, recovery);
    }
}
