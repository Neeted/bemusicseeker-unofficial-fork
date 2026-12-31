using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models.Utils;
using Newtonsoft.Json;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>
/// 現在所持している譜面から chart_info と不足している chart_digest_map を構築します。
/// 行の削除は担わず、未所持譜面のメタデータを残せるようにしています。
/// </summary>
internal sealed class ChartInfoBuildService
{
    private const int DefaultCommitChunkSize = 10000;

    // 導入時の生成は、小規模な再現（12論理CPU）で4並列より増やすと完了がかえって遅くなったため、全件補完とは別の上限を使います。
    private const int DefaultMaxInlineWorkerDegree = 4;

    private static readonly TimeSpan DefaultParseTimeout = TimeSpan.FromSeconds(60.0);

    private const int MaxPersistedParseFailureMessageLength = 1024;

    private readonly Func<string, byte[]> readAllBytes;

    private readonly Func<byte[], string, string, string, TimeSpan, ChartInfoParser.ChartInfoParseResult> parseBytes;

    private readonly int? workerCountOverride;

    private readonly int? commitChunkSizeOverride;

    private readonly TimeSpan? parseTimeoutOverride;

    public ChartInfoBuildService()
        : this(LongPathFileSystem.ReadAllBytes, null, null, null)
    {
    }

    /// <summary>
    /// テストや検証で reader、worker 数の上限、chunk サイズ、timeout を指定できる backfill service を作成します。
    /// 本番では byte[] 読み取り reader と解析 worker を分けて動かします。
    /// </summary>
    /// <param name="readAllBytes">譜面ファイルを byte[] として読み取る関数。</param>
    /// <param name="workerCountOverride">解析 worker 数の上限。null の場合は CPU 数から自動決定します。導入時の生成の並列度にも使います。</param>
    /// <param name="commitChunkSizeOverride">DB 保存 chunk サイズ。null の場合は既定値を使います。</param>
    /// <param name="parseTimeoutOverride">1譜面あたりの解析 timeout。null の場合は既定値を使います。</param>
    /// <param name="parseBytes">実解析境界の関数。nullなら既存の詳細解析器を使い、検証時に内部故障とTask終端を確認できます。</param>
    internal ChartInfoBuildService(Func<string, byte[]> readAllBytes, int? workerCountOverride = null, int? commitChunkSizeOverride = null, TimeSpan? parseTimeoutOverride = null,
        Func<byte[], string, string, string, TimeSpan, ChartInfoParser.ChartInfoParseResult> parseBytes = null)
    {
        this.readAllBytes = readAllBytes ?? LongPathFileSystem.ReadAllBytes;
        this.parseBytes = parseBytes ?? ((bytes, path, md5, sha256, timeout) => ChartInfoParser.ParseBytesDetailed(
            bytes, path, md5, sha256, encodingName: null, timeout: timeout, retainChartString: false));
        this.workerCountOverride = workerCountOverride;
        this.commitChunkSizeOverride = commitChunkSizeOverride;
        this.parseTimeoutOverride = parseTimeoutOverride;
    }

    /// <summary>
    /// 不足または古い chart_info 行と、不足している BMS SHA-256 digest を構築します。
    /// ファイル読み取り reader は byte[] の取得だけを行い、hash 計算と chart_info 解析は worker 側で行います。
    /// 通常の独立入力故障はその対象だけ今回非採用にし、開始済み各段階の実終端まで待ちます。DB保存・必須公開の失敗は操作へ返します。
    /// </summary>
    /// <param name="dbGateway">song.db へのアクセス手段。</param>
    /// <param name="currentCharts">現在所持している譜面。</param>
    /// <param name="reportProgress">表示専用の進捗通知 callback。total, processed, currentPath を渡し、通常の通知失敗は処理を中断しません。</param>
    /// <param name="logInstallPerformance">性能ログ callback。</param>
    /// <param name="logInstallPerformanceWarn">解析を継続できない譜面を逐次 WARN 出力する callback。</param>
    /// <param name="storageCommitPublished">DB commit 成功後に canonical owner へ適用済みの publication facts を通知する callback。</param>
    /// <param name="existingRowsSnapshot">hydration 済みの chart_info index snapshot。full backfill 時の DB 全件再読込を避けるために使います。</param>
    /// <param name="inputCompleted">現在結果の確認、または保存と必要公開が済んだ入力だけをその時点で渡します。後続失敗でも確認済み証拠を失いません。</param>
    /// <returns>構築結果。</returns>
    public ChartInfoBackfillResult BackfillChartInfos(
        BmsLibraryDbGateway dbGateway,
        IEnumerable<ChartFile> currentCharts,
        Action<int, int, string> reportProgress = null,
        Action<string> logInstallPerformance = null,
        Action<string> logInstallPerformanceWarn = null,
        Action<ChartInfoStorageCommitPublication> storageCommitPublished = null,
        IReadOnlyDictionary<string, BeMusicSeeker.Models.ChartDetails> existingRowsSnapshot = null,
        Func<CatalogChartInfoStorageWriteRequest, CatalogChartInfoStorageWriteReceipt> chartInfoChunkWriter = null, bool subset = false,
        Action<IReadOnlyList<ChartFile>> inputCompleted = null)
    {
        return BackfillChartInfosCore(
            dbGateway,
            currentCharts,
            subset ? "subset" : "full",
            reportProgress,
            logInstallPerformance,
            logInstallPerformanceWarn,
            storageCommitPublished,
            existingRowsSnapshot,
            chartInfoChunkWriter, inputCompleted);
    }

    /// <summary>
    /// 呼出元が確定した現行情報に対して不変の譜面スナップショットを評価します。
    /// ファイル・DBへアクセスせず現行解析行を優先し、入力解析失敗・期限切れだけを永続失敗へ変換します。
    /// 未知の通常解析失敗は今回だけ非採用とし、恒久失敗行を作りません。
    /// 診断先の通常失敗は結果を変更せず、捕捉したメモリ不足は直ちにプロセスを終了します。
    /// </summary>
    internal ChartInfoSnapshotBuildResult EvaluateSnapshot(
        ChartFileSnapshot snapshot,
        ChartInfoBuildTarget target,
        BeMusicSeeker.Models.ChartDetails currentRow,
        bool hasCurrentParseFailure,
        TimeSpan? parseTimeout = null,
        Action<string> logInstallPerformance = null,
        Action<string> logInstallPerformanceWarn = null)
    {
        if (target == null)
        {
            throw new ArgumentNullException(nameof(target));
        }

        string md5 = string.IsNullOrWhiteSpace(snapshot?.Md5) ? target.Md5 : snapshot.Md5;
        string sha256 = string.IsNullOrWhiteSpace(snapshot?.Sha256) ? target.Sha256 : snapshot.Sha256;
        long byteCount = snapshot?.Length ?? 0L;
        TimeSpan resolvedParseTimeout = parseTimeout ?? ResolveParseTimeout();

        if (IsCurrentChartInfoRow(currentRow, md5))
        {
            return ChartInfoSnapshotBuildResult.CreateCurrentRowSkipped(currentRow, byteCount);
        }
        if (hasCurrentParseFailure)
        {
            return ChartInfoSnapshotBuildResult.CreateFailureSkipped(byteCount);
        }
        if (snapshot == null)
        {
            return ChartInfoSnapshotBuildResult.CreateUnavailable();
        }

        var stopwatch = Stopwatch.StartNew();
        ChartInfoParser.ChartInfoParseResult parseResult;
        try
        {
            // maintenance.encoding is for list/LR2 song display correction. chart_info must use
            // the parser's beatoraja-compatible default BMS decoding instead of that UI hint.
            parseResult = parseBytes(snapshot.Bytes, target.Path, md5, sha256, resolvedParseTimeout);
        }
        catch (OutOfMemoryException ex)
        {
            Environment.FailFast("詳細譜面解析中にメモリが不足しました。", ex);
            throw;
        }
        catch (JsonException ex) when (ex.InnerException is OutOfMemoryException)
        {
            Environment.FailFast("詳細譜面のJSON変換中にメモリが不足しました。", ex.InnerException);
            throw;
        }
        catch (Exception ex) when (ex is InvalidDataException or ChartInfoParser.ChartInfoParseTimeoutException
            || ex is JsonException jsonFailure && BmsonJsonParser.IsInputFailure(jsonFailure))
        {
            stopwatch.Stop();
            ReportDiagnosticBestEffort(logInstallPerformanceWarn, () => BuildParseFailureLogMessage(target, md5, sha256, ex));
            bool timeoutFailed = ex is ChartInfoParser.ChartInfoParseTimeoutException;
            BeMusicSeeker.Models.ChartParseFailure failureRow = string.IsNullOrWhiteSpace(md5)
                ? null
                : new BeMusicSeeker.Models.ChartParseFailure
                {
                    md5 = md5,
                    sha256 = sha256,
                    path = target.Path,
                    parser_version = BmsLibraryDbGateway.CurrentChartInfoParserVersion,
                    failure_kind = timeoutFailed ? "timeout" : "parse_failed",
                    exception_type = ex.GetType().Name,
                    message = NormalizePersistedParseFailureMessage(ex.Message),
                    parse_timeout_ms = timeoutFailed ? ResolveTimeoutMilliseconds(resolvedParseTimeout) : null,
                    updated_at = DateTime.UtcNow
                };
            return ChartInfoSnapshotBuildResult.CreateParseFailure(
                failureRow,
                timeoutFailed,
                stopwatch.ElapsedMilliseconds,
                byteCount);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            ReportDiagnosticBestEffort(logInstallPerformanceWarn, () => BuildParseFailureLogMessage(target, md5, sha256, ex, "internal_failed"));
            return ChartInfoSnapshotBuildResult.CreateParseFailure(null, false, stopwatch.ElapsedMilliseconds, byteCount);
        }
        stopwatch.Stop();
        LogParseDiagnostics(logInstallPerformance, target, md5, sha256, parseResult.Diagnostics);
        return ChartInfoSnapshotBuildResult.CreateSuccess(parseResult.Row, md5, stopwatch.ElapsedMilliseconds, byteCount);
    }

