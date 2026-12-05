using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using static BeMusicSeeker.Models.PlaylistHtmlDocument;

namespace BeMusicSeeker.Models;

internal sealed partial class PlaylistUrlAcquisitionWorkflow
{
    private const int MaxBmsSearchRelatedLinks = 8;

    // 専用の配布ページであれば候補が空でも結果を返します。対象外のURIだけが一般の作者ページです。
    private static (IReadOnlyList<(Uri Uri, PlaylistPackageCandidateRole? Role)> links, IReadOnlyList<PlaylistPackageCandidateRole?> rejectedRoles,
        IReadOnlyList<PlaylistPackageCandidateRole?> manualRejectedRoles)? ResolveSharedDownloadPageLinks(
        Uri pageUri, Uri referenceBase, IHtmlDocument document, JToken json, out IReadOnlyList<Uri> relatedLinks,
        out bool isLegacyBmsSearchPage)
    {
        relatedLinks = [];
        isLegacyBmsSearchPage = false;
        if (document == null && (json == null || !IsVenueBmsSearchUri(pageUri) && !IsBmsSearchInfoUri(pageUri)))
        {
            return null;
        }
        if (IsGoogleDriveFolderLink(pageUri))
        {
            return ([], [], []);
        }
        if (IsGoogleDriveHost(pageUri))
        {
            (Uri resolvedUri, bool unsupportedScheme) = ResolveDriveForm(pageUri, referenceBase, document);
            IReadOnlyList<PlaylistPackageCandidateRole?> rejectedForm = unsupportedScheme ? [null] : [];
            return (resolvedUri == null ? [] : [(resolvedUri, null)], rejectedForm, rejectedForm);
        }
        if (IsExactHostOrSubdomain(pageUri.Host, "mediafire.com"))
        {
            (IReadOnlyList<(Uri, PlaylistPackageCandidateRole?)> links, bool unsupportedScheme, bool onlyUnsupportedScheme) mediaFire = ResolveMediaFireLinks(referenceBase, document);
            return (mediaFire.links, mediaFire.unsupportedScheme ? [null] : [], mediaFire.onlyUnsupportedScheme ? [null] : []);
        }

        IEnumerable<(string Url, PlaylistPackageCandidateRole? Role)> candidates;
        IEnumerable<string> relatedCandidates = [];
        Uri candidateBase;
        bool explicitDistribution;
        if (IsManbowDownloadPageUri(pageUri))
        {
            candidates = ManbowCandidates(document);
            candidateBase = referenceBase;
            explicitDistribution = true;
        }
        else if (IsVenueBmsSearchUri(pageUri) || IsBmsSearchInfoUri(pageUri))
        {
            (IEnumerable<(string Url, PlaylistPackageCandidateRole? Role)> links, Uri candidateBase, bool explicitDistribution) structured = StructuredDownloadCandidates(pageUri, referenceBase, document, json, out relatedCandidates, out isLegacyBmsSearchPage);
            candidates = structured.links;
            candidateBase = structured.candidateBase;
            explicitDistribution = structured.explicitDistribution;
        }
        else
        {
            return null;
        }

        (IReadOnlyList<(Uri Uri, PlaylistPackageCandidateRole? Role)> links, IReadOnlyList<PlaylistPackageCandidateRole?> rejected, IReadOnlyList<PlaylistPackageCandidateRole?> manualRejected, IReadOnlyList<Uri> related) distribution = ResolveDistributionLinks(pageUri, candidateBase, candidates, relatedCandidates, explicitDistribution);
        relatedLinks = distribution.related;
        return (distribution.links, distribution.rejected, distribution.manualRejected);
    }

