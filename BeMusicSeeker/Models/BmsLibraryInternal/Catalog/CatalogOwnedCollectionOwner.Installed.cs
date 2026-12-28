using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>
/// <see cref="CatalogOwnedCollectionOwner"/> が保持する installed chart lookup の状態です。
/// primary-only lookup と directory を含む full lookup を同じ owner で管理します。
/// </summary>
internal sealed partial class CatalogOwnedCollectionOwner
{
    private readonly object lockInstalledChartLookupIndex = new();

    private InstalledChartLookupIndexState installedChartLookupIndex = new();

    private bool installedChartLookupIndexInitialized;

    private long installedChartLookupGeneration;

    private Action<string> installedChartLookupStoreWorkObserver;

    // 主索引は集合の gate 内で構築と差分反映を行い、確定済みの増減を後から重ねて適用しない。
    private PrimaryHashLookupState installedPrimaryHashLookup = new();

    private bool installedPrimaryHashLookupInitialized;

    /// <summary>
    /// installed lookup root の実格納処理を記録する任意の内部 observer です。
    /// production では設定せず、設定時も owner へ再入しません。
    /// </summary>
    internal Action<string> InstalledChartLookupStoreWorkObserver
    {
        get => installedChartLookupStoreWorkObserver;
        set
        {
            installedChartLookupStoreWorkObserver = value;
            lock (lockInstalledChartLookupIndex)
            {
                installedChartLookupIndex.StoreWorkObserver = value;
            }
        }
    }

    /// <summary>
    /// installed full directory lookup が構築済みかを返します。
    /// </summary>
    /// <returns>構築済みなら true。</returns>
    internal bool IsInstalledChartLookupIndexInitialized()
    {
        lock (lockInstalledChartLookupIndex)
        {
            return installedChartLookupIndexInitialized;
        }
    }

    /// <summary>
    /// installed primary hash lookup が構築済みかを返します。
    /// </summary>
    /// <returns>構築済みなら true。</returns>
    internal bool IsInstalledPrimaryHashLookupInitialized()
    {
        lock (gate)
        {
            return installedPrimaryHashLookupInitialized;
        }
    }

    private void ClearPrimaryHashLookupUnsafe()
    {
        installedPrimaryHashLookup = new PrimaryHashLookupState();
        installedPrimaryHashLookupInitialized = false;
    }

    /// <summary>
    /// installed lookup の primary/full state を失効させ、次回要求で再構築します。
    /// 呼び出し側の currentness gate 内で実行します。
    /// </summary>
    internal void InvalidateInstalledChartLookup()
    {
        lock (gate)
        {
            ClearPrimaryHashLookupUnsafe();
        }
        lock (lockInstalledChartLookupIndex)
        {
            installedChartLookupIndex = new InstalledChartLookupIndexState
            {
                StoreWorkObserver = InstalledChartLookupStoreWorkObserver
            };
            installedChartLookupIndexInitialized = false;
            installedChartLookupGeneration++;
        }
    }

