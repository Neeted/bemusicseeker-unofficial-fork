using System.Collections.Generic;
namespace BeMusicSeeker.Models.BmsLibraryInternal;

internal sealed class PendingInstallBatchResult
{
    /// <summary>パッケージ境界で取消を観測したかどうか。開始済み対象は完了させます。</summary>
    internal bool Cancelled { get; set; }

    /// <summary>取消で開始しなかった対象。導入先と元を保持します。</summary>
    internal List<ChartPackage> UnprocessedPackages { get; } = [];

    public HashSet<ChartPackage> PendingPackagesToRemove { get; } = [];

    public List<ChartPackage> DeferredInstalledPackages { get; } = [];

    /// <summary>資源のみの導入が成功した事実。表示パッケージは、保守後の集合反映の直前にこの事実から現在値で作ります。</summary>
    internal List<ResourceOnlyInstallDisplayFact> ResourceOnlyInstalls { get; } = [];

    /// <summary>session required finalizer で install destination を一括 clear する package。</summary>
    internal List<ChartPackage> PackagesToClearInstallDestinations { get; } = [];

    public List<ChartFile> DeferredMaintenanceCharts { get; } = [];

    public List<ChartPackage> FailedPackages { get; } = [];

    public List<string> InstallRowsToDelete { get; } = [];

    /// <summary>operation-scoped install session の canonical terminal facts。</summary>
    internal LibraryMutationSessionReceipt SessionReceipt { get; set; }

    /// <summary>保留項目の変更前に見つかった immutable な宛先型衝突を取得します。</summary>
    public IReadOnlyList<FileDbMutationDestinationTypeConflict> DestinationTypeConflicts =>
        SessionReceipt?.DestinationTypeConflicts ?? [];

    public bool HasDurableCommit => SessionReceipt?.DurableCommit == true;

    public bool ManualRecoveryRequired => SessionReceipt?.ManualRecoveryRequired == true;

    /// <summary>
    /// Gets whether a post-durable finalizer failed for any pending install.
    /// </summary>
    public bool HasDurableFinalizationFailure => SessionReceipt?.HasDurableFinalizationFailure == true;

    public bool CompletedWithCleanupFailure => SessionReceipt?.CompletedWithCleanupFailure == true;

    public IReadOnlyList<string> RecoveryPaths => SessionReceipt?.CandidatePaths ?? [];

    public int CleanupOnlySucceeded { get; set; }

    public int CleanupOnlyFailed { get; set; }

    public int CleanupOnlyMissingSource { get; set; }

    public long MoveMs { get; set; }

    public long SongDbMs { get; set; }

    public long MaintenanceMs { get; set; }

    public long ZeroNoteMs { get; set; }

    public long ScoreMs { get; set; }

    public long ApplyMs { get; set; }

    public long TotalMs { get; set; }
}
