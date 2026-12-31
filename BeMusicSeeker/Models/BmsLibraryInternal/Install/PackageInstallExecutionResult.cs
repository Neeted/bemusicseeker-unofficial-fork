using System;
using System.Collections.Generic;
using System.Linq;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>
/// receipt 対応 package source cleanup に与える削除同意です。
/// </summary>
internal enum PackageSourceCleanupPolicy
{
    /// <summary>
    /// 現在の mutation plan が消費したファイルだけを削除します。
    /// </summary>
    PreserveUnconsumedContents,

    /// <summary>
    /// 残存譜面の primary hash と範囲外 path を個別確認できた場合だけ、
    /// 残存譜面も削除します。
    /// </summary>
    DeleteVerifiedResidualContents,

    /// <summary>
    /// 統合元が既存 catalog の所持 chart である場合に限り、source 範囲内の
    /// 所持実体を安全判定の保護対象から除外します。外部 copy または確定済み
    /// destination による独立所有の証拠は引き続き必要です。
    /// </summary>
    MergeOwnedSourceContents
}

/// <summary>
/// Carries the detached package projection and executor-local physical receipt for a package move.
/// The receipt is an implementation detail of the physical phase; callers aggregate canonical
/// mutation facts into their operation-scoped session instead of exposing this receipt as the
/// user-operation terminal.
/// </summary>
internal sealed class PackagePhysicalMoveResult
{
    /// <summary>Creates immutable physical-phase output.</summary>
    /// <param name="executionResult">Detached destination projection prepared for the move.</param>
    /// <param name="physicalReceipt">Executor-local receipt describing the physical phase.</param>
    internal PackagePhysicalMoveResult(
        PackageInstallExecutionResult executionResult,
        FileDbMutationReceipt physicalReceipt)
    {
        ExecutionResult = executionResult;
        PhysicalReceipt = physicalReceipt ?? throw new ArgumentNullException(nameof(physicalReceipt));
    }

    /// <summary>Gets the detached destination projection produced by package preflight.</summary>
    internal PackageInstallExecutionResult ExecutionResult { get; }

    /// <summary>Gets the executor-local physical receipt. It is not an operation-scoped catalog receipt.</summary>
    internal FileDbMutationReceipt PhysicalReceipt { get; }
}

/// <summary>
/// 導入・フォルダ統合の session が canonical durable apply 後まで保持する prepared physical mutation です。
/// </summary>
internal sealed class PackageInstallSessionPhysicalMutation
{
    private readonly FileDbMutationPreparedCommit preparedCommit;
    private readonly Action<IReadOnlyDictionary<(ChartFileKind Kind, string Path), ChartFile>> applyLiveState;

    /// <summary>導入・統合の session が durable point 後まで所有する package physical mutation を作成します。</summary>
    /// <param name="preparedCommit">stage/promotion 済み executor state。</param>
    /// <param name="applyLiveState">canonical internal apply 成功後に package live state を進める callback。</param>
    /// <param name="destinationDirectory">operation-level resource scan に追加する成功 destination root。</param>
    /// <param name="plan">配置と後片付けの計画。物理配置に成功した計画だけを渡します。</param>
    internal PackageInstallSessionPhysicalMutation(
        FileDbMutationPreparedCommit preparedCommit,
        Action<IReadOnlyDictionary<(ChartFileKind Kind, string Path), ChartFile>> applyLiveState,
        string destinationDirectory, FileDbMutationPlan plan, IEnumerable<string> successfulTextDirectories = null)
    {
        this.preparedCommit = preparedCommit ?? throw new ArgumentNullException(nameof(preparedCommit));
        this.applyLiveState = applyLiveState;
        DestinationDirectory = destinationDirectory;
        ArgumentNullException.ThrowIfNull(plan);
        PlacedFiles = [.. plan.Paths.Where(path => !path.IsDirectory).Select(path => path.DestinationPath)];
        PlacedDirectories = [.. plan.Paths.Where(path => path.IsDirectory).Select(path => path.DestinationPath)];
        CleanupFiles = plan.SourceCleanupPaths;
        SuccessfulTextDirectories = Array.AsReadOnly((successfulTextDirectories ?? []).ToArray());
    }

