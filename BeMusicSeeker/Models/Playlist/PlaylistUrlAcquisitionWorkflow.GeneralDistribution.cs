using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using BeMusicSeeker.Models.BmsLibraryInternal;
using static BeMusicSeeker.Models.PlaylistHtmlDocument;

namespace BeMusicSeeker.Models;

/// <summary>一般配布ページの推測候補とDrive一覧に載る書庫を、本文やDOMなしで対象ごとに順位付けします。</summary>
internal sealed class PlaylistGeneralDistributionLinks
{
    /// <summary>一つの文書から確認する推測候補の正規化URLの上限です。</summary>
    private const int MaxCandidates = 8;

    /// <summary>この長さ（UTF-16のコード単位）以下の比較キーは、区切りで囲まれた一致だけを曲名の一致とします。</summary>
    private const int MaxBoundedTitleLength = 3;

    private static readonly Regex separators = new(@"[^\p{L}\p{M}\p{N}]+", RegexOptions.CultureInvariant);

    private readonly Candidate[] candidates;

    /// <summary>応答を解放する前に収集した、不変の掲載根拠を保持します。</summary>
    internal PlaylistGeneralDistributionLinks(IEnumerable<Candidate> candidates) => this.candidates = candidates.ToArray();

    /// <summary>対象によらない得点と、曲名を照合する掲載箇所を保持します。役割の指定がないDriveの子は親の役割を継ぎます。</summary>
    internal sealed record Candidate(Uri Uri, PlaylistPackageCandidateRole? Role, int Score, string UrlText, string AnchorText,
        string InlineText, string BlockText);

    /// <summary>譜面または明細の生タイトルから一度だけ比較キーを作ります。</summary>
    internal static string GetTitleKey(string rawTitle)
        => Fold(InstallEstimationMetadataNormalizer.NormalizeTitleForTieBreak(rawTitle));

    /// <summary>曲名の区切りとURLやラベル上の区切りを共通化します。掲載文言の末尾は削りません。</summary>
    internal static string Fold(string value) => separators.Replace(value.Normalize(NormalizationForm.FormKC), " ").Trim();

    /// <summary>掲載された役割が用途に合うリンクを選び、取得元の照合条件を継承します。正規化URLごとの最も強い根拠を得点順・同点は掲載順で返します。</summary>
    internal IReadOnlyList<PlaylistCollectionPageLink> GetLinks(string titleKey, PlaylistPackageCandidateRole inheritedRole,
        Func<PlaylistPackageCandidateRole, bool> eligible, CancellationToken token)
    {
        var best = new Dictionary<string, (Candidate Candidate, int Score, int Order)>(StringComparer.Ordinal);
        for (int index = 0; index < candidates.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            Candidate candidate = candidates[index];
            if (!eligible(candidate.Role ?? inheritedRole)) { continue; }
            int score = candidate.Score + (HasTitle(candidate.UrlText) ? 3 : 0) + (HasTitle(candidate.AnchorText) ? 30 : 0)
                + (HasTitle(candidate.InlineText) || HasTitle(candidate.BlockText) ? 40 : 0);
            if (score > 0 && (!best.TryGetValue(candidate.Uri.AbsoluteUri, out (Candidate Candidate, int Score, int Order) prior) || score > prior.Score))
            {
                best[candidate.Uri.AbsoluteUri] = (candidate, score, index);
            }
        }
        PlaylistCollectionPageLink[] links = [.. best.Values.OrderByDescending(item => item.Score).ThenBy(item => item.Order).Take(MaxCandidates)
            .Select(item => new PlaylistCollectionPageLink(item.Candidate.Uri,
                item.Candidate.Role is { } declaredRole ? PlaylistCollectionPage.ResolveRole(declaredRole, inheritedRole) : inheritedRole,
                PlaylistCollectionDocumentKind.Download))];
        token.ThrowIfCancellationRequested();
        return links;

        bool HasTitle(string text)
        {
            if (titleKey.Length == 0 || text == null) { return false; }
            if (titleKey.Length > MaxBoundedTitleLength) { return text.Contains(titleKey, StringComparison.OrdinalIgnoreCase); }
            // 短い曲名は別の語の一部に当たりやすいため、畳んだ文字列の空白か端で囲まれた一致だけを使います。
            for (int index = text.IndexOf(titleKey, StringComparison.OrdinalIgnoreCase); index >= 0;
                index = text.IndexOf(titleKey, index + 1, StringComparison.OrdinalIgnoreCase))
            {
                int end = index + titleKey.Length;
                if ((index == 0 || text[index - 1] == ' ') && (end == text.Length || text[end] == ' ')) { return true; }
            }
            return false;
        }
    }
}

