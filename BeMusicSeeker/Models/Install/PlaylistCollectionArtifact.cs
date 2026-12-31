using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using BeMusicSeeker.Models.BmsLibraryInternal;
using SevenZipExtractor;

namespace BeMusicSeeker.Models;

/// <summary>取得物から検査できる譜面が得られなかった、入力に由来する理由です。</summary>
internal enum PlaylistCollectionEmptyReason
{
    NoReadableCharts,
    InvalidChart,
    InvalidFileName,
    FileNameTooLong,
    UnknownArchiveFormat,
    UnreadableArchive,
    UnsafeArchivePath,
    InvalidArchiveEntryName,
    EncryptedArchiveEntry,
    MissingArchiveLastWriteTime,
    ArchiveEntrySizeMismatch,
    /// <summary>書庫内でファイルとディレクトリが同じ展開先を必要とします。</summary>
    ArchivePathTypeConflict
}

/// <summary>一つの取得物を一度だけ展開・発見した結果です。実際に読んだ譜面をMD5から参照します。</summary>
internal sealed class PlaylistCollectionArtifact
{
    private readonly ILookup<string, ChartPackage> byMd5;
    private readonly IReadOnlySet<ChartPackage> installable;
    private readonly int destinationAudioThreshold;
    private readonly bool excludeUnnecessaryInstallFiles;

