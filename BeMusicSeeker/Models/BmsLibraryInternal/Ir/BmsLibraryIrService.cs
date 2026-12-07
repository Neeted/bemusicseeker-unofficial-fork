using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using Ribbit.Logging;
using Ribbit.Util.Extensions;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>
/// ローカル順位キャッシュと保存済み順位を集計し、ライブラリが所有するスコアへ反映します。
/// 共有スコアを変更する区間のロックは呼出元が所有します。
/// </summary>
internal sealed class BmsLibraryIrService
{
    private readonly int? rankingCacheXmlReloadDegreeOverride;

    internal sealed class IrCacheRefreshPlan
    {
        public List<LR2IRData> DbRows { get; } = [];

        public List<LR2IRData> XmlRows { get; } = [];

        internal List<LR2IRData> UpsertRows { get; } = [];

        public Dictionary<string, Lr2IrRankingLookup> XmlLookupsByHash { get; } = new Dictionary<string, Lr2IrRankingLookup>(StringComparer.OrdinalIgnoreCase);

        public IrCacheRefreshResult Result { get; } = new IrCacheRefreshResult();
    }

    internal sealed class RankingCacheReloadResult
    {
        public LR2IRData IrData { get; set; }

        public Lr2IrRankingLookup Lookup { get; set; }

        public int ScoresParsed { get; set; }

        public bool Failed { get; set; }
    }

    public BmsLibraryIrService()
        : this(null)
    {
    }

    internal BmsLibraryIrService(int? rankingCacheXmlReloadDegreeOverride)
    {
        this.rankingCacheXmlReloadDegreeOverride = rankingCacheXmlReloadDegreeOverride;
    }

    internal static BMSScore CloneScoreForFileHash(BMSScore source, string fileHash)
    {
        if (source == null)
        {
            return null;
        }

        return new BMSScore
        {
            hash = fileHash,
            clear = source.clear,
            perfect = source.perfect,
            great = source.great,
            good = source.good,
            bad = source.bad,
            poor = source.poor,
            totalnotes = source.totalnotes,
            maxcombo = source.maxcombo,
            minbp = source.minbp,
            playcount = source.playcount,
            clearcount = source.clearcount,
            failcount = source.failcount,
            rank = source.rank,
            rate = source.rate,
            clear_db = source.clear_db,
            op_history = source.op_history,
            scorehash = source.scorehash,
            ghost = source.ghost,
            clear_sd = source.clear_sd,
            clear_ex = source.clear_ex,
            op_best = source.op_best,
            rseed = source.rseed,
            complete = source.complete,
            ranking = source.ranking,
            rankingNum = source.rankingNum,
            rankingLastupdate = source.rankingLastupdate,
            stddevVal = source.stddevVal,
            scoreDifficulty = source.scoreDifficulty
        };
    }

    public LR2IRCache LoadIrCache(string filePath)
    {
        string fileNameWithoutExtension = Path.GetFileNameWithoutExtension(filePath);
        string rankingXml = File.ReadAllText(filePath, Encoding.GetEncoding("shift_jis"));
        DateTime lastWriteTime = File.GetLastWriteTime(filePath);
        return new LR2IRCache(rankingXml, fileNameWithoutExtension, lastWriteTime);
    }

    /// <summary>ローカル順位キャッシュの順位と成績を、ライブラリが所有するスコアへ適用します。</summary>
    public void ApplyIrDataToScores(LR2IRData data, LR2IRCache cache, string scoreDbPath, List<BMSScore> bmsScores, bool estimateOfflineScoreRanking)
    {
        ApplyIrDataToScores(data, cache?.Lookup, scoreDbPath, bmsScores, estimateOfflineScoreRanking);
    }

    private void ApplyIrDataToScores(LR2IRData data, Lr2IrRankingLookup lookup, string scoreDbPath, List<BMSScore> bmsScores, bool estimateOfflineScoreRanking)
    {
        if (data == null || bmsScores == null)
        {
            return;
        }
        Dictionary<string, BMSScore> scoresByHash = BuildScoreIndex(bmsScores);

        int offlineEstimateXmlLoadCount = 0;
        ApplyIrDataToScoresIndexed(data, lookup, scoreDbPath, bmsScores, scoresByHash, estimateOfflineScoreRanking, ref offlineEstimateXmlLoadCount);
    }