    /// <summary>
    /// 導入済みディレクトリの差分を反映します。主索引はカタログ確定時に更新済みなので、明示的な失効と診断だけを扱います。
    /// 呼び出し側の currentness gate 内で実行し、ログは state lock 解放後に発行します。
    /// </summary>
    /// <param name="mutation">適用する旧新 hash/path facts。</param>
    /// <param name="reason">mutation の理由。</param>
    /// <returns>state lock 解放後に発行するログ facts。</returns>
    internal IReadOnlyList<string> ApplyInstalledChartLookupMutation(
        InstalledChartLookupMutation mutation,
        string reason)
    {
        if (mutation == null || !mutation.HasChanges)
        {
            return Array.Empty<string>();
        }

        var logMessages = new List<string>();
        lock (gate)
        {
            if (installedPrimaryHashLookupInitialized)
            {
                if (mutation.RequiresFullInvalidate)
                {
                    ClearPrimaryHashLookupUnsafe();
                    logMessages.Add("installed_primary_hash_lookup update mode=full_invalidate reason=" + reason);
                }
                else
                {
                    logMessages.Add("installed_primary_hash_lookup update mode=incremental reason=" + reason
                        + " removed=" + mutation.Removed.Count
                        + " moved=" + mutation.Moved.Count
                        + " added=" + mutation.Added.Count
                        + " source=catalog_commit"
                        + " primaryHashes=" + installedPrimaryHashLookup.DistinctPrimaryHashCount);
                }
            }
        }

        lock (lockInstalledChartLookupIndex)
        {
            if (installedChartLookupIndexInitialized)
            {
                if (mutation.RequiresFullInvalidate)
                {
                    installedChartLookupIndex = new InstalledChartLookupIndexState
                    {
                        StoreWorkObserver = InstalledChartLookupStoreWorkObserver
                    };
                    installedChartLookupIndexInitialized = false;
                    logMessages.Add("installed_chart_lookup_index update mode=full_invalidate reason=" + reason);
                }
                else
                {
                    var stopwatch = Stopwatch.StartNew();
                    foreach (InstalledChartLookupMutationEntry entry in mutation.Removed)
                    {
                        installedChartLookupIndex.RemoveChart(entry.Path, entry.Md5, entry.Sha256);
                    }
                    foreach (InstalledChartLookupPathMutationEntry entry in mutation.Moved)
                    {
                        installedChartLookupIndex.MoveChart(entry.OldPath, entry.NewPath, entry.Md5, entry.Sha256);
                    }
                    foreach (InstalledChartLookupMutationEntry entry in mutation.Added)
                    {
                        installedChartLookupIndex.AddChart(entry.Path, entry.Md5, entry.Sha256);
                    }
                    stopwatch.Stop();
                    logMessages.Add("installed_chart_lookup_index update mode=incremental reason=" + reason
                        + " removed=" + mutation.Removed.Count
                        + " moved=" + mutation.Moved.Count
                        + " added=" + mutation.Added.Count
                        + " elapsedMs=" + stopwatch.ElapsedMilliseconds
                        + " hashes=" + installedChartLookupIndex.HashCount
                        + " primaryHashes=" + installedChartLookupIndex.DistinctPrimaryHashCount
                        + " dirRefs=" + installedChartLookupIndex.DirectoryReferenceCount);
                }
            }
            installedChartLookupGeneration++;
        }

        return logMessages;
    }

    /// <summary>主索引の準備結果です。種別件数と構築時間は今回構築した場合だけ記録します。</summary>
    internal readonly record struct PrimaryHashBuildResult(
        bool Built, bool BuiltOwnedHash, int PrimaryHashCount, long BuildMs, int BmsCount, int BmsonCount);