    /// <summary>resource index の operation-scoped scan 対象 destination directory。</summary>
    internal string DestinationDirectory { get; }

    /// <summary>導入先へ音声・画像・動画を置いた可能性があるかどうか。偽の導入先は既存譜面の充足率を変えません。</summary>
    /// <remarks>フォルダごとの移動は中身を列挙していないため、置いた可能性ありとします。</remarks>
    internal bool MayHavePlacedResources => PlacedDirectories.Count > 0 || PlacedFiles.Any(ChartResourceExtensions.IsResourceFile);

    /// <summary>一件ずつ置いたファイルの、採番後の実際の宛先です。上書きした宛先も含みます。</summary>
    internal IReadOnlyList<string> PlacedFiles { get; }

    /// <summary>中身を列挙せずにフォルダごと置いた宛先です。</summary>
    internal IReadOnlyList<string> PlacedDirectories { get; }

    /// <summary>確定後に後片付けする入力元のファイルです。片付けに失敗したファイルは残り得ます。</summary>
    internal IReadOnlyList<string> CleanupFiles { get; }

    /// <summary>Prepare成功の非directory TXTの確定宛先親です。</summary>
    internal IReadOnlyList<string> SuccessfulTextDirectories { get; }

    /// <summary>session terminal facts に追加する confirmed physical target。</summary>
    internal IReadOnlyList<LibraryMutationSessionTarget> ConfirmedTargets => preparedCommit.ConfirmedTargets;

    /// <summary>durable apply 前失敗時に保持する recovery candidate path。</summary>
    internal IReadOnlyList<string> RecoveryCandidatePaths => preparedCommit.RecoveryCandidatePaths;

    /// <summary>canonical durable apply 後に必要な live package state と source cleanup を確定します。</summary>
    /// <param name="applyLiveState">canonical internal apply が成功し live state を進めてよいかどうか。</param>
    /// <param name="finalizationFailure">先行する durable finalization failure。</param>
    /// <param name="committedCharts">DB と所持集合に確定した対象だけの現在値。導入では必須です。</param>
    internal FileDbMutationReceipt CompleteAfterDurableCommit(
        bool applyLiveState,
        Exception finalizationFailure = null,
        IReadOnlyDictionary<(ChartFileKind Kind, string Path), ChartFile> committedCharts = null)
    {
        Exception completionFailure = finalizationFailure;
        if (applyLiveState)
        {
            try
            {
                this.applyLiveState?.Invoke(committedCharts);
            }
            catch (Exception exception)
            {
                completionFailure = completionFailure == null
                    ? exception
                    : new AggregateException(completionFailure, exception);
            }
        }
        return preparedCommit.CompleteAfterDurableCommit(completionFailure);
    }

}

/// <summary>
/// 導入・統合の session 向けの一 package physical prepare 結果です。
/// </summary>
internal sealed class PackageInstallSessionMoveResult
{
    /// <summary>一 package の physical prepare 成否を session append 用に固定します。</summary>
    /// <param name="executionResult">成功時の detached install projection。</param>
    /// <param name="physicalMutation">成功時に session が durable point 後まで保持する mutation。</param>
    /// <param name="failureReceipt">prepare failure 時の executor-local receipt。</param>
    /// <param name="isPreflightRefusal">変更開始前に確定し、独立した後続 package を継続できる拒否かどうか。</param>
    internal PackageInstallSessionMoveResult(
        PackageInstallExecutionResult executionResult,
        PackageInstallSessionPhysicalMutation physicalMutation,
        FileDbMutationReceipt failureReceipt,
        bool isPreflightRefusal = false)
    {
        ExecutionResult = executionResult;
        PhysicalMutation = physicalMutation;
        FailureReceipt = failureReceipt;
        IsPreflightRefusal = isPreflightRefusal;
    }

    /// <summary>detached destination projection。</summary>
    internal PackageInstallExecutionResult ExecutionResult { get; }

    /// <summary>durable apply 後まで保持する prepared physical mutation。</summary>
    internal PackageInstallSessionPhysicalMutation PhysicalMutation { get; }

