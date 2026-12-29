using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.ViewModels;

public sealed partial class PlaylistWorkspaceViewModel
{
    private readonly object externalTableListLoadSyncRoot = new();

    private readonly ExternalDataCache externalDataCache;

    private ExternalTableListRequest externalTableListRequest;

    private bool externalTableListLoadShutdownRequested;

    private sealed record ExternalTableListSnapshot(
        BMSTableSimpleCategorized Catalog, PlaylistImportCatalogState State, string BodyHash = null)
    {
        internal static readonly ExternalTableListSnapshot NotStarted = new(null, PlaylistImportCatalogState.NotStarted);
    }

    private sealed class ExternalTableListRequest(Uri source, ExternalTableListSnapshot snapshot)
    {
        internal Uri Source { get; } = source;
        internal ExternalTableListSnapshot Snapshot { get; set; } = snapshot;
        internal Task CacheLoad { get; set; }
        internal CancellationTokenSource FetchCancellation { get; set; }
    }

    /// <summary>新規プレイリストを作成できるかを、既存の書込み状態から取得します。</summary>
    internal bool CanCreatePlaylist => !IsWriteLockHeldBMSTablesInitializeMin
        && !IsWriteLockHeldBMSTables && !IsWriteLockHeldAnyBMSTable;

    /// <summary>
    /// 操作解禁前に通常起動の取得元を捕捉します。先に開いた画面はこの取得元の保存版を待てます。
    /// </summary>
    internal void PrepareExternalTableCollection(Uri tableListUrl)
    {
        lock (externalTableListLoadSyncRoot)
        {
            if (!externalTableListLoadShutdownRequested && tableListUrl != null)
            {
                externalTableListRequest ??= new(tableListUrl, ExternalTableListSnapshot.NotStarted);
            }
        }
    }

    /// <summary>
    /// 起動後の取得と共有する保存版の読込み・公開だけを待ちます。
    /// </summary>
    internal Task WaitForExternalTableCollectionCacheAsync()
    {
        lock (externalTableListLoadSyncRoot)
        {
            return externalTableListRequest == null ? Task.CompletedTask : StartExternalTableListCacheLoad(externalTableListRequest);
        }
    }

    /// <summary>
    /// 保存版を先に公開し、取得した本文に変更があれば公開・保存します。終了受付の閉鎖後は取得しません。
    /// </summary>
    /// <param name="tableListUrl">取得先として捕捉したカタログURI。</param>
    /// <param name="fetchTableListBodyAsync">一覧本文の非同期取得の境界。</param>
    internal async Task LoadExternalTableCollectionAsync(
        Uri tableListUrl, Func<Uri, CancellationToken, Task<string>> fetchTableListBodyAsync)
    {
        ArgumentNullException.ThrowIfNull(tableListUrl);
        ArgumentNullException.ThrowIfNull(fetchTableListBodyAsync);

        ExternalTableListRequest request;
        CancellationTokenSource previousCancellation = null;
        CancellationTokenSource currentCancellation;
        Task cacheLoad;
        lock (externalTableListLoadSyncRoot)
        {
            if (externalTableListLoadShutdownRequested) { return; }
            ExternalTableListRequest previous = externalTableListRequest;
            bool sameSource = previous != null && (
                previous.Source.IsAbsoluteUri && tableListUrl.IsAbsoluteUri
                    ? PlaylistUrlCompletionSupport.UriEquals(previous.Source, tableListUrl)
                    : previous.Source.Equals(tableListUrl));
            if (!sameSource || previous.FetchCancellation != null)
            {
                previousCancellation = previous?.FetchCancellation;
                ExternalTableListSnapshot snapshot = sameSource && previous.Snapshot.State == PlaylistImportCatalogState.Loaded
                    ? previous.Snapshot : ExternalTableListSnapshot.NotStarted;
                externalTableListRequest = new(tableListUrl, snapshot);
            }
            request = externalTableListRequest;
            currentCancellation = new();
            request.FetchCancellation = currentCancellation;
            cacheLoad = StartExternalTableListCacheLoad(request);
        }

        CancellationToken token = currentCancellation.Token;
        try
        {
            CancelExternalTableListLoad(previousCancellation);
            await cacheLoad.ConfigureAwait(false);
            if (!IsCurrentExternalTableListRequest(request)) { return; }

            ExternalTableListSnapshot previousSnapshot = request.Snapshot;
            if (previousSnapshot.State != PlaylistImportCatalogState.Loaded)
            {
                await ApplyExternalTableListSnapshotAsync(request, new(null, PlaylistImportCatalogState.Loading)).ConfigureAwait(false);
            }
            if (!IsCurrentExternalTableListRequest(request)) { return; }

            string body;
            ExternalTableListSnapshot snapshot;
            try
            {
                body = await fetchTableListBodyAsync(tableListUrl, token).ConfigureAwait(false);
                if (!IsCurrentExternalTableListRequest(request)) { return; }
                string hash = ExternalDataCache.Hash(body);
                if (previousSnapshot.BodyHash == hash) { return; }
                snapshot = ParseExternalTableListSnapshot(body, hash);
            }
            // 本文の期限切れは HTTP の期限用トークンによる取消として届きます。
            catch (Exception failure) when (failure is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException
                or FormatException or NotSupportedException
                || (failure is OperationCanceledException && !token.IsCancellationRequested))
            {
                externalPlaylistImportWarningLog(failure, "External table-list catalog load failed.");
                await ApplyExternalTableListSnapshotAsync(request, new(null, PlaylistImportCatalogState.Failed)).ConfigureAwait(false);
                return;
            }

            await ApplyExternalTableListSnapshotAsync(request, snapshot).ConfigureAwait(false);
            externalDataCache?.Write(ExternalDataKind.TableList, tableListUrl, body,
                () => IsCurrentExternalTableListRequest(request));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 終了・置換では既に要求が退役しています。
        }
        finally
        {
            lock (externalTableListLoadSyncRoot)
            {
                request.FetchCancellation = null;
            }
            currentCancellation.Dispose();
        }
    }

