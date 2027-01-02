using System;
using System.Collections.Generic;
using System.Threading;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.ViewModels;

/// <summary>
/// Exposes only the library and playlist data required to build playlist-detail source rows.
/// </summary>
internal interface IPlaylistDetailDataSource
{
    int ChartInfoIndexVersion { get; }

    /// <summary>score ownerの現在確定位置です。sourceの反映済み位置とは区別します。</summary>
    int ScoreSnapshotVersion { get; }

    long CatalogRevision { get; }

    /// <summary>参照索引の排他を待たずに取得する最後の確定参照版です。表示値の捕捉とは区別します。</summary>
    long ReferenceRevision { get; }

    void EnsureEntriesLoaded(BMSTable table, string reason);

    /// <summary>同じ観測点のlookupと基準版を捕捉します。初回は最初の投影前に一回捕捉し、対象全entryで共有します。</summary>
    BMSLibrary.ScoreSnapshot GetScoreSnapshot();

    /// <summary>必要な候補と current を一つのカタログ読取り区間で捕捉します。</summary>
    CatalogReadSnapshot CapturePlaylistReadSnapshot(IEnumerable<PlaylistEntryLookupKey> keys, CancellationToken cancellationToken);

    /// <summary>事前準備専用に候補表を構築し、設置済みの再利用と失効による再構築回数を返します。</summary>
    PlaylistLibraryResolveIndexSnapshot PrewarmResolveIndex(
        CancellationToken cancellationToken,
        out bool cacheHit,
        out int staleRetryCount);

    BMSLibrary.PlaylistLibraryResolveIndexRuntimeState GetResolveIndexRuntimeState();

    /// <summary>未所持行の本体候補の索引を、構築済みでなければ一度だけ構築して設置します。取消されたら未構築のまま例外で終わります。</summary>
    BaseCandidateIndexPrepareResult PrepareBaseCandidateIndex(CancellationToken cancellationToken);

    /// <summary>現在の本体候補の索引への参照を返します。未構築（全置換の直後を含む）なら null です。排他を取らず、構築を起こしません。</summary>
    CatalogBaseCandidateIndex GetBaseCandidateIndex();

    BeMusicSeeker.Models.ChartDetails ResolveChartInfo(string sha256, string md5);

    /// <summary>捕捉済みentry、所持譜面、参照、個人成績と順位から詳細の元行を作ります。</summary>
    PlaylistDetailSourceRow CreateSourceRow(
        BMSTableEntry entry,
        ChartFile resolvedChart,
        ChartScoreSnapshot score,
        BeMusicSeeker.Models.ChartDetails chartInfo,
        LibraryChartRef resolvedChartRef,
        PlaylistEntryValue entryValue = null,
        long entryOrder = 0,
        ChartListReferenceInput referenceInput = null);
}

internal sealed class PlaylistDetailDataSource : IPlaylistDetailDataSource
{
    private readonly BMSLibrary library;

    private readonly BMSPlaylist playlists;

    private readonly MainChartRowProjectionOwner rowProjection;

    // 行ごとに委譲を作らず、全行が同じ提供関数を共有する。
    private readonly Func<string, string, IReadOnlyList<BaseCandidate>> baseCandidateProvider;
    private readonly Func<ChartFile, BeMusicSeeker.Models.ChartDetails> chartInfoProvider;

    internal PlaylistDetailDataSource(
        BMSLibrary library,
        BMSPlaylist playlists,
        MainChartRowProjectionOwner rowProjection)
    {
        this.library = library ?? throw new ArgumentNullException(nameof(library));
        this.playlists = playlists ?? throw new ArgumentNullException(nameof(playlists));
        this.rowProjection = rowProjection ?? throw new ArgumentNullException(nameof(rowProjection));
        baseCandidateProvider = this.library.FindBaseCandidates;
        chartInfoProvider = chart => rowProjection.ResolveChartInfo(library, chart);
    }

    /// <summary>確定結果の接続元が同じ library であることを検査する識別です。</summary>
    internal BMSLibrary Library => library;
    public int ChartInfoIndexVersion => library.ChartInfoIndexVersion;

    public int ScoreSnapshotVersion => library.GetScoreRuntimeStateForDiagnostics().SnapshotVersion;

    public long CatalogRevision => library.CatalogRevision;

    /// <inheritdoc/>
    public long ReferenceRevision => library.PlaylistReferenceRevision;

    public void EnsureEntriesLoaded(BMSTable table, string reason)
    {
        playlists.EnsurePlaylistEntriesLoaded(table, reason);
        // 初回の表示入力では通常一覧と同じ専門警告を準備します。差分投影ではこの入口を通りません。
        library.GetResourceHealthIndexSnapshotForView("playlist_detail_source");
    }

    public CatalogReadSnapshot CapturePlaylistReadSnapshot(IEnumerable<PlaylistEntryLookupKey> keys, CancellationToken cancellationToken)
        => library.CapturePlaylistCatalogReadSnapshot(keys, cancellationToken);

    public BMSLibrary.ScoreSnapshot GetScoreSnapshot()
    {
        return library.GetScoreSnapshotForDiagnostics();
    }

    /// <inheritdoc/>
    public PlaylistLibraryResolveIndexSnapshot PrewarmResolveIndex(
        CancellationToken cancellationToken,
        out bool cacheHit,
        out int staleRetryCount)
    {
        return library.PrewarmPlaylistLibraryResolveIndex(
            cancellationToken,
            out cacheHit,
            out staleRetryCount);
    }

    public BMSLibrary.PlaylistLibraryResolveIndexRuntimeState GetResolveIndexRuntimeState()
    {
        return library.GetPlaylistLibraryResolveIndexRuntimeState();
    }

    public BaseCandidateIndexPrepareResult PrepareBaseCandidateIndex(CancellationToken cancellationToken)
        => library.PrepareBaseCandidateIndex(cancellationToken);

    public CatalogBaseCandidateIndex GetBaseCandidateIndex() => library.BaseCandidateIndex;

    public BeMusicSeeker.Models.ChartDetails ResolveChartInfo(string sha256, string md5)
    {
        return library.ResolveChartInfo(sha256, md5);
    }

    /// <inheritdoc/>
    public PlaylistDetailSourceRow CreateSourceRow(
        BMSTableEntry entry,
        ChartFile resolvedChart,
        ChartScoreSnapshot score,
        BeMusicSeeker.Models.ChartDetails chartInfo,
        LibraryChartRef resolvedChartRef,
        PlaylistEntryValue entryValue = null,
        long entryOrder = 0,
        ChartListReferenceInput referenceInput = null)
    {
        PlaylistDetailSourceRow row = rowProjection.CreatePlaylistDetailSourceRow(
            library,
            entry,
            resolvedChart,
            score,
            chartInfo,
            resolvedChartRef,
            entryValue,
            entryOrder,
            referenceInput,
            resolvedChart == null ? ResourceHealthWarningProjection.Empty
                : library.TryGetCurrentResourceHealthWarningProjection(resolvedChart) ?? ResourceHealthWarningProjection.Empty,
            chartInfoProvider);
        row.BaseCandidateProvider = baseCandidateProvider;
        return row;
    }
}