    /// <summary>一作品の同梱難易度を同じ入力に対応させ、別作品の物理範囲を混ぜません。収集開始時の本体照合条件と、入力不良で除外した譜面の集計を保持します。</summary>
    internal PlaylistCollectionArtifact(IReadOnlyList<ChartPackage> packages, IReadOnlySet<ChartPackage> installable, int destinationAudioThreshold, SevenZipFormat? openedArchiveFormat = null, string installSource = null, string installSourceRoot = null,
        PlaylistCollectionEmptyReason emptyReason = PlaylistCollectionEmptyReason.NoReadableCharts, SevenZipFormat? rejectedArchiveFormat = null,
        bool rejectedArchiveEntriesOpened = false, int excludedChartCount = 0, IReadOnlyList<string> excludedArchiveChartPaths = null,
        bool excludeUnnecessaryInstallFiles = false)
    {
        Packages = packages;
        this.installable = installable;
        this.destinationAudioThreshold = destinationAudioThreshold;
        this.excludeUnnecessaryInstallFiles = excludeUnnecessaryInstallFiles;
        IsOpenedArchive = openedArchiveFormat.HasValue;
        HasOpenedArchiveEntries = IsOpenedArchive || rejectedArchiveEntriesOpened;
        InspectedArchiveFormat = openedArchiveFormat ?? rejectedArchiveFormat;
        EmptyReason = packages.Count == 0 ? emptyReason : null;
        ExcludedChartCount = excludedChartCount;
        ExcludedArchiveChartPaths = excludedArchiveChartPaths ?? [];
        InstallSource = installSource;
        InstallSourceRoot = installSourceRoot;
        byMd5 = packages.SelectMany(package => package.ChartEntries.Select(entry => (entry.Chart.Md5, Package: package)))
            .ToLookup(item => item.Md5, item => item.Package, StringComparer.OrdinalIgnoreCase);
        Md5s = byMd5.Select(group => group.Key).ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>通常導入へ渡す全作品の展開ディレクトリまたは実名の単体譜面です。</summary>
    internal string InstallSource { get; }

    /// <summary>通常導入の受付に回収責任を移す展開ディレクトリまたは単体譜面の私有ディレクトリです。</summary>
    internal string InstallSourceRoot { get; }

    /// <summary>取得物の実バイトから読んだMD5集合です。</summary>
    internal IReadOnlySet<string> Md5s { get; }

    /// <summary>同じ原本の再検査を省くために、入力固有の拒否も含め実際に選んだデコーダを保持します。</summary>
    internal SevenZipFormat? InspectedArchiveFormat { get; }

    /// <summary>展開と発見を完了した書庫かを示します。譜面のない正常な書庫も含みます。</summary>
    internal bool IsOpenedArchive { get; }

    /// <summary>書庫のエントリ一覧を読めたことを示します。一覧を読んだ後に入力内容で拒否した書庫も含みます。</summary>
    internal bool HasOpenedArchiveEntries { get; }

    /// <summary>空結果を同じ実体の検査で共有し、最初の検査だけで診断するための理由です。</summary>
    internal PlaylistCollectionEmptyReason? EmptyReason { get; }

    /// <summary>入力不良のため発見対象から除外した譜面の総数です。</summary>
    internal int ExcludedChartCount { get; }

    /// <summary>除外した譜面のうち発見順で先頭3件までの書庫内相対パスです。単体譜面の除外では空です。</summary>
    internal IReadOnlyList<string> ExcludedArchiveChartPaths { get; }

    /// <summary>一度だけ発見した独立の物理範囲です。</summary>
    internal IReadOnlyList<ChartPackage> Packages { get; }

    /// <summary>同じ実MD5を含む取得済み作品だけを発見順に返し、各受付で現在の新規候補を選び直せるようにします。</summary>
    internal IEnumerable<ChartPackage> FindChartCopies(string md5) => byMd5[md5];

    /// <summary>取得物の事前照合では、検査時に通常新規導入可能だったコピーを優先します。</summary>
    internal ChartPackage FindChart(string md5) => byMd5[md5].FirstOrDefault(installable.Contains) ?? byMd5[md5].FirstOrDefault();

    /// <summary>取得した差分に使える本体が、収集開始時の照合条件と検査時の候補にあるかを判定します。導入時にはその受付の所持で選び直します。</summary>
    internal bool MatchesBody(PlaylistCollectionArtifact chart, string md5, bool requireSelectedMd5 = false) =>
        chart?.FindChart(md5) is ChartPackage diff
        && FindBody(diff, md5, installable, destinationAudioThreshold, requireSelectedMd5, excludeUnnecessaryInstallFiles) != null;

    /// <summary>現在の新規候補から選択MD5を含む本体を選びます。選択MD5が必須でないときは、開始時の除外設定で配置後の音源充足も確認します。</summary>
    internal ChartPackage FindBody(ChartPackage diff, string md5, IReadOnlySet<ChartPackage> candidates, int threshold, bool requireSelectedMd5,
        bool excludeUnnecessaryInstallFiles)
    {
        ChartPackage exact = byMd5[md5].FirstOrDefault(candidates.Contains);
        if (exact != null || requireSelectedMd5) { return exact; }
        PackageChartEntry selected = diff.ChartEntries.FirstOrDefault(entry => string.Equals(entry.Chart.Md5, md5, StringComparison.OrdinalIgnoreCase));
        if (selected == null) { return null; }
        PackageInstallSurfaceSnapshot source = diff.GetOrBuildInstallEstimationSurfaceSnapshot(out _, excludeUnnecessaryInstallFiles);
        if (!source.IsComplete) { return null; }
        string relative = BmsLibraryPackageInstallService.CapturePendingRelativeDirectories([selected], diff)[selected];
        ChartResourceSnapshot resources = selected.ResourceSnapshot;
        var empty = new DirectoryResourceLookupCache.Entry();
        var original = new ChartResourcePlacement(ChartResourcePlacementBasis.Destination, diff.path, source.BundledResources, empty, relativeDirectory: relative);
        InstallAudioEvaluation before = original.EvaluateAudioResources(resources);
        if (before.Required == before.Existing) { return null; }
        ChartPackage match = null;
        foreach (ChartPackage body in Packages.Where(candidates.Contains))
        {
            PackageInstallSurfaceSnapshot surface = body.GetOrBuildInstallEstimationSurfaceSnapshot(out _, excludeUnnecessaryInstallFiles);
            if (!surface.IsComplete) { continue; }
            var combined = new ChartResourcePlacement(ChartResourcePlacementBasis.Destination, body.path,
                source.BundledResources, surface.BundledResources, relativeDirectory: relative);
            InstallAudioEvaluation after = combined.EvaluateAudioResources(resources);
            if (after.Existing <= before.Existing || !after.MeetsThreshold(threshold)) { continue; }
            if (match != null) { return null; }
            match = body;
        }
        return match;
    }
}

/// <summary>一入力の検査中だけ、借用名と同じ原本の既成立結果を展開処理に渡し、実デコーダによる検査結果を受け取ります。</summary>
internal sealed class PlaylistCollectionArchiveInspection(string borrowedFileName, IReadOnlyCollection<PlaylistCollectionArtifact> previouslyOpenedArchives)
{
    /// <summary>借用原本に適用するファイル名です。所有を受けた入力では実ファイル名を使用します。</summary>
    internal string BorrowedFileName { get; } = borrowedFileName;

    /// <summary>新たに検査した書庫の実デコーダです。書庫を開けないときも、形式が確定していれば設定します。</summary>
    internal SevenZipFormat? ArchiveFormat { get; set; }

    /// <summary>書庫のエントリ一覧を取得し、原本が選択した形式の書庫として開けたことを示します。</summary>
    internal bool EntriesOpened { get; set; }

    /// <summary>書庫の展開を続けられない原因が入力にある場合に、呼出元へ渡す理由です。</summary>
    internal PlaylistCollectionEmptyReason? Rejection { get; set; }

    /// <summary>同じ原本・実デコーダの検査済み結果です。</summary>
    internal PlaylistCollectionArtifact ReusedArchive { get; private set; }