    private ChartInfoBackfillResult BackfillChartInfosCore(
        BmsLibraryDbGateway dbGateway,
        IEnumerable<ChartFile> currentCharts,
        string mode,
        Action<int, int, string> reportProgress,
        Action<string> logInstallPerformance,
        Action<string> logInstallPerformanceWarn,
        Action<ChartInfoStorageCommitPublication> storageCommitPublished,
        IReadOnlyDictionary<string, BeMusicSeeker.Models.ChartDetails> existingRowsSnapshot,
        Func<CatalogChartInfoStorageWriteRequest, CatalogChartInfoStorageWriteReceipt> chartInfoChunkWriter,
        Action<IReadOnlyList<ChartFile>> inputCompleted)
    {
        var result = new ChartInfoBackfillResult
        {
            Mode = string.IsNullOrWhiteSpace(mode) ? "full" : mode
        };
        if (dbGateway == null)
        {
            return result;
        }
        var stopwatchTotal = Stopwatch.StartNew();
        int commitChunkSize = ResolveCommitChunkSize();
        TimeSpan parseTimeout = ResolveParseTimeout();
        List<ChartFile> chartList = [.. (currentCharts ?? []).Where(chart => chart != null)];
        dbGateway.EnsureChartInfoBackfillSchema();
        var existingRowsStopwatch = Stopwatch.StartNew();
        string existingRowsSource;
        Dictionary<string, BeMusicSeeker.Models.ChartDetails> existingRows;
        if (existingRowsSnapshot != null)
        {
            existingRowsSource = "index";
            existingRows = new Dictionary<string, BeMusicSeeker.Models.ChartDetails>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, BeMusicSeeker.Models.ChartDetails> pair in existingRowsSnapshot)
            {
                if (!string.IsNullOrWhiteSpace(pair.Key) && pair.Value != null)
                {
                    existingRows[pair.Key] = pair.Value;
                }
            }
        }
        else
        {
            existingRowsSource = "db";
            existingRows = dbGateway.LoadChartInfoMap();
        }
        Dictionary<string, BeMusicSeeker.Models.ChartParseFailure> currentFailures = mode == "subset"
            ? dbGateway.LoadCurrentChartInfoParseFailuresByMd5(chartList.Select(chart => chart.Md5), parseTimeout)
            : dbGateway.LoadCurrentChartInfoParseFailureMap(parseTimeout);
        existingRowsStopwatch.Stop();
        string existingRowsLogValue = existingRows.Count.ToString();
        var targetBuildStopwatch = Stopwatch.StartNew();
        var confirmedInputs = new List<ChartFile>();
        List<ChartInfoBuildTarget> targets = BuildTargets(chartList, existingRows, currentFailures, result, confirmedInputs);
        if (confirmedInputs.Count > 0) { inputCompleted?.Invoke(confirmedInputs.AsReadOnly()); }
        targetBuildStopwatch.Stop();
        result.TargetCount = targets.Count;
        result.WorkerCount = ResolveWorkerCount(targets.Count);
        result.ReaderCount = ChartFileReadPipelinePolicy.ResolveReaderDegree(Environment.ProcessorCount, targets.Count);
        result.QueueCapacity = ChartFileReadPipelinePolicy.ResolveReadQueueCapacity(result.WorkerCount, result.ReaderCount);
        ReportProgressBestEffort(reportProgress, result.TargetCount, 0, string.Empty, logInstallPerformanceWarn);
        ReportDiagnosticBestEffort(logInstallPerformance, () => BuildStartLogMessage(result, existingRowsLogValue, existingRowsSource, existingRowsStopwatch.ElapsedMilliseconds, targetBuildStopwatch.ElapsedMilliseconds, commitChunkSize, parseTimeout, mode));
        if (targets.Count == 0)
        {
            stopwatchTotal.Stop();
            result.TotalMs = stopwatchTotal.ElapsedMilliseconds;
            ReportDiagnosticBestEffort(logInstallPerformance, () => BuildLogMessage(result));
            return result;
        }

        var queue = new BlockingCollection<QueuedChartBytes>(result.QueueCapacity);
        BlockingCollection<ChartInfoBuildItemResult> itemResults = [];
        BlockingCollection<ChartInfoCommitChunk> commitChunks = [];
        long readTicks = 0L;
        long parseTicks = 0L;
        long fileReadCount = 0L;
        long fileReadBytes = 0L;
        int[] processedCount = new int[1];

        Task commitWriter = BlockingPipelineStage.Start(delegate
        {
            ConsumeCommitChunks(
                commitChunks.GetConsumingEnumerable(),
                result,
                logInstallPerformance,
                logInstallPerformanceWarn,
                storageCommitPublished,
                chartInfoChunkWriter, inputCompleted);
        });

        Task resultCollector = BlockingPipelineStage.Start(delegate
        {
            try
            {
                ConsumeBuildResults(
                    itemResults.GetConsumingEnumerable(),
                    commitChunks,
                    result,
                    commitChunkSize,
                    logInstallPerformance,
                    reportProgress,
                    processedCount, inputCompleted);
            }
            finally
            {
                commitChunks.CompleteAdding();
            }
        });

        List<Task> workers = [.. Enumerable.Range(0, result.WorkerCount)
            .Select(_ => BlockingPipelineStage.Start(delegate
            {
                ExceptionDispatchInfo parseFailure = null;
                foreach (QueuedChartBytes item in queue.GetConsumingEnumerable())
                {
                    if (parseFailure != null)
                    {
                        // 全workerが停止してもreaderのbounded queue投入を待たせないよう、開始済み入力を排出します。
                        continue;
                    }
                    try
                    {
                        var parseStopwatch = Stopwatch.StartNew();
                        ChartInfoBuildItemResult itemResult = ParseQueuedItem(item, existingRows, currentFailures, logInstallPerformance, logInstallPerformanceWarn, parseTimeout);
                        parseStopwatch.Stop();
                        Interlocked.Add(ref parseTicks, parseStopwatch.ElapsedTicks);
                        itemResult.ParseMs = parseStopwatch.ElapsedMilliseconds;
                        itemResult.ByteCount = item.Bytes.LongLength;
                        itemResults.Add(itemResult);
                    }
                    catch (OutOfMemoryException ex)
                    {
                        Environment.FailFast("詳細譜面解析結果の受渡し中にメモリが不足しました。", ex);
                        throw;
                    }
                    catch (Exception ex)
                    {
                        parseFailure = ExceptionDispatchInfo.Capture(ex);
                        ReportDiagnosticBestEffort(logInstallPerformanceWarn,
                            () => BuildParseFailureLogMessage(item.Target, item.Target.Md5, item.Target.Sha256, ex, "internal_failed"));
                    }
                }
                parseFailure?.Throw();
            }))];

