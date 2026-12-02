using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.Models;

/// <summary>一つの取得物を一度だけ展開・発見した結果です。実際に読んだ譜面をMD5から参照します。</summary>
internal sealed class PlaylistCollectionArtifact
{
    private readonly ILookup<string, ChartPackage> byMd5;
    private readonly IReadOnlySet<ChartPackage> installable;
    private readonly int destinationAudioThreshold;

    /// <summary>一作品の同梱難易度を同じ入力に対応させ、別作品の物理範囲を混ぜません。</summary>
    internal PlaylistCollectionArtifact(IReadOnlyList<ChartPackage> packages, IReadOnlySet<ChartPackage> installable, int destinationAudioThreshold)
    {
        Packages = packages;
        this.installable = installable;
        this.destinationAudioThreshold = destinationAudioThreshold;
        byMd5 = packages.SelectMany(package => package.ChartEntries.Select(entry => (entry.Chart.Md5, Package: package)))
            .ToLookup(item => item.Md5, item => item.Package, StringComparer.OrdinalIgnoreCase);
        Md5s = byMd5.Select(group => group.Key).ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>取得物の実バイトから読んだMD5集合です。</summary>
    internal IReadOnlySet<string> Md5s { get; }

    /// <summary>一度だけ発見した独立の物理範囲です。</summary>
    internal IReadOnlyList<ChartPackage> Packages { get; }

    /// <summary>同じ実MD5を含む取得済み作品だけを発見順に返し、各受付で現在の新規候補を選び直せるようにします。</summary>
    internal IEnumerable<ChartPackage> FindChartCopies(string md5) => byMd5[md5];

    /// <summary>取得物の事前照合では、検査時に通常新規導入可能だったコピーを優先します。</summary>
    internal ChartPackage FindChart(string md5) => byMd5[md5].FirstOrDefault(installable.Contains) ?? byMd5[md5].FirstOrDefault();

    /// <summary>同じ譜面を含む本体か、対象差分に不足する音源を実相対配置で補える一意な本体かを確認します。</summary>
    internal bool MatchesBody(PlaylistCollectionArtifact chart, string md5) =>
        chart?.FindChart(md5) is ChartPackage diff && FindBody(diff, md5, installable, destinationAudioThreshold) != null;

    /// <summary>一作品で対象譜面を含むか、配置後に要求音源を補えることを現在の新規候補と設定で確認します。</summary>
    internal ChartPackage FindBody(ChartPackage diff, string md5, IReadOnlySet<ChartPackage> candidates, int threshold)
    {
        ChartPackage exact = byMd5[md5].FirstOrDefault(candidates.Contains);
        if (exact != null) { return exact; }
        PackageChartEntry selected = diff.ChartEntries.FirstOrDefault(entry => string.Equals(entry.Chart.Md5, md5, StringComparison.OrdinalIgnoreCase));
        if (selected == null) { return null; }
        PackageInstallSurfaceSnapshot source = diff.GetOrBuildInstallEstimationSurfaceSnapshot(out _);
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
            PackageInstallSurfaceSnapshot surface = body.GetOrBuildInstallEstimationSurfaceSnapshot(out _);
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

/// <summary>選択MD5を含む実取得物と、必要なら追加取得した本体候補です。</summary>
internal sealed record PlaylistCollectionInstallChoice(string Md5, PlaylistCollectionArtifact Chart, PlaylistCollectionArtifact Body = null);

/// <summary>一回の収集で、新規導入の認定と導入先の自動確定に使う開始時の設定です。</summary>
internal sealed record PlaylistCollectionInstallPolicy(bool RequireCompleteUsedResourcesForAutoInstall, int AutoNewInstallMinAudioHealth,
    int InstallDestinationAutoApplyMinAudioHealth, bool AutoApplyAmbiguousInstallDestination);

/// <summary>一回の受付に限った入力と終端事実です。世代変更や通知配送によらず呼出元へ確定結果を渡します。</summary>
internal sealed class PlaylistCollectionInstallBatch(IReadOnlyList<PlaylistCollectionInstallChoice> choices, bool keepUnresolved, CancellationToken token, PlaylistCollectionInstallPolicy policy)
{
    /// <summary>取得物の照合から最終推定まで共有する、この収集の判定設定です。</summary>
    internal PlaylistCollectionInstallPolicy Policy { get; } = policy;
    /// <summary>同じ要求で照合した選択項目です。</summary>
    internal IReadOnlyList<PlaylistCollectionInstallChoice> Choices { get; } = choices;
    /// <summary>全候補の試行を終え、未確定差分を通常の保留に登録する段階かを表します。</summary>
    internal bool KeepUnresolved { get; } = keepUnresolved;
    /// <summary>この要求だけの取消です。</summary>
    internal CancellationToken Token { get; } = token;
    /// <summary>受付中に所持済みと確認した選択MD5です。</summary>
    internal HashSet<string> AlreadyOwned { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>今回の受付で選んだ、対象MD5の実譜面を含む作品です。実際に保留へ公開されたかは実終端で確認します。</summary>
    internal List<(string Md5, ChartPackage Package)> SelectedCharts { get; } = [];
    /// <summary>追加本体も含めて今回の導入または保留登録へ渡した元パスです。確定後の公開失敗や手動復旧時に、必要な入力を保護します。</summary>
    internal IReadOnlyList<string> InstallInputPaths { get; set; } = [];
    /// <summary>実行と後始末を含む処理から返った結果です。</summary>
    internal PackageInstallCommandResult CommandResult { get; set; }
    /// <summary>キューの変更受付を解放する直前の選択MD5の所持・保留集合です。</summary>
    internal (HashSet<string> Owned, HashSet<string> Pending)? TerminalState { get; set; }
    /// <summary>完了までに発生した実処理の故障です。</summary>
    internal Exception Failure { get; set; }
}