    /// <summary>
    /// 協調終了時に同じ画面寿命での取得受付を不可逆に閉じ、実行中の取得へ取消を届けます。
    /// </summary>
    internal void CancelExternalTableCollectionLoadForShutdown()
    {
        CancellationTokenSource cancellation;
        lock (externalTableListLoadSyncRoot)
        {
            externalTableListLoadShutdownRequested = true;
            cancellation = externalTableListRequest?.FetchCancellation;
            externalTableListRequest = null;
        }
        CancelExternalTableListLoad(cancellation);
    }

    // 呼出し側は一覧のロックを保持します。画面の入口からも同じ読込みを起動でき、I/O は UI スレッド外で行います。
    private Task StartExternalTableListCacheLoad(ExternalTableListRequest request)
    {
        return request.CacheLoad ??= externalDataCache == null
            || request.Source is not { IsAbsoluteUri: true, Scheme: "http" or "https" }
            || request.Snapshot.State == PlaylistImportCatalogState.Loaded
            ? Task.CompletedTask : Task.Run(() => LoadExternalTableListCacheAsync(request));
    }

    private async Task LoadExternalTableListCacheAsync(ExternalTableListRequest request)
    {
        string body = externalDataCache.Read(ExternalDataKind.TableList, request.Source);
        if (body == null) { return; }

        ExternalTableListSnapshot snapshot;
        try
        {
            snapshot = ParseExternalTableListSnapshot(body, ExternalDataCache.Hash(body));
        }
        catch (FormatException failure)
        {
            externalPlaylistImportWarningLog(failure, "External table-list cache could not be parsed.");
            return;
        }
        await ApplyExternalTableListSnapshotAsync(request, snapshot).ConfigureAwait(false);
    }

    private Task ApplyExternalTableListSnapshotAsync(ExternalTableListRequest request, ExternalTableListSnapshot snapshot)
    {
        return playlistRestoreUiApplyScheduler(() =>
        {
            lock (externalTableListLoadSyncRoot)
            {
                if (ReferenceEquals(externalTableListRequest, request)
                    && (snapshot.State == PlaylistImportCatalogState.Loaded || request.Snapshot.State != PlaylistImportCatalogState.Loaded))
                {
                    request.Snapshot = snapshot;
                }
            }
        });
    }

    private ExternalTableListSnapshot CaptureExternalTableListSnapshot()
    {
        lock (externalTableListLoadSyncRoot)
        {
            return externalTableListRequest?.Snapshot ?? ExternalTableListSnapshot.NotStarted;
        }
    }

    private bool IsCurrentExternalTableListRequest(ExternalTableListRequest request)
    {
        lock (externalTableListLoadSyncRoot)
        {
            return ReferenceEquals(externalTableListRequest, request);
        }
    }

    private static void CancelExternalTableListLoad(CancellationTokenSource cancellation)
    {
        if (cancellation == null) { return; }
        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static ExternalTableListSnapshot ParseExternalTableListSnapshot(string body, string hash)
    {
        BMSTableSimpleCategorized catalog = BuildExternalTableListCatalog(BMSPlaylist.ParseTableInfoJson(body));
        return new(catalog, PlaylistImportCatalogState.Loaded, hash);
    }

    /// <summary>
    /// 既存の一覧順序規則を維持し、二段階の分類階層を構築します。
    /// </summary>
    internal static BMSTableSimpleCategorized BuildExternalTableListCatalog(
        IEnumerable<BMSTableSimple> tableInfo)
    {
        List<BMSTableSimple> entries = [.. tableInfo];
        var catalog = new BMSTableSimpleCategorized
        {
            Children = [.. entries
                .Select(table => table.tag1)
                .Distinct()
                .Select(name => new BMSTableSimpleCategorized
                {
                    name = name
                })]
        };

        foreach (BMSTableSimpleCategorized group in catalog.Children)
        {
            string tag1 = group.name;
            group.Children = [.. entries
                .Where(table => table.tag1 == tag1 && string.IsNullOrWhiteSpace(table.tag2))
                .Select(table => new BMSTableSimpleCategorized(table))];

            List<BMSTableSimple> nestedEntries = [.. entries
                .Where(table => table.tag1 == tag1 && !string.IsNullOrWhiteSpace(table.tag2))];
            foreach (string tag2 in nestedEntries
                .Select(table => table.tag2)
                .Distinct()
                .OrderBy(value => value))
            {
                group.Children.Add(new BMSTableSimpleCategorized
                {
                    name = tag2,
                    Children = [.. nestedEntries
                        .Where(table => table.tag2 == tag2)
                        .Select(table => new BMSTableSimpleCategorized(table))
                        .OrderBy(table => table.name)]
                });
            }
        }

        return catalog;
    }
}