        int nextReadIndex = -1;
        Task[] readers = [.. Enumerable.Range(0, result.ReaderCount)
            .Select(_ => BlockingPipelineStage.Start(delegate
            {
                while (true)
                {
                    int targetIndex = Interlocked.Increment(ref nextReadIndex);
                    if (targetIndex >= targets.Count)
                    {
                        break;
                    }

                    ChartInfoBuildTarget target = targets[targetIndex];
                    byte[] bytes;
                    var readStopwatch = Stopwatch.StartNew();
                    try
                    {
                        bytes = readAllBytes(target.Path);
                    }
                    catch (OutOfMemoryException ex)
                    {
                        Environment.FailFast("詳細譜面の読取り中にメモリが不足しました。", ex);
                        throw;
                    }
                    catch (Exception ex)
                    {
                        ReportDiagnosticBestEffort(logInstallPerformanceWarn, () => BuildReadFailureLogMessage(target, ex));
                        itemResults.Add(ChartInfoBuildItemResult.CreateReadFailed(target));
                        continue;
                    }
                    readStopwatch.Stop();
                    Interlocked.Add(ref readTicks, readStopwatch.ElapsedTicks);
                    Interlocked.Increment(ref fileReadCount);
                    Interlocked.Add(ref fileReadBytes, bytes?.LongLength ?? 0L);
                    // queue基盤の故障を入力の取得失敗として読み替えません。
                    queue.Add(new QueuedChartBytes(target, bytes));
                }
            }))];

        Exception readerException = null;
        try
        {
            Task.WaitAll(readers);
        }
        catch (OutOfMemoryException ex)
        {
            Environment.FailFast("詳細譜面readerの終端待機中にメモリが不足しました。", ex);
            throw;
        }
        catch (Exception ex)
        {
            readerException = ex;
        }
        finally
        {
            queue.CompleteAdding();
        }
        Exception workerException = null;
        try
        {
            Task.WaitAll([.. workers]);
        }
        catch (OutOfMemoryException ex)
        {
            Environment.FailFast("詳細譜面workerの終端待機中にメモリが不足しました。", ex);
            throw;
        }
        catch (Exception ex)
        {
            workerException = ex;
        }
        finally
        {
            itemResults.CompleteAdding();
        }
        Exception pipelineException = null;
        try
        {
            resultCollector.Wait();
        }
        catch (OutOfMemoryException ex)
        {
            Environment.FailFast("詳細譜面結果集約の終端待機中にメモリが不足しました。", ex);
            throw;
        }
        catch (Exception ex)
        {
            pipelineException = ex;
            ReportPipelineFailuresBestEffort(logInstallPerformanceWarn, "result_collection", ex);
        }
        try
        {
            commitWriter.Wait();
        }
        catch (OutOfMemoryException ex)
        {
            Environment.FailFast("詳細譜面writerの終端待機中にメモリが不足しました。", ex);
            throw;
        }
        catch (Exception ex)
        {
            pipelineException ??= ex;
            ReportPipelineFailuresBestEffort(logInstallPerformanceWarn, "commit_writer", ex);
        }
        if (workerException != null)
        {
            ExceptionDispatchInfo.Capture(workerException).Throw();
        }
        if (readerException != null)
        {
            ExceptionDispatchInfo.Capture(readerException).Throw();
        }
        if (pipelineException != null)
        {
            ExceptionDispatchInfo.Capture(pipelineException).Throw();
        }

