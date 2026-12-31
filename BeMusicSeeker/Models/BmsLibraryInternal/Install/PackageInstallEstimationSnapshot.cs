using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

internal sealed class PackageInstallSurfaceSnapshot
{
    public static PackageInstallSurfaceSnapshot Empty { get; } = new PackageInstallSurfaceSnapshot
    {
        IsComplete = false,
        SourcePath = string.Empty,
        SourceDirectory = string.Empty,
        BundledResources = new DirectoryResourceLookupCache.Entry(),
        SourceCandidateResources = new DirectoryResourceLookupCache.Entry(),
        ScanBackend = string.Empty
    };

    public string SourcePath { get; set; } = string.Empty;

    public string SourceDirectory { get; set; } = string.Empty;

    /// <summary>同じ入力パスでも異なる除外条件の列挙を使わないよう、取得時の設定を保持します。</summary>
    internal bool ExcludesUnnecessaryInstallFiles { get; init; }

    public DirectoryResourceLookupCache.Entry BundledResources { get; set; } = new DirectoryResourceLookupCache.Entry();

    public DirectoryResourceLookupCache.Entry SourceCandidateResources { get; set; } = new DirectoryResourceLookupCache.Entry();

    public long ScanMs { get; set; }

    public int ChartFileCount { get; set; }

    public int ResourceFileCount { get; set; }

    public int TrackedFileCount { get; set; }

    public long HashMaterializeMs { get; set; }

    public string ScanBackend { get; set; } = string.Empty;

    /// <summary>同梱資源の不存在を確定できる、成功した完全な列挙結果かを示します。</summary>
    public bool IsComplete { get; set; } = true;

    public bool ScanLimitExceeded { get; set; }

    public int VisitedFileSystemEntryCount { get; set; }

    public int MaxVisitedFileSystemEntryCount { get; set; }
}

internal sealed class PackageChartDiscoverySnapshot
{
    private List<PackageChartEntry> chartEntries = [];

    public string SourcePath { get; set; } = string.Empty;

    /// <summary>列挙が完了し、見つかった全譜面の読取りに成功した場合に限り真です。部分的な譜面一覧は保持します。</summary>
    public bool IsComplete { get; set; }

    public List<PackageChartEntry> ChartEntries
    {
        get
        {
            return [.. chartEntries.Where(entry => entry?.Chart != null)];
        }
        set
        {
            chartEntries = NormalizeChartEntries(value);
        }
    }

    internal void ReplaceChartEntries(IEnumerable<PackageChartEntry> entries)
    {
        chartEntries = NormalizeChartEntries(entries);
    }

    private static List<PackageChartEntry> NormalizeChartEntries(IEnumerable<PackageChartEntry> entries)
    {
        var normalizedEntries = new List<PackageChartEntry>();
        foreach (PackageChartEntry entry in entries ?? [])
        {
            PackageChartEntry snapshot = entry;
            if (snapshot?.Chart == null)
            {
                continue;
            }
            normalizedEntries.Add(snapshot);
        }
        return normalizedEntries;
    }

}

internal sealed class PackageInstallEstimationSnapshot
{
    public ChartFile RepresentativeChart { get; set; }

    /// <summary>取得済みの使用集合です。未捕捉のnullを正常な0件へ補完しません。</summary>
    public ChartResourceSnapshot DefinedResources { get; set; }

    /// <summary>個別譜面の不足を隠さないため、取得済み使用集合と、導入先ルートから実際の譜面配置までの相対ディレクトリを保持します。</summary>
    public IReadOnlyList<(ChartResourceSnapshot Resources, string RelativeDirectory)> TargetChartResources { get; set; } = [];

    public InstallEstimationMetadataProfile TargetMetadataProfile { get; set; } = InstallEstimationMetadataProfile.Empty;

    /// <summary>捕捉済み同梱索引です。未捕捉のnullと既知の空索引を区別します。</summary>
    public DirectoryResourceLookupCache.Entry BundledResources { get; set; }

