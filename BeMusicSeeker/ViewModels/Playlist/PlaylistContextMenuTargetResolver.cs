using System;
using System.Collections.Generic;
using System.Linq;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.ViewModels;

/// <summary>クリック時に確定する取得用のハッシュと、同じ明細の有効URLです。</summary>
internal readonly record struct PlaylistUrlTargetRow(string Md5, Uri Url, Uri DiffUrl);

internal static class PlaylistContextMenuTargetResolver
{
    private static PlaylistUrlTargetRow CaptureRow(object row)
        => new(GridRowResolver.GetPlaylistExternalPackageLookupMd5(row),
            GridRowResolver.GetUrl(row), GridRowResolver.GetUrlDiff(row));

    /// <summary>行と選択列から、元URLと照合に必要な条件を捕捉します。</summary>
    internal static PlaylistManualUrlTarget CaptureManualUrlTarget(object row, bool isDiffUrl)
        => CaptureManualUrlTarget(CaptureRow(row), isDiffUrl);

    private static PlaylistManualUrlTarget CaptureManualUrlTarget(PlaylistUrlTargetRow row, bool isDiffUrl)
    {
        Uri diff = row.DiffUrl;
        Uri url = isDiffUrl ? diff : row.Url;
        return url is { IsAbsoluteUri: true } ? new PlaylistManualUrlTarget(
            url, row.Md5,
            isDiffUrl ? PlaylistPackageCandidateRole.Diff : PlaylistPackageCandidateRole.Body,
            !isDiffUrl && diff is { IsAbsoluteUri: true } && PlaylistUrlAcquisitionWorkflow.IsHttpOrHttpsUri(diff)) : null;
    }

    /// <summary>URL、目的、実MD5が同じ要求だけをまとめ、有効行の選択順を保持します。</summary>
    internal static List<PlaylistManualUrlTarget> BuildPlaylistUrlTargets(IEnumerable<object> rows, bool isDiffUrl)
        => BuildPlaylistUrlTargets((rows ?? []).Select(CaptureRow), isDiffUrl);

    /// <summary>表の未所持明細から、有効な差分URLを既存の一括取得条件でまとめます。</summary>
    internal static List<PlaylistManualUrlTarget> BuildUnownedPlaylistDiffTargets(IEnumerable<PlaylistUrlTargetRow> rows)
        => BuildPlaylistUrlTargets(rows, isDiffUrl: true, httpOnly: true);

    private static List<PlaylistManualUrlTarget> BuildPlaylistUrlTargets(IEnumerable<PlaylistUrlTargetRow> rows, bool isDiffUrl, bool httpOnly = false)
    {
        var targets = new List<PlaylistManualUrlTarget>();
        var seen = new HashSet<(string Url, string Md5, PlaylistPackageCandidateRole Role, bool IsDependency)>();
        foreach (PlaylistUrlTargetRow row in rows)
        {
            PlaylistManualUrlTarget input = CaptureManualUrlTarget(row, isDiffUrl);
            if (input != null && (!httpOnly || PlaylistUrlAcquisitionWorkflow.IsHttpOrHttpsUri(input.Url))
                && seen.Add((input.Url.AbsoluteUri, input.Md5, input.Role, input.IsDependency)))
            {
                targets.Add(input);
            }
        }
        return targets;
    }

    /// <summary>有効MD5の初出順と、選択時点の行ごとの本体・差分URLの対応を固定します。</summary>
    internal static List<PlaylistCollectionTarget> BuildPlaylistCollectionTargets(IEnumerable<object> rows)
        => BuildPlaylistCollectionTargetsFromSnapshot((rows ?? []).Select(CaptureRow));

    /// <summary>固定した明細をMD5でまとめて、明細ごとのURLペアを収集へ渡します。</summary>
    internal static List<PlaylistCollectionTarget> BuildPlaylistCollectionTargetsFromSnapshot(IEnumerable<PlaylistUrlTargetRow> rows)
    {
        var targets = new List<PlaylistCollectionTarget>();
        var byMd5 = new Dictionary<string, List<PlaylistCollectionRowUrls>>(StringComparer.OrdinalIgnoreCase);
        foreach (PlaylistUrlTargetRow row in rows)
        {
            string md5 = row.Md5;
            if (string.IsNullOrWhiteSpace(md5)) { continue; }
            if (!byMd5.TryGetValue(md5, out List<PlaylistCollectionRowUrls> urls))
            {
                byMd5.Add(md5, urls = []);
                targets.Add(new PlaylistCollectionTarget(md5, urls.AsReadOnly()));
            }
            var pair = new PlaylistCollectionRowUrls(row.Url, row.DiffUrl);
            urls.Add(pair);
        }
        return targets;
    }
}
