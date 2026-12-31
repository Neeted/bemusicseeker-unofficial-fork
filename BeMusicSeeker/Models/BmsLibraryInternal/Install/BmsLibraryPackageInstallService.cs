using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using Microsoft.VisualBasic.FileIO;
using Newtonsoft.Json;
using Ribbit.Util.Extensions;
using MessageBoxImage = BeMusicSeeker.Models.UiDialogIcon;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

internal enum ComponentMoveDecision
{
    Move,
    Overwrite,
    SkipSame,
    SkipOlderOrEqual
}

internal sealed class ComponentMovePlanItem
{
    public string SourcePath { get; set; }

    public string DestinationPath { get; set; }
}

internal sealed class ComponentMovePlanBuildResult
{
    public List<ComponentMovePlanItem> PlanItems { get; } = [];

    public int SkippedByExclusion { get; set; }
}

/// <summary>
/// Immutable package-source target captured before a pending mutation starts.
/// Filesystem work consumes only this frozen path and package metadata.
/// </summary>
internal sealed class PendingPackageSourceDeletionTarget
{
    internal PendingPackageSourceDeletionTarget(ChartPackage package)
    {
        Package = package ?? throw new ArgumentNullException(nameof(package));
        Path = package.path;
        DeleteParent = package.delete_parent;
    }

    internal ChartPackage Package { get; }

    internal string Path { get; }

    internal bool DeleteParent { get; }

}

/// <summary>
/// Executes pending/package workflows against caller-owned state snapshots.
/// The facade must acquire the required locks before invoking this service.
/// </summary>
internal sealed partial class BmsLibraryPackageInstallService
{
    private sealed class RequiredArchiveMetadataRestoreException : Exception
    {
        public RequiredArchiveMetadataRestoreException(string restoredPath, string detailMessage, Exception cause = null)
            : base(detailMessage, cause)
        {
            RestoredPath = restoredPath;
        }

        public RequiredArchiveMetadataRestoreException() : base()
        {
        }

        public RequiredArchiveMetadataRestoreException(string message) : base(message)
        {
        }

        public RequiredArchiveMetadataRestoreException(string message, Exception innerException) : base(message, innerException)
        {
        }

        public string RestoredPath { get; }
    }

    public static readonly TimeSpan SmartComponentOverwriteTimeTolerance = TimeSpan.FromSeconds(2.0);

    private readonly BmsLibraryLibraryFileOperationsService libraryFileOperationsService = new();

    public static bool IsSmartOverwriteProtectedExtension(string filePath)
        => DuplicateMergeSafetyPolicy.Classify(filePath) == DuplicateMergeFileCategory.Protected;

    /// <summary>宛先に同名ファイルがあるとき、保護設定で別名を必要とする衝突です。</summary>
    internal static bool ShouldRenameProtectedCollision(string filePath, ComponentMoveDecision decision)
        => decision != ComponentMoveDecision.SkipSame && IsSmartOverwriteProtectedExtension(filePath);

    /// <summary>
    /// 異なる宛先型を拒否した後、同じ型のコンポーネント衝突に対する既存ポリシーを決定します。
    /// </summary>
    /// <param name="srcFilePath">コンポーネントの元ファイル。</param>
    /// <param name="dstFilePath">コンポーネントの宛先ファイル。</param>
    public ComponentMoveDecision DecideComponentMove(string srcFilePath, string dstFilePath)
        => DecideComponentMove(srcFilePath, dstFilePath, ObservePhysicalFile, hasEntry: null);

    private static string ObservePhysicalFile(string path) => LongPathFileSystem.FileExists(path) ? path : null;

    private static ComponentMoveDecision DecideComponentMove(string source, string destination,
        Func<string, string> observeFile, Func<string, bool, bool> hasEntry)
    {
        FileDbMutationDestinationTypeGuard.ValidatePath(source, destination, expectedIsDirectory: false, hasEntry);
        return observeFile(destination) is { } existingFile
            ? DecideSmartComponentOverwrite(LongPathFileSystem.GetFileMetadata(source), LongPathFileSystem.GetFileMetadata(existingFile))
            : ComponentMoveDecision.Move;
    }

    /// <summary>同じ位置に存在する通常の同梱ファイルのスマート上書き。実ファイルの型確認は呼出元が担当します。</summary>
    internal static ComponentMoveDecision DecideSmartComponentOverwrite(
        LongPathFileSystem.FileMetadata source, LongPathFileSystem.FileMetadata destination)
    {
        if (source.Length == destination.Length
            && (source.LastWriteTimeUtc - destination.LastWriteTimeUtc).Duration() <= SmartComponentOverwriteTimeTolerance)
        {
            return ComponentMoveDecision.SkipSame;
        }
        return source.LastWriteTimeUtc > destination.LastWriteTimeUtc ? ComponentMoveDecision.Overwrite : ComponentMoveDecision.SkipOlderOrEqual;
    }

    public bool IsSamePath(string path1, string path2)
    {
        try
        {
            return string.Equals(Path.GetFullPath(path1), Path.GetFullPath(path2), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(path1, path2, StringComparison.OrdinalIgnoreCase);
        }
    }

    public string GetRelativePathFromDirectory(string rootDirectory, string targetPath)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
        {
            return Path.GetFileName(targetPath);
        }
        string normalizedRootDirectory = rootDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!targetPath.StartsWith(normalizedRootDirectory, StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetFileName(targetPath);
        }
        return targetPath.Substring(normalizedRootDirectory.Length);
    }

    /// <summary>同梱ファイルの配置先を求めます。不要ファイル除外は導入の呼出元が指定します。</summary>
    public ComponentMovePlanBuildResult BuildComponentMovePlan(IEnumerable<string> installComponentFiles, string destinationDirectory, ISet<string> excludedComponentPaths, bool excludeUnnecessaryInstallFiles = false)
    {
        var result = new ComponentMovePlanBuildResult();
        HashSet<string> excludedPathSet = ((excludedComponentPaths != null && excludedComponentPaths.Count > 0) ? new HashSet<string>(excludedComponentPaths, StringComparer.OrdinalIgnoreCase) : null);
        foreach (string installComponentFile in installComponentFiles ?? [])
        {
            if (LongPathFileSystem.FileExists(installComponentFile))
            {
                if (excludeUnnecessaryInstallFiles && InstallFileExclusion.IsFileExcluded(installComponentFile)) { continue; }
                if (excludedPathSet != null && excludedPathSet.Contains(installComponentFile))
                {
                    result.SkippedByExclusion++;
                    continue;
                }
                result.PlanItems.Add(new ComponentMovePlanItem
                {
                    SourcePath = installComponentFile,
                    DestinationPath = Path.Combine(destinationDirectory, Path.GetFileName(installComponentFile))
                });
                continue;
            }
            if (!LongPathFileSystem.DirectoryExists(installComponentFile))
            {
                throw new FileNotFoundException("Component path was not found.", installComponentFile);
            }
            string destinationRoot = Path.Combine(destinationDirectory, Path.GetFileName(installComponentFile));
            IEnumerable<string> files = excludeUnnecessaryInstallFiles
                ? CaptureInstallSourceContents(installComponentFile, isDirectory: true).Files
                : LongPathFileSystem.EnumerateFiles(installComponentFile, "*", System.IO.SearchOption.AllDirectories);
            foreach (string path in files)
            {
                if (excludedPathSet != null && excludedPathSet.Contains(path))
                {
                    result.SkippedByExclusion++;
                    continue;
                }
                result.PlanItems.Add(new ComponentMovePlanItem
                {
                    SourcePath = path,
                    DestinationPath = Path.Combine(destinationRoot, GetRelativePathFromDirectory(installComponentFile, path))
                });
            }
        }
        return result;
    }

    /// <summary>導入前の同梱物の件数判定に使う、不要ファイルを除いた元ファイルを捕捉します。</summary>
    internal static IReadOnlyList<string> CaptureInstallPlacementFiles(string sourcePath, bool isDirectory)
        => CaptureInstallSourceContents(sourcePath, isDirectory).Files;

    private sealed class InstallSourceContents
    {
        internal List<string> Files { get; } = [];
        internal List<string> Directories { get; } = [];
        internal List<string> EmptyDirectories { get; } = [];
        internal HashSet<string> ExcludedFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal List<string> ExcludedDirectories { get; } = [];
        internal int ExcludedCount => ExcludedFiles.Count + ExcludedDirectories.Count;
    }

    private static InstallSourceContents CaptureInstallSourceContents(string sourcePath, bool isDirectory)
    {
        var contents = new InstallSourceContents();
        void AddFile(string path)
        {
            if (InstallFileExclusion.IsFileExcluded(path)) { contents.ExcludedFiles.Add(path); }
            else { contents.Files.Add(path); }
        }
        if (!isDirectory)
        {
            AddFile(sourcePath);
            return contents;
        }

        Stack<string> remaining = new([LongPathFileSystem.NormalizePathForStorage(sourcePath)]);
        while (remaining.TryPop(out string directory))
        {
            if (InstallFileExclusion.IsDirectoryExcluded(directory))
            {
                contents.ExcludedDirectories.Add(directory);
                continue;
            }
            (List<string> files, List<string> children) = LongPathFileSystem.ListDirectory(directory, static _ => true);
            contents.Directories.Add(directory);
            if (files.Count == 0 && children.Count == 0) { contents.EmptyDirectories.Add(directory); }
            foreach (string file in files) { AddFile(file); }
            for (int index = children.Count - 1; index >= 0; index--) { remaining.Push(children[index]); }
        }
        return contents;
    }

    private static bool IsExcludedInstallSourceFile(string path, string sourcePath, InstallSourceContents contents)
        => !string.IsNullOrWhiteSpace(path) && contents != null
            && (contents.ExcludedFiles.Contains(path)
                || (contents.ExcludedDirectories.Count > 0 && IsSameOrContainedPath(path, sourcePath)
                    && InstallFileExclusion.IsDirectoryExcluded(Path.GetDirectoryName(path))));

    private static ISet<string> BuildComponentExclusionSet(IEnumerable<string> excludedComponentPaths, IEnumerable<PackageChartEntry> chartEntries)
    {
        var excludedPathSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (excludedComponentPaths != null)
        {
            foreach (string path in excludedComponentPaths)
            {
                if (!string.IsNullOrWhiteSpace(path))
                {
                    excludedPathSet.Add(path);
                }
            }
        }
        foreach (PackageChartEntry entry in chartEntries ?? [])
        {
            string chartPath = entry?.Chart?.Path;
            if (!string.IsNullOrWhiteSpace(chartPath))
            {
                excludedPathSet.Add(chartPath);
            }
        }
        return excludedPathSet;
    }

    private static List<PackageChartEntry> SelectInstallTargetEntries(IEnumerable<PackageChartEntry> entries,
        ISet<string> installComponentPathSet, string sourcePath, bool isSingleFile)
    {
        entries ??= [];
        if (isSingleFile)
        {
            return [.. entries.Where(entry => !string.IsNullOrWhiteSpace(entry?.Chart?.Path) && installComponentPathSet.Contains(entry.Chart.Path))];
        }

        string normalizedSourceRoot = sourcePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return [.. entries.Where(entry => !string.IsNullOrWhiteSpace(entry?.Chart?.Path)
            && (installComponentPathSet.Contains(entry.Chart.Path)
                || entry.Chart.Path.StartsWith(normalizedSourceRoot, StringComparison.OrdinalIgnoreCase)))];
    }

    /// <summary>導入対象と同梱元から除くパスを確定します。既に所持のため譜面を移さなくても、それを通常の同梱ファイルへ戻しません。</summary>
    internal static (List<PackageChartEntry> Charts, ISet<string> ExcludedComponents) SelectPackagePlacementInputs(
        IEnumerable<PackageChartEntry> entries, ISet<string> componentPaths, string sourcePath,
        bool isSingleFile, IPrimaryHashLookup hashesToSkip, ISet<string> additionalExclusions = null)
    {
        List<PackageChartEntry> selected = SelectInstallTargetEntries(entries, componentPaths, sourcePath, isSingleFile);
        ISet<string> excluded = BuildComponentExclusionSet(additionalExclusions, selected);
        if (hashesToSkip == null) { return (selected, excluded); }

        var skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (PackageChartEntry entry in selected)
        {
            if (ChartLookupKey.GetPrimaryHash(entry.Chart) is { Length: > 0 } key && hashesToSkip.ContainsPrimaryHash(key))
            {
                skipped.Add(entry.Chart.Path);
            }
        }
        if (skipped.Count != 0) { selected = [.. selected.Where(entry => !skipped.Contains(entry.Chart.Path))]; }
        return (selected, excluded);
    }

    private static string BuildDestinationChartPath(string sourceRootPath, string destinationDirectory, string chartPath)
    {
        string relativePath = PackageInstallDestinationMap.GetRelativeChartPath(sourceRootPath, chartPath);
        return string.IsNullOrWhiteSpace(relativePath) ? string.Empty : Path.Combine(destinationDirectory, relativePath);
    }

    /// <summary>既に使用するファイル・ディレクトリを避けて、所持譜面の名前に「_」を順に付けます。存在の観測と書込みは行いません。</summary>
    internal static string FindAvailableChartDestination(string destinationChartPath, Func<string, bool> isOccupied)
    {
        while (!string.IsNullOrWhiteSpace(destinationChartPath) && isOccupied(destinationChartPath))
        {
            string fileName = Path.GetFileNameWithoutExtension(destinationChartPath);
            string extension = Path.GetExtension(destinationChartPath);
            destinationChartPath = Path.Combine(
                Path.GetDirectoryName(destinationChartPath) ?? string.Empty,
                fileName + "_" + extension);
        }
        return destinationChartPath;
    }

    /// <summary>通常候補と実譜面先を一度捕捉して型検査し、物理計画にも同じ値を渡します。新規の一括移動では個別の同梱物計画を省きます。</summary>
    private ComponentMovePlanBuildResult ValidatePackageDestinationTypes(
        string sourcePath,
        bool isAutoNaming,
        string destinationDirectory,
        IEnumerable<string> installComponentFiles,
        IEnumerable<PackageChartEntry> installTargetEntries,
        ISet<string> excludedComponentPaths,
        InstallSourceContents sourceContents,
        bool isDirectory,
        bool moveWholeDirectory,
        out List<KeyValuePair<string, string>> chartDestinationPaths)
    {
        chartDestinationPaths = [];
        ComponentMovePlanBuildResult componentPlan = null;
        FileDbMutationDestinationTypeGuard.ValidatePath(
            sourcePath,
            destinationDirectory,
            expectedIsDirectory: true);

        if (!moveWholeDirectory)
        {
            if (sourceContents == null)
            {
                componentPlan = BuildComponentMovePlan(installComponentFiles, destinationDirectory, excludedComponentPaths);
            }
            else
            {
                componentPlan = new ComponentMovePlanBuildResult();
                foreach (string file in sourceContents.Files)
                {
                    if (excludedComponentPaths.Contains(file)) { continue; }
                    componentPlan.PlanItems.Add(new ComponentMovePlanItem
                    {
                        SourcePath = file,
                        DestinationPath = Path.Combine(destinationDirectory,
                            PackageInstallDestinationMap.GetRelativeChartPath(sourcePath, file, isDirectory))
                    });
                }
            }
            ValidateComponentDestinationTypes(componentPlan.PlanItems);
        }

        chartDestinationPaths = CaptureChartDestinationPaths(sourcePath, destinationDirectory, componentPlan?.PlanItems ?? [],
            (installTargetEntries ?? []).Select(entry => entry?.Chart?.Path), isAutoNaming);
        return componentPlan;
    }

    /// <summary>同梱ファイルとその親の型を、配置や書込みの前に検査します。</summary>
    internal static void ValidateComponentDestinationTypes(IEnumerable<ComponentMovePlanItem> components, Func<string, bool, bool> hasEntry = null)
    {
        foreach (ComponentMovePlanItem component in components)
        {
            if (string.IsNullOrWhiteSpace(component?.SourcePath)) { continue; }
            FileDbMutationDestinationTypeGuard.ValidatePath(component.SourcePath, component.DestinationPath, expectedIsDirectory: false, hasEntry);
        }
    }

