using System;
using System.Collections.Generic;
using System.Linq;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;

namespace BeMusicSeeker.Models;

public class ChartPackage : LR2SongDBExtended.install
{
    private List<PackageChartEntry> chartEntries;

    private bool hasExplicitChartFiles;

    private readonly object installEstimationSnapshotLock = new();

    private PackageChartDiscoverySnapshot packageChartDiscoverySnapshot;

    private PackageInstallSurfaceSnapshot packageInstallSurfaceSnapshot;

    internal PendingEstimateDeferredReason DeferredEstimateReason { get; set; }

    /// <summary>発見・完全復元した元packageの寿命で保持する導入禁止条件です。導入先編集や未所持抽出では再評価しません。保存しません。</summary>
    internal bool HasResourceBearingNestedCharts { get; set; }

    /// <summary>取得した全譜面の完全性です。起動復元では全対象が完全な場合だけ公開します。</summary>
    internal bool HasCompleteChartDiscovery => hasExplicitChartFiles || packageChartDiscoverySnapshot?.IsComplete == true;

    /// <summary>確定後、受付権とモデル排他を解放してからパスとヘッダーを公開します。</summary>
    internal void PublishPath()
    {
        RaisePropertyChanged(nameof(path));
        PublishDisplayTitle();
    }

    /// <summary>代表entryの確定後にヘッダーだけを公開します。所属集合通知は発行しません。</summary>
    internal void PublishDisplayTitle() => RaisePropertyChanged(nameof(DisplayTitle));

    public string DisplayTitle
    {
        get
        {
            List<PackageChartEntry> entries = ChartEntries;
            if (entries.Count == 0)
            {
                return path ?? string.Empty;
            }

            ChartFile representativeChart = entries[0].Chart;
            return entries.Count > 1 ? representativeChart?.RawTitle ?? path ?? string.Empty : representativeChart?.Title ?? path ?? string.Empty;
        }
    }

    /// <summary>具体化済みの所属列が変わった時に、派生参照索引へだけ通知します。</summary>
    internal event Action<ChartPackage> ChartEntriesChanged;

    internal List<PackageChartEntry> ChartEntries
    {
        get
        {
            if (hasExplicitChartFiles)
            {
                return [.. chartEntries ?? []];
            }
            PackageChartDiscoverySnapshot snapshot = GetOrBuildPackageChartDiscoverySnapshot(out bool cacheHit);
            if (!cacheHit)
            {
                ChartEntriesChanged?.Invoke(this);
            }
            return snapshot.ChartEntries;
        }
    }

    internal bool RemoveChartEntries(Func<PackageChartEntry, bool> predicate)
    {
        if (predicate == null)
        {
            return false;
        }
        List<PackageChartEntry> currentEntries = ChartEntries;
        List<PackageChartEntry> nextEntries = [.. currentEntries.Where(entry => !predicate(entry))];
        if (nextEntries.Count == currentEntries.Count)
        {
            return false;
        }
        ReplaceChartEntries(nextEntries);
        return true;
    }

    /// <summary>確定した所属列を保持します。残存entryを複製せず、以後のパス変更で再探索しません。</summary>
    internal void ReplaceChartEntries(IEnumerable<PackageChartEntry> nextEntries)
    {
        List<PackageChartEntry> normalizedEntries = [.. NormalizeChartEntries(nextEntries)];
        lock (installEstimationSnapshotLock)
        {
            chartEntries = normalizedEntries;
            hasExplicitChartFiles = true;
        }
        ChartEntriesChanged?.Invoke(this);
    }

    /// <summary>既に取得した所属列だけを捕捉します。未取得のファイル探索や解析を開始しません。</summary>
    internal IReadOnlyList<PackageChartEntry> CaptureMaterializedChartEntries()
    {
        lock (installEstimationSnapshotLock)
        {
            return hasExplicitChartFiles ? [.. chartEntries ?? []] : packageChartDiscoverySnapshot?.ChartEntries ?? [];
        }
    }

    /// <summary>導入済み所属への加入時に、取得済み列を確定列へ移します。パス変更後も再探索へ戻しません。</summary>
    internal void RetainMaterializedChartEntries()
    {
        lock (installEstimationSnapshotLock)
        {
            if (!hasExplicitChartFiles && packageChartDiscoverySnapshot != null)
            {
                chartEntries = packageChartDiscoverySnapshot.ChartEntries;
                hasExplicitChartFiles = true;
            }
        }
    }

    private static IEnumerable<PackageChartEntry> NormalizeChartEntries(IEnumerable<PackageChartEntry> entries)
    {
        foreach (PackageChartEntry entry in entries ?? [])
        {
            PackageChartEntry snapshot = entry;
            if (snapshot?.Chart == null)
            {
                continue;
            }
            yield return snapshot;
        }
    }

    public ChartPackage()
    {
    }

    private ChartPackage(IEnumerable<PackageChartEntry> entries, bool hasExplicitChartEntries)
    {
        chartEntries = [.. (entries ?? []).Where(entry => entry?.Chart != null)];
        hasExplicitChartFiles = hasExplicitChartEntries;
    }