    /// <summary>physical prepare が成立しなかった場合の terminal receipt。</summary>
    internal FileDbMutationReceipt FailureReceipt { get; }

    /// <summary>例外型から推測せず、変更開始前の検証で確定した継続可能な拒否かどうか。</summary>
    internal bool IsPreflightRefusal { get; }

    /// <summary>physical prepare が成功したかどうか。</summary>
    internal bool Succeeded => ExecutionResult != null && PhysicalMutation != null && FailureReceipt == null;
}

internal sealed class PackageInstallExecutionResult
{
    public List<PackageChartEntry> AddedEntries { get; } = [];

    public List<ChartFile> AddedCharts { get; } = [];

    /// <summary>
    /// 同一packageのdurable callbackと後続semantic callbackで共有する導入targetです。
    /// DB用detached rowの再構築を繰り返さないための操作内cacheで、永続化されません。
    /// </summary>
    internal ChartStorageTargetSet InstalledTargetSet { get; set; }

    public List<ChartPackage> FailedPackages { get; } = [];

    public List<ChartPackage> InstalledPackagesToRegister { get; } = [];

    /// <summary>unexpected physical failure により package suffix の実行を停止したかどうか。</summary>
    internal bool StoppedByPhysicalFailure { get; set; }

    /// <summary>suffix 停止理由になった physical receipt。</summary>
    internal FileDbMutationReceipt PhysicalFailureReceipt { get; set; }

    /// <summary>
    /// Pending install-row path consumed by this package, if one exists.
    /// </summary>
    public string InstallPathToDelete { get; internal set; }

    public long MoveMs { get; set; }

    public long SongDbMs { get; set; }

    public long MaintenanceMs { get; set; }

    public long ScoreMs { get; set; }

    public long ApplyMs { get; set; }

    public long TotalMs { get; set; }
}

/// <summary>今回の取り込みが適用へ渡さなかった管理入力の、実回収失敗を保持します。</summary>
internal sealed class PackageInstallInputCleanupFailure(string path, Exception failure)
{
    /// <summary>回収できず残った管理入力です。</summary>
    internal string Path { get; } = path;
    /// <summary>回収時の元の例外です。</summary>
    internal Exception Failure { get; } = failure;
}

/// <summary>
/// 取り込み・直接推定の同一操作が返す、確定事実と実失敗です。
/// </summary>
internal sealed class PackageInstallCommandResult
{
    /// <summary>初段と後段の確定事実を独立して保持します。後続の失敗は確定済みの結果を置き換えません。</summary>
    internal PackageInstallCommandResult(
        IEnumerable<ChartPackage> registeredPackages,
        LibraryMutationSessionReceipt sessionReceipt,
        Exception estimationFailure = null,
        LibraryMutationSessionReceipt estimatedInstallReceipt = null,
        IEnumerable<ChartPackage> unprocessedPackages = null,
        IEnumerable<Exception> workflowFailures = null,
        IEnumerable<PackageInstallInputCleanupFailure> inputCleanupFailures = null,
        LibraryMutationSessionReceipt collectionPendingReceipt = null,
        IEnumerable<string> collectionPendingRecoveryPaths = null,
        int? pendingCount = null)
    {
        EstimationFailure = estimationFailure;
        RegisteredPackages = Array.AsReadOnly([.. (registeredPackages ?? []).Where(package => package != null).Distinct()]);
        SessionReceipt = sessionReceipt ?? LibraryMutationSessionReceipt.Empty;
        CollectionPendingReceipt = collectionPendingReceipt;
        CollectionPendingRecoveryPaths = Array.AsReadOnly([.. (collectionPendingRecoveryPaths ?? []).Distinct(StringComparer.OrdinalIgnoreCase)]);
        EstimatedInstallReceipt = estimatedInstallReceipt;
        UnprocessedPackages = Array.AsReadOnly([.. (unprocessedPackages ?? []).Distinct()]);
        WorkflowFailures = Array.AsReadOnly([.. (workflowFailures ?? []).Where(failure => failure != null)]);
        InputCleanupFailures = Array.AsReadOnly([.. inputCleanupFailures ?? []]);
        PendingCount = pendingCount;
    }

