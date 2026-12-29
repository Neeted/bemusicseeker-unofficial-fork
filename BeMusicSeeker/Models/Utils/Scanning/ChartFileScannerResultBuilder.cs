using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace BeMusicSeeker.Models.Utils;

internal static class ChartFileScannerResultBuilder
{
    /// <summary>完結した列挙面を譜面探索結果へ投影します。検索を分けて測らない列挙の時間は未計測のまま渡します。</summary>
    internal static ChartScanExecutionResult Build(RootFileEnumerationResult enumerationResult)
    {
        if (!RootFileEnumerationService.IsAuthoritativeComplete(enumerationResult))
        {
            string reason = RootFileEnumerationService.GetNonAuthoritativeReason(enumerationResult);
            return new ChartScanExecutionResult
            {
                Success = false,
                IsComplete = false,
                ErrorReason = reason,
                IncompleteReason = reason
            };
        }

        var buildStopwatch = Stopwatch.StartNew();
        ChartScanResult scanResult = ChartDirectoryScanBuilder.BuildFromGroupedPaths(enumerationResult);
        buildStopwatch.Stop();
        long buildMs = buildStopwatch.ElapsedMilliseconds;
        return new ChartScanExecutionResult
        {
            ScanSource = string.Equals(enumerationResult.BackendName, EverythingRootFileEnumerator.EverythingBackendName, StringComparison.Ordinal)
                ? ChartScanSource.Everything
                : null,
            BackendName = enumerationResult.BackendName,
            Success = true,
            BuildResultMs = buildMs,
            HashBuildMs = buildMs,
            HashDirCount = (ulong)(scanResult.ChartDirectories?.Count ?? 0),
            CategoryResourceKeyHashEntryCount = CountHashEntries(scanResult.AudioRelativePathHashesByChartDirectory)
                + CountHashEntries(scanResult.ImageRelativePathHashesByChartDirectory)
                + CountHashEntries(scanResult.MovieRelativePathHashesByChartDirectory),
            ChartQueryHitCount = enumerationResult?.GetQueryHitCount(ChartDirectoryScanBuilder.ChartGroupName) ?? 0UL,
            AudioQueryHitCount = enumerationResult?.GetQueryHitCount(ChartDirectoryScanBuilder.AudioGroupName) ?? 0UL,
            ImageQueryHitCount = enumerationResult?.GetQueryHitCount(ChartDirectoryScanBuilder.ImageGroupName) ?? 0UL,
            MovieQueryHitCount = enumerationResult?.GetQueryHitCount(ChartDirectoryScanBuilder.MovieGroupName) ?? 0UL,
            TextQueryHitCount = enumerationResult?.GetQueryHitCount(ChartDirectoryScanBuilder.TextGroupName) ?? 0UL,
            DirectoryQueryHitCount = enumerationResult?.GetQueryHitCount(RootFileEnumerationService.DirectoriesGroupName) ?? 0UL,
            ChartQueryMs = enumerationResult.GetMeasuredQueryMs(ChartDirectoryScanBuilder.ChartGroupName),
            AudioQueryMs = enumerationResult.GetMeasuredQueryMs(ChartDirectoryScanBuilder.AudioGroupName),
            ImageQueryMs = enumerationResult.GetMeasuredQueryMs(ChartDirectoryScanBuilder.ImageGroupName),
            MovieQueryMs = enumerationResult.GetMeasuredQueryMs(ChartDirectoryScanBuilder.MovieGroupName),
            TextQueryMs = enumerationResult.GetMeasuredQueryMs(ChartDirectoryScanBuilder.TextGroupName),
            DirectoryQueryMs = enumerationResult.GetMeasuredQueryMs(RootFileEnumerationService.DirectoriesGroupName),
            ChartDirectoryCount = (ulong)(scanResult.ChartDirectories?.Count ?? 0),
            AudioAssignedCount = (ulong)(enumerationResult?.GetPaths(ChartDirectoryScanBuilder.AudioGroupName)?.Count ?? 0),
            ImageAssignedCount = (ulong)(enumerationResult?.GetPaths(ChartDirectoryScanBuilder.ImageGroupName)?.Count ?? 0),
            MovieAssignedCount = (ulong)(enumerationResult?.GetPaths(ChartDirectoryScanBuilder.MovieGroupName)?.Count ?? 0),
            AudioResourceKeyHashCount = CountHashEntries(scanResult.AudioRelativePathHashesByChartDirectory),
            ImageResourceKeyHashCount = CountHashEntries(scanResult.ImageRelativePathHashesByChartDirectory),
            MovieResourceKeyHashCount = CountHashEntries(scanResult.MovieRelativePathHashesByChartDirectory),
            AudioResourceDirCount = (ulong)(scanResult.AudioRelativePathHashesByChartDirectory?.Count ?? 0),
            ImageResourceDirCount = (ulong)(scanResult.ImageRelativePathHashesByChartDirectory?.Count ?? 0),
            MovieResourceDirCount = (ulong)(scanResult.MovieRelativePathHashesByChartDirectory?.Count ?? 0),
            Result = scanResult,
            ResourceIndex = LibraryResourceIndex.CreateFromScanResult(scanResult)
        };
    }

    private static ulong CountHashEntries(Dictionary<string, uint[]> hashesByDirectory)
    {
        return (ulong)((hashesByDirectory ?? []).Values.Sum(hashes => hashes?.Length ?? 0));
    }

}
