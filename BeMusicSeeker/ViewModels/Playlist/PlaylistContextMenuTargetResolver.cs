using System;
using System.Collections.Generic;
using System.Linq;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.ViewModels;

/// <summary>クリック時に確定する取得用のハッシュと、同じ明細のURL・生タイトル・作者です。</summary>
internal readonly record struct PlaylistUrlTargetRow(string Md5, Uri Url, Uri DiffUrl, string RawTitle = null, string RawArtist = null);

internal static class PlaylistContextMenuTargetResolver
{
    private static PlaylistUrlTargetRow CaptureRow(object row)
        => new(GridRowResolver.GetPlaylistExternalPackageLookupMd5(row),
            GridRowResolver.GetUrl(row), GridRowResolver.GetUrlDiff(row), GridRowResolver.GetPlaylistEntry(row)?.title);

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
            !isDiffUrl && diff is { IsAbsoluteUri: true } && PlaylistUrlAcquisitionWorkflow.IsHttpOrHttpsUri(diff), row.RawTitle) : null;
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

    /// <summary>明細の有効MD5を優先し、明細に使えるMD5がなければ解決済み譜面のMD5を使います。</summary>
    internal static string GetCollectionMd5(object row)
    {
        BMSTableEntry entry = GridRowResolver.GetPlaylistEntry(row);
        return IsCollectionEntry(entry) ? GetCollectionMd5(row, entry.md5) : null;
    }

    private static bool IsCollectionEntry(BMSTableEntry entry)
        => entry != null && entry.md5 != BMSTableEntry.DUMMY_MD5_FOR_EMPTY_FOLDER;

    private static string GetCollectionMd5(object row, string entryMd5)
        => ValidateCollectionMd5(entryMd5) ?? ValidateCollectionMd5(row switch
        {
            PlaylistDetailRow detail => detail.OwnedCurrent?.Md5,
            PlaylistDetailSourceRow source => source.OwnedCurrent?.Md5,
            _ => null
        });

    private static string ValidateCollectionMd5(string md5)
        => md5 != BMSTableEntry.DUMMY_MD5_FOR_EMPTY_FOLDER && PlaylistCollectionJson.IsChartMd5(md5) ? md5 : null;

    /// <summary>選択明細をMD5でまとめ、本体・差分URL、最初の非空タイトルを持つ明細の曲名・作者、除外した明細数を返します。</summary>
    internal static (List<PlaylistCollectionTarget> Targets, int ExcludedRows) BuildPlaylistCollectionTargets(IEnumerable<object> rows)
        => GroupCollectionTargets(CaptureCollectionRows(rows ?? []));

    private static IEnumerable<PlaylistUrlTargetRow> CaptureCollectionRows(IEnumerable<object> rows)
    {
        foreach (object row in rows)
        {
            BMSTableEntry entry = GridRowResolver.GetPlaylistEntry(row);
            if (IsCollectionEntry(entry))
            {
                yield return new(GetCollectionMd5(row, entry.md5), GridRowResolver.GetUrl(row), GridRowResolver.GetUrlDiff(row), entry.title, entry.artist);
            }
        }
    }

    /// <summary>固定した候補明細を有効MD5でまとめ、除外した明細は重複除去前の行単位で数えます。</summary>
    internal static (List<PlaylistCollectionTarget> Targets, int ExcludedRows) BuildPlaylistCollectionTargetsFromSnapshot(IEnumerable<PlaylistUrlTargetRow> rows)
        => GroupCollectionTargets(rows.Select(row => row with { Md5 = ValidateCollectionMd5(row.Md5) }));

    private static (List<PlaylistCollectionTarget> Targets, int ExcludedRows) GroupCollectionTargets(IEnumerable<PlaylistUrlTargetRow> rows)
    {
        var targets = new List<PlaylistCollectionTarget>();
        var byMd5 = new Dictionary<string, (int Index, List<PlaylistCollectionRowUrls> Urls)>(StringComparer.OrdinalIgnoreCase);
        int excludedRows = 0;
        foreach (PlaylistUrlTargetRow row in rows)
        {
            string md5 = row.Md5;
            if (md5 == null)
            {
                excludedRows++;
                continue;
            }
            string rawTitle = string.IsNullOrWhiteSpace(row.RawTitle) ? null : row.RawTitle;
            if (!byMd5.TryGetValue(md5, out (int Index, List<PlaylistCollectionRowUrls> Urls) group))
            {
                group = (targets.Count, []);
                byMd5.Add(md5, group);
                targets.Add(new PlaylistCollectionTarget(md5, group.Urls.AsReadOnly(), rawTitle, rawTitle == null ? null : row.RawArtist));
            }
            else if (targets[group.Index].RawTitle == null && rawTitle != null)
            {
                targets[group.Index] = targets[group.Index] with { RawTitle = rawTitle, RawArtist = row.RawArtist };
            }
            group.Urls.Add(new PlaylistCollectionRowUrls(row.Url, row.DiffUrl));
        }
        return (targets, excludedRows);
    }
}
