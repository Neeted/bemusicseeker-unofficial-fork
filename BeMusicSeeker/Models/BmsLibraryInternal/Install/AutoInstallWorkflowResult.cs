using System;
using System.Collections.Generic;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

internal sealed class AutoInstallWorkflowResult
{
    /// <summary>受理操作が一回捕捉した設定。準備・物理実行・推定で同じ値を使います。</summary>
    internal BmsLibraryOptionsSnapshot OptionsSnapshot { get; set; }
    /// <summary>準備時の保留集合と所持索引。短いモデル保護から切り離して再利用します。</summary>
    internal List<ChartPackage> PendingPackageSnapshot { get; set; }
    internal InstalledChartLookupIndexSnapshot InstalledChartLookup { get; set; }
    /// <summary>展開後の実入力。適用直前の存在確認に使い、正常消費された元アーカイブは含めません。</summary>
    internal List<string> ExpandedInstallPaths { get; set; }
    /// <summary>副作用前に固定した実宛先。名前決定と交差判断を実行時に別入力でやり直しません。</summary>
    internal Dictionary<ChartPackage, string> PreparedDestinations { get; } = [];
    /// <summary>P競合で物理変更を開始しない対象。登録済み事実と他対象の成功を維持します。</summary>
    internal HashSet<ChartPackage> BusyPackages { get; } = [];

    public List<ChartPackage> DiscoveredPackages { get; } = [];

    /// <summary>不完全scopeの元原因です。正常な独立対象を処理してから既存の終端報告へ渡します。</summary>
    internal List<Exception> DiscoveryFailures { get; } = [];

    public List<ChartPackage> PendingPackagesToRemove { get; } = [];

    /// <summary>旧群と一度の探索から作った非重複の新単位です。採用時だけ同じsessionで登録を置換します。</summary>
    internal List<PendingPackageNormalizationGroup> PendingPackageNormalizations { get; } = [];

    /// <summary>今回入力と無関係な整理結果です。登録だけを行い、新しい自動推定・導入資格を与えません。</summary>
    internal HashSet<ChartPackage> RegistrationOnlyPackages { get; } = [];

    public List<ChartPackage> PendingPackagesToAdd { get; } = [];

    /// <summary>収集の最終受付では、新たな未所持が残る作品だけを保留に加えます。</summary>
    internal bool IsFinalCollectionBatch { get; init; }

    /// <summary>この収集の先行段階で登録済みであり、最終受付の新規配置後に再推定する作品です。</summary>
    internal List<ChartPackage> PendingPackagesToReestimate { get; } = [];

    /// <summary>同じ実MD5を含む保留候補があり、配置確定後に一括で比較・登録する入力です。</summary>
    internal PlaylistCollectionPendingBatch CollectionPendingAfterPlacement { get; set; }

    /// <summary>取得物の候補比較に使った推定入力を同じ受付の登録後に再利用します。</summary>
    internal PendingEstimateSourceBatchSnapshot PreparedEstimateSources { get; init; }

    public List<ChartPackage> AutoInstallCandidates { get; } = [];

    public long DiscoveryMs { get; set; }

    public long ClassificationMs { get; set; }

    public long InstalledCheckMs { get; set; }

    public long WarningClassificationMs { get; set; }

    public long TotalMs { get; set; }
}

/// <summary>配置確定後に選ぶ保留候補と、そのうち通常推定を試せる作品です。推定対象は先行段階で登録した作品も含みます。</summary>
internal sealed record PlaylistCollectionPendingBatch(IReadOnlyList<ChartPackage> Candidates,
    IReadOnlyList<ChartPackage> EstimateTargets);