    /// <summary>自動推定自体の失敗・取消です。</summary>
    internal Exception EstimationFailure { get; }
    /// <summary>準備、停止、回収などセッション外の実失敗を保持します。</summary>
    internal IReadOnlyList<Exception> WorkflowFailures { get; }
    /// <summary>必須反映まで成功し公開できる登録済みパッケージです。</summary>
    internal IReadOnlyList<ChartPackage> RegisteredPackages { get; }
    /// <summary>通常のドロップ導入が正常に終わった時点で今回追加され、保留に残ったパッケージ数です。</summary>
    internal int? PendingCount { get; }
    /// <summary>取り込み初段の確定事実です。</summary>
    internal LibraryMutationSessionReceipt SessionReceipt { get; }
    /// <summary>新規配置後に比較した自動収集の保留登録の確定事実です。セッション未開始時はnullです。</summary>
    internal LibraryMutationSessionReceipt CollectionPendingReceipt { get; }
    /// <summary>配置後の保留登録が未確定のため、復旧用に保持した選別前の収集入力です。</summary>
    internal IReadOnlyList<string> CollectionPendingRecoveryPaths { get; }
    /// <summary>推定後の導入バッチの確定事実です。未開始時はnullです。</summary>
    internal LibraryMutationSessionReceipt EstimatedInstallReceipt { get; }
    /// <summary>Busyまたは取消により後段で開始しなかった有限対象です。</summary>
    internal IReadOnlyList<ChartPackage> UnprocessedPackages { get; }
    /// <summary>未引渡し管理入力の回収失敗を、セッション内の元パッケージ片付けと区別して保持します。</summary>
    internal IReadOnlyList<PackageInstallInputCleanupFailure> InputCleanupFailures { get; }
    /// <summary>一操作の確定境界を実施順に列挙します。</summary>
    internal IEnumerable<LibraryMutationSessionReceipt> SessionReceipts
    {
        get
        {
            yield return SessionReceipt;
            if (CollectionPendingReceipt != null) { yield return CollectionPendingReceipt; }
            if (EstimatedInstallReceipt != null) { yield return EstimatedInstallReceipt; }
        }
    }
    /// <summary>両段階で検出した宛先型衝突です。</summary>
    internal IReadOnlyList<FileDbMutationDestinationTypeConflict> DestinationTypeConflicts =>
        SessionReceipts.SelectMany(receipt => receipt.DestinationTypeConflicts).ToArray();
    /// <summary>少なくとも一段階が永続確定したかどうか。</summary>
    internal bool HasDurableCommit => SessionReceipts.Any(receipt => receipt.DurableCommit);
    /// <summary>各段階の必須失敗、推定・操作外失敗を合わせた判定です。</summary>
    internal bool HasRequiredFailure => SessionReceipts.Any(receipt => receipt.HasRequiredFailure)
        || EstimationFailure != null || WorkflowFailures.Count > 0 || InputCleanupFailures.Count > 0;
    /// <summary>いずれかの段階が永続確定後の必須反映に失敗したかどうか。</summary>
    internal bool HasDurableFinalizationFailure => SessionReceipts.Any(receipt => receipt.HasDurableFinalizationFailure);
    /// <summary>いずれかの段階に未回復の物理変更があるかどうか。</summary>
    internal bool ManualRecoveryRequired => SessionReceipts.Any(receipt => receipt.ManualRecoveryRequired);
    /// <summary>確定成功した段階の元の後片付けに失敗したかどうか。</summary>
    internal bool CompletedWithCleanupFailure => SessionReceipts.Any(receipt => receipt.CompletedWithCleanupFailure);
    /// <summary>各段階の確認・回復候補と収集の復旧用入力を重複なく保持します。</summary>
    internal IReadOnlyList<string> RecoveryPaths => SessionReceipts.SelectMany(receipt => receipt.CandidatePaths)
        .Concat(CollectionPendingRecoveryPaths)
        .Concat(InputCleanupFailures.Select(failure => failure.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}