    /// <summary>元の同梱先とその親を先に予約してから、所持譜面の採番・宛先型の検査・予約を入力順に行います。</summary>
    internal List<KeyValuePair<string, string>> CaptureChartDestinationPaths(string sourcePath, string destinationDirectory,
        IEnumerable<ComponentMovePlanItem> components, IEnumerable<string> charts, bool isAutoNaming = false,
        Func<string, bool> isOccupied = null, Func<string, bool, bool> hasEntry = null)
    {
        var result = new List<KeyValuePair<string, string>>();
        var chartReservations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ComponentMovePlanItem component in components)
        {
            AddPlannedDestinationAndParents(chartReservations, component.DestinationPath, destinationDirectory);
        }
        foreach (string chart in charts)
        {
            string requested = BuildDestinationChartPath(sourcePath, destinationDirectory, chart);
            string destination = isAutoNaming ? requested : FindAvailableChartDestination(requested,
                path => (isOccupied ?? LongPathFileSystem.EntryExists)(path) || chartReservations.Contains(path));
            if (string.IsNullOrWhiteSpace(chart)) { continue; }
            result.Add(new KeyValuePair<string, string>(chart, destination));
            if (string.IsNullOrWhiteSpace(destination)) { continue; }
            FileDbMutationDestinationTypeGuard.ValidatePath(chart, destination, expectedIsDirectory: false, hasEntry);
            AddPlannedDestinationAndParents(chartReservations, destination, destinationDirectory);
        }
        return result;
    }

    /// <summary>同じ型検査を通した捕捉済み候補・実譜面先と固定optionsから、一計画の最終component先と消費元を決めます。通常先・必要directory・譜面先・生成先を空き名に使わず、実在同内容の省略は保持します。譜面拡張子（.bms/.bme/.bml/.pms/.bmson）の同梱ファイルは、スマート上書き・保護改名の設定や更新日時によらず宛先の既存同名ファイルを上書きせず、同内容なら省略、異なれば空き名へ採番します。参照探索や候補の再列挙は行いません。</summary>
    internal (IReadOnlyList<ComponentMovePlanItem> PlanItems, IReadOnlyList<string> SourceCleanupFiles) BuildFinalComponentMovePlan(
        IReadOnlyList<ComponentMovePlanItem> componentCandidates,
        IReadOnlyList<KeyValuePair<string, string>> chartDestinationPaths,
        string destinationDirectory,
        BmsLibraryOptionsSnapshot options,
        Action<string> logInstallPerformance = null)
        => BuildFinalComponentMovePlan(componentCandidates, chartDestinationPaths, destinationDirectory,
            options?.EnableSmartComponentOverwrite == true, options?.KeepSmartOverwriteProtectedFilesByRenaming == true,
            ObservePhysicalFile,
            (component, category, isReserved) =>
            {
                FileCollisionResolutionResult resolution = libraryFileOperationsService.ResolveFileCollisionWithSuffix(
                    component.SourcePath, component.DestinationPath, null, category, logInstallPerformance, isReserved);
                return resolution.DuplicateMatched ? null : resolution.FinalPath;
            });

    /// <summary>
    /// 同梱先の決定を共用します。仮想配置では、宛先の実ファイルの代わりに確定した採用元を観測し、
    /// 内容や連番名に依存してまだ公開を確定できないものは、書込みや読取りに進めず保留できます。
    /// </summary>
    internal (IReadOnlyList<ComponentMovePlanItem> PlanItems, IReadOnlyList<string> SourceCleanupFiles) BuildFinalComponentMovePlan(
        IReadOnlyList<ComponentMovePlanItem> componentCandidates,
        IReadOnlyList<KeyValuePair<string, string>> chartDestinationPaths,
        string destinationDirectory,
        bool smartOverwrite,
        bool keepProtectedByRenaming,
        Func<string, string> observeFile,
        Func<ComponentMovePlanItem, string, Func<string, bool>, string> resolveRename,
        Func<string, bool, bool> hasEntry = null,
        Func<ComponentMovePlanItem, bool> deferComponent = null)
    {
        ArgumentNullException.ThrowIfNull(componentCandidates);
        ArgumentNullException.ThrowIfNull(chartDestinationPaths);
        var unavailableDestinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var finalDestinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ComponentMovePlanItem component in componentCandidates)
        {
            if (component != null) { AddPlannedDestinationAndParents(unavailableDestinations, component.DestinationPath, destinationDirectory); }
        }
        foreach (KeyValuePair<string, string> chart in chartDestinationPaths)
        {
            AddPlannedDestinationAndParents(unavailableDestinations, chart.Value, destinationDirectory);
            if (!string.IsNullOrWhiteSpace(chart.Value)) { EnsureUniqueDestinationPath(finalDestinations, chart.Value); }
        }

        var result = new List<ComponentMovePlanItem>();
        var sourceCleanupFiles = new List<string>();
        foreach (ComponentMovePlanItem component in componentCandidates)
        {
            if (string.IsNullOrWhiteSpace(component?.SourcePath) || deferComponent?.Invoke(component) == true) { continue; }
            if (!LongPathFileSystem.FileExists(component.SourcePath))
            {
                throw new FileNotFoundException(Resources.Error_FileNotFound, component.SourcePath);
            }
            string finalPath = component.DestinationPath;
            if (IsUnownedChartExtensionCollision(component.SourcePath, finalPath, observeFile))
            {
                // 所持・導入対象ではない譜面拡張子の衝突は、設定や更新日時によらず上書きしません。
                finalPath = resolveRename(component, "chart_extension_collision", unavailableDestinations.Contains);
            }
            else if (smartOverwrite)
            {
                bool samePath = IsSamePath(component.SourcePath, finalPath);
                ComponentMoveDecision decision = samePath ? ComponentMoveDecision.SkipSame
                    : DecideComponentMove(component.SourcePath, finalPath, observeFile, hasEntry);
                bool keepByRename = keepProtectedByRenaming && observeFile(finalPath) != null
                    && ShouldRenameProtectedCollision(component.SourcePath, decision);
                if (keepByRename)
                {
                    finalPath = resolveRename(component, "smart_overwrite", unavailableDestinations.Contains);
                }
                else if (decision is ComponentMoveDecision.SkipSame or ComponentMoveDecision.SkipOlderOrEqual)
                {
                    if (!samePath) { sourceCleanupFiles.Add(component.SourcePath); }
                    continue;
                }
            }
            sourceCleanupFiles.Add(component.SourcePath);
            if (finalPath == null) { continue; }
            EnsureMutationDestinationIsDistinct(component.SourcePath, finalPath);
            EnsureUniqueDestinationPath(finalDestinations, finalPath);
            unavailableDestinations.Add(finalPath);
            result.Add(new ComponentMovePlanItem { SourcePath = component.SourcePath, DestinationPath = finalPath });
        }
        return (result, sourceCleanupFiles);
    }

    /// <summary>一般の同梱ファイルとして扱う譜面拡張子（.bms/.bme/.bml/.pms/.bmson）のファイルが、宛先の既存の通常ファイルと衝突するかを返します。保護拡張子の集合（<see cref="IsSmartOverwriteProtectedExtension"/>）とは別の規則で、設定に依存しません。宛先がない・ディレクトリ・同一pathは対象外（型の衝突は事前検査が拒否）です。</summary>
    private bool IsUnownedChartExtensionCollision(string sourcePath, string destinationPath, Func<string, string> observeFile)
        => ChartFileKindResolver.IsSupportedChartFilePath(sourcePath)
            && !IsSamePath(sourcePath, destinationPath)
            && observeFile(destinationPath) != null;

    /// <summary>既知の配置pathから必要directoryをrootまで辿り、未存在の親をfile採番で奪わないようにします。FS列挙・存在確認は行いません。</summary>
    private void AddPlannedDestinationAndParents(ISet<string> destinations, string path, string destinationDirectory)
    {
        for (string current = path; !string.IsNullOrWhiteSpace(current); current = Path.GetDirectoryName(current))
        {
            destinations.Add(current);
            if (IsSamePath(current, destinationDirectory)) { break; }
        }
    }

    private static FileDbMutationReceipt CreatePreflightFailureReceipt(
        FileDbMutationPlan emptyPlan,
        string sourcePath,
        string destinationDirectory,
        FileDbMutationDestinationTypeConflictException exception)
    {
        return new FileDbMutationReceipt(
            emptyPlan.OperationId,
            FileDbMutationTerminalState.Failed,
            durableCommit: false,
            compensationAttemptCount: 0,
            cleanupAttemptCount: 0,
            [sourcePath],
            [destinationDirectory],
            [],
            [],
            [],
            exception,
            destinationTypeConflicts: [exception.Conflict]);
    }

    public List<ChartPackage> DeduplicatePackagesByPathOrReference(IEnumerable<ChartPackage> packages)
    {
        List<ChartPackage> deduplicated = [];
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        HashSet<ChartPackage> references = [];
        foreach (ChartPackage package in packages ?? [])
        {
            if (package == null)
            {
                continue;
            }
            if (!string.IsNullOrWhiteSpace(package.path))
            {
                if (!paths.Add(package.path))
                {
                    continue;
                }
            }
            else if (!references.Add(package))
            {
                continue;
            }
            deduplicated.Add(package);
        }
        return deduplicated;
    }

    private static List<PendingPackageSourceDeletionTarget> DeduplicatePendingPackageSourceDeletionTargets(
        IEnumerable<PendingPackageSourceDeletionTarget> targets)
    {
        List<PendingPackageSourceDeletionTarget> deduplicated = [];
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        HashSet<ChartPackage> references = [];
        foreach (PendingPackageSourceDeletionTarget target in targets ?? [])
        {
            if (target?.Package == null)
            {
                continue;
            }
            if (!string.IsNullOrWhiteSpace(target.Path))
            {
                if (!paths.Add(target.Path))
                {
                    continue;
                }
            }
            else if (!references.Add(target.Package))
            {
                continue;
            }
            deduplicated.Add(target);
        }
        return deduplicated;
    }

    private List<PendingChartDeletionTarget> DeduplicatePendingChartDeletionTargets(IEnumerable<PendingChartDeletionTarget> targets)
    {
        List<PendingChartDeletionTarget> deduplicated = [];
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        HashSet<ChartFile> references = [];
        foreach (PendingChartDeletionTarget target in targets ?? [])
        {
            if (target == null)
            {
                continue;
            }
            string path = target.Path;
            if (!string.IsNullOrWhiteSpace(path))
            {
                if (!paths.Add(path))
                {
                    continue;
                }
            }
            else if (target.Chart != null && !references.Add(target.Chart))
            {
                continue;
            }
            deduplicated.Add(target);
        }
        return deduplicated;
    }

    /// <summary>対象フォルダを再走査して全譜面が所持済みと確認できたパッケージと、所持済みの単体入力を返します。</summary>
    /// <param name="excludeUnnecessaryInstallFiles">資源上書きの候補取得だけで使います。原本削除を選ぶ操作では物理的に残っている全譜面の所持を確認します。</param>
    public List<ChartPackage> GetPendingPackagesContainingOnlyInstalledCharts(IEnumerable<ChartPackage> pendingPackages, Func<ChartFile, bool> isInstalledChart,
        bool excludeUnnecessaryInstallFiles = false)
    {
        List<ChartPackage> result = [];
        HashSet<string> excludedInstallEntries = excludeUnnecessaryInstallFiles ? new(StringComparer.OrdinalIgnoreCase) : null;
        foreach (ChartPackage package in pendingPackages ?? [])
        {
            if (package == null || string.IsNullOrWhiteSpace(package.path))
            {
                continue;
            }
            List<PackageChartEntry> entries;
            if (LongPathFileSystem.DirectoryExists(package.path))
            {
                PackageChartDiscoverySnapshot discovery = PackageInstallEstimationSnapshotBuilder.BuildPackageChartDiscoverySnapshot(
                    package.path, out _, excludedInstallEntries: excludedInstallEntries);
                if (!discovery.IsComplete)
                {
                    continue;
                }
                entries = discovery.ChartEntries;
            }
            else
            {
                entries = excludeUnnecessaryInstallFiles ? [.. EnumeratePendingInstallEntries(package, true)] : package.ChartEntries;
                // フォルダの存在を確認できない場合に、配下の部分一覧を単体入力へ読み替えない。
                if (entries.Any(entry => !string.Equals(package.path, entry.Chart.Path, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
            }
            if (entries.Count == 0)
            {
                continue;
            }
            if (entries.All(entry => isInstalledChart != null && isInstalledChart(entry?.Chart)))
            {
                result.Add(package);
            }
        }
        return result;
    }

    private static bool IsBmsFormatChartEntry(PackageChartEntry entry)
    {
        ChartFile chart = entry?.Chart;
        return IsBmsFormatChartFile(chart);
    }

    private static bool IsBmsFormatChartFile(ChartFile chart)
    {
        string extension = Path.GetExtension(chart?.Path);
        return chart?.Kind == ChartFileKind.Bms
            && ChartFileKindResolver.IsBmsChartFile(chart)
            && !string.IsNullOrWhiteSpace(extension)
            && ChartFileKindResolver.BmsExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
    }

    private static List<ChartFile> DeduplicateBmsFormatChartsByPathOrBmsReference(IEnumerable<ChartFile> charts)
    {
        List<ChartFile> deduplicated = [];
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ChartFile chart in charts ?? [])
        {
            if (!IsBmsFormatChartFile(chart))
            {
                continue;
            }
            if (!string.IsNullOrWhiteSpace(chart.Path))
            {
                if (!paths.Add(chart.Path))
                {
                    continue;
                }
            }
            deduplicated.Add(chart);
        }
        return deduplicated;
    }

    internal List<ChartFile> GetPendingBmsFormatChartFilesSnapshot(IEnumerable<ChartPackage> pendingPackages)
    {
        return DeduplicateBmsFormatChartsByPathOrBmsReference((pendingPackages ?? [])
            .Where(package => package != null)
            .SelectMany(package => package.ChartEntries)
            .Where(IsBmsFormatChartEntry)
            .Select(entry => entry?.Chart));
    }

    /// <summary>
    /// ディレクトリ探索で見つかった譜面パッケージの一覧を返します。
    /// 直下譜面を単体化した場合も子を探索し、ディレクトリ全体を一パッケージとした場合は包含済みの子を重複発見しません。
    /// </summary>
    /// <param name="sourceScopes">要求内で取得済みのsource属性がある場合はentry分類へ共用します。非sourceの通常探索は従来どおりです。</param>
    /// <param name="onInvalidChart">収集時に限り、入力不良と判定した譜面を発見の対象外にし、そのパスを返します。</param>
    /// <param name="excludeUnnecessaryInstallFiles">新しい導入入力の発見で不要ファイルとその配下を除外する場合はtrueです。</param>
    internal ChartPackageDiscoveryResult SearchChartPackagesRecursivelyWithMetadata(string dirfullpath, bool recursive = false,
        IReadOnlyDictionary<string, PendingPackageScopeObservation> sourceScopes = null, CancellationToken token = default,
        Action<string> onInvalidChart = null, bool excludeUnnecessaryInstallFiles = false)
    {
        HashSet<string> excludedInstallEntries = excludeUnnecessaryInstallFiles ? new(StringComparer.OrdinalIgnoreCase) : null;
        ChartPackageDiscoveryResult result = DiscoverDirectory(dirfullpath, recursive, sourceScopes: sourceScopes,
            token: token, onInvalidChart: onInvalidChart, excludedInstallEntries: excludedInstallEntries);
        result.ExcludedInstallEntryCount = excludedInstallEntries?.Count ?? 0;
        return result;
    }

    /// <summary>導入入力を展開・発見する前に、実際の種類に応じて除外し、同じ除外ディレクトリの配下を一件にまとめます。</summary>
    internal static bool ExcludeInstallInput(string path, HashSet<string> excludedInstallEntries)
        => ExcludeDiscoveryEntry(LongPathFileSystem.NormalizePathForStorage(path),
            LongPathFileSystem.DirectoryExists(path), excludedInstallEntries);

    /// <summary>既知の種類で除外を判定し、同じ最上位の除外ディレクトリの配下を一件にまとめます。記録先がnullなら除外しません。</summary>
    internal static bool ExcludeDiscoveryEntry(string path, bool directoryEntry, HashSet<string> excludedInstallEntries)
    {
        if (excludedInstallEntries == null
            || !(directoryEntry ? InstallFileExclusion.IsDirectoryExcluded(path) : InstallFileExclusion.IsFileExcluded(path)))
        {
            return false;
        }
        string directory = directoryEntry ? path : Path.GetDirectoryName(path);
        if (directoryEntry || InstallFileExclusion.IsDirectoryExcluded(directory))
        {
            for (string parent = Path.GetDirectoryName(directory); InstallFileExclusion.IsDirectoryExcluded(parent); parent = Path.GetDirectoryName(parent))
            {
                directory = parent;
            }
            excludedInstallEntries.Add(LongPathFileSystem.TrimTrailingDirectorySeparators(directory));
            return true;
        }
        excludedInstallEntries.Add(path);
        return true;
    }

    /// <summary>既存保留を今回配置する際の有効譜面を返します。元の保留項目は編集しません。</summary>
    internal static IEnumerable<PackageChartEntry> EnumeratePendingInstallEntries(ChartPackage package, bool excludeUnnecessaryInstallFiles)
        => (package?.ChartEntries ?? []).Where(entry => entry?.Chart != null
            && (!excludeUnnecessaryInstallFiles || !InstallFileExclusion.IsFileExcluded(entry.Chart.Path)));

    /// <summary>収集で除外できる、解析器が譜面の内容に由来すると判定した失敗です。</summary>
    internal static bool IsCollectionChartInputFailure(string path, Exception failure)
        => ChartFileKindResolver.IsBmsonFilePath(path) && failure is JsonException jsonFailure && BmsonJsonParser.IsInputFailure(jsonFailure);

    /// <summary>発見の判定を始める前に確定した、一つのディレクトリの直下と子の一覧です。</summary>
    /// <remarks>全ディレクトリの分を発見の終わりまで保持するため、大半を占める音声・画像のパスは残さず、判定に使う内容だけを持ちます。</remarks>
    private sealed class DiscoveryDirectory(string path)
    {
        internal string Path { get; } = path;

        /// <summary>直下を列挙できなかった、または種類を確認できない項目があった場合の失敗です。</summary>
        internal List<Exception> Failures { get; } = [];

        /// <summary>直下を列挙できなかった場合はtrueです。種類を確認できない項目があるだけなら、残りの項目の発見を続けます。</summary>
        internal bool ListingFailed { get; set; }

        /// <summary>直下の譜面のパスです。列挙順に並びます。</summary>
        internal List<string> DirectChartPaths { get; } = [];

        /// <summary>直下にpreview・_preview始まりの音声があるかを示します。</summary>
        internal bool HasAdjacentPreviewAudio { get; set; }

        internal List<DiscoveryDirectory> Children { get; } = [];

        /// <summary>直下と全ての子の譜面のパスです。判定で読む順に並びます。</summary>
        internal IEnumerable<string> ChartPaths => DirectChartPaths.Concat(Children.SelectMany(child => child.ChartPaths));
    }

    /// <summary>指定ディレクトリと全ての子を列挙します。譜面は読みません。取消後は残りの列挙を省き、判定側が同じ取消を先に確認します。</summary>
    private static DiscoveryDirectory CaptureDiscoveryDirectory(string directory, string[] knownEntries,
        IReadOnlyDictionary<string, PendingPackageScopeObservation> sourceScopes, CancellationToken token, HashSet<string> excludedInstallEntries)
    {
        var result = new DiscoveryDirectory(directory);
        if (token.IsCancellationRequested || ExcludeDiscoveryEntry(directory, directoryEntry: true, excludedInstallEntries)) { return result; }
        string[] entries;
        try { entries = knownEntries ?? [.. LongPathFileSystem.EnumerateFileSystemEntries(directory, "*", System.IO.SearchOption.TopDirectoryOnly)]; }
        catch (Exception exception) { result.ListingFailed = true; result.Failures.Add(exception); return result; }
        var directories = new List<string>();
        foreach (string path in entries)
        {
            try
            {
                bool directoryEntry;
                if (sourceScopes != null && sourceScopes.TryGetValue(path, out PendingPackageScopeObservation observed))
                {
                    if (observed.Failure != null) { throw observed.Failure; }
                    if (observed.IsMissing) { continue; }
                    directoryEntry = observed.IsDirectory == true;
                }
                else { directoryEntry = (LongPathFileSystem.GetAttributes(path) & FileAttributes.Directory) != 0; }
                if (directoryEntry) { directories.Add(path); }
                else if (ExcludeDiscoveryEntry(path, directoryEntry: false, excludedInstallEntries)) { continue; }
                else if (ChartFileKindResolver.IsSupportedChartFilePath(path)) { result.DirectChartPaths.Add(path); }
                else if (IsAdjacentPreviewAudio(path)) { result.HasAdjacentPreviewAudio = true; }
            }
            catch (Exception failure) { result.Failures.Add(failure); }
        }
        result.Children.AddRange(directories.Select(child => CaptureDiscoveryDirectory(child, null, sourceScopes, token, excludedInstallEntries)));
        return result;
    }

    /// <summary>一つのディレクトリを列挙し、譜面を先読みしながら発見します。</summary>
    private ChartPackageDiscoveryResult DiscoverDirectory(string directory, bool recursive, IReadOnlyList<PackageChartEntry> knownDirectCharts = null, string[] knownEntries = null, CancellationToken token = default, IReadOnlyDictionary<string, PendingPackageScopeObservation> sourceScopes = null, Func<ChartFileSnapshot, ChartFile> fixedEncodingSource = null, Action<string> onInvalidChart = null, HashSet<string> excludedInstallEntries = null)
    {
        DiscoveryDirectory captured = CaptureDiscoveryDirectory(directory, knownEntries, sourceScopes, token, excludedInstallEntries);
        var knownPaths = new HashSet<string>((knownDirectCharts ?? []).Select(entry => entry.Chart.Path), StringComparer.OrdinalIgnoreCase);
        using var readAhead = new PackageChartReadAhead(captured.ChartPaths.Where(path => !knownPaths.Contains(path)), fixedEncodingSource, token);
        return DiscoverCapturedDirectory(captured, recursive, readAhead, knownDirectCharts, token, onInvalidChart: onInvalidChart,
            excludeUnnecessaryInstallFiles: excludedInstallEntries != null);
    }

    /// <summary>
    /// 一度の探索でscope・完全性・既知entryを共有し、子ディレクトリは常に再帰して発見します。直下に譜面があるディレクトリは、次の順に最初に当たった規則で分けます。
    /// 1. 直下の譜面が参照する実在資源、PREVIEW、直下のpreview・_preview音声のいずれかがあれば、子譜面を含むディレクトリ全体を一つにします。
    /// 2. 譜面を持つ子ディレクトリがあれば、直下の譜面を各単体にし、子は別に発見します。
    /// 3. 直下の譜面が1件ならディレクトリ全体を一つにします。
    /// 4. 直下の全譜面の正規化した (TITLE, ARTIST) キーが一つに揃えばディレクトリ全体を一つにします。空TITLEを含めば揃わないとします。
    /// 5. それ以外は直下の譜面を各単体にします。単体の親削除指定は規則2と同じです。
    /// </summary>
    /// <remarks>
    /// 親一式の収集先を借用する子は既読entryだけを追加し、完全性の確認後に親だけがpackageを生成します。
    /// 子の走査が不完全で譜面を持つ子の有無が確定しない場合は、一式・単体のどちらも確定しません。
    /// </remarks>
    private ChartPackageDiscoveryResult DiscoverCapturedDirectory(DiscoveryDirectory captured, bool recursive, PackageChartReadAhead readAhead, IReadOnlyList<PackageChartEntry> knownDirectCharts = null, CancellationToken token = default, List<PackageChartEntry> enclosingWholeCharts = null, List<PackageChartEntry> observedEntries = null, Action<string> onInvalidChart = null, bool excludeUnnecessaryInstallFiles = false)
    {
        string directory = captured.Path;
        observedEntries ??= [];
        var result = new ChartPackageDiscoveryResult { ObservedEntries = observedEntries, SourceDirectory = directory };
        if (token.IsCancellationRequested) { result.IsComplete = false; result.IncompleteScopes.Add(directory); return result; }
        result.Failures.AddRange(captured.Failures);
        if (captured.Failures.Count > 0) { result.IsComplete = false; }
        if (captured.ListingFailed) { result.IncompleteScopes.Add(directory); return result; }
        var directCharts = new List<PackageChartEntry>();
        var listings = new ChartResourceFolderListings(excludeUnnecessaryInstallFiles);
        var knownByPath = knownDirectCharts?.ToDictionary(entry => entry.Chart.Path, StringComparer.OrdinalIgnoreCase);
        bool hasResources = knownDirectCharts != null || captured.HasAdjacentPreviewAudio;
        bool containsCharts = false;
        foreach (string path in captured.DirectChartPaths)
        {
            if (token.IsCancellationRequested) { result.IsComplete = false; result.IncompleteScopes.Add(directory); return result; }
            ChartResourceReference? preview = null;
            PackageChartEntry entry;
            if (knownByPath == null || !knownByPath.TryGetValue(path, out entry))
            {
                (entry, preview, Exception failure) = readAhead.Read(path);
                if (failure != null)
                {
                    if (onInvalidChart != null && IsCollectionChartInputFailure(path, failure))
                    {
                        onInvalidChart(path);
                        continue;
                    }
                    result.Failures.Add(failure);
                }
            }
            containsCharts = true;
            if (entry == null) { result.IsComplete = false; continue; }
            directCharts.Add(entry);
            observedEntries.Add(entry);
            hasResources = hasResources || HasExistingPackageChartResources(entry, listings) || HasExistingPreviewResource(entry, preview, listings);
        }
        result.ContainsCharts = containsCharts;
        // 親資源で一式が決まる枝だけ収集先を共有し、各祖先への子孫entryの平坦コピーと子package生成を避けます。
        List<PackageChartEntry> wholeCharts = enclosingWholeCharts;
        if (wholeCharts != null) { wholeCharts.AddRange(directCharts); }
        else if (directCharts.Count > 0 && hasResources) { wholeCharts = [.. directCharts]; }
        bool directComplete = result.IsComplete;
        var children = new List<ChartPackageDiscoveryResult>();
        foreach (DiscoveryDirectory child in captured.Children)
        {
            ChartPackageDiscoveryResult discovered = DiscoverCapturedDirectory(child, recursive: true, readAhead, token: token, enclosingWholeCharts: wholeCharts, observedEntries: observedEntries, onInvalidChart: onInvalidChart,
                excludeUnnecessaryInstallFiles: excludeUnnecessaryInstallFiles);
            children.Add(discovered);
            result.IsComplete &= discovered.IsComplete;
            result.ContainsCharts |= discovered.ContainsCharts;
            result.IncompleteScopes.AddRange(discovered.IncompleteScopes);
            result.Failures.AddRange(discovered.Failures);
        }
        bool hasKnownChildCharts = children.Any(child => child.ContainsCharts);
        if (!directComplete || (directCharts.Count > 0 && !result.IsComplete && (hasResources || !hasKnownChildCharts)))
        {
            result.IncompleteScopes.Add(directory);
            return result;
        }
        if (enclosingWholeCharts != null) { return result; }
        if (directCharts.Count > 0)
        {
            if (hasResources || (!hasKnownChildCharts && IsSingleWorkDirectCharts(directCharts)))
            {
                result.Packages.Add(CreatePackageWithKnownCharts(directory, deleteParent: false, wholeCharts ?? directCharts));
                return result;
            }
            result.Packages.AddRange(directCharts.Select(entry => CreatePackageWithKnownCharts(entry.Chart.Path, recursive, [entry])));
        }
        foreach (ChartPackageDiscoveryResult child in children) { result.Packages.AddRange(child.Packages); }
        return result;
    }

    /// <summary>
    /// 同梱資源も譜面を持つ子もないディレクトリで、直下の譜面が1件か、全譜面の正規化した (TITLE, ARTIST) キーが一つに揃う場合にtrueを返します。
    /// キーは導入先推定と同じ射影・正規化で作り、空TITLEの譜面があれば揃わないとします。
    /// </summary>
    /// <remarks>
    /// 別曲を一式にすると推定・導入が一つの導入先へ混ざって誤導入になるため、参照名の共通率や類似度ではなく完全一致だけで同じ作品と判断します。
    /// 単位は発見時に確定し、推定の後に組み替えません。
    /// </remarks>
    private static bool IsSingleWorkDirectCharts(IReadOnlyList<PackageChartEntry> directCharts)
    {
        if (directCharts.Count == 1) { return true; }
        (string Title, string Artist)? shared = null;
        foreach (PackageChartEntry entry in directCharts)
        {
            (string title, string artist, _) = PackageInstallEstimationSnapshotBuilder.ProjectMetadataRecord(entry.Chart);
            (string Title, string Artist)? key = InstallEstimationMetadataNormalizer.BuildPairKey(title, artist);
            if (key == null || (shared != null && !shared.Equals(key))) { return false; }
            shared = key;
        }
        return true;
    }

    /// <summary>ファイル名だけから、譜面が参照しなくても同梱資源とみなす、preview・_preview始まりの音声かを判定します。</summary>
    private static bool IsAdjacentPreviewAudio(string path)
    {
        string name = Path.GetFileName(path);
        return (name.StartsWith("preview", StringComparison.OrdinalIgnoreCase) || name.StartsWith("_preview", StringComparison.OrdinalIgnoreCase))
            && ChartResourceExtensions.IsAudioExtension(Path.GetExtension(path));
    }

    /// <summary>発見専用PREVIEWの通常相対参照だけを、既存の音声拡張子互換で解決します。</summary>
    private static bool HasExistingPreviewResource(PackageChartEntry entry, ChartResourceReference? preview, ChartResourceFolderListings listings)
        => preview is { Classification: ChartResourceClassification.Matchable } reference
            && ChartResourceExistence.ExistsWithCompatibleExtensions(Path.GetDirectoryName(entry.Chart.Path), reference.LookupKey, ChartResourceExtensions.AudioExtensions, listings);

    /// <summary>未使用を含む照合可能な参照が一件でも実在するかを、最初の一致で判定します。任意画像は健康度と同じく採用した一件だけを見ます。</summary>
    private static bool HasExistingPackageChartResources(PackageChartEntry entry, ChartResourceFolderListings listings)
    {
        if (entry?.Chart == null) { return false; }
        var resources = ChartResourceSnapshot.Create(entry.Chart.Resources, includeUnused: true);
        var placement = new ChartResourcePlacement(ChartResourcePlacementBasis.Current, Path.GetDirectoryName(entry.Chart.Path));
        return AnyExists(resources.AudioReferences, ChartResourceKind.Audio)
            || AnyExists(resources.VisualReferences, ChartResourceKind.Image)
            || AnyExists(resources.MovieReferences, ChartResourceKind.Movie)
            || OptionalImageExists(ChartResourceUsage.Stagefile)
            || OptionalImageExists(ChartResourceUsage.Backbmp)
            || OptionalImageExists(ChartResourceUsage.Banner);

        bool AnyExists(IReadOnlyList<ChartResourceSnapshot.ResourceReference> references, ChartResourceKind kind)
            => references.Any(reference => placement.Exists(reference.LookupKey, kind, listings) == true);

        bool OptionalImageExists(ChartResourceUsage usage)
            => resources.GetOptionalImage(usage) is { } reference && placement.Exists(reference, listings) == true;
    }

    private static ResourceHealthMaintenanceSnapshot BuildPendingResourceHealthMaintenanceInfo(PackageChartEntry entry, ChartResourcePlacement placement, ChartResourceFolderListings listings)
    {
        if (entry?.Chart == null)
        {
            return null;
        }

        ChartFile chart = entry.Chart;
        placement ??= new ChartResourcePlacement(ChartResourcePlacementBasis.Current, Path.GetDirectoryName(chart.Path));
        ResourceHealthMaintenanceSnapshot result = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(chart, placement: placement, listings: listings);
        ResourceHealthMaintenanceSnapshot captured = BmsLibraryMaintenanceService.GetResourceHealthSnapshot(chart);
        if (result != null && captured != null)
        {
            result = result with { Encoding = captured.Encoding, EncodingFixed = captured.EncodingFixed };
        }
        // 全定義を消費した時点の計算済みLR2診断は、配置の存在確認が未判定でも引き継ぎます。DB由来の古い診断は再利用しません。
        // 所持譜面の手動再スキャンは別入口で本文を再解析し、全定義から再評価します。
        return result != null && captured?.Origin == MaintenanceInfoOrigin.Calculated && captured.Lr2WarningFlags.HasValue && chart.Kind == ChartFileKind.Bms
            ? result with { Lr2WarningFlags = captured.Lr2WarningFlags, Lr2ResourceMaxRelativeCp932Bytes = captured.Lr2ResourceMaxRelativeCp932Bytes, Lr2ResourceHasParentTraversal = captured.Lr2ResourceHasParentTraversal }
            : result;
    }

    /// <summary>同じ取得結果から件数・警告・LR2診断を項目へ投影し、消費済みの未使用定義を解放します。</summary>
    internal static IReadOnlyList<ChartWarning> ApplyPendingResourceHealthProjection(PackageChartEntry entry)
        => ApplyPendingResourceHealthProjection(entry, out _, entry?.ResourcePlacement);

    private static IReadOnlyList<ChartWarning> ApplyPendingResourceHealthProjection(PackageChartEntry entry, out ResourceHealthMaintenanceSnapshot maintenanceInfo, ChartResourcePlacement placement = null, ChartResourceFolderListings listings = null)
    {
        entry?.AcquireResources();
        maintenanceInfo = BuildPendingResourceHealthMaintenanceInfo(entry, placement, listings);
        if (maintenanceInfo == null)
        {
            entry?.ClearWarningsByCategory(ChartWarningCategory.ResourceHealth);
            return [];
        }
        // 発見・グループ化が終わった後は、全定義を保持せず、LR2診断を確定値へ引き継ぎます。
        using IDisposable deferredNotification = entry.DeferPropertyChangedNotifications();
        ChartFile chart = entry.Chart;
        entry.ApplyCurrentChart(chart with { Resources = chart.Resources.Where(reference => reference.IsUsed).ToImmutableList() });
        return entry.ApplyCalculatedResourceHealth(ChartFileProjection.WithMaintenance(entry.Chart, maintenanceInfo), placement);
    }

    /// <summary>登録入口の既存評価で元配置の結果を確定し、その警告を返します。</summary>
    internal static IReadOnlyList<ChartWarning> InitializePendingResourceHealth(PackageChartEntry entry, ChartResourceFolderListings listings = null)
    {
        IReadOnlyList<ChartWarning> warnings = ApplyPendingResourceHealthProjection(entry, out ResourceHealthMaintenanceSnapshot health, listings: listings);
        entry.InitializeOriginalResourceHealth(health);
        return warnings;
    }

    /// <summary>保留の導入先・候補・推定警告を消去し、登録時の健康度12値を復元します。現在の検査属性、同梱文脈と譜面相対配置を保ち、物理評価は行いません。</summary>
    internal static void ClearPendingInstallDestination(PackageChartEntry entry)
    {
        ResourceHealthMaintenanceSnapshot original = entry.GetOriginalResourceHealth();
        ChartFile chart = entry.Chart;
        ResourceHealthMaintenanceSnapshot current = BmsLibraryMaintenanceService.GetResourceHealthSnapshot(chart)
            ?? throw new InvalidOperationException("Current resource health has not been initialized.");
        ResourceHealthMaintenanceSnapshot restored = current with
        {
            WavFilesDefined = original.WavFilesDefined,
            WavFilesExisting = original.WavFilesExisting,
            BgaFilesDefined = original.BgaFilesDefined,
            BgaFilesExisting = original.BgaFilesExisting,
            MovieFilesDefined = original.MovieFilesDefined,
            MovieFilesExisting = original.MovieFilesExisting,
            StagefileDefined = original.StagefileDefined,
            StagefileExisting = original.StagefileExisting,
            BannerDefined = original.BannerDefined,
            BannerExisting = original.BannerExisting,
            BackbmpDefined = original.BackbmpDefined,
            BackbmpExisting = original.BackbmpExisting
        };
        ChartResourcePlacement prior = entry.ResourcePlacement;
        var placement = new ChartResourcePlacement(ChartResourcePlacementBasis.Current, Path.GetDirectoryName(chart.Path),
            prior?.BundledResources, bundledComplete: prior?.BundledResourcesComplete ?? true, relativeDirectory: prior?.RelativeDirectory ?? string.Empty);
        using IDisposable deferredNotification = entry.DeferPropertyChangedNotifications();
        entry.ClearInstallDestination();
        entry.ApplyCalculatedResourceHealth(ChartFileProjection.WithMaintenance(entry.Chart, restored), placement);
    }

    /// <summary>同一操作の対象entryに対応する相対位置だけを捕捉し、編集時の源側評価と後続健康度で共有します。参照や同梱は取得せず、packageなしでは既存の配置文脈を保持します。</summary>
    internal static IReadOnlyDictionary<PackageChartEntry, string> CapturePendingRelativeDirectories(IEnumerable<PackageChartEntry> entries, ChartPackage package)
    {
        List<PackageChartEntry> targets = [.. (entries ?? []).Where(entry => entry?.Chart != null)];
        bool isDirectoryPackage = targets.Count > 0 && package != null && !string.IsNullOrWhiteSpace(package.path) && LongPathFileSystem.DirectoryExists(package.path);
        return targets.Distinct().ToDictionary(entry => entry, entry => package == null ? entry.ResourcePlacement?.RelativeDirectory ?? string.Empty
            : Path.GetDirectoryName(PackageInstallDestinationMap.GetRelativeChartPath(package.path, entry.Chart.Path, isDirectoryPackage)) ?? string.Empty);
    }

    /// <summary>一操作の同梱・候補索引を共有し、実導入と同じ譜面相対配置で健康度を更新します。捕捉済み位置は同一対象entryに対応させ、既知空mapを再取得しません。packageなしでは捕捉済みの配置文脈を引き継ぎます。</summary>
    /// <param name="excludeUnnecessaryInstallFiles">導入設定が有効の場合、資源の存在確認と新規取得する同梱索引で除外規則を使います。</param>
    internal static void RefreshPendingResourceHealth(IEnumerable<PackageChartEntry> entries, ChartPackage package, DirectoryResourceLookupCache cache, DirectoryResourceLookupCache.Entry capturedBundled = null, bool capturedBundledComplete = true,
        IReadOnlyDictionary<PackageChartEntry, string> relativeDirectories = null, bool excludeUnnecessaryInstallFiles = false)
    {
        List<PackageChartEntry> targets = [.. (entries ?? []).Where(entry => entry?.Chart != null)];
        bool hasDestination = targets.Any(entry => !string.IsNullOrWhiteSpace(entry.Chart.InstallDestination) || entry.Chart.InstallDestinationSuggestions.Count > 0);
        PackageInstallSurfaceSnapshot surface = capturedBundled == null ? package?.CaptureInstallEstimationSurfaceSnapshot(excludeUnnecessaryInstallFiles) : null;
        if (surface == null && hasDestination && capturedBundled == null)
        { surface = package?.GetOrBuildInstallEstimationSurfaceSnapshot(out _, excludeUnnecessaryInstallFiles); }
        // 通常失敗の観測済み資源は利用し、未観測の参照だけを未確認として扱います。
        bool bundledComplete = capturedBundled != null ? capturedBundledComplete : package == null || surface?.IsComplete == true;
        DirectoryResourceLookupCache.Entry bundled = capturedBundled ?? surface?.BundledResources;
        IReadOnlyDictionary<PackageChartEntry, string> capturedRelativeDirectories = relativeDirectories ?? CapturePendingRelativeDirectories(targets, package);
        ChartResourceFolderListings listings = excludeUnnecessaryInstallFiles ? new(true) : null;
        foreach (PackageChartEntry entry in targets)
        {
            string relativeDirectory = capturedRelativeDirectories[entry];
            var placement = ChartResourcePlacement.Select(entry.Chart, bundled ?? entry.ResourcePlacement?.BundledResources, cache,
                bundled != null ? bundledComplete : entry.ResourcePlacement?.BundledResourcesComplete ?? bundledComplete, relativeDirectory);
            ApplyPendingResourceHealthProjection(entry, out _, placement, listings);
        }
    }

    /// <summary>各項目の警告件数を評価します。起動時読込みでは元配置結果も明示的に確定します。</summary>
    internal static int ApplyPendingResourceHealthProjectionToEntries(IEnumerable<PackageChartEntry> entries, bool initializeOriginal = false,
        ChartResourceFolderListings listings = null)
    {
        int warningEntryCount = 0;
        foreach (PackageChartEntry entry in entries ?? [])
        {
            if (entry?.Chart == null)
            {
                continue;
            }

            IReadOnlyList<ChartWarning> warnings = initializeOriginal
                ? InitializePendingResourceHealth(entry, listings)
                : ApplyPendingResourceHealthProjection(entry, out _, listings: listings);
            if (warnings.Count > 0)
            {
                warningEntryCount++;
            }
        }
        return warningEntryCount;
    }

    /// <summary>読取り済みの譜面を、一度確定した物理範囲へまとめます。</summary>
    internal static ChartPackage CreatePackageWithKnownCharts(string packagePath, bool deleteParent, IEnumerable<PackageChartEntry> knownChartEntries)
    {
        string canonicalPackagePath = LongPathFileSystem.TryNormalizePhysicalScopePath(
            packagePath,
            out string normalizedPackagePath)
            ? normalizedPackagePath
            : packagePath;
        List<PackageChartEntry> knownEntries = [.. (knownChartEntries ?? [])
            .Where(entry => entry?.Chart != null)];
        if (knownEntries.Count == 0)
        {
            return new ChartPackage
            {
                path = canonicalPackagePath,
                delete_parent = deleteParent
            };
        }

        var package = ChartPackage.FromChartEntries(knownEntries);
        package.path = canonicalPackagePath;
        package.delete_parent = deleteParent;
        return package;
    }

    /// <summary>発見・復元した元packageの全定義を一回消費し、資源を持つ親子の禁止条件を確定します。通常資源・健康度は変更しません。</summary>
    /// <param name="listings">取込みの分類で、健康度の評価と共有するフォルダの一覧です。省略時は一件ずつ確認します。</param>
    internal static void CaptureResourceBearingNestedCharts(ChartPackage package, ChartResourceFolderListings listings = null)
    {
        List<PackageChartEntry> entries = package.ChartEntries;
        try
        {
            if (package.HasCompleteChartDiscovery)
            {
                package.HasResourceBearingNestedCharts = HasResourceBearingNestedCharts(entries, CancellationToken.None, listings: listings);
            }
        }
        finally
        {
            foreach (PackageChartEntry entry in entries) { entry.ReleasePackageLayoutDefinitions(); }
        }
    }

    /// <summary>自己資源を持つ譜面フォルダの親子があるかを返します。</summary>
    /// <param name="includeUnverifiedResources">原本整理の計画で、存在を確定できない資源も自己資源に数えます。</param>
    /// <param name="listings">同じ処理の間だけ共有するフォルダの一覧です。省略時と原本整理の計画では一件ずつ確認します。</param>
    private static bool HasResourceBearingNestedCharts(IReadOnlyList<PackageChartEntry> entries, CancellationToken token,
        bool includeUnverifiedResources = false, ChartResourceFolderListings listings = null, bool excludeUnnecessaryInstallFiles = false)
    {
        var chartDirectories = new HashSet<string>(entries.Select(entry => Path.GetDirectoryName(entry.Chart.Path)), StringComparer.OrdinalIgnoreCase);
        if (chartDirectories.Count < 2) { return false; }
        var resourceOwners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // 子の資源を親へ計上しないため、全有効chartdirを固定してから最寄りの所有者と照合します。
        foreach (PackageChartEntry entry in entries)
        {
            token.ThrowIfCancellationRequested();
            string directory = Path.GetDirectoryName(entry.Chart.Path);
            if (resourceOwners.Contains(directory)) { continue; }
            var current = new ChartResourcePlacement(ChartResourcePlacementBasis.Current, directory,
                preserveUnverifiedPhysicalResources: includeUnverifiedResources, excludeUnnecessaryInstallFiles: excludeUnnecessaryInstallFiles);
            foreach (ChartResourceReference reference in entry.AcquirePackageLayoutDefinitions())
            {
                if (reference.Usage != ChartResourceUsage.Normal || reference.Classification != ChartResourceClassification.Matchable
                    || reference.Kind == ChartResourceKind.Unknown) { continue; }
                // 入口で相対pathの「.」「..」を処理済みです。存在照合前の追加FullPath検査で従来の入力受理範囲を狭めません。
                string owner = Path.GetDirectoryName(Path.Combine(directory, reference.NormalizedPath));
                while (!string.IsNullOrEmpty(owner) && !chartDirectories.Contains(owner)) { owner = Path.GetDirectoryName(owner); }
                // 原本整理では未確認の領域も候補に数え、それらが親子をなす場合だけ整理を見送ります。
                if (string.Equals(owner, directory, StringComparison.OrdinalIgnoreCase) && current.Exists(reference, listings) != false)
                {
                    resourceOwners.Add(directory);
                    break;
                }
            }
        }
        return resourceOwners.Any(directory =>
        {
            for (string parent = Path.GetDirectoryName(directory); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
            {
                if (resourceOwners.Contains(parent)) { return true; }
            }
            return false;
        });
    }

    /// <summary>元packageの確定条件だけを確認します。DSTや警告文字列から条件を再構成せず、物理scopeの準備でも項目通知を発行しません。</summary>
    internal static bool IsInstallBlockedByResourceBearingNestedCharts(ChartPackage package)
        => package?.HasResourceBearingNestedCharts == true;

    /// <summary>
    /// パッケージ直下以外にある譜面へ一般警告を付与し、元package全体の導入禁止警告も維持します。
    /// </summary>
    /// <param name="package">判定対象の保留パッケージ。</param>
    /// <returns>入れ子譜面の警告を付与または維持した場合は true。</returns>
    internal static bool ApplyNestedChartFileWarnings(ChartPackage package)
    {
        if (package == null || string.IsNullOrWhiteSpace(package.path) || !LongPathFileSystem.DirectoryExists(package.path))
        {
            return false;
        }

        bool blocked = IsInstallBlockedByResourceBearingNestedCharts(package);
        bool hasNestedChart = false;
        foreach (PackageChartEntry entry in package.ChartEntries)
        {
            if (!IsNestedChartFileInPackage(package.path, entry?.Chart?.Path))
            {
                if (blocked) { entry.SetWarning(ChartWarningKind.ResourceBearingNestedCharts); }
                continue;
            }

            var nestedWarning = ChartWarning.Create(ChartWarningKind.NestedChartFileInPackage);
            // 一般警告の従来の分類置換と、重要警告の維持を同じ項目更新で確定します。
            entry.ReplaceWarningsByCategory(ChartWarningCategory.PackageLayout, blocked
                ? [nestedWarning, ChartWarning.Create(ChartWarningKind.ResourceBearingNestedCharts)]
                : [nestedWarning]);
            hasNestedChart = true;
        }

        return blocked || hasNestedChart;
    }

    private static bool IsNestedChartFileInPackage(string packageDirectoryPath, string chartFilePath)
    {
        if (string.IsNullOrWhiteSpace(packageDirectoryPath) || string.IsNullOrWhiteSpace(chartFilePath))
        {
            return false;
        }

        try
        {
            string normalizedPackageDirectory = Path.GetFullPath(packageDirectoryPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string chartDirectory = Path.GetDirectoryName(Path.GetFullPath(chartFilePath)) ?? string.Empty;
            chartDirectory = chartDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return !string.Equals(normalizedPackageDirectory, chartDirectory, StringComparison.OrdinalIgnoreCase)
                && chartDirectory.StartsWith(normalizedPackageDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsPathUnderDirectory(string fullPath, string rootDirectoryPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || string.IsNullOrWhiteSpace(rootDirectoryPath))
        {
            return false;
        }

        string normalizedRootDirectoryPath = rootDirectoryPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(normalizedRootDirectoryPath, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>不採用のprivate展開先だけを回収し、通常の残留診断で独立入力の処理を止めません。</summary>
    private static void DeleteExtractedTemporaryDirectory(string tempDirectoryPath, IFileMutationService fileMutationService, FileMutationOptions targetOnlyFileMutationOptions, Action<string> logInfo)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(tempDirectoryPath) || !LongPathFileSystem.DirectoryExists(tempDirectoryPath))
            {
                return;
            }

            if (fileMutationService != null)
            {
                fileMutationService.DeleteDirectoryDirect(tempDirectoryPath, recursive: true, targetOnlyFileMutationOptions);
            }
            else
            {
                LongPathFileSystem.DeleteDirectory(tempDirectoryPath, recursive: true);
            }
        }
        catch (OutOfMemoryException exception)
        {
            Environment.FailFast("不採用アーカイブの回収中にメモリが不足しました。", exception);
            throw;
        }
        catch (Exception cleanupException)
        {
            logInfo?.Invoke("auto_install cleanup_failed path=" + tempDirectoryPath + " error=" + cleanupException.Message);
        }
    }

    /// <summary>
    /// 実在ディレクトリは名前によらず通常入力とし、対応拡張子の書庫を管理一時領域へ展開します。
    /// 書庫だけの進捗番号・総数を通知し、正常な管理元アーカイブだけを消費します。
    /// 通常導入では書庫の拒否理由と、判明しているエントリ名を警告します。
    /// 展開失敗と必須日時復元失敗は対象を除外して診断し、独立した入力の処理を続けます。
    /// 診断先の通常故障は採否を変えず、捕捉したOOMは即時終了します。
    /// </summary>
    /// <param name="observeCreatedInput">作成直後・展開開始前に管理展開先を渡します。外側が準備途中の取消・例外でもその寿命を所有します。</param>
    /// <param name="inspection">単一の収集入力を検査するときの所有と再利用の条件です。拒否した書庫は私有展開先を回収し、I/Oや内部の故障は呼出元へ渡します。</param>
    internal List<string> ExpandInstallSourcesWithProgress(
        IEnumerable<string> installPaths,
        IFileMutationService fileMutationService,
        FileMutationOptions targetOnlyFileMutationOptions,
        Action<string> logInfo,
        LibraryOperationNotices notices,
        IPackageInstallProgressWriter progressWriter,
        CancellationToken token,
        Action<string> observeCreatedInput = null, PlaylistCollectionArchiveInspection inspection = null)
    {
        ArgumentNullException.ThrowIfNull(progressWriter);
        // 純粋な診断だけを局所化し、正常入力の採否や元の準備失敗を変えません。
        Action<string> logPreparation = message =>
        {
            try { logInfo?.Invoke(message); }
            catch (OutOfMemoryException exception)
            {
                Environment.FailFast("アーカイブ準備の診断中にメモリが不足しました。", exception);
                throw;
            }
            catch (Exception) { }
        };
        string[] archiveExtensions = [".zip", ".7z", ".rar", ".lzh"];
        // 書庫名の通常ディレクトリを除き、進捗の総数と各入力の処理に同じ分類を使います。
        (string Path, bool IsArchive)[] installSources = [.. (installPaths ?? [])
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => (path, archiveExtensions.Any(ext => (inspection?.BorrowedFileName ?? path).EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                && !LongPathFileSystem.DirectoryExists(path)))];
        int archiveSourceTotal = installSources.Count(source => source.IsArchive);
        int archiveSourceIndex = 0;
        List<string> expandedPaths = [];
        for (int i = 0; i < installSources.Length; i++)
        {
            (string installPath, bool isArchivePath) = installSources[i];
            if (token.IsCancellationRequested)
            {
                break;
            }
            string extractedTempDirectoryPath = null;
            var sourceStopwatch = Stopwatch.StartNew();
            try
            {
                if (!isArchivePath)
                {
                    expandedPaths.Add(installPath);
                }
                else
                {
                    archiveSourceIndex++;
                    progressWriter.TryWrite(PackageInstallProgressUpdate.ArchiveExtractStarted(
                        installPath,
                        archiveSourceIndex,
                        archiveSourceTotal));
                    string CreateExtractionRoot()
                    {
                        extractedTempDirectoryPath = TempDirectoryPublisher.Get();
                        observeCreatedInput?.Invoke(extractedTempDirectoryPath);
                        logPreparation("auto_install extract_start path=" + installPath + " destination=" + extractedTempDirectoryPath);
                        return extractedTempDirectoryPath;
                    }
                    if (inspection?.BorrowedFileName == null) { CreateExtractionRoot(); }
                    var extractStopwatch = Stopwatch.StartNew();
                    List<ArchiveEntryMetadata> archiveEntries = SevenZipArchiveExtractor.ExtractArchiveEntriesForInstall(installPath, () => extractedTempDirectoryPath ?? CreateExtractionRoot(), inspection);
                    if (archiveEntries == null) { continue; } // 検査済みの原本を再利用するときは展開先を返さない。
                    extractStopwatch.Stop();
                    logPreparation("auto_install extract_done path=" + installPath + " destination=" + extractedTempDirectoryPath + " entries=" + archiveEntries.Count + " elapsedMs=" + extractStopwatch.ElapsedMilliseconds);
                    foreach (ArchiveEntryMetadata entry in archiveEntries)
                    {
                        if (string.IsNullOrWhiteSpace(entry.FileName))
                        {
                            continue;
                        }

                        string entryPath = entry.FileName.Replace('/', Path.DirectorySeparatorChar);
                        string fullPath = Path.GetFullPath(Path.Combine(extractedTempDirectoryPath, entryPath));
                        if (!IsPathUnderDirectory(fullPath, extractedTempDirectoryPath))
                        {
                            continue;
                        }

                        bool isDirectory = entry.IsFolder;
                        if (isDirectory && !LongPathFileSystem.DirectoryExists(fullPath))
                        {
                            continue;
                        }

                        if (!isDirectory)
                        {
                            try
                            {
                                fileMutationService.SetTimestamps(fullPath, false, null, entry.LastWriteTime, targetOnlyFileMutationOptions);
                            }
                            catch (OutOfMemoryException exception)
                            {
                                Environment.FailFast("アーカイブの必須更新日時復元中にメモリが不足しました。", exception);
                                throw;
                            }
                            catch (OperationCanceledException cancellation) when (inspection != null && token.IsCancellationRequested
                                && cancellation.CancellationToken == token && cancellation.InnerException == null)
                            { throw; }
                            catch (Exception lastWriteTimeRestoreException)
                            {
                                logPreparation("auto_install metadata_restore_required_failed archive=" + installPath + " path=" + fullPath + " error=" + lastWriteTimeRestoreException.Message);
                                throw new RequiredArchiveMetadataRestoreException(fullPath, lastWriteTimeRestoreException.Message, lastWriteTimeRestoreException);
                            }
                        }
                        else if (entry.LastWriteTime > DateTime.MinValue)
                        {
                            try
                            {
                                fileMutationService.SetTimestamps(fullPath, true, null, entry.LastWriteTime, targetOnlyFileMutationOptions);
                            }
                            catch (OutOfMemoryException exception)
                            {
                                Environment.FailFast("アーカイブのフォルダ更新日時復元中にメモリが不足しました。", exception);
                                throw;
                            }
                            catch (Exception directoryLastWriteRestoreException)
                            {
                                logPreparation("auto_install metadata_restore_optional_failed archive=" + installPath + " path=" + fullPath + " target=directory_last_write_time error=" + directoryLastWriteRestoreException.Message);
                            }
                        }

                        DateTime? creationTimeToRestore = entry.CreationTime > DateTime.MinValue ? entry.CreationTime : (DateTime?)null;
                        if (creationTimeToRestore.HasValue)
                        {
                            try
                            {
                                fileMutationService.SetTimestamps(fullPath, isDirectory, creationTimeToRestore, null, targetOnlyFileMutationOptions);
                            }
                            catch (OutOfMemoryException exception)
                            {
                                Environment.FailFast("アーカイブの作成日時復元中にメモリが不足しました。", exception);
                                throw;
                            }
                            catch (Exception creationTimeRestoreException)
                            {
                                logPreparation("auto_install metadata_restore_optional_failed archive=" + installPath + " path=" + fullPath + " target=creation_time error=" + creationTimeRestoreException.Message);
                            }
                        }

                        if (entry.LastAccessTime > DateTime.MinValue)
                        {
                            try
                            {
                                LongPathFileSystem.SetLastAccessTime(fullPath, isDirectory, entry.LastAccessTime);
                            }
                            catch (OutOfMemoryException exception)
                            {
                                Environment.FailFast("アーカイブのアクセス日時復元中にメモリが不足しました。", exception);
                                throw;
                            }
                            catch (Exception lastAccessTimeRestoreException)
                            {
                                logPreparation("auto_install metadata_restore_optional_failed archive=" + installPath + " path=" + fullPath + " target=last_access_time error=" + lastAccessTimeRestoreException.Message);
                            }
                        }
                    }
                    expandedPaths.Add(extractedTempDirectoryPath);
                    extractedTempDirectoryPath = null;
                    if (inspection?.BorrowedFileName != null) { continue; }
                    TempDirectoryPublisher.TryDeleteManagedPath(
                        installPath,
                        logPreparation,
                        (path, cleanupException) =>
                        {
                            if (cleanupException is OutOfMemoryException)
                            {
                                Environment.FailFast("管理元アーカイブの回収中にメモリが不足しました。", cleanupException);
                            }
                            logPreparation("auto_install cleanup_failed path=" + path + " error=" + cleanupException.Message);
                        });
                }
            }
            catch (OutOfMemoryException exception)
            {
                Environment.FailFast("アーカイブ入力の準備中にメモリが不足しました。", exception);
                throw;
            }
            catch (RequiredArchiveMetadataRestoreException metadataRestoreException)
            {
                DeleteExtractedTemporaryDirectory(extractedTempDirectoryPath, fileMutationService, targetOnlyFileMutationOptions, logPreparation);
                BMSLibrary.OperationDialogMessage notice = OperationNoticeGrouping.CreatePathNotice(Resources.Warn_ArchiveTimestampRestoreFailed,
                    Resources.MessageBoxTitle_Warning, MessageBoxImage.Exclamation,
                    [installPath, metadataRestoreException.RestoredPath, metadataRestoreException.Message], causeArgument: 2);
                if (inspection != null)
                {
                    throw new InvalidDataException(notice.MessageBoxText, metadataRestoreException);
                }
                notices.Add(notice);
            }
            catch (ArchiveInputRejectedException rejection) when (inspection != null)
            {
                DeleteExtractedTemporaryDirectory(extractedTempDirectoryPath, fileMutationService, targetOnlyFileMutationOptions, logPreparation);
                inspection.Rejection = rejection.Reason;
            }
            catch (Exception ex)
            {
                DeleteExtractedTemporaryDirectory(extractedTempDirectoryPath, fileMutationService, targetOnlyFileMutationOptions, logPreparation);
                if (inspection != null)
                {
                    throw;
                }
                sourceStopwatch.Stop();
                logPreparation("auto_install extract_failed path=" + installPath + " elapsedMs=" + sourceStopwatch.ElapsedMilliseconds + " error=" + ex.Message);
                notices.Add(CreateArchiveFailureNotice(installPath, ex));
            }
            finally
            {
                progressWriter.TryWrite(PackageInstallProgressUpdate.SourceProcessed(installPath, i + 1, installSources.Length));
            }
        }
        return expandedPaths;
    }

    /// <summary>展開失敗の対象書庫と、判明している拒否対象のエントリ名を標本にも全文で示します。</summary>
    internal static BMSLibrary.OperationDialogMessage CreateArchiveFailureNotice(string archive, Exception failure)
    {
        // 拒否の詳細は定型の理由と書庫内の対象名です。一般例外だけを自由記述の原因として短くします。
        return failure is ArchiveInputRejectedException rejection
            ? OperationNoticeGrouping.CreatePathNotice(Resources.Warn_ArchiveExtractFailed, Resources.MessageBoxTitle_Warning,
                MessageBoxImage.Exclamation, [archive, FormatArchiveRejection(rejection)])
            : OperationNoticeGrouping.CreatePathNotice(Resources.Warn_ArchiveExtractFailed, Resources.MessageBoxTitle_Warning,
                MessageBoxImage.Exclamation, [archive, failure.Message], causeArgument: 1);
    }

    private static string FormatArchiveRejection(ArchiveInputRejectedException rejection)
    {
        string reason = rejection.Reason switch
        {
            PlaylistCollectionEmptyReason.EncryptedArchiveEntry => Resources.Warn_ArchiveEncryptedDetail,
            PlaylistCollectionEmptyReason.ArchiveEntrySizeMismatch => Resources.Warn_ArchiveEntrySizeMismatchDetail,
            PlaylistCollectionEmptyReason.InvalidArchiveEntryName => Resources.Warn_ArchiveInvalidEntryNameDetail,
            PlaylistCollectionEmptyReason.ArchivePathTypeConflict => Resources.Warn_ArchivePathTypeConflictDetail,
            PlaylistCollectionEmptyReason.UnsafeArchivePath => Resources.Warn_ArchiveUnsafePathDetail,
            PlaylistCollectionEmptyReason.MissingArchiveLastWriteTime => Resources.Warn_ArchiveLastWriteTimeMissingDetail,
            _ => throw new UnreachableException($"通常導入に未対応の書庫拒否理由です: {rejection.Reason}")
        };
        return string.IsNullOrWhiteSpace(rejection.EntryName) ? reason
            : string.Format(Resources.Warn_ArchiveDetailWithEntryName, reason, rejection.EntryName);
    }

    /// <summary>
    /// Executes only the package physical phase and returns its detached destination projection.
    /// The executor-local durable marker releases source cleanup after physical validation; it does
    /// not represent canonical library durability. The caller must append confirmed facts to one
    /// operation-scoped library mutation session.
    /// </summary>
    /// <param name="package">Detached package source to move.</param>
    /// <param name="installationDirectory">Explicit destination directory.</param>
    /// <param name="options">Library options captured for the owning operation.</param>
    /// <param name="createFolderPath">Auto-naming callback used by the package mover.</param>
    /// <param name="getDisplayedExceptionMessage">Failure text formatter for optional diagnostics.</param>
    /// <param name="fileMutationService">Physical file mutation service.</param>
    /// <param name="notices">Operation notice collector used only when failure notices are requested.</param>
    /// <param name="targetOnlyFileMutationOptions">Single-target mutation options.</param>
    /// <param name="recursiveDirectoryTreeFileMutationOptions">Recursive source cleanup options.</param>
    /// <param name="logInstallPerformance">Performance diagnostic sink.</param>
    /// <param name="sourceCleanupPolicy">Source cleanup policy after a validated physical move.</param>
    /// <param name="showMessageBoxOnInstallFail">Whether the package mover queues its failure dialog.</param>
    /// <param name="existingHashes">Operation snapshot plus any caller-owned overlay used for duplicate guarding.</param>
    /// <param name="independentOwnershipLookup">Independent ownership evidence for residual cleanup.</param>
    /// <param name="excludedComponentPaths">Source components excluded from the physical move.</param>
    /// <param name="validatePhysicalResult">Optional validation performed before source cleanup is released.</param>
    /// <param name="enqueueDiagnosticEffect">Post-lease diagnostic-effect sink.</param>
    /// <returns>Detached physical result plus an executor-local receipt.</returns>
    internal PackagePhysicalMoveResult MovePackageFilesPhysicalWithReceipt(
        ChartPackage package,
        string installationDirectory,
        BmsLibraryOptionsSnapshot options,
        Func<IEnumerable<ChartFile>, string, string> createFolderPath,
        Func<Exception, string> getDisplayedExceptionMessage,
        IFileMutationService fileMutationService,
        LibraryOperationNotices notices,
        FileMutationOptions targetOnlyFileMutationOptions,
        FileMutationOptions recursiveDirectoryTreeFileMutationOptions,
        Action<string> logInstallPerformance,
        PackageSourceCleanupPolicy sourceCleanupPolicy,
        bool showMessageBoxOnInstallFail = true,
        IPrimaryHashLookup existingHashes = null,
        IInstalledChartLookupIndex independentOwnershipLookup = null,
        ISet<string> excludedComponentPaths = null,
        Func<PackageInstallExecutionResult, Exception> validatePhysicalResult = null,
        Action<Action> enqueueDiagnosticEffect = null)
    {
        PackageInstallExecutionResult physicalResult = null;
        FileDbMutationReceipt receipt = MovePackageFilesWithReceipt(
            package,
            installationDirectory,
            options == null ? null : options with { ExcludeUnnecessaryInstallFiles = false },
            createFolderPath,
            getDisplayedExceptionMessage,
            fileMutationService,
            notices,
            targetOnlyFileMutationOptions,
            recursiveDirectoryTreeFileMutationOptions,
            logInstallPerformance,
            installResult =>
            {
                physicalResult = installResult;
                Exception validationFailure = null;
                try
                {
                    validationFailure = validatePhysicalResult?.Invoke(installResult);
                }
                catch (Exception exception)
                {
                    validationFailure = exception;
                }
                // FileDbMutationExecutor needs a durable boundary before it releases source cleanup.
                // この局所物理経路の marker は source cleanup の許可だけを表します。
                // canonical library durability is established later by the owning mutation session.
                return validationFailure == null
                    ? FileDbMutationCommitResult.Durable()
                    : FileDbMutationCommitResult.Failed(validationFailure);
            },
            sourceCleanupPolicy,
            showMessageBoxOnInstallFail,
            existingHashes,
            independentOwnershipLookup,
            excludedComponentPaths,
            onPreflightPrepared: installResult => physicalResult ??= installResult,
            enqueueDiagnosticEffect: enqueueDiagnosticEffect);
        return new PackagePhysicalMoveResult(physicalResult, receipt);
    }

    /// <summary>
    /// package install の filesystem 操作を destination-local staging と durable DB receipt の境界で実行します。
    /// source は DB owner が durable receipt を返すまで保持し、cleanup はその後だけ行います。
    /// 開始時の別保留入力を渡した場合は追加残存整理だけから保護します。
    /// 宛先未指定の単体譜面も新規フォルダへ導入します。単体入力の物理計画はそのファイルだけを含み、親や兄弟を変更しません。
    /// </summary>
    internal FileDbMutationReceipt MovePackageFilesWithReceipt(
        ChartPackage package,
        string installationDirectory,
        BmsLibraryOptionsSnapshot options,
        Func<IEnumerable<ChartFile>, string, string> createFolderPath,
        Func<Exception, string> getDisplayedExceptionMessage,
        IFileMutationService fileMutationService,
        LibraryOperationNotices notices,
        FileMutationOptions targetOnlyFileMutationOptions,
        FileMutationOptions recursiveDirectoryTreeFileMutationOptions,
        Action<string> logInstallPerformance,
        Func<PackageInstallExecutionResult, FileDbMutationCommitResult> applyDurableCommit,
        PackageSourceCleanupPolicy sourceCleanupPolicy,
        bool showMessageBoxOnInstallFail = true,
        IPrimaryHashLookup existingHashes = null,
        IInstalledChartLookupIndex independentOwnershipLookup = null,
        ISet<string> excludedComponentPaths = null,
        Action<PackageInstallExecutionResult> onPreflightPrepared = null,
        Action<Action> enqueueDiagnosticEffect = null,
        PendingInstallInputProtection pendingInputProtection = null)
    {
        return MovePackageFilesCore(
            package,
            installationDirectory,
            options,
            createFolderPath,
            getDisplayedExceptionMessage,
            fileMutationService,
            notices,
            targetOnlyFileMutationOptions,
            recursiveDirectoryTreeFileMutationOptions,
            logInstallPerformance,
            applyDurableCommit,
            sourceCleanupPolicy,
            showMessageBoxOnInstallFail,
            existingHashes,
            independentOwnershipLookup,
            excludedComponentPaths,
            onPreflightPrepared,
            enqueueDiagnosticEffect,
            deferDurableCommitToSession: false,
            sessionPreparedObserver: null,
            isPreflightRefusal: out _,
            pendingInputProtection: pendingInputProtection);
    }

    /// <summary>単体譜面・フォルダの読取り入力から新規導入フォルダを固定します。明示宛先は維持し、未指定時は同一要求の予約と既存実体を避けます。入力の物理的な範囲は変更しません。</summary>
    internal string PrepareInstallDestination(ChartPackage package, string installationDirectory,
        BmsLibraryOptionsSnapshot options, Func<IEnumerable<ChartFile>, string, string> createFolderPath,
        ISet<string> reservedDestinations)
    {
        if (!string.IsNullOrWhiteSpace(installationDirectory))
        { return installationDirectory; }
        bool isSingleFile = LongPathFileSystem.FileExists(package.path);
        if (!isSingleFile && !LongPathFileSystem.DirectoryExists(package.path))
        { return installationDirectory; }
        List<PackageChartEntry> entries = SelectInstallTargetEntries(package?.ChartEntries,
            new HashSet<string>([package.path], StringComparer.OrdinalIgnoreCase), package.path, isSingleFile);
        if (options?.ExcludeUnnecessaryInstallFiles == true)
        {
            entries.RemoveAll(entry => InstallFileExclusion.IsFileExcluded(entry.Chart.Path));
        }
        return ResolveNewInstallDestination(entries.Select(entry => entry.Chart), options, createFolderPath, reservedDestinations);
    }

    /// <summary>新規導入の命名・衝突回避を事前準備と直接実行で共用し、要求内の予約があれば同時に登録します。</summary>
    private static string ResolveNewInstallDestination(IEnumerable<ChartFile> charts,
        BmsLibraryOptionsSnapshot options, Func<IEnumerable<ChartFile>, string, string> createFolderPath,
        ISet<string> reservedDestinations = null)
    {
        string baseDirectory = createFolderPath?.Invoke(charts, options?.BMSInstallDir);
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            throw new IOException("The package destination could not be determined.");
        }
        string destination = baseDirectory;
        int suffix = 1;
        while (LongPathFileSystem.EntryExists(destination) || reservedDestinations?.Contains(destination) == true)
        { destination = baseDirectory + "(" + ++suffix + ")"; }
        reservedDestinations?.Add(destination);
        return destination;
    }

    /// <summary>
    /// 導入・フォルダ統合の session 向けに filesystem promotion までを実行します。
    /// canonical durable apply と source cleanup は outer session が所有し、ここでは実行しません。
    /// 開始時の別保留入力を渡した場合は追加残存整理だけから保護します。
    /// 新規宛先の準備は入力種別で共用しますが、単体譜面はそのファイルだけを新規フォルダへ配置します。
    /// </summary>
    /// <param name="onMutationScopePrepared">読み取りpreflightで実src/dstを確定した後、最初の物理副作用前に条件付きPを取得します。falseはBusyの継続可能な未処理、trueはcleanup終端まで保持する受理を表します。</param>
    /// <param name="preparedDestinationDirectory">同じ受理操作で停止前に固定した実宛先。指定時は名前計算を繰り返しません。</param>
    /// <param name="moveTimings">物理的な準備の時間を操作単位で集計する任意の診断先です。</param>
    /// <param name="installInputReferences">不要ファイルが残る場合に追加整理から保護する、開始時の保留の元入力です。</param>
    internal PackageInstallSessionMoveResult MovePackageFilesForInstallSession(
        ChartPackage package,
        string installationDirectory,
        BmsLibraryOptionsSnapshot options,
        Func<IEnumerable<ChartFile>, string, string> createFolderPath,
        Func<Exception, string> getDisplayedExceptionMessage,
        IFileMutationService fileMutationService,
        LibraryOperationNotices notices,
        FileMutationOptions targetOnlyFileMutationOptions,
        FileMutationOptions recursiveDirectoryTreeFileMutationOptions,
        Action<string> logInstallPerformance,
        PackageSourceCleanupPolicy sourceCleanupPolicy,
        bool showMessageBoxOnInstallFail = true,
        IPrimaryHashLookup existingHashes = null,
        IInstalledChartLookupIndex independentOwnershipLookup = null,
        ISet<string> excludedComponentPaths = null,
        Action<PackageInstallExecutionResult> onPreflightPrepared = null,
        Action<Action> enqueueDiagnosticEffect = null,
        Func<string, string, bool> onMutationScopePrepared = null,
        string preparedDestinationDirectory = null,
        PendingInstallInputProtection pendingInputProtection = null,
        OperationPhaseTimings<EstimatedInstallMovePhase> moveTimings = null,
        IReadOnlyList<PendingInstallInputReference> installInputReferences = null)
    {
        PackageInstallExecutionResult executionResult = null;
        PackageInstallSessionPhysicalMutation physicalMutation = null;
        FileDbMutationReceipt failureReceipt = MovePackageFilesCore(
            package,
            installationDirectory,
            options,
            createFolderPath,
            getDisplayedExceptionMessage,
            fileMutationService,
            notices,
            targetOnlyFileMutationOptions,
            recursiveDirectoryTreeFileMutationOptions,
            logInstallPerformance,
            applyDurableCommit: null,
            sourceCleanupPolicy,
            showMessageBoxOnInstallFail,
            existingHashes,
            independentOwnershipLookup,
            excludedComponentPaths,
            onPreflightPrepared,
            enqueueDiagnosticEffect,
            deferDurableCommitToSession: true,
            sessionPreparedObserver: (result, mutation) =>
            {
                executionResult = result;
                physicalMutation = mutation;
            },
            isPreflightRefusal: out bool isPreflightRefusal,
            onMutationScopePrepared: onMutationScopePrepared,
            preparedDestinationDirectory: preparedDestinationDirectory,
            pendingInputProtection: pendingInputProtection,
            moveTimings: moveTimings,
            installInputReferences: installInputReferences);
        return new PackageInstallSessionMoveResult(executionResult, physicalMutation, failureReceipt, isPreflightRefusal);
    }

    private FileDbMutationReceipt MovePackageFilesCore(
        ChartPackage package,
        string installationDirectory,
        BmsLibraryOptionsSnapshot options,
        Func<IEnumerable<ChartFile>, string, string> createFolderPath,
        Func<Exception, string> getDisplayedExceptionMessage,
        IFileMutationService fileMutationService,
        LibraryOperationNotices notices,
        FileMutationOptions targetOnlyFileMutationOptions,
        FileMutationOptions recursiveDirectoryTreeFileMutationOptions,
        Action<string> logInstallPerformance,
        Func<PackageInstallExecutionResult, FileDbMutationCommitResult> applyDurableCommit,
        PackageSourceCleanupPolicy sourceCleanupPolicy,
        bool showMessageBoxOnInstallFail,
        IPrimaryHashLookup existingHashes,
        IInstalledChartLookupIndex independentOwnershipLookup,
        ISet<string> excludedComponentPaths,
        Action<PackageInstallExecutionResult> onPreflightPrepared,
        Action<Action> enqueueDiagnosticEffect,
        bool deferDurableCommitToSession,
        Action<PackageInstallExecutionResult, PackageInstallSessionPhysicalMutation> sessionPreparedObserver,
        out bool isPreflightRefusal,
        Func<string, string, bool> onMutationScopePrepared = null,
        string preparedDestinationDirectory = null,
        PendingInstallInputProtection pendingInputProtection = null,
        OperationPhaseTimings<EstimatedInstallMovePhase> moveTimings = null,
        IReadOnlyList<PendingInstallInputReference> installInputReferences = null)
    {
        isPreflightRefusal = false;
        if (package == null)
        {
            throw new ArgumentNullException(nameof(package));
        }
        if (fileMutationService == null)
        {
            throw new ArgumentNullException(nameof(fileMutationService));
        }
        if (!deferDurableCommitToSession && applyDurableCommit == null)
        {
            throw new ArgumentNullException(nameof(applyDurableCommit));
        }

        string sourcePath = package.path;
        FileDbMutationPlan emptyPlan = new(
            Guid.NewGuid(),
            [],
            string.IsNullOrWhiteSpace(sourcePath) ? [] : [sourcePath],
            Array.Empty<FileDbMutationCleanupPathPlan>(),
            recursiveSourceCleanup: false);
        FileDbMutationReceipt failedReceipt = null;
        try
        {
            if (string.IsNullOrWhiteSpace(sourcePath))
            {
                isPreflightRefusal = true;
                throw new FileNotFoundException(Resources.Error_FileNotFound, sourcePath);
            }

            bool isSingleFile = LongPathFileSystem.FileExists(sourcePath);
            bool isDirectory = LongPathFileSystem.DirectoryExists(sourcePath);
            if (!isSingleFile && !isDirectory)
            {
                // 変更開始前に確定した source 欠落だけを拒否として扱います。
                // executor 内の同じ例外型は、予期しない physical failure のまま保持します。
                isPreflightRefusal = true;
                throw new FileNotFoundException(Resources.Error_FileNotFound, sourcePath);
            }

            bool isAutoNaming = string.IsNullOrWhiteSpace(installationDirectory);
            InstallSourceContents sourceContents = sourceCleanupPolicy != PackageSourceCleanupPolicy.MergeOwnedSourceContents
                && options?.ExcludeUnnecessaryInstallFiles == true
                ? CaptureInstallSourceContents(sourcePath, isDirectory)
                : null;
            bool hasExcludedContents = sourceContents?.ExcludedCount > 0;
            if (hasExcludedContents)
            {
                logInstallPerformance?.Invoke($"install_file_exclusion phase=placement path={sourcePath} count={sourceContents.ExcludedCount}");
                if (pendingInputProtection == null && installInputReferences != null)
                {
                    pendingInputProtection = new PendingInstallInputProtection(package, installInputReferences);
                }
            }
            bool moveWholeDirectory = isAutoNaming && isDirectory && !hasExcludedContents;
            List<string> installComponentFiles = sourceContents?.Files ?? (isSingleFile
                ? [sourcePath]
                : [.. LongPathFileSystem.EnumerateFileSystemEntries(sourcePath)]);
            var installComponentPathSet = new HashSet<string>(installComponentFiles, StringComparer.OrdinalIgnoreCase);
            IEnumerable<PackageChartEntry> chartEntries = package.ChartEntries;
            if (hasExcludedContents)
            {
                chartEntries = chartEntries.Where(entry => !IsExcludedInstallSourceFile(entry?.Chart?.Path, sourcePath, sourceContents));
            }
            (List<PackageChartEntry> installTargetEntries, ISet<string> componentExclusionPaths) = SelectPackagePlacementInputs(
                chartEntries, installComponentPathSet, sourcePath, isSingleFile,
                isAutoNaming ? null : existingHashes ?? EmptyPrimaryHashLookup.Instance, excludedComponentPaths);

            string destinationDirectory;
            if (isAutoNaming)
            {
                destinationDirectory = preparedDestinationDirectory ?? ResolveNewInstallDestination(
                    installTargetEntries.Select(entry => entry.Chart), options, createFolderPath);
                if (string.IsNullOrWhiteSpace(destinationDirectory))
                {
                    throw new IOException("The package destination could not be determined.");
                }
                if (preparedDestinationDirectory != null && LongPathFileSystem.EntryExists(destinationDirectory))
                {
                    throw new IOException(string.Format(Resources.Warn_MoveDestAlreadyExists, sourcePath, destinationDirectory));
                }
            }
            else
            {
                destinationDirectory = installationDirectory;
                if (string.IsNullOrWhiteSpace(destinationDirectory))
                {
                    throw new ArgumentException("An installation directory is required for an explicit install.", nameof(installationDirectory));
                }
            }

            if (isDirectory)
            {
                EnsureDirectoryMutationDestinationIsDistinct(sourcePath, destinationDirectory);
            }

            // mutation plan と同じコンポーネント／譜面候補を解決し、smart 判定、
            // source cleanup 計画、DB callback の前にパッケージ全体を検証します。
            ComponentMovePlanBuildResult componentPlan;
            List<KeyValuePair<string, string>> chartDestinationPaths;
            try
            {
                componentPlan = ValidatePackageDestinationTypes(
                    sourcePath,
                    isAutoNaming,
                    destinationDirectory,
                    installComponentFiles,
                    installTargetEntries,
                    componentExclusionPaths,
                    sourceContents,
                    isDirectory,
                    moveWholeDirectory,
                    out chartDestinationPaths);
            }
            catch (FileDbMutationDestinationTypeConflictException exception)
            {
                // 型衝突をパッケージ拒否へ分類するのは、この外側の read-only 検証だけです。
                // executor 実行中の衝突は、下の通常の補償／エラー receipt 経路に残します。
                isPreflightRefusal = true;
                return CreatePreflightFailureReceipt(
                    emptyPlan,
                    sourcePath,
                    destinationDirectory,
                    exception);
            }

            if (!isAutoNaming && !LongPathFileSystem.DirectoryExists(destinationDirectory))
            {
                isPreflightRefusal = true;
                throw new DirectoryNotFoundException(Resources.Error_InstallDestinationMissing + Environment.NewLine + destinationDirectory);
            }

            if (onMutationScopePrepared != null && !onMutationScopePrepared(sourcePath, destinationDirectory))
            {
                isPreflightRefusal = true;
                return new FileDbMutationReceipt(emptyPlan.OperationId, FileDbMutationTerminalState.Failed,
                    false, 0, 0, [sourcePath], [destinationDirectory], [], [], [],
                    new InvalidOperationException(Resources.Warn_LibraryOperationBusy));
            }

            var mutationPaths = new List<FileDbMutationPathPlan>();
            var sourceCleanupFiles = new List<string>();
            var sourceCleanupDirectories = new List<FileDbMutationCleanupPathPlan>();
            var reservedTemporaryPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> sourceFilesBeforeMutation = null;
            List<string> excludedSourceDirectories = [];
            List<string> sourceCleanupBoundaryDirectories = [sourcePath];
            bool verifyResidualCleanup = (!isAutoNaming || hasExcludedContents)
                && (sourceCleanupPolicy == PackageSourceCleanupPolicy.DeleteVerifiedResidualContents
                    || sourceCleanupPolicy == PackageSourceCleanupPolicy.MergeOwnedSourceContents
                    || (hasExcludedContents && TempDirectoryPublisher.IsManagedPath(sourcePath)));
            if (verifyResidualCleanup)
            {
                try
                {
                    (IReadOnlyList<string> excludedFiles, List<string> excludedDirectories) = CaptureExcludedCleanupContents(sourcePath, sourceContents);
                    excludedSourceDirectories = excludedDirectories;
                    sourceFilesBeforeMutation = [.. EnumerateInstallResidualSourceFiles(sourcePath, isDirectory, sourceContents), .. excludedFiles];

                    if (package.delete_parent && !isAutoNaming
                        && sourceCleanupPolicy != PackageSourceCleanupPolicy.PreserveUnconsumedContents)
                    {
                        string parentPath = Path.GetDirectoryName(sourcePath);
                        bool destinationSharesParentRange = !string.IsNullOrWhiteSpace(parentPath)
                            && (IsSamePath(destinationDirectory, parentPath)
                                || IsPathUnderDirectory(destinationDirectory, parentPath)
                                || IsPathUnderDirectory(parentPath, destinationDirectory));
                        if (!string.IsNullOrWhiteSpace(parentPath) && !destinationSharesParentRange)
                        {
                            sourceFilesBeforeMutation = [.. sourceFilesBeforeMutation
                                .Concat(LongPathFileSystem.EnumerateFiles(parentPath, "*", System.IO.SearchOption.AllDirectories))
                                .Distinct(StringComparer.OrdinalIgnoreCase)];
                            sourceCleanupBoundaryDirectories.Add(parentPath);
                        }
                    }
                }
                catch (Exception ex)
                {
                    // A partial candidate scan cannot authorize deletion of
                    // residual contents.  Keep every extra candidate when any
                    // required source/parent enumeration is incomplete.
                    sourceFilesBeforeMutation = null;
                    logInstallPerformance?.Invoke(
                        "package_source_cleanup preflight_scan_failed path="
                        + sourcePath
                        + " errorType="
                        + ex.GetType().FullName
                        + " error="
                    + ex.Message);
                }
            }

            if (moveWholeDirectory)
            {
                mutationPaths.Add(CreateMutationPathPlan(
                    sourcePath,
                    destinationDirectory,
                    isDirectory: true,
                    destinationExists: false,
                    reservedTemporaryPaths));
                foreach (KeyValuePair<string, string> chart in chartDestinationPaths)
                {
                    if (string.IsNullOrWhiteSpace(chart.Value))
                    {
                        throw new InvalidOperationException(
                            "The package-install preflight did not produce a destination for chart path: " + chart.Key);
                    }
                }
                sourceCleanupDirectories.Add(new FileDbMutationCleanupPathPlan(sourcePath, recursive: true));
            }
            else
            {
                (IReadOnlyList<ComponentMovePlanItem> PlanItems, IReadOnlyList<string> SourceCleanupFiles) finalComponents = BuildFinalComponentMovePlan(componentPlan.PlanItems, chartDestinationPaths, destinationDirectory, options, logInstallPerformance);
                sourceCleanupFiles.AddRange(finalComponents.SourceCleanupFiles);
                foreach (ComponentMovePlanItem component in finalComponents.PlanItems)
                {
                    mutationPaths.Add(CreateMutationPathPlan(
                        component.SourcePath,
                        component.DestinationPath,
                        isDirectory: false,
                        destinationExists: LongPathFileSystem.EntryExists(component.DestinationPath),
                        reservedTemporaryPaths));
                }

                foreach (KeyValuePair<string, string> chart in chartDestinationPaths)
                {
                    if (string.IsNullOrWhiteSpace(chart.Value)) { continue; }
                    if (!LongPathFileSystem.FileExists(chart.Key))
                    {
                        throw new FileNotFoundException(Resources.Error_FileNotFound, chart.Key);
                    }
                    sourceCleanupFiles.Add(chart.Key);
                    EnsureMutationDestinationIsDistinct(chart.Key, chart.Value);
                    mutationPaths.Add(CreateMutationPathPlan(
                        chart.Key,
                        chart.Value,
                        isDirectory: false,
                        destinationExists: false,
                        reservedTemporaryPaths));
                }

                if (isAutoNaming && sourceContents != null)
                {
                    foreach (string directory in sourceContents.EmptyDirectories.Where(path => !IsSamePath(path, sourcePath)))
                    {
                        mutationPaths.Add(CreateMutationPathPlan(directory, BuildDestinationChartPath(sourcePath, destinationDirectory, directory),
                            isDirectory: true, destinationExists: false, reservedTemporaryPaths));
                    }
                }
                if (isDirectory)
                {
                    IEnumerable<string> sourceDirectories = sourceContents?.Directories
                        ?? LongPathFileSystem.EnumerateDirectories(sourcePath, "*", System.IO.SearchOption.AllDirectories);
                    foreach (string sourceDirectoryPath in sourceDirectories.OrderByDescending(path => path.Length))
                    {
                        if (!IsSamePath(sourceDirectoryPath, sourcePath))
                        {
                            sourceCleanupDirectories.Add(new FileDbMutationCleanupPathPlan(sourceDirectoryPath, recursive: false));
                        }
                    }
                    sourceCleanupDirectories.Add(new FileDbMutationCleanupPathPlan(sourcePath, recursive: false));
                }
                if (package.delete_parent && !isAutoNaming)
                {
                    string parentPath = Path.GetDirectoryName(sourcePath);
                    if (!string.IsNullOrWhiteSpace(parentPath))
                    {
                        bool destinationSharesParentRange = IsSamePath(destinationDirectory, parentPath)
                            || IsPathUnderDirectory(destinationDirectory, parentPath)
                            || IsPathUnderDirectory(parentPath, destinationDirectory);
                        if (!destinationSharesParentRange)
                        {
                            try
                            {
                                foreach (string parentDirectoryPath in LongPathFileSystem.EnumerateDirectories(
                                    parentPath,
                                    "*",
                                    System.IO.SearchOption.AllDirectories)
                                    .OrderByDescending(path => path.Length))
                                {
                                    if (sourceContents == null || !InstallFileExclusion.IsDirectoryExcluded(parentDirectoryPath))
                                    {
                                        sourceCleanupDirectories.Add(new FileDbMutationCleanupPathPlan(parentDirectoryPath, recursive: false));
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                logInstallPerformance?.Invoke(
                                    "package_source_cleanup parent_directory_scan_failed path="
                                    + parentPath
                                    + " errorType="
                                    + ex.GetType().FullName
                                    + " error="
                                    + ex.Message);
                            }
                            sourceCleanupDirectories.Add(new FileDbMutationCleanupPathPlan(parentPath, recursive: false));
                        }
                    }
                }

                if (verifyResidualCleanup)
                {
                    HashSet<string> plannedDestinationChartPaths = new(
                        chartDestinationPaths
                            .Select(item => item.Key)
                            .Where(path => !string.IsNullOrWhiteSpace(path)),
                        StringComparer.OrdinalIgnoreCase);
                    IPrimaryHashLookup plannedDestinationHashes = new PrimaryHashSetLookup(
                        installTargetEntries
                            .Where(entry => entry?.Chart != null
                                && plannedDestinationChartPaths.Contains(entry.Chart.Path))
                            .Select(entry => ChartLookupKey.GetPrimaryHash(entry.Chart))
                            .Where(hash => !string.IsNullOrWhiteSpace(hash)));
                    if (TryBuildVerifiedResidualCleanupFiles(
                        sourceFilesBeforeMutation,
                        sourceCleanupFiles,
                        independentOwnershipLookup,
                        plannedDestinationHashes,
                        sourceCleanupBoundaryDirectories,
                        sourceCleanupPolicy,
                        pendingInputProtection,
                        sourceContents?.ExcludedDirectories,
                        path => IsExcludedInstallSourceFile(path, sourcePath, sourceContents),
                        out List<string> verifiedResidualCleanupFiles,
                        out string residualCleanupDecisionReason))
                    {
                        sourceCleanupFiles.AddRange(verifiedResidualCleanupFiles);
                        sourceCleanupDirectories.InsertRange(0, excludedSourceDirectories.OrderByDescending(path => path.Length)
                            .Select(path => new FileDbMutationCleanupPathPlan(path, recursive: false)));
                        logInstallPerformance?.Invoke(
                            "package_source_cleanup verified_residuals path="
                            + sourcePath
                            + " count="
                            + verifiedResidualCleanupFiles.Count
                            + " reason="
                            + residualCleanupDecisionReason);
                    }
                    else
                    {
                        logInstallPerformance?.Invoke(
                            "package_source_cleanup residuals_retained path="
                            + sourcePath
                            + " reason="
                            + residualCleanupDecisionReason);
                    }
                }
            }

            FileDbMutationPlan plan = new(
                Guid.NewGuid(),
                mutationPaths,
                sourceCleanupFiles,
                sourceCleanupDirectories,
                recursiveSourceCleanup: false);
            string packageDestinationPath = isSingleFile
                ? chartDestinationPaths
                    .Where(path => string.Equals(path.Key, sourcePath, StringComparison.OrdinalIgnoreCase))
                    .Select(path => path.Value)
                    .SingleOrDefault()
                    ?? mutationPaths
                        .Where(path => string.Equals(path.SourcePath, sourcePath, StringComparison.OrdinalIgnoreCase))
                        .Select(path => path.DestinationPath)
                        .SingleOrDefault()
                    // A single-file package with no installable chart has no
                    // moved chart destination.  Keep its package path at the
                    // chosen installation directory instead of deriving a
                    // basename after preflight.
                    ?? destinationDirectory
                : destinationDirectory;
            var destinationMap = new PackageInstallDestinationMap(
                sourcePath,
                packageDestinationPath,
                mutationPaths,
                chartDestinationPaths);
            // Durable storage finalization may update a shared chart owner to
            // its destination before live package state is applied.  Preserve
            // each source key now so that finalization cannot make the map
            // lookup derive from an already-promoted path.
            List<(PackageChartEntry Entry, string SourcePath)> liveInstallEntrySnapshots = [];
            foreach (PackageChartEntry entry in installTargetEntries)
            {
                if (entry?.Chart == null)
                {
                    continue;
                }
                liveInstallEntrySnapshots.Add((entry, entry.Chart.Path));
            }
            var executor = new FileDbMutationExecutor(
                plan,
                fileMutationService,
                targetOnlyFileMutationOptions,
                recursiveDirectoryTreeFileMutationOptions);

            // 導入先の共通値はdetached項目で準備します。DB確定前はlive entryの
            // 現在値と導入状態を変更せず、既存の変更sessionの確定後に反映します。
            List<PackageChartEntry> detachedInstallEntries = [.. installTargetEntries
                .Select(entry => entry?.Chart)
                .Where(chart => chart != null)
                .Select(chart => PackageChartEntry.FromChart(chart))
                .Where(entry => entry != null)];
            foreach (PackageChartEntry detachedEntry in detachedInstallEntries)
            {
                detachedEntry.ClearPostInstallState();
            }
            List<ChartFile> detachedInstalledCharts = [.. detachedInstallEntries
                .Select(entry => entry?.Chart)
                .Where(chart => chart != null)
                .Select(chart => CreateInstalledChartProjection(
                    chart,
                    destinationMap.GetRequiredDestinationPath(chart.Path)))];
            PackageInstallExecutionResult detachedPackageResult =
                CreatePackageInstallExecutionResult(detachedInstallEntries, detachedInstalledCharts);
            detachedPackageResult.InstallPathToDelete = sourcePath;
            onPreflightPrepared?.Invoke(detachedPackageResult);

            if (deferDurableCommitToSession)
            {
                FileDbMutationPreparedCommit preparedCommit;
                using (moveTimings?.Measure(EstimatedInstallMovePhase.Prepare)) { preparedCommit = executor.Prepare(); }
                if (!preparedCommit.Prepared)
                {
                    FileDbMutationReceipt prepareFailureReceipt = preparedCommit.FailureReceipt;
                    if (showMessageBoxOnInstallFail)
                    {
                        enqueueDiagnosticEffect?.Invoke(() => notices.Add(CreatePackageMutationFailureNotice(
                            package?.path, destinationDirectory, prepareFailureReceipt?.Failure, getDisplayedExceptionMessage)));
                    }
                    return prepareFailureReceipt;
                }

                try
                {
                    sessionPreparedObserver?.Invoke(
                        detachedPackageResult,
                        new PackageInstallSessionPhysicalMutation(
                            preparedCommit,
                            committedCharts => ApplyLivePackageInstallState(
                                package,
                                destinationMap,
                                liveInstallEntrySnapshots,
                                committedCharts),
                            destinationDirectory,
                            plan,
                            mutationPaths.Where(path => !path.IsDirectory && string.Equals(Path.GetExtension(path.DestinationPath), ".txt", StringComparison.OrdinalIgnoreCase))
                                .Select(path => Path.GetDirectoryName(path.DestinationPath)).Distinct(StringComparer.OrdinalIgnoreCase)));
                    return null;
                }
                catch (Exception exception)
                {
                    return preparedCommit.FailBeforeDurableCommit(exception);
                }
            }

            FileDbMutationReceipt receipt = executor.Execute(() =>
            {
                // preflightの投影は維持し、単独実行も物理配置の成功後に保存用Txtを確定します。
                IReadOnlyList<ChartFile> installedCharts =
                    Lr2TextGroupResolver.ResolveCurrentChartFlags(detachedPackageResult.AddedCharts);
                detachedPackageResult.AddedCharts.Clear();
                detachedPackageResult.AddedCharts.AddRange(installedCharts);
                FileDbMutationCommitResult databaseResult = applyDurableCommit(detachedPackageResult);
                if (!databaseResult.DurableCommit)
                {
                    return databaseResult;
                }

                return FileDbMutationCommitResult.Durable(
                    () =>
                    {
                        if (databaseResult.Failure == null)
                        {
                            databaseResult.DurableFinalizer?.Invoke();
                            ApplyLivePackageInstallState(
                                package,
                                destinationMap,
                                liveInstallEntrySnapshots,
                                detachedPackageResult.AddedCharts.ToDictionary(chart => (chart.Kind, chart.Path)));
                        }
                    },
                    databaseResult.Failure);
            });
            if ((!receipt.DurableCommit
                || receipt.TerminalState == FileDbMutationTerminalState.DurableFinalizationFailed)
                && showMessageBoxOnInstallFail)
            {
                Action showFailure = () => notices.Add(CreatePackageMutationFailureNotice(
                    package?.path, destinationDirectory, receipt.Failure, getDisplayedExceptionMessage));
                enqueueDiagnosticEffect?.Invoke(showFailure);
            }
            return receipt;
        }
        catch (Exception exception)
        {
            failedReceipt = new FileDbMutationReceipt(
                emptyPlan.OperationId,
                FileDbMutationTerminalState.Failed,
                durableCommit: false,
                compensationAttemptCount: 0,
                cleanupAttemptCount: 0,
                [sourcePath],
                [],
                [],
                [],
                [],
                exception);
            if (showMessageBoxOnInstallFail)
            {
                Action showFailure = () => notices.Add(CreatePackageMutationFailureNotice(
                    package?.path, string.Empty, exception, getDisplayedExceptionMessage));
                enqueueDiagnosticEffect?.Invoke(showFailure);
            }
            return failedReceipt;
        }
    }

    private static void ApplyLivePackageInstallState(
        ChartPackage package,
        PackageInstallDestinationMap destinationMap,
        IEnumerable<(PackageChartEntry Entry, string SourcePath)> installTargetEntrySnapshots,
        IReadOnlyDictionary<(ChartFileKind Kind, string Path), ChartFile> committedCharts)
    {
        if (package == null || destinationMap == null)
        {
            return;
        }
        List<(PackageChartEntry Entry, string SourcePath)> entries = [.. (installTargetEntrySnapshots ?? [])
            .Where(snapshot => snapshot.Entry?.Chart != null)];
        // resource-only install では chart 自体を移動しないため install target は 0 件です。
        // その場合に元 pending package を空 package へ置換すると、後段の installed display
        // projection と DST clear/publication が元 chart identity を失います。chart live-state の
        // 更新対象がある場合だけ package path/entry を導入先へ進めます。
        if (entries.Count == 0)
        {
            return;
        }
        foreach ((PackageChartEntry Entry, string SourcePath) entry in entries)
        {
            string destinationPath = destinationMap.GetRequiredDestinationPath(entry.SourcePath);
            entry.Entry.ApplyCurrentChart(committedCharts[(entry.Entry.Chart.Kind, destinationPath)]);
        }
        package.path = destinationMap.PackageDestinationPath;
        foreach ((PackageChartEntry Entry, string SourcePath) entry in entries)
        {
            entry.Entry.ClearPostInstallState();
        }
        package.ReplaceChartEntries(entries.Select(entry => entry.Entry));
    }

    private static PackageInstallExecutionResult CreatePackageInstallExecutionResult(
        IEnumerable<PackageChartEntry> packageEntries,
        IEnumerable<ChartFile> addedCharts)
    {
        var result = new PackageInstallExecutionResult();
        List<PackageChartEntry> entries = [.. packageEntries ?? []];
        result.AddedEntries.AddRange(entries);
        foreach (PackageChartEntry entry in entries)
        {
            entry?.ClearPostInstallState();
        }
        result.AddedCharts.AddRange(
            addedCharts?.Where(chart => chart != null)
            ?? entries.Select(entry => entry?.Chart).Where(chart => chart != null));
        return result;
    }

    private static ChartFile CreateInstalledChartProjection(ChartFile source, string installedPath)
    {
        if (source == null || string.IsNullOrWhiteSpace(installedPath))
        {
            return source;
        }

        return ChartFileProjection.WithInstalledPath(source, installedPath);
    }

    private static IEnumerable<string> EnumerateInstallResidualSourceFiles(string sourcePath, bool isDirectory, InstallSourceContents contents)
        => contents?.Files ?? (isDirectory ? LongPathFileSystem.EnumerateFiles(sourcePath, "*", System.IO.SearchOption.AllDirectories) : [sourcePath]);

    private static (IReadOnlyList<string> Files, List<string> Directories) CaptureExcludedCleanupContents(string sourcePath, InstallSourceContents contents)
    {
        if (contents == null || contents.ExcludedCount == 0) { return ([], []); }
        var checkedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void RequireLocalPath(string path)
        {
            for (string current = path; IsSameOrContainedPath(current, sourcePath) && checkedPaths.Add(current); current = Path.GetDirectoryName(current))
            {
                if ((LongPathFileSystem.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException("The excluded path reaches a filesystem reparse point: " + current);
                }
            }
        }

        // 除外ディレクトリの中身を削除計画に加えるときは、リンク越しに本人の範囲を広げません。
        List<string> files = [.. contents.ExcludedFiles];
        List<string> directories = [];
        foreach (string file in files) { RequireLocalPath(file); }
        Stack<string> remaining = new(contents.ExcludedDirectories);
        while (remaining.TryPop(out string directory))
        {
            RequireLocalPath(directory);
            directories.Add(directory);
            (List<string> directoryFiles, List<string> children) = LongPathFileSystem.ListDirectory(directory, static _ => true);
            foreach (string file in directoryFiles) { RequireLocalPath(file); }
            files.AddRange(directoryFiles);
            foreach (string child in children) { remaining.Push(child); }
        }
        return (files, directories);
    }

    /// <summary>不要ファイルを含む清掃だけの導入で、通常の残存確認を通った本人の元入力だけを確定後の削除に渡します。除外がなければ従来の清掃計画を使います。</summary>
    internal static FileDbMutationPlan TryBuildExcludedInstallCleanupPlan(string sourcePath, bool isDirectory,
        IInstalledChartLookupIndex independentlyOwnedLookup, PendingInstallInputProtection pendingInputProtection, Action<string> logInfo)
    {
        InstallSourceContents contents = CaptureInstallSourceContents(sourcePath, isDirectory);
        if (contents.ExcludedCount == 0) { return null; }
        logInfo?.Invoke($"install_file_exclusion phase=placement path={sourcePath} count={contents.ExcludedCount}");

        List<string> verifiedFiles = [];
        List<FileDbMutationCleanupPathPlan> verifiedDirectories = [];
        try
        {
            (IReadOnlyList<string> excludedFiles, List<string> directories) = CaptureExcludedCleanupContents(sourcePath, contents);
            IEnumerable<string> files = EnumerateInstallResidualSourceFiles(sourcePath, isDirectory, contents).Concat(excludedFiles);
            if (TryBuildVerifiedResidualCleanupFiles(files, [], independentlyOwnedLookup, null, [sourcePath],
                PackageSourceCleanupPolicy.DeleteVerifiedResidualContents, pendingInputProtection, contents.ExcludedDirectories,
                path => IsExcludedInstallSourceFile(path, sourcePath, contents), out verifiedFiles, out string reason))
            {
                verifiedDirectories.AddRange(contents.Directories.Concat(directories).OrderByDescending(path => path.Length)
                    .Select(path => new FileDbMutationCleanupPathPlan(path, recursive: false)));
            }
            else
            {
                logInfo?.Invoke($"package_source_cleanup residuals_retained path={sourcePath} reason={reason}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            verifiedFiles.Clear();
            verifiedDirectories.Clear();
            logInfo?.Invoke($"package_source_cleanup preflight_scan_failed path={sourcePath} errorType={ex.GetType().FullName} error={ex.Message}");
        }
        return new FileDbMutationPlan(Guid.NewGuid(), [], verifiedFiles, verifiedDirectories, recursiveSourceCleanup: false);
    }

    private static bool TryBuildVerifiedResidualCleanupFiles(
        IEnumerable<string> sourceFilesBeforeMutation,
        IEnumerable<string> plannedSourceCleanupFiles,
        IInstalledChartLookupIndex independentlyOwnedLookup,
        IPrimaryHashLookup plannedDestinationHashes,
        IEnumerable<string> cleanupBoundaryDirectories,
        PackageSourceCleanupPolicy sourceCleanupPolicy,
        PendingInstallInputProtection pendingInputProtection,
        IReadOnlyList<string> excludedDirectoryRoots,
        Func<string, bool> isExcludedInstallSourceFile,
        out List<string> verifiedResidualCleanupFiles,
        out string reason)
    {
        verifiedResidualCleanupFiles = [];
        if (sourceFilesBeforeMutation == null)
        {
            reason = "source_scan_unavailable";
            return false;
        }

        HashSet<string> plannedCleanupPaths = new(
            (plannedSourceCleanupFiles ?? [])
                .Where(path => !string.IsNullOrWhiteSpace(path)),
            StringComparer.OrdinalIgnoreCase);
        List<string> residualFiles = [.. (sourceFilesBeforeMutation ?? [])
            .Where(path => !string.IsNullOrWhiteSpace(path) && !plannedCleanupPaths.Contains(path))];
        if (pendingInputProtection != null
            && (residualFiles.Any(path => pendingInputProtection.IsReferencedByOtherPackage(path))
                || (excludedDirectoryRoots ?? []).Any(path => pendingInputProtection.IsReferencedByOtherPackage(path, candidateIsDirectory: true))))
        {
            reason = "residual_referenced_by_other_pending_package";
            return false;
        }

        foreach (string residualFilePath in residualFiles)
        {
            if (isExcludedInstallSourceFile(residualFilePath))
            {
                verifiedResidualCleanupFiles.Add(residualFilePath);
                continue;
            }
            if (!IsSupportedChartFilePath(residualFilePath))
            {
                reason = "residual_non_chart_file path=" + residualFilePath;
                verifiedResidualCleanupFiles.Clear();
                return false;
            }

            if (!TryGetRemainingChartLookupKey(residualFilePath, out string lookupKey, out reason))
            {
                verifiedResidualCleanupFiles.Clear();
                return false;
            }

            bool hasPlannedDestinationCopy = plannedDestinationHashes?.ContainsPrimaryHash(lookupKey) == true;
            IReadOnlyList<string> independentDirectories = independentlyOwnedLookup?.GetDistinctDirectoriesByPrimaryHash(lookupKey) ?? [];
            bool hasOwnedContentInsideCleanupBoundary = independentDirectories
                .Any(directory => IsPathWithinAnyCleanupBoundary(directory, cleanupBoundaryDirectories));
            // DB上の所持だけでは、入力元の残存物を消してよい根拠にしません。所持側の実ファイルの存在まで確かめます。
            // 今回の配置先に同じ譜面があれば結果は変わらないため、所持側の実ファイルの存在確認は省きます。
            bool hasIndependentInstalledCopy = !hasPlannedDestinationCopy
                && HasExistingOwnedChartFile(independentlyOwnedLookup, lookupKey, cleanupBoundaryDirectories);
            if (hasOwnedContentInsideCleanupBoundary
                && sourceCleanupPolicy != PackageSourceCleanupPolicy.MergeOwnedSourceContents)
            {
                reason = "residual_owned_chart_inside_cleanup_boundary path="
                    + residualFilePath
                    + " hash="
                    + lookupKey
                    + " directories="
                    + string.Join("|", independentDirectories);
                verifiedResidualCleanupFiles.Clear();
                return false;
            }
            if (!hasPlannedDestinationCopy && !hasIndependentInstalledCopy)
            {
                reason = "residual_chart_not_independently_owned path="
                    + residualFilePath
                    + " hash="
                    + lookupKey
                    + " independentDirectories="
                    + string.Join("|", independentDirectories);
                verifiedResidualCleanupFiles.Clear();
                return false;
            }
            verifiedResidualCleanupFiles.Add(residualFilePath);
        }

        reason = verifiedResidualCleanupFiles.Count == 0
            ? "safe_cleanup_allowed no_residual_candidates"
            : "safe_cleanup_allowed residual_files_verified count=" + verifiedResidualCleanupFiles.Count;
        return true;
    }

    /// <summary>
    /// 主ハッシュを持つ所持譜面の実ファイルが、指定した範囲の外に少なくとも一件実在するかを返します。
    /// 所持索引が持つ候補パスの存在確認だけを行い、実在する一件が見つかれば止めます。再ハッシュ・走査・列挙順への依存はありません。
    /// モデルのロックを保持した状態では呼びません（ファイルの存在確認を含むため）。
    /// </summary>
    /// <param name="ownership">所持譜面のパスを引く所持索引。</param>
    /// <param name="lookupHash">確認する主ハッシュ。</param>
    /// <param name="excludedBoundaryDirectories">削除され得る範囲。配下にあるコピーは裏付けにしません。</param>
    /// <param name="observeFile">確定した仮想配置で照会するときの実ファイルの確認。省略時は所持パスそのものを確認します。</param>
    internal static bool HasExistingOwnedChartFile(
        IInstalledChartLookupIndex ownership,
        string lookupHash,
        IEnumerable<string> excludedBoundaryDirectories,
        Func<string, bool> observeFile = null)
    {
        foreach (string path in ownership?.GetPathsByPrimaryHash(lookupHash) ?? [])
        {
            if (!string.IsNullOrWhiteSpace(path)
                && !IsPathWithinAnyCleanupBoundary(path, excludedBoundaryDirectories)
                && (observeFile ?? LongPathFileSystem.FileExists)(path))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 「既に所持」を理由に移動を省く主ハッシュのうち、実ファイルの裏付けが取れないものがある移動元の譜面を探します。
    /// 見つかれば、その移動元は物理変更の前に見送る必要があります（移動元の最後のコピーを、実体のない所持の記録を根拠に削除しないため）。
    /// 主ハッシュごとに裏付けを一度だけ確認します。
    /// </summary>
    /// <param name="sourceCharts">移動元から移す予定の譜面。</param>
    /// <param name="existingHashes">既に所持している主ハッシュの判定（移動元の譜面を除いたもの）。</param>
    /// <param name="ownership">所持譜面のパスを引く所持索引。</param>
    /// <param name="excludedBoundaryDirectories">この操作で削除され得る移動元。配下にあるコピーは裏付けにしません。</param>
    /// <param name="observeFile">仮想配置での譜面実在の確認。省略時は所持パスを確認します。</param>
    /// <returns>裏付けが取れなかった移動元側の譜面のうち、絶対パスの昇順（大文字小文字を無視）で先頭のパス。すべて裏付けがあれば null。</returns>
    internal static string FindUnverifiedAlreadyOwnedChartPath(
        IEnumerable<ChartFile> sourceCharts,
        IPrimaryHashLookup existingHashes,
        IInstalledChartLookupIndex ownership,
        IEnumerable<string> excludedBoundaryDirectories,
        Func<string, bool> observeFile = null)
    {
        if (existingHashes == null)
        {
            return null;
        }
        string[] boundaries = [.. excludedBoundaryDirectories ?? []];
        var verifiedByHash = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        string first = null;
        foreach (ChartFile chart in sourceCharts ?? [])
        {
            string hash = ChartLookupKey.GetPrimaryHash(chart);
            if (string.IsNullOrWhiteSpace(hash)
                || string.IsNullOrWhiteSpace(chart?.Path)
                || !existingHashes.ContainsPrimaryHash(hash))
            {
                continue;
            }
            if (!verifiedByHash.TryGetValue(hash, out bool verified))
            {
                verifiedByHash[hash] = verified = HasExistingOwnedChartFile(ownership, hash, boundaries, observeFile);
            }
            if (!verified && (first == null || StringComparer.OrdinalIgnoreCase.Compare(chart.Path, first) < 0))
            {
                first = chart.Path;
            }
        }
        return first;
    }

    /// <summary>
    /// operation 開始時 snapshot に、同じ install session で実際に physical success した chart だけを重ねる lookup です。
    /// 未実行予約や failed/skipped package は追加しません。
    /// 保留導入に加えて、重複グループの一括整理が、全予定移動元を除いた基準へ同じ操作で成功した譜面だけを重ねるために使います。
    /// </summary>
    internal sealed class SessionSuccessOwnershipOverlay : IInstalledChartLookupIndex
    {
        private readonly IInstalledChartLookupIndex ownershipBaseline;
        private readonly IPrimaryHashLookup hashBaseline;
        private readonly PrimaryHashSetLookup successfulPrimaryHashes = new();
        private readonly Dictionary<string, HashSet<string>> successfulDirectoriesByHash =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, HashSet<string>> successfulPathsByHash =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>operation 開始時 snapshot に physical-success facts だけを重ねる lookup を作成します。</summary>
        /// <param name="ownershipBaseline">operation 開始時の directory ownership snapshot。</param>
        /// <param name="hashBaseline">primary hash 判定用 snapshot。省略時は ownership baseline を使用します。</param>
        internal SessionSuccessOwnershipOverlay(
            IInstalledChartLookupIndex ownershipBaseline,
            IPrimaryHashLookup hashBaseline = null)
        {
            this.ownershipBaseline = ownershipBaseline;
            this.hashBaseline = hashBaseline ?? ownershipBaseline;
        }

        /// <summary>baseline と operation-local physical-success directory を合わせた hash 数。</summary>
        public int HashCount => (ownershipBaseline?.HashCount ?? 0)
            + successfulDirectoriesByHash.Keys.Count(hash =>
                ownershipBaseline == null
                || ownershipBaseline.GetDistinctDirectoriesByPrimaryHash(hash).Count == 0);

        /// <summary>baseline と operation-local physical-success hash を合わせた distinct primary hash 数。</summary>
        public int DistinctPrimaryHashCount => (hashBaseline?.DistinctPrimaryHashCount ?? 0)
            + successfulPrimaryHashes.PrimaryHashes.Count(hash => hashBaseline?.ContainsPrimaryHash(hash) != true);

        public bool ContainsPrimaryHash(string lookupHash)
            => hashBaseline?.ContainsPrimaryHash(lookupHash) == true
               || successfulPrimaryHashes.ContainsPrimaryHash(lookupHash);

        public int GetPrimaryHashCount(string lookupHash)
            => (hashBaseline?.GetPrimaryHashCount(lookupHash) ?? 0)
               + successfulPrimaryHashes.GetPrimaryHashCount(lookupHash);

        public IReadOnlyList<string> GetDistinctDirectoriesByPrimaryHash(string lookupHash)
        {
            HashSet<string> directories = new(
                ownershipBaseline?.GetDistinctDirectoriesByPrimaryHash(lookupHash) ?? [],
                StringComparer.OrdinalIgnoreCase);
            if (successfulDirectoriesByHash.TryGetValue(lookupHash, out HashSet<string> successfulDirectories))
            {
                directories.UnionWith(successfulDirectories);
            }
            return [.. directories];
        }

        /// <summary>baseline の所持譜面のパスに、この操作で配置に成功した譜面のパスを加えて返します。</summary>
        public IReadOnlyList<string> GetPathsByPrimaryHash(string lookupHash)
        {
            IReadOnlyList<string> baselinePaths = ownershipBaseline?.GetPathsByPrimaryHash(lookupHash) ?? [];
            if (string.IsNullOrWhiteSpace(lookupHash)
                || !successfulPathsByHash.TryGetValue(lookupHash, out HashSet<string> successfulPaths))
            {
                return baselinePaths;
            }
            return [.. baselinePaths.Union(successfulPaths, StringComparer.OrdinalIgnoreCase)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)];
        }

        public int GetUniquePrimaryHashCountByDirectory(string directoryPath)
        {
            int baselineCount = ownershipBaseline?.GetUniquePrimaryHashCountByDirectory(directoryPath) ?? 0;
            if (string.IsNullOrWhiteSpace(directoryPath))
            {
                return baselineCount;
            }
            string normalizedDirectory = Path.GetFullPath(directoryPath);
            int successfulCount = successfulDirectoriesByHash.Count(item =>
                item.Value.Contains(normalizedDirectory)
                && !(ownershipBaseline?.GetDistinctDirectoriesByPrimaryHash(item.Key) ?? [])
                    .Contains(normalizedDirectory, StringComparer.OrdinalIgnoreCase));
            return baselineCount + successfulCount;
        }

        /// <summary>physical prepare が成功した chart だけを後続 package 判定用 overlay へ追加します。</summary>
        internal void AddSuccessfulCharts(IEnumerable<ChartFile> charts)
        {
            foreach (ChartFile chart in charts ?? [])
            {
                string lookupHash = ChartLookupKey.GetPrimaryHash(chart);
                if (string.IsNullOrWhiteSpace(lookupHash))
                {
                    continue;
                }
                successfulPrimaryHashes.AddPrimaryHash(lookupHash);
                if (!string.IsNullOrWhiteSpace(chart?.Path))
                {
                    if (!successfulPathsByHash.TryGetValue(lookupHash, out HashSet<string> paths))
                    {
                        successfulPathsByHash.Add(lookupHash, paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                    }
                    paths.Add(chart.Path);
                }
                string chartDirectory = string.IsNullOrWhiteSpace(chart?.Path)
                    ? null
                    : Path.GetDirectoryName(chart.Path);
                if (string.IsNullOrWhiteSpace(chartDirectory))
                {
                    continue;
                }
                string normalizedDirectory = Path.GetFullPath(chartDirectory);
                if (!successfulDirectoriesByHash.TryGetValue(lookupHash, out HashSet<string> directories))
                {
                    directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    successfulDirectoriesByHash.Add(lookupHash, directories);
                }
                directories.Add(normalizedDirectory);
            }
        }

    }

    /// <summary>operation 開始時 snapshot に success overlay を重ねた install lookup を作成します。</summary>
    internal SessionSuccessOwnershipOverlay CreateSessionSuccessOwnershipOverlay(
        IInstalledChartLookupIndex ownershipBaseline,
        IPrimaryHashLookup hashBaseline = null)
    {
        return new SessionSuccessOwnershipOverlay(ownershipBaseline, hashBaseline);
    }

    private static bool IsPathWithinAnyCleanupBoundary(
        string path,
        IEnumerable<string> cleanupBoundaryDirectories)
    {
        return (cleanupBoundaryDirectories ?? [])
            .Where(boundary => !string.IsNullOrWhiteSpace(boundary))
            .Any(boundary => IsSameOrContainedPath(path, boundary));
    }

    private static bool IsSameOrContainedPath(string path, string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(directoryPath))
        {
            return false;
        }
        try
        {
            string normalizedPath = Path.GetFullPath(path)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string normalizedDirectory = Path.GetFullPath(directoryPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(normalizedPath, normalizedDirectory, StringComparison.OrdinalIgnoreCase)
                || normalizedPath.StartsWith(
                    normalizedDirectory + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase)
                || normalizedPath.StartsWith(
                    normalizedDirectory + Path.AltDirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return IsPathUnderDirectory(path, directoryPath)
                || string.Equals(path, directoryPath, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static void EnsureDirectoryMutationDestinationIsDistinct(
        string sourceDirectory,
        string destinationDirectory)
    {
        if (IsSameOrContainedPath(sourceDirectory, destinationDirectory)
            || IsSameOrContainedPath(destinationDirectory, sourceDirectory))
        {
            throw new IOException("A directory source and destination must not overlap.");
        }
    }

    private static FileDbMutationPathPlan CreateMutationPathPlan(
        string sourcePath,
        string destinationPath,
        bool isDirectory,
        bool destinationExists,
        ISet<string> reservedTemporaryPaths)
    {
        string stagingPath = CreateReservedSiblingPath(destinationPath, "stage", reservedTemporaryPaths);
        string backupPath = destinationExists
            ? CreateReservedSiblingPath(destinationPath, "backup", reservedTemporaryPaths)
            : string.Empty;
        return new FileDbMutationPathPlan(
            sourcePath,
            destinationPath,
            stagingPath,
            backupPath,
            isDirectory);
    }

    private static string CreateReservedSiblingPath(
        string destinationPath,
        string purpose,
        ISet<string> reservedPaths)
    {
        string candidatePath;
        do
        {
            candidatePath = LongPathFileSystem.CreateMutationSiblingPath(destinationPath, purpose);
        }
        while (!reservedPaths.Add(candidatePath));
        return candidatePath;
    }

    private static void EnsureMutationDestinationIsDistinct(string sourcePath, string destinationPath)
    {
        if (string.Equals(
            LongPathFileSystem.NormalizePathForStorage(sourcePath),
            LongPathFileSystem.NormalizePathForStorage(destinationPath),
            StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("Source path and destination path are the same.");
        }
    }

    private static void EnsureUniqueDestinationPath(ISet<string> reservedPaths, string destinationPath)
    {
        if (!reservedPaths.Add(destinationPath))
        {
            throw new IOException("The immutable mutation plan contains duplicate destination paths.");
        }
    }

    /// <summary>導入失敗の案内を作り、複数失敗の標本でもパッケージ元と導入先を全文で示します。</summary>
    internal static BMSLibrary.OperationDialogMessage CreatePackageMutationFailureNotice(string packagePath, string destinationDirectory,
        Exception exception, Func<Exception, string> getDisplayedExceptionMessage)
        => OperationNoticeGrouping.CreatePathNotice(Resources.Error_InstallFailed, Resources.MessageBoxTitle_Error, MessageBoxImage.Hand,
            [packagePath, destinationDirectory, getDisplayedExceptionMessage?.Invoke(exception) ?? exception?.Message ?? "Unknown mutation failure."], causeArgument: 2);

    private static bool TryGetRemainingChartLookupKey(string remainingFilePath, out string lookupKey, out string reason)
    {
        lookupKey = null;
        reason = null;
        try
        {
            lookupKey = ChartFileKindResolver.IsBmsonFilePath(remainingFilePath)
                ? ChartLookupKey.GetPrimaryHash(BmsonChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(remainingFilePath)))
                : ChartFileContentReader.ReadSnapshot(remainingFilePath).Md5;
        }
        catch (Exception ex)
        {
            reason = "remaining_chart_load_failed path=" + remainingFilePath + " errorType=" + ex.GetType().FullName + " error=" + ex.Message;
            return false;
        }

        if (string.IsNullOrWhiteSpace(lookupKey))
        {
            reason = "remaining_chart_hash_unavailable path=" + remainingFilePath;
            return false;
        }
        return true;
    }

    private static bool IsSupportedChartFilePath(string filePath)
    {
        return ChartFileKindResolver.IsSupportedChartFilePath(filePath);
    }


    /// <summary>
    /// 登録済みBMSルートと配下を除外し、入力と既存重複群を一回の取得結果で現行の非重複単位へ揃えます。
    /// 従来の発見対象である譜面fileまたはdirectoryの入力と接続する対象だけ、捕捉した完全性設定で自動新規導入と保留へ分類します。
    /// 全定義による発見・グループ化を終え、同一または捕捉済みの親に包含されるパッケージをまとめてから、使用資源の件数と警告を確定します。
    /// </summary>
    /// <param name="fullySelectedDirectories">元入力で直下全項目を選択した不変集合です。nullだけが未捕捉で、既知空は確保先から再判定しません。</param>
    /// <param name="requireCompleteUsedResourcesForAutoInstall">音声以外の使用画像・動画・補助画像も必須にする場合はtrue。音源の条件は変えません。今回の操作で捕捉済みの値を渡します。</param>
    /// <param name="autoNewInstallMinAudioHealth">各譜面の同梱分の音源充足率に要求する最低値。90～100の範囲外は自動新規導入を許可しません。今回の操作で捕捉済みの値を渡します。</param>
    /// <param name="intakeOptions">受理時に捕捉した、不要ファイル除外とサブフォルダ譜面整理を含む導入設定です。</param>
    /// <param name="progressWriter">実際のパッケージ検出と確認の通知先です。</param>
    /// <param name="excludedInstallEntries">書庫を展開する前の除外記録を引き継ぐ場合に渡します。</param>
    public AutoInstallWorkflowResult PrepareAutoInstallWorkflow(
        IEnumerable<string> installPaths,
        IEnumerable<ChartPackage> currentPendingPackages,
        IEnumerable<string> registeredBmsRoots,
        Func<ChartFile, bool> isInstalledChart,
        IPrimaryHashLookup installedChartLookup = null,
        CancellationToken token = default, bool requireCompleteUsedResourcesForAutoInstall = false, IReadOnlySet<string> fullySelectedDirectories = null,
        int autoNewInstallMinAudioHealth = 99, BmsLibraryOptionsSnapshot intakeOptions = null, IPackageInstallProgressWriter progressWriter = null,
        HashSet<string> excludedInstallEntries = null)
    {
        var result = new AutoInstallWorkflowResult { OptionsSnapshot = intakeOptions };
        bool excludeUnnecessaryInstallFiles = intakeOptions?.ExcludeUnnecessaryInstallFiles == true;
        excludedInstallEntries = excludeUnnecessaryInstallFiles ? excludedInstallEntries ?? new(StringComparer.OrdinalIgnoreCase) : null;
        var totalStopwatch = Stopwatch.StartNew();
        var discoveryStopwatch = Stopwatch.StartNew();
        List<string> normalizedInstallPaths = [.. (installPaths ?? [])
            .Where(path => !string.IsNullOrWhiteSpace(path) && LongPathFileSystem.EntryExists(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        if (token.IsCancellationRequested)
        {
            result.ExcludedInstallEntryCount = excludedInstallEntries?.Count ?? 0;
            totalStopwatch.Stop();
            result.TotalMs = totalStopwatch.ElapsedMilliseconds;
            return result;
        }
        fullySelectedDirectories ??= PackageInstallInputSelection.Capture(normalizedInstallPaths);
        List<string> effectiveInputPaths = [.. PackageInstallInputSelection.NormalizeForExpansion(normalizedInstallPaths, fullySelectedDirectories)
            .Select(LongPathFileSystem.NormalizePathForStorage).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(path => !excludeUnnecessaryInstallFiles || !ExcludeInstallInput(path, excludedInstallEntries))];
        var explicitDirectories = new HashSet<string>(effectiveInputPaths.Where(LongPathFileSystem.DirectoryExists), StringComparer.OrdinalIgnoreCase);
        // 除外後の取得順とは分け、従来の親bucket出現順・直下file順・directory順を操作内だけ捕捉します。
        // 同じ親を後から指定したfileもそのbucketへ戻るため、生の入力ordinalによる全体sortは行いません。
        var inputEmitPositions = new Dictionary<string, (int Position, bool IsDirectory)>(StringComparer.OrdinalIgnoreCase);
        var firstInputWithin = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (IGrouping<string, string> bucket in effectiveInputPaths.GroupBy(Path.GetDirectoryName, StringComparer.OrdinalIgnoreCase))
        {
            foreach (string input in bucket.Where(path => LongPathFileSystem.FileExists(path) && ChartFileKindResolver.IsSupportedChartFilePath(path))
                .Concat(bucket.Where(LongPathFileSystem.DirectoryExists)))
            {
                if (!LongPathFileSystem.TryNormalizePhysicalScopePath(input, out string path) || inputEmitPositions.ContainsKey(path)) { continue; }
                int position = inputEmitPositions.Count;
                inputEmitPositions.Add(path, (position, LongPathFileSystem.DirectoryExists(path)));
                for (string ancestor = path; !string.IsNullOrEmpty(ancestor); ancestor = Path.GetDirectoryName(ancestor))
                {
                    firstInputWithin.TryAdd(ancestor, position);
                }
            }
        }
        List<ChartPackage> pendingPackages = [.. (currentPendingPackages ?? []).Where(pkg => pkg != null)];
        List<string> libraryDirectories = [.. (registeredBmsRoots ?? []).Where(dir => !string.IsNullOrWhiteSpace(dir))];
        List<ChartPackage> normalizablePending = [.. pendingPackages.Where(package => !libraryDirectories.Any(directory =>
            LongPathFileSystem.IsSameOrDescendantDirectoryPath(package.path, directory)))];
        Dictionary<string, PendingPackageScopeObservation> sourceScopes = PendingPackageScopeObservation.CaptureSources(pendingPackages);
        Func<ChartFileSnapshot, ChartFile> fixedEncodingSource = CapturePendingFixedEncodingSource(normalizablePending);
        var oldDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ChartPackage package in normalizablePending)
        {
            if (LongPathFileSystem.TryNormalizePhysicalScopePath(package.path, out string path)
                && sourceScopes.TryGetValue(path, out PendingPackageScopeObservation scope) && scope.IsDirectory == true)
            { oldDirectories.Add(path); }
        }
        // 既存directoryと接続する実入力は、その最上位根の探索へまとめます。
        // その他の直接fileは先に従来の昇格を判断し、昇格した探索結果も群へ一度だけ渡します。
        List<string> remainingInputPaths = [.. effectiveInputPaths.Where(path =>
            !HasDirectoryAncestor(path, oldDirectories, includeSelf: true)
            && !HasDirectoryAncestor(path, explicitDirectories, includeSelf: false))];
        var discoveries = new List<ChartPackageDiscoveryResult>();
        int detected = 0;
        void AddDiscovery(ChartPackageDiscoveryResult discovery)
        {
            discoveries.Add(discovery);
            detected += discovery.Packages.Count;
            progressWriter?.TryWrite(new(PackageInstallProgressKind.Discover,
                discovery.SourceDirectory ?? discovery.Packages.LastOrDefault()?.path ?? string.Empty, detected, 0));
        }
        // 多数のフォルダを直接選んだ入力でも並列に読めるよう、先読みはフォルダをまたいで一つにします。発見と進捗の通知は入力順です。
        void DiscoverEach(IEnumerable<string> directories)
        {
            List<DiscoveryDirectory> captured = [.. directories.Select(directory => CaptureDiscoveryDirectory(directory, null, sourceScopes, token, excludedInstallEntries))];
            using var readAhead = new PackageChartReadAhead(captured.SelectMany(directory => directory.ChartPaths), fixedEncodingSource, token);
            foreach (DiscoveryDirectory directory in captured)
            {
                AddDiscovery(DiscoverCapturedDirectory(directory, recursive: false, readAhead, token: token,
                    excludeUnnecessaryInstallFiles: excludeUnnecessaryInstallFiles));
            }
        }
        foreach (IGrouping<string, string> group in remainingInputPaths.GroupBy(Path.GetDirectoryName, StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(group.Key))
            {
                // drive/share rootの明示directoryは、全項目選択の親がなくてもそれ自身を探索します。
                DiscoverEach(group.Where(LongPathFileSystem.DirectoryExists));
                continue;
            }
            if (fullySelectedDirectories.Contains(group.Key))
            {
                AddDiscovery(DiscoverDirectory(group.Key, recursive: false, token: token, sourceScopes: sourceScopes, fixedEncodingSource: fixedEncodingSource,
                    excludedInstallEntries: excludedInstallEntries));
                continue;
            }
            List<string> chartPaths = [.. group.Where(path => LongPathFileSystem.FileExists(path) && ChartFileKindResolver.IsSupportedChartFilePath(path))];
            var direct = new ChartPackageDiscoveryResult();
            List<PackageChartEntry> directCharts = direct.ObservedEntries;
            bool promote = false;
            var listings = new ChartResourceFolderListings(excludeUnnecessaryInstallFiles);
            string[] parentEntries = null;
            using var directReadAhead = new PackageChartReadAhead(chartPaths, fixedEncodingSource, token);
            foreach (string path in chartPaths)
            {
                (PackageChartEntry entry, ChartResourceReference? preview, Exception failure) = directReadAhead.Read(path);
                if (failure != null) { direct.Failures.Add(failure); }
                if (entry == null) { direct.IsComplete = false; continue; }
                directCharts.Add(entry);
                promote = promote || HasExistingPackageChartResources(entry, listings) || HasExistingPreviewResource(entry, preview, listings);
            }
            if (direct.IsComplete && chartPaths.Count > 0)
            {
                try
                {
                    parentEntries = [.. LongPathFileSystem.EnumerateFileSystemEntries(group.Key, "*", System.IO.SearchOption.TopDirectoryOnly)];
                    promote |= parentEntries.Any(path => IsAdjacentPreviewAudio(path) && LongPathFileSystem.FileExists(path));
                }
                catch (Exception exception) { direct.IsComplete = false; direct.Failures.Add(exception); }
            }
            if (promote && direct.IsComplete)
            {
                AddDiscovery(DiscoverDirectory(group.Key, recursive: false, directCharts, parentEntries, token, sourceScopes: sourceScopes, fixedEncodingSource: fixedEncodingSource,
                    excludedInstallEntries: excludedInstallEntries));
            }
            else
            {
                if (direct.IsComplete)
                {
                    direct.Packages.AddRange(directCharts.Select(entry => CreatePackageWithKnownCharts(entry.Chart.Path, deleteParent: false, [entry])));
                }
                if (!direct.IsComplete) { direct.IncompleteScopes.Add(group.Key); }
                AddDiscovery(direct);
                if (direct.IsComplete)
                {
                    DiscoverEach(group.Where(LongPathFileSystem.DirectoryExists));
                }
            }
        }
        // 全選択・同梱の捕捉にはraw入力全体を使いますが、接続資格は旧保留の除外前に捕捉した従来の発見対象だけに限ります。
        // 非譜面file単独のdropから、既保留の親一式へ自動推定・導入資格を広げません。
        var directoryInputs = new HashSet<string>(inputEmitPositions.Where(pair => pair.Value.IsDirectory).Select(pair => pair.Key), StringComparer.OrdinalIgnoreCase);
        foreach (ChartPackageDiscoveryResult discovery in discoveries)
        {
            if (LongPathFileSystem.TryNormalizePhysicalScopePath(discovery.SourceDirectory, out string directory)) { directoryInputs.Add(directory); }
        }
        List<PendingPackageNormalizationGroup> normalizations = DiscoverPendingPackageNormalizations(
            normalizablePending, inputEmitPositions.Keys, directoryInputs, token, discoveries, sourceScopes, fixedEncodingSource,
            excludedInstallEntries: excludedInstallEntries);
        result.ExcludedInstallEntryCount = excludedInstallEntries?.Count ?? 0;
        result.PendingPackageNormalizations.AddRange(normalizations);
        var normalizedSources = new HashSet<ChartPackage>(normalizations.SelectMany(group => group.Sources));
        var normalizationsByRoot = normalizations.ToDictionary(group => group.RootPath, StringComparer.OrdinalIgnoreCase);
        // 同じ群の別入力が子scopeを独立取得していても、その結果だけを群の完全性判定から抜き出しません。
        // 旧群に属する範囲は、最上位根の取得結果が完全な場合だけ、その共通結果から採用します。
        var emitBlocks = new List<(int Position, IEnumerable<ChartPackage> Packages)>();
        foreach (ChartPackageDiscoveryResult discovery in discoveries)
        {
            List<ChartPackage> packages = [.. discovery.Packages.Where(package => !IsNormalizedScope(package.path))];
            if (LongPathFileSystem.TryNormalizePhysicalScopePath(discovery.SourceDirectory, out string directory))
            {
                emitBlocks.Add((GetEmitPosition(directory, true), packages));
            }
            else
            {
                foreach (ChartPackage package in packages)
                {
                    emitBlocks.Add((GetEmitPosition(package.path, false), [package]));
                }
            }
        }
        foreach (PendingPackageNormalizationGroup group in normalizations.Where(group => group.IsComplete))
        {
            emitBlocks.Add((group.IsInputConnected ? GetEmitPosition(group.RootPath, group.IsDirectory) : int.MaxValue, group.Packages));
        }
        // 探索が複数単位を返すblockの内部順は変えず、最早接続slotへ一度だけ配置します。
        List<ChartPackage> discoveredPackages = [.. emitBlocks.OrderBy(block => block.Position).SelectMany(block => block.Packages)];
        result.DiscoveryFailures.AddRange(discoveries.Concat(normalizations.Select(group => group.Discovery))
            .Distinct().SelectMany(discovery => discovery.Failures));
        discoveryStopwatch.Stop();
        result.DiscoveryMs = discoveryStopwatch.ElapsedMilliseconds;

        List<ChartPackage> excludedPending = [.. pendingPackages.Where(package => !normalizedSources.Contains(package))];
        var excludedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var excludedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ChartPackage package in excludedPending)
        {
            if (!LongPathFileSystem.TryNormalizePhysicalScopePath(package.path, out string path)) { continue; }
            excludedPaths.Add(path);
            if (sourceScopes.TryGetValue(path, out PendingPackageScopeObservation scope) && scope.ProtectsDescendants) { excludedDirectories.Add(path); }
        }
        // 親フォルダと配下譜面の両入力が同じパッケージを発見するため、作成時に正規化した物理パスで一回にまとめる。
        // 先行導入後の所有判定へ二重に渡すと、既に消費した入力を保留として登録してしまう。
        discoveredPackages = [.. discoveredPackages
            .Where(pkg => pkg != null)
            .DistinctBy(pkg => pkg.path, StringComparer.OrdinalIgnoreCase)
            .Where(pkg => !libraryDirectories.Any(dir =>
                LongPathFileSystem.IsSameOrDescendantDirectoryPath(pkg.path, dir)))
            .Where(package => !excludedPaths.Contains(package.path) && !HasDirectoryAncestor(package.path, excludedDirectories, includeSelf: false))];
        RemovePackagesContainedInDiscoveredDirectories(discoveredPackages);
        var adoptedPackages = new HashSet<ChartPackage>(discoveredPackages);
        var rejectedGroups = new HashSet<PendingPackageNormalizationGroup>(result.PendingPackageNormalizations
            .Where(group => group.Packages.Any(package => !adoptedPackages.Contains(package))));
        var rejectedPackages = new HashSet<ChartPackage>(rejectedGroups.SelectMany(group => group.Packages));
        discoveredPackages.RemoveAll(rejectedPackages.Contains);
        result.PendingPackageNormalizations.RemoveAll(rejectedGroups.Contains);
        result.DiscoveredPackages.AddRange(discoveredPackages);
        progressWriter?.TryWrite(new(PackageInstallProgressKind.Discover,
            discoveredPackages.LastOrDefault()?.path ?? string.Empty, discoveredPackages.Count, 0));
        if (discoveredPackages.Count == 0 && !normalizations.Any(group => group.IsComplete))
        {
            totalStopwatch.Stop();
            result.TotalMs = totalStopwatch.ElapsedMilliseconds;
            return result;
        }

        List<string> incompleteScopes = [.. discoveries.SelectMany(discovery => discovery.IncompleteScopes),
            .. normalizations.Where(group => !group.IsComplete).Select(group => group.RootPath)];
        foreach (PendingPackageNormalizationGroup normalization in result.PendingPackageNormalizations.Where(group => group.IsComplete))
        {
            if (!normalization.IsInputConnected)
            {
                result.RegistrationOnlyPackages.UnionWith(normalization.Packages);
                continue;
            }
            // 旧親の分割は登録の付け替えです。逆に子から親へまとめるときは、旧範囲外の譜面があれば今回の一件に含めます。
            bool previouslyPendingRoot = oldDirectories.Contains(normalization.RootPath);
            result.PreviouslyPendingPackages.UnionWith(normalization.Packages.Where(package =>
                previouslyPendingRoot || package.ChartEntries.All(entry => sourceScopes.ContainsKey(entry.Chart.Path)
                    || HasDirectoryAncestor(entry.Chart.Path, oldDirectories, includeSelf: false))));
        }
        if (discoveredPackages.Any(PendingPackageScopeObservation.IsDirectoryPackage))
        {
            result.PendingPackagesToRemove.AddRange(pendingPackages.Where(package =>
                LongPathFileSystem.TryNormalizePhysicalScopePath(package.path, out string path)
                && sourceScopes.TryGetValue(path, out PendingPackageScopeObservation observed) && observed.IsMissing
                && !incompleteScopes.Any(scope => IsSameOrWithinPath(path, scope))
                && !normalizedSources.Contains(package)));
        }

        if (intakeOptions is { DisableZeroNoteNestedCharts: true } or { MoveNestedChartsWithMissingAudio: true })
        {
            HashSet<string> pendingAncestors = null;
            foreach (ChartPackage package in discoveredPackages)
            {
                if (package.ChartEntries.Count < 2 || result.RegistrationOnlyPackages.Contains(package)) { continue; }
                // 同じ包装フォルダの別作品は独立です。旧保留と交差する作品と、登録ルートを内包する作品は元配置を保ちます。
                if (IsNormalizedScope(package.path))
                {
                    pendingAncestors ??= GetAncestorsOfPendingSources();
                    if (pendingAncestors.Contains(package.path) || sourceScopes.ContainsKey(package.path)
                        || HasDirectoryAncestor(package.path, oldDirectories, includeSelf: false)) { continue; }
                }
                if (libraryDirectories.Any(root => LongPathFileSystem.IsSameOrDescendantDirectoryPath(root, package.path))) { continue; }
                try
                {
                    List<NestedChartAdjustment> adjustments = PlanNestedChartAdjustments(package,
                        intakeOptions.DisableZeroNoteNestedCharts, intakeOptions.MoveNestedChartsWithMissingAudio, token, excludeUnnecessaryInstallFiles);
                    if (adjustments.Count > 0) { result.NestedChartAdjustments.Add(package, adjustments); }
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
                {
                    result.DiscoveryFailures.Add(failure);
                }
            }
        }
        if (result.NestedChartAdjustments.Count == 0)
        {
            ClassifyInstallPackages(result, discoveredPackages, isInstalledChart, installedChartLookup,
                requireCompleteUsedResourcesForAutoInstall, autoNewInstallMinAudioHealth, progressWriter: progressWriter);
        }
        totalStopwatch.Stop();
        result.TotalMs = totalStopwatch.ElapsedMilliseconds;
        return result;

        HashSet<string> GetAncestorsOfPendingSources()
        {
            HashSet<string> ancestors = new(StringComparer.OrdinalIgnoreCase);
            foreach (string source in sourceScopes.Keys)
            {
                for (string path = Path.GetDirectoryName(source); !string.IsNullOrEmpty(path) && ancestors.Add(path); path = Path.GetDirectoryName(path)) { }
            }
            return ancestors;
        }

        int GetEmitPosition(string path, bool directory)
        {
            if (!LongPathFileSystem.TryNormalizePhysicalScopePath(path, out string canonical)) { return int.MaxValue; }
            int position = directory && firstInputWithin.TryGetValue(canonical, out int descendantPosition) ? descendantPosition : int.MaxValue;
            if (inputEmitPositions.TryGetValue(canonical, out (int Position, bool IsDirectory) exact)) { position = Math.Min(position, exact.Position); }
            for (string parent = Path.GetDirectoryName(canonical); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
            {
                if (inputEmitPositions.TryGetValue(parent, out (int Position, bool IsDirectory) ancestor) && ancestor.IsDirectory)
                { position = Math.Min(position, ancestor.Position); }
            }
            return position;
        }

        bool IsNormalizedScope(string path)
        {
            if (normalizationsByRoot.ContainsKey(path)) { return true; }
            for (string parent = Path.GetDirectoryName(path); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
            {
                if (normalizationsByRoot.TryGetValue(parent, out PendingPackageNormalizationGroup group) && group.ProtectsDescendants) { return true; }
            }
            return false;
        }

        static bool HasDirectoryAncestor(string path, IReadOnlySet<string> directories, bool includeSelf)
        {
            if (includeSelf && directories.Contains(path)) { return true; }
            for (string parent = Path.GetDirectoryName(path); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
            {
                if (directories.Contains(parent)) { return true; }
            }
            return false;
        }
    }

    /// <summary>同じ物理scopeと要素境界付き配下だけを照合します。</summary>
    private static bool IsSameOrWithinPath(string path, string directory)
        => !string.IsNullOrWhiteSpace(path) && !string.IsNullOrWhiteSpace(directory)
            && (string.Equals(path, directory, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    /// <summary>発見済み作品を新規導入候補と要推定の保留候補に分類します。既存保留の整理や入力の再探索は行いません。</summary>
    /// <param name="progressWriter">確認の対象と処理済みパッケージ数の通知先です。</param>
    /// <param name="excludeUnnecessaryInstallFiles">操作設定を持たない収集前の検査では明示します。省略時は準備済みの操作設定を使います。</param>
    internal static void ClassifyInstallPackages(AutoInstallWorkflowResult result, List<ChartPackage> discoveredPackages,
        Func<ChartFile, bool> isInstalledChart, IPrimaryHashLookup installedChartLookup, bool requireCompleteUsedResourcesForAutoInstall,
        int autoNewInstallMinAudioHealth, bool reuseInspectedSource = false, IPackageInstallProgressWriter progressWriter = null,
        bool? excludeUnnecessaryInstallFiles = null)
    {
        var classificationStopwatch = Stopwatch.StartNew();
        var installedCheckStopwatch = Stopwatch.StartNew();
        Dictionary<ChartPackage, bool> pendingByPackage = [];
        IPrimaryHashLookup installedHashes = installedChartLookup ?? EmptyPrimaryHashLookup.Instance;
        if (discoveredPackages.Count > 0)
        {
            progressWriter?.TryWrite(new(PackageInstallProgressKind.Classify, discoveredPackages[0].path, 0, discoveredPackages.Count));
        }
        foreach (ChartPackage pkg in discoveredPackages)
        {
            bool hasInstalledChart = false;
            foreach (PackageChartEntry entry in pkg.ChartEntries)
            {
                if (reuseInspectedSource) { entry.ClearWarningsByCategory(ChartWarningCategory.InstalledState); }
                ChartFile chart = entry?.Chart;
                string lookupKey = ChartLookupKey.GetPrimaryHash(chart);
                if ((!string.IsNullOrWhiteSpace(lookupKey) && installedHashes.ContainsPrimaryHash(lookupKey))
                    || (isInstalledChart != null && isInstalledChart(chart)))
                {
                    ApplyAlreadyInstalledWarning([entry]);
                    hasInstalledChart = true;
                }
            }
            pendingByPackage[pkg] = hasInstalledChart;
        }
        installedCheckStopwatch.Stop();
        result.InstalledCheckMs = installedCheckStopwatch.ElapsedMilliseconds;

        var warningClassificationStopwatch = Stopwatch.StartNew();
        DirectoryResourceLookupCache retainedDestinationCache = null;
        ChartResourceFolderListings listings = null;
        string listedSingleFileDirectory = null;
        int processed = 0;
        foreach (ChartPackage pkg in discoveredPackages)
        {
            bool isSingleFilePackage = !PendingPackageScopeObservation.IsDirectoryPackage(pkg);
            bool excludeResources = (excludeUnnecessaryInstallFiles ?? result.OptionsSnapshot?.ExcludeUnnecessaryInstallFiles) == true
                && !result.RegistrationOnlyPackages.Contains(pkg);
            // 入れ子の判定と健康度の評価は同じ一覧を使います。平坦なフォルダから分かれた単体は同じ親が続くため、その間だけ一覧を共有します。それ以外は持ち越さず、保持量を抑えます。
            string singleFileDirectory = isSingleFilePackage ? Path.GetDirectoryName(pkg.path) : null;
            if (listings == null || excludeResources != listings.ExcludesUnnecessaryInstallFiles
                || singleFileDirectory == null || !string.Equals(singleFileDirectory, listedSingleFileDirectory, StringComparison.Ordinal))
            {
                listings = new ChartResourceFolderListings(excludeResources);
            }
            listedSingleFileDirectory = singleFileDirectory;
            if (!reuseInspectedSource) { CaptureResourceBearingNestedCharts(pkg, listings); }
            foreach (PackageChartEntry entry in pkg.ChartEntries)
            {
                if (isSingleFilePackage && !HasAlreadyInstalledWarning(entry))
                {
                    bool isBmson = entry.Chart?.Kind == ChartFileKind.Bmson;
                    entry.ClearWarningsByCategory(ChartWarningCategory.PackageLayout);
                    entry.SetWarning(isBmson ? ChartWarningKind.SingleBmsonFile : ChartWarningKind.SingleBmsFile);
                    pendingByPackage[pkg] = true;
                }
            }
            foreach (PackageChartEntry entry in pkg.ChartEntries)
            {
                ResourceHealthMaintenanceSnapshot health;
                if (reuseInspectedSource) { health = entry.GetOriginalResourceHealth(); }
                else
                {
                    ApplyPendingResourceHealthProjection(entry, out health, listings: listings);
                    entry.InitializeOriginalResourceHealth(entry.Chart.ResourceHealthMaintenanceSnapshot);
                }
                if (entry.ResourceSnapshot.HasUnsupportedParentTraversalReference || !MeetsAutoNewInstallAudioThreshold(health, autoNewInstallMinAudioHealth) || (requireCompleteUsedResourcesForAutoInstall && !HasCompleteNonAudioUsedResources(health)))
                {
                    pendingByPackage[pkg] = true;
                }
            }
            if (pkg.ChartEntries.Any(entry => !string.IsNullOrWhiteSpace(entry.Chart.InstallDestination)
                || entry.Chart.InstallDestinationSuggestions.Count > 0))
            {
                // 同一単位で保った指定先の現在評価は、旧配置投影のコピーではなく通常の配置評価で作ります。
                RefreshPendingResourceHealth(pkg.ChartEntries, pkg, retainedDestinationCache ??= new DirectoryResourceLookupCache(),
                    excludeUnnecessaryInstallFiles: excludeResources);
            }
            progressWriter?.TryWrite(new(PackageInstallProgressKind.Classify, pkg.path, ++processed, discoveredPackages.Count));
        }
        warningClassificationStopwatch.Stop();
        result.WarningClassificationMs = warningClassificationStopwatch.ElapsedMilliseconds;
        foreach (ChartPackage discoveredPackage in discoveredPackages)
        {
            bool isPending = pendingByPackage.TryGetValue(discoveredPackage, out bool pendingValue) && pendingValue;
            if (ApplyNestedChartFileWarnings(discoveredPackage))
            {
                isPending = true;
            }

            if (isPending || result.RegistrationOnlyPackages.Contains(discoveredPackage))
            {
                result.PendingPackagesToAdd.Add(discoveredPackage);
            }
            else
            {
                result.AutoInstallCandidates.Add(discoveredPackage);
            }
        }
        classificationStopwatch.Stop();
        result.ClassificationMs = classificationStopwatch.ElapsedMilliseconds;
    }

    /// <summary>既存保留・登録ルートの除外後、実際に全譜面を捕捉した親がある子だけを同じ要求から除きます。取得済み非空出力だけを受け、属性を再取得せず入力順と親の通常分類を維持します。</summary>
    private static void RemovePackagesContainedInDiscoveredDirectories(List<ChartPackage> packages)
    {
        if (packages.Count < 2) { return; }
        var directoryPackages = packages
            .Where(PendingPackageScopeObservation.IsDirectoryPackage)
            .ToDictionary(package => package.path, StringComparer.OrdinalIgnoreCase);
        Dictionary<ChartPackage, HashSet<string>> chartPathsByAncestor = [];
        packages.RemoveAll(IsContained);

        bool IsContained(ChartPackage package)
        {
            List<PackageChartEntry> entries = null;
            // 全packageの組合せを比較せず、実際に重なる祖先だけの譜面集合を操作内で共有する。
            for (string ancestor = Path.GetDirectoryName(package.path); !string.IsNullOrEmpty(ancestor); ancestor = Path.GetDirectoryName(ancestor))
            {
                if (!directoryPackages.TryGetValue(ancestor, out ChartPackage parent)) { continue; }
                entries ??= package.ChartEntries;
                if (entries.Count == 0) { return false; }
                if (!chartPathsByAncestor.TryGetValue(parent, out HashSet<string> chartPaths))
                {
                    chartPaths = new HashSet<string>(parent.ChartEntries.Select(entry => entry?.Chart?.Path)
                        .Where(path => !string.IsNullOrWhiteSpace(path)), StringComparer.OrdinalIgnoreCase);
                    chartPathsByAncestor.Add(parent, chartPaths);
                }
                if (entries.All(entry => !string.IsNullOrWhiteSpace(entry?.Chart?.Path) && chartPaths.Contains(entry.Chart.Path)))
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// 同梱分だけで確認した使用音源の存在件数と要求件数を、丸めずに自動新規インストールの最低充足率と比較します。
    /// 要求件数を確認できない場合と範囲外の設定値は充足として扱わず、要求0件は充足とします。
    /// </summary>
    internal static bool MeetsAutoNewInstallAudioThreshold(ResourceHealthMaintenanceSnapshot health, int threshold)
    {
        if (health?.WavFilesDefined is not int defined || health.WavFilesExisting is not int existing) { return false; }
        return new InstallAudioEvaluation(existing == defined ? InstallAudioCompleteness.Complete : InstallAudioCompleteness.Missing, existing, defined)
            .MeetsThreshold(threshold);
    }

    /// <summary>音源以外の使用リソース（BGA画像・動画・STAGEFILE・BANNER・BACKBMP）がすべて揃うかを判断します。音源は含めません。</summary>
    private static bool HasCompleteNonAudioUsedResources(ResourceHealthMaintenanceSnapshot health)
    {
        return health != null && health.BgaFilesDefined.HasValue && health.BgaFilesExisting == health.BgaFilesDefined
            && health.MovieFilesDefined.HasValue && health.MovieFilesExisting == health.MovieFilesDefined
            && health.GetStagefileHealth() == true && health.GetBannerHealth() == true && health.GetBackbmpHealth() == true;
    }

    private static bool HasAlreadyInstalledWarning(PackageChartEntry entry)
    {
        return (entry?.Chart?.Warnings ?? []).Any(warning => warning?.Kind == ChartWarningKind.AlreadyInstalled);
    }

    /// <summary>
    /// auto-install 候補を一つの operation-scoped mutation session へ逐次追加します。
    /// 後続候補の重複判定には、この session で実際に physical success した chart のみを使用します。
    /// 自動収集は今回の配置で既所持混在となった作品も推定し、全譜面が所持済みとなった推定候補の保留登録を省きます。
    /// </summary>
    /// <param name="workflow">副作用なしに構築済みの auto-install workflow。</param>
    /// <param name="keepInstallablePackagesPending">install 可能 package を pending に残すか。</param>
    /// <param name="canAutoInstallImmediately">現在の library root へ即時導入できるか。</param>
    /// <param name="installPackages">一件分の physical install を session へ append する callback。</param>
    /// <param name="mutationSession">外側 ingress が所有する唯一の install mutation session。</param>
    /// <param name="token">cancellation token。</param>
    /// <param name="progressWriter">新規配置の対象・宛先・処理済み数の通知先です。</param>
    /// <returns>session commit 前の auto-install aggregate。</returns>
    internal AutoInstallApplyResult ApplyAutoInstallWorkflowForMutationSession(
        AutoInstallWorkflowResult workflow,
        bool keepInstallablePackagesPending,
        bool canAutoInstallImmediately,
        Func<IEnumerable<ChartPackage>, AutoInstallCandidateApplyResult> installPackages,
        LibraryMutationOwner.LibraryMutationSession mutationSession,
        CancellationToken token = default,
        IPackageInstallProgressWriter progressWriter = null)
    {
        ArgumentNullException.ThrowIfNull(mutationSession);
        var result = new AutoInstallApplyResult();
        if (workflow == null)
        {
            return result;
        }

        var totalStopwatch = Stopwatch.StartNew();
        var installStopwatch = Stopwatch.StartNew();
        if (workflow.PendingPackagesToRemove.Count > 0)
        {
            result.PendingPackagesToRemove.AddRange(workflow.PendingPackagesToRemove.Where(package => package != null));
            result.InstallRowsToDelete.AddRange(
                workflow.PendingPackagesToRemove
                    .Where(package => package != null && !string.IsNullOrWhiteSpace(package.path))
                    .Select(package => package.path)
                    .Distinct(StringComparer.Ordinal));
        }

        List<ChartPackage> pendingPackagesToAdd = [.. workflow.PendingPackagesToAdd.Where(package => package != null)];
        List<ChartPackage> candidates = [.. workflow.AutoInstallCandidates.Where(package => package != null)];
        List<ChartPackage> estimateTargets = [.. pendingPackagesToAdd.Where(package => !workflow.RegistrationOnlyPackages.Contains(package))];
        var successfulHashes = new PrimaryHashGuardLookup(EmptyPrimaryHashLookup.Instance);
        if (candidates.Count > 0)
        {
            if (!keepInstallablePackagesPending && canAutoInstallImmediately)
            {
                for (int candidateIndex = 0; candidateIndex < candidates.Count; candidateIndex++)
                {
                    if (token.IsCancellationRequested)
                    {
                        pendingPackagesToAdd.AddRange(candidates.Skip(candidateIndex));
                        break;
                    }

                    ChartPackage package = candidates[candidateIndex];
                    workflow.PreparedDestinations.TryGetValue(package, out string destination);
                    progressWriter?.TryWrite(new(PackageInstallProgressKind.InstallNew,
                        package.path, candidateIndex, candidates.Count, destination ?? string.Empty));
                    try
                    {
                        List<string> packageHashes = [.. (package.ChartEntries ?? [])
                            .Select(entry => ChartLookupKey.GetPrimaryHash(entry?.Chart))
                            .Where(hash => !string.IsNullOrWhiteSpace(hash))
                            .Distinct(StringComparer.OrdinalIgnoreCase)];
                        HashSet<string> duplicateHashes = [.. packageHashes
                            .Where(successfulHashes.ContainsPrimaryHash)];
                        if (duplicateHashes.Count > 0)
                        {
                            if (workflow.CollectionStage != CollectionInstallStage.None)
                            {
                                if (duplicateHashes.Count == packageHashes.Count) { continue; }
                                // 固有譜面の残る作品は、新規配置後に通常の既所持混在として推定します。
                                if (!workflow.BusyPackages.Contains(package)) { estimateTargets.Add(package); }
                            }
                            ApplyAlreadyInstalledWarning(GetEntriesMatchedByPrimaryHashes(
                                package.ChartEntries,
                                successfulHashes,
                                duplicateHashes));
                            pendingPackagesToAdd.Add(package);
                            continue;
                        }

                        AutoInstallCandidateApplyResult candidateApplyResult = installPackages?.Invoke([package])
                            ?? new AutoInstallCandidateApplyResult([package]);
                        List<ChartPackage> failedPackages = [.. candidateApplyResult.FailedPackages
                            .Where(failedPackage => failedPackage != null)];
                        bool stopped = candidateApplyResult.StoppedByPhysicalFailure;
                        bool failed = failedPackages.Count > 0 || stopped;
                        if (failed)
                        {
                            if (failedPackages.Count > 0)
                            {
                                result.AutoInstallFailures.AddRange(failedPackages);
                            }
                            else
                            {
                                result.AutoInstallFailures.Add(package);
                            }
                            pendingPackagesToAdd.Add(package);
                        }
                        else
                        {
                            result.AutoInstalledPackages.Add(package);
                            foreach (string hash in candidateApplyResult.SuccessfulPrimaryHashes)
                            {
                                successfulHashes.AddPrimaryHash(hash);
                            }
                        }

                        if (stopped)
                        {
                            List<ChartPackage> unprocessedPackages = [.. candidates.Skip(candidateIndex + 1)];
                            pendingPackagesToAdd.AddRange(unprocessedPackages);
                            FileDbMutationReceipt physicalFailureReceipt = candidateApplyResult.PhysicalFailureReceipt;
                            mutationSession.RecordStoppedSuffix(
                                physicalFailureReceipt?.SourcePaths.FirstOrDefault() ?? package.path,
                                physicalFailureReceipt?.DestinationPaths.FirstOrDefault(),
                                physicalFailureReceipt?.Failure ?? new IOException("Auto-install physical mutation failed."),
                                unprocessedPackages.Select(unprocessedPackage =>
                                    new LibraryMutationSessionTarget(unprocessedPackage.path, destinationPath: null)));
                            break;
                        }
                    }
                    catch (Exception exception)
                    {
                        List<ChartPackage> unprocessedPackages = [.. candidates.Skip(candidateIndex + 1)];
                        result.AutoInstallFailures.Add(package);
                        pendingPackagesToAdd.Add(package);
                        pendingPackagesToAdd.AddRange(unprocessedPackages);
                        RecordUnexpectedInstallSessionFailure(
                            mutationSession,
                            package.path,
                            destinationPath: null,
                            exception,
                            unprocessedPackages.Select(unprocessedPackage =>
                                new LibraryMutationSessionTarget(unprocessedPackage.path, destinationPath: null)));
                        break;
                    }
                    finally
                    {
                        progressWriter?.TryWrite(new(PackageInstallProgressKind.InstallNew,
                            package.path, candidateIndex + 1, candidates.Count, destination ?? string.Empty));
                    }
                }
            }
            else
            {
                pendingPackagesToAdd.AddRange(candidates);
            }
        }
        installStopwatch.Stop();
        result.InstallMs = installStopwatch.ElapsedMilliseconds;

        foreach (PendingPackageNormalizationGroup normalization in workflow.PendingPackageNormalizations.Where(group => group.IsComplete))
        {
            bool physicallyInstalled = normalization.Packages.Any(package => result.AutoInstalledPackages.Contains(package)
                && !workflow.BusyPackages.Contains(package));
            bool busy = normalization.Packages.Any(workflow.BusyPackages.Contains);
            // 読取完了だけでは取消後の登録を確定しません。同じ群に物理成功があれば、消費済み旧親を戻さず残る新単位も同じsessionで保持します。
            if (physicallyInstalled || (!busy && !token.IsCancellationRequested))
            {
                result.PendingPackagesToRemove.AddRange(normalization.Sources);
                result.InstallRowsToDelete.AddRange(normalization.SourceScopes.Values.Select(scope => scope.Path).Distinct(StringComparer.OrdinalIgnoreCase));
            }
            else
            {
                pendingPackagesToAdd.RemoveAll(normalization.Packages.Contains);
            }
        }
        var applyStopwatch = Stopwatch.StartNew();
        if (workflow.CollectionStage != CollectionInstallStage.None)
        {
            PrepareCollectionPendingAfterPlacement(workflow, result, pendingPackagesToAdd, estimateTargets, successfulHashes, token);
        }
        else
        {
            result.EstimateTargets.AddRange(workflow.CollectionRegisteredPendingPackages);
        }
        result.PendingPackagesToAdd.AddRange(pendingPackagesToAdd);
        result.InstallRowsToUpsert.AddRange(pendingPackagesToAdd.Where(package => !string.IsNullOrWhiteSpace(package.path)));
        var added = pendingPackagesToAdd.ToHashSet();
        result.EstimateTargets.AddRange(estimateTargets.Where(added.Contains));
        applyStopwatch.Stop();
        result.ApplyMs = applyStopwatch.ElapsedMilliseconds;
        totalStopwatch.Stop();
        result.TotalMs = totalStopwatch.ElapsedMilliseconds;
        return result;
    }

    private static void PrepareCollectionPendingAfterPlacement(AutoInstallWorkflowResult workflow, AutoInstallApplyResult result,
        List<ChartPackage> packagesToAdd, List<ChartPackage> estimateTargets, IPrimaryHashLookup successfulHashes, CancellationToken token)
    {
        IEnumerable<string> UnownedHashes(ChartPackage package) => package.ChartEntries.Select(entry => entry.Chart.Md5)
            .Where(hash => !string.IsNullOrEmpty(hash) && !workflow.InstalledChartLookup.ContainsPrimaryHash(hash) && !successfulHashes.ContainsPrimaryHash(hash));
        if (workflow.CollectionStage == CollectionInstallStage.Selection)
        {
            // 初期分類と今回の配置で混在になった推定候補だけを再確認し、実配置の失敗・未処理による保留は維持する。
            var coveredPackages = estimateTargets.Where(package => !UnownedHashes(package).Any()).ToHashSet();
            packagesToAdd.RemoveAll(coveredPackages.Contains);
            result.EstimateTargets.AddRange(workflow.CollectionRegisteredPendingPackages.Where(package => UnownedHashes(package).Any()));
            return;
        }
        var hashesByPackage = new Dictionary<ChartPackage, HashSet<string>>();
        foreach (ChartPackage package in packagesToAdd.Concat(workflow.CollectionRegisteredPendingPackages))
        {
            hashesByPackage.Add(package, UnownedHashes(package).ToHashSet(StringComparer.OrdinalIgnoreCase));
        }
        packagesToAdd.RemoveAll(package => hashesByPackage[package].Count == 0);
        ChartPackage[] registered = [.. workflow.CollectionRegisteredPendingPackages.Where(package => hashesByPackage[package].Count > 0)];

        var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool hasAlternatives = false;
        foreach (ChartPackage package in registered) { covered.UnionWith(hashesByPackage[package]); }
        foreach (ChartPackage package in packagesToAdd)
        {
            hasAlternatives |= hashesByPackage[package].Overlaps(covered);
            covered.UnionWith(hashesByPackage[package]);
        }
        IEnumerable<ChartPackage> estimableRegistered = registered.Where(package => !workflow.RegistrationOnlyPackages.Contains(package));
        if (hasAlternatives && !token.IsCancellationRequested && result.AutoInstallFailures.Count == 0)
        {
            // 通常推定が参照する所持と資源は確定後に揃います。競合候補を登録する前に比較します。
            var estimable = estimateTargets.ToHashSet();
            workflow.CollectionPendingAfterPlacement = new([.. packagesToAdd], registered,
                [.. estimableRegistered, .. packagesToAdd.Where(estimable.Contains)]);
            packagesToAdd.Clear();
            return;
        }

        covered.Clear();
        foreach (ChartPackage package in registered) { covered.UnionWith(hashesByPackage[package]); }
        packagesToAdd.RemoveAll(package => !AddDistinctHashes(hashesByPackage[package], covered));
        result.EstimateTargets.AddRange(estimableRegistered);
    }

    /// <summary>登録候補の未所持譜面を一意に数え、少なくとも一件増えた場合に採用します。</summary>
    internal static bool AddDistinctHashes(IEnumerable<string> hashes, HashSet<string> covered)
    {
        int before = covered.Count;
        covered.UnionWith(hashes);
        return covered.Count > before;
    }

    public PendingPackageMutationDelta BuildPendingPackageMutationDelta(IEnumerable<ChartPackage> pendingPackages, IEnumerable<ChartPackage> packagesToRemove = null, IEnumerable<string> chartPathsToRemove = null, bool clearAll = false)
    {
        List<ChartPackage> currentPending = [.. (pendingPackages ?? []).Where(pkg => pkg != null)];
        var delta = new PendingPackageMutationDelta();
        if (clearAll)
        {
            delta.HasChanges = currentPending.Count > 0;
            delta.InstallPathsToDelete = [.. currentPending.Where(pkg => !string.IsNullOrWhiteSpace(pkg.path)).Select(pkg => pkg.path).Distinct(StringComparer.Ordinal)];
            return delta;
        }
        var removedPackages = new HashSet<ChartPackage>((packagesToRemove ?? []).Where(pkg => pkg != null));
        var removedPackagePaths = new HashSet<string>((packagesToRemove ?? []).Where(pkg => pkg != null && !string.IsNullOrWhiteSpace(pkg.path)).Select(pkg => pkg.path), StringComparer.OrdinalIgnoreCase);
        var removedPaths = new HashSet<string>((chartPathsToRemove ?? []).Where(path => !string.IsNullOrWhiteSpace(path)), StringComparer.OrdinalIgnoreCase);
        bool removeFiles = removedPaths.Count > 0;
        var installPathsToDelete = new HashSet<string>(StringComparer.Ordinal);
        foreach (ChartPackage package in currentPending)
        {
            if (removedPackages.Contains(package) || (!string.IsNullOrWhiteSpace(package.path) && removedPackagePaths.Contains(package.path)))
            {
                delta.HasChanges = true;
                if (!string.IsNullOrWhiteSpace(package.path))
                {
                    installPathsToDelete.Add(package.path);
                }
                continue;
            }
            if (!removeFiles)
            {
                delta.RemainingPackages.Add(package);
                continue;
            }
            List<PackageChartEntry> packageEntries = package.ChartEntries;
            if (packageEntries.Count == 0)
            {
                delta.RemainingPackages.Add(package);
                continue;
            }
            List<PackageChartEntry> remainingEntries = [.. packageEntries.Where(entry => !IsMatchedRemovedEntry(entry, removedPaths))];
            if (remainingEntries.Count == packageEntries.Count)
            {
                delta.RemainingPackages.Add(package);
                continue;
            }
            delta.HasChanges = true;
            if (remainingEntries.Count == 0)
            {
                if (!string.IsNullOrWhiteSpace(package.path))
                {
                    installPathsToDelete.Add(package.path);
                }
                continue;
            }
            delta.EntryMutations.Add(new PendingPackageEntryMutation(package, remainingEntries));
            delta.RemainingPackages.Add(package);
        }
        delta.InstallPathsToDelete = [.. installPathsToDelete];
        return delta;
    }

    /// <summary>
    /// 推定導入で実行可能な候補を、副作用なしで構築します。
    /// 現在の保留照合は要求対象だけの索引で一回行います。入力順重複排除、全 DST 空候補の除外は短い
    /// model guard の保持中に行い、package 分類と component 列挙は
    /// package ごとの実行段階まで遅延します。
    /// </summary>
    /// <param name="requestedPackages">ユーザーが指定した pending package の順序付き一覧です。</param>
    /// <param name="currentPendingPackages">一回列挙して要求照合と元入力範囲の捕捉に共用する全保留です。選択外・後続も追加残存整理から保護します。</param>
    /// <param name="installedChartLookup">開始時に所持している譜面 hash の lookup です。</param>
    /// <param name="excludeUnnecessaryInstallFiles">現在の操作で除外する譜面を配置候補に含めません。</param>
    public PendingInstallBatchPlan BuildEstimatedInstallBatchPlan(
        IEnumerable<ChartPackage> requestedPackages,
        IEnumerable<ChartPackage> currentPendingPackages,
        IPrimaryHashLookup installedChartLookup, bool excludeUnnecessaryInstallFiles = false)
    {
        var planStopwatch = Stopwatch.StartNew();
        var plan = new PendingInstallBatchPlan { ExcludeUnnecessaryInstallFiles = excludeUnnecessaryInstallFiles };
        var filterStopwatch = Stopwatch.StartNew();
        List<ChartPackage> requested = DeduplicatePackagesByPathOrReference(requestedPackages);
        var pendingByRequest = new Dictionary<ChartPackage, ChartPackage>(ReferenceEqualityComparer.Instance);
        var requestedByPath = new Dictionary<string, ChartPackage>(StringComparer.OrdinalIgnoreCase);
        foreach (ChartPackage package in requested)
        {
            pendingByRequest.Add(package, null);
            if (!string.IsNullOrWhiteSpace(package.path)) { requestedByPath.Add(package.path, package); }
        }
        List<PendingInstallInputReference> inputReferences = [];
        foreach (ChartPackage package in currentPendingPackages ?? [])
        {
            if (package == null) { continue; }
            if (!string.IsNullOrWhiteSpace(package.path))
            {
                inputReferences.Add(new PendingInstallInputReference(
                    package, package.path, LongPathFileSystem.DirectoryExists(package.path)));
            }
            // 参照かパスで最初に一致した保留を保持します。後続の参照一致で先行パス一致を置換しません。
            if (pendingByRequest.TryGetValue(package, out ChartPackage referenceMatch) && referenceMatch == null)
            { pendingByRequest[package] = package; }
            if (!string.IsNullOrWhiteSpace(package.path)
                && requestedByPath.TryGetValue(package.path, out ChartPackage pathRequest)
                && pendingByRequest[pathRequest] == null)
            { pendingByRequest[pathRequest] = package; }
        }
        plan.InputReferences = inputReferences.ToArray();
        var selectedReferences = new HashSet<ChartPackage>();
        var selectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ChartPackage requestedPackage in requested)
        {
            ChartPackage pendingPackage = pendingByRequest[requestedPackage];
            if (pendingPackage == null
                || (!string.IsNullOrWhiteSpace(pendingPackage.path)
                    ? !selectedPaths.Add(pendingPackage.path)
                    : !selectedReferences.Add(pendingPackage)))
            {
                continue;
            }

            List<PackageChartEntry> validEntries = [.. EnumeratePendingInstallEntries(pendingPackage, excludeUnnecessaryInstallFiles)];
            if (validEntries.Count == 0
                || validEntries.All(entry => string.IsNullOrWhiteSpace(entry.Chart.InstallDestination)))
            {
                if (pendingPackage.DeferredEstimateReason != PendingEstimateDeferredReason.None)
                {
                    plan.DeferredManualHoldCount++;
                }
                continue;
            }
            plan.SelectedPendingPackages.Add(pendingPackage);
        }
        filterStopwatch.Stop();
        plan.FilterMs = filterStopwatch.ElapsedMilliseconds;
        plan.SelectedPendingCount = plan.SelectedPendingPackages.Count;
        plan.IndependentOwnershipLookup = new SessionSuccessOwnershipOverlay(
            installedChartLookup as IInstalledChartLookupIndex);
        plan.MoveGuardLookup = new PrimaryHashGuardLookup(
            installedChartLookup ?? EmptyPrimaryHashLookup.Instance);
        planStopwatch.Stop();
        plan.PlanBuildMs = planStopwatch.ElapsedMilliseconds;
        return plan;
    }

    /// <summary>実行時と同じ分類で、変更不要な候補を除いた物理scopeを副作用なしで準備します。先行成功による所持変化は実行時に再分類します。</summary>
    internal IReadOnlyDictionary<ChartPackage, IReadOnlyList<string>> PrepareEstimatedInstallPhysicalScopes(
        PendingInstallBatchPlan plan, bool deleteSource, Func<ChartPackage, string, ISet<string>, int> countComponents)
    {
        Dictionary<ChartPackage, IReadOnlyList<string>> scopes = [];
        foreach (ChartPackage package in plan.SelectedPendingPackages)
        {
            PendingInstallBatchItem item = PrepareEstimatedInstallBatchItem(
                package, plan.IndependentOwnershipLookup, plan.ExcludeUnnecessaryInstallFiles, applyWarnings: false);
            if (item == null || (item.IsResourceOnlyInstall && !deleteSource
                && countComponents(item.InstallWorkPackage, item.DestinationDirectory, item.ExcludedComponentPaths) == 0)) { continue; }
            scopes.Add(package, package.delete_parent
                ? [package.path, item.DestinationDirectory, Path.GetDirectoryName(package.path)]
                : [package.path, item.DestinationDirectory]);
        }
        return scopes;
    }

    /// <summary>
    /// 推定導入候補を一つの operation-scoped mutation session へ集約します。
    /// physical success だけを pending lifecycle 成功として収集し、DST clear と collection publication は caller が
    /// session commit 成功後に一度だけ適用します。
    /// </summary>
    /// <param name="plan">副作用なしに確定した候補 plan。</param>
    /// <param name="deletePendingPackageSourceAfterInstall">source cleanup を durable apply 後に許可するか。</param>
    /// <param name="installPackage">一件分の physical install を session へ append する callback。</param>
    /// <param name="prepareCleanupOnly">cleanup-only source を prepare する callback。</param>
    /// <param name="mutationSession">外側 ingress が所有する唯一の mutation session。</param>
    /// <param name="logInfo">診断ログ callback。</param>
    /// <param name="countComponentMoveTargets">resource-only component の物理移動対象数を返す callback。</param>
    /// <param name="progressWriter">推定先配置の対象・宛先・処理済み数の通知先です。</param>
    /// <returns>session commit 前の physical success / failure aggregate。</returns>
    internal PendingInstallBatchResult ExecuteEstimatedInstallBatchPlanForMutationSession(
        PendingInstallBatchPlan plan,
        bool deletePendingPackageSourceAfterInstall,
        Func<PendingInstallBatchItem, PackageInstallExecutionResult> installPackage,
        Func<ChartPackage, PackageInstallSessionMoveResult> prepareCleanupOnly,
        LibraryMutationOwner.LibraryMutationSession mutationSession,
        Action<string> logInfo = null,
        Func<ChartPackage, string, ISet<string>, int> countComponentMoveTargets = null,
        CancellationToken token = default,
        IPackageInstallProgressWriter progressWriter = null)
    {
        ArgumentNullException.ThrowIfNull(mutationSession);
        var result = new PendingInstallBatchResult();
        if (plan == null)
        {
            return result;
        }
        plan.IndependentOwnershipLookup = plan.IndependentOwnershipLookup
            is SessionSuccessOwnershipOverlay sessionSuccessOwnershipOverlay
                ? sessionSuccessOwnershipOverlay
                : new SessionSuccessOwnershipOverlay(plan.IndependentOwnershipLookup, plan.MoveGuardLookup);

        for (int packageIndex = 0; packageIndex < plan.SelectedPendingPackages.Count; packageIndex++)
        {
            if (token.IsCancellationRequested)
            {
                result.Cancelled = true;
                result.UnprocessedPackages.AddRange(plan.SelectedPendingPackages.Skip(packageIndex).Where(package => package != null));
                break;
            }
            ChartPackage originalPackage = plan.SelectedPendingPackages[packageIndex];
            if (originalPackage == null)
            {
                continue;
            }
            if (IsInstallBlockedByResourceBearingNestedCharts(originalPackage))
            {
                result.FailedPackages.Add(originalPackage);
                logInfo?.Invoke("estimated_install blocked_resource_bearing_nested path=" + originalPackage.path);
                progressWriter?.TryWrite(new(PackageInstallProgressKind.InstallEstimated,
                    originalPackage.path, packageIndex + 1, plan.SelectedPendingPackages.Count));
                continue;
            }
            string destination = string.Empty;
            try
            {
                var itemStopwatch = Stopwatch.StartNew();
                PendingInstallBatchItem item = PrepareEstimatedInstallBatchItem(
                    originalPackage,
                    plan.IndependentOwnershipLookup, plan.ExcludeUnnecessaryInstallFiles);
                if (item == null)
                {
                    itemStopwatch.Stop();
                    continue;
                }
                destination = item.DestinationDirectory;
                progressWriter?.TryWrite(new(PackageInstallProgressKind.InstallEstimated,
                    originalPackage.path, packageIndex, plan.SelectedPendingPackages.Count, destination));

                if (item.IsResourceOnlyInstall
                    && (countComponentMoveTargets?.Invoke(
                            item.InstallWorkPackage,
                            item.DestinationDirectory,
                            item.ExcludedComponentPaths)
                        ?? 0) == 0)
                {
                    if (!deletePendingPackageSourceAfterInstall)
                    {
                        itemStopwatch.Stop();
                        continue;
                    }

                    plan.CleanupOnlyCandidates.Add(originalPackage);
                    CleanupSourceKind sourceKind = ClassifyCleanupSource(originalPackage);
                    PackageInstallSessionMoveResult cleanupResult = prepareCleanupOnly?.Invoke(originalPackage);
                    if (cleanupResult?.Succeeded == true)
                    {
                        mutationSession.AppendInstalledPackageChange(
                            cleanupResult.ExecutionResult,
                            cleanupResult.PhysicalMutation);
                        result.CleanupOnlySucceeded++;
                        if (sourceKind == CleanupSourceKind.MissingSource)
                        {
                            result.CleanupOnlyMissingSource++;
                        }
                        if (!string.IsNullOrWhiteSpace(originalPackage.path))
                        {
                            result.InstallRowsToDelete.Add(originalPackage.path);
                        }
                        result.PendingPackagesToRemove.Add(originalPackage);
                        result.PackagesToClearInstallDestinations.Add(originalPackage);
                        logInfo?.Invoke("estimated_install_cleanup_only_success package=" + originalPackage.path + " kind=" + sourceKind.ToString().ToLowerInvariant());
                    }
                    else
                    {
                        result.CleanupOnlyFailed++;
                        FileDbMutationReceipt failureReceipt = cleanupResult?.FailureReceipt;
                        mutationSession.AppendPackagePhysicalFailure(failureReceipt);
                        logInfo?.Invoke("estimated_install_cleanup_only_failed package=" + originalPackage.path);
                        if (failureReceipt == null || failureReceipt.DestinationTypeConflicts.Count == 0)
                        {
                            mutationSession.RecordStoppedSuffix(
                                failureReceipt?.SourcePaths.FirstOrDefault() ?? originalPackage.path,
                                failureReceipt?.DestinationPaths.FirstOrDefault(),
                                failureReceipt?.Failure ?? new IOException("Package cleanup physical mutation failed."),
                                plan.SelectedPendingPackages
                                    .Skip(packageIndex + 1)
                                    .Where(package => package != null)
                                    .Select(package => new LibraryMutationSessionTarget(package.path, null)));
                            itemStopwatch.Stop();
                            break;
                        }
                    }
                    itemStopwatch.Stop();
                    continue;
                }

                // 入力元の後片付けで入力の配置が失われる前に、資源のみ導入の表示範囲を捕捉します。
                ResourceOnlyInstallDisplayFact displayFact = item.IsResourceOnlyInstall
                    ? ResourceOnlyInstallDisplayFact.Capture(item.InstallWorkPackage, item.DestinationDirectory)
                    : null;
                PackageInstallExecutionResult installResult = installPackage?.Invoke(item);
                bool packageSucceeded = installResult != null
                    && installResult.FailedPackages.Count == 0;
                if (!packageSucceeded)
                {
                    result.FailedPackages.Add(originalPackage);
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(originalPackage.path))
                    {
                        result.InstallRowsToDelete.Add(originalPackage.path);
                    }
                    if (displayFact != null)
                    {
                        result.ResourceOnlyInstalls.Add(displayFact);
                    }
                    result.PendingPackagesToRemove.Add(originalPackage);
                    result.PackagesToClearInstallDestinations.Add(originalPackage);
                }
                itemStopwatch.Stop();
                logInfo?.Invoke(
                    "install_pending_packages_to_estimated_destinations item dst="
                    + item.DestinationDirectory
                    + " packages=1 failedPackages="
                    + (packageSucceeded ? 0 : 1)
                    + " installMs="
                    + installResult?.MoveMs
                    + " totalItemMs="
                    + itemStopwatch.ElapsedMilliseconds);
                if (installResult?.StoppedByPhysicalFailure == true)
                {
                    FileDbMutationReceipt failureReceipt = installResult.PhysicalFailureReceipt;
                    mutationSession.RecordStoppedSuffix(
                        failureReceipt?.SourcePaths.FirstOrDefault() ?? originalPackage.path,
                        failureReceipt?.DestinationPaths.FirstOrDefault() ?? item.DestinationDirectory,
                        failureReceipt?.Failure ?? new IOException("Package physical mutation failed."),
                        plan.SelectedPendingPackages
                            .Skip(packageIndex + 1)
                            .Where(package => package != null)
                            .Select(package => new LibraryMutationSessionTarget(package.path, null)));
                    break;
                }
            }
            catch (Exception exception)
            {
                result.FailedPackages.Add(originalPackage);
                RecordUnexpectedInstallSessionFailure(
                    mutationSession,
                    originalPackage.path,
                    destinationPath: null,
                    exception,
                    plan.SelectedPendingPackages
                        .Skip(packageIndex + 1)
                        .Where(package => package != null)
                        .Select(package => new LibraryMutationSessionTarget(package.path, null)));
                break;
            }
            finally
            {
                progressWriter?.TryWrite(new(PackageInstallProgressKind.InstallEstimated,
                    originalPackage.path, packageIndex + 1, plan.SelectedPendingPackages.Count, destination));
            }
        }
        plan.CleanupOnlyCandidateCount = plan.CleanupOnlyCandidates.Count;
        return result;
    }

    private static PendingInstallBatchItem PrepareEstimatedInstallBatchItem(
        ChartPackage originalPackage,
        IPrimaryHashLookup installedHashes, bool excludeUnnecessaryInstallFiles, bool applyWarnings = true)
    {
        if (IsInstallBlockedByResourceBearingNestedCharts(originalPackage)) { return null; }
        List<PackageChartEntry> packageEntries = [.. EnumeratePendingInstallEntries(originalPackage, excludeUnnecessaryInstallFiles)];
        if (packageEntries.Count == 0)
        {
            return null;
        }
        PackageInstallEntryClassification installClassification = ClassifyPackageInstallEntries(
            packageEntries,
            installedHashes);
        List<PackageChartEntry> installedInLibraryEntries = installClassification.InstalledInLibraryEntries;
        List<PackageChartEntry> installTargetPackageEntries = installClassification.InstallTargetEntries;
        List<PackageChartEntry> duplicateInBatchEntries = installClassification.DuplicateInBatchEntries;
        if (applyWarnings) { ApplyAlreadyInstalledWarning(installedInLibraryEntries); }

        List<PackageChartEntry> installWorkPackageEntries = installTargetPackageEntries;
        bool isResourceOnlyInstall = false;
        string destinationDirectory;
        if (installTargetPackageEntries.Count == 0)
        {
            if (installedInLibraryEntries.Count == 0)
            {
                return null;
            }
            List<string> destinations = [.. packageEntries
                .Select(entry => entry.Chart.InstallDestination)
                .Where(dst => !string.IsNullOrWhiteSpace(dst))
                .Distinct(StringComparer.OrdinalIgnoreCase)];
            if (destinations.Count != 1)
            {
                return null;
            }
            destinationDirectory = destinations[0];
            isResourceOnlyInstall = true;
            installWorkPackageEntries = packageEntries;
        }
        else
        {
            if (installTargetPackageEntries.Any(entry =>
                string.IsNullOrWhiteSpace(entry.Chart.InstallDestination)))
            {
                return null;
            }
            destinationDirectory = installTargetPackageEntries[0].Chart.InstallDestination;
            if (string.IsNullOrWhiteSpace(destinationDirectory)
                || installTargetPackageEntries.Any(entry =>
                    !string.Equals(
                        entry.Chart.InstallDestination,
                        destinationDirectory,
                        StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }
        }

        var installWorkPackage = ChartPackage.FromChartEntries(installWorkPackageEntries);
        installWorkPackage.path = originalPackage.path;
        installWorkPackage.delete_parent = originalPackage.delete_parent;
        HashSet<string> excludedPaths = null;
        if (installedInLibraryEntries.Count > 0
            || duplicateInBatchEntries.Count > 0
            || isResourceOnlyInstall)
        {
            excludedPaths = new HashSet<string>(
                installedInLibraryEntries
                    .Select(entry => entry.Chart?.Path)
                    .Where(path => !string.IsNullOrWhiteSpace(path)),
                StringComparer.OrdinalIgnoreCase);
            foreach (PackageChartEntry duplicateEntry in duplicateInBatchEntries)
            {
                if (!string.IsNullOrWhiteSpace(duplicateEntry.Chart?.Path))
                {
                    excludedPaths.Add(duplicateEntry.Chart.Path);
                }
            }
            if (isResourceOnlyInstall)
            {
                foreach (PackageChartEntry packageEntry in packageEntries)
                {
                    if (!string.IsNullOrWhiteSpace(packageEntry.Chart?.Path))
                    {
                        excludedPaths.Add(packageEntry.Chart.Path);
                    }
                }
            }
            if (excludedPaths.Count == 0)
            {
                excludedPaths = null;
            }
        }
        return new PendingInstallBatchItem
        {
            OriginalPackage = originalPackage,
            InstallWorkPackage = installWorkPackage,
            DestinationDirectory = destinationDirectory,
            ExcludedComponentPaths = excludedPaths,
            IsResourceOnlyInstall = isResourceOnlyInstall
        };
    }

    private static CleanupSourceKind ClassifyCleanupSource(ChartPackage package)
    {
        if (package == null || string.IsNullOrWhiteSpace(package.path))
        {
            return CleanupSourceKind.MissingSource;
        }
        if (LongPathFileSystem.DirectoryExists(package.path))
        {
            return CleanupSourceKind.Directory;
        }
        return LongPathFileSystem.FileExists(package.path)
            ? CleanupSourceKind.File
            : CleanupSourceKind.MissingSource;
    }

    /// <summary>
    /// operation-scoped install session のため、各 package の physical prepare だけを逐次実行します。
    /// canonical storage apply と source cleanup は <paramref name="mutationSession"/> の commit に集約します。
    /// </summary>
    internal PackageInstallExecutionResult InstallPackagesForMutationSession(
        IEnumerable<ChartPackage> chartPackagesInstall,
        string installationDirectory,
        Func<ChartPackage, string, PackageSourceCleanupPolicy, IPrimaryHashLookup, IInstalledChartLookupIndex, ISet<string>, PackageInstallSessionMoveResult> movePackageFiles,
        LibraryMutationOwner.LibraryMutationSession mutationSession,
        PackageSourceCleanupPolicy sourceCleanupPolicy,
        Dictionary<ChartPackage, HashSet<string>> excludedComponentPathsByPackage = null,
        IPrimaryHashLookup existingHashes = null,
        bool skipInstalledPackageWhenNoBms = false,
        IInstalledChartLookupIndex independentOwnershipLookup = null)
    {
        ArgumentNullException.ThrowIfNull(mutationSession);
        var result = new PackageInstallExecutionResult();
        List<ChartPackage> packages = [.. (chartPackagesInstall ?? []).Where(package => package != null)];
        SessionSuccessOwnershipOverlay sessionSuccessOverlay =
            independentOwnershipLookup as SessionSuccessOwnershipOverlay
                ?? new SessionSuccessOwnershipOverlay(independentOwnershipLookup, existingHashes);
        var totalStopwatch = Stopwatch.StartNew();
        var moveStopwatch = Stopwatch.StartNew();

        for (int packageIndex = 0; packageIndex < packages.Count; packageIndex++)
        {
            ChartPackage package = packages[packageIndex];
            if (IsInstallBlockedByResourceBearingNestedCharts(package))
            {
                result.FailedPackages.Add(package);
                continue;
            }
            HashSet<string> excludedComponentPaths = null;
            excludedComponentPathsByPackage?.TryGetValue(package, out excludedComponentPaths);
            PackageInstallSessionMoveResult moveResult;
            try
            {
                moveResult = movePackageFiles?.Invoke(
                    package,
                    installationDirectory,
                    sourceCleanupPolicy,
                    sessionSuccessOverlay,
                    sessionSuccessOverlay,
                    excludedComponentPaths);
            }
            catch (Exception exception)
            {
                result.FailedPackages.Add(package);
                result.StoppedByPhysicalFailure = true;
                result.PhysicalFailureReceipt = RecordUnexpectedInstallSessionFailure(
                    mutationSession,
                    package.path,
                    installationDirectory,
                    exception,
                    packages.Skip(packageIndex + 1)
                        .Select(item => new LibraryMutationSessionTarget(item.path, installationDirectory)));
                break;
            }

            if (moveResult?.Succeeded == true)
            {
                PackageInstallExecutionResult packageResult = moveResult.ExecutionResult;
                mutationSession.AppendInstalledPackageChange(packageResult, moveResult.PhysicalMutation);
                IReadOnlyList<ChartFile> successfulCharts = packageResult.AddedCharts.Count > 0
                    ? packageResult.AddedCharts
                    : [.. packageResult.AddedEntries
                        .Select(entry => entry?.Chart)
                        .Where(chart => chart != null)];
                sessionSuccessOverlay.AddSuccessfulCharts(successfulCharts);
                result.AddedEntries.AddRange(packageResult.AddedEntries);
                result.AddedCharts.AddRange(successfulCharts);
                if (!(skipInstalledPackageWhenNoBms && packageResult.AddedEntries.Count == 0))
                {
                    result.InstalledPackagesToRegister.Add(package);
                }
                continue;
            }

            result.FailedPackages.Add(package);
            FileDbMutationReceipt failureReceipt = moveResult?.FailureReceipt;
            bool isPreflightRefusal = moveResult?.IsPreflightRefusal == true;
            mutationSession.AppendPackagePhysicalFailure(failureReceipt, isPreflightRefusal);
            if (isPreflightRefusal)
            {
                continue;
            }

            result.StoppedByPhysicalFailure = true;
            result.PhysicalFailureReceipt = failureReceipt;
            mutationSession.RecordStoppedSuffix(
                failureReceipt?.SourcePaths.FirstOrDefault() ?? package.path,
                failureReceipt?.DestinationPaths.FirstOrDefault() ?? installationDirectory,
                failureReceipt?.Failure ?? new IOException("Package physical prepare failed without a terminal receipt."),
                packages.Skip(packageIndex + 1)
                    .Select(item => new LibraryMutationSessionTarget(item.path, installationDirectory)));
            break;
        }

        moveStopwatch.Stop();
        result.MoveMs = moveStopwatch.ElapsedMilliseconds;
        totalStopwatch.Stop();
        result.TotalMs = totalStopwatch.ElapsedMilliseconds;
        return result;
    }

    /// <summary>
    /// 予期しない例外を物理失敗の証票として変更セッションへ記録し、残りの対象を未処理として止めます。
    /// 保留導入と重複グループの一括整理が、同じ形で停止を記録するために使います。
    /// </summary>
    internal static FileDbMutationReceipt RecordUnexpectedInstallSessionFailure(
        LibraryMutationOwner.LibraryMutationSession mutationSession,
        string sourcePath,
        string destinationPath,
        Exception failure,
        IEnumerable<LibraryMutationSessionTarget> unprocessedTargets)
    {
        ArgumentNullException.ThrowIfNull(mutationSession);
        ArgumentNullException.ThrowIfNull(failure);
        var receipt = new FileDbMutationReceipt(
            Guid.NewGuid(),
            FileDbMutationTerminalState.Failed,
            durableCommit: false,
            compensationAttemptCount: 0,
            cleanupAttemptCount: 0,
            string.IsNullOrWhiteSpace(sourcePath) ? [] : [sourcePath],
            string.IsNullOrWhiteSpace(destinationPath) ? [] : [destinationPath],
            [],
            [],
            [],
            failure);
        mutationSession.AppendPackagePhysicalFailure(receipt);
        mutationSession.RecordStoppedSuffix(
            sourcePath,
            destinationPath,
            failure,
            unprocessedTargets);
        return receipt;
    }

    /// <summary>
    /// 新規としての導入を承認された package を一つの operation-scoped install session へ追加します。
    /// 確認コールバックは導入先の有無にかかわらず評価し、拒否された対象は変更しません。
    /// pending / installed collection と install-destination clear は caller が session commit 後に一括反映します。
    /// </summary>
    /// <param name="excludeUnnecessaryInstallFiles">有効時は今回の配置対象の譜面がない保留を見送ります。</param>
    internal ForceInstallBatchResult ForceInstallPackagesForMutationSession(
        IEnumerable<ChartPackage> packages,
        IEnumerable<ChartPackage> currentPendingPackages,
        Func<ChartPackage, bool> confirmNormalInstallOverride,
        Func<IEnumerable<ChartPackage>, IInstalledChartLookupIndex, PackageInstallExecutionResult> installPackages,
        LibraryMutationOwner.LibraryMutationSession mutationSession,
        IInstalledChartLookupIndex baselineOwnershipLookup,
        IPrimaryHashLookup baselineHashLookup,
        Action<string> logInfo = null, bool excludeUnnecessaryInstallFiles = false)
    {
        ArgumentNullException.ThrowIfNull(mutationSession);
        var result = new ForceInstallBatchResult();
        List<ChartPackage> requestedPackages = DeduplicatePackagesByPathOrReference(packages);
        List<ChartPackage> pendingPackages = [.. (currentPendingPackages ?? []).Where(package => package != null)];
        result.Requested = requestedPackages.Count;
        var sessionSuccessOverlay = new SessionSuccessOwnershipOverlay(
            baselineOwnershipLookup,
            baselineHashLookup);

        for (int requestedIndex = 0; requestedIndex < requestedPackages.Count; requestedIndex++)
        {
            ChartPackage requestedPackage = requestedPackages[requestedIndex];
            ChartPackage pendingPackage = pendingPackages.FirstOrDefault(package =>
                ReferenceEquals(package, requestedPackage)
                || (!string.IsNullOrWhiteSpace(package.path)
                    && !string.IsNullOrWhiteSpace(requestedPackage.path)
                    && package.path.Equals(requestedPackage.path, StringComparison.OrdinalIgnoreCase)));
            if (pendingPackage == null)
            {
                result.Skipped++;
                logInfo?.Invoke("force_install_batch skip_not_pending path=" + (requestedPackage.path ?? "(null)"));
                continue;
            }

            if (excludeUnnecessaryInstallFiles && !EnumeratePendingInstallEntries(pendingPackage, excludeUnnecessaryInstallFiles).Any())
            {
                result.Skipped++;
                logInfo?.Invoke("force_install_batch skip_no_install_chart path=" + pendingPackage.path);
                continue;
            }
            if (IsInstallBlockedByResourceBearingNestedCharts(pendingPackage))
            {
                result.Processed++;
                result.Failed++;
                logInfo?.Invoke("force_install_batch blocked_resource_bearing_nested path=" + pendingPackage.path);
                continue;
            }

            // 導入先未設定でも利用者が新規導入を拒否できるため、全対象で承認結果を守ります。
            if (confirmNormalInstallOverride != null
                && !confirmNormalInstallOverride(pendingPackage))
            {
                result.Skipped++;
                logInfo?.Invoke("force_install_batch skipped_by_confirm path=" + (pendingPackage.path ?? "(null)"));
                continue;
            }

            PackageInstallExecutionResult installResult;
            try
            {
                installResult = installPackages?.Invoke([pendingPackage], sessionSuccessOverlay);
            }
            catch (Exception exception)
            {
                result.Processed++;
                result.Failed++;
                RecordUnexpectedInstallSessionFailure(
                    mutationSession,
                    pendingPackage.path,
                    destinationPath: null,
                    exception,
                    requestedPackages
                        .Skip(requestedIndex + 1)
                        .Select(package => new LibraryMutationSessionTarget(package.path, destinationPath: null)));
                logInfo?.Invoke("force_install_batch failed path=" + (pendingPackage.path ?? "(null)"));
                break;
            }

            result.Processed++;
            bool succeeded = installResult != null
                && installResult.FailedPackages.Count == 0
                && !installResult.StoppedByPhysicalFailure;
            if (succeeded)
            {
                result.PendingPackagesToRemove.Add(pendingPackage);
                result.DeferredInstalledPackages.AddRange(
                    installResult.InstalledPackagesToRegister.Where(package => package != null));
                result.PackagesToClearInstallDestinations.Add(pendingPackage);
                result.Succeeded++;
                logInfo?.Invoke("force_install_batch success path=" + (pendingPackage.path ?? "(null)"));
            }
            else
            {
                result.Failed++;
                logInfo?.Invoke("force_install_batch failed path=" + (pendingPackage.path ?? "(null)"));
            }

            if (installResult?.StoppedByPhysicalFailure == true)
            {
                FileDbMutationReceipt failureReceipt = installResult.PhysicalFailureReceipt;
                mutationSession.RecordStoppedSuffix(
                    failureReceipt?.SourcePaths.FirstOrDefault() ?? pendingPackage.path,
                    failureReceipt?.DestinationPaths.FirstOrDefault(),
                    failureReceipt?.Failure ?? new IOException("Force-install physical mutation failed."),
                    requestedPackages
                        .Skip(requestedIndex + 1)
                        .Select(package => new LibraryMutationSessionTarget(package.path, destinationPath: null)));
                break;
            }
        }

        return result;
    }

    /// <summary>
    /// installed-only resource overwrite を一つの operation-scoped install session へ集約します。
    /// chart 追加が 0 件でも resource physical success と package lifecycle facts を保持します。
    /// </summary>
    /// <param name="excludeUnnecessaryInstallFiles">有効時は今回の配置対象の譜面がない保留を見送ります。</param>
    internal PendingResourceOverwriteExecutionResult ExecuteInstalledOnlyResourceOverwriteForMutationSession(
        IEnumerable<ChartPackage> packages,
        IEnumerable<ChartPackage> currentPendingPackages,
        bool deletePendingPackageSourceAfterInstall,
        Func<ChartPackage, InstalledOnlyPackageResolutionResult> resolveDestination,
        Func<InstalledOnlyPackageResolutionResult, ChartPackage, string> describeSkipDetail,
        Func<ChartPackage, string, bool> hasResourceOverwriteTargets,
        Func<ChartPackage, string, PackageInstallExecutionResult> installPackage,
        Func<ChartPackage, PackageInstallSessionMoveResult> prepareCleanupOnly,
        LibraryMutationOwner.LibraryMutationSession mutationSession,
        CancellationToken token = default,
        Action onEachProcessed = null,
        Action<string> logInfo = null, bool excludeUnnecessaryInstallFiles = false)
    {
        ArgumentNullException.ThrowIfNull(mutationSession);
        var result = new PendingResourceOverwriteExecutionResult();
        List<ChartPackage> requestedPackages = DeduplicatePackagesByPathOrReference(packages);
        List<ChartPackage> pendingPackages = [.. (currentPendingPackages ?? []).Where(package => package != null)];
        result.Requested = requestedPackages.Count;

        for (int requestedIndex = 0; requestedIndex < requestedPackages.Count; requestedIndex++)
        {
            if (token.IsCancellationRequested)
            {
                result.Canceled = true;
                break;
            }

            ChartPackage requestedPackage = requestedPackages[requestedIndex];
            ChartPackage pendingPackage = pendingPackages.FirstOrDefault(package =>
                ReferenceEquals(package, requestedPackage)
                || (!string.IsNullOrWhiteSpace(package.path)
                    && !string.IsNullOrWhiteSpace(requestedPackage.path)
                    && package.path.Equals(requestedPackage.path, StringComparison.OrdinalIgnoreCase)));
            if (pendingPackage == null)
            {
                result.SkippedNotPending++;
                result.Processed++;
                logInfo?.Invoke("advanced_pending_resource_overwrite skip_not_pending path=" + requestedPackage.path);
                onEachProcessed?.Invoke();
                continue;
            }

            if (excludeUnnecessaryInstallFiles && !EnumeratePendingInstallEntries(pendingPackage, excludeUnnecessaryInstallFiles).Any())
            {
                result.Processed++;
                result.SkippedNoComponentTarget++;
                logInfo?.Invoke("advanced_pending_resource_overwrite skip_no_install_chart path=" + pendingPackage.path);
                onEachProcessed?.Invoke();
                continue;
            }
            if (IsInstallBlockedByResourceBearingNestedCharts(pendingPackage))
            {
                result.Failed++;
                result.Processed++;
                logInfo?.Invoke("advanced_pending_resource_overwrite blocked_resource_bearing_nested path=" + pendingPackage.path);
                onEachProcessed?.Invoke();
                continue;
            }

            try
            {
                InstalledOnlyPackageResolutionResult resolution = resolveDestination?.Invoke(pendingPackage)
                    ?? new InstalledOnlyPackageResolutionResult();
                if (!resolution.Success)
                {
                    if (resolution.Reason == InstalledDirectoryResolveReason.ChartHasMultipleInstalledDirectories
                        || resolution.Reason == InstalledDirectoryResolveReason.PackageHasSplitInstalledDirectories)
                    {
                        result.SkippedMultiDestination++;
                    }
                    else
                    {
                        result.SkippedMissingInstlDst++;
                    }
                    logInfo?.Invoke(describeSkipDetail?.Invoke(resolution, pendingPackage));
                    result.Processed++;
                    onEachProcessed?.Invoke();
                    continue;
                }

                string destinationDirectory = resolution.DestinationDirectory;
                logInfo?.Invoke(
                    "advanced_pending_resource_overwrite resolve_selected path="
                    + pendingPackage.path
                    + " dst="
                    + destinationDirectory
                    + " charts="
                    + pendingPackage.ChartEntries.Count);

                if (!hasResourceOverwriteTargets(pendingPackage, destinationDirectory))
                {
                    if (!deletePendingPackageSourceAfterInstall)
                    {
                        result.SkippedNoComponentTarget++;
                        result.Processed++;
                        logInfo?.Invoke("advanced_pending_resource_overwrite skip_no_component_target path=" + pendingPackage.path);
                        onEachProcessed?.Invoke();
                        continue;
                    }

                    CleanupSourceKind sourceKind = ClassifyCleanupSource(pendingPackage);
                    PackageInstallSessionMoveResult cleanupResult = prepareCleanupOnly?.Invoke(pendingPackage);
                    if (cleanupResult?.Succeeded == true)
                    {
                        mutationSession.AppendInstalledPackageChange(
                            cleanupResult.ExecutionResult,
                            cleanupResult.PhysicalMutation);
                        result.SucceededCleanupOnly++;
                        result.PendingPackagesToRemove.Add(pendingPackage);
                        result.PackagesToClearInstallDestinations.Add(pendingPackage);
                        if (!string.IsNullOrWhiteSpace(pendingPackage.path))
                        {
                            result.InstallRowsToDelete.Add(pendingPackage.path);
                        }
                        logInfo?.Invoke(
                            "advanced_pending_resource_overwrite cleanup_only_success path="
                            + pendingPackage.path
                            + " kind="
                            + sourceKind.ToString().ToLowerInvariant());
                    }
                    else
                    {
                        result.Failed++;
                        FileDbMutationReceipt failureReceipt = cleanupResult?.FailureReceipt;
                        mutationSession.AppendPackagePhysicalFailure(failureReceipt);
                        logInfo?.Invoke("advanced_pending_resource_overwrite cleanup_only_failed path=" + pendingPackage.path);
                        if (failureReceipt == null || failureReceipt.DestinationTypeConflicts.Count == 0)
                        {
                            mutationSession.RecordStoppedSuffix(
                                failureReceipt?.SourcePaths.FirstOrDefault() ?? pendingPackage.path,
                                failureReceipt?.DestinationPaths.FirstOrDefault(),
                                failureReceipt?.Failure ?? new IOException("Package cleanup physical mutation failed."),
                                requestedPackages
                                    .Skip(requestedIndex + 1)
                                    .Select(package => new LibraryMutationSessionTarget(package.path, destinationPath: null)));
                            result.Processed++;
                            onEachProcessed?.Invoke();
                            break;
                        }
                    }
                    result.Processed++;
                    onEachProcessed?.Invoke();
                    continue;
                }

                // 入力元の後片付けで入力の配置が失われる前に、表示範囲を捕捉します。
                var displayFact = ResourceOnlyInstallDisplayFact.Capture(pendingPackage, destinationDirectory, excludeUnnecessaryInstallFiles);
                PackageInstallExecutionResult installResult = installPackage?.Invoke(
                    pendingPackage,
                    destinationDirectory);
                bool succeeded = installResult != null
                    && installResult.FailedPackages.Count == 0
                    && !installResult.StoppedByPhysicalFailure;
                if (succeeded)
                {
                    result.SucceededInstall++;
                    result.PendingPackagesToRemove.Add(pendingPackage);
                    result.PackagesToClearInstallDestinations.Add(pendingPackage);
                    if (!string.IsNullOrWhiteSpace(pendingPackage.path))
                    {
                        result.InstallRowsToDelete.Add(pendingPackage.path);
                    }
                    if (displayFact != null)
                    {
                        result.ResourceOnlyInstalls.Add(displayFact);
                    }
                    logInfo?.Invoke(
                        "advanced_pending_resource_overwrite install_success path="
                        + pendingPackage.path
                        + " dst="
                        + destinationDirectory);
                }
                else
                {
                    result.Failed++;
                    logInfo?.Invoke(
                        "advanced_pending_resource_overwrite install_failed path="
                        + pendingPackage.path
                        + " dst="
                        + destinationDirectory);
                }

                result.Processed++;
                onEachProcessed?.Invoke();
                if (installResult?.StoppedByPhysicalFailure == true)
                {
                    FileDbMutationReceipt failureReceipt = installResult.PhysicalFailureReceipt;
                    mutationSession.RecordStoppedSuffix(
                        failureReceipt?.SourcePaths.FirstOrDefault() ?? pendingPackage.path,
                        failureReceipt?.DestinationPaths.FirstOrDefault() ?? destinationDirectory,
                        failureReceipt?.Failure ?? new IOException("Package resource-overwrite physical mutation failed."),
                        requestedPackages
                            .Skip(requestedIndex + 1)
                            .Select(package => new LibraryMutationSessionTarget(package.path, destinationPath: null)));
                    break;
                }
            }
            catch (Exception exception)
            {
                result.Failed++;
                result.Processed++;
                onEachProcessed?.Invoke();
                RecordUnexpectedInstallSessionFailure(
                    mutationSession,
                    pendingPackage.path,
                    destinationPath: null,
                    exception,
                    requestedPackages
                        .Skip(requestedIndex + 1)
                        .Select(package => new LibraryMutationSessionTarget(package.path, destinationPath: null)));
                break;
            }
        }

        return result;
    }

    internal PendingZeroNoteRenameResult RenamePendingZeroNoteBmsFormatChartsToInvalidExtensions(
        IEnumerable<ChartFile> targetCharts,
        Func<ChartFile, string, RenameInvalidExtensionOutcome> processRename,
        CancellationToken token = default,
        Action onEachProcessed = null,
        Action<string> logInfo = null)
    {
        var result = new PendingZeroNoteRenameResult();
        List<ChartFile> files = DeduplicateBmsFormatChartsByPathOrBmsReference(targetCharts);
        result.Total = files.Count;
        foreach (ChartFile file in files)
        {
            if (token.IsCancellationRequested)
            {
                result.Canceled = true;
                break;
            }
            string extension = Path.GetExtension(file.Path);
            string targetExtension = null;
            if (!string.IsNullOrWhiteSpace(extension))
            {
                if (extension.StartsWith(".b", StringComparison.OrdinalIgnoreCase))
                {
                    targetExtension = ".bmx";
                }
                else if (extension.StartsWith(".p", StringComparison.OrdinalIgnoreCase))
                {
                    targetExtension = ".pmx";
                }
            }
            if (string.IsNullOrWhiteSpace(targetExtension) || extension.Equals(targetExtension, StringComparison.OrdinalIgnoreCase))
            {
                result.Skipped++;
                result.Processed++;
                logInfo?.Invoke("advanced_pending_zero_note_rename skip_unsupported_ext path=" + file.Path + " ext=" + extension);
                onEachProcessed?.Invoke();
                continue;
            }
            bool isZeroNote;
            try
            {
                isZeroNote = BmsChartFileParser.IsZeroNote(file.Path);
            }
            catch
            {
                result.Skipped++;
                result.Processed++;
                onEachProcessed?.Invoke();
                continue;
            }
            if (!isZeroNote)
            {
                result.Skipped++;
                result.Processed++;
                logInfo?.Invoke("advanced_pending_zero_note_rename skip_not_zero path=" + file.Path);
                onEachProcessed?.Invoke();
                continue;
            }
            result.ZeroNote++;
            string requestedPath = Path.Combine(Path.GetDirectoryName(file.Path), Path.GetFileNameWithoutExtension(file.Path) + targetExtension);
            RenameInvalidExtensionOutcome renameResult = processRename?.Invoke(file, requestedPath) ?? new RenameInvalidExtensionOutcome();
            switch (renameResult.Action)
            {
                case RenameInvalidExtensionAction.Renamed:
                    AddChartPathToRemove(result.ChartPathsToRemove, file?.Path);
                    result.Renamed++;
                    break;
                case RenameInvalidExtensionAction.DeletedAsDuplicate:
                    AddChartPathToRemove(result.ChartPathsToRemove, file?.Path);
                    result.DuplicateDeleted++;
                    break;
                default:
                    result.Failed++;
                    result.Failures.Add(new PendingZeroNoteRenameFailure
                    {
                        File = file,
                        Outcome = renameResult
                    });
                    break;
            }
            result.Processed++;
            onEachProcessed?.Invoke();
        }
        return result;
    }

    internal PendingExtensionRenameResult RenamePendingBmsFormatChartFileExtensions(
        IEnumerable<ChartFile> targetCharts,
        string newExt,
        Func<ChartFile, string, RenameInvalidExtensionOutcome> processRename)
    {
        var result = new PendingExtensionRenameResult();
        var stopwatch = Stopwatch.StartNew();
        List<ChartFile> files = [.. DeduplicateBmsFormatChartsByPathOrBmsReference(targetCharts).Where(file => LongPathFileSystem.FileExists(file.Path))];
        result.Total = files.Count;
        foreach (ChartFile file in files)
        {
            string requestedPath = Path.Combine(Path.GetDirectoryName(file.Path), Path.GetFileNameWithoutExtension(file.Path) + newExt);
            RenameInvalidExtensionOutcome renameResult = processRename?.Invoke(file, requestedPath) ?? new RenameInvalidExtensionOutcome();
            switch (renameResult.Action)
            {
                case RenameInvalidExtensionAction.Renamed:
                    result.Renamed++;
                    AddChartPathToRemove(result.ChartPathsToRemove, file?.Path);
                    break;
                case RenameInvalidExtensionAction.DeletedAsDuplicate:
                    result.DuplicateDeleted++;
                    AddChartPathToRemove(result.ChartPathsToRemove, file?.Path);
                    break;
                default:
                    result.Skipped++;
                    if (renameResult.FailureException != null)
                    {
                        result.Failed++;
                        result.Failures.Add(new PendingExtensionRenameFailure
                        {
                            File = file,
                            Outcome = renameResult
                        });
                    }
                    break;
            }
        }
        stopwatch.Stop();
        result.TotalMs = stopwatch.ElapsedMilliseconds;
        return result;
    }

    internal PendingPackageSourceDeletionResult DeletePendingPackageSources(
        IEnumerable<PendingPackageSourceDeletionTarget> targets,
        bool sendToRecycleBin,
        IFileMutationService fileMutationService,
        FileMutationOptions targetOnlyFileMutationOptions,
        FileMutationOptions recursiveDirectoryTreeFileMutationOptions,
        CancellationToken token = default,
        Action onEachProcessed = null,
        Action<string> logInfo = null)
    {
        var result = new PendingPackageSourceDeletionResult();
        List<PendingPackageSourceDeletionTarget> requestedTargets =
            DeduplicatePendingPackageSourceDeletionTargets(targets);
        result.Requested = requestedTargets.Count;
        RecycleOption recycleOption = sendToRecycleBin ? RecycleOption.SendToRecycleBin : RecycleOption.DeletePermanently;
        foreach (PendingPackageSourceDeletionTarget target in requestedTargets)
        {
            if (token.IsCancellationRequested)
            {
                result.Canceled = true;
                break;
            }
            ChartPackage pendingPackage = target.Package;
            string sourcePath = target.Path;
            if (string.IsNullOrWhiteSpace(sourcePath))
            {
                result.Failed++;
                result.Failures.Add(new PendingPackageSourceDeletionFailure
                {
                    Package = pendingPackage,
                    Exception = new InvalidOperationException("Pending package source path is empty."),
                    IsDirectory = false
                });
                result.Processed++;
                logInfo?.Invoke("advanced_pending_cleanup failed_empty_source");
                onEachProcessed?.Invoke();
                continue;
            }
            bool isDirectory = LongPathFileSystem.DirectoryExists(sourcePath);
            bool isFile = !isDirectory && LongPathFileSystem.FileExists(sourcePath);
            try
            {
                if (isDirectory)
                {
                    if (!TryValidatePendingDirectoryPath(sourcePath, out Exception directoryValidationFailure))
                    {
                        result.Failed++;
                        result.Failures.Add(new PendingPackageSourceDeletionFailure
                        {
                            Package = pendingPackage,
                            Exception = directoryValidationFailure,
                            IsDirectory = true
                        });
                        result.Processed++;
                        onEachProcessed?.Invoke();
                        continue;
                    }
                    if (sendToRecycleBin)
                    {
                        fileMutationService.DeleteDirectoryShell(sourcePath, UIOption.OnlyErrorDialogs, recycleOption, recursiveDirectoryTreeFileMutationOptions);
                    }
                    else
                    {
                        fileMutationService.DeleteDirectoryDirect(sourcePath, recursive: true, recursiveDirectoryTreeFileMutationOptions);
                    }
                    logInfo?.Invoke("advanced_pending_cleanup deleted path=" + sourcePath + " kind=directory");
                }
                else if (isFile)
                {
                    if (!TryValidatePendingFilePath(sourcePath, out Exception fileValidationFailure))
                    {
                        result.Failed++;
                        result.Failures.Add(new PendingPackageSourceDeletionFailure
                        {
                            Package = pendingPackage,
                            Exception = fileValidationFailure,
                            IsDirectory = false
                        });
                        result.Processed++;
                        onEachProcessed?.Invoke();
                        continue;
                    }
                    if (sendToRecycleBin)
                    {
                        fileMutationService.DeleteFileShell(sourcePath, UIOption.OnlyErrorDialogs, recycleOption, targetOnlyFileMutationOptions);
                    }
                    else
                    {
                        fileMutationService.DeleteFileDirect(sourcePath, targetOnlyFileMutationOptions);
                    }
                    logInfo?.Invoke("advanced_pending_cleanup deleted path=" + sourcePath + " kind=file");
                }
                else
                {
                    logInfo?.Invoke("advanced_pending_cleanup missing_source_removed path=" + sourcePath);
                }
                result.PackagesToRemove.Add(pendingPackage);
                result.Removed++;
            }
            catch (Exception ex)
            {
                result.Failed++;
                result.Failures.Add(new PendingPackageSourceDeletionFailure
                {
                    Package = pendingPackage,
                    Exception = ex,
                    IsDirectory = isDirectory
                });
            }
            result.Processed++;
            onEachProcessed?.Invoke();
        }
        return result;
    }

    /// <summary>
    /// 選択した保留譜面を削除します。フォルダ削除指定時は対象を再走査し、全譜面の読取り成功と全選択を確認できたフォルダだけを資源ごと削除します。
    /// 同じ確認済み集合を削除結果へ返し、フォルダ削除失敗時は個別削除へ進みません。単体入力や確認できないフォルダでは選択ファイルだけを削除します。
    /// </summary>
    /// <param name="progressControl">対象の処理前に取消を照会し、件数を伝える窓口です。取消後の対象には触れず、失敗にも数えません。</param>
    public PendingFileDeletionResult DeletePendingCharts(
        IEnumerable<ChartFile> charts,
        IEnumerable<ChartPackage> pendingPackages,
        bool sendToRecycleBin,
        bool deleteContainingPackageFoldersWhenNoBms,
        IFileMutationService fileMutationService,
        FileMutationOptions targetOnlyFileMutationOptions,
        FileMutationOptions recursiveDirectoryTreeFileMutationOptions,
        ChartDeletionProgressControl progressControl = null)
    {
        return DeletePendingChartTargets(
            (charts ?? []).Where(chart => chart != null).Select(PendingChartDeletionTarget.FromChartFile),
            pendingPackages,
            sendToRecycleBin,
            deleteContainingPackageFoldersWhenNoBms,
            fileMutationService,
            targetOnlyFileMutationOptions,
            recursiveDirectoryTreeFileMutationOptions,
            progressControl);
    }

    private PendingFileDeletionResult DeletePendingChartTargets(
        IEnumerable<PendingChartDeletionTarget> targets,
        IEnumerable<ChartPackage> pendingPackages,
        bool sendToRecycleBin,
        bool deleteContainingPackageFoldersWhenNoBms,
        IFileMutationService fileMutationService,
        FileMutationOptions targetOnlyFileMutationOptions,
        FileMutationOptions recursiveDirectoryTreeFileMutationOptions,
        ChartDeletionProgressControl progressControl)
    {
        var result = new PendingFileDeletionResult();
        List<PendingChartDeletionTarget> selectedTargets = DeduplicatePendingChartDeletionTargets(targets);
        result.Requested = selectedTargets.Count;
        if (selectedTargets.Count == 0)
        {
            return result;
        }

        var selectedPaths = new HashSet<string>(
            selectedTargets.Select(target => target.Path).Where(path => !string.IsNullOrWhiteSpace(path)),
            StringComparer.OrdinalIgnoreCase);
        RecycleOption recycleOption = sendToRecycleBin ? RecycleOption.SendToRecycleBin : RecycleOption.DeletePermanently;

        var handledByPackageDeletionPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string lastPath = null;

        if (deleteContainingPackageFoldersWhenNoBms)
        {
            // 選択元の祖先だけを一度集め、無関係な保留フォルダの再走査と選択数×パッケージ数の照合を避ける。
            // 文字列操作に限定し、無効な選択パスも後段の個別検査へ渡す。
            var selectedAncestorPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string selectedPath in selectedPaths)
            {
                string ancestorPath = selectedPath.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
                int separatorIndex = ancestorPath.LastIndexOf(Path.DirectorySeparatorChar);
                while (separatorIndex >= 0)
                {
                    ancestorPath = ancestorPath[..separatorIndex];
                    if (!selectedAncestorPaths.Add(ancestorPath))
                    {
                        break;
                    }
                    separatorIndex = ancestorPath.LastIndexOf(Path.DirectorySeparatorChar);
                }
            }
            foreach (ChartPackage package in (pendingPackages ?? []).Where(package => package != null))
            {
                if (string.IsNullOrWhiteSpace(package.path)
                    || !selectedAncestorPaths.Contains(package.path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar).TrimEnd(Path.DirectorySeparatorChar))
                    || !LongPathFileSystem.DirectoryExists(package.path))
                {
                    continue;
                }
                if (!TryBeginTarget(package.path))
                {
                    break;
                }
                PackageChartDiscoverySnapshot discovery = PackageInstallEstimationSnapshotBuilder.BuildPackageChartDiscoverySnapshot(package.path);
                if (!discovery.IsComplete)
                {
                    continue;
                }
                List<string> packageChartPaths = [.. discovery.ChartEntries
                    .Select(entry => entry.Chart.Path)
                    .Distinct(StringComparer.OrdinalIgnoreCase)];
                if (packageChartPaths.Count == 0 || !packageChartPaths.All(selectedPaths.Contains))
                {
                    continue;
                }
                handledByPackageDeletionPaths.UnionWith(packageChartPaths);
                result.Processed += packageChartPaths.Count;
                try
                {
                    if (!TryValidatePendingDirectoryPath(package.path, out Exception directoryValidationFailure))
                    {
                        throw directoryValidationFailure;
                    }

                    // Selecting every remaining chart with this option authorizes
                    // the package, including resources, as one deletion target.  Do
                    // not delete charts first: a failed folder operation must not
                    // fall back to destroying individual files or removing rows.
                    fileMutationService.DeleteDirectoryShell(
                        package.path,
                        UIOption.OnlyErrorDialogs,
                        recycleOption,
                        recursiveDirectoryTreeFileMutationOptions);
                    result.ChartPathsToRemove.AddRange(packageChartPaths);
                    result.Removed += packageChartPaths.Count;
                }
                catch (Exception failure)
                {
                    result.Failed += packageChartPaths.Count;
                    result.Failures.Add(new PendingFileDeletionFailure
                    {
                        Path = package.path,
                        Exception = failure,
                        IsDirectory = true
                    });
                }
            }
        }

        foreach (PendingChartDeletionTarget pendingChart in selectedTargets)
        {
            string pendingChartPath = pendingChart.Path;
            if (handledByPackageDeletionPaths.Contains(pendingChartPath))
            {
                continue;
            }
            if (result.IsCanceled || !TryBeginTarget(pendingChartPath))
            {
                break;
            }
            result.Processed++;
            if (!TryValidatePendingFilePath(pendingChartPath, out Exception validationFailure))
            {
                result.Failed++;
                result.Failures.Add(new PendingFileDeletionFailure
                {
                    Path = pendingChartPath,
                    Exception = validationFailure,
                    IsDirectory = false
                });
                continue;
            }

            try
            {
                fileMutationService.DeleteFileShell(pendingChartPath, UIOption.OnlyErrorDialogs, recycleOption, targetOnlyFileMutationOptions);
                result.ChartPathsToRemove.Add(pendingChartPath);
                result.Removed++;
            }
            catch (Exception failure)
            {
                result.Failed++;
                result.Failures.Add(new PendingFileDeletionFailure
                {
                    Path = pendingChartPath,
                    Exception = failure,
                    IsDirectory = false
                });
            }
        }

        if (lastPath != null)
        {
            progressControl?.Report(result.Processed, result.Requested, lastPath);
        }
        return result;

        bool TryBeginTarget(string path)
        {
            if (progressControl == null)
            {
                return true;
            }
            if (progressControl.IsCancellationRequested)
            {
                result.IsCanceled = true;
                return false;
            }
            lastPath = path;
            progressControl.Report(result.Processed, result.Requested, path);
            return true;
        }
    }

    private static bool TryValidatePendingFilePath(string path, out Exception failure)
    {
        failure = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            failure = new InvalidOperationException("Pending chart source path is empty.");
            return false;
        }
        if (!LongPathFileSystem.FileExists(path))
        {
            failure = new FileNotFoundException("Pending chart source file was not found.", path);
            return false;
        }
        try
        {
            FileAttributes attributes = LongPathFileSystem.GetAttributes(path);
            if ((attributes & FileAttributes.Directory) != 0)
            {
                failure = new IOException("Pending chart source is not a file.");
                return false;
            }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                failure = new IOException("Pending chart source reparse points are not supported.");
                return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException
            || ex is UnauthorizedAccessException
            || ex is ArgumentException
            || ex is NotSupportedException
            || ex is SecurityException)
        {
            failure = ex;
            return false;
        }
    }

    private static bool TryValidatePendingDirectoryPath(string path, out Exception failure)
    {
        failure = null;
        try
        {
            FileAttributes attributes = LongPathFileSystem.GetAttributes(path);
            if ((attributes & FileAttributes.Directory) == 0)
            {
                failure = new IOException("Pending package cleanup target is not a directory.");
                return false;
            }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                failure = new IOException("Pending package cleanup reparse points are not supported.");
                return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException
            || ex is UnauthorizedAccessException
            || ex is ArgumentException
            || ex is NotSupportedException
            || ex is SecurityException)
        {
            failure = ex;
            return false;
        }
    }

    private sealed class PendingChartDeletionTarget
    {
        private PendingChartDeletionTarget(ChartFile chart)
        {
            Chart = chart;
        }

        internal ChartFile Chart { get; }

        internal string Path => Chart?.Path;

        internal static PendingChartDeletionTarget FromChartFile(ChartFile chart)
        {
            if (chart == null)
            {
                return null;
            }
            return new PendingChartDeletionTarget(chart);
        }
    }

    private sealed class PackageInstallEntryClassification
    {
        internal List<PackageChartEntry> InstalledInLibraryEntries { get; } = [];

        internal List<PackageChartEntry> DuplicateInBatchEntries { get; } = [];

        internal List<PackageChartEntry> InstallTargetEntries { get; } = [];
    }

    private static void ApplyAlreadyInstalledWarning(IEnumerable<PackageChartEntry> entries)
    {
        foreach (PackageChartEntry entry in entries ?? [])
        {
            entry?.ClearWarningsByCategory(ChartWarningCategory.InstalledState);
            entry?.SetWarning(ChartWarningKind.AlreadyInstalled);
        }
    }

    private static PackageInstallEntryClassification ClassifyPackageInstallEntries(
        IEnumerable<PackageChartEntry> entries,
        IPrimaryHashLookup installedHashes,
        Func<ChartFile, bool> isInstalledChart = null)
    {
        installedHashes ??= EmptyPrimaryHashLookup.Instance;
        var result = new PackageInstallEntryClassification();
        var packageHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (PackageChartEntry entry in entries ?? [])
        {
            ChartFile chart = entry?.Chart;
            string lookupKey = ChartLookupKey.GetPrimaryHash(chart);
            bool hasLookupKey = !string.IsNullOrWhiteSpace(lookupKey);
            if ((hasLookupKey && installedHashes.ContainsPrimaryHash(lookupKey))
                || (isInstalledChart != null && isInstalledChart(chart)))
            {
                result.InstalledInLibraryEntries.Add(entry);
                continue;
            }
            if (hasLookupKey && !packageHashes.Add(lookupKey))
            {
                result.DuplicateInBatchEntries.Add(entry);
                continue;
            }
            result.InstallTargetEntries.Add(entry);
        }
        return result;
    }

    private static IEnumerable<PackageChartEntry> GetEntriesMatchedByPrimaryHashes(
        IEnumerable<PackageChartEntry> entries,
        IPrimaryHashLookup lookup,
        ISet<string> allowedPrimaryHashes = null)
    {
        lookup ??= EmptyPrimaryHashLookup.Instance;
        foreach (PackageChartEntry entry in entries ?? [])
        {
            string lookupKey = ChartLookupKey.GetPrimaryHash(entry?.Chart);
            if (!string.IsNullOrWhiteSpace(lookupKey)
                && (allowedPrimaryHashes == null || allowedPrimaryHashes.Contains(lookupKey))
                && lookup.ContainsPrimaryHash(lookupKey))
            {
                yield return entry;
            }
        }
    }

    private static bool IsMatchedRemovedEntry(PackageChartEntry entry, HashSet<string> removedPaths)
    {
        if (entry == null)
        {
            return false;
        }
        return !string.IsNullOrWhiteSpace(entry.Chart?.Path) && removedPaths.Contains(entry.Chart.Path);
    }

    private static void AddChartPathToRemove(List<string> paths, string path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            paths?.Add(path);
        }
    }

}
