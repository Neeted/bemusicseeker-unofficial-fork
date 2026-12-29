using System.Collections.Generic;
using System.ComponentModel;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.ViewModels;

public sealed partial class PlaylistWorkspaceViewModel
{
    /// <summary>公開済みの外部一覧を固定し、登録済み表と言語の通知を画面寿命だけ接続します。</summary>
    internal PlaylistImportDialogViewModel CreatePlaylistImportDialogSession()
    {
        ExternalTableListSnapshot snapshot = CaptureExternalTableListSnapshot();
        List<PlaylistImportCandidate> candidates = [];
        void Visit(BMSTableSimpleCategorized node)
        {
            if (node.url?.IsAbsoluteUri == true)
            {
                candidates.Add(new(node.url, node.name, node.symbol ?? "", node.tag1 ?? "", node.tag2 ?? ""));
            }

            if (node.Children != null)
            {
                foreach (BMSTableSimpleCategorized child in node.Children)
                {
                    Visit(child);
                }
            }
        }
        if (snapshot.Catalog != null) { Visit(snapshot.Catalog); }

        var session = new PlaylistImportDialogViewModel(TryStartPlaylistImport, candidates, snapshot.State);
        void CatalogChanged(object sender, PlaylistCatalogChangedEventArgs e) => session.UpdateExisting(CapturePlaylistImportExistingTables());
        void CultureChanged(object sender, PropertyChangedEventArgs e) => session.RefreshCulture();
        session.UpdateExisting(CapturePlaylistImportExistingTables());
        ResourceService.Current.PropertyChanged += CultureChanged;
        PlaylistCatalogChanged += CatalogChanged;
        session.SetUnsubscribe(() =>
        {
            PlaylistCatalogChanged -= CatalogChanged;
            ResourceService.Current.PropertyChanged -= CultureChanged;
        });
        return session;
    }
}
