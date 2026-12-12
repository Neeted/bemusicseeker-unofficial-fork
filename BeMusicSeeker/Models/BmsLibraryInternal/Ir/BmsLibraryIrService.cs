using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using Ribbit.Logging;
using Ribbit.Util.Extensions;
using IrData = BeMusicSeeker.Models.LR2.LR2SongDBExtended.ir_data;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>選択したプレイヤーの保存済み順位とローカル順位XMLを読み込み、更新分を保存します。</summary>
internal sealed class BmsLibraryIrService
{
    private readonly int? rankingCacheXmlReloadDegreeOverride;

    /// <summary>保存とモデルへの採用を待つ順位照合結果です。</summary>
    internal sealed class IrCacheRefreshPlan(
        IReadOnlyDictionary<string, Lr2IrRanking> rankingsByHash,
        IReadOnlyList<IrData> upsertRows,
        bool hadDbRows,
        IrCacheRefreshResult result)
    {
        /// <summary>保存順位に解析できた更新XMLを重ねた、譜面MD5ごとの順位です。</summary>
        internal IReadOnlyDictionary<string, Lr2IrRanking> RankingsByHash { get; } = rankingsByHash;

        /// <summary>保存が必要な新規・更新行です。</summary>
        internal IReadOnlyList<IrData> UpsertRows { get; } = upsertRows;

        /// <summary>準備時に対象プレイヤーの順位が保存済みだったかを示します。</summary>
        internal bool HadDbRows { get; } = hadDbRows;

        /// <summary>今回の順位読取り・保存の性能診断です。</summary>
        internal IrCacheRefreshResult Result { get; } = result;
    }

    public BmsLibraryIrService()
        : this(null)
    {
    }

    internal BmsLibraryIrService(int? rankingCacheXmlReloadDegreeOverride)
    {
        this.rankingCacheXmlReloadDegreeOverride = rankingCacheXmlReloadDegreeOverride;
    }

    /// <summary>保存順位と更新XMLを読み、書込みを伴わない計画を作ります。保存順位の読取り失敗は呼出元に伝えます。</summary>
    internal IrCacheRefreshPlan PrepareRankingScoresRefreshPlanForLibrary(int lr2Id, string scoreDbPath, BmsLibraryDbGateway dbGateway)
    {
        var totalStopwatch = Stopwatch.StartNew();
        var result = new IrCacheRefreshResult();
        string cacheDirectoryPath = GetCacheDirectoryPath(scoreDbPath);
        if (lr2Id == 0 || cacheDirectoryPath == null || !Directory.Exists(cacheDirectoryPath))
        {
            return new IrCacheRefreshPlan(ReadOnlyDictionary<string, Lr2IrRanking>.Empty, [], false, result);
        }

        IrDataLoadResult loadResult = dbGateway.LoadIrDataWithMetrics(lr2Id);
        result.IrDataDbReadMs = loadResult.DbReadMs;
        result.IrDataDbLockWaitMs = loadResult.DbLockWaitMs;
        result.DbRows = loadResult.Rows.Count;

        var indexStopwatch = Stopwatch.StartNew();
        var rowsByHash = new Dictionary<string, IrData>(loadResult.Rows.Count, StringComparer.OrdinalIgnoreCase);
        foreach (IrData row in loadResult.Rows)
        {
            if (!string.IsNullOrWhiteSpace(row.hash))
            {
                rowsByHash.TryAdd(row.hash, row);
            }
        }
        result.IndexBuildMs = indexStopwatch.ElapsedMilliseconds;

        int reloadDegree = rankingCacheXmlReloadDegreeOverride is int degree && degree > 0
            ? degree
            : Math.Max(1, Environment.ProcessorCount - 1);
        result.XmlReloadDegree = reloadDegree;
        var xmlCheckStopwatch = Stopwatch.StartNew();
        List<string> cacheFilePaths = [.. Directory.EnumerateFiles(cacheDirectoryPath)];
        result.CacheFilesScanned = cacheFilePaths.Count;
        var timestampUpdates = new ConcurrentBag<IrData>();
        var reloadTargets = cacheFilePaths.AsParallel().WithDegreeOfParallelism(reloadDegree)
            .Where(path => NeedsReload(path, rowsByHash, timestampUpdates))
            .ToList();
        result.XmlCheckMs = xmlCheckStopwatch.ElapsedMilliseconds;

        var xmlReloadStopwatch = Stopwatch.StartNew();
        List<IrData> upsertRows = [.. timestampUpdates];
        foreach (IrData row in LoadRankingCacheRows(reloadTargets, lr2Id, reloadDegree))
        {
            if (row == null)
            {
                result.XmlParseFailedCount++;
                continue;
            }
            result.XmlScoresParsed += row.players_num;
            rowsByHash[row.hash] = row;
            upsertRows.Add(row);
        }
        result.XmlReloadMs = xmlReloadStopwatch.ElapsedMilliseconds;
        result.CacheFilesReloaded = reloadTargets.Count;
        result.IrDataUpsertCount = upsertRows.Count;

        var rankingsByHash = rowsByHash.ToDictionary(
            pair => pair.Key,
            pair => new Lr2IrRanking(pair.Value.rank, pair.Value.players_num, pair.Value.lastupdate),
            rowsByHash.Comparer);
        result.ElapsedMs = totalStopwatch.ElapsedMilliseconds;
        return new IrCacheRefreshPlan(rankingsByHash.AsReadOnly(), upsertRows, result.DbRows > 0, result);
    }

