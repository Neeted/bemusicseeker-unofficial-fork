using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Properties;

namespace BeMusicSeeker.ViewModels;

public sealed partial class PlaylistWorkspaceViewModel
{
    /// <summary>特殊ノードの選択を捕捉し、所属表の未所持譜面を確認付き一括取得へ渡します。</summary>
    internal Task RunCurrentUnownedPlaylistAcquisitionAsync(bool collectAutomatically)
    {
        PlaylistDetailSelection selection = CapturePlaylistDetailSelection();
        return IsPlaylistDetailViewActive
            && !IsPlaylistSummaryMode
            && selection is { Filter: PlaylistDetailFilter.PlaylistNotOwnedFilterSelected, Table: not null }
            ? RunUnownedPlaylistAcquisitionAsync([selection.Table], collectAutomatically)
            : Task.CompletedTask;
    }

    /// <summary>選択表と確認用の表名を受付時に固定し、表示フィルターに依存せず選択表の未所持を取得します。</summary>
    internal Task RunUnownedPlaylistAcquisitionAsync(IEnumerable<BMSTable> tables, bool collectAutomatically)
        => TrackPlaylistUrlTask(async () =>
        {
            BMSLibrary library = getPlaylistLibrary();
            if (collectAutomatically && (library == null || !await CanConfirmPlaylistCollectionAsync(library).ConfigureAwait(true)))
            {
                return;
            }
            BMSPlaylist store = GetPlaylistStore();
            List<BMSTable> activeTables = ResolveCurrentPlaylistTables(store, tables.ToArray())
                ?? throw new InvalidOperationException(Resources.Msg_invalid_setting);
            string scope = activeTables.Count == 1
                ? string.Format(Resources.Playlist_acquisition_scope_table, activeTables[0].name)
                : string.Format(Resources.Playlist_acquisition_scope_tables, activeTables.Count);
            CancellationToken token = playlistUrlShutdownCancellation.Token;
            if (collectAutomatically)
            {
                (List<PlaylistCollectionTarget> targets, int excludedRows) = await Task.Run(() =>
                    PlaylistContextMenuTargetResolver.BuildPlaylistCollectionTargetsFromSnapshot(
                        CaptureUnownedPlaylistRows(activeTables, store, library, token)), token).ConfigureAwait(true);
                token.ThrowIfCancellationRequested();
                await RunPlaylistCollectionAsync(targets, excludedRows, library, scope).ConfigureAwait(true);
            }
            else
            {
                List<PlaylistManualUrlTarget> targets = await Task.Run(() =>
                    PlaylistContextMenuTargetResolver.BuildUnownedPlaylistDiffTargets(
                        CaptureUnownedPlaylistRows(activeTables, store, library, token)), token).ConfigureAwait(true);
                token.ThrowIfCancellationRequested();
                await RunPlaylistUrlBatchCoreAsync(targets, isDiffUrl: true, scope).ConfigureAwait(true);
            }
        }, isCollection: collectAutomatically);

    private static List<PlaylistUrlTargetRow> CaptureUnownedPlaylistRows(
        IReadOnlyList<BMSTable> tables, BMSPlaylist store, BMSLibrary library, CancellationToken token)
    {
        List<PlaylistEntryValue> entries = [];
        foreach (BMSTable table in tables)
        {
            token.ThrowIfCancellationRequested();
            store.EnsurePlaylistEntriesLoaded(table, "UnownedPlaylistAcquisition");
            foreach (PlaylistEntryChange entry in table.CaptureEntriesReadSnapshot().Entries)
            {
                token.ThrowIfCancellationRequested();
                if (IsDetailEntryInScope(entry.After, folder: null)) { entries.Add(entry.After); }
            }
        }

        if (entries.Count == 0) { return []; }
        CatalogReadSnapshot owned = library.CapturePlaylistCatalogReadSnapshot(entries.Select(LookupKey), token);
        List<PlaylistUrlTargetRow> rows = [];
        foreach (PlaylistEntryValue entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (!PlaylistDetailSourceRow.HasOwnedChart(owned.Resolve(LookupKey(entry))))
            {
                string md5 = entry.Md5?.Length == 32 ? entry.Md5 : null;
                rows.Add(new(md5, entry.EffectiveUrl, entry.EffectiveUrlDiff, entry.Title, entry.Artist));
            }
        }
        return rows;
    }
}
