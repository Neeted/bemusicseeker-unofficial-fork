using System;
using System.Collections.Generic;

namespace BeMusicSeeker.ViewModels;

internal static class PlaylistContextMenuTargetResolver
{
    internal static List<Uri> BuildPlaylistUrlTargets(IEnumerable<object> rows, bool isDiffUrl)
    {
        var targets = new List<Uri>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (object row in rows ?? [])
        {
            Uri url = isDiffUrl ? GridRowResolver.GetUrlDiff(row) : GridRowResolver.GetUrl(row);
            if (url == null || !url.IsAbsoluteUri)
            {
                continue;
            }
            string key = url.ToString();
            if (seen.Add(key))
            {
                targets.Add(url);
            }
        }
        return targets;
    }

    /// <summary>有効MD5の初出順と、選択時点の行ごとの本体・差分URLの対応を固定します。</summary>
    internal static List<PlaylistCollectionTarget> BuildPlaylistCollectionTargets(IEnumerable<object> rows)
    {
        var targets = new List<PlaylistCollectionTarget>();
        var byMd5 = new Dictionary<string, List<PlaylistCollectionRowUrls>>(StringComparer.OrdinalIgnoreCase);
        foreach (object row in rows ?? [])
        {
            string md5 = GridRowResolver.GetPlaylistExternalPackageLookupMd5(row);
            if (string.IsNullOrWhiteSpace(md5)) { continue; }
            if (!byMd5.TryGetValue(md5, out List<PlaylistCollectionRowUrls> urls))
            {
                byMd5.Add(md5, urls = []);
                targets.Add(new PlaylistCollectionTarget(md5, urls.AsReadOnly()));
            }
            var pair = new PlaylistCollectionRowUrls(GridRowResolver.GetUrl(row), GridRowResolver.GetUrlDiff(row));
            urls.Add(pair);
        }
        return targets;
    }
}