    private static Dictionary<string, BMSScore> BuildScoreIndex(IEnumerable<BMSScore> bmsScores)
    {
        var scoresByHash = new Dictionary<string, BMSScore>(StringComparer.OrdinalIgnoreCase);
        foreach (BMSScore score in bmsScores ?? [])
        {
            if (score != null && !string.IsNullOrWhiteSpace(score.hash) && !scoresByHash.ContainsKey(score.hash))
            {
                scoresByHash.Add(score.hash, score);
            }
        }
        return scoresByHash;
    }

    private BMSScore ApplyIrDataToScoresIndexed(
        LR2IRData data,
        Lr2IrRankingLookup lookup,
        string scoreDbPath,
        List<BMSScore> bmsScores,
        Dictionary<string, BMSScore> scoresByHash,
        bool estimateOfflineScoreRanking,
        ref int offlineEstimateXmlLoadCount,
        bool allowLookupFileLoad = true)
    {
        if (data == null || bmsScores == null || string.IsNullOrWhiteSpace(data.hash))
        {
            return null;
        }
        string cachePath = string.IsNullOrWhiteSpace(scoreDbPath)
            ? null
            : Path.Combine(Path.Combine(Path.GetDirectoryName(scoreDbPath), "..\\..\\Ir"), data.hash + ".xml");
        scoresByHash.TryGetValue(data.hash, out BMSScore score);
        if (data.score > 0)
        {
            if (score != null)
            {
                if (score.clear < data.clear)
                {
                    score.clear = data.clear;
                    score.op_history = ClearTypeStorageConverter.GetLr2IrDataOptionHistory(data.clear);
                }
                if (score.score < data.score)
                {
                    score.ranking = data.rank;
                    score.rankingNum = data.players_num;
                    score.rankingLastupdate = data.lastupdate;
                    score.perfect = data.pg;
                    score.great = data.gr;
                    score.totalnotes = data.notes;
                    score.maxcombo = data.combo;
                    score.minbp = data.minbp;
                    score.rate = ScoreValueCalculator.CalculateRatePercent(score.score, score.totalnotes) ?? 0;
                    score.rank = ScoreValueCalculator.CalculateRank(score.score, score.totalnotes);
                }
                else if (score.score == data.score)
                {
                    score.ranking = data.rank;
                    score.rankingNum = data.players_num;
                    score.rankingLastupdate = data.lastupdate;
                }
                else
                {
                    if (estimateOfflineScoreRanking && (lookup != null || allowLookupFileLoad))
                    {
                        lookup = EnsureRankingLookupLoaded(lookup, cachePath, ref offlineEstimateXmlLoadCount);
                        if (lookup != null)
                        {
                            score.ranking = lookup.GetRankFromScore(score.score);
                        }
                    }
                    score.rankingNum = data.players_num;
                    score.rankingLastupdate = data.lastupdate;
                }
                score.SetStdDevVal(data.average, data.sigma);
                score.SetScoreDiffic(data.average, data.sigma);
                return score;
            }
            score = new BMSScore(data);
            bmsScores.Add(score);
            scoresByHash[data.hash] = score;

            return score;
        }
        if (score != null)
        {
            if (estimateOfflineScoreRanking && (lookup != null || allowLookupFileLoad))
            {
                lookup = EnsureRankingLookupLoaded(lookup, cachePath, ref offlineEstimateXmlLoadCount);
                if (lookup != null)
                {
                    score.ranking = lookup.GetRankFromScore(score.score);
                }
            }
            score.rankingNum = data.players_num;
            score.rankingLastupdate = data.lastupdate;
            score.SetStdDevVal(data.average, data.sigma);
            score.SetScoreDiffic(data.average, data.sigma);
            return score;
        }
        score = new BMSScore(data);
        bmsScores.Add(score);
        scoresByHash[data.hash] = score;

        return score;
    }