internal sealed partial class PlaylistUrlAcquisitionWorkflow
{
    // 長い本文をリンクの説明に取り込まず、各箇所のリンクに近い短文を比較します。
    private const int MaxLocalDistributionTextLength = 256;

    private readonly record struct BlockEvidence(string Text, bool HasDownloadLabel, bool IsNonDistribution, PlaylistPackageCandidateRole? Role);

    private static readonly string[] NonDistributionDomains =
    [
        "twitter.com", "x.com", "t.co", "bsky.app", "facebook.com", "instagram.com", "threads.net", "discord.com", "discord.gg",
        "youtube.com", "youtu.be", "nicovideo.jp", "nico.ms", "soundcloud.com", "bandcamp.com", "spotify.com",
        "music.apple.com", "vimeo.com", "twitch.tv", "tiktok.com", "bilibili.com", "forms.gle", "formrun.net", "form-mailer.jp"
    ];

    private const string NonDistributionOperationPattern = @"(?:preview|sample|banner|advert(?:isement)?s?|ads?|screenshot|log[ -]?in|sign[ -]?in|sign[ -]?up|share|player)";

    private static readonly Regex nonDistributionPath = new(
        @"(?:\A|[/_.\-])" + NonDistributionOperationPattern + @"(?:\z|[/_.\-])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex nonDistributionOperation = new(
        @"\A" + NonDistributionOperationPattern + @"\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex nonDistributionLabel = new(
        @"\b(?:preview|sample|banner|advert(?:isement)?s?|ads?|screenshot|log[ -]?in|sign[ -]?in|sign[ -]?up|share (?:this|on)|player)\b|試聴|プレビュー|サンプル|広告|バナー|ログイン|通報",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex downloadLabel = new(
        @"\bdownloads?\b|ダウンロード|配布", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex archiveCapturePath = new(
        @"\A/web/[0-9]{1,14}(?:[a-z]{2}_)?/https?://[^/]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>作品に関連する配布候補をHTTP(S)の取得用URIに変換し、送信不能なホスト名、自己参照、明らかな非配布先を除きます。</summary>
    internal static bool TryNormalizeDistributionCandidate(Uri pageUri, Uri candidate, out Uri normalized)
    {
        return TryNormalizeDistributionLink(NormalizeCollectionRequest(pageUri)?.AbsoluteUri, candidate, out normalized);
    }

    private static bool TryNormalizeDistributionLink(string normalizedPage, Uri candidate, out Uri normalized)
    {
        normalized = null;
        if (candidate is not { IsAbsoluteUri: true, UserInfo.Length: 0 } || !IsHttpOrHttps(candidate)
            || IsGoogleDriveFolderLink(candidate) || IsNonDistributionUri(candidate))
        {
            return false;
        }
        Uri request = NormalizeCollectionRequest(candidate);
        if (request == null || string.Equals(request.AbsoluteUri, normalizedPage, StringComparison.Ordinal)
            || (!string.Equals(request.AbsoluteUri, candidate.AbsoluteUri, StringComparison.Ordinal) && IsNonDistributionUri(request)))
        {
            return false;
        }
        normalized = request;
        return true;
    }

    /// <summary>要求先と転送先の専用ページ・共有サービス・認証ホストを一般探索から除きます。作者ページのパスやクエリは問いません。</summary>
    internal static bool CanSearchGeneralDistributionPage(Uri uri)
    {
        string host = uri.IdnHost.TrimEnd('.');
        return host is not ("drive.google.com" or "drive.usercontent.google.com" or "docs.google.com")
            && !IsDownloadSourcePageUri(uri) && !IsDistributionLoginHost(host)
            && !IsExactHostOrSubdomain(host, "mediafire.com")
            && !IsExactHostOrSubdomain(host, "dropbox.com") && !IsExactHostOrSubdomain(host, "dropboxusercontent.com")
            && !IsExactHostOrSubdomain(host, "onedrive.live.com") && !IsExactHostOrSubdomain(host, "1drv.ms")
            && !IsExactHostOrSubdomain(host, "pixeldrain.com");
    }

    private static bool IsDistributionLoginHost(string host)
        => IsExactHostOrSubdomain(host, "accounts.google.com") || IsExactHostOrSubdomain(host, "login.live.com")
            || IsExactHostOrSubdomain(host, "login.microsoftonline.com");

    private static bool IsNonDistributionUri(Uri uri)
    {
        string host;
        try { host = uri.IdnHost.TrimEnd('.'); }
        catch (UriFormatException) { return true; }
        string path = Uri.UnescapeDataString(uri.AbsolutePath);
        if (IsDistributionLoginHost(host) || NonDistributionDomains.Any(domain => IsExactHostOrSubdomain(host, domain))) { return true; }
        if (uri.Query.Length > 0)
        {
            // 操作の選択値と有効なフラグだけを調べ、ファイル名・署名・共有キーの値は配布先の識別に残します。
            foreach ((string key, string value) in ParseQueryParameters(uri.Query))
            {
                if (key.ToLowerInvariant() is "action" or "type" or "mode" or "operation" or "op" or "do" or "view")
                {
                    if (nonDistributionOperation.IsMatch(value)) { return true; }
                }
                else if (nonDistributionOperation.IsMatch(key) && value.ToLowerInvariant() is "" or "1" or "true" or "yes" or "on")
                {
                    return true;
                }
            }
        }

        // Waybackの時点を指定した実キャプチャと、カレンダー・ワイルドカード・画像表示を区別します。
        if (IsExactHostOrSubdomain(host, "web.archive.org"))
        {
            return !archiveCapturePath.IsMatch(path) || path.Contains("/screenshot", StringComparison.OrdinalIgnoreCase);
        }
        if (IsExactHostOrSubdomain(host, "mediafire.com")
            && (Regex.IsMatch(path, @"(?:^|[/_.\-])(?:repair|diagnosis)(?:$|[/_.\-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
                || string.Equals(GetQueryParameter(uri, "utm_source"), "mfftr", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }
        if (IsExactHostOrSubdomain(host, "getuploader.com")
            && Regex.IsMatch(path, @"(?:^|/)(?:report|abuse)(?:$|[/_.\-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            return true;
        }
        return nonDistributionPath.IsMatch(path)
            || IsExactHostOrSubdomain(host, "docs.google.com") && path.StartsWith("/forms/", StringComparison.OrdinalIgnoreCase)
            || Regex.IsMatch(path, @"(?:^|/)(?:contact|mailform|beatoraja|lunaticrave2)(?:$|[/_.\-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            || Regex.IsMatch(path, @"\.(?:mp3|ogg|wav|flac|aac|mp4|webm|png|jpe?g|gif|webp|exe|msi|apk)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static bool IsDistributionFileShare(Uri uri)
    {
        string host = uri.IdnHost;
        string path = uri.AbsolutePath;
        if (IsGoogleDriveHost(uri)) { return ExtractGoogleDriveFileId(uri) != null; }
        if (IsExactHostOrSubdomain(host, "mediafire.com")) { return ExtractMediaFireFileId(uri) != null; }
        if (IsDropboxDownloadLink(uri))
        {
            return path.StartsWith("/s/", StringComparison.Ordinal) || path.StartsWith("/scl/fi/", StringComparison.Ordinal);
        }
        return ReadPixelDrainFileId(uri, "/api/file/") != null || IsOneDriveFileShare(uri)
            || IsExactHostOrSubdomain(host, "onedrive.live.com") && path.Equals("/download", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(GetQueryParameter(uri, "resid"))
            || IsExactHostOrSubdomain(host, "getuploader.com")
                && Regex.IsMatch(path, @"\A/[^/]+/download/[0-9]+(?:/|\z)", RegexOptions.CultureInvariant);
    }

    private static PlaylistGeneralDistributionLinks ReadGeneralDistributionLinks(Uri pageUri, Uri referenceBase, IHtmlDocument document, CancellationToken token)
    {
        var candidates = new List<PlaylistGeneralDistributionLinks.Candidate>();
        var blocks = new Dictionary<IElement, BlockEvidence?>(ReferenceEqualityComparer.Instance);
        Func<IElement, BlockEvidence?> readBlock = GetBlockEvidence;
        string normalizedPage = NormalizeCollectionRequest(pageUri)?.AbsoluteUri;
        foreach (IHtmlAnchorElement anchor in FindElements(document, "a[href]").OfType<IHtmlAnchorElement>())
        {
            token.ThrowIfCancellationRequested();
            string href = anchor.GetAttribute("href")?.Trim();
            if (string.IsNullOrEmpty(href) || href[0] == '#' || !Uri.TryCreate(referenceBase, href, out Uri candidate)
                || !TryNormalizeDistributionLink(normalizedPage, candidate, out Uri normalized)
                || anchor.Closest("template, noscript, textarea") != null)
            {
                continue;
            }
            // 長いアンカーでも先頭だけを、曲名・役割・配布表示・非配布のすべての判定に使います。
            string label = SliceDistributionText(anchor.TextContent, MaxLocalDistributionTextLength).ToString();
            string foldedLabel = PlaylistGeneralDistributionLinks.Fold(label);
            if (nonDistributionLabel.IsMatch(foldedLabel)) { continue; }

            string before = DistributionInlineLabel(anchor, preceding: true, token, MaxLocalDistributionTextLength);
            string after = DistributionInlineLabel(anchor, preceding: false, token, MaxLocalDistributionTextLength);
            string inline = before + " " + after;
            BlockEvidence block = ReadGeneralDistributionBlockLabel(anchor, readBlock);
            string foldedInline = PlaylistGeneralDistributionLinks.Fold(inline);
            if (block.IsNonDistribution || nonDistributionLabel.IsMatch(foldedInline)) { continue; }
            string filePath = Uri.UnescapeDataString(candidate.AbsolutePath);
            string urlText = filePath + " " + Uri.UnescapeDataString(candidate.Query.Replace('+', ' '));
            string foldedUrl = PlaylistGeneralDistributionLinks.Fold(urlText);
            int score = IsDownloadAndInstallCandidateFileName(filePath) ? 10 : 0;
            if (downloadLabel.IsMatch(foldedUrl) || downloadLabel.IsMatch(foldedLabel)
                || downloadLabel.IsMatch(foldedInline) || block.HasDownloadLabel)
            {
                score += 5;
            }
            if (IsDistributionFileShare(normalized)) { score += 8; }
            if (IsDownloadSourcePageUri(normalized)) { score += 7; }

            PlaylistPackageCandidateRole role = ClassifyDistributionLabel(label) ?? ClassifyDistributionLabel(inline)
                ?? block.Role ?? PlaylistPackageCandidateRole.Package;
            candidates.Add(new(normalized, role, score, foldedUrl, foldedLabel, foldedInline, block.Text));
        }
        return candidates.Count == 0 ? null : new(candidates);

        BlockEvidence? GetBlockEvidence(IElement element)
        {
            if (!blocks.TryGetValue(element, out BlockEvidence? evidence))
            {
                // 同じセルや見出しは一度だけ読み、本文やDOMを持たずに短文を共有します。
                if (element.QuerySelector("a[href]") == null)
                {
                    string rawText = ReadGeneralDistributionBlockText(element, token);
                    string text = PlaylistGeneralDistributionLinks.Fold(rawText);
                    evidence = new(text, downloadLabel.IsMatch(text), nonDistributionLabel.IsMatch(text), ClassifyDistributionLabel(rawText));
                }
                blocks.Add(element, evidence);
            }
            return evidence;
        }
    }

    // 直前の見出しと表の項目名は、同じ構造の中でリンク直前にある場合だけ使います。
    private static BlockEvidence ReadGeneralDistributionBlockLabel(IElement anchor, Func<IElement, BlockEvidence?> read)
    {
        const string blockSelector = "p, div, li, dt, dd, td, th, section, article, figure, blockquote, center";
        IElement block = anchor.Closest(blockSelector);
        if (block == null) { return default; }
        if (anchor.Closest("td, th, table") is { LocalName: "td" or "th", PreviousElementSibling: { LocalName: "td" or "th" } cell }
            && read(cell) is { } description)
        {
            return description;
        }
        for (IElement item = anchor; item != null; item = item.ParentElement)
        {
            if (item.PreviousSibling is IText text && !string.IsNullOrWhiteSpace(text.Data)) { break; }
            if (item.PreviousElementSibling is { } previous)
            {
                return previous.LocalName is "h1" or "h2" or "h3" or "h4" or "h5" or "h6"
                    && item.ParentElement?.Closest(blockSelector) != null
                    ? read(previous).GetValueOrDefault() : default;
            }
            if (ReferenceEquals(item, block)) { break; }
        }
        return default;
    }

    private static string ReadGeneralDistributionBlockText(IElement element, CancellationToken token)
    {
        var text = new StringBuilder();
        for (INode node = element.FirstChild; node != null;)
        {
            token.ThrowIfCancellationRequested();
            if (node is IText part)
            {
                string data = part.Data;
                int remaining = MaxLocalDistributionTextLength - text.Length;
                text.Append(SliceDistributionText(data, remaining));
                if (data.Length >= remaining) { break; }
            }
            if (node is not IElement { LocalName: "script" or "style" or "template" or "noscript" }
                && node.FirstChild is { } child)
            {
                node = child;
                continue;
            }
            while (!ReferenceEquals(node, element) && node.NextSibling == null)
            {
                token.ThrowIfCancellationRequested();
                node = node.Parent;
            }
            node = ReferenceEquals(node, element) ? null : node.NextSibling;
        }
        return text.ToString();
    }

    private static ReadOnlySpan<char> SliceDistributionText(string value, int length, bool fromEnd = false)
    {
        if (value.Length <= length) { return value.AsSpan(); }
        if (fromEnd)
        {
            int start = value.Length - length;
            if (char.IsLowSurrogate(value[start])) { start++; }
            return value.AsSpan(start);
        }
        if (char.IsHighSurrogate(value[length - 1])) { length--; }
        return value.AsSpan(0, length);
    }
}
