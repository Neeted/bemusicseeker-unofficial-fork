using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using Ribbit.Net;

namespace BeMusicSeeker.Models;

/// <summary>収集で取得する配布物または文書の種類です。</summary>
internal enum PlaylistCollectionDocumentKind
{
    /// <summary>配布物の URL。応答によって共有ページや作者ページを解決します。</summary>
    Download,

    /// <summary>作者ページから明示的に参照された難度表のヘッダーです。</summary>
    TableHeader,

    /// <summary>難度表ヘッダーから明示的に参照された譜面一覧です。</summary>
    TableData,

    /// <summary>venueの当該作品が公開する配布マニフェストです。</summary>
    VenueManifest
}

/// <summary>取得済み文書から解決した収集候補です。</summary>
/// <param name="Uri">解決先の HTTP(S) URI。</param>
/// <param name="Role">配布元で示された役割、または親候補から継いだ役割。</param>
/// <param name="Kind">解決先の文書の種類。</param>
internal sealed record PlaylistCollectionPageLink(Uri Uri, PlaylistPackageCandidateRole Role, PlaylistCollectionDocumentKind Kind);

/// <summary>一つの取得済み応答を解析し、対象譜面の候補を名前解決や追加通信なしで返します。</summary>
internal sealed class PlaylistCollectionPage
{
    private readonly IReadOnlyList<(Uri Uri, PlaylistPackageCandidateRole? Role, PlaylistCollectionDocumentKind Kind)> pageLinks;
    private readonly IReadOnlyDictionary<string, List<PlaylistCollectionPageLink>> tableLinks;

    /// <summary>明示された役割を使い、役割の指定がなければ親候補から継ぐ参照を保持します。</summary>
    internal PlaylistCollectionPage(IReadOnlyList<(Uri Uri, PlaylistPackageCandidateRole? Role, PlaylistCollectionDocumentKind Kind)> links)
    {
        pageLinks = links;
    }

    /// <summary>一度の解析で作成した MD5 索引を保持します。</summary>
    internal PlaylistCollectionPage(IReadOnlyDictionary<string, List<PlaylistCollectionPageLink>> links)
    {
        tableLinks = links;
    }

    /// <summary>最終応答 URI を基準として、取得済み文書を解析します。未対応または解析不能な文書の候補は空です。</summary>
    /// <param name="responseUri">リダイレクト後も含む実際の応答 URI。</param>
    /// <param name="text">取得済みの本文。</param>
    /// <param name="kind">明示された文書の種類。</param>
    /// <returns>対象ごとに配布候補を参照できるページ。</returns>
    internal static PlaylistCollectionPage Parse(Uri responseUri, string text, PlaylistCollectionDocumentKind kind)
        => PlaylistUrlAcquisitionWorkflow.ParseCollectionPage(responseUri, text, kind);

    /// <summary>対象譜面に対応する候補を取得します。難度表では対象 MD5 に一致する行だけを返します。</summary>
    /// <param name="chartMd5">対象譜面の MD5。</param>
    /// <param name="inheritedRole">より具体的な役割をページが示さない場合に継ぐ役割。</param>
    /// <returns>取得順を保った配布候補。</returns>
    /// <remarks>作品ページを展開しても対象譜面が特定されたことにはならないため、親候補がパッケージなら役割を維持します。対象MD5に一致した難度表の行では、行が示す本体・差分を使います。</remarks>
    internal IReadOnlyList<PlaylistCollectionPageLink> GetLinks(string chartMd5, PlaylistPackageCandidateRole inheritedRole)
    {
        if (tableLinks != null)
        {
            return chartMd5 != null && tableLinks.TryGetValue(chartMd5, out List<PlaylistCollectionPageLink> links) ? links.AsReadOnly() : [];
        }
        if (pageLinks.Count == 0)
        {
            return [];
        }
        return Array.AsReadOnly(pageLinks.Select(link => new PlaylistCollectionPageLink(link.Uri,
            inheritedRole == PlaylistPackageCandidateRole.Package ? inheritedRole : link.Role ?? inheritedRole, link.Kind)).ToArray());
    }
}