    public IrDataLoadResult LoadIrDataWithMetrics(int lr2Id, BmsLibraryDbGateway dbGateway)
    {
        return dbGateway?.LoadIrDataWithMetrics(lr2Id) ?? new IrDataLoadResult();
    }

    /// <summary>保存順位とcacheを読み、必要な保存を確定してから共有スコアへ反映します。</summary>
    /// <remarks>順位DBの読取り失敗は伝播し、この更新による保存と共有スコアへの採用を行いません。</remarks>
    public IrCacheRefreshResult RefreshRankingScoresFromCache(int lr2Id, string scoreDbPath, BmsLibraryDbGateway dbGateway, List<BMSScore> bmsScores, bool estimateOfflineScoreRanking)
    {
        IrCacheRefreshPlan plan = PrepareRankingScoresRefreshPlanForLibrary(
            lr2Id,
            scoreDbPath,
            dbGateway,
            estimateOfflineScoreRanking);
        CommitPreparedRankingScoresRefreshPlan(plan, lr2Id, dbGateway);
        ApplyRankingScoresRefreshPlan(plan, scoreDbPath, bmsScores, estimateOfflineScoreRanking);
        return plan.Result;
    }

    /// <summary>保存・共有スコアを変更せず更新計画を作り、順位DBの読取り失敗は操作の所有者へ伝播します。</summary>
    internal IrCacheRefreshPlan PrepareRankingScoresRefreshPlanForLibrary(
        int lr2Id,
        string scoreDbPath,
        BmsLibraryDbGateway dbGateway,
        bool estimateOfflineScoreRanking)
    {
        IrCacheRefreshPlan plan = BuildRankingScoresRefreshPlan(
            lr2Id,
            scoreDbPath,
            dbGateway);
        if (!estimateOfflineScoreRanking)
        {
            return plan;
        }
        int lookupLoadCount = 0;
        foreach (LR2IRData row in plan.DbRows)
        {
            if (row == null
                || string.IsNullOrWhiteSpace(row.hash)
                || plan.XmlLookupsByHash.ContainsKey(row.hash))
            {
                continue;
            }
            string cachePath = string.IsNullOrWhiteSpace(scoreDbPath)
                ? null
                : Path.Combine(
                    Path.Combine(
                        Path.GetDirectoryName(scoreDbPath),
                        "..\\..\\Ir"),
                    row.hash + ".xml");
            Lr2IrRankingLookup lookup = EnsureRankingLookupLoaded(
                null,
                cachePath,
                ref lookupLoadCount);
            if (lookup != null)
            {
                plan.XmlLookupsByHash[row.hash] = lookup;
            }
        }
        plan.Result.OfflineEstimateXmlLoadCount = lookupLoadCount;
        return plan;
    }

    /// <summary>cacheの並列読取り・解析が準備した行をL内で確定します。準備側はDBへ書込みません。</summary>
    internal void CommitPreparedRankingScoresRefreshPlan(IrCacheRefreshPlan plan, int lr2Id, BmsLibraryDbGateway dbGateway)
    {
        if (plan.UpsertRows.Count > 0)
        {
            var upsertStopwatch = Stopwatch.StartNew();
            if (plan.DbRows.Count == 0)
            {
                plan.Result.BulkInsertUsed = dbGateway.TryBulkInsertIrDataForEmptyLr2Id(lr2Id, plan.UpsertRows);
            }
            if (!plan.Result.BulkInsertUsed)
            {
                dbGateway.UpsertIrData(plan.UpsertRows);
            }
            upsertStopwatch.Stop();
            plan.Result.UpsertMs = upsertStopwatch.ElapsedMilliseconds;
        }
    }

    internal IrCacheRefreshResult ApplyPreparedRankingScoresRefreshPlanForLibrary(IrCacheRefreshPlan preparedPlan, string scoreDbPath, List<BMSScore> bmsScores, bool estimateOfflineScoreRanking)
    {
        IrCacheRefreshPlan plan = preparedPlan ?? new IrCacheRefreshPlan();
        ApplyRankingScoresRefreshPlan(plan, scoreDbPath, bmsScores, estimateOfflineScoreRanking);
        return plan.Result;
    }