        result.ProcessedCount = Volatile.Read(ref processedCount[0]);
        result.FileReadCount = (int)Math.Min(int.MaxValue, Volatile.Read(ref fileReadCount));
        result.FileReadBytes = Volatile.Read(ref fileReadBytes);
        result.ReadMs = TicksToMilliseconds(readTicks);
        result.ParseMs = TicksToMilliseconds(parseTicks);
        result.ComputeMs = result.ReadMs + result.ParseMs;
        stopwatchTotal.Stop();
        result.TotalMs = stopwatchTotal.ElapsedMilliseconds;
        ReportDiagnosticBestEffort(logInstallPerformance, () => BuildLogMessage(result));
        return result;
    }

    private ChartInfoBuildItemResult ParseQueuedItem(
        QueuedChartBytes item,
        IDictionary<string, BeMusicSeeker.Models.ChartDetails> existingRows,
        IDictionary<string, BeMusicSeeker.Models.ChartParseFailure> currentFailures,
        Action<string> logInstallPerformance,
        Action<string> logInstallPerformanceWarn,
        TimeSpan parseTimeout)
    {
        ChartInfoBuildTarget target = item.Target;
        string md5 = target.Md5;
        string sha256 = target.Sha256;
        try
        {
            // 詳細解析に必要なMD5の計算に失敗しても、取得済みSHA-256の保存候補を保ちます。
            if (string.IsNullOrWhiteSpace(sha256)) { sha256 = ComputeHash(item.Bytes, SHA256.Create()); }
            if (string.IsNullOrWhiteSpace(md5)) { md5 = ComputeHash(item.Bytes, MD5.Create()); }
        }
        catch (OutOfMemoryException ex)
        {
            Environment.FailFast("詳細譜面のハッシュ計算中にメモリが不足しました。", ex);
            throw;
        }
        catch (Exception ex)
        {
            ReportDiagnosticBestEffort(logInstallPerformanceWarn, () => BuildParseFailureLogMessage(target, md5, sha256, ex, "hash_failed"));
            return new ChartInfoBuildItemResult(target, sha256, null, reusedExistingRow: false, parseFailed: true);
        }
        BeMusicSeeker.Models.ChartDetails currentRow = null;
        existingRows?.TryGetValue(sha256, out currentRow);
        var snapshot = new ChartFileSnapshot(target.Path, item.Bytes, DateTime.MinValue, md5, sha256);
        ChartInfoSnapshotBuildResult snapshotResult = EvaluateSnapshot(
            snapshot,
            target,
            currentRow,
            IsCurrentParseFailure(currentFailures, md5),
            parseTimeout,
            logInstallPerformance,
            logInstallPerformanceWarn);
        return new ChartInfoBuildItemResult(
            target,
            sha256,
            snapshotResult.Row,
            reusedExistingRow: snapshotResult.CurrentRowSkipped,
            parseFailed: snapshotResult.ParseFailed,
            timeoutFailed: snapshotResult.TimeoutFailed,
            skippedPersistedFailure: snapshotResult.SkippedPersistedFailure,
            parseFailureRow: snapshotResult.ParseFailureRow,
            parseFailureDeleteMd5: snapshotResult.ParseFailureDeleteMd5);
    }

    private static void ConsumeBuildResults(
        IEnumerable<ChartInfoBuildItemResult> itemResults,
        BlockingCollection<ChartInfoCommitChunk> commitChunks,
        ChartInfoBackfillResult result,
        int commitChunkSize,
        Action<string> logInstallPerformance,
        Action<int, int, string> reportProgress,
        int[] processedCount,
        Action<IReadOnlyList<ChartFile>> inputCompleted)
    {
        var commitBuffer = new ChartInfoCommitBuffer();
        List<long> parseDurations = [];
        List<SlowParseRecord> slowParseRecords = [];
        int parseSucceededCount = 0;
        foreach (ChartInfoBuildItemResult itemResult in itemResults)
        {
            ApplyBuildResult(itemResult, result, commitBuffer, parseDurations, slowParseRecords, ref parseSucceededCount);
            int processed = Interlocked.Increment(ref processedCount[0]);
            result.ProcessedCount = processed;
            ReportProgressBestEffort(reportProgress, result.TargetCount, processed, itemResult.Target?.Path ?? string.Empty, logInstallPerformance);
            if (commitBuffer.TargetCount >= commitChunkSize)
            {
                EnqueueCommitBuffer(commitChunks, commitBuffer, inputCompleted);
            }
        }
        EnqueueCommitBuffer(commitChunks, commitBuffer, inputCompleted);
        ApplyParseMetrics(result, parseDurations);
        ReportDiagnosticBestEffort(logInstallPerformance, () => BuildParseDoneLogMessage(result, parseSucceededCount));
        LogSlowParseRecords(logInstallPerformance, slowParseRecords);
    }

    private static void ApplyBuildResult(
        ChartInfoBuildItemResult itemResult,
        ChartInfoBackfillResult result,
        ChartInfoCommitBuffer commitBuffer,
        ICollection<long> parseDurations,
        ICollection<SlowParseRecord> slowParseRecords,
        ref int parseSucceededCount)
    {
        commitBuffer.TargetCount++;
        if (!itemResult.ReadFailed)
        {
            parseDurations.Add(itemResult.ParseMs);
            AddSlowParseRecord(slowParseRecords, itemResult);
        }
        if (itemResult.ReadFailed)
        {
            result.ReadFailedCount++;
            result.FailedCount++;
            if (itemResult.Target != null && itemResult.Target.NeedsDigest)
            {
                result.DigestFailedCount += itemResult.Target.MissingDigestOwnerCount;
            }
            if (itemResult.Target != null)
            {
                result.FailedPaths.Add(itemResult.Target.Path);
            }
            return;
        }
        if (itemResult.DigestSucceeded)
        {
            commitBuffer.AddDigest(itemResult.Target, itemResult.Sha256);
        }
        else if (itemResult.Target.NeedsDigest)
        {
            result.DigestFailedCount += itemResult.Target.MissingDigestOwnerCount;
        }
        if (itemResult.SkippedPersistedFailure)
        {
            result.FailureSkippedCount += itemResult.Target?.OwnerCount ?? 1;
            if (!itemResult.Target.NeedsDigest || itemResult.DigestSucceeded)
            {
                commitBuffer.CompletedInputs.AddRange(itemResult.Target.CreateCompletedInputs(itemResult.Sha256));
            }
            return;
        }
        if (itemResult.Row != null)
        {
            parseSucceededCount++;
            if (!itemResult.ReusedExistingRow)
            {
                commitBuffer.AddChartInfoRow(itemResult.Row);
            }
            commitBuffer.AddChartInfoApplication(itemResult.Target, itemResult.Row);
            commitBuffer.AddParseFailureDelete(itemResult.ParseFailureDeleteMd5);
            if (!itemResult.Target.NeedsDigest || itemResult.DigestSucceeded)
            {
                commitBuffer.CompletedInputs.AddRange(itemResult.Target.CreateCompletedInputs(itemResult.Sha256));
            }
        }
        if (itemResult.ParseFailed)
        {
            result.ParseFailedCount++;
            result.FailedCount++;
            if (itemResult.TimeoutFailed)
            {
                result.TimeoutFailedCount++;
            }
            commitBuffer.AddParseFailure(itemResult);
            if (itemResult.ParseFailureRow != null && (!itemResult.Target.NeedsDigest || itemResult.DigestSucceeded))
            {
                commitBuffer.CompletedInputs.AddRange(itemResult.Target.CreateCompletedInputs(itemResult.Sha256));
            }
            result.FailedPaths.Add(itemResult.Target.Path);
        }
    }

    private static void EnqueueCommitBuffer(
        BlockingCollection<ChartInfoCommitChunk> commitChunks,
        ChartInfoCommitBuffer commitBuffer,
        Action<IReadOnlyList<ChartFile>> inputCompleted)
    {
        if (!commitBuffer.HasPendingDbRows)
        {
            if (commitBuffer.CompletedInputs.Count > 0) { inputCompleted?.Invoke(commitBuffer.CompletedInputs.ToArray()); }
            commitBuffer.Clear();
            return;
        }
        commitChunks.Add(commitBuffer.ToChunk());
        commitBuffer.Clear();
    }

    private static void ConsumeCommitChunks(
        IEnumerable<ChartInfoCommitChunk> commitChunks,
        ChartInfoBackfillResult result,
        Action<string> logInstallPerformance,
        Action<string> logInstallPerformanceWarn,
        Action<ChartInfoStorageCommitPublication> storageCommitPublished,
        Func<CatalogChartInfoStorageWriteRequest, CatalogChartInfoStorageWriteReceipt> chartInfoChunkWriter,
        Action<IReadOnlyList<ChartFile>> inputCompleted)
    {
        foreach (ChartInfoCommitChunk chunk in commitChunks)
        {
            FlushCommitChunk(chunk, result, logInstallPerformance, logInstallPerformanceWarn, storageCommitPublished, chartInfoChunkWriter, inputCompleted);
        }
    }

    private static void FlushCommitChunk(
        ChartInfoCommitChunk commitChunk,
        ChartInfoBackfillResult result,
        Action<string> logInstallPerformance,
        Action<string> logInstallPerformanceWarn,
        Action<ChartInfoStorageCommitPublication> storageCommitPublished,
        Func<CatalogChartInfoStorageWriteRequest, CatalogChartInfoStorageWriteReceipt> chartInfoChunkWriter,
        Action<IReadOnlyList<ChartFile>> inputCompleted)
    {
        int chunkNumber = result.CommitChunks + 1;
        ReportDiagnosticBestEffort(logInstallPerformance, () => BuildCommitStartLogMessage(chunkNumber, commitChunk));
        var stopwatch = Stopwatch.StartNew();
        CatalogChartInfoStorageWriteReceipt receipt = null;
        try
        {
            if (chartInfoChunkWriter == null)
            {
                throw new InvalidOperationException("Chart-info backfill requires a catalog mutation writer.");
            }
            List<Lr2ChartInfoSongProjection> songProjections = [.. commitChunk.ChartInfoApplications
                .SelectMany(application => application.Target.CreateBmsChartInfoSongProjections(application.Row))];
            var request = new CatalogChartInfoStorageWriteRequest(
                charts: [],
                new CatalogChartInfoWriteRequest(
                    commitChunk.DigestEntries,
                    commitChunk.ChartInfoRows,
                    commitChunk.ParseFailureRows,
                    commitChunk.ParseFailureDeleteMd5s),
                songProjections);
            receipt = chartInfoChunkWriter(request);
            if (request.HasChanges && receipt?.Applied != true)
            {
                throw new InvalidOperationException("Chart-info backfill persistence returned no receipt.");
            }
        }
        catch (OutOfMemoryException ex)
        {
            Environment.FailFast("詳細譜面保存要求の作成・確定中にメモリが不足しました。", ex);
            throw;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            ReportDiagnosticBestEffort(logInstallPerformanceWarn, () => BuildCommitFailureLogMessage(chunkNumber, commitChunk, stopwatch.ElapsedMilliseconds, ex));
            throw;
        }
        stopwatch.Stop();
        result.CommitChunks++;
        result.DbCommitMs += stopwatch.ElapsedMilliseconds;
        result.DbCommitMaxChunkMs = Math.Max(result.DbCommitMaxChunkMs, stopwatch.ElapsedMilliseconds);
        Lr2ChartInfoSongProjectionWriteResult songProjectionResult =
            receipt?.ChartInfoSongProjections ?? Lr2ChartInfoSongProjectionWriteResult.Empty;
        result.SongProjectionRequestedCount += songProjectionResult.RequestedCount;
        result.SongProjectionMatchedCount += songProjectionResult.MatchedCount;
        result.SongProjectionChangedCount += songProjectionResult.ChangedCount;
        result.SongProjectionMissingCount += songProjectionResult.MissingCount;
        foreach (Lr2ChartInfoSongProjection missing in songProjectionResult.MissingProjections)
        {
            if (result.SongProjectionMissingPaths.Count >= 10)
            {
                break;
            }
            result.SongProjectionMissingPaths.Add(missing.Path);
        }
        if (songProjectionResult.MissingCount > 0)
        {
            ReportDiagnosticBestEffort(logInstallPerformanceWarn, () => BuildSongProjectionMissingLogMessage(chunkNumber, songProjectionResult));
        }
        HashSet<Lr2ChartInfoSongProjectionIdentity> matchedSongProjectionIdentities = [.. songProjectionResult
            .MatchedProjections
            .Select(projection => projection.Identity)];
        var committedDigestChanges = new List<LibraryChartDigestChange>();
        foreach (PendingDigestApplication application in commitChunk.DigestApplications)
        {
            result.DigestBackfilledCount += application.Target.CreateDigestChanges(application.Sha256, committedDigestChanges);
        }
        result.DigestChanges.AddRange(committedDigestChanges);
        var committedChartValues = new List<ChartFile>();
        foreach (PendingChartInfoApplication application in commitChunk.ChartInfoApplications)
        {
            committedChartValues.AddRange(application.Target.CreateCommittedChartInfoValues(application.Row, matchedSongProjectionIdentities));
            result.BackfilledCount++;
        }
        BeMusicSeeker.Models.ChartDetails[] committedRows = [.. commitChunk.ChartInfoApplications
            .Select(application => application.Row)
            .Where(row => row != null)
            .GroupBy(row => row.sha256, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())];
        bool parseFailureChanged = commitChunk.ParseFailureRows.Count > 0
            || commitChunk.ParseFailureDeleteMd5s.Count > 0;
        if (committedDigestChanges.Count > 0 || committedRows.Length > 0 || parseFailureChanged)
        {
            storageCommitPublished?.Invoke(new ChartInfoStorageCommitPublication(
                committedDigestChanges,
                committedRows,
                parseFailureChanged, committedChartValues,
                commitChunk.ParseFailureRows.Select(value => value.md5).Concat(commitChunk.ParseFailureDeleteMd5s)));
        }
        result.FailurePersistedCount += commitChunk.ParseFailureRows.Count;
        result.FailureClearedCount += commitChunk.ParseFailureDeleteMd5s.Count;
        if (commitChunk.CompletedInputs.Count > 0) { inputCompleted?.Invoke(commitChunk.CompletedInputs); }
        ReportDiagnosticBestEffort(logInstallPerformance, () => BuildCommitDoneLogMessage(chunkNumber, commitChunk, stopwatch.ElapsedMilliseconds));
    }

    private static void ApplyParseMetrics(ChartInfoBackfillResult result, List<long> parseDurations)
    {
        if (parseDurations.Count == 0)
        {
            return;
        }
        parseDurations.Sort();
        result.ParseAvgMs = (long)parseDurations.Average();
        result.ParseMaxMs = parseDurations[parseDurations.Count - 1];
        int p95Index = Math.Min(parseDurations.Count - 1, Math.Max(0, (int)Math.Ceiling(parseDurations.Count * 0.95) - 1));
        result.ParseP95Ms = parseDurations[p95Index];
    }

    private static void AddSlowParseRecord(ICollection<SlowParseRecord> slowParseRecords, ChartInfoBuildItemResult itemResult)
    {
        slowParseRecords.Add(new SlowParseRecord(
            itemResult.ParseMs,
            itemResult.Status,
            itemResult.ByteCount,
            itemResult.Target?.Path,
            itemResult.Target?.Md5,
            itemResult.Sha256));
    }

    private static void LogSlowParseRecords(Action<string> logInstallPerformance, IEnumerable<SlowParseRecord> slowParseRecords)
    {
        if (logInstallPerformance == null)
        {
            return;
        }
        int rank = 1;
        foreach (SlowParseRecord record in slowParseRecords
            .OrderByDescending(item => item.ElapsedMs)
            .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
            .Take(10))
        {
            ReportDiagnosticBestEffort(logInstallPerformance, () => "chart_info_backfill slow_parse_top"
                + " rank=" + rank
                + " elapsedMs=" + record.ElapsedMs
                + " status=" + record.Status
                + " bytes=" + record.ByteCount
                + " path=" + QuoteLogValue(record.Path)
                + " md5=" + QuoteLogValue(record.Md5)
                + " sha256=" + QuoteLogValue(record.Sha256));
            rank++;
        }
    }

    private static void LogParseDiagnostics(
        Action<string> logInstallPerformance,
        ChartInfoBuildTarget target,
        string md5,
        string sha256,
        IEnumerable<ChartInfoParser.ChartInfoParseDiagnostic> diagnostics)
    {
        if (logInstallPerformance == null || diagnostics == null)
        {
            return;
        }
        foreach (ChartInfoParser.ChartInfoParseDiagnostic diagnostic in diagnostics)
        {
            if (!string.Equals(diagnostic?.Code, "BMS_JAVA_INT_TIME_WRAP", StringComparison.Ordinal))
            {
                continue;
            }
            ReportDiagnosticBestEffort(logInstallPerformance, () => BuildParseDiagnosticLogMessage(target, md5, sha256, diagnostic));
        }
    }

    /// <summary>表示専用の進捗通知の通常故障で入力集約・必須保存・終端待機を中断しません。</summary>
    private static void ReportProgressBestEffort(Action<int, int, string> report, int total, int processed, string path, Action<string> diagnostic)
    {
        if (report == null) { return; }
        try
        {
            report(total, processed, path);
        }
        catch (OutOfMemoryException ex)
        {
            Environment.FailFast("詳細譜面の進捗通知中にメモリが不足しました。", ex);
            throw;
        }
        catch (Exception ex)
        {
            ReportDiagnosticBestEffort(diagnostic, () => "chart_info_backfill progress_failed exception=" + ex.GetType().Name);
        }
    }

    /// <summary>詳細譜面の任意診断を生成・通知し、通常故障から入力結果と必須処理を保護します。捕捉したメモリ不足は即時終了します。</summary>
    internal static void ReportDiagnosticBestEffort(Action<string> report, Func<string> createMessage)
    {
        if (report == null)
        {
            return;
        }
        try
        {
            report(createMessage());
        }
        catch (OutOfMemoryException ex)
        {
            Environment.FailFast("詳細譜面の診断中にメモリが不足しました。", ex);
            throw;
        }
        catch (Exception)
        {
            // 診断だけの失敗は解析結果・保存・必須公開を変更せず、この境界で終えます。
        }
    }

    private static void ReportPipelineFailuresBestEffort(Action<string> report, string phase, Exception failure)
    {
        IEnumerable<Exception> causes = failure is AggregateException aggregate
            ? aggregate.Flatten().InnerExceptions
            : [failure];
        foreach (Exception cause in causes)
        {
            ReportDiagnosticBestEffort(report, () => "chart_info_backfill pipeline_failed phase=" + phase
                + " exception=" + QuoteLogValue(cause.GetType().Name)
                + " message=" + QuoteLogValue(cause.Message));
        }
    }

    private List<ChartInfoBuildTarget> BuildTargets(
        IEnumerable<ChartFile> currentCharts,
        IDictionary<string, BeMusicSeeker.Models.ChartDetails> existingRows,
        IDictionary<string, BeMusicSeeker.Models.ChartParseFailure> currentFailures,
        ChartInfoBackfillResult result,
        ICollection<ChartFile> confirmedInputs)
    {
        var targets = new Dictionary<string, ChartInfoBuildTarget>(StringComparer.OrdinalIgnoreCase);
        foreach (ChartFile chart in currentCharts ?? [])
        {
            if (chart == null || string.IsNullOrWhiteSpace(chart.Path))
            {
                if (chart != null) { confirmedInputs.Add(chart); }
                continue;
            }
            BeMusicSeeker.Models.ChartDetails currentRow = null;
            if (!string.IsNullOrWhiteSpace(chart.Sha256))
            {
                existingRows?.TryGetValue(chart.Sha256, out currentRow);
            }
            ChartInfoSnapshotBuildResult currentness = EvaluateSnapshot(
                null,
                ChartInfoBuildTargetMapper.Create(chart),
                currentRow,
                IsCurrentParseFailure(currentFailures, chart.Md5));
            if (currentness.CurrentRowSkipped)
            {
                result.CurrentRowSkippedCount++;
                confirmedInputs.Add(chart);
                continue;
            }
            if (ChartInfoBuildTargetMapper.ShouldSkipBackfillTarget(chart))
            {
                confirmedInputs.Add(chart);
                continue;
            }
            if (currentness.SkippedPersistedFailure)
            {
                result.FailureSkippedCount++;
                confirmedInputs.Add(chart);
                continue;
            }
            string key = ChartInfoBuildTargetMapper.BuildKey(chart);
            if (!targets.TryGetValue(key, out ChartInfoBuildTarget target))
            {
                target = ChartInfoBuildTargetMapper.Create(chart);
                targets[key] = target;
            }
            else
            {
                target.AddChart(chart);
            }
            if (ChartInfoBuildTargetMapper.IsDigestBackfillTarget(chart))
            {
                result.DigestTargetCount++;
            }
        }
        return [.. targets.Values];
    }

    private static bool IsCurrentChartInfoRow(BeMusicSeeker.Models.ChartDetails row, string md5)
    {
        return row != null
            && row.parser_version >= BmsLibraryDbGateway.CurrentChartInfoParserVersion
            && (string.IsNullOrWhiteSpace(md5)
                || string.IsNullOrWhiteSpace(row.md5)
                || string.Equals(md5, row.md5, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsCurrentParseFailure(IDictionary<string, BeMusicSeeker.Models.ChartParseFailure> currentFailures, string md5)
    {
        return currentFailures != null
            && !string.IsNullOrWhiteSpace(md5)
            && currentFailures.ContainsKey(md5);
    }

    private int ResolveWorkerCount(int targetCount)
    {
        int limit = Math.Max(1, workerCountOverride ?? (Environment.ProcessorCount - 1));
        // 対象がない場合の診断には、従来どおり設定上の並列度を残します。
        return targetCount == 0 ? limit : Math.Min(limit, targetCount);
    }

    /// <summary>導入時の生成で、譜面の評価に使う並列度の上限を返します。明示したワーカー数があればそれを優先します。</summary>
    internal int ResolveInlineWorkerDegree()
    {
        return workerCountOverride is int degree
            ? Math.Max(1, degree)
            : ChartFileReadPipelinePolicy.ResolveCpuWorkerDegree(Environment.ProcessorCount, DefaultMaxInlineWorkerDegree);
    }

    private int ResolveCommitChunkSize()
    {
        if (commitChunkSizeOverride.HasValue)
        {
            return Math.Max(1, commitChunkSizeOverride.Value);
        }
        return DefaultCommitChunkSize;
    }

    private TimeSpan ResolveParseTimeout()
    {
        return parseTimeoutOverride ?? DefaultParseTimeout;
    }

    internal TimeSpan CurrentParseTimeout => ResolveParseTimeout();

    private static long TicksToMilliseconds(long ticks)
    {
        return (long)(ticks * 1000.0 / Stopwatch.Frequency);
    }

    private static string ComputeHash(byte[] bytes, HashAlgorithm algorithm)
    {
        using (algorithm)
        {
            byte[] hash = algorithm.ComputeHash(bytes ?? []);
            var builder = new StringBuilder(hash.Length * 2);
            foreach (byte value in hash)
            {
                builder.Append(value.ToString("x2"));
            }
            return builder.ToString();
        }
    }

    private static string BuildLogMessage(ChartInfoBackfillResult result)
    {
        return "chart_info_backfill total=" + result.TargetCount
            + " mode=" + (string.IsNullOrWhiteSpace(result.Mode) ? "full" : result.Mode)
            + " success=" + result.BackfilledCount
            + " failed=" + result.FailedCount
            + " digestBackfilled=" + result.DigestBackfilledCount
            + " infoBackfilled=" + result.BackfilledCount
            + " readFailed=" + result.ReadFailedCount
            + " parseFailed=" + result.ParseFailedCount
            + " timeoutFailed=" + result.TimeoutFailedCount
            + " currentRowSkipped=" + result.CurrentRowSkippedCount
            + " failureSkipped=" + result.FailureSkippedCount
            + " parseFailureSkipped=" + result.FailureSkippedCount
            + " failurePersisted=" + result.FailurePersistedCount
            + " failureCleared=" + result.FailureClearedCount
            + " songProjectionRequested=" + result.SongProjectionRequestedCount
            + " songProjectionMatched=" + result.SongProjectionMatchedCount
            + " songProjectionChanged=" + result.SongProjectionChangedCount
            + " songProjectionMissing=" + result.SongProjectionMissingCount
            + " fileReadCount=" + result.FileReadCount
            + " fileReadBytes=" + result.FileReadBytes
            + " workerCount=" + result.WorkerCount
            + " readerCount=" + result.ReaderCount
            + " queueCapacity=" + result.QueueCapacity
            + " readMs=" + result.ReadMs
            + " parseMs=" + result.ParseMs
            + " parseAvgMs=" + result.ParseAvgMs
            + " parseMaxMs=" + result.ParseMaxMs
            + " parseP95Ms=" + result.ParseP95Ms
            + " dbCommitMs=" + result.DbCommitMs
            + " commitChunks=" + result.CommitChunks
            + " dbCommitMaxChunkMs=" + result.DbCommitMaxChunkMs
            + " computeMs=" + result.ComputeMs
            + " totalMs=" + result.TotalMs;
    }

    private static string BuildStartLogMessage(ChartInfoBackfillResult result, string existingRowCount, string existingRowsSource, long existingRowsLoadMs, long targetBuildMs, int commitChunkSize, TimeSpan parseTimeout, string mode)
    {
        return "chart_info_backfill start"
            + " mode=" + (string.IsNullOrWhiteSpace(mode) ? "full" : mode)
            + " targets=" + result.TargetCount
            + " digestTargets=" + result.DigestTargetCount
            + " currentRowSkipped=" + result.CurrentRowSkippedCount
            + " failureSkipped=" + result.FailureSkippedCount
            + " parseFailureSkipped=" + result.FailureSkippedCount
            + " existingRows=" + (existingRowCount ?? "0")
            + " existingRowsSource=" + (string.IsNullOrWhiteSpace(existingRowsSource) ? "db" : existingRowsSource)
            + " existingRowsLoadMs=" + existingRowsLoadMs
            + " targetBuildMs=" + targetBuildMs
            + " workerCount=" + result.WorkerCount
            + " readerCount=" + result.ReaderCount
            + " queueCapacity=" + result.QueueCapacity
            + " chunkSize=" + commitChunkSize
            + " parserTimeoutMs=" + (long)parseTimeout.TotalMilliseconds
            + " parserVersion=" + BmsLibraryDbGateway.CurrentChartInfoParserVersion;
    }

    private static string BuildParseDoneLogMessage(ChartInfoBackfillResult result, int parseSucceededCount)
    {
        return "chart_info_backfill parse_done"
            + " processed=" + result.ProcessedCount
            + " success=" + parseSucceededCount
            + " failed=" + result.FailedCount
            + " failureSkipped=" + result.FailureSkippedCount
            + " timeoutFailed=" + result.TimeoutFailedCount
            + " avgParseMs=" + result.ParseAvgMs
            + " maxParseMs=" + result.ParseMaxMs
            + " parseP95Ms=" + result.ParseP95Ms;
    }

    private static string BuildCommitStartLogMessage(int chunkNumber, ChartInfoCommitChunk commitChunk)
    {
        return "chart_info_backfill db_commit_chunk_start"
            + " chunk=" + chunkNumber
            + " targets=" + commitChunk.TargetCount
            + " digestRows=" + commitChunk.DigestEntries.Count
            + " infoRows=" + commitChunk.ChartInfoRows.Count
            + " failureRows=" + commitChunk.ParseFailureRows.Count
            + " failureDeletes=" + commitChunk.ParseFailureDeleteMd5s.Count;
    }

    private static string BuildCommitDoneLogMessage(int chunkNumber, ChartInfoCommitChunk commitChunk, long elapsedMs)
    {
        return "chart_info_backfill db_commit_chunk_done"
            + " chunk=" + chunkNumber
            + " targets=" + commitChunk.TargetCount
            + " digestRows=" + commitChunk.DigestEntries.Count
            + " infoRows=" + commitChunk.ChartInfoRows.Count
            + " failureRows=" + commitChunk.ParseFailureRows.Count
            + " failureDeletes=" + commitChunk.ParseFailureDeleteMd5s.Count
            + " elapsedMs=" + elapsedMs;
    }

    private static string BuildCommitFailureLogMessage(int chunkNumber, ChartInfoCommitChunk commitChunk, long elapsedMs, Exception ex)
    {
        return "chart_info_backfill db_commit_chunk_failed"
            + " chunk=" + chunkNumber
            + " targets=" + commitChunk.TargetCount
            + " digestRows=" + commitChunk.DigestEntries.Count
            + " infoRows=" + commitChunk.ChartInfoRows.Count
            + " failureRows=" + commitChunk.ParseFailureRows.Count
            + " failureDeletes=" + commitChunk.ParseFailureDeleteMd5s.Count
            + " elapsedMs=" + elapsedMs
            + " exception=" + QuoteLogValue(ex?.GetType().Name)
            + " message=" + QuoteLogValue(ex?.Message);
    }

    private static string BuildSongProjectionMissingLogMessage(
        int chunkNumber,
        Lr2ChartInfoSongProjectionWriteResult writeResult)
    {
        string samples = string.Join("|", writeResult.MissingProjections
            .Take(10)
            .Select(projection => projection.Path + "#" + projection.Md5));
        return "chart_info_backfill song_projection_missing"
            + " chunk=" + chunkNumber
            + " requested=" + writeResult.RequestedCount
            + " matched=" + writeResult.MatchedCount
            + " missing=" + writeResult.MissingCount
            + " samples=" + QuoteLogValue(samples);
    }

    private static string BuildReadFailureLogMessage(ChartInfoBuildTarget target, Exception ex)
    {
        return "chart_info_backfill read_failed"
            + " path=" + QuoteLogValue(target?.Path)
            + " parserVersion=" + BmsLibraryDbGateway.CurrentChartInfoParserVersion
            + " exception=" + QuoteLogValue(ex?.GetType().Name)
            + " message=" + QuoteLogValue(ex?.Message);
    }

    private static string BuildParseFailureLogMessage(ChartInfoBuildTarget target, string md5, string sha256, Exception ex, string failureKind = "parse_failed")
    {
        return "chart_info_backfill " + failureKind
            + " path=" + QuoteLogValue(target?.Path)
            + " md5=" + QuoteLogValue(md5)
            + " sha256=" + QuoteLogValue(sha256)
            + " parserVersion=" + BmsLibraryDbGateway.CurrentChartInfoParserVersion
            + " exception=" + QuoteLogValue(ex?.GetType().Name)
            + " message=" + QuoteLogValue(ex?.Message);
    }

    private static string BuildParseDiagnosticLogMessage(ChartInfoBuildTarget target, string md5, string sha256, ChartInfoParser.ChartInfoParseDiagnostic diagnostic)
    {
        return "chart_info_backfill parse_diagnostic"
            + " path=" + QuoteLogValue(target?.Path)
            + " md5=" + QuoteLogValue(md5)
            + " sha256=" + QuoteLogValue(sha256)
            + " parserVersion=" + BmsLibraryDbGateway.CurrentChartInfoParserVersion
            + " parseFailed=false"
            + " severity=" + QuoteLogValue((diagnostic?.Severity.ToString() ?? string.Empty).ToLowerInvariant())
            + " code=" + QuoteLogValue(diagnostic?.Code)
            + " message=" + QuoteLogValue(diagnostic?.Message);
    }

    private static string QuoteLogValue(string value)
    {
        string escaped = (value ?? string.Empty)
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("\r", " ")
            .Replace("\n", " ");
        return "\"" + escaped + "\"";
    }

    private static string NormalizePersistedParseFailureMessage(string message)
    {
        string normalized = (message ?? string.Empty)
            .Replace("\r", " ")
            .Replace("\n", " ")
            .Trim();
        if (normalized.Length <= MaxPersistedParseFailureMessageLength)
        {
            return normalized;
        }
        return normalized.Substring(0, MaxPersistedParseFailureMessageLength);
    }

    private static int ResolveTimeoutMilliseconds(TimeSpan parseTimeout)
    {
        double milliseconds = Math.Ceiling(parseTimeout.TotalMilliseconds);
        if (milliseconds <= 0.0)
        {
            return 0;
        }
        if (milliseconds >= int.MaxValue)
        {
            return int.MaxValue;
        }
        return (int)milliseconds;
    }

    private sealed class QueuedChartBytes(ChartInfoBuildTarget target, byte[] bytes)
    {
        public ChartInfoBuildTarget Target { get; } = target;

        public byte[] Bytes { get; } = bytes ?? [];
    }

    /// <summary>
    /// Immutable outcome of evaluating one chart snapshot against pre-resolved current facts.
    /// </summary>
    internal sealed class ChartInfoSnapshotBuildResult
    {
        private ChartInfoSnapshotBuildResult(
            BeMusicSeeker.Models.ChartDetails row,
            bool shouldPersistRow,
            bool currentRowSkipped,
            bool skippedPersistedFailure,
            bool parseFailed,
            bool timeoutFailed,
            BeMusicSeeker.Models.ChartParseFailure parseFailureRow,
            string parseFailureDeleteMd5,
            long parseMs,
            long byteCount)
        {
            Row = row;
            ShouldPersistRow = shouldPersistRow;
            CurrentRowSkipped = currentRowSkipped;
            SkippedPersistedFailure = skippedPersistedFailure;
            ParseFailed = parseFailed;
            TimeoutFailed = timeoutFailed;
            ParseFailureRow = parseFailureRow;
            ParseFailureDeleteMd5 = parseFailureDeleteMd5;
            ParseMs = parseMs;
            ByteCount = byteCount;
        }

        /// <summary>Gets the current or newly parsed row to apply to the chart model.</summary>
        public BeMusicSeeker.Models.ChartDetails Row { get; }

        /// <summary>Gets whether <see cref="Row"/> is newly parsed and must be persisted.</summary>
        public bool ShouldPersistRow { get; }

        /// <summary>Gets whether a current row was reused without parsing.</summary>
        public bool CurrentRowSkipped { get; }

        /// <summary>Gets whether a current persisted failure suppressed parsing.</summary>
        public bool SkippedPersistedFailure { get; }

        /// <summary>Gets whether snapshot parsing failed.</summary>
        public bool ParseFailed { get; }

        /// <summary>Gets whether the parse failure was a timeout.</summary>
        public bool TimeoutFailed { get; }

        /// <summary>Gets the failure row to persist, when its MD5 identity is known.</summary>
        public BeMusicSeeker.Models.ChartParseFailure ParseFailureRow { get; }

        /// <summary>Gets the MD5 whose stale failure row must be deleted after parse success.</summary>
        public string ParseFailureDeleteMd5 { get; }

        /// <summary>Gets the elapsed parser time in milliseconds.</summary>
        public long ParseMs { get; }

        /// <summary>Gets the number of snapshot bytes evaluated.</summary>
        public long ByteCount { get; }

        /// <summary>Creates the outcome for a newly parsed current row.</summary>
        public static ChartInfoSnapshotBuildResult CreateSuccess(BeMusicSeeker.Models.ChartDetails row, string parseFailureDeleteMd5, long parseMs, long byteCount)
        {
            return new ChartInfoSnapshotBuildResult(
                row,
                shouldPersistRow: true,
                currentRowSkipped: false,
                skippedPersistedFailure: false,
                parseFailed: false,
                timeoutFailed: false,
                parseFailureRow: null,
                parseFailureDeleteMd5: parseFailureDeleteMd5,
                parseMs: parseMs,
                byteCount: byteCount);
        }

        /// <summary>Creates the outcome for a pre-resolved current row.</summary>
        public static ChartInfoSnapshotBuildResult CreateCurrentRowSkipped(BeMusicSeeker.Models.ChartDetails row, long byteCount)
        {
            return new ChartInfoSnapshotBuildResult(
                row,
                shouldPersistRow: false,
                currentRowSkipped: true,
                skippedPersistedFailure: false,
                parseFailed: false,
                timeoutFailed: false,
                parseFailureRow: null,
                parseFailureDeleteMd5: null,
                parseMs: 0L,
                byteCount: byteCount);
        }

        /// <summary>Creates the outcome for a current persisted failure.</summary>
        public static ChartInfoSnapshotBuildResult CreateFailureSkipped(long byteCount)
        {
            return new ChartInfoSnapshotBuildResult(
                null,
                shouldPersistRow: false,
                currentRowSkipped: false,
                skippedPersistedFailure: true,
                parseFailed: false,
                timeoutFailed: false,
                parseFailureRow: null,
                parseFailureDeleteMd5: null,
                parseMs: 0L,
                byteCount: byteCount);
        }

        /// <summary>Creates the outcome for a failed parse attempt.</summary>
        public static ChartInfoSnapshotBuildResult CreateParseFailure(BeMusicSeeker.Models.ChartParseFailure parseFailureRow, bool timeoutFailed, long parseMs, long byteCount)
        {
            return new ChartInfoSnapshotBuildResult(
                null,
                shouldPersistRow: false,
                currentRowSkipped: false,
                skippedPersistedFailure: false,
                parseFailed: true,
                timeoutFailed: timeoutFailed,
                parseFailureRow: parseFailureRow,
                parseFailureDeleteMd5: null,
                parseMs: parseMs,
                byteCount: byteCount);
        }

        /// <summary>Creates the outcome used when no current fact or readable snapshot is available.</summary>
        public static ChartInfoSnapshotBuildResult CreateUnavailable()
        {
            return new ChartInfoSnapshotBuildResult(
                null,
                shouldPersistRow: false,
                currentRowSkipped: false,
                skippedPersistedFailure: false,
                parseFailed: false,
                timeoutFailed: false,
                parseFailureRow: null,
                parseFailureDeleteMd5: null,
                parseMs: 0L,
                byteCount: 0L);
        }
    }

    private sealed class ChartInfoBuildItemResult(
        ChartInfoBuildTarget target,
        string sha256,
        BeMusicSeeker.Models.ChartDetails row,
        bool reusedExistingRow,
        bool parseFailed,
        bool timeoutFailed = false,
        bool readFailed = false,
        bool skippedPersistedFailure = false,
        BeMusicSeeker.Models.ChartParseFailure parseFailureRow = null,
        string parseFailureDeleteMd5 = null)
    {
        public ChartInfoBuildTarget Target { get; } = target;

        public string Sha256 { get; } = sha256;

        public BeMusicSeeker.Models.ChartDetails Row { get; } = row;

        public bool ReusedExistingRow { get; } = reusedExistingRow;

        public bool ParseFailed { get; } = parseFailed;

        public bool TimeoutFailed { get; } = timeoutFailed;

        public bool ReadFailed { get; } = readFailed;

        public bool SkippedPersistedFailure { get; } = skippedPersistedFailure;

        public BeMusicSeeker.Models.ChartParseFailure ParseFailureRow { get; } = parseFailureRow;

        public string ParseFailureDeleteMd5 { get; } = parseFailureDeleteMd5;

        public long ParseMs { get; set; }

        public long ByteCount { get; set; }

        public string Status
        {
            get
            {
                if (ReadFailed)
                {
                    return "read_failed";
                }
                if (TimeoutFailed)
                {
                    return "timeout";
                }
                if (ParseFailed)
                {
                    return "failed";
                }
                if (SkippedPersistedFailure)
                {
                    return "skipped_failure";
                }
                return ReusedExistingRow ? "reused" : "success";
            }
        }

        public bool DigestSucceeded => !ReadFailed && !string.IsNullOrWhiteSpace(Sha256);

        public static ChartInfoBuildItemResult CreateReadFailed(ChartInfoBuildTarget target)
        {
            return new ChartInfoBuildItemResult(target, null, null, reusedExistingRow: false, parseFailed: false, readFailed: true);
        }
    }

    private sealed class ChartInfoCommitBuffer
    {
        public List<ChartFile> CompletedInputs { get; } = [];
        public List<ChartDigestBackfillEntry> DigestEntries { get; } = [];

        public List<PendingDigestApplication> DigestApplications { get; } = [];

        public List<BeMusicSeeker.Models.ChartDetails> ChartInfoRows { get; } = [];

        public List<PendingChartInfoApplication> ChartInfoApplications { get; } = [];

        public List<BeMusicSeeker.Models.ChartParseFailure> ParseFailureRows { get; } = [];

        public List<string> ParseFailureDeleteMd5s { get; } = [];

        public int TargetCount { get; set; }

        public bool HasPendingDbRows => DigestEntries.Count > 0
            || ChartInfoRows.Count > 0
            || ChartInfoApplications.Count > 0
            || ParseFailureRows.Count > 0
            || ParseFailureDeleteMd5s.Count > 0;

        public void AddDigest(ChartInfoBuildTarget target, string sha256)
        {
            if (target == null || !target.NeedsDigest || string.IsNullOrWhiteSpace(target.Md5) || string.IsNullOrWhiteSpace(sha256))
            {
                return;
            }
            DigestEntries.Add(new ChartDigestBackfillEntry(target.Md5, sha256));
            DigestApplications.Add(new PendingDigestApplication(target, sha256));
        }

        public void AddChartInfoRow(BeMusicSeeker.Models.ChartDetails row)
        {
            if (row == null)
            {
                return;
            }
            ChartInfoRows.Add(row);
        }

        public void AddChartInfoApplication(ChartInfoBuildTarget target, BeMusicSeeker.Models.ChartDetails row)
        {
            if (target == null || row == null)
            {
                return;
            }
            ChartInfoApplications.Add(new PendingChartInfoApplication(target, row));
        }

        public void AddParseFailure(ChartInfoBuildItemResult itemResult)
        {
            if (itemResult?.ParseFailureRow == null)
            {
                return;
            }
            ParseFailureRows.Add(itemResult.ParseFailureRow);
        }

        public void AddParseFailureDelete(string md5)
        {
            if (string.IsNullOrWhiteSpace(md5))
            {
                return;
            }
            if (!ParseFailureDeleteMd5s.Contains(md5, StringComparer.OrdinalIgnoreCase))
            {
                ParseFailureDeleteMd5s.Add(md5);
            }
        }

        public void Clear()
        {
            CompletedInputs.Clear();
            DigestEntries.Clear();
            DigestApplications.Clear();
            ChartInfoRows.Clear();
            ChartInfoApplications.Clear();
            ParseFailureRows.Clear();
            ParseFailureDeleteMd5s.Clear();
            TargetCount = 0;
        }

        public ChartInfoCommitChunk ToChunk()
        {
            return new ChartInfoCommitChunk(
                TargetCount,
                [.. DigestEntries],
                [.. DigestApplications],
                [.. ChartInfoRows],
                [.. ChartInfoApplications],
                [.. ParseFailureRows],
                [.. ParseFailureDeleteMd5s], [.. CompletedInputs]);
        }
    }

    private sealed class ChartInfoCommitChunk(
        int targetCount,
        IReadOnlyList<ChartDigestBackfillEntry> digestEntries,
        IReadOnlyList<ChartInfoBuildService.PendingDigestApplication> digestApplications,
        IReadOnlyList<BeMusicSeeker.Models.ChartDetails> chartInfoRows,
        IReadOnlyList<ChartInfoBuildService.PendingChartInfoApplication> chartInfoApplications,
        IReadOnlyList<BeMusicSeeker.Models.ChartParseFailure> parseFailureRows,
        IReadOnlyList<string> parseFailureDeleteMd5s,
        IReadOnlyList<ChartFile> completedInputs)
    {
        public IReadOnlyList<ChartFile> CompletedInputs { get; } = completedInputs;
        public int TargetCount { get; } = targetCount;

        public IReadOnlyList<ChartDigestBackfillEntry> DigestEntries { get; } = digestEntries ?? [];

        public IReadOnlyList<PendingDigestApplication> DigestApplications { get; } = digestApplications ?? [];

        public IReadOnlyList<BeMusicSeeker.Models.ChartDetails> ChartInfoRows { get; } = chartInfoRows ?? [];

        public IReadOnlyList<PendingChartInfoApplication> ChartInfoApplications { get; } = chartInfoApplications ?? [];

        public IReadOnlyList<BeMusicSeeker.Models.ChartParseFailure> ParseFailureRows { get; } = parseFailureRows ?? [];

        public IReadOnlyList<string> ParseFailureDeleteMd5s { get; } = parseFailureDeleteMd5s ?? [];
    }

    private sealed class PendingDigestApplication(ChartInfoBuildTarget target, string sha256)
    {
        public ChartInfoBuildTarget Target { get; } = target;

        public string Sha256 { get; } = sha256 ?? string.Empty;
    }

    private sealed class PendingChartInfoApplication(ChartInfoBuildTarget target, BeMusicSeeker.Models.ChartDetails row)
    {
        public ChartInfoBuildTarget Target { get; } = target;

        public BeMusicSeeker.Models.ChartDetails Row { get; } = row;
    }

    private sealed class SlowParseRecord(long elapsedMs, string status, long byteCount, string path, string md5, string sha256)
    {
        public long ElapsedMs { get; } = elapsedMs;

        public string Status { get; } = status ?? string.Empty;

        public long ByteCount { get; } = byteCount;

        public string Path { get; } = path ?? string.Empty;

        public string Md5 { get; } = md5 ?? string.Empty;

        public string Sha256 { get; } = sha256 ?? string.Empty;
    }

}

/// <summary>
/// Immutable publication facts produced only after a chart-info storage chunk commits and its
/// canonical owners have been updated. The owner uses them to update dependent indexes before events.
/// </summary>
internal sealed class ChartInfoStorageCommitPublication(
    IEnumerable<LibraryChartDigestChange> digestChanges,
    IEnumerable<BeMusicSeeker.Models.ChartDetails> appliedRows,
    bool parseFailureChanged,
    IEnumerable<ChartFile> currentValues = null,
    IEnumerable<string> changedFailureMd5s = null)
{
    internal IReadOnlyList<string> ChangedFailureMd5s { get; } = Array.AsReadOnly([.. (changedFailureMd5s ?? []).Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase)]);
    internal IReadOnlyList<ChartFile> CurrentValues { get; } = Array.AsReadOnly([.. (currentValues ?? []).Where(value => value != null)]);

    internal IReadOnlyList<LibraryChartDigestChange> DigestChanges { get; } =
        Array.AsReadOnly([.. (digestChanges ?? []).Where(change => change != null)]);

    internal IReadOnlyList<BeMusicSeeker.Models.ChartDetails> AppliedRows { get; } =
        Array.AsReadOnly([.. (appliedRows ?? []).Where(row => row != null)]);

    internal bool ParseFailureChanged { get; } = parseFailureChanged;
}
