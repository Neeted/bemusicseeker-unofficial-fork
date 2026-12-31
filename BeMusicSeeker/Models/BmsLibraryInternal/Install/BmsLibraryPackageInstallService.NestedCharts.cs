using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>入れ子譜面の元pathと希望宛先です。実在する宛先との衝突は物理適用時に解決します。</summary>
internal sealed record NestedChartAdjustment(string SourcePath, string DestinationPath);

internal sealed partial class BmsLibraryPackageInstallService
{
    /// <summary>発見済み作品の元配置を変更せず、使用音源が一つも揃わない入れ子譜面の整理候補を返します。</summary>
    /// <param name="excludeUnnecessaryInstallFiles">今回の導入で除外する資源を、元位置と移動先の照合から外す場合はtrueです。</param>
    internal static List<NestedChartAdjustment> PlanNestedChartAdjustments(ChartPackage package, bool disableZeroNotes,
        bool moveToRoot, CancellationToken token, bool excludeUnnecessaryInstallFiles = false)
    {
        var adjustments = new List<NestedChartAdjustment>();
        if ((!disableZeroNotes && !moveToRoot) || package.HasResourceBearingNestedCharts) { return adjustments; }
        List<PackageChartEntry> entries = package.ChartEntries;
        if (!package.HasCompleteChartDiscovery) { return adjustments; }

        var atRoot = new ChartResourcePlacement(ChartResourcePlacementBasis.Current, package.path,
            preserveUnverifiedPhysicalResources: true, excludeUnnecessaryInstallFiles: excludeUnnecessaryInstallFiles);
        bool checkedOriginalLayout = false;
        foreach (PackageChartEntry entry in entries)
        {
            token.ThrowIfCancellationRequested();
            ChartFile chart = entry.Chart;
            if (!IsNestedChartFileInPackage(package.path, chart.Path)) { continue; }
            bool checkZeroNotes = disableZeroNotes && chart.Kind == ChartFileKind.Bms;
            if (!checkZeroNotes && !moveToRoot) { continue; }

            ChartResourceSnapshot resources = entry.ResourceSnapshot;
            var current = new ChartResourcePlacement(ChartResourcePlacementBasis.Current, Path.GetDirectoryName(chart.Path),
                preserveUnverifiedPhysicalResources: true, excludeUnnecessaryInstallFiles: excludeUnnecessaryInstallFiles);
            InstallAudioEvaluation audio = current.EvaluateAudioResources(resources);
            if (audio.Completeness != InstallAudioCompleteness.Missing || audio.Existing != 0) { continue; }

            if (!checkedOriginalLayout)
            {
                if (HasResourceBearingNestedCharts(entries, token, includeUnverifiedResources: true,
                    excludeUnnecessaryInstallFiles: excludeUnnecessaryInstallFiles)) { return adjustments; }
                checkedOriginalLayout = true;
            }

            if (checkZeroNotes && BmsChartFileParser.IsZeroNote(chart.Path))
            {
                string extension = Path.GetExtension(chart.Path).Equals(".pms", StringComparison.OrdinalIgnoreCase) ? ".pmx" : ".bmx";
                adjustments.Add(new NestedChartAdjustment(chart.Path, Path.ChangeExtension(chart.Path, extension)));
                continue;
            }

            if (!moveToRoot) { continue; }
            ChartResourceReference? preview = entry.PackageLayoutPreview;
            if (resources.HasUnsupportedParentTraversalReference || preview?.RestrictsAutomaticDestination == true) { continue; }
            InstallAudioEvaluation movedAudio = atRoot.EvaluateAudioResources(resources);
            if (movedAudio.Completeness == InstallAudioCompleteness.Unverifiable || movedAudio.Existing <= audio.Existing) { continue; }
            // 元位置での欠損も基点での実在も確認できない参照は、移動で失われる可能性があります。
            bool CouldLoseResource(ChartResourceReference reference) => reference.Classification == ChartResourceClassification.Matchable
                && current.Exists(reference) != false && atRoot.Exists(reference) != true;
            if (resources.ResourceReferences.Any(reference => reference.IsUsed && reference.Kind != ChartResourceKind.Audio && CouldLoseResource(reference))
                || (preview is { } previewReference && CouldLoseResource(previewReference))) { continue; }

            adjustments.Add(new NestedChartAdjustment(chart.Path, Path.Combine(package.path, Path.GetFileName(chart.Path))));
        }
        return adjustments;
    }