    private IrCacheRefreshPlan BuildRankingScoresRefreshPlan(int lr2Id, string scoreDbPath, BmsLibraryDbGateway dbGateway)
    {
        var totalStopwatch = Stopwatch.StartNew();
        var plan = new IrCacheRefreshPlan();
        IrCacheRefreshResult result = plan.Result;
        if (lr2Id == 0 || string.IsNullOrWhiteSpace(scoreDbPath) || dbGateway == null)
        {
            return plan;
        }
        string cacheDirectoryPath;
        try
        {
            cacheDirectoryPath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(scoreDbPath), "..\\..\\Ir"));
        }
        catch
        {
            return plan;
        }
        if (!Directory.Exists(cacheDirectoryPath))
        {
            return plan;
        }
        IrDataLoadResult loadResult = LoadIrDataWithMetrics(lr2Id, dbGateway);
        List<LR2IRData> irDataDb = loadResult.Rows;
        result.DbReadMs = loadResult.DbReadMs;
        result.IrDataDbReadMs = loadResult.DbReadMs;
        result.IrDataMaterializeMs = loadResult.MaterializeMs;
        result.IrDataDbLockWaitMs = loadResult.DbLockWaitMs;
        if (irDataDb == null)
        {
            return plan;
        }
        plan.DbRows.AddRange(irDataDb.Where(data => data != null && !string.IsNullOrWhiteSpace(data.hash)));
        result.DbRows = plan.DbRows.Count;
        var indexStopwatch = Stopwatch.StartNew();
        var irDataByHash = new Dictionary<string, LR2IRData>(StringComparer.OrdinalIgnoreCase);
        foreach (LR2IRData data in plan.DbRows)
        {
            if (!irDataByHash.ContainsKey(data.hash))
            {
                irDataByHash.Add(data.hash, data);
            }
        }
        indexStopwatch.Stop();
        result.IndexBuildMs = indexStopwatch.ElapsedMilliseconds;

        ConcurrentBag<LR2IRData> irDataToBeCommitted = [];
        int reloadDegree = ResolveRankingCacheXmlReloadDegree();
        result.XmlReloadDegree = reloadDegree;
        var xmlCheckStopwatch = Stopwatch.StartNew();
        List<string> cacheFilePaths = [.. Directory.EnumerateFiles(cacheDirectoryPath)];
        result.CacheFilesScanned = cacheFilePaths.Count;
        var reloadTargets = cacheFilePaths.AsParallel().WithDegreeOfParallelism(reloadDegree).Where(delegate (string filePath)
        {
            try
            {
                string md5 = Path.GetFileNameWithoutExtension(filePath);
                if (!LR2SongDB.md5HashRegex.IsMatch(md5))
                {
                    return false;
                }
                irDataByHash.TryGetValue(md5, out LR2IRData current);
                if (current == null)
                {
                    return true;
                }
                DateTime lastWriteTime = File.GetLastWriteTime(filePath);
                if (current.lastcacheupdate == lastWriteTime)
                {
                    return false;
                }
                string tail = string.Empty;
                using (var reader = new StreamReader(filePath))
                {
                    tail = reader.Tail(33, 19);
                }
                tail = tail?.TrimEnd('\0') ?? string.Empty;
                if (!DateTime.TryParseExact(tail, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsedLastUpdate) || parsedLastUpdate > current.lastupdate)
                {
                    return true;
                }
                if (!current.lastcacheupdate.HasValue)
                {
                    current.lastcacheupdate = lastWriteTime;
                    irDataToBeCommitted.Add(current);
                }
                return false;
            }
            catch (Exception ex)
            {
                WarnRankingCacheFileFailure(ex, filePath, "reload-check");
                return false;
            }
        }).ToList();
        xmlCheckStopwatch.Stop();
        result.XmlCheckMs = xmlCheckStopwatch.ElapsedMilliseconds;

        var xmlReloadStopwatch = Stopwatch.StartNew();
        ReloadRankingCacheTargets(reloadTargets, lr2Id, reloadDegree, delegate (RankingCacheReloadResult reloadResult)
        {
            if (reloadResult == null)
            {
                return;
            }
            if (reloadResult.Failed)
            {
                result.XmlParseFailedCount++;
                return;
            }
            result.XmlScoresParsed += reloadResult.ScoresParsed;
            LR2IRData irData = reloadResult.IrData;
            if (irData == null)
            {
                result.XmlParseFailedCount++;
                return;
            }
            irDataToBeCommitted.Add(irData);
            plan.XmlRows.Add(irData);
            if (reloadResult.Lookup != null)
            {
                plan.XmlLookupsByHash[irData.hash] = reloadResult.Lookup;
            }
        });
        xmlReloadStopwatch.Stop();
        result.XmlReloadMs = xmlReloadStopwatch.ElapsedMilliseconds;
        result.CacheFilesReloaded = reloadTargets.Count;
        List<LR2IRData> upsertRows = [.. irDataToBeCommitted.Where(data => data != null)];
        result.IrDataUpsertCount = upsertRows.Count;
        plan.UpsertRows.AddRange(upsertRows);
        totalStopwatch.Stop();
        result.ElapsedMs = totalStopwatch.ElapsedMilliseconds;
        return plan;
    }

    private int ResolveRankingCacheXmlReloadDegree()
    {
        if (rankingCacheXmlReloadDegreeOverride.HasValue && rankingCacheXmlReloadDegreeOverride.Value > 0)
        {
            return rankingCacheXmlReloadDegreeOverride.Value;
        }
        return Math.Max(1, Environment.ProcessorCount - 1);
    }

    private void ReloadRankingCacheTargets(IEnumerable<string> reloadTargets, int lr2Id, int degree, Action<RankingCacheReloadResult> consumeResult)
    {
        List<string> targets = [.. (reloadTargets ?? [])];
        if (targets.Count == 0)
        {
            return;
        }
        int workerCount = Math.Max(1, Math.Min(degree, targets.Count));
        using var workQueue = new BlockingCollection<string>(workerCount * 2);
        using var resultQueue = new BlockingCollection<RankingCacheReloadResult>(workerCount * 4);
        Task collector = BlockingPipelineStage.Start(delegate
        {
            foreach (RankingCacheReloadResult result in resultQueue.GetConsumingEnumerable())
            {
                consumeResult(result);
            }
        });
        Task[] workers = [.. Enumerable.Range(0, workerCount).Select(_ => BlockingPipelineStage.Start(delegate
        {
            foreach (string filePath in workQueue.GetConsumingEnumerable())
            {
                resultQueue.Add(LoadRankingCacheSummary(filePath, lr2Id));
            }
        }))];
        foreach (string filePath in targets)
        {
            workQueue.Add(filePath);
        }
        workQueue.CompleteAdding();
        Task.WaitAll(workers);
        resultQueue.CompleteAdding();
        collector.Wait();
    }

    private RankingCacheReloadResult LoadRankingCacheSummary(string filePath, int lr2Id)
    {
        var result = new RankingCacheReloadResult();
        try
        {
            string md5 = Path.GetFileNameWithoutExtension(filePath);
            DateTime cacheLastWriteTime = File.GetLastWriteTime(filePath);
            string xml = File.ReadAllText(filePath, Encoding.GetEncoding("shift_jis"));
            if (TryParseRankingCacheSummary(xml, md5, lr2Id, cacheLastWriteTime, out LR2IRData irData, out int scoresParsed, out Lr2IrRankingLookup lookup))
            {
                result.IrData = irData;
                result.Lookup = lookup;
                result.ScoresParsed = scoresParsed;
                return result;
            }
        }
        catch (Exception ex)
        {
            WarnRankingCacheFileFailure(ex, filePath, "read-summary");
        }
        result.Failed = true;
        return result;
    }

    /// <summary>対象の非採用が決まったファイル失敗を診断し、純診断の失敗は元の対象結果へ加えません。</summary>
    private static void WarnRankingCacheFileFailure(Exception exception, string filePath, string phase)
    {
        try
        {
            NLogWrapper.FileLogger?.Warn(exception, "Ranking cache file " + phase + " failed path=" + filePath);
        }
        catch (Exception)
        {
            // 未採用の対象を処理するための診断であり、記録失敗によって結果を変えません。
        }
    }

    internal static bool TryParseRankingCacheSummary(string rankingXml, string md5, int lr2Id, DateTime cacheLastWriteTime, out LR2IRData irData, out int scoresParsed)
    {
        return TryParseRankingCacheSummary(rankingXml, md5, lr2Id, cacheLastWriteTime, out irData, out scoresParsed, out _);
    }

    private static bool TryParseRankingCacheSummary(string rankingXml, string md5, int lr2Id, DateTime cacheLastWriteTime, out LR2IRData irData, out int scoresParsed, out Lr2IrRankingLookup lookup)
    {
        irData = null;
        scoresParsed = 0;
        lookup = null;
        if (string.IsNullOrEmpty(rankingXml) || string.IsNullOrWhiteSpace(md5) || !LR2SongDB.md5HashRegex.IsMatch(md5))
        {
            return false;
        }
        if (!Lr2IrRankingCacheParser.TryParseSummary(rankingXml, md5, cacheLastWriteTime, lr2Id, out Lr2IrRankingParseResult result))
        {
            return false;
        }
        irData = result.IrData;
        scoresParsed = result.ScoresParsed;
        lookup = result.Lookup;
        return irData != null && scoresParsed > 0;
    }

    private void ApplyRankingScoresRefreshPlan(IrCacheRefreshPlan plan, string scoreDbPath, List<BMSScore> bmsScores, bool estimateOfflineScoreRanking)
    {
        if (plan == null || bmsScores == null)
        {
            return;
        }
        Dictionary<string, BMSScore> scoresByHash = BuildScoreIndex(bmsScores);

        var xmlUpdatedHashes = new HashSet<string>(plan.XmlRows.Where(data => data != null && !string.IsNullOrWhiteSpace(data.hash)).Select(data => data.hash), StringComparer.OrdinalIgnoreCase);
        int offlineEstimateXmlLoadCount = plan.Result.OfflineEstimateXmlLoadCount;
        foreach (LR2IRData irData in plan.DbRows)
        {
            if (irData != null && !xmlUpdatedHashes.Contains(irData.hash))
            {
                plan.XmlLookupsByHash.TryGetValue(
                    irData.hash,
                    out Lr2IrRankingLookup lookup);
                ApplyIrDataToScoresIndexed(
                    irData,
                    lookup,
                    scoreDbPath,
                    bmsScores,
                    scoresByHash,
                    estimateOfflineScoreRanking,
                    ref offlineEstimateXmlLoadCount,
                    allowLookupFileLoad: false);
                plan.Result.DbFallbackAppliedCount++;
            }
        }
        foreach (LR2IRData irData in plan.XmlRows)
        {
            if (irData == null)
            {
                continue;
            }
            plan.XmlLookupsByHash.TryGetValue(irData.hash, out Lr2IrRankingLookup lookup);
            ApplyIrDataToScoresIndexed(
                irData,
                lookup,
                scoreDbPath,
                bmsScores,
                scoresByHash,
                estimateOfflineScoreRanking,
                ref offlineEstimateXmlLoadCount,
                allowLookupFileLoad: false);
            plan.Result.XmlAppliedCount++;
        }
        plan.Result.OfflineEstimateXmlLoadCount = offlineEstimateXmlLoadCount;
    }

    private static Lr2IrRankingLookup EnsureRankingLookupLoaded(Lr2IrRankingLookup lookup, string cachePath, ref int loadCount)
    {
        if (lookup != null || string.IsNullOrWhiteSpace(cachePath) || !File.Exists(cachePath))
        {
            return lookup;
        }
        try
        {
            string rankingXml = File.ReadAllText(cachePath, Encoding.GetEncoding("shift_jis"));
            string md5 = Path.GetFileNameWithoutExtension(cachePath);
            if (Lr2IrRankingCacheParser.TryParseLookup(rankingXml, md5, File.GetLastWriteTime(cachePath), false, out Lr2IrRankingLookup loaded))
            {
                loadCount++;
                return loaded;
            }
        }
        catch
        {
        }
        return null;
    }
}