    private static (IReadOnlyList<(Uri Uri, PlaylistPackageCandidateRole? Role)> links, IReadOnlyList<PlaylistPackageCandidateRole?> rejected,
        IReadOnlyList<PlaylistPackageCandidateRole?> manualRejected, IReadOnlyList<Uri> related) ResolveDistributionLinks(
        Uri pageUri, Uri candidateBase, IEnumerable<(string Url, PlaylistPackageCandidateRole? Role)> candidates,
        IEnumerable<string> relatedCandidates, bool explicitDistribution)
    {
        var links = new List<(Uri, PlaylistPackageCandidateRole?)>();
        var rejected = new HashSet<PlaylistPackageCandidateRole?>();
        var supported = new HashSet<PlaylistPackageCandidateRole?>();
        foreach ((string textUri, PlaylistPackageCandidateRole? role) in candidates)
        {
            if (string.IsNullOrWhiteSpace(textUri) || !(candidateBase == null
                ? Uri.TryCreate(textUri.Trim(), UriKind.Absolute, out Uri candidate)
                : Uri.TryCreate(candidateBase, textUri.Trim(), out candidate)))
            {
                continue;
            }
            if (!IsHttpOrHttps(candidate))
            {
                rejected.Add(role);
                continue;
            }
            supported.Add(role);
            if (IsGoogleDriveFolderLink(candidate))
            {
                if (NormalizeGoogleDriveFolderUri(candidate) is { } embedded)
                {
                    links.Add((embedded, role));
                }
                continue;
            }
            if (explicitDistribution)
            {
                // 作品の配布欄が示したURLは、拡張子や配布ページかどうかを取得応答で判定します。
                links.Add((NormalizeDownloadUri(candidate), role));
            }
            else if (TryCreateResolvableDownloadUri(candidateBase, textUri, out Uri resolved))
            {
                links.Add((resolved, role));
            }
        }
        return (links, [.. rejected], [.. rejected.Where(role => !supported.Contains(role))],
            ResolveRelatedDistributionLinks(pageUri, relatedCandidates, links));
    }

    /// <summary>作品APIと検索の作品オブジェクトを公開ページと同じ配布・関連リンクの判定に通します。</summary>
    internal static PlaylistCollectionPage ReadBmsSearchWorkDistribution(Uri pageUri, JObject work, bool includeRelated)
    {
        (IReadOnlyList<(Uri Uri, PlaylistPackageCandidateRole? Role)> links, IReadOnlyList<PlaylistPackageCandidateRole?> rejected, IReadOnlyList<PlaylistPackageCandidateRole?> manualRejected, IReadOnlyList<Uri> related) distribution = ResolveDistributionLinks(pageUri, null,
            ReadBmsSearchDownloads(work["downloads"], PlaylistPackageCandidateRole.Body)
                .Select(link => (link.Url, (PlaylistPackageCandidateRole?)link.Role)),
            includeRelated ? ReadBmsSearchRelatedUrls(work) : [], explicitDistribution: true);
        return new([.. distribution.links.Select(link => (link.Uri, link.Role, PlaylistCollectionDocumentKind.Download))],
            distribution.rejected, distribution.manualRejected, relatedLinks: distribution.related);
    }

    private static IEnumerable<string> ReadBmsSearchRelatedUrls(JObject work)
        => work["relatedLinks"] is JArray links
            ? links.OfType<JObject>().Select(link => PlaylistCollectionJson.ReadString(link["url"])) : [];

    private static IReadOnlyList<Uri> ResolveRelatedDistributionLinks(Uri pageUri, IEnumerable<string> candidates,
        IReadOnlyList<(Uri Uri, PlaylistPackageCandidateRole? Role)> explicitLinks)
    {
        List<Uri> links = null;
        HashSet<string> seen = null;
        foreach (string text in candidates)
        {
            if (!PlaylistCollectionJson.TryResolveHttpUri(null, text, out Uri candidate)
                || !TryNormalizeDistributionCandidate(pageUri, candidate, out Uri normalized)) { continue; }

            seen ??= new HashSet<string>(explicitLinks.Select(link => NormalizeCollectionRequest(link.Uri)?.AbsoluteUri), StringComparer.Ordinal);
            if (seen.Add(normalized.AbsoluteUri))
            {
                (links ??= []).Add(normalized);
                if (links.Count == MaxBmsSearchRelatedLinks) { break; }
            }
        }
        return links == null ? [] : links.AsReadOnly();
    }