    /// <summary>同内容の実在先は再利用し、別内容は採番して上書きせずに配置します。成功分の所属を確定してから取消を伝えます。</summary>
    internal static void ApplyNestedChartAdjustments(ChartPackage package, IReadOnlyList<NestedChartAdjustment> adjustments,
        BmsLibraryLibraryFileOperationsService fileOperations, IFileMutationService mutations, FileMutationOptions options,
        CancellationToken token, Action<Exception> onFailure)
    {
        if (adjustments.Count == 0) { return; }
        List<PackageChartEntry> entries = package.ChartEntries;
        Dictionary<string, PackageChartEntry> entriesByPath = new(StringComparer.OrdinalIgnoreCase);
        foreach (PackageChartEntry entry in entries) { entriesByPath.TryAdd(entry.Chart.Path, entry); }
        var successful = new Dictionary<PackageChartEntry, string>();
        try
        {
            foreach (NestedChartAdjustment adjustment in adjustments)
            {
                token.ThrowIfCancellationRequested();
                string sourcePath = adjustment.SourcePath;
                if (!entriesByPath.TryGetValue(sourcePath, out PackageChartEntry entry)) { continue; }
                try
                {
                    FileAttributes attributes = LongPathFileSystem.GetAttributes(sourcePath);
                    if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    {
                        throw new IOException("Nested chart adjustment source is not a regular file: " + sourcePath);
                    }

                    // 同内容省略で元を削除する場合は、発見時のハッシュで実ファイルの一致を仮定しません。
                    FileCollisionResolutionResult resolution = fileOperations.ResolveFileCollisionWithSuffix(
                        sourcePath, adjustment.DestinationPath, forNestedChartAdjustment: true);
                    token.ThrowIfCancellationRequested();
                    string destinationPath = resolution.FinalPath;
                    if (resolution.DuplicateMatched) { mutations.DeleteFileDirect(sourcePath, options); }
                    else { mutations.MoveFile(sourcePath, destinationPath, overwrite: false, options); }

                    entriesByPath.Remove(sourcePath);
                    successful.Add(entry, ChartFileKindResolver.IsSupportedChartFilePath(destinationPath)
                        && entriesByPath.TryAdd(destinationPath, entry) ? destinationPath : null);
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or SecurityException)
                {
                    onFailure(failure);
                }
            }
        }
        finally
        {
            if (successful.Count > 0) { ApplySuccessfulNestedChartAdjustments(package, entries, successful); }
        }
        token.ThrowIfCancellationRequested();
    }

    private static void ApplySuccessfulNestedChartAdjustments(ChartPackage package, IReadOnlyList<PackageChartEntry> entries,
        Dictionary<PackageChartEntry, string> successful)
    {
        var nextEntries = new List<PackageChartEntry>(entries.Count);
        foreach (PackageChartEntry entry in entries)
        {
            if (successful.TryGetValue(entry, out string destinationPath))
            {
                if (destinationPath == null)
                {
                    entry.ReleasePackageLayoutDefinitions();
                    continue;
                }

                ChartFile relocated = ChartFileProjection.WithPath(entry.Chart, destinationPath);
                if (relocated.ResourceHealthMaintenanceSnapshot is { } maintenance)
                {
                    relocated = ChartFileProjection.WithMaintenance(relocated, Lr2CompatibilityEvaluator.RefreshRelocatedMaintenanceFacts(
                        maintenance with { Path = destinationPath }, destinationPath));
                }
                entry.ApplyCurrentChart(relocated);
            }
            nextEntries.Add(entry);
        }
        package.InvalidateInstallEstimationSnapshot();
        package.ReplaceChartEntries(nextEntries);
    }
}