    public DirectoryResourceLookupCache.Entry SourceCandidateResources { get; set; } = new DirectoryResourceLookupCache.Entry();

    public string SourceDirectory { get; set; } = string.Empty;

    public int ChartCount { get; set; }

    public int BundledAudioCount => BundledResources?.AudioFileNameHashCount ?? 0;

    public int BundledImageCount => BundledResources?.ImageFileNameHashCount ?? 0;

    public int BundledMovieCount => BundledResources?.MovieFileNameHashCount ?? 0;

    public long SourceSurfaceScanMs { get; set; }

    public int SourceSurfaceChartFileCount { get; set; }

    public int SourceSurfaceResourceFileCount { get; set; }

    public int SourceSurfaceTrackedFileCount { get; set; }

    public long SourceSurfaceHashMaterializeMs { get; set; }

    public bool SourceSurfaceCacheHit { get; set; }

    public bool SourceSurfaceBatchHit { get; set; }

    public string SourceSurfaceScanBackend { get; set; } = string.Empty;

    /// <summary>観測済みの同梱にない参照を欠損と判定できるかを示します。</summary>
    public bool SourceSurfaceIsComplete { get; set; } = true;

    public bool SourceSurfaceScanLimitExceeded { get; set; }

    public int SourceSurfaceVisitedFileSystemEntryCount { get; set; }

    public int SourceSurfaceMaxVisitedFileSystemEntryCount { get; set; }
}

/// <summary>入力元だけの確認状態です。未取得・既知0件・観測下限を区別します。</summary>
internal enum InstallEstimationSourceAudioStatus { Unverifiable, NoAudioReferences, Verified, LowerBound, ReinstallNotApplicable }

/// <summary>候補に依存しない同梱一致の観測結果です。同じ件数を候補の和集合集計へ再利用します。</summary>
internal readonly record struct InstallEstimationSourceAudio(int ObservedMatched, int? Required, InstallEstimationSourceAudioStatus Status)
{
    /// <summary>確定した要求の観測下限で90%以上を証明した場合だけ、両項目一致を要求します。</summary>
    internal InstallEstimationRelatedRule RelatedRule { get; } = Status is InstallEstimationSourceAudioStatus.Verified or InstallEstimationSourceAudioStatus.LowerBound
        && Required > 0 && 100L * ObservedMatched >= 90L * Required.Value
        ? InstallEstimationRelatedRule.BothFields : InstallEstimationRelatedRule.AnyField;

    /// <summary>率未定義の状態を0%や100%へ変換しない、操作内の診断理由です。</summary>
    internal string Reason => Status switch
    {
        InstallEstimationSourceAudioStatus.NoAudioReferences => "no_audio_references",
        InstallEstimationSourceAudioStatus.ReinstallNotApplicable => "reinstall_not_applicable",
        InstallEstimationSourceAudioStatus.Verified => RelatedRule == InstallEstimationRelatedRule.BothFields ? "source_audio_at_least_90" : "source_audio_below_90",
        InstallEstimationSourceAudioStatus.LowerBound when RelatedRule == InstallEstimationRelatedRule.BothFields => "source_audio_lower_bound_at_least_90",
        _ => "source_audio_unverifiable"
    };

    /// <summary>率を捏造せず、通常候補とハッシュ候補の同じ診断へ入力状態を渡します。</summary>
    internal string ToSummary() => $"sourceAudioObservedMatched={ObservedMatched} sourceAudioRequired={Required?.ToString() ?? "unknown"} sourceAudioStatus={Status} relatedRule={RelatedRule} relatedRuleReason={Reason}";

    /// <summary>捕捉済み要求と同梱だけを一回照合します。確認不能でも観測数を保持し、物理I/Oを行いません。</summary>
    internal static InstallEstimationSourceAudio Evaluate(ChartResourceSnapshot resources, DirectoryResourceLookupCache.Entry bundled, bool complete, bool scanLimitExceeded = false)
    {
        ISet<uint> supplied = bundled?.AudioRelativePathHashes;
        int observed = supplied == null || resources == null ? 0 : resources.AudioReferences.Count(reference => supplied.Contains(reference.RelativePathHash));
        if (resources == null || scanLimitExceeded)
        { return new(observed, resources?.AudioReferenceCount, InstallEstimationSourceAudioStatus.Unverifiable); }
        if (resources.AudioReferenceCount == 0) { return new(observed, 0, InstallEstimationSourceAudioStatus.NoAudioReferences); }
        return new(observed, resources.AudioReferenceCount, bundled == null ? InstallEstimationSourceAudioStatus.Unverifiable
            : complete || observed == resources.AudioReferenceCount ? InstallEstimationSourceAudioStatus.Verified : InstallEstimationSourceAudioStatus.LowerBound);
    }
}

