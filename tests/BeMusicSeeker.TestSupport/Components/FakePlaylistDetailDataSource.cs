using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.TestSupport.Components;


internal sealed class FakePlaylistDetailDataSource : IPlaylistDetailDataSource
{
    internal int EnsureEntriesLoadedCallCount { get; private set; }

    internal int ResolveIndexCallCount { get; private set; }

    internal PlaylistLibraryResolveIndexSnapshot ResolveIndexSnapshot { get; set; } = PlaylistLibraryResolveIndexSnapshot.Empty;

    internal BMSLibrary.PlaylistLibraryResolveIndexRuntimeState RuntimeState { get; set; } = new();

    internal BeMusicSeeker.Models.ChartDetails ChartInfo { get; set; } = null!;

    internal BMSLibrary.ScoreSnapshot ScoreSnapshot { get; set; } = null!;

    internal Action? EnsureEntriesLoadedAction { get; set; }

    internal Action? ResolveIndexAction { get; set; }

    /// <summary>索引の準備に関わる呼出しの順序です。参照解決索引は "resolve_index"、本体候補は "base_candidates" を記録します。</summary>
    internal List<string> PrepareCallOrder { get; } = [];

    internal int BaseCandidatePrepareCallCount { get; private set; }

    /// <summary>本体候補の構築の最中に実行する処理です。取消の観測や構築の停止に使います。</summary>
    internal Action? PrepareBaseCandidateAction { get; set; }

    internal BaseCandidateIndexPrepareResult BaseCandidatePrepareResult { get; set; } = BaseCandidateIndexPrepareResult.Cached;

    internal CancellationToken LastResolveIndexCancellationToken { get; private set; }

    internal int CurrentChartInfoIndexVersion { get; set; } = 1;
    public int ChartInfoIndexVersion => CurrentChartInfoIndexVersion;

    public int ScoreSnapshotVersion => 1;

    /// <summary>他の入力版から導出せず、テストが独立して指定する現在確定参照版です。</summary>
    public long ReferenceRevision { get; set; }

    internal long? CurrentCatalogRevision { get; set; }

    public long CatalogRevision => CurrentCatalogRevision ?? ResolveIndexSnapshot.CatalogRevision;

    public void EnsureEntriesLoaded(BMSTable table, string reason)
    {
        EnsureEntriesLoadedCallCount++;
        EnsureEntriesLoadedAction?.Invoke();
    }

    internal CatalogReadSnapshot CatalogSnapshot { get; set; } = new(0, new Dictionary<OwnedChartToken, ChartFile>());

    public CatalogReadSnapshot CapturePlaylistReadSnapshot(IEnumerable<PlaylistEntryLookupKey> keys, CancellationToken cancellationToken)
    {
        var resolved = new Dictionary<PlaylistEntryLookupKey, LibraryChartRef>(CatalogReadSnapshot.LookupKeyComparer);
        foreach (PlaylistEntryLookupKey key in keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            resolved[key] = ResolveIndexSnapshot.ResolveChartForPlaylistLookupKey(key);
        }
        return new CatalogReadSnapshot((int)CatalogRevision, new Dictionary<OwnedChartToken, ChartFile>(CatalogSnapshot.Charts), resolved);
    }

    public BMSLibrary.ScoreSnapshot GetScoreSnapshot()
    {
        return ScoreSnapshot;
    }

    /// <inheritdoc/>
    public PlaylistLibraryResolveIndexSnapshot PrewarmResolveIndex(
        CancellationToken cancellationToken,
        out bool cacheHit,
        out int staleRetryCount)
    {
        ResolveIndexCallCount++;
        PrepareCallOrder.Add("resolve_index");
        LastResolveIndexCancellationToken = cancellationToken;
        ResolveIndexAction?.Invoke();
        cacheHit = true;
        staleRetryCount = 0;
        return ResolveIndexSnapshot;
    }

    public BMSLibrary.PlaylistLibraryResolveIndexRuntimeState GetResolveIndexRuntimeState()
    {
        return RuntimeState;
    }

    public BaseCandidateIndexPrepareResult PrepareBaseCandidateIndex(CancellationToken cancellationToken)
    {
        BaseCandidatePrepareCallCount++;
        PrepareCallOrder.Add("base_candidates");
        PrepareBaseCandidateAction?.Invoke();
        cancellationToken.ThrowIfCancellationRequested();
        return BaseCandidatePrepareResult;
    }

    /// <summary>現在の索引としてテストが返す本体候補の索引です。未構築を表す null が既定です。</summary>
    internal CatalogBaseCandidateIndex? BaseCandidateIndex { get; set; }

    public CatalogBaseCandidateIndex? GetBaseCandidateIndex() => BaseCandidateIndex;

    /// <summary>譜面情報の値を読んだ後、返す前に実行する処理です。照会の途中での索引の更新を再現します。</summary>
    internal Action? ResolveChartInfoAction { get; set; }

    public BeMusicSeeker.Models.ChartDetails ResolveChartInfo(string sha256, string md5)
    {
        BeMusicSeeker.Models.ChartDetails captured = ChartInfo;
        ResolveChartInfoAction?.Invoke();
        return captured;
    }

    public PlaylistDetailSourceRow CreateSourceRow(
        BMSTableEntry entry,
        ChartFile resolvedChart,
        ChartScoreSnapshot score,
        BeMusicSeeker.Models.ChartDetails chartInfo,
        LibraryChartRef resolvedChartRef,
        PlaylistEntryValue? entryValue = null,
        long entryOrder = 0,
        ChartListReferenceInput? referenceInput = null)
    {
        return new PlaylistDetailSourceRow(
            entry,
            resolvedChart,
            scoreSnapshot: score,
            entryChartInfo: chartInfo,
            resolvedChartRef: resolvedChartRef,
            entryValue: entryValue,
            entryOrder: entryOrder);
    }
}
