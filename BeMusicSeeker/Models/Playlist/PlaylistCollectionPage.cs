using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Dom.Events;
using AngleSharp.Html.Parser;
using Newtonsoft.Json.Linq;
using Ribbit.Net;
using static BeMusicSeeker.Models.PlaylistHtmlDocument;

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
    private readonly IReadOnlyDictionary<string, List<PlaylistCollectionPageLink>> tableLinks;
    private readonly IReadOnlyDictionary<string, List<PlaylistPackageCandidateRole>> tableUnsupportedRoles;

    /// <summary>役割を継承する参照、未対応方式、対象の実MD5を照合する探索用の作品関連リンクを保持します。</summary>
    internal PlaylistCollectionPage(IReadOnlyList<(Uri Uri, PlaylistPackageCandidateRole? Role, PlaylistCollectionDocumentKind Kind)> links,
        IReadOnlyList<PlaylistPackageCandidateRole?> unsupportedRoles = null, IReadOnlyList<PlaylistPackageCandidateRole?> manualUnsupportedRoles = null,
        PlaylistGeneralDistributionLinks generalDistributionLinks = null, IReadOnlyList<Uri> relatedLinks = null)
    {
        DownloadLinks = links;
        UnsupportedRoles = unsupportedRoles ?? [];
        ManualUnsupportedRoles = manualUnsupportedRoles ?? [];
        GeneralDistributionLinks = generalDistributionLinks;
        RelatedLinks = relatedLinks ?? [];
    }

    private IReadOnlyList<(Uri Uri, PlaylistPackageCandidateRole? Role, PlaylistCollectionDocumentKind Kind)> DownloadLinks { get; } = [];

    /// <summary>BMS SEARCHの公開作品に掲載された関連リンクを、明示配布と区別して掲載順に返します。</summary>
    internal IReadOnlyList<Uri> RelatedLinks { get; } = [];

    private IReadOnlyList<PlaylistPackageCandidateRole?> UnsupportedRoles { get; } = [];

    private IReadOnlyList<PlaylistPackageCandidateRole?> ManualUnsupportedRoles { get; } = [];

    /// <summary>一般配布ページまたはDrive一覧の推測根拠です。明示された候補の探索後に対象の曲名と用途を当てます。</summary>
    internal PlaylistGeneralDistributionLinks GeneralDistributionLinks { get; }

    /// <summary>要求先と応答先に応じて使える配布根拠を返します。Drive一覧の推測候補は専用一覧を要求した場合に使います。</summary>
    internal PlaylistCollectionPage ForDownloadRequest(Uri requestedUri, Uri responseUri)
    {
        if (GeneralDistributionLinks == null) { return this; }
        bool canUseInferredLinks = PlaylistUrlAcquisitionWorkflow.IsGoogleDriveEmbeddedFolderPageUri(responseUri)
            ? PlaylistUrlAcquisitionWorkflow.IsGoogleDriveEmbeddedFolderPageUri(requestedUri)
            : PlaylistUrlAcquisitionWorkflow.CanSearchGeneralDistributionPage(requestedUri);
        return canUseInferredLinks ? this : new(DownloadLinks, UnsupportedRoles, ManualUnsupportedRoles);
    }

    /// <summary>選択した役割と後順位の追加素材について、配布欄に禁止スキームの候補しかなかったかを返します。</summary>
    internal bool HasOnlyUnsupportedSchemes(PlaylistPackageCandidateRole role)
    {
        bool Eligible(PlaylistPackageCandidateRole? candidate) => candidate is null or PlaylistPackageCandidateRole.Additional
            || candidate == role || role is PlaylistPackageCandidateRole.Additional or PlaylistPackageCandidateRole.Package;
        return ManualUnsupportedRoles.Any(Eligible) && !DownloadLinks.Any(link => Eligible(link.Role));
    }

    /// <summary>一度の解析で作成した、MD5ごとの送信可能な候補と未対応方式の索引を保持します。</summary>
    internal PlaylistCollectionPage(IReadOnlyDictionary<string, List<PlaylistCollectionPageLink>> links,
        IReadOnlyDictionary<string, List<PlaylistPackageCandidateRole>> unsupported)
    {
        tableLinks = links;
        tableUnsupportedRoles = unsupported;
    }

    /// <summary>未対応方式の掲載リンクを対象と役割で照合します。明示された差分を本体の未取得理由に含めないよう、役割の指定がないリンクだけが親の役割を継ぎます。</summary>
    internal bool HasUnsupportedScheme(string chartMd5, PlaylistPackageCandidateRole inheritedRole, Func<PlaylistPackageCandidateRole, bool> eligible)
    {
        if (tableUnsupportedRoles != null)
        {
            return chartMd5 != null && tableUnsupportedRoles.TryGetValue(chartMd5, out List<PlaylistPackageCandidateRole> roles)
                && roles.Any(eligible);
        }
        return UnsupportedRoles.Any(role => eligible(role ?? inheritedRole));
    }

    /// <summary>配布元の役割から照合条件を継承します。パッケージと追加素材の子には実MD5を要求し、追加素材の後順位を保ちます。</summary>
    internal static PlaylistPackageCandidateRole ResolveRole(PlaylistPackageCandidateRole? role, PlaylistPackageCandidateRole inheritedRole)
        => (inheritedRole is PlaylistPackageCandidateRole.Package or PlaylistPackageCandidateRole.Additional)
            && role != PlaylistPackageCandidateRole.Additional ? PlaylistPackageCandidateRole.Package : role ?? inheritedRole;

    /// <summary>最終応答 URI を基準として、取得済み文書を解析します。未対応または解析不能な文書の候補は空です。</summary>
    /// <param name="responseUri">リダイレクト後も含む実際の応答 URI。</param>
    /// <param name="text">取得済みの本文。</param>
    /// <param name="kind">明示された文書の種類。</param>
    /// <returns>対象ごとに配布候補を参照できるページ。</returns>
    internal static PlaylistCollectionPage Parse(Uri responseUri, string text, PlaylistCollectionDocumentKind kind)
        => PlaylistUrlAcquisitionWorkflow.ParseCollectionPage(responseUri, text, kind);

    /// <summary>対象譜面に対応する明示配布候補を取得します。難度表では対象 MD5 に一致する行だけを返します。</summary>
    /// <param name="chartMd5">対象譜面の MD5。</param>
    /// <param name="inheritedRole">より具体的な役割をページが示さない場合に継ぐ役割。</param>
    /// <param name="eligibleDeclaredRole">推測からたどった配布元で、継承前の明示役割を絞り込む条件。</param>
    /// <returns>掲載順の明示配布候補。</returns>
    /// <remarks>パッケージと追加素材由来の作品ページでは、通常リンクにもパッケージの照合条件を継ぎ、追加素材のリンクは後順位にできるよう区別します。対象MD5に一致した難度表の行では、行が示す本体・差分を使います。</remarks>
    internal IReadOnlyList<PlaylistCollectionPageLink> GetLinks(string chartMd5, PlaylistPackageCandidateRole inheritedRole,
        Func<PlaylistPackageCandidateRole, bool> eligibleDeclaredRole = null)
    {
        if (tableLinks != null)
        {
            if (chartMd5 == null || !tableLinks.TryGetValue(chartMd5, out List<PlaylistCollectionPageLink> links)) { return []; }
            return eligibleDeclaredRole == null ? links.AsReadOnly() : Array.AsReadOnly(links.Where(link => eligibleDeclaredRole(link.Role)).ToArray());
        }
        if (DownloadLinks.Count == 0)
        {
            return [];
        }
        return Array.AsReadOnly(DownloadLinks
            .Where(link => link.Role is not { } declared || eligibleDeclaredRole == null || eligibleDeclaredRole(declared))
            .Select(link => new PlaylistCollectionPageLink(link.Uri, ResolveRole(link.Role, inheritedRole), link.Kind)).ToArray());
    }
}