    /// <summary>今回の実デコーダによる検査を既に完了した原本だけ、その結果を再利用します。</summary>
    internal bool TryReuse(SevenZipFormat format)
    {
        ReusedArchive = previouslyOpenedArchives?.FirstOrDefault(artifact => artifact?.InspectedArchiveFormat == format);
        return ReusedArchive != null;
    }
}

/// <summary>選択MD5を含む実取得物と追加本体候補です。本体にも同じMD5が必須かを導入受付まで渡します。</summary>
internal sealed record PlaylistCollectionInstallChoice(string Md5, PlaylistCollectionArtifact Chart, PlaylistCollectionArtifact Body = null, bool BodyRequiresSelectedMd5 = false);

/// <summary>一回の収集で、不要ファイルの除外、新規導入の認定、導入先の自動確定に共通で使う開始時の設定です。</summary>
internal sealed record PlaylistCollectionInstallPolicy(bool RequireCompleteUsedResourcesForAutoInstall, int AutoNewInstallMinAudioHealth,
    int InstallDestinationAutoApplyMinAudioHealth, bool AutoApplyAmbiguousInstallDestination, bool ExcludeUnnecessaryInstallFiles,
    bool DisableZeroNoteNestedCharts = false, bool MoveNestedChartsWithMissingAudio = true);

/// <summary>変更受付の終端で観測した選択譜面と参加作品の所持・保留です。</summary>
internal sealed record PlaylistCollectionInstallState(HashSet<string> Owned, HashSet<string> Pending,
    IReadOnlySet<string> NewlyOwnedPackageMd5s, IReadOnlySet<string> PendingPackageMd5s);

/// <summary>一回の受付に限った入力と終端事実です。世代変更や通知配送によらず呼出元へ確定結果を渡します。</summary>
internal sealed class PlaylistCollectionInstallBatch(IReadOnlyList<PlaylistCollectionInstallChoice> choices, bool keepUnresolved,
    PlaylistCollectionInstallPolicy policy, IReadOnlyCollection<PlaylistCollectionArtifact> acquired, IReadOnlySet<string> destinationTypeRefusedSourcePaths)
{
    /// <summary>取得物の照合から最終推定まで共有する、この収集の判定設定です。</summary>
    internal PlaylistCollectionInstallPolicy Policy { get; } = policy;
    /// <summary>同じ要求で照合した選択項目です。</summary>
    internal IReadOnlyList<PlaylistCollectionInstallChoice> Choices { get; } = choices;
    /// <summary>未確定差分を通常の保留に登録する段階かを表します。</summary>
    internal bool KeepUnresolved { get; } = keepUnresolved;
    /// <summary>すべての探索が完了した時点の取得物です。段階的な選択導入の受付ではnullです。</summary>
    internal IReadOnlyCollection<PlaylistCollectionArtifact> Acquired { get; } = acquired;
    /// <summary>先行受付で物理変更前に宛先種別衝突で拒否された作品の元パスです。この収集では再推定・再導入しません。</summary>
    internal IReadOnlySet<string> DestinationTypeRefusedSourcePaths { get; } = destinationTypeRefusedSourcePaths;
    /// <summary>受付中に所持済みと確認した選択MD5です。</summary>
    internal HashSet<string> AlreadyOwned { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>この受付で別の本体が先に選ばれ、次の受付で導入先を選び直す選択MD5です。</summary>
    internal HashSet<string> DeferredBodyMd5s { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>今回の受付で選んだ、対象MD5の実譜面を含む作品です。実際に保留へ公開されたかは実終端で確認します。</summary>
    internal List<(string Md5, ChartPackage Package)> SelectedCharts { get; } = [];
    /// <summary>今回の受付で処理した作品です。実際に保留へ公開されたかは実終端で確認します。</summary>
    internal IReadOnlyList<ChartPackage> ParticipatingPackages { get; set; } = [];
    /// <summary>追加本体も含めて今回の導入または保留登録へ渡した元パスです。確定後の公開失敗や手動復旧時に、必要な入力を保護します。</summary>
    internal IReadOnlyList<string> InstallInputPaths { get; set; } = [];
    /// <summary>配置後の保留登録が未確定の場合に回収から除く、比較に渡した全候補の実入力です。追加登録が不要と確定した場合は空です。</summary>
    internal IReadOnlyList<string> DeferredPendingRecoveryPaths { get; set; } = [];
    /// <summary>導入・保留登録へ渡した作品内の開始時未所持MD5です。実行終端で所持できたものに絞り、その集合を結果へ渡します。</summary>
    internal HashSet<string> NewPackageMd5Candidates { get; } = new(StringComparer.OrdinalIgnoreCase);
}
