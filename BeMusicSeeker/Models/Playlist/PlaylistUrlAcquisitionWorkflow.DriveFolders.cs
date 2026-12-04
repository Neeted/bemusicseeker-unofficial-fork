using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using AngleSharp.Html.Dom;
using static BeMusicSeeker.Models.PlaylistHtmlDocument;

namespace BeMusicSeeker.Models;

internal sealed partial class PlaylistUrlAcquisitionWorkflow
{
    private const string GoogleDriveEmbeddedFolderPath = "/embeddedfolderview";
    private const string GoogleDriveEmbeddedFolderPathWithSlash = GoogleDriveEmbeddedFolderPath + "/";

    private static readonly Regex GoogleDriveFolderPath = new(
        @"\A/drive/(?:u/[0-9]+/|mobile/)?folders/([A-Za-z0-9_-]+)/?\z", RegexOptions.CultureInvariant);

    private static readonly Regex GoogleDriveFolderLikePath = new(
        @"\A/(?:(?:embedded)?folderview|(?:drive/(?:u/[^/]*/|mobile/)?)?folders)(?:/|\z)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex GoogleDriveEmbeddedFilePath = new(
        @"\A/file/d/[A-Za-z0-9_-]+/view/?\z", RegexOptions.CultureInvariant);

    /// <summary>Driveの一覧と、単一ファイルへの変換を除外する既知のフォルダ様URLを判定します。</summary>
    internal static bool IsGoogleDriveFolderLink(Uri uri)
        => uri is { IsAbsoluteUri: true } && IsGoogleDriveHost(uri) && GoogleDriveFolderLikePath.IsMatch(uri.AbsolutePath);

    private static bool IsGoogleDriveWebUri(Uri uri)
        => uri is { IsAbsoluteUri: true, Scheme: "http" or "https", Host: "drive.google.com", UserInfo.Length: 0, IsDefaultPort: true };

    private static string ReadGoogleDriveFolderQueryId(Uri uri)
    {
        string id = GetQueryParameter(uri, "id");
        return id != null && Regex.IsMatch(id, @"\A[A-Za-z0-9_-]+\z", RegexOptions.CultureInvariant) ? id : null;
    }

    /// <summary>Driveの専用一覧を解析できる応答先かを判定します。</summary>
    internal static bool IsGoogleDriveEmbeddedFolderPageUri(Uri uri)
        => IsGoogleDriveWebUri(uri)
            && uri.AbsolutePath is GoogleDriveEmbeddedFolderPath or GoogleDriveEmbeddedFolderPathWithSlash
            && ReadGoogleDriveFolderQueryId(uri) != null;

    private static Uri NormalizeGoogleDriveFolderUri(Uri uri)
    {
        if (!IsGoogleDriveWebUri(uri))
        {
            return null;
        }
        string id = uri.AbsolutePath is "/folderview" or "/folderview/" or GoogleDriveEmbeddedFolderPath or GoogleDriveEmbeddedFolderPathWithSlash
            ? ReadGoogleDriveFolderQueryId(uri)
            : GoogleDriveFolderPath.Match(uri.AbsolutePath).Groups[1].Value;
        if (string.IsNullOrEmpty(id))
        {
            return null;
        }
        string query = "id=" + id;
        string key = GetQueryParameter(uri, "resourcekey");
        if (key != null)
        {
            query += "&resourcekey=" + Uri.EscapeDataString(key);
        }
        return new Uri("https://drive.google.com" + GoogleDriveEmbeddedFolderPath + "?" + query);
    }

    private static PlaylistGeneralDistributionLinks ReadGoogleDriveFolderEntries(IHtmlDocument document, Uri referenceBase, CancellationToken token)
    {
        var candidates = new List<PlaylistGeneralDistributionLinks.Candidate>();
        foreach (IHtmlAnchorElement anchor in FindElements(document, "a[href]").OfType<IHtmlAnchorElement>())
        {
            token.ThrowIfCancellationRequested();
            string name = FindElements(anchor, ".flip-entry-title").FirstOrDefault()?.TextContent.Trim();
            if (string.IsNullOrEmpty(name) || anchor.Closest("template, noscript, textarea") != null
                || !DownloadAndInstallArchiveExtensions.Any(extension => name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                || !Uri.TryCreate(referenceBase, anchor.GetAttribute("href")?.Trim(), out Uri uri)
                || !IsGoogleDriveWebUri(uri) || !GoogleDriveEmbeddedFilePath.IsMatch(uri.AbsolutePath))
            {
                continue;
            }
            // 一覧の表示名だけを曲名との照合に使い、同名の候補は掲載順に試します。
            candidates.Add(new(NormalizeDownloadUri(uri), null, 1, string.Empty,
                PlaylistGeneralDistributionLinks.Fold(name), string.Empty, string.Empty));
        }
        return candidates.Count == 0 ? null : new(candidates);
    }
}
