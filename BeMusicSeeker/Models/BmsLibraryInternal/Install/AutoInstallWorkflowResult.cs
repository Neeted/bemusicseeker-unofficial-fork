using System;
using System.Collections.Generic;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>自動収集での選択譜面の導入と、取得済み全体を処理する最終受付を区別します。</summary>
internal enum CollectionInstallStage { None, Selection, Final }

internal sealed class AutoInstallWorkflowResult
{
    /// <summary>受理操作が一回捕捉した設定。準備・物理実行・推定で同じ値を使います。</summary>
    internal BmsLibraryOptionsSnapshot OptionsSnapshot { get; set; }
    /// <summary>準備時の保留集合と所持索引。短いモデル保護から切り離して再利用します。</summary>
    internal List<ChartPackage> PendingPackageSnapshot { get; set; }
    internal InstalledChartLookupIndexSnapshot InstalledChartLookup { get; set; }
    /// <summary>展開後の実入力。適用直前の存在確認に使い、正常消費された元アーカイブは含めません。</summary>
    internal List<string> ExpandedInstallPaths { get; set; }
    /// <summary>既存の案内に出す入力失敗があり、正常終了の件数を表示できないことを表します。</summary>
    internal bool HasInputFailure { get; set; }
    /// <summary>副作用前に固定した実宛先。名前決定と交差判断を実行時に別入力でやり直しません。</summary>
    internal Dictionary<ChartPackage, string> PreparedDestinations { get; } = [];
    /// <summary>P競合で物理変更を開始しない対象。登録済み事実と他対象の成功を維持します。</summary>
    internal HashSet<ChartPackage> BusyPackages { get; } = [];

    /// <summary>新規入力の実配置を変更する計画です。計画がある操作では、受付と再生停止を終えて実配置を確定してから全作品を分類します。</summary>
    internal Dictionary<ChartPackage, List<NestedChartAdjustment>> NestedChartAdjustments { get; } = [];

    public List<ChartPackage> DiscoveredPackages { get; } = [];

    /// <summary>不完全scopeの元原因です。正常な独立対象を処理してから既存の終端報告へ渡します。</summary>
    internal List<Exception> DiscoveryFailures { get; } = [];

    /// <summary>入力の準備と発見で除外したファイルと最上位の除外ディレクトリの件数です。</summary>
    internal int ExcludedInstallEntryCount { get; set; }

    public List<ChartPackage> PendingPackagesToRemove { get; } = [];

    /// <summary>旧群と一度の探索から作った非重複の新単位です。採用時だけ同じsessionで登録を置換します。</summary>
    internal List<PendingPackageNormalizationGroup> PendingPackageNormalizations { get; } = [];

    /// <summary>旧保留の範囲だけを組み替えた単位です。今回の保留数から除き、推定・導入の資格は変えません。</summary>
    internal HashSet<ChartPackage> PreviouslyPendingPackages { get; } = [];

    /// <summary>登録・保留の集計だけに使い、自動推定・導入を行わない作品です。</summary>
    internal HashSet<ChartPackage> RegistrationOnlyPackages { get; } = [];

    public List<ChartPackage> PendingPackagesToAdd { get; } = [];

    /// <summary>収集の途中・最終受付では、同じ変更セッションで先に配置した譜面を既所持として後続を扱います。</summary>
    internal CollectionInstallStage CollectionStage { get; init; }

    /// <summary>この収集の先行段階で保留登録した作品のうち、後続の本体受付で再推定するもの、または最終受付の保留・重複判定に含めるものです。</summary>
    internal List<ChartPackage> CollectionRegisteredPendingPackages { get; } = [];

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

/// <summary>配置確定後に比較する保留候補と登録済みの作品、およびこれらのうち通常推定を試せる作品です。</summary>
internal sealed record PlaylistCollectionPendingBatch(IReadOnlyList<ChartPackage> Candidates,
    IReadOnlyList<ChartPackage> Registered, IReadOnlyList<ChartPackage> EstimateTargets);