    /// <summary>呼出元の受付内で、計画に含まれる順位の更新だけを保存します。</summary>
    internal void CommitPreparedRankingScoresRefreshPlan(IrCacheRefreshPlan plan, int lr2Id, BmsLibraryDbGateway dbGateway)
    {
        if (plan.UpsertRows.Count == 0)
        {
            return;
        }

        var upsertStopwatch = Stopwatch.StartNew();
        if (!plan.HadDbRows)
        {
            plan.Result.BulkInsertUsed = dbGateway.TryBulkInsertIrDataForEmptyLr2Id(lr2Id, plan.UpsertRows);
        }
        if (!plan.Result.BulkInsertUsed)
        {
            dbGateway.UpsertIrData(plan.UpsertRows);
        }
        plan.Result.UpsertMs = upsertStopwatch.ElapsedMilliseconds;
    }

    private static string GetCacheDirectoryPath(string scoreDbPath)
    {
        if (string.IsNullOrWhiteSpace(scoreDbPath))
        {
            return null;
        }
        try
        {
            return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(scoreDbPath), "..\\..\\Ir"));
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private static bool NeedsReload(string filePath, IReadOnlyDictionary<string, IrData> rowsByHash, ConcurrentBag<IrData> timestampUpdates)
    {
        try
        {
            string md5 = Path.GetFileNameWithoutExtension(filePath);
            if (!LR2SongDB.md5HashRegex.IsMatch(md5))
            {
                return false;
            }
            if (!rowsByHash.TryGetValue(md5, out IrData current))
            {
                return true;
            }

            DateTime lastWriteTime = File.GetLastWriteTime(filePath);
            if (current.lastcacheupdate == lastWriteTime)
            {
                return false;
            }

            using var reader = new StreamReader(filePath);
            string tail = reader.Tail(33, 19).TrimEnd('\0');
            if (!Lr2IrRankingCacheParser.TryParseLastUpdate(tail, out DateTime parsedLastUpdate) || parsedLastUpdate > current.lastupdate)
            {
                return true;
            }
            if (!current.lastcacheupdate.HasValue)
            {
                timestampUpdates.Add(new IrData
                {
                    hash = current.hash,
                    lr2id = current.lr2id,
                    rank = current.rank,
                    players_num = current.players_num,
                    lastupdate = current.lastupdate,
                    lastcacheupdate = lastWriteTime
                });
            }
            return false;
        }
        catch (Exception ex)
        {
            WarnRankingCacheFileFailure(ex, filePath, "reload-check");
            return false;
        }
    }

    private static IrData[] LoadRankingCacheRows(IReadOnlyList<string> paths, int lr2Id, int reloadDegree)
    {
        var rows = new IrData[paths.Count];
        var workers = new Task[Math.Min(paths.Count, reloadDegree)];
        int nextIndex = -1;
        for (int worker = 0; worker < workers.Length; worker++)
        {
            workers[worker] = BlockingPipelineStage.Start(() =>
            {
                int index;
                while ((index = Interlocked.Increment(ref nextIndex)) < paths.Count)
                {
                    rows[index] = LoadRankingCache(paths[index], lr2Id);
                }
            });
        }
        Task.WaitAll(workers);
        return rows;
    }

    private static IrData LoadRankingCache(string filePath, int lr2Id)
    {
        try
        {
            DateTime cacheLastWriteTime = File.GetLastWriteTime(filePath);
            string xml = File.ReadAllText(filePath, Encoding.GetEncoding("shift_jis"));
            if (Lr2IrRankingCacheParser.TryParse(xml, lr2Id, cacheLastWriteTime, out Lr2IrRanking ranking))
            {
                return new IrData
                {
                    hash = Path.GetFileNameWithoutExtension(filePath),
                    lr2id = lr2Id,
                    rank = ranking.Rank,
                    players_num = ranking.PlayersNum,
                    lastupdate = ranking.LastUpdate,
                    lastcacheupdate = cacheLastWriteTime
                };
            }
        }
        catch (Exception ex)
        {
            WarnRankingCacheFileFailure(ex, filePath, "read-summary");
        }
        return null;
    }

    private static void WarnRankingCacheFileFailure(Exception exception, string filePath, string phase)
    {
        try
        {
            NLogWrapper.FileLogger?.Warn(exception, "Ranking cache file " + phase + " failed path=" + filePath);
        }
        catch (Exception)
        {
            // 記録の失敗で、失敗したXML以外の処理まで中断しません。
        }
    }
}