    internal static ChartPackage FromChartEntries(IEnumerable<PackageChartEntry> entries)
    {
        return new ChartPackage(entries, hasExplicitChartEntries: true);
    }

    /// <summary>同一対象列の事前捕捉入力を受け渡し、未捕捉時だけ共通builderで参照と配置を作ります。既知空列を再取得しません。</summary>
    /// <param name="excludeUnnecessaryInstallFiles">今回の導入で持ち込まない資源を同梱入力から除外します。</param>
    internal PackageInstallEstimationSnapshot GetOrBuildInstallEstimationSnapshotFromEntries(IEnumerable<PackageChartEntry> targetEntries, ChartResourceSnapshot definedResources = null,
        IReadOnlyList<(ChartResourceSnapshot Resources, string RelativeDirectory)> targetChartResources = null, bool excludeUnnecessaryInstallFiles = false)
    {
        PackageInstallSurfaceSnapshot installSurfaceSnapshot = GetOrBuildInstallEstimationSurfaceSnapshot(out bool sourceSurfaceCacheHit, excludeUnnecessaryInstallFiles);
        return PackageInstallEstimationSnapshotBuilder.Build(this, targetEntries, installSurfaceSnapshot, sourceSurfaceCacheHit, definedResources: definedResources, targetChartResources: targetChartResources);
    }

    /// <summary>同じpackage・対象entry列の同梱入力と配置付き要求を共有builderへ渡します。原参照と既知空の捕捉列を保持します。</summary>
    internal PackageInstallEstimationSnapshot BuildInstallEstimationSnapshotFromEntries(IEnumerable<PackageChartEntry> targetEntries, PackageInstallSurfaceSnapshot installSurfaceSnapshot, bool sourceSurfaceCacheHit, bool sourceSurfaceBatchHit = false, ChartResourceSnapshot definedResources = null,
        IReadOnlyList<(ChartResourceSnapshot Resources, string RelativeDirectory)> targetChartResources = null)
    {
        return PackageInstallEstimationSnapshotBuilder.Build(
            this,
            targetEntries,
            installSurfaceSnapshot,
            sourceSurfaceCacheHit,
            sourceSurfaceBatchHit,
            definedResources,
            targetChartResources);
    }

    internal void InvalidateInstallEstimationSnapshot()
    {
        lock (installEstimationSnapshotLock)
        {
            packageChartDiscoverySnapshot = null;
            packageInstallSurfaceSnapshot = null;
        }
    }

    /// <summary>入力パスと除外設定が一致する場合は、取得済みの同梱入力を共有します。</summary>
    internal PackageInstallSurfaceSnapshot GetOrBuildInstallEstimationSurfaceSnapshot(out bool cacheHit, bool excludeUnnecessaryInstallFiles)
    {
        lock (installEstimationSnapshotLock)
        {
            PackageInstallSurfaceSnapshot snapshot = CaptureInstallEstimationSurfaceSnapshotUnsafe(excludeUnnecessaryInstallFiles);
            cacheHit = snapshot != null;
            if (!cacheHit)
            {
                snapshot = PackageInstallEstimationSnapshotBuilder.BuildPackageInstallSurfaceSnapshot(path, excludeUnnecessaryInstallFiles);
                packageInstallSurfaceSnapshot = snapshot;
            }
            return snapshot;
        }
    }

    /// <summary>現在の入力パスに対応する取得済み同梱入力を読みます。除外設定を指定した場合は設定も一致する必要があります。未取得時に列挙を開始しません。</summary>
    internal PackageInstallSurfaceSnapshot CaptureInstallEstimationSurfaceSnapshot(bool? excludeUnnecessaryInstallFiles = null)
    {
        lock (installEstimationSnapshotLock)
        {
            return CaptureInstallEstimationSurfaceSnapshotUnsafe(excludeUnnecessaryInstallFiles);
        }
    }

    private PackageInstallSurfaceSnapshot CaptureInstallEstimationSurfaceSnapshotUnsafe(bool? excludeUnnecessaryInstallFiles)
        => (!excludeUnnecessaryInstallFiles.HasValue || packageInstallSurfaceSnapshot?.ExcludesUnnecessaryInstallFiles == excludeUnnecessaryInstallFiles)
            && string.Equals(packageInstallSurfaceSnapshot?.SourcePath, path ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            ? packageInstallSurfaceSnapshot : null;

    private PackageChartDiscoverySnapshot GetOrBuildPackageChartDiscoverySnapshot(out bool cacheHit)
    {
        lock (installEstimationSnapshotLock)
        {
            if (packageChartDiscoverySnapshot == null
                || !string.Equals(packageChartDiscoverySnapshot.SourcePath, path ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            {
                packageChartDiscoverySnapshot = PackageInstallEstimationSnapshotBuilder.BuildPackageChartDiscoverySnapshot(path);
                cacheHit = false;
                return packageChartDiscoverySnapshot ?? new PackageChartDiscoverySnapshot();
            }
            cacheHit = true;
            return packageChartDiscoverySnapshot;
        }
    }

}
