using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using static BeMusicSeeker.Models.PlaylistHtmlDocument;

namespace BeMusicSeeker.Models;

internal sealed partial class PlaylistUrlAcquisitionWorkflow
{
    // 通常のURL取得では先頭の解決結果と従来の非HTTP判定を使います。
    private static (Uri resolvedUri, bool unsupportedScheme) ResolveSharedDownloadPage(Uri pageUri, string text)
    {
        if (pageUri == null)
        {
            return (null, false);
        }
        JToken json = IsVenueBmsSearchUri(pageUri) || IsBmsSearchInfoUri(pageUri) ? PlaylistCollectionJson.Parse(text) : null;
        XDocument document = ParsePageHtml(text, json);
        Uri referenceBase = GetReferenceBase(document, pageUri);
        (IReadOnlyList<Uri> links, bool unsupportedScheme, PlaylistPackageCandidateRole? role)? resolved = ResolveSharedDownloadPageLinks(pageUri, referenceBase, document, collectAll: false, json);
        return (resolved?.links.FirstOrDefault(), resolved?.unsupportedScheme ?? false);
    }

    private static XDocument ParsePageHtml(string text, JToken json)
        => json != null || StartsLikeJson(text) ? null : Parse(text);

    // 専用の配布ページであれば候補が空でも結果を返します。対象外のURIだけが一般の作者ページです。
    private static (IReadOnlyList<Uri> links, bool unsupportedScheme, PlaylistPackageCandidateRole? role)? ResolveSharedDownloadPageLinks(
        Uri pageUri, Uri referenceBase, XDocument document, bool collectAll, JToken json)
    {
        if (document == null && (json == null || !IsVenueBmsSearchUri(pageUri) && !IsBmsSearchInfoUri(pageUri)))
        {
            return null;
        }
        if (IsGoogleDriveFolderLink(pageUri))
        {
            return ([], false, null);
        }
        if (IsGoogleDriveHost(pageUri))
        {
            (Uri resolvedUri, bool unsupportedScheme) = ResolveDriveForm(pageUri, referenceBase, document);
            return (resolvedUri == null ? [] : [resolvedUri], unsupportedScheme, null);
        }
        if (IsExactHostOrSubdomain(pageUri.Host, "mediafire.com"))
        {
            return ResolveMediaFireLinks(referenceBase, document, collectAll);
        }

        IEnumerable<string> candidates;
        Uri candidateBase;
        PlaylistPackageCandidateRole? role;
        bool manbow = IsManbowDownloadPageUri(pageUri);
        bool explicitDistribution;
        if (manbow)
        {
            candidates = ManbowCandidates(document, collectAll);
            candidateBase = referenceBase;
            role = PlaylistPackageCandidateRole.Body;
            explicitDistribution = true;
        }
        else if (IsVenueBmsSearchUri(pageUri) || IsBmsSearchInfoUri(pageUri))
        {
            (candidates, candidateBase, role, explicitDistribution) = StructuredDownloadCandidates(pageUri, referenceBase, document, collectAll, json);
        }
        else
        {
            return null;
        }

        var links = new List<Uri>();
        bool nonHttp = false, http = false;
        foreach (string textUri in candidates)
        {
            if (string.IsNullOrWhiteSpace(textUri) || !Uri.TryCreate(candidateBase, textUri.Trim(), out Uri candidate))
            {
                continue;
            }
            if (!IsHttpOrHttps(candidate))
            {
                nonHttp = true;
                continue;
            }
            http = true;
            if (IsGoogleDriveFolderLink(candidate))
            {
                continue;
            }
            if (collectAll && explicitDistribution)
            {
                // 作品の配布欄が示したURLは、拡張子や配布ページかどうかを取得応答で判定します。
                links.Add(NormalizeDownloadUri(candidate));
            }
            else if (TryCreateResolvableDownloadUri(candidateBase, textUri, manbow, out Uri resolved))
            {
                links.Add(resolved);
            }
            if (!collectAll && links.Count > 0)
            {
                break;
            }
        }
        return (links, nonHttp && !http, role);
    }