internal static class PackageInstallEstimationSnapshotBuilder
{
    internal const int DefaultSourceSurfaceMaxVisitedFileSystemEntries = 50000;

    /// <summary>取得済み個別参照と相対配置を一度捕捉し、同じ列からルート要求集合と譜面別評価を作ります。事前捕捉入力は同一package・対象entry列に対応させ、nullだけを未捕捉として扱います。</summary>
    internal static PackageInstallEstimationSnapshot Build(ChartPackage package, IEnumerable<PackageChartEntry> targetEntries, PackageInstallSurfaceSnapshot installSurfaceSnapshot, bool sourceSurfaceCacheHit, bool sourceSurfaceBatchHit = false, ChartResourceSnapshot definedResources = null,
        IReadOnlyList<(ChartResourceSnapshot Resources, string RelativeDirectory)> targetChartResources = null)
    {
        List<PackageChartEntry> normalizedTargetEntries = NormalizeEntries(targetEntries);
        PackageChartEntry representativeEntry = SelectRepresentativeEntry(normalizedTargetEntries);
        IReadOnlyList<(ChartResourceSnapshot Resources, string RelativeDirectory)> capturedResources = targetChartResources
            ?? CaptureTargetChartResources(package?.path, normalizedTargetEntries);
        return new PackageInstallEstimationSnapshot
        {
            RepresentativeChart = representativeEntry?.Chart,
            DefinedResources = definedResources ?? ChartResourceSnapshot.CreatePlacedAggregate(capturedResources.Select(item => (item.Resources.ResourceReferences, item.RelativeDirectory))),
            TargetMetadataProfile = BuildTargetMetadataProfile(normalizedTargetEntries),
            TargetChartResources = capturedResources,
            BundledResources = installSurfaceSnapshot?.BundledResources?.Clone(),
            SourceCandidateResources = installSurfaceSnapshot?.SourceCandidateResources?.Clone() ?? new DirectoryResourceLookupCache.Entry(),
            SourceDirectory = installSurfaceSnapshot?.SourceDirectory ?? ResolveSourceDirectory(package?.path),
            ChartCount = normalizedTargetEntries.Count,
            SourceSurfaceScanMs = installSurfaceSnapshot?.ScanMs ?? 0L,
            SourceSurfaceChartFileCount = installSurfaceSnapshot?.ChartFileCount ?? 0,
            SourceSurfaceResourceFileCount = installSurfaceSnapshot?.ResourceFileCount ?? 0,
            SourceSurfaceTrackedFileCount = installSurfaceSnapshot?.TrackedFileCount ?? 0,
            SourceSurfaceHashMaterializeMs = installSurfaceSnapshot?.HashMaterializeMs ?? 0L,
            SourceSurfaceCacheHit = sourceSurfaceCacheHit,
            SourceSurfaceBatchHit = sourceSurfaceBatchHit,
            SourceSurfaceScanBackend = installSurfaceSnapshot?.ScanBackend ?? string.Empty,
            SourceSurfaceIsComplete = installSurfaceSnapshot?.IsComplete == true,
            SourceSurfaceScanLimitExceeded = installSurfaceSnapshot?.ScanLimitExceeded ?? false,
            SourceSurfaceVisitedFileSystemEntryCount = installSurfaceSnapshot?.VisitedFileSystemEntryCount ?? 0,
            SourceSurfaceMaxVisitedFileSystemEntryCount = installSurfaceSnapshot?.MaxVisitedFileSystemEntryCount ?? 0
        };
    }