    /// <summary>
    /// 主索引を必要時だけ構築します。通常一覧の起動準備では両索引が未構築のときだけ所持索引も一緒に公開します。
    /// </summary>
    internal PrimaryHashBuildResult EnsureInstalledPrimaryHashLookupBuilt(
        Action<string> logOverride = null,
        bool warmOwnedHashIfCold = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (warmOwnedHashIfCold)
        {
            WaitForDigestMutationWindowIdle(cancellationToken);
        }

        PrimaryHashBuildResult result;
        using (warmOwnedHashIfCold ? WriteGate.GetReaderGuard() : null)
        {
            lock (gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (installedPrimaryHashLookupInitialized)
                {
                    return new(false, false, installedPrimaryHashLookup.DistinctPrimaryHashCount, 0, 0, 0);
                }

                var stopwatch = Stopwatch.StartNew();
                bool builtOwnedHash = false;
                int bmsCount = 0;
                int bmsonCount = 0;
                if (warmOwnedHashIfCold)
                {
                    lock (hashIndexSnapshotGate)
                    {
                        if (hashIndexRoot == null)
                        {
                            BuildHashIndexUnsafe(cancellationToken, buildPrimary: true, out bmsCount, out bmsonCount);
                            builtOwnedHash = true;
                        }
                    }
                }
                if (!builtOwnedHash)
                {
                    PrimaryHashLookupState primary = collection.CreatePrimaryHashLookupState(out bmsCount, out bmsonCount, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    installedPrimaryHashLookup = primary;
                    installedPrimaryHashLookupInitialized = true;
                }
                result = new(true, builtOwnedHash, installedPrimaryHashLookup.DistinctPrimaryHashCount,
                    stopwatch.ElapsedMilliseconds, bmsCount, bmsonCount);
            }
        }

        logOverride?.Invoke("installed_primary_hash_lookup build mode=full buildMs=" + result.BuildMs
            + " primaryHashes=" + result.PrimaryHashCount
            + " files=" + result.BmsCount
            + " bmson=" + result.BmsonCount
            + " rows=" + (result.BmsCount + result.BmsonCount)
            + " source=owned_collection_primary singleFlight=true");
        return result;
    }

    /// <summary>
    /// installed full directory lookup を必要時だけ構築します。
    /// </summary>
    /// <param name="storageRowsOwner">owned collection の canonical source。</param>
    /// <param name="logOverride">build 完了後に呼び出すログ callback。</param>
    internal void EnsureInstalledChartLookupIndexBuilt(
        CatalogOwnedCollectionOwner storageRowsOwner,
        Action<string> logOverride = null)
    {

        lock (lockInstalledChartLookupIndex)
        {
            if (installedChartLookupIndexInitialized)
            {
                return;
            }

            var stopwatch = Stopwatch.StartNew();
            InstalledChartLookupIndexState state;
            int bmsCount;
            int bmsonCount;
            lock (gate)
            {
                state = collection.CreateInstalledChartLookupIndexState(
                    out bmsCount,
                    out bmsonCount,
                    InstalledChartLookupStoreWorkObserver);
            }
            installedChartLookupIndex = state ?? new InstalledChartLookupIndexState();
            installedChartLookupIndex.StoreWorkObserver = InstalledChartLookupStoreWorkObserver;
            installedChartLookupIndexInitialized = true;
            stopwatch.Stop();
            logOverride?.Invoke("installed_chart_lookup_index build mode=full buildMs=" + stopwatch.ElapsedMilliseconds
                + " hashes=" + installedChartLookupIndex.HashCount
                + " primaryHashes=" + installedChartLookupIndex.DistinctPrimaryHashCount
                + " dirRefs=" + installedChartLookupIndex.DirectoryReferenceCount
                + " files=" + bmsCount
                + " bmson=" + bmsonCount
                + " rows=" + (bmsCount + bmsonCount)
                + " source=owned_collection_lightweight singleFlight=true");
        }
    }

    /// <summary>
    /// installed full lookup の snapshot と generation を同じ state lock で捕捉します。
    /// </summary>
    /// <param name="storageRowsOwner">owned collection の canonical source。</param>
    /// <param name="logOverride">build 完了後に呼び出すログ callback。</param>
    /// <returns>snapshot と対応する generation。</returns>
    internal (InstalledChartLookupIndexSnapshot Snapshot, long Generation)
        CreateInstalledChartLookupVersionedSnapshot(
            CatalogOwnedCollectionOwner storageRowsOwner,
            Action<string> logOverride = null)
    {
        EnsureInstalledChartLookupIndexBuilt(storageRowsOwner, logOverride);
        lock (lockInstalledChartLookupIndex)
        {
            return (installedChartLookupIndex.CreateSnapshot(), installedChartLookupGeneration);
        }
    }

    /// <summary>
    /// installed primary-only lookup が指定 chart を含むかを確認します。
    /// </summary>
    /// <param name="chart">照会する chart。</param>
    /// <param name="storageRowsOwner">owned collection の canonical source。</param>
    /// <param name="logOverride">必要な build のログ callback。</param>
    /// <returns>同じ primary hash の installed chart がある場合は true。</returns>
    internal bool ContainsInstalledChart(
        ChartFile chart,
        CatalogOwnedCollectionOwner storageRowsOwner,
        Action<string> logOverride = null)
    {
        string lookupKey = ChartLookupKey.GetPrimaryHash(chart);
        if (string.IsNullOrWhiteSpace(lookupKey))
        {
            return false;
        }

        EnsureInstalledPrimaryHashLookupBuilt(logOverride);
        lock (gate)
        {
            return installedPrimaryHashLookup.ContainsPrimaryHash(lookupKey);
        }
    }

    /// <summary>
    /// installed chart の既知 directory snapshot を返します。
    /// </summary>
    /// <param name="storageRowsOwner">owned collection の canonical source。</param>
    /// <param name="logOverride">必要な build のログ callback。</param>
    /// <returns>既知 directory の immutable view。</returns>
    internal IReadOnlyCollection<string> CreateInstalledChartKnownDirectorySnapshot(
        CatalogOwnedCollectionOwner storageRowsOwner,
        Action<string> logOverride = null)
    {
        EnsureInstalledChartLookupIndexBuilt(storageRowsOwner, logOverride);
        lock (lockInstalledChartLookupIndex)
        {
            return installedChartLookupIndex.CreateKnownChartDirectorySnapshot();
        }
    }

    /// <summary>
    /// primary hash に対応する installed directory を返します。
    /// </summary>
    /// <param name="lookupHash">照会する primary hash。</param>
    /// <param name="storageRowsOwner">owned collection の canonical source。</param>
    /// <param name="logOverride">必要な build のログ callback。</param>
    /// <returns>distinct directory の順序付き一覧。</returns>
    internal List<string> GetDistinctInstalledDirectoriesByPrimaryHash(
        string lookupHash,
        CatalogOwnedCollectionOwner storageRowsOwner,
        Action<string> logOverride = null)
    {
        if (string.IsNullOrWhiteSpace(lookupHash))
        {
            return [];
        }

        EnsureInstalledChartLookupIndexBuilt(storageRowsOwner, logOverride);
        lock (lockInstalledChartLookupIndex)
        {
            return [.. installedChartLookupIndex.GetDistinctDirectoriesByPrimaryHash(lookupHash)];
        }
    }

    /// <summary>
    /// chart の primary hash に対応する重複修復候補 path を返します。
    /// </summary>
    /// <param name="chart">修復対象 chart。</param>
    /// <param name="storageRowsOwner">owned collection の canonical source。</param>
    /// <param name="logOverride">必要な build のログ callback。</param>
    /// <returns>対象 chart 自身を除いた候補 path。</returns>
    internal IReadOnlyList<string> GetDuplicateInstallRepairPaths(
        ChartFile chart,
        CatalogOwnedCollectionOwner storageRowsOwner,
        Action<string> logOverride = null)
    {
        string lookupHash = ChartLookupKey.GetPrimaryHash(chart);
        if (string.IsNullOrWhiteSpace(lookupHash))
        {
            return [];
        }

        EnsureInstalledChartLookupIndexBuilt(storageRowsOwner, logOverride);
        lock (lockInstalledChartLookupIndex)
        {
            return installedChartLookupIndex.GetPathsByPrimaryHash(lookupHash)
                .Where(path => !string.Equals(path, chart.Path, StringComparison.OrdinalIgnoreCase))
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .ToArray();
        }
    }

    /// <summary>
    /// installed primary hash snapshot を除外 chart 付きで作成します。
    /// </summary>
    /// <param name="excluded">除外する chart。</param>
    /// <param name="storageRowsOwner">owned collection の canonical source。</param>
    /// <param name="reason">ログ用の理由。</param>
    /// <param name="operationId">ログ用の operation id。</param>
    /// <param name="logOverride">build / lookup のログ callback。</param>
    /// <returns>除外を反映した primary hash lookup。</returns>
    internal IPrimaryHashLookup CreateInstalledChartKeySnapshotExcludingCharts(
        IEnumerable<ChartFile> excluded,
        CatalogOwnedCollectionOwner storageRowsOwner,
        string reason = null,
        long operationId = 0L,
        Action<string> logOverride = null)
    {
        var stopwatch = Stopwatch.StartNew();
        var excludedKeyCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int excludedChartCount = 0;
        foreach (ChartFile item in excluded ?? [])
        {
            if (item == null)
            {
                continue;
            }
            excludedChartCount++;
            string key = ChartLookupKey.GetPrimaryHash(item);
            if (!string.IsNullOrWhiteSpace(key))
            {
                excludedKeyCount[key] = excludedKeyCount.TryGetValue(key, out int value) ? value + 1 : 1;
            }
        }

        PrimaryHashBuildResult build = EnsureInstalledPrimaryHashLookupBuilt(logOverride);
        IPrimaryHashLookup result;
        lock (gate)
        {
            result = installedPrimaryHashLookup.CreateExcludingLookup(excludedKeyCount);
        }
        stopwatch.Stop();
        if (!string.IsNullOrWhiteSpace(reason))
        {
            logOverride?.Invoke("installed_primary_hash_lookup excluding_snapshot reason=" + reason
                + " op=" + operationId
                + " elapsedMs=" + stopwatch.ElapsedMilliseconds
                + " coldBuild=" + build.Built
                + " buildMs=" + build.BuildMs
                + " excludedCharts=" + excludedChartCount
                + " excludedHashes=" + excludedKeyCount.Count
                + " primaryHashes=" + result.DistinctPrimaryHashCount
                + " files=" + build.BmsCount
                + " bmson=" + build.BmsonCount);
        }
        return result;
    }
}
