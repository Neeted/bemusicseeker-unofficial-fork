using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>短命な入力snapshotから詳細の保存候補を集約し、ファイル差分と導入で同じ評価契約を使います。</summary>
internal sealed class ChartInfoInlineBuildService(
    ChartInfoBuildService chartInfoBuildService,
    int? batchSizeOverride = null,
    IReadOnlyDictionary<string, BeMusicSeeker.Models.ChartDetails> currentRowsBySha256 = null)
{
    // Shared inline chart_info builder for file diff and package install.
    // It consumes short-lived ChartFileSnapshot bytes and never keeps them in long-lived models.
    public const int DefaultBatchSize = 512;

    private readonly ChartInfoBuildService chartInfoBuildService = chartInfoBuildService ?? new ChartInfoBuildService();

    private readonly int batchSize = Math.Max(1, batchSizeOverride ?? DefaultBatchSize);

    private readonly IReadOnlyDictionary<string, BeMusicSeeker.Models.ChartDetails> preloadedCurrentRowsBySha256 = currentRowsBySha256;

    public int BatchSize => batchSize;

    /// <summary>読取り済みsnapshotを評価し、正常詳細と既知入力失敗だけを保存候補へ集約します。DB確定と必須公開は呼出元が担います。</summary>
    public ChartInfoInlineBuildResult BuildForSnapshots(
        BmsLibraryDbGateway dbGateway,
        IEnumerable<InlineChartSnapshotTarget> charts,
        IDictionary<string, BeMusicSeeker.Models.ChartParseFailure> currentFailures,
        Action<string> logInstallPerformance = null,
        Action<string> logInstallPerformanceWarn = null)
    {
        return BuildForSnapshots(
            dbGateway,
            charts,
            currentFailures,
            new Dictionary<string, ChartInfoBuildService.ChartInfoSnapshotBuildResult>(StringComparer.OrdinalIgnoreCase),
            logInstallPerformance,
            logInstallPerformanceWarn);
    }

    private ChartInfoInlineBuildResult BuildForSnapshots(
        BmsLibraryDbGateway dbGateway,
        IEnumerable<InlineChartSnapshotTarget> charts,
        IDictionary<string, BeMusicSeeker.Models.ChartParseFailure> currentFailures,
        IDictionary<string, ChartInfoBuildService.ChartInfoSnapshotBuildResult> evaluatedResults,
        Action<string> logInstallPerformance,
        Action<string> logInstallPerformanceWarn,
        Action<int, string> reportProcessedTargets = null)
    {
        var result = new ChartInfoInlineBuildResult();
        List<InlineChartSnapshotGroup> groups = GroupTargets(charts);
        foreach (List<InlineChartSnapshotGroup> batch in CreateBatches(groups, batchSize))
        {
            Dictionary<string, BeMusicSeeker.Models.ChartDetails> currentRows = LoadCurrentRows(
                dbGateway,
                batch
                    .Where(group => !evaluatedResults.ContainsKey(group.Identity))
                    .Select(group => group.Representative.Snapshot));
            var stopwatch = Stopwatch.StartNew();
            var inlineResults = new List<(ChartInfoBuildService.ChartInfoSnapshotBuildResult Result, bool Evaluated)>(batch.Count);
            foreach (InlineChartSnapshotGroup group in batch)
            {
                if (evaluatedResults.TryGetValue(
                    group.Identity,
                    out ChartInfoBuildService.ChartInfoSnapshotBuildResult evaluatedResult))
                {
                    inlineResults.Add((evaluatedResult, false));
                    reportProcessedTargets?.Invoke(group.Targets.Count, group.Representative.Snapshot.Path);
                    continue;
                }
                InlineChartSnapshotTarget target = group.Representative;
                string sha256 = target.Snapshot.Sha256;
                string md5 = target.Snapshot.Md5;
                currentRows.TryGetValue(sha256, out BeMusicSeeker.Models.ChartDetails currentRow);
                ChartInfoBuildService.ChartInfoSnapshotBuildResult inlineResult = chartInfoBuildService.EvaluateSnapshot(
                    target.Snapshot,
                    ChartInfoBuildTargetMapper.Create(target.Chart),
                    currentRow,
                    currentFailures != null
                        && !string.IsNullOrWhiteSpace(md5)
                        && currentFailures.ContainsKey(md5),
                    parseTimeout: null,
                    logInstallPerformance: logInstallPerformance,
                    logInstallPerformanceWarn: logInstallPerformanceWarn);
                evaluatedResults.Add(group.Identity, inlineResult);
                inlineResults.Add((inlineResult, true));
                reportProcessedTargets?.Invoke(group.Targets.Count, target.Snapshot.Path);
            }
            stopwatch.Stop();
            result.ParseMs += stopwatch.ElapsedMilliseconds;
            for (int index = 0; index < inlineResults.Count; index++)
            {
                (ChartInfoBuildService.ChartInfoSnapshotBuildResult inlineResult, bool evaluated) = inlineResults[index];
                InlineChartSnapshotGroup group = batch[index];
                if (evaluated)
                {
                    result.TargetCount++;
                    ApplyResult(result, inlineResult);
                }
                foreach (InlineChartSnapshotTarget target in group.Targets)
                {
                    result.StorageApplications.Add(new ChartInfoStorageApplication(
                        target.Chart,
                        target.Snapshot.Md5,
                        target.Snapshot.Sha256,
                        target.Snapshot.LastWriteTimeUtc,
                        inlineResult.Row));
                }
            }
        }
        return result;
    }

    /// <summary>配置済み譜面を読み、通常の独立入力取得失敗は今回だけ除外して正常対象の保存候補を作ります。捕捉したメモリ不足は即時終了します。</summary>
    /// <param name="progressWriter">実際の入力譜面数と評価済み数を導入操作へ渡す任意の通知先。同じ内容を再利用した譜面や読込み失敗も対象として数えます。</param>
    public ChartInfoInlineBuildResult BuildForExistingCharts(
        BmsLibraryDbGateway dbGateway,
        IEnumerable<ChartFile> charts,
        Action<string> logInstallPerformance = null,
        Action<string> logInstallPerformanceWarn = null,
        IPackageInstallProgressWriter progressWriter = null)
    {
        var total = new ChartInfoInlineBuildResult();
        List<ChartFile> targets = [.. (charts ?? []).Where(chart => chart != null && !string.IsNullOrWhiteSpace(chart.Path))];
        int processedCount = 0;
        Action<int, string> reportProcessedTargets = null;
        if (progressWriter != null && targets.Count > 0)
        {
            reportProcessedTargets = (count, path) =>
            {
                processedCount += count;
                progressWriter.TryWrite(new(PackageInstallProgressKind.Analyze, path, processedCount, targets.Count));
                if (processedCount == targets.Count)
                {
                    // 入力の評価後に詳細・digestと派生索引を確定します。
                    progressWriter.TryWrite(new(PackageInstallProgressKind.Apply, string.Empty, 0, 0));
                }
            };
            reportProcessedTargets(0, targets[0].Path);
        }
        var evaluatedResults = new Dictionary<string, ChartInfoBuildService.ChartInfoSnapshotBuildResult>(StringComparer.OrdinalIgnoreCase);
        foreach (List<ChartFile> batch in CreateBatches(targets, batchSize))
        {
            List<InlineChartSnapshotTarget> snapshots = [];
            foreach (ChartFile target in batch)
            {
                ChartFileSnapshot snapshot;
                try
                {
                    snapshot = ChartFileContentReader.ReadSnapshot(target.Path);
                }
                catch (OutOfMemoryException ex)
                {
                    Environment.FailFast("配置済み譜面の詳細入力取得中にメモリが不足しました。", ex);
                    throw;
                }
                catch (Exception ex)
                {
                    total.ReadFailedCount++;
                    ChartInfoBuildService.ReportDiagnosticBestEffort(logInstallPerformanceWarn,
                        () => "chart_info_inline read_failed path=" + QuoteLogValue(target.Path) + " exception=" + ex.GetType().Name + " message=" + QuoteLogValue(ex.Message));
                    reportProcessedTargets?.Invoke(1, target.Path);
                    continue;
                }
                snapshots.Add(InlineChartSnapshotTarget.FromChart(target, snapshot));
            }
            Dictionary<string, BeMusicSeeker.Models.ChartParseFailure> currentFailures = dbGateway?.LoadCurrentChartInfoParseFailuresByMd5(
                snapshots
                    .Where(snapshot => snapshot?.Snapshot != null)
                    .Select(snapshot => snapshot.Snapshot.Md5),
                chartInfoBuildService.CurrentParseTimeout)
                ?? new Dictionary<string, BeMusicSeeker.Models.ChartParseFailure>(StringComparer.OrdinalIgnoreCase);
            ChartInfoInlineBuildResult batchResult = BuildForSnapshots(
                dbGateway,
                snapshots,
                currentFailures,
                evaluatedResults,
                logInstallPerformance,
                logInstallPerformanceWarn,
                reportProcessedTargets);
            Add(total, batchResult);
        }
        return total;
    }

    internal static void ApplyResult(ChartInfoInlineBuildResult result, ChartInfoBuildService.ChartInfoSnapshotBuildResult inlineResult)
    {
        if (result == null || inlineResult == null)
        {
            return;
        }
        if (inlineResult.Row != null)
        {
            result.AppliedRows.Add(inlineResult.Row);
        }
        if (inlineResult.ShouldPersistRow && inlineResult.Row != null)
        {
            result.ChartInfoRows.Add(inlineResult.Row);
            result.SuccessCount++;
        }
        if (inlineResult.CurrentRowSkipped)
        {
            result.CurrentSkippedCount++;
        }
        if (inlineResult.SkippedPersistedFailure)
        {
            result.FailureSkippedCount++;
        }
        if (inlineResult.ParseFailed)
        {
            result.ParseFailedCount++;
        }
        if (inlineResult.ParseFailureRow != null)
        {
            result.ParseFailureRows.Add(inlineResult.ParseFailureRow);
            result.FailurePersistedCount++;
        }
        if (!string.IsNullOrWhiteSpace(inlineResult.ParseFailureDeleteMd5)
            && !result.ParseFailureDeleteMd5s.Contains(inlineResult.ParseFailureDeleteMd5, StringComparer.OrdinalIgnoreCase))
        {
            result.ParseFailureDeleteMd5s.Add(inlineResult.ParseFailureDeleteMd5);
            result.FailureClearedCount++;
        }
    }

    private static void Add(ChartInfoInlineBuildResult total, ChartInfoInlineBuildResult source)
    {
        if (total == null || source == null)
        {
            return;
        }
        total.ChartInfoRows.AddRange(source.ChartInfoRows);
        total.DigestChanges.AddRange(source.DigestChanges);
        total.AppliedRows.AddRange(source.AppliedRows);
        total.ParseFailureRows.AddRange(source.ParseFailureRows);
        total.StorageApplications.AddRange(source.StorageApplications);
        foreach (string md5 in source.ParseFailureDeleteMd5s)
        {
            if (!total.ParseFailureDeleteMd5s.Contains(md5, StringComparer.OrdinalIgnoreCase))
            {
                total.ParseFailureDeleteMd5s.Add(md5);
            }
        }
        total.TargetCount += source.TargetCount;
        total.SuccessCount += source.SuccessCount;
        total.CurrentSkippedCount += source.CurrentSkippedCount;
        total.FailureSkippedCount += source.FailureSkippedCount;
        total.ParseFailedCount += source.ParseFailedCount;
        total.FailurePersistedCount += source.FailurePersistedCount;
        total.FailureClearedCount += source.FailureClearedCount;
        total.ReadFailedCount += source.ReadFailedCount;
        total.ParseMs += source.ParseMs;
    }

    private Dictionary<string, BeMusicSeeker.Models.ChartDetails> LoadCurrentRows(BmsLibraryDbGateway dbGateway, IEnumerable<ChartFileSnapshot> snapshots)
    {
        var sha256s = new HashSet<string>(
            (snapshots ?? [])
                .Where(snapshot => snapshot != null && !string.IsNullOrWhiteSpace(snapshot.Sha256))
                .Select(snapshot => snapshot.Sha256),
            StringComparer.OrdinalIgnoreCase);
        if (sha256s.Count == 0)
        {
            return new Dictionary<string, BeMusicSeeker.Models.ChartDetails>(StringComparer.OrdinalIgnoreCase);
        }
        if (preloadedCurrentRowsBySha256 != null)
        {
            var rows = new Dictionary<string, BeMusicSeeker.Models.ChartDetails>(StringComparer.OrdinalIgnoreCase);
            foreach (string sha256 in sha256s)
            {
                if (preloadedCurrentRowsBySha256.TryGetValue(sha256, out BeMusicSeeker.Models.ChartDetails row)
                    && row != null)
                {
                    rows[sha256] = row;
                }
            }
            return rows;
        }
        return dbGateway == null
            ? new Dictionary<string, BeMusicSeeker.Models.ChartDetails>(StringComparer.OrdinalIgnoreCase)
            : dbGateway.LoadChartInfosBySha256(sha256s);
    }

    private static List<InlineChartSnapshotGroup> GroupTargets(IEnumerable<InlineChartSnapshotTarget> charts)
    {
        var groups = new List<InlineChartSnapshotGroup>();
        var groupsByIdentity = new Dictionary<string, InlineChartSnapshotGroup>(StringComparer.OrdinalIgnoreCase);
        foreach (InlineChartSnapshotTarget target in (charts ?? []).Where(item => item?.Snapshot != null && item.Chart != null))
        {
            string identity = target.Chart.Kind == ChartFileKind.Bms
                ? "bms-md5:" + (target.Snapshot.Md5 ?? string.Empty)
                : "bmson-sha256:" + (target.Snapshot.Sha256 ?? string.Empty);
            if (!groupsByIdentity.TryGetValue(identity, out InlineChartSnapshotGroup group))
            {
                group = new InlineChartSnapshotGroup(identity, target);
                groupsByIdentity.Add(identity, group);
                groups.Add(group);
            }
            group.Targets.Add(target);
        }
        return groups;
    }

    private static IEnumerable<List<T>> CreateBatches<T>(IEnumerable<T> source, int batchSize)
    {
        var batch = new List<T>(Math.Max(1, batchSize));
        foreach (T item in source ?? [])
        {
            batch.Add(item);
            if (batch.Count >= batchSize)
            {
                yield return batch;
                batch = new List<T>(Math.Max(1, batchSize));
            }
        }
        if (batch.Count > 0)
        {
            yield return batch;
        }
    }

    private static string QuoteLogValue(string value)
    {
        if (value == null)
        {
            return "\"\"";
        }
        string escaped = value
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("\r", " ")
            .Replace("\n", " ");
        return "\"" + escaped + "\"";
    }

}

/// <summary>
/// One actual-data evaluation and the storage owners that receive its committed result.
/// BMS groups use MD5 identity while BMSON groups use SHA-256 identity.
/// </summary>
internal sealed class InlineChartSnapshotGroup(string identity, InlineChartSnapshotTarget representative)
{
    internal string Identity { get; } = identity;

    internal InlineChartSnapshotTarget Representative { get; } = representative;

    internal List<InlineChartSnapshotTarget> Targets { get; } = [];
}

internal sealed class InlineChartSnapshotTarget
{
    private InlineChartSnapshotTarget(ChartFile chart, ChartFileSnapshot snapshot)
    {
        Chart = chart;
        Snapshot = snapshot;
    }

    public ChartFile Chart { get; }

    public ChartFileSnapshot Snapshot { get; }

    public static InlineChartSnapshotTarget FromChart(ChartFile chart, ChartFileSnapshot snapshot)
    {
        return chart == null || snapshot == null ? null : new InlineChartSnapshotTarget(chart, snapshot);
    }
}