    /// <summary>同一packageの対象entry列から個別参照と実導入の相対位置を捕捉します。既存の入力型判定を共有でき、既知空列では存在確認を行いません。取得済み原参照を変更・再取得しません。</summary>
    internal static IReadOnlyList<(ChartResourceSnapshot Resources, string RelativeDirectory)> CaptureTargetChartResources(string sourceRootPath,
        IReadOnlyList<PackageChartEntry> entries, bool? isDirectoryPackage = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count == 0) { return []; }
        bool directoryPackage = isDirectoryPackage ?? (!string.IsNullOrWhiteSpace(sourceRootPath) && LongPathFileSystem.DirectoryExists(sourceRootPath));
        return entries.Select(entry => (ChartResourceSnapshot.Create(entry.Chart),
            Path.GetDirectoryName(PackageInstallDestinationMap.GetRelativeChartPath(sourceRootPath, entry.Chart.Path, directoryPackage)) ?? string.Empty)).ToArray();
    }

    /// <summary>
    /// 単独譜面は導入先直下に配置し、代表譜面の親を同梱範囲とみなさず推定入力を作ります。
    /// </summary>
    internal static PackageInstallEstimationSnapshot BuildForLooseEntries(IEnumerable<PackageChartEntry> targetEntries)
    {
        List<PackageChartEntry> normalizedTargetEntries = NormalizeEntries(targetEntries);
        PackageChartEntry representativeEntry = SelectRepresentativeEntry(normalizedTargetEntries);
        string sourcePath = representativeEntry?.Chart?.Path ?? string.Empty;
        PackageInstallSurfaceSnapshot sourceSurfaceSnapshot = CreateFileInstallSurfaceSnapshot(sourcePath, ResolveSourceDirectory(sourcePath));
        return new PackageInstallEstimationSnapshot
        {
            RepresentativeChart = representativeEntry?.Chart,
            DefinedResources = ChartResourceSnapshot.CreateAggregate(normalizedTargetEntries.Select(entry => entry.Chart)),
            TargetMetadataProfile = BuildTargetMetadataProfile(normalizedTargetEntries),
            TargetChartResources = normalizedTargetEntries.Select(entry => (ChartResourceSnapshot.Create(entry.Chart), string.Empty)).ToArray(),
            BundledResources = sourceSurfaceSnapshot.BundledResources.Clone(),
            SourceCandidateResources = sourceSurfaceSnapshot.SourceCandidateResources.Clone(),
            SourceDirectory = sourceSurfaceSnapshot.SourceDirectory,
            ChartCount = normalizedTargetEntries.Count,
            SourceSurfaceScanMs = sourceSurfaceSnapshot.ScanMs,
            SourceSurfaceChartFileCount = sourceSurfaceSnapshot.ChartFileCount,
            SourceSurfaceResourceFileCount = sourceSurfaceSnapshot.ResourceFileCount,
            SourceSurfaceTrackedFileCount = sourceSurfaceSnapshot.TrackedFileCount,
            SourceSurfaceHashMaterializeMs = sourceSurfaceSnapshot.HashMaterializeMs,
            SourceSurfaceCacheHit = false,
            SourceSurfaceBatchHit = false,
            SourceSurfaceScanBackend = sourceSurfaceSnapshot.ScanBackend,
            SourceSurfaceIsComplete = sourceSurfaceSnapshot.IsComplete,
            SourceSurfaceScanLimitExceeded = sourceSurfaceSnapshot.ScanLimitExceeded,
            SourceSurfaceVisitedFileSystemEntryCount = sourceSurfaceSnapshot.VisitedFileSystemEntryCount,
            SourceSurfaceMaxVisitedFileSystemEntryCount = sourceSurfaceSnapshot.MaxVisitedFileSystemEntryCount
        };
    }

    internal static PackageInstallSurfaceSnapshot BuildSharedInstallSurfaceSnapshot(string sourcePath, string sourceDirectory, SourceSurfaceEntryView sourceSurface, bool includeBundledResources)
    {
        DirectoryResourceLookupCache.Entry resourceEntry = sourceSurface?.ResourceEntry?.Clone() ?? new DirectoryResourceLookupCache.Entry();
        return new PackageInstallSurfaceSnapshot
        {
            SourcePath = sourcePath ?? string.Empty,
            SourceDirectory = sourceDirectory ?? string.Empty,
            BundledResources = includeBundledResources ? resourceEntry.Clone() : new DirectoryResourceLookupCache.Entry(),
            SourceCandidateResources = resourceEntry,
            ScanMs = 0L,
            ChartFileCount = sourceSurface?.ChartFileCount ?? 0,
            ResourceFileCount = sourceSurface?.ResourceFileCount ?? 0,
            TrackedFileCount = sourceSurface?.TrackedFileCount ?? 0,
            HashMaterializeMs = 0L,
            ScanBackend = sourceSurface?.ScanBackend ?? string.Empty,
            IsComplete = !includeBundledResources || sourceSurface?.IsComplete == true,
            ScanLimitExceeded = sourceSurface?.ScanLimitExceeded ?? false,
            VisitedFileSystemEntryCount = sourceSurface?.VisitedFileSystemEntryCount ?? 0,
            MaxVisitedFileSystemEntryCount = sourceSurface?.MaxVisitedFileSystemEntryCount ?? 0
        };
    }

    /// <summary>対象の譜面一覧と完全性を取得します。通常の遅延getterは従来どおり不完全な観測列も保持します。</summary>
    internal static PackageChartDiscoverySnapshot BuildPackageChartDiscoverySnapshot(string packagePath)
        => BuildPackageChartDiscoverySnapshot(packagePath, out _);

    /// <summary>同じ取得の完全性と短命な原因を返します。復元試行は不完全を拒否し、例外は長命snapshotへ保存しません。</summary>
    /// <param name="packagePath">取得する物理単位です。</param>
    /// <param name="failure">属性・列挙・譜面読取りが失敗した原因です。</param>
    /// <param name="knownDirectory">同じ復元要求で属性取得済みの場合だけ渡す実kindです。source属性を再取得しません。</param>
    /// <param name="excludedInstallEntries">保留復元で除外規則を適用する場合に、除外した項目の集計先を渡します。</param>
    internal static PackageChartDiscoverySnapshot BuildPackageChartDiscoverySnapshot(string packagePath, out Exception failure,
        bool? knownDirectory = null, HashSet<string> excludedInstallEntries = null)
    {
        failure = null;
        var snapshot = new PackageChartDiscoverySnapshot();
        try
        {
            string normalizedPath = LongPathFileSystem.NormalizePathForStorage(packagePath);
            snapshot.SourcePath = normalizedPath;
            bool directory = knownDirectory ?? (LongPathFileSystem.GetAttributes(normalizedPath) & FileAttributes.Directory) != 0;
            if (BmsLibraryPackageInstallService.ExcludeDiscoveryEntry(normalizedPath, directory, excludedInstallEntries))
            {
                snapshot.IsComplete = true;
                return snapshot;
            }
            IReadOnlyCollection<string> chartPaths;
            RootFileEnumerationResult enumeration = null;
            if (directory)
            {
                enumeration = EnumerateChartsOnlyFastOnly(normalizedPath, excludedInstallEntries);
                chartPaths = enumeration.GetPaths(ChartDirectoryScanBuilder.ChartGroupName);
            }
            else if (ChartFileKindResolver.IsSupportedChartFilePath(normalizedPath)) { chartPaths = [normalizedPath]; }
            else { chartPaths = []; }
            List<PackageChartEntry> entries = [];
            foreach (string path in chartPaths)
            {
                var entry = PackageChartEntry.FromPath(path, out _, out Exception readFailure);
                failure ??= readFailure;
                if (entry != null) { entries.Add(entry); }
                else { failure ??= new IOException(string.Format(Resources.Error_PendingChartUnreadableFormat, path)); }
            }
            snapshot.ChartEntries = entries;
            if (enumeration != null && (!enumeration.Success || !enumeration.IsComplete))
            {
                failure ??= new IOException(string.Format(Resources.Error_PendingChartEnumerationFailedFormat, normalizedPath, enumeration.ErrorReason, enumeration.IncompleteReason));
            }
            snapshot.IsComplete = failure == null && (enumeration != null || entries.Count == 1);
        }
        catch (Exception exception) { failure = exception; }
        return snapshot;
    }

    /// <summary>
    /// <paramref name="packagePath"/> がディレクトリ型パッケージの場合だけ再帰列挙し、上限超過以外の部分資源は従来どおり推定入力へ渡します。
    /// </summary>
    /// <param name="excludeUnnecessaryInstallFiles">今回の導入で同梱しないファイルとディレクトリ配下を除外します。</param>
    internal static PackageInstallSurfaceSnapshot BuildPackageInstallSurfaceSnapshot(string packagePath, bool excludeUnnecessaryInstallFiles = false)
    {
        return BuildPackageInstallSurfaceSnapshot(packagePath, DefaultSourceSurfaceMaxVisitedFileSystemEntries, excludeUnnecessaryInstallFiles);
    }

    /// <summary>
    /// ディレクトリ型パッケージだけに <paramref name="maxVisitedFileSystemEntryCount"/> を適用し、不完全な列挙の状態と観測件数を診断します。
    /// </summary>
    internal static PackageInstallSurfaceSnapshot BuildPackageInstallSurfaceSnapshot(string packagePath, int maxVisitedFileSystemEntryCount,
        bool excludeUnnecessaryInstallFiles = false)
    {
        if (string.IsNullOrWhiteSpace(packagePath))
        {
            return PackageInstallSurfaceSnapshot.Empty;
        }

        string normalizedPath;
        try
        {
            normalizedPath = LongPathFileSystem.NormalizePathForStorage(packagePath);
        }
        catch
        {
            return PackageInstallSurfaceSnapshot.Empty;
        }

        if (LongPathFileSystem.DirectoryExists(normalizedPath))
        {
            return BuildDirectoryInstallSurfaceSnapshot(normalizedPath, normalizedPath,
                EnumerateSourceSurfaceBounded(normalizedPath, maxVisitedFileSystemEntryCount, excludeUnnecessaryInstallFiles),
                excludeUnnecessaryInstallFiles);
        }

        string sourceDirectory = ResolveSourceDirectory(normalizedPath);
        return CreateFileInstallSurfaceSnapshot(normalizedPath, sourceDirectory, excludeUnnecessaryInstallFiles);
    }

    /// <summary>同じ列挙結果から観測済み資源と完全性を捕捉します。通常失敗の部分資源を推定入力から除外しません。</summary>
    /// <param name="excludeUnnecessaryInstallFiles">この列挙で使った不要ファイルの除外設定です。</param>
    internal static PackageInstallSurfaceSnapshot BuildDirectoryInstallSurfaceSnapshot(string sourcePath, string sourceDirectory, RootFileEnumerationResult enumerationResult,
        bool excludeUnnecessaryInstallFiles = false)
    {
        int chartFileCount = enumerationResult.GetPaths(ChartDirectoryScanBuilder.ChartGroupName).Count;
        int resourceFileCount = CountDistinctPaths(
            enumerationResult.GetPaths(ChartDirectoryScanBuilder.AudioGroupName),
            enumerationResult.GetPaths(ChartDirectoryScanBuilder.ImageGroupName),
            enumerationResult.GetPaths(ChartDirectoryScanBuilder.MovieGroupName));
        int trackedFileCount = CountDistinctPaths(
            enumerationResult.GetPaths(ChartDirectoryScanBuilder.ChartGroupName),
            enumerationResult.GetPaths(ChartDirectoryScanBuilder.AudioGroupName),
            enumerationResult.GetPaths(ChartDirectoryScanBuilder.ImageGroupName),
            enumerationResult.GetPaths(ChartDirectoryScanBuilder.MovieGroupName));
        if (!enumerationResult.Success || !enumerationResult.IsComplete || enumerationResult.ScanLimitExceeded)
        {
            try
            {
                Ribbit.Logging.NLogWrapper.FileLogger?.Warn(
                    "package_install_source_surface_incomplete root={0} success={1} complete={2} limitExceeded={3} observedChartFiles={4} observedResourceFiles={5} observedTrackedFiles={6} reason={7}",
                    sourceDirectory, enumerationResult.Success, enumerationResult.IsComplete, enumerationResult.ScanLimitExceeded,
                    chartFileCount, resourceFileCount, trackedFileCount, RootFileEnumerationService.GetNonAuthoritativeReason(enumerationResult));
            }
            catch
            {
                // 任意の診断出力で、通常の部分結果を使う既存の推定条件を変えない。
            }
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        // 通常の外部失敗では取得済み資源を保ち、従来どおり上限超過だけで破棄する。
        DirectoryResourceLookupCache.Entry entry = enumerationResult?.ScanLimitExceeded == true
            ? new DirectoryResourceLookupCache.Entry()
            : CreateResourceEntryFromEnumeration(sourceDirectory, enumerationResult);
        stopwatch.Stop();
        return new PackageInstallSurfaceSnapshot
        {
            SourcePath = sourcePath,
            SourceDirectory = sourceDirectory,
            ExcludesUnnecessaryInstallFiles = excludeUnnecessaryInstallFiles,
            BundledResources = entry,
            SourceCandidateResources = entry.Clone(),
            ScanMs = enumerationResult?.EnumerationMs ?? 0L,
            ChartFileCount = chartFileCount,
            ResourceFileCount = resourceFileCount,
            TrackedFileCount = trackedFileCount,
            HashMaterializeMs = stopwatch.ElapsedMilliseconds,
            ScanBackend = enumerationResult?.BackendName ?? "bounded_fast_source_surface",
            IsComplete = enumerationResult.Success && enumerationResult.IsComplete && !enumerationResult.ScanLimitExceeded,
            ScanLimitExceeded = enumerationResult?.ScanLimitExceeded ?? false,
            VisitedFileSystemEntryCount = enumerationResult?.VisitedFileSystemEntryCount ?? 0,
            MaxVisitedFileSystemEntryCount = enumerationResult?.MaxVisitedFileSystemEntryCount ?? 0
        };
    }

    private static PackageInstallSurfaceSnapshot CreateFileInstallSurfaceSnapshot(string sourcePath, string sourceDirectory,
        bool excludeUnnecessaryInstallFiles = false)
    {
        return new PackageInstallSurfaceSnapshot
        {
            SourcePath = sourcePath,
            SourceDirectory = sourceDirectory,
            ExcludesUnnecessaryInstallFiles = excludeUnnecessaryInstallFiles,
            BundledResources = new DirectoryResourceLookupCache.Entry(),
            SourceCandidateResources = new DirectoryResourceLookupCache.Entry(),
            ScanMs = 0L,
            ChartFileCount = 0,
            ResourceFileCount = 0,
            TrackedFileCount = 0,
            HashMaterializeMs = 0L,
            ScanBackend = string.Empty,
            ScanLimitExceeded = false,
            VisitedFileSystemEntryCount = 0,
            MaxVisitedFileSystemEntryCount = 0
        };
    }

    private static DirectoryResourceLookupCache.Entry CreateResourceEntryFromEnumeration(string rootDirectory, RootFileEnumerationResult enumerationResult)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory) || !LongPathFileSystem.DirectoryExists(rootDirectory))
        {
            return new DirectoryResourceLookupCache.Entry();
        }

        return ResourceSurfaceMaterializer.CreateSingleRootEntry(
            rootDirectory,
            enumerationResult?.GetPaths(ChartDirectoryScanBuilder.AudioGroupName) ?? [],
            enumerationResult?.GetPaths(ChartDirectoryScanBuilder.ImageGroupName) ?? [],
            enumerationResult?.GetPaths(ChartDirectoryScanBuilder.MovieGroupName) ?? []);
    }

    private static RootFileEnumerationResult EnumerateChartsOnlyFastOnly(string rootDirectory, HashSet<string> excludedInstallEntries)
    {
        FastRootFileEnumerator enumerator = excludedInstallEntries == null
            ? new FastRootFileEnumerator()
            : new FastRootFileEnumerator(
                path => BmsLibraryPackageInstallService.ExcludeDiscoveryEntry(path, directoryEntry: false, excludedInstallEntries),
                path => BmsLibraryPackageInstallService.ExcludeDiscoveryEntry(path, directoryEntry: true, excludedInstallEntries));
        return enumerator.EnumerateFiles(
            [rootDirectory],
            [
                new RootFileEnumerationGroup(ChartDirectoryScanBuilder.ChartGroupName, ChartDirectoryScanBuilder.ChartExtensions)
            ]);
    }

    private static RootFileEnumerationResult EnumerateSourceSurfaceBounded(string rootDirectory, int maxVisitedFileSystemEntryCount,
        bool excludeUnnecessaryInstallFiles)
    {
        return new BoundedSourceSurfaceEnumerator(maxVisitedFileSystemEntryCount, excludeUnnecessaryInstallFiles).EnumerateFiles(
            [rootDirectory],
            ChartDirectoryScanBuilder.CreateDefaultEnumerationGroups(includeAllFiles: false));
    }

    private static int CountDistinctPaths(params IReadOnlyCollection<string>[] groups)
    {
        return (groups ?? [])
            .Where(group => group != null)
            .SelectMany(group => group)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
    }

    private static List<PackageChartEntry> NormalizeEntries(IEnumerable<PackageChartEntry> targetEntries)
    {
        return [.. (targetEntries ?? []).Where(entry => entry?.Chart != null)];
    }

    private static PackageChartEntry SelectRepresentativeEntry(IReadOnlyCollection<PackageChartEntry> targetEntries)
    {
        return targetEntries?
            .Where(entry => entry?.Chart != null)
            .OrderByDescending(entry => entry.ResourceSnapshot.TotalReferenceCount)
            .FirstOrDefault();
    }

    private static string ResolveSourceDirectory(string packagePath)
    {
        if (string.IsNullOrWhiteSpace(packagePath))
        {
            return string.Empty;
        }

        try
        {
            string normalizedPath = LongPathFileSystem.NormalizePathForStorage(packagePath);
            if (LongPathFileSystem.DirectoryExists(normalizedPath))
            {
                return LongPathFileSystem.TrimTrailingDirectorySeparators(normalizedPath);
            }
            return Path.GetDirectoryName(normalizedPath) ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>原題と、BMSの元作者・bmsonの現在の作者から対象群の実在最頻ペアを作り、資源評価とハッシュ候補評価で共用します。</summary>
    internal static InstallEstimationMetadataProfile BuildTargetMetadataProfile(IEnumerable<PackageChartEntry> targetEntries)
    {
        return InstallEstimationMetadataNormalizer.BuildProfile(
            (targetEntries ?? [])
                .Select(entry => entry?.Chart)
                .Where(chart => chart != null)
                .Select(ProjectMetadataRecord));
    }

    /// <summary>
    /// 譜面1件から照合用の原題・作者・パスを射影します。BMSは原題と元作者、bmsonは原題と副作者を連結した現在の作者を使います。
    /// 導入先推定と保留パッケージの分け方で同じ射影を共用し、二つの判定が異なる入力で同じ作品を判断しないようにします。
    /// </summary>
    internal static (string Title, string Artist, string Path) ProjectMetadataRecord(ChartFile chart)
        => (chart.RawTitle ?? string.Empty,
            (chart.Kind == ChartFileKind.Bms ? chart.RawArtist : chart.Artist) ?? string.Empty,
            chart.Path ?? string.Empty);
}