    private static (IReadOnlyList<Uri> links, bool unsupportedScheme, PlaylistPackageCandidateRole? role) ResolveMediaFireLinks(
        Uri referenceBase, XDocument document, bool collectAll)
    {
        var links = new List<Uri>();
        Uri preferred = null;
        bool nonHttp = false, http = false;
        foreach (XElement anchor in FindElements(document, "a"))
        {
            bool isButton = string.Equals(Attribute(anchor, "id"), "downloadButton", StringComparison.OrdinalIgnoreCase);
            string classes = Attribute(anchor, "class") ?? string.Empty;
            if (!isButton && !classes.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Contains("popsok", StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }
            string href = Attribute(anchor, "href");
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
            if (!IsExactHostOrSubdomain(candidate.Host, "mediafire.com"))
            {
                continue;
            }
            links.Add(candidate);
            if (isButton)
            {
                preferred ??= candidate;
            }
        }
        if (!collectAll && links.Count > 0)
        {
            return ([preferred ?? links[0]], false, null);
        }
        return (links, nonHttp && !http, null);
    }

    private static bool IsGoogleDriveFolderLink(Uri uri)
    {
        return IsGoogleDriveHost(uri)
            && Regex.IsMatch(uri.AbsolutePath, @"\A/(?:folderview/?\z|(?:drive/(?:u/[0-9]+/|mobile/)?)?folders(?:/|\z))",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static (Uri resolvedUri, bool unsupportedScheme) ResolveDriveForm(Uri pageUri, Uri referenceBase, XDocument document)
    {
        XElement form = FindElements(document, "form").FirstOrDefault(element => string.Equals(Attribute(element, "id"), "download-form", StringComparison.OrdinalIgnoreCase));
        if (form == null || Attribute(form, "method") is string method && !method.Equals("get", StringComparison.OrdinalIgnoreCase)) { return (null, false); }
        string formAction = Attribute(form, "action");
        Uri action = pageUri;
        if (!string.IsNullOrWhiteSpace(formAction) && !Uri.TryCreate(referenceBase, formAction.Trim(), out action))
        {
            return (null, false);
        }
        if (!IsHttpOrHttps(action)) { return (null, true); }
        if (!IsGoogleDriveHost(action) || IsGoogleDriveFolderLink(action)) { return (null, false); }
        List<KeyValuePair<string, string>> query = ParseQueryParameters(action.Query);
        foreach (XElement input in FindElements(form, "input"))
        {
            string name = Attribute(input, "name"), type = Attribute(input, "type");
            if (string.IsNullOrWhiteSpace(name) || !string.Equals(type, "hidden", StringComparison.OrdinalIgnoreCase)
                || Attribute(input, "disabled") != null
                || Attribute(input, "form") is string formId && !formId.Equals("download-form", StringComparison.OrdinalIgnoreCase)
                || input.Ancestors().FirstOrDefault(element => Tag(element, "form")) != form)
            {
                continue;
            }
            SetQueryParameter(query, name, Attribute(input, "value") ?? string.Empty);
        }
        return (BuildUriWithQuery(action, query), false);
    }

    private static IEnumerable<string> ManbowCandidates(XDocument document, bool forCollection)
    {
        XElement heading = document.Descendants().FirstOrDefault(element => (Tag(element, "th") || Tag(element, "td")) && IsPageElement(element)
            && string.Concat(element.Value.Where(character => !char.IsWhiteSpace(character))).Equals("DownloadAddress", StringComparison.OrdinalIgnoreCase));
        XElement cell = heading?.ElementsAfterSelf().FirstOrDefault();
        if (cell == null || !Tag(cell, "td")) { yield break; }
        bool first = true;
        foreach (XElement anchor in FindElements(cell, "a"))
        {
            string href = Attribute(anchor, "href");
            if (string.IsNullOrWhiteSpace(href))
            {
                continue;
            }
            string context = $"{ManbowInlineLabel(anchor, preceding: true)} {anchor.Value} {ManbowInlineLabel(anchor, preceding: false)}";
            bool mirror = context.Contains("mirror", StringComparison.OrdinalIgnoreCase) || context.Contains("ミラー", StringComparison.Ordinal);
            string packageLabel = Regex.Replace(context, @"BGA\s*(?:同梱|反映済み|全部入り)", "", RegexOptions.IgnoreCase);
            bool additional = Regex.IsMatch(packageLabel, @"BGA|追加|差分|高画質|高解像|additional|\bDIFF\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            // 通常URL取得では先頭の実リンクが指す配布物を使い、収集では追加物を除いた先頭の本体から選びます。
            if (additional && (forCollection || !first))
            {
                continue;
            }
            if (first || mirror)
            {
                yield return href;
            }
            first = false;
        }
    }

    // 同じ行でアンカーに挟まれた説明は次のリンクに属します。行末の説明だけが直前のリンクに掛かります。
    private static string ManbowInlineLabel(XElement anchor, bool preceding)
    {
        static bool Inline(XElement element) => Tag(element, "a") ? string.IsNullOrWhiteSpace(Attribute(element, "href"))
            : element.Name.LocalName.ToLowerInvariant() is not
            ("br" or "hr" or "p" or "div" or "li" or "ul" or "ol" or "dl" or "dt" or "dd" or "table" or "tr" or "td" or "th"
            or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "blockquote" or "pre" or "section" or "article" or "header" or "footer"
            or "aside" or "nav" or "main" or "figure" or "figcaption" or "address" or "center" or "form" or "fieldset" or "script" or "style"
            or "template" or "noscript" or "iframe" or "object" or "button" or "select" or "textarea");

        var parts = new List<string>();
        XNode node = anchor;
        while (true)
        {
            XNode sibling = preceding ? node.PreviousNode : node.NextNode;
            if (sibling == null)
            {
                if (node.Parent is not XElement parent || !Inline(parent)) { break; }
                node = parent;
                continue;
            }
            node = sibling;
            while (node is XElement inline && Inline(inline) && (preceding ? inline.LastNode : inline.FirstNode) is XNode child)
            {
                node = child;
            }
            if (node is XElement boundary && !Inline(boundary))
            {
                if (!preceding && Tag(boundary, "a")) { return string.Empty; }
                break;
            }
            if (node is XText text) { parts.Add(text.Value); }
        }
        if (preceding) { parts.Reverse(); }
        return string.Concat(parts);
    }

    private static IEnumerable<JObject> JsonObjects(JToken token)
        => token is JObject value ? value.DescendantsAndSelf().OfType<JObject>() : token is JContainer container ? container.Descendants().OfType<JObject>() : [];

    // 既知Next文字列を文書順に復号・連結し、通常JSONレコードだけを読みます。
    private static IReadOnlyList<JToken> ReadEmbeddedDocuments(XDocument document)
    {
        var result = new List<JToken>();
        var flight = new StringBuilder();
        foreach (XElement script in FindElements(document, "script"))
        {
            string text = script.Value.Trim();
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

    private static (IEnumerable<string> links, Uri candidateBase, PlaylistPackageCandidateRole? role, bool explicitDistribution) StructuredDownloadCandidates(Uri pageUri, Uri referenceBase, XDocument document, bool forCollection, JToken json)
    {
        var objects = (json == null ? ReadEmbeddedDocuments(document).SelectMany(JsonObjects) : JsonObjects(json)).ToList();
        string[] segments = pageUri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        bool venue = IsVenueBmsSearchUri(pageUri);
        var selected = new List<string>();
        bool identified = false;
        if (venue)
        {
            foreach (JObject item in objects)
            {
                if (item["downloadLinks"] is not JArray links || item["exhibition"] is not JObject exhibition
                    || PlaylistCollectionJson.ReadString(exhibition["alias"]) != segments[^2] || item["number"]?.ToString() != segments[^1]) { continue; }
                identified = true;
                selected.AddRange(links.OfType<JObject>().Where(link => string.Equals(PlaylistCollectionJson.ReadString(link["type"]), "CORE", StringComparison.OrdinalIgnoreCase) && !IsVenueEventPackage(link))
                    .Select(link => PlaylistCollectionJson.ReadString(link["downloadURL"])).Where(url => url != null));
            }
        }
        else
        {
            foreach (JObject item in objects)
            {
                if (item["id"]?.ToString() != segments[^1] || item["downloads"] is not JArray downloads) { continue; }
                // 同IDの省略形は配布候補を持つ完全データの代わりにしません。
                if (!HasPublishedDownloads(downloads)) { continue; }
                identified = true;
                selected.AddRange(downloads.OfType<JObject>().Select(link => PlaylistCollectionJson.ReadString(link["url"])).Where(url => url != null));
            }
        }
        // サイトのJSON参照は純JSONと埋込みのどちらも、HTMLのbaseに左右されず実応答URIで解決します。
        if (identified) { return (selected, pageUri, PlaylistPackageCandidateRole.Body, true); }
        // 識別情報を持たない旧埋込み入力は既存契約として残します。別作品の構造化データはここへ降ろしません。
        bool hasIdentifiedWorks = objects.Any(item => venue ? item["number"] != null && item["exhibition"] is JObject
            : item["id"] != null && (HasPublishedDownloads(item["downloads"]) || forCollection
                && (item["downloads"] is JArray || item["title"]?.Type == JTokenType.String)));
        if (hasIdentifiedWorks && (forCollection || !venue))
        {
            return ([], pageUri, null, false);
        }
        var excluded = new HashSet<string>(StringComparer.Ordinal);
        foreach (JObject item in objects)
        {
            if (venue && item["downloadURL"]?.Type == JTokenType.String)
            {
                string url = (string)item["downloadURL"];
                bool core = string.Equals(PlaylistCollectionJson.ReadString(item["type"]), "CORE", StringComparison.OrdinalIgnoreCase);
                bool eventPackage = IsVenueEventPackage(item);
                if (core && !hasIdentifiedWorks && !eventPackage) { selected.Add(url); }
                else if (TryCreateLegacyAnchorCandidate(pageUri, url, out Uri resolved)) { excluded.Add(CreatePlaylistUrlDownloadKey(resolved)); }
            }
            if (!venue && !hasIdentifiedWorks && item["downloads"] is JArray downloads)
            { selected.AddRange(downloads.OfType<JObject>().Select(link => PlaylistCollectionJson.ReadString(link["url"])).Where(url => url != null)); }
        }
        if (selected.Count > 0) { return (selected, pageUri, PlaylistPackageCandidateRole.Body, false); }
        IEnumerable<string> anchors = document == null ? [] : FindElements(document, "a").Select(element => Attribute(element, "href"))
            .Where(url => TryCreateLegacyAnchorCandidate(referenceBase, url, out Uri resolved) && !excluded.Contains(CreatePlaylistUrlDownloadKey(resolved)));
        return (anchors, referenceBase, null, false);
    }

    private static bool HasPublishedDownloads(JToken value)
        => value is JArray downloads && downloads.OfType<JObject>().Any(link => link["url"]?.Type == JTokenType.String);

    private static bool IsVenueEventPackage(JObject value)
        => value.Ancestors().OfType<JProperty>().Any(property => property.Name == "packages");

    private static bool TryCreateLegacyAnchorCandidate(Uri pageUri, string href, out Uri candidate)
    {
        if (TryCreateResolvableDownloadUri(pageUri, href, false, out candidate)) { return true; }
        // 旧anchor互換でも配布ファイルという形は要求します。作者連絡・画面操作リンクを候補へ広げません。
        if (!Uri.TryCreate(pageUri, href?.Trim(), out candidate) || IsHttpOrHttps(candidate)
            || candidate.Scheme is "mailto" or "javascript") { return false; }
        return IsDownloadAndInstallCandidateFileName(Path.GetFileName(candidate.AbsolutePath));
    }
}