internal sealed partial class PlaylistUrlAcquisitionWorkflow
{
    /// <summary>応答を収集候補の解決用本文として読むかどうかを決めます。</summary>
    /// <param name="requestedUri">取得要求の URI。</param>
    /// <param name="response">転送後の URI と内容種別などを含む応答。</param>
    /// <param name="kind">明示された文書の種類。</param>
    /// <returns>表・マニフェスト、HTML、または解決条件に当たる既知の共有ページであれば <see langword="true"/>。</returns>
    internal static bool ShouldReadCollectionPage(Uri requestedUri, AppHttpResponse response, PlaylistCollectionDocumentKind kind)
    {
        if (kind != PlaylistCollectionDocumentKind.Download || IsHtmlContentType(response)
            || ShouldResolveSharedDownloadPageBeforeFileName(requestedUri, response))
        {
            return true;
        }
        return response != null
            && (IsSharedDownloadPageResolutionCandidate(requestedUri) || IsSharedDownloadPageResolutionCandidate(response.ResponseUri))
            && !IsDownloadAndInstallCandidateFileName(ResolveDownloadedArchiveFileName(requestedUri, response));
    }

    /// <summary>単体URL取得と共通のページ解析器を使い、収集向けの候補を抽出します。</summary>
    internal static PlaylistCollectionPage ParseCollectionPage(Uri responseUri, string text, PlaylistCollectionDocumentKind kind)
    {
        if (!PlaylistCollectionJson.IsHttpUri(responseUri))
        {
            return new PlaylistCollectionPage(Array.Empty<(Uri, PlaylistPackageCandidateRole?, PlaylistCollectionDocumentKind)>());
        }
        return kind switch
        {
            PlaylistCollectionDocumentKind.TableHeader => ParseCollectionTableHeader(responseUri, text),
            PlaylistCollectionDocumentKind.TableData => ParseCollectionTableData(responseUri, text),
            PlaylistCollectionDocumentKind.VenueManifest => ParseCollectionVenueManifest(responseUri, text),
            _ => ParseCollectionDownloadPage(responseUri, text)
        };
    }

    private static PlaylistCollectionPage ParseCollectionDownloadPage(Uri responseUri, string text)
    {
        var links = new List<(Uri, PlaylistPackageCandidateRole?, PlaylistCollectionDocumentKind)>();
        XDocument document = TryParseDownloadPage(text);
        if (document == null)
        {
            return new PlaylistCollectionPage(links);
        }
        if (ResolveSharedDownloadPageLinks(responseUri, document, collectAll: true) is { } shared)
        {
            links.AddRange(shared.links.Select(uri => (uri, shared.role, PlaylistCollectionDocumentKind.Download)));
            if (IsVenueBmsSearchUri(responseUri))
            {
                foreach (Uri manifestUri in FindVenueManifestUris(responseUri, document))
                {
                    links.Add((manifestUri, null, PlaylistCollectionDocumentKind.VenueManifest));
                }
            }
        }
        else
        {
            foreach (XElement meta in document.Descendants().Where(element => Tag(element, "meta")
                && string.Equals(Attribute(element, "name")?.Trim(), "bmstable", StringComparison.OrdinalIgnoreCase)))
            {
                if (PlaylistCollectionJson.TryResolveHttpUri(responseUri, Attribute(meta, "content"), out Uri headerUri))
                {
                    links.Add((headerUri, null, PlaylistCollectionDocumentKind.TableHeader));
                    break;
                }
            }
        }
        return new PlaylistCollectionPage(links.AsReadOnly());
    }

    private static PlaylistCollectionPage ParseCollectionTableHeader(Uri responseUri, string text)
    {
        IReadOnlyList<(Uri, PlaylistPackageCandidateRole?, PlaylistCollectionDocumentKind)> links = [];
        if (PlaylistCollectionJson.Parse(text) is JObject header
            && PlaylistCollectionJson.TryResolveHttpUri(responseUri, header["data_url"], out Uri dataUri))
        {
            links = [(dataUri, null, PlaylistCollectionDocumentKind.TableData)];
        }
        return new PlaylistCollectionPage(links);
    }