    private static (IReadOnlyList<(Uri, PlaylistPackageCandidateRole?)> links, bool unsupportedScheme, bool onlyUnsupportedScheme) ResolveMediaFireLinks(
        Uri referenceBase, IHtmlDocument document)
    {
        var links = new List<(Uri Uri, bool Button)>();
        bool nonHttp = false, http = false;
        foreach (IElement anchor in FindElements(document, "a"))
        {
            bool isButton = string.Equals(anchor.GetAttribute("id"), "downloadButton", StringComparison.OrdinalIgnoreCase);
            string classes = anchor.GetAttribute("class") ?? string.Empty;
            if (!isButton && !classes.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Contains("popsok", StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }
            string href = anchor.GetAttribute("href");
            if (string.IsNullOrWhiteSpace(href) || !Uri.TryCreate(referenceBase, href.Trim(), out Uri candidate))
            {
                continue;
            }
            if (!IsHttpOrHttps(candidate))
            {
                nonHttp = true;
                continue;
            }
            http = true;
            if (IsExactHostOrSubdomain(candidate.Host, "mediafire.com"))
            {
                links.Add((candidate, isButton));
            }
        }
        return ([.. links.OrderByDescending(link => link.Button).Select(link => (link.Uri, (PlaylistPackageCandidateRole?)null))], nonHttp, nonHttp && !http);
    }

    private static (Uri resolvedUri, bool unsupportedScheme) ResolveDriveForm(Uri pageUri, Uri referenceBase, IHtmlDocument document)
    {
        IElement form = FindElements(document, "form").FirstOrDefault(element => string.Equals(element.GetAttribute("id"), "download-form", StringComparison.OrdinalIgnoreCase));
        if (form == null || form.GetAttribute("method") is string method && !method.Equals("get", StringComparison.OrdinalIgnoreCase)) { return (null, false); }
        string formAction = form.GetAttribute("action");
        Uri action = pageUri;
        if (!string.IsNullOrWhiteSpace(formAction) && !Uri.TryCreate(referenceBase, formAction.Trim(), out action))
        {
            return (null, false);
        }
        if (!IsHttpOrHttps(action)) { return (null, true); }
        if (!IsGoogleDriveHost(action) || IsGoogleDriveFolderLink(action)) { return (null, false); }
        List<KeyValuePair<string, string>> query = ParseQueryParameters(action.Query);
        foreach (IHtmlInputElement input in FindElements(form, "input").OfType<IHtmlInputElement>())
        {
            string name = input.GetAttribute("name"), type = input.GetAttribute("type");
            if (string.IsNullOrWhiteSpace(name) || !string.Equals(type, "hidden", StringComparison.OrdinalIgnoreCase)
                || input.GetAttribute("disabled") != null
                || input.GetAttribute("form") is string formId && !formId.Equals("download-form", StringComparison.OrdinalIgnoreCase)
                || input.Form != form)
            {
                continue;
            }
            SetQueryParameter(query, name, input.GetAttribute("value") ?? string.Empty);
        }
        return (BuildUriWithQuery(action, query), false);
    }

    private static IEnumerable<(string Url, PlaylistPackageCandidateRole? Role)> ManbowCandidates(IHtmlDocument document)
    {
        IElement heading = FindElements(document, "th, td").FirstOrDefault(element =>
            string.Concat(element.TextContent.Where(character => !char.IsWhiteSpace(character))).Equals("DownloadAddress", StringComparison.OrdinalIgnoreCase));
        IElement cell = heading?.NextElementSibling;
        if (cell == null || cell.LocalName != "td") { yield break; }

        var primary = new HashSet<PlaylistPackageCandidateRole>();
        PlaylistPackageCandidateRole? sourceRole = null;
        foreach (IElement anchor in FindElements(cell, "a"))
        {
            string href = anchor.GetAttribute("href");
            if (string.IsNullOrWhiteSpace(href)) { continue; }
            (PlaylistPackageCandidateRole? labelRole, bool mirror) = ReadDistributionRole(DistributionAnchorLabel(anchor), ref sourceRole);
            PlaylistPackageCandidateRole role = labelRole ?? PlaylistPackageCandidateRole.Body;
            if (role == PlaylistPackageCandidateRole.Additional || primary.Add(role) || mirror) { yield return (href, role); }
        }
    }

    private static string DistributionAnchorLabel(IElement anchor)
        => $"{DistributionInlineLabel(anchor, preceding: true)} {anchor.TextContent} {DistributionInlineLabel(anchor, preceding: false)}";

    // 役割未指定の配布元はnullに戻し、ページまたはAPIの既定を使います。役割指定付きのミラーは次のミラーの配布元になりません。
    private static (PlaylistPackageCandidateRole? Role, bool Mirror) ReadDistributionRole(string label,
        ref PlaylistPackageCandidateRole? sourceRole, PlaylistPackageCandidateRole? explicitRole = null)
    {
        bool mirror = label.Contains("mirror", StringComparison.OrdinalIgnoreCase) || label.Contains("ミラー", StringComparison.Ordinal);
        PlaylistPackageCandidateRole? role = explicitRole ?? ClassifyDistributionLabel(label) ?? (mirror ? sourceRole : null);
        if (!mirror) { sourceRole = role; }
        return (role, mirror);
    }

    private static PlaylistPackageCandidateRole? ClassifyDistributionLabel(string label)
    {
        if (string.IsNullOrWhiteSpace(label)) { return null; }
        string packageLabel = Regex.Replace(label, @"BGA\s*(?:同梱|反映済み|全部入り)", "", RegexOptions.IgnoreCase);
        if (Regex.IsMatch(packageLabel, @"差分|\bDIFF\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            return PlaylistPackageCandidateRole.Diff;
        }
        if (Regex.IsMatch(packageLabel, @"本体|\b(?:core|main|body)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            return PlaylistPackageCandidateRole.Body;
        }
        return Regex.IsMatch(packageLabel, @"BGA|追加|高画質|高解像|additional", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            ? PlaylistPackageCandidateRole.Additional : null;
    }

    // 同じ行でアンカーに挟まれた説明は次のリンクに属します。行末の説明だけが直前のリンクに掛かります。
    private static string DistributionInlineLabel(IElement anchor, bool preceding, CancellationToken token = default, int maxLength = int.MaxValue)
    {
        static bool Inline(IElement element) => element.LocalName == "a" ? string.IsNullOrWhiteSpace(element.GetAttribute("href"))
            : element.LocalName is not
            ("br" or "hr" or "p" or "div" or "li" or "ul" or "ol" or "dl" or "dt" or "dd" or "table" or "tr" or "td" or "th"
            or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "blockquote" or "pre" or "section" or "article" or "header" or "footer"
            or "aside" or "nav" or "main" or "figure" or "figcaption" or "address" or "center" or "form" or "fieldset" or "script" or "style"
            or "template" or "noscript" or "iframe" or "object" or "button" or "select" or "textarea");

        var parts = new List<string>();
        INode node = anchor;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            INode sibling = preceding ? node.PreviousSibling : node.NextSibling;
            if (sibling == null)
            {
                if (node.Parent is not IElement parent || !Inline(parent)) { break; }
                node = parent;
                continue;
            }
            node = sibling;
            while (node is IElement inline && Inline(inline) && (preceding ? inline.LastChild : inline.FirstChild) is INode child)
            {
                token.ThrowIfCancellationRequested();
                node = child;
            }
            if (node is IElement boundary && !Inline(boundary))
            {
                if (!preceding && boundary.LocalName == "a") { return string.Empty; }
                break;
            }
            if (node is IText text && maxLength > 0)
            {
                string data = text.Data;
                parts.Add(data.Length <= maxLength ? data : SliceDistributionText(data, maxLength, preceding).ToString());
                maxLength -= Math.Min(maxLength, data.Length);
            }
            if (preceding && maxLength == 0) { break; }
        }
        if (preceding) { parts.Reverse(); }
        return string.Concat(parts);
    }

    private static IEnumerable<JObject> JsonObjects(JToken token)
        => token is JObject value ? value.DescendantsAndSelf().OfType<JObject>() : token is JContainer container ? container.Descendants().OfType<JObject>() : [];

    // 既知Next文字列を文書順に復号・連結し、通常JSONレコードだけを読みます。
    private static IReadOnlyList<JToken> ReadEmbeddedDocuments(IHtmlDocument document)
    {
        var result = new List<JToken>();
        var flight = new StringBuilder();
        foreach (IElement script in FindElements(document, "script"))
        {
            string text = script.TextContent.Trim();
            if (text.StartsWith('{') || text.StartsWith('['))
            {
                try { result.Add(JToken.Parse(text)); } catch (JsonException) { }
            }
            int offset = 0;
            const string marker = "self.__next_f.push(";
            while ((offset = text.IndexOf(marker, offset, StringComparison.Ordinal)) >= 0)
            {
                offset += marker.Length;
                using var jsonReader = new JsonTextReader(new StringReader(text[offset..]));
                try
                {
                    var chunk = JToken.ReadFrom(jsonReader);
                    if (chunk is JArray array && array.Count >= 2 && array[0].Type == JTokenType.Integer
                        && (int)array[0] == 1 && array[1].Type == JTokenType.String) { flight.Append((string)array[1]); }
                }
                catch (JsonException) { }
            }
        }
        foreach (string line in flight.ToString().Split('\n'))
        {
            int separator = line.IndexOf(':');
            if (separator < 1 || !line[..separator].All(Uri.IsHexDigit)) { continue; }
            string json = line[(separator + 1)..].TrimStart();
            if (!json.StartsWith('{') && !json.StartsWith('[')) { continue; }
            try { result.Add(JToken.Parse(json)); } catch (JsonException) { }
        }
        return result;
    }

    private static string ReadBmsSearchWorkPageId(Uri pageUri)
    {
        const string prefix = "/bmses/";
        if (!IsBmsSearchInfoUri(pageUri) || !pageUri.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal)) { return null; }
        string id = pageUri.AbsolutePath[prefix.Length..];
        if (id.EndsWith('/')) { id = id[..^1]; }
        return id.Length != 0 && !id.Contains('/') ? Uri.UnescapeDataString(id) : null;
    }

    /// <summary>APIから切り替えた公開ページの最終URIが、照会した作品の公式URLかを調べます。</summary>
    internal static bool IsBmsSearchWorkPage(Uri pageUri, string id)
        => ReadBmsSearchWorkPageId(pageUri) is { } workId && workId == id;

    /// <summary>作品IDをエスケープして公式公開作品URLにします。</summary>
    internal static Uri BuildBmsSearchWorkPageUri(string id) => new("https://bmssearch.net/bmses/" + Uri.EscapeDataString(id));

    /// <summary>既存の文字列型・数値型IDをURLの単一パス区間へ渡せるかを判定します。</summary>
    internal static bool IsBmsSearchWorkId(string id) => !string.IsNullOrWhiteSpace(id) && id is not ("." or "..");

    private static bool IsBmsSearchWorkProperties(JObject item) => item.Parent switch
    {
        JProperty { Name: "props", Parent: JObject { Parent: null } } => true,
        // React Flightの要素は $、コンポーネント、キー、props の順です。
        JArray { Count: 4 } element => element[3] == item && PlaylistCollectionJson.ReadString(element[0]) == "$"
            && element[1].Type == JTokenType.String && element[2].Type is JTokenType.String or JTokenType.Null,
        _ => false
    };

    private static (IEnumerable<(string Url, PlaylistPackageCandidateRole? Role)> links, Uri candidateBase, bool explicitDistribution)
        StructuredDownloadCandidates(Uri pageUri, Uri referenceBase, IHtmlDocument document, JToken json,
            out IEnumerable<string> relatedCandidates, out bool isLegacyBmsSearchPage)
    {
        isLegacyBmsSearchPage = false;
        var objects = (json == null ? ReadEmbeddedDocuments(document).SelectMany(JsonObjects) : JsonObjects(json)).ToList();
        string[] segments = pageUri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        bool venue = IsVenueBmsSearchUri(pageUri);
        string workPageId = ReadBmsSearchWorkPageId(pageUri);
        JObject[] publishedWorks = document == null || workPageId == null ? [] : [.. objects.Where(IsBmsSearchWorkProperties)
            .Select(item => item["bms"]).OfType<JObject>()
            .Where(work => !string.IsNullOrEmpty(PlaylistCollectionJson.ReadString(work["id"])))];
        relatedCandidates = publishedWorks.Where(work => PlaylistCollectionJson.ReadString(work["id"]) == workPageId)
            .SelectMany(ReadBmsSearchRelatedUrls);
        var selected = new List<(string Url, PlaylistPackageCandidateRole? Role)>();
        void AddWorkDownloads(JToken downloads)
        {
            foreach ((string url, PlaylistPackageCandidateRole role) in ReadBmsSearchDownloads(downloads, PlaylistPackageCandidateRole.Body))
            {
                selected.Add((url, role));
            }
        }

        bool identified = false;
        if (venue)
        {
            foreach (JObject item in objects)
            {
                if (item["downloadLinks"] is not JArray links || item["exhibition"] is not JObject exhibition
                    || PlaylistCollectionJson.ReadString(exhibition["alias"]) != segments[^2] || item["number"]?.ToString() != segments[^1]) { continue; }
                identified = true;
                foreach (JObject link in links.OfType<JObject>().Where(link => !IsVenueEventPackage(link)))
                {
                    switch (PlaylistCollectionJson.ReadString(link["type"])?.ToUpperInvariant())
                    {
                        case "CORE":
                            selected.Add((PlaylistCollectionJson.ReadString(link["downloadURL"]), PlaylistPackageCandidateRole.Body));
                            break;
                        case "DIFF":
                            selected.Add((PlaylistCollectionJson.ReadString(link["downloadURL"]), PlaylistPackageCandidateRole.Diff));
                            break;
                        case "ADDITIONAL":
                            selected.Add((PlaylistCollectionJson.ReadString(link["downloadURL"]), PlaylistPackageCandidateRole.Additional));
                            break;
                    }
                }
            }
        }
        else
        {
            // 正規の作品URL以外を直接開いた場合は、従来どおり末尾区間で明示配布を照合します。
            string downloadWorkId = workPageId ?? segments[^1];
            foreach (JObject item in objects)
            {
                if (item["id"]?.ToString() != downloadWorkId || !HasPublishedDownloads(item["downloads"])) { continue; }
                identified = true;
                AddWorkDownloads(item["downloads"]);
            }
        }
        // JSON内の参照はHTMLのbaseに左右されず、実応答URIで解決します。
        if (identified) { return (selected, pageUri, true); }
        // 識別情報を持たない旧埋込み入力を扱います。別作品のデータへは移りません。
        bool hasIdentifiedWorks = objects.Any(item => venue ? item["number"] != null && item["exhibition"] is JObject
            : item["id"] != null && (item["downloads"] is JArray || item["title"]?.Type == JTokenType.String));
        // 公開作品の画面に再掲された関連リンクを、旧形式の明示配布として扱いません。
        if (hasIdentifiedWorks || publishedWorks.Length != 0) { return ([], pageUri, false); }
        isLegacyBmsSearchPage = !venue;
        var excluded = new HashSet<string>(StringComparer.Ordinal);
        foreach (JObject item in objects)
        {
            if (!venue)
            {
                AddWorkDownloads(item["downloads"]);
                continue;
            }
            if (item["downloadURL"]?.Type != JTokenType.String) { continue; }

            string url = (string)item["downloadURL"];
            PlaylistPackageCandidateRole? role = IsVenueEventPackage(item) ? null
                : PlaylistCollectionJson.ReadString(item["type"])?.ToUpperInvariant() switch
                {
                    "CORE" => PlaylistPackageCandidateRole.Body,
                    "ADDITIONAL" => PlaylistPackageCandidateRole.Additional,
                    _ => null,
                };
            if (role.HasValue) { selected.Add((url, role)); }
            else if (TryCreateLegacyAnchorCandidate(pageUri, url, out Uri resolved, allowDriveFolder: true)) { excluded.Add(CreatePlaylistUrlDownloadKey(resolved)); }
        }
        if (!venue && selected.Any(link => link.Role != PlaylistPackageCandidateRole.Additional)) { return (selected, pageUri, false); }

        bool hasLegacyCore = venue && selected.Any(link => link.Role == PlaylistPackageCandidateRole.Body);
        var previews = new HashSet<string>(StringComparer.Ordinal);
        if (venue)
        {
            foreach (JObject work in objects.Select(item => item["bms"]).OfType<JObject>())
            {
                if (TryCreateLegacyAnchorCandidate(pageUri, PlaylistCollectionJson.ReadString(work["previewUrl"]), out Uri preview, allowDriveFolder: true))
                {
                    previews.Add(CreatePlaylistUrlDownloadKey(preview));
                }
            }
        }
        IEnumerable<(string Url, PlaylistPackageCandidateRole? Role)> legacy = LegacyCandidates();
        return (venue ? legacy.OrderBy(link => link.Role == PlaylistPackageCandidateRole.Additional) : legacy, referenceBase, false);

        IEnumerable<(string Url, PlaylistPackageCandidateRole? Role)> LegacyCandidates()
        {
            var embeddedRoles = new Dictionary<string, PlaylistPackageCandidateRole?>(StringComparer.Ordinal);
            var embeddedRequests = new Dictionary<string, PlaylistPackageCandidateRole?>(StringComparer.Ordinal);
            var anchorRequests = new HashSet<(string Request, PlaylistPackageCandidateRole? Role)>();
            foreach ((string url, PlaylistPackageCandidateRole? role) in selected.OrderBy(link => link.Role == PlaylistPackageCandidateRole.Additional))
            {
                if (TryCreateLegacyAnchorCandidate(pageUri, url, out Uri resolved, allowDriveFolder: true))
                {
                    string key = CreatePlaylistUrlDownloadKey(resolved);
                    if (role == PlaylistPackageCandidateRole.Additional && previews.Contains(key))
                    {
                        excluded.Add(key);
                        continue;
                    }
                    string request = NormalizeCollectionRequest(resolved)?.AbsoluteUri;
                    if (request != null && !embeddedRequests.TryAdd(request, role)) { continue; }

                    if (!embeddedRoles.TryAdd(key, role) && embeddedRoles[key] != role) { embeddedRoles[key] = null; }
                    yield return (resolved.AbsoluteUri, role);
                }
                else if (hasLegacyCore && role == PlaylistPackageCandidateRole.Body
                    && !string.IsNullOrWhiteSpace(url) && Uri.TryCreate(pageUri, url.Trim(), out resolved))
                {
                    // 旧COREはアンカーの候補条件に当てはまらないURLも、従来どおりスキームの判定対象にします。
                    yield return (resolved.AbsoluteUri, role);
                }
            }
            if (document == null) { yield break; }

            PlaylistPackageCandidateRole? sourceRole = null;
            bool excludedSource = false;
            bool embeddedSource = false;
            foreach (IElement anchor in FindElements(document, "a"))
            {
                string href = anchor.GetAttribute("href");
                if (!TryCreateLegacyAnchorCandidate(referenceBase, href, out Uri resolved, allowDriveFolder: embeddedRequests.Count > 0)
                    || IsGoogleDriveEmbeddedFolderPageUri(resolved) && !embeddedRequests.ContainsKey(resolved.AbsoluteUri))
                {
                    if (hasLegacyCore && !string.IsNullOrWhiteSpace(href)) { embeddedSource = false; }
                    continue;
                }
                string key = CreatePlaylistUrlDownloadKey(resolved);
                bool preview = previews.Contains(key);
                bool excludedLink = excluded.Contains(key) || (hasLegacyCore && preview);
                string request = NormalizeCollectionRequest(resolved)?.AbsoluteUri;
                PlaylistPackageCandidateRole? embeddedRole = (request == null ? null : embeddedRequests.GetValueOrDefault(request))
                    ?? embeddedRoles.GetValueOrDefault(key);
                string label = DistributionAnchorLabel(anchor);
                (PlaylistPackageCandidateRole? role, bool mirror) = ReadDistributionRole(label, ref sourceRole,
                    excludedLink ? PlaylistPackageCandidateRole.Additional : embeddedRole);
                if (!mirror)
                {
                    excludedSource = excludedLink;
                    embeddedSource = embeddedRole.HasValue && !excludedLink;
                }
                if (excludedLink || mirror && role == PlaylistPackageCandidateRole.Additional
                    && (excludedSource || embeddedSource && preview)) { continue; }
                // 埋込み本体があるページでは、従来の配布範囲に結び付けられるアンカーだけを残します。
                if (hasLegacyCore && !embeddedRole.HasValue
                    && (!mirror || !embeddedSource || ClassifyDistributionLabel(label).HasValue)) { continue; }
                // 独立アンカーが同じURIに異なる役割を示す場合は、役割ごとの照合条件を残します。
                if ((!venue && !embeddedRole.HasValue) || request == null
                    || !embeddedRequests.ContainsKey(request) && anchorRequests.Add((request, role))) { yield return (href, role); }
            }
        }
    }

    /// <summary>BMS SEARCHのAPIと作品ページが共有する配布欄を読み、ミラーには配布元の役割を、未分類の配布元には上位データの役割を使います。</summary>
    internal static IEnumerable<(string Url, PlaylistPackageCandidateRole Role)> ReadBmsSearchDownloads(JToken downloads, PlaylistPackageCandidateRole inheritedRole)
    {
        if (downloads is not JArray entries) { yield break; }
        PlaylistPackageCandidateRole? sourceRole = null;
        foreach (JObject link in entries.OfType<JObject>())
        {
            string url = PlaylistCollectionJson.ReadString(link["url"]);
            if (string.IsNullOrWhiteSpace(url)) { continue; }
            string type = PlaylistCollectionJson.ReadString(link["type"]);
            string name = PlaylistCollectionJson.ReadString(link["name"]);
            (PlaylistPackageCandidateRole? role, bool _) = ReadDistributionRole($"{type} {name}", ref sourceRole, ClassifyDistributionLabel(type));
            yield return (url, role ?? inheritedRole);
        }
    }

    private static bool HasPublishedDownloads(JToken value)
        => value is JArray downloads && downloads.OfType<JObject>().Any(link => link["url"]?.Type == JTokenType.String);

    private static bool IsVenueEventPackage(JObject value)
        => value.Ancestors().OfType<JProperty>().Any(property => property.Name == "packages");

    private static bool TryCreateLegacyAnchorCandidate(Uri pageUri, string href, out Uri candidate, bool allowDriveFolder = false)
    {
        if (TryCreateResolvableDownloadUri(pageUri, href, out candidate)) { return true; }
        if (!Uri.TryCreate(pageUri, href?.Trim(), out candidate)) { return false; }
        if (IsHttpOrHttps(candidate))
        {
            if (!allowDriveFolder || NormalizeGoogleDriveFolderUri(candidate) is not { } embedded) { return false; }
            candidate = embedded;
            return true;
        }
        // 旧anchor互換でも配布ファイルという形は要求します。作者連絡・画面操作リンクを候補へ広げません。
        return candidate.Scheme is not ("mailto" or "javascript")
            && IsDownloadAndInstallCandidateFileName(Path.GetFileName(candidate.AbsolutePath));
    }
}