/// <summary>一応答から解決できた用途ごとのページです。同じ文書を複数の譜面で使う間は、本文を解放して解析結果を共有します。</summary>
internal sealed record PlaylistCollectionPages(PlaylistCollectionPage Download, PlaylistCollectionPage TableHeader,
    PlaylistCollectionPage TableData, PlaylistCollectionPage VenueManifest)
{
    /// <summary>参照元が指定した用途の候補だけを、対象譜面と継承した役割で取得します。</summary>
    internal IReadOnlyList<PlaylistCollectionPageLink> GetLinks(PlaylistCollectionDocumentKind kind, string md5, PlaylistPackageCandidateRole role,
        Func<PlaylistPackageCandidateRole, bool> eligibleDeclaredRole = null)
        => GetPage(kind)?.GetLinks(md5, role, eligibleDeclaredRole) ?? [];

    /// <summary>指定用途の文書で、対象と役割が一致した配布候補の未対応方式を調べます。</summary>
    internal bool HasUnsupportedScheme(PlaylistCollectionDocumentKind kind, string md5, PlaylistPackageCandidateRole role,
        Func<PlaylistPackageCandidateRole, bool> eligible)
        => GetPage(kind)?.HasUnsupportedScheme(md5, role, eligible) == true;

    /// <summary>指定用途として解析済みの文書を返します。対象譜面に候補がない文書も含み、その用途の解析結果がない場合はnullです。</summary>
    internal PlaylistCollectionPage GetPage(PlaylistCollectionDocumentKind kind) => kind switch
    {
        PlaylistCollectionDocumentKind.TableHeader => TableHeader,
        PlaylistCollectionDocumentKind.TableData => TableData,
        PlaylistCollectionDocumentKind.VenueManifest => VenueManifest,
        _ => Download
    };
}