    private static PlaylistCollectionPage ParseCollectionTableData(Uri responseUri, string text)
    {
        var index = new Dictionary<string, List<PlaylistCollectionPageLink>>(StringComparer.OrdinalIgnoreCase);
        if (PlaylistCollectionJson.Parse(text) is JArray rows)
        {
            foreach (JObject row in rows.OfType<JObject>())
            {
                string md5 = PlaylistCollectionJson.ReadString(row["md5"]);
                if (!PlaylistCollectionJson.IsChartMd5(md5))
                {
                    continue;
                }
                if (!index.TryGetValue(md5, out List<PlaylistCollectionPageLink> links))
                {
                    links = [];
                    index.Add(md5, links);
                }
                AddCollectionDownloadLink(links, responseUri, row["url"], PlaylistPackageCandidateRole.Body);
                AddCollectionDownloadLink(links, responseUri, row["url_diff"], PlaylistPackageCandidateRole.Diff);
            }
        }
        return new PlaylistCollectionPage(index);
    }

    private static IEnumerable<Uri> FindVenueManifestUris(Uri pageUri, XDocument document)
    {
        string manifestPath = pageUri.AbsolutePath.TrimEnd('/') + "/manifest";
        foreach (XElement link in document.Descendants().Where(element => Tag(element, "a")))
        {
            if (Uri.TryCreate(Attribute(link, "href")?.Trim(), UriKind.Absolute, out Uri binder)
                && binder is { Scheme: "bndlr", Host: "manifest", AbsolutePath: "/bms", UserInfo.Length: 0, IsDefaultPort: true }
                && PlaylistCollectionJson.TryResolveHttpUri(pageUri, GetQueryParameter(binder, "url"), out Uri manifestUri)
                && manifestUri is { Scheme: "https", Host: "venue.bmssearch.net", IsDefaultPort: true, UserInfo.Length: 0, Query.Length: 0, Fragment.Length: 0 }
                && manifestUri.AbsolutePath == manifestPath)
            {
                yield return manifestUri;
            }
        }
    }

    private static PlaylistCollectionPage ParseCollectionVenueManifest(Uri responseUri, string text)
    {
        var links = new List<(Uri, PlaylistPackageCandidateRole?, PlaylistCollectionDocumentKind)>();
        if (PlaylistCollectionJson.Parse(text) is JObject manifest
            && manifest["version"] is { Type: JTokenType.Integer } version && version.ToString() == "1"
            && manifest["resources"] is JArray resources)
        {
            foreach (JObject resource in resources.OfType<JObject>())
            {
                PlaylistPackageCandidateRole? role = PlaylistCollectionJson.ReadString(resource["type"]) switch
                {
                    "core" => PlaylistPackageCandidateRole.Body,
                    "diff" => PlaylistPackageCandidateRole.Diff,
                    _ => null
                };
                if (role.HasValue && PlaylistCollectionJson.TryResolveHttpUri(responseUri, resource["url"], out Uri uri))
                {
                    links.Add((uri, role, PlaylistCollectionDocumentKind.Download));
                }
            }
        }
        return new PlaylistCollectionPage(links.AsReadOnly());
    }

    private static void AddCollectionDownloadLink(List<PlaylistCollectionPageLink> links, Uri responseUri, JToken url, PlaylistPackageCandidateRole role)
    {
        if (PlaylistCollectionJson.TryResolveHttpUri(responseUri, url, out Uri uri))
        {
            links.Add(new PlaylistCollectionPageLink(uri, role, PlaylistCollectionDocumentKind.Download));
        }
    }

    private static string ReadPixelDrainFileId(Uri uri, string prefix)
    {
        if (uri is not
            {
                IsAbsoluteUri: true, Scheme: "http" or "https", Host: "pixeldrain.com" or "www.pixeldrain.com",
                IsDefaultPort: true, UserInfo.Length: 0
            } || !uri.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }
        string id = uri.AbsolutePath[prefix.Length..];
        if (id.EndsWith('/'))
        {
            id = id[..^1];
        }
        return Regex.IsMatch(id, @"\A[A-Za-z0-9_-]{4,64}\z", RegexOptions.CultureInvariant) ? id : null;
    }
}
