using System;
using System.Collections.Generic;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.ViewModels;

internal static class PlaylistContextMenuTargetResolver
{
    /// <summary>行と選択列から、元URLと照合に必要な条件を捕捉します。</summary>
    internal static PlaylistManualUrlTarget CaptureManualUrlTarget(object row, bool isDiffUrl)
    {
        Uri diff = GridRowResolver.GetUrlDiff(row);
        Uri url = isDiffUrl ? diff : GridRowResolver.GetUrl(row);
        return url is { IsAbsoluteUri: true } ? new PlaylistManualUrlTarget(
            url, GridRowResolver.GetPlaylistExternalPackageLookupMd5(row),
            isDiffUrl ? PlaylistPackageCandidateRole.Diff : PlaylistPackageCandidateRole.Body,
            !isDiffUrl && diff is { IsAbsoluteUri: true } && PlaylistUrlAcquisitionWorkflow.IsHttpOrHttpsUri(diff)) : null;
    }

    /// <summary>URL、目的、実MD5が同じ要求だけをまとめ、有効行の選択順を保持します。</summary>
    internal static List<PlaylistManualUrlTarget> BuildPlaylistUrlTargets(IEnumerable<object> rows, bool isDiffUrl)
    {
        var targets = new List<PlaylistManualUrlTarget>();
        var seen = new HashSet<(string Url, string Md5, PlaylistPackageCandidateRole Role, bool IsDependency)>();
        foreach (object row in rows ?? [])
        {
            PlaylistManualUrlTarget input = CaptureManualUrlTarget(row, isDiffUrl);
            if (input != null && seen.Add((input.Url.AbsoluteUri, input.Md5, input.Role, input.IsDependency)))
            {
                targets.Add(input);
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