internal sealed partial class PlaylistUrlAcquisitionWorkflow
{
    private static readonly TimeSpan HtmlAnalysisTimeout = TimeSpan.FromSeconds(10);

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

    /// <summary>構文解析済みの単独JSONから受理できた用途の文書を返します。対象の候補が空でも、受理した文書は応答単位で共有します。</summary>
    internal static PlaylistCollectionPages ParseCollectionJsonPages(Uri uri, JToken json)
    {
        return new PlaylistCollectionPages(
            IsDownloadSourcePageUri(uri) ? ExtractDownloadPage(uri, null, json) : null,
            ParseCollectionTableHeader(uri, json),
            json is JArray rows ? ParseCollectionTableData(uri, rows) : null,
            ParseCollectionVenueManifest(uri, json));
    }

    /// <summary>単体URL取得と共通のページ解析器を使い、収集向けの候補を抽出します。</summary>
    internal static PlaylistCollectionPage ParseCollectionPage(Uri responseUri, string text, PlaylistCollectionDocumentKind kind)
    {
        if (!PlaylistCollectionJson.IsHttpUri(responseUri))
        {
            return new PlaylistCollectionPage(Array.Empty<(Uri, PlaylistPackageCandidateRole?, PlaylistCollectionDocumentKind)>());
        }
        JToken json = PlaylistCollectionJson.Parse(text);
        return kind switch
        {
            PlaylistCollectionDocumentKind.TableHeader => ParseCollectionTableHeader(responseUri, json) ?? new PlaylistCollectionPage([]),
            PlaylistCollectionDocumentKind.TableData => ParseCollectionTableData(responseUri, json),
            PlaylistCollectionDocumentKind.VenueManifest => ParseCollectionVenueManifest(responseUri, json) ?? new PlaylistCollectionPage([]),
            _ => json != null || StartsLikeJson(text)
                ? ExtractDownloadPage(responseUri, null, json)
                : ParseDownloadHtmlPage(responseUri, text)
        };
    }

    private static PlaylistCollectionPage ParseDownloadHtmlPage(Uri uri, string text)
    {
        using IHtmlDocument document = PlaylistHtmlDocument.Parse(text);
        return ExtractDownloadPage(uri, document, null);
    }

    /// <summary>復号済みの配布ページをワーカーで解析し、DOMの破棄まで待ちます。操作取消では探索トークン付きの取消を返します。</summary>
    /// <returns>配布候補の解析結果。解析期限に達した文書は診断を記録し、nullを返します。</returns>
    internal Task<PlaylistCollectionPage> ParseDownloadHtmlPageAsync(Uri uri, string text, CancellationToken token)
        => Task.Run(() => ParseDownloadHtmlOnWorkerAsync(uri, text, token), token);

