using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NLog;
using Ribbit.Logging;

namespace BeMusicSeeker.Models.Utils;

/// <summary>
/// Everythingの索引から、譜面・資源・テキストをまとめて調べます。
/// </summary>
/// <remarks>
/// 約800万件の資源を扱うため、全ファイルのパスを文字列にせず、照合値の索引を直接作ります。
/// 結果の <see cref="ChartScanResult"/> には資源の照合値を重複して持たせず、<see cref="ChartScanExecutionResult.ResourceIndex"/> だけで渡します。
/// 失敗した走査は部分結果を持ちません。
/// </remarks>
public class EverythingFileScanner : IChartFileScanner
{
    private static readonly Logger logger = NLogWrapper.GetLogger("InstallPerformance.EverythingScanner");

    private readonly EverythingClient everythingClient;

    internal EverythingFileScanner(EverythingClient everythingClient)
    {
        this.everythingClient = everythingClient ?? throw new ArgumentNullException(nameof(everythingClient));
    }

    public ChartScanExecutionResult Scan(
        IEnumerable<string> rootDirectories,
        IEnumerable<string> chartExtensions,
        bool verboseLog = false,
        bool includeTextSurface = true,
        bool includeDirectorySurface = false)
    {
        var rootValidation = new RootFileEnumerationResult();
        List<string> requestedRoots = [.. (rootDirectories ?? [])
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        List<string> roots = RootFileEnumerationService.NormalizeExecutionRoots(requestedRoots, rootValidation);
        string[] resolvedChartExtensions = ChartDirectoryScanBuilder.ResolveChartExtensions(chartExtensions);
        RootFileEnumerationService.LogSearchConditions(EverythingRootFileEnumerator.EverythingBackendName, roots,
            ChartDirectoryScanBuilder.CreateEnumerationGroups(resolvedChartExtensions,
                includeTextFiles: includeTextSurface, includeDirectoryMetadata: includeDirectorySurface));
        if (!rootValidation.IsComplete)
        {
            return Failed(RootFileEnumerationService.GetNonAuthoritativeReason(rootValidation));
        }
        if (roots.Count == 0)
        {
            return new ChartScanExecutionResult
            {
                ScanSource = ChartScanSource.Everything,
                BackendName = EverythingRootFileEnumerator.EverythingBackendName,
                Success = true,
                Result = new ChartScanResult()
            };
        }

        var stopwatch = Stopwatch.StartNew();
        EverythingSession session = everythingClient.CreateSession();
        ChartScanExecutionResult result;
        try
        {
            result = ScanFiles(session, [.. roots], resolvedChartExtensions, includeTextSurface);
        }
        catch (EverythingQueryException ex)
        {
            if (verboseLog)
            {
                logger.Info("everything_scan failed reason={0}", ex.Reason);
            }
            return Failed(ex.Reason);
        }
        if (includeDirectorySurface && !AttachDirectorySurface(session, result, roots, verboseLog, out string directoryFailureReason))
        {
            if (verboseLog)
            {
                logger.Info("everything_scan failed reason=directory_surface_failed detail={0}", directoryFailureReason);
            }
            return Failed("directory_surface_failed:" + directoryFailureReason);
        }
        result.ScanMs = stopwatch.ElapsedMilliseconds;
        if (verboseLog)
        {
            LogSuccess(result, requestedRoots.Count, roots.Count);
        }
        return result;
    }

    /// <summary>五つの検索を並列に実行し、譜面ディレクトリが決まった後に資源を割り当てて索引を作ります。</summary>
    private static ChartScanExecutionResult ScanFiles(EverythingSession session, string[] roots, string[] chartExtensions, bool includeTextSurface)
    {
        List<RootFileEnumerationEntry> charts = [];
        List<RootFileEnumerationEntry> texts = [];
        EverythingResourceNames[] resources = [new(), new(), new()];
        EverythingQuery chartQuery = CreateEntryQuery(roots, chartExtensions, charts);
        EverythingQuery[] resourceQueries =
        [
            CreateResourceQuery(roots, ChartDirectoryScanBuilder.AudioExtensions, resources[0]),
            CreateResourceQuery(roots, ChartDirectoryScanBuilder.ImageExtensions, resources[1]),
            CreateResourceQuery(roots, ChartDirectoryScanBuilder.MovieExtensions, resources[2])
        ];
        EverythingQuery textQuery = includeTextSurface ? CreateEntryQuery(roots, ChartDirectoryScanBuilder.TextExtensions, texts) : null;
        session.Execute([chartQuery, .. resourceQueries, .. (textQuery == null ? Array.Empty<EverythingQuery>() : [textQuery])]);

        var stopwatch = Stopwatch.StartNew();
        ChartScanResult scan = CreateScanResult(charts, texts);
        long buildResultMs = stopwatch.ElapsedMilliseconds;

        stopwatch.Restart();
        string[] directories = [.. scan.ChartDirectories];
        Array.Sort(directories, StringComparer.Ordinal);
        int processorCount = Environment.ProcessorCount;
        var ownerships = new EverythingResourceOwnership[resources.Length];
        for (int i = 0; i < resources.Length; i++)
        {
            ownerships[i] = EverythingResourceIndexBuilder.AssignOwners(directories, resources[i], Math.Max(1, processorCount - 1));
            resources[i].Clear();
        }
        long assignMs = stopwatch.ElapsedMilliseconds;

        // 件数の大半を占める音声へ並列度を割り当て、画像と動画は一つずつのスレッドで同時に作る。
        stopwatch.Restart();
        var reverseLookups = new Dictionary<uint, string[]>[resources.Length];
        Parallel.For(0, reverseLookups.Length, new ParallelOptions { MaxDegreeOfParallelism = processorCount },
            i => reverseLookups[i] = EverythingResourceIndexBuilder.BuildReverseLookup(
                directories, ownerships[i].Hashes, i == 0 ? Math.Max(1, processorCount - 3) : 1));
        long reverseIndexMs = stopwatch.ElapsedMilliseconds;

        (EverythingResourceOwnership audio, EverythingResourceOwnership image, EverythingResourceOwnership movie) = (ownerships[0], ownerships[1], ownerships[2]);
        ulong audioKeyCount = CountHashes(audio);
        ulong imageKeyCount = CountHashes(image);
        ulong movieKeyCount = CountHashes(movie);
        return new ChartScanExecutionResult
        {
            ScanSource = ChartScanSource.Everything,
            BackendName = EverythingRootFileEnumerator.EverythingBackendName,
            Success = true,
            Result = scan,
            ResourceIndex = LibraryResourceIndex.CreateFromCanonicalArrays(
                directories,
                audio.Hashes,
                image.Hashes,
                movie.Hashes,
                audio.SelfOwnedHashes,
                image.SelfOwnedHashes,
                movie.SelfOwnedHashes,
                reverseLookups[0],
                reverseLookups[1],
                reverseLookups[2]),
            BuildResultMs = buildResultMs,
            AssignMs = assignMs,
            ReverseIndexMs = reverseIndexMs,
            HashBuildMs = assignMs + reverseIndexMs,
            HashDirCount = (ulong)directories.Length,
            ChartDirectoryCount = (ulong)directories.Length,
            CategoryResourceKeyHashEntryCount = audioKeyCount + imageKeyCount + movieKeyCount,
            AudioResourceKeyHashCount = audioKeyCount,
            ImageResourceKeyHashCount = imageKeyCount,
            MovieResourceKeyHashCount = movieKeyCount,
            AudioResourceDirCount = CountNonEmptyDirectories(audio),
            ImageResourceDirCount = CountNonEmptyDirectories(image),
            MovieResourceDirCount = CountNonEmptyDirectories(movie),
            AudioAssignedCount = audio.AssignedCount,
            ImageAssignedCount = image.AssignedCount,
            MovieAssignedCount = movie.AssignedCount,
            ChartQueryHitCount = chartQuery.HitCount,
            AudioQueryHitCount = resourceQueries[0].HitCount,
            ImageQueryHitCount = resourceQueries[1].HitCount,
            MovieQueryHitCount = resourceQueries[2].HitCount,
            TextQueryHitCount = textQuery?.HitCount ?? 0uL,
            ChartQueryMs = chartQuery.ElapsedMs,
            AudioQueryMs = resourceQueries[0].ElapsedMs,
            ImageQueryMs = resourceQueries[1].ElapsedMs,
            MovieQueryMs = resourceQueries[2].ElapsedMs,
            TextQueryMs = textQuery?.ElapsedMs,
            ChartFirstResponseMs = chartQuery.FirstResponseMs,
            AudioFirstResponseMs = resourceQueries[0].FirstResponseMs,
            ImageFirstResponseMs = resourceQueries[1].FirstResponseMs,
            MovieFirstResponseMs = resourceQueries[2].FirstResponseMs,
            TextFirstResponseMs = textQuery?.FirstResponseMs
        };
    }

    private static EverythingQuery CreateEntryQuery(string[] roots, string[] extensions, List<RootFileEnumerationEntry> entries)
        => new(EverythingQueryBuilder.BuildFilesQuery(roots, extensions), folders: false, includeLastWriteTime: true,
            row => entries.Add(new RootFileEnumerationEntry(EverythingText.DecodeToString(row.Path), row.LastWriteTimeUtc)));

    private static EverythingQuery CreateResourceQuery(string[] roots, string[] extensions, EverythingResourceNames names)
        => new(EverythingQueryBuilder.BuildFilesQuery(roots, extensions), folders: false, includeLastWriteTime: false, names.Add);

    /// <summary>応答の順序は索引の状態で変わるため、パスの序数順に揃えてから公開集合を作ります。</summary>
    private static ChartScanResult CreateScanResult(List<RootFileEnumerationEntry> charts, List<RootFileEnumerationEntry> texts)
    {
        var scan = new ChartScanResult();
        charts.Sort(static (x, y) => string.CompareOrdinal(x.Path, y.Path));
        scan.ChartFilePaths.EnsureCapacity(charts.Count);
        scan.ChartFileEntriesByPath.EnsureCapacity(charts.Count);
        foreach (RootFileEnumerationEntry chart in charts)
        {
            scan.ChartFilePaths.Add(chart.Path);
            scan.ChartFileEntriesByPath[chart.Path] = chart;
            string directory = Path.GetDirectoryName(chart.Path);
            if (!string.IsNullOrEmpty(directory))
            {
                scan.ChartDirectories.Add(directory);
            }
        }
        texts.Sort(static (x, y) => string.CompareOrdinal(x.Path, y.Path));
        ChartDirectoryScanBuilder.AddDirectTextFileEntries(scan, texts);
        return scan;
    }

    private static ulong CountHashes(EverythingResourceOwnership ownership) => (ulong)ownership.Hashes.Sum(static hashes => (long)hashes.Length);

    private static ulong CountNonEmptyDirectories(EverythingResourceOwnership ownership) => (ulong)ownership.Hashes.Count(static hashes => hashes.Length > 0);

    private static ChartScanExecutionResult Failed(string reason) => new()
    {
        Success = false,
        IsComplete = false,
        ErrorReason = reason,
        IncompleteReason = reason
    };

    /// <summary>
    /// 同じ接続先へディレクトリを追加で照会します。照会が失敗したときだけ、管理側の列挙を一回使います。
    /// </summary>
    private static bool AttachDirectorySurface(
        EverythingSession session,
        ChartScanExecutionResult result,
        IReadOnlyList<string> roots,
        bool verboseLog,
        out string failureReason)
    {
        failureReason = null;
        RootFileEnumerationGroup[] groups = [new RootFileEnumerationGroup(RootFileEnumerationService.DirectoriesGroupName, [], includeDirectories: true)];
        RootFileEnumerationResult directoryResult = RootFileEnumerationService.SelectFallbackResult(
            EverythingRootFileEnumerator.EnumerateFiles(session, roots, groups),
            () => new FastRootFileEnumerator().EnumerateFiles(roots, groups, verboseLog));
        if (!RootFileEnumerationService.IsAuthoritativeComplete(directoryResult))
        {
            failureReason = RootFileEnumerationService.GetNonAuthoritativeReason(directoryResult);
            return false;
        }

        ChartDirectoryScanBuilder.AddDirectDirectoryEntries(
            result.Result,
            directoryResult.GetEntries(RootFileEnumerationService.DirectoriesGroupName));
        result.DirectoryQueryHitCount = directoryResult.GetQueryHitCount(RootFileEnumerationService.DirectoriesGroupName);
        result.DirectoryQueryMs = directoryResult.GetMeasuredQueryMs(RootFileEnumerationService.DirectoriesGroupName);
        if (verboseLog)
        {
            logger.Info("everything_scan directory_surface backend={0} roots={1} directories={2} queryHits={3} queryMs={4} enumerationMs={5}",
                directoryResult.BackendName,
                roots.Count,
                result.Result.DirectoryEntriesByPath.Count,
                result.DirectoryQueryHitCount,
                FormatMeasured(result.DirectoryQueryMs),
                FormatMeasured(directoryResult.MeasuredEnumerationMs));
        }
        return true;
    }

    private static void LogSuccess(ChartScanExecutionResult result, int requestedRootCount, int rootCount)
    {
        logger.Info("everything_scan success roots={0} requestedRoots={1} charts={2} dirs={3} totalMs={4} buildResultMs={5} assignMs={6} reverseIndexMs={7} chartQueryHits={8} audioQueryHits={9} imageQueryHits={10} movieQueryHits={11} textQueryHits={12} chartQueryMs={13} audioQueryMs={14} imageQueryMs={15} movieQueryMs={16} textQueryMs={17} chartFirstResponseMs={18} audioFirstResponseMs={19} imageFirstResponseMs={20} movieFirstResponseMs={21} textFirstResponseMs={22} audioAssignedCount={23} imageAssignedCount={24} movieAssignedCount={25} textFileEntries={26} folderInfoHits={27} textFileDirs={28} audioResourceKeyHashCount={29} imageResourceKeyHashCount={30} movieResourceKeyHashCount={31} audioResourceDirCount={32} imageResourceDirCount={33} movieResourceDirCount={34}",
            rootCount,
            requestedRootCount,
            result.Result.ChartFilePaths.Count,
            result.Result.ChartDirectories.Count,
            FormatMeasured(result.ScanMs),
            result.BuildResultMs,
            FormatMeasured(result.AssignMs),
            FormatMeasured(result.ReverseIndexMs),
            result.ChartQueryHitCount,
            result.AudioQueryHitCount,
            result.ImageQueryHitCount,
            result.MovieQueryHitCount,
            result.TextQueryHitCount,
            FormatMeasured(result.ChartQueryMs),
            FormatMeasured(result.AudioQueryMs),
            FormatMeasured(result.ImageQueryMs),
            FormatMeasured(result.MovieQueryMs),
            FormatMeasured(result.TextQueryMs),
            FormatMeasured(result.ChartFirstResponseMs),
            FormatMeasured(result.AudioFirstResponseMs),
            FormatMeasured(result.ImageFirstResponseMs),
            FormatMeasured(result.MovieFirstResponseMs),
            FormatMeasured(result.TextFirstResponseMs),
            result.AudioAssignedCount,
            result.ImageAssignedCount,
            result.MovieAssignedCount,
            result.Result.TextFileEntriesByPath.Count,
            result.Result.FolderInfoFilePaths.Count,
            result.Result.ChartDirectoriesWithTextFiles.Count,
            result.AudioResourceKeyHashCount,
            result.ImageResourceKeyHashCount,
            result.MovieResourceKeyHashCount,
            result.AudioResourceDirCount,
            result.ImageResourceDirCount,
            result.MovieResourceDirCount);
    }

    private static string FormatMeasured(long? milliseconds) => milliseconds?.ToString() ?? "not_measured";
}