    private async Task<PlaylistCollectionPage> ParseDownloadHtmlOnWorkerAsync(Uri uri, string text, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var parser = new HtmlParser(htmlParserOptions);
        IDocument document = null;
        // AngleSharpは途中で失敗したDOMを返さないため、解析開始通知で破棄対象を受け取ります。
        parser.Parsing += (_, args) => document = ((HtmlParseEvent)args).Document;
        long started = timeProvider.GetTimestamp();
        using var deadline = new CancellationTokenSource(HtmlAnalysisTimeout, timeProvider);
        using var analysis = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
        PlaylistCollectionPage page = null;
        try
        {
            try
            {
                IHtmlDocument parsed = await parser.ParseDocumentAsync(text, analysis.Token).ConfigureAwait(false);
                analysis.Token.ThrowIfCancellationRequested();
                page = ExtractDownloadPage(uri, parsed, null, analysis.Token);
            }
            finally
            {
                document?.Dispose();
            }
        }
        catch (OperationCanceledException failure) when (analysis.IsCancellationRequested && failure.CancellationToken == analysis.Token)
        {
            // ワーカーの取消元を実終端で確認し、操作のトークンを呼出し元へ返します。
        }
        TimeSpan elapsed = timeProvider.GetElapsedTime(started);
        token.ThrowIfCancellationRequested();
        // 同期抽出中やタイマー配送の遅延時にも、期限後の結果を採用しません。
        if (deadline.IsCancellationRequested || elapsed >= HtmlAnalysisTimeout)
        {
            LogDownload(FormattableString.Invariant($"playlist_collection html_parse_timeout host={uri.IdnHost} elapsed_ms={elapsed.TotalMilliseconds:0}"));
            return null;
        }
        return page;
    }

    private static PlaylistCollectionPage ExtractDownloadPage(Uri responseUri, IHtmlDocument document, JToken json, CancellationToken token = default)
    {
        Uri referenceBase = GetReferenceBase(document, responseUri);
        if (IsGoogleDriveEmbeddedFolderPageUri(responseUri))
        {
            return new PlaylistCollectionPage([], generalDistributionLinks: ReadGoogleDriveFolderEntries(document, referenceBase, token));
        }
        var links = new List<(Uri, PlaylistPackageCandidateRole?, PlaylistCollectionDocumentKind)>();
        IReadOnlyList<PlaylistPackageCandidateRole?> unsupportedRoles = [];
        IReadOnlyList<PlaylistPackageCandidateRole?> manualUnsupportedRoles = [];
        PlaylistGeneralDistributionLinks general = null;
        if (ResolveSharedDownloadPageLinks(responseUri, referenceBase, document, json, out IReadOnlyList<Uri> relatedLinks) is { } shared)
        {
            links.AddRange(shared.links.Select(link => (link.Uri, link.Role, PlaylistCollectionDocumentKind.Download)));
            unsupportedRoles = shared.rejectedRoles;
            manualUnsupportedRoles = shared.manualRejectedRoles;
            if (document != null && IsVenueBmsSearchUri(responseUri))
            {
                foreach (Uri manifestUri in FindVenueManifestUris(responseUri, referenceBase, document))
                {
                    links.Add((manifestUri, null, PlaylistCollectionDocumentKind.VenueManifest));
                }
            }
        }
        else if (document != null && CanSearchGeneralDistributionPage(responseUri))
        {
            foreach (string content in ReadTableHeaderReferences(document))
            {
                token.ThrowIfCancellationRequested();
                if (!content.TrimStart().StartsWith('#') && PlaylistCollectionJson.TryResolveHttpUri(referenceBase, content, out Uri headerUri))
                {
                    links.Add((headerUri, null, PlaylistCollectionDocumentKind.TableHeader));
                    break;
                }
            }
            general = ReadGeneralDistributionLinks(responseUri, referenceBase, document, token);
        }
        return new PlaylistCollectionPage(links.AsReadOnly(), unsupportedRoles, manualUnsupportedRoles, general, relatedLinks);
    }

    private static PlaylistCollectionPage ParseCollectionTableHeader(Uri responseUri, JToken json)
    {
        return json is JObject header && PlaylistCollectionJson.TryResolveHttpUri(responseUri, header["data_url"], out Uri dataUri)
            ? new PlaylistCollectionPage([(dataUri, null, PlaylistCollectionDocumentKind.TableData)]) : null;
    }

    private static PlaylistCollectionPage ParseCollectionTableData(Uri responseUri, JToken json)
    {
        var index = new Dictionary<string, List<PlaylistCollectionPageLink>>(StringComparer.OrdinalIgnoreCase);
        var unsupported = new Dictionary<string, List<PlaylistPackageCandidateRole>>(StringComparer.OrdinalIgnoreCase);
        if (json is JArray rows)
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
                AddLink(row["url"], PlaylistPackageCandidateRole.Body);
                AddLink(row["url_diff"], PlaylistPackageCandidateRole.Diff);

                void AddLink(JToken value, PlaylistPackageCandidateRole role)
                {
                    if (PlaylistCollectionJson.TryResolveHttpUri(responseUri, value, out Uri uri))
                    {
                        links.Add(new PlaylistCollectionPageLink(uri, role, PlaylistCollectionDocumentKind.Download));
                    }
                    else if (uri is { IsAbsoluteUri: true })
                    {
                        if (!unsupported.TryGetValue(md5, out List<PlaylistPackageCandidateRole> rejected))
                        {
                            unsupported.Add(md5, rejected = []);
                        }
                        rejected.Add(role);
                    }
                }
            }
        }
        return new PlaylistCollectionPage(index, unsupported);
    }

    private static IEnumerable<Uri> FindVenueManifestUris(Uri pageUri, Uri referenceBase, IHtmlDocument document)
    {
        string manifestPath = pageUri.AbsolutePath.TrimEnd('/') + "/manifest";
        foreach (IElement link in FindElements(document, "a"))
        {
            if (Uri.TryCreate(link.GetAttribute("href")?.Trim(), UriKind.Absolute, out Uri binder)
                && binder is { Scheme: "bndlr", Host: "manifest", AbsolutePath: "/bms", UserInfo.Length: 0, IsDefaultPort: true }
                && PlaylistCollectionJson.TryResolveHttpUri(referenceBase, GetQueryParameter(binder, "url"), out Uri manifestUri)
                && manifestUri is { Scheme: "https", Host: "venue.bmssearch.net", IsDefaultPort: true, UserInfo.Length: 0, Query.Length: 0, Fragment.Length: 0 }
                && manifestUri.AbsolutePath == manifestPath)
            {
                yield return manifestUri;
            }
        }
    }

    private static PlaylistCollectionPage ParseCollectionVenueManifest(Uri responseUri, JToken json)
    {
        if (json is not JObject manifest || manifest["version"] is not { Type: JTokenType.Integer } version
            || version.ToString() != "1" || manifest["resources"] is not JArray resources) { return null; }

        var links = new List<(Uri, PlaylistPackageCandidateRole?, PlaylistCollectionDocumentKind)>();
        var unsupported = new List<PlaylistPackageCandidateRole?>();
        foreach (JObject resource in resources.OfType<JObject>())
        {
            PlaylistPackageCandidateRole? role = PlaylistCollectionJson.ReadString(resource["type"]) switch
            {
                "core" => PlaylistPackageCandidateRole.Body,
                "diff" => PlaylistPackageCandidateRole.Diff,
                _ => null
            };
            if (!role.HasValue) { continue; }
            if (PlaylistCollectionJson.TryResolveHttpUri(responseUri, resource["url"], out Uri uri))
            {
                links.Add((uri, role, PlaylistCollectionDocumentKind.Download));
            }
            else if (uri is { IsAbsoluteUri: true }) { unsupported.Add(role); }
        }
        return new PlaylistCollectionPage(links.AsReadOnly(), unsupported.AsReadOnly());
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
