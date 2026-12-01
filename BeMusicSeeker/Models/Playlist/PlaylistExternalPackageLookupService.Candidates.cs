using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BeMusicSeeker.Models;

/// <summary>候補を掲載した取得元が示す配布物の役割です。</summary>
internal enum PlaylistPackageCandidateRole
{
    /// <summary>対象譜面を含むパッケージです。</summary>
    Package,

    /// <summary>作品の本体またはそのミラーです。</summary>
    Body,

    /// <summary>対象譜面の差分です。</summary>
    Diff
}

internal sealed partial class PlaylistExternalPackageLookupService
{
    private const string GingerRush = "GingerRush";
    private const string Konmai = KonmaiPlaylistExternalPackageLookupProvider.ProviderIdValue;
    private const string Urls = "Urls";
    private const string BmsSearch = "BmsSearch";
    private const string Lr2Ir = "Lr2Ir";

    /// <summary>外部照会先の固定ホストを取得します。行URLと未定義の取得元には固定ホストがありません。</summary>
    /// <param name="providerId">取得元の識別子。</param>
    /// <returns>外部照会先のホスト名。固定ホストがなければ <see langword="null"/>。</returns>
    internal static string GetLookupHost(string providerId) => providerId switch
    {
        GingerRush => "gingerrush.com",
        Konmai => "bms.alvorna.com",
        BmsSearch => "api.bmssearch.net",
        Lr2Ir => "lr2ir.com",
        _ => null
    };

    /// <summary>指定した取得元の応答または行URLから対象譜面の配布候補を列挙します。</summary>
    /// <param name="providerId">取得元の識別子。</param>
    /// <param name="chartMd5">対象譜面の MD5。</param>
    /// <param name="bodyUrl">行が示す本体 URL。なければ <see langword="null"/>。</param>
    /// <param name="diffUrl">行が示す差分 URL。なければ <see langword="null"/>。</param>
    /// <param name="cancellationToken">照会と本文取得の取消。</param>
    /// <param name="canRequest">各照会の直前に次の送信を許可するか判定する関数。</param>
    /// <returns>取得済みの候補。取得元が未定義、未掲載、または応答から配布URLを読み取れなければ空。</returns>
    /// <exception cref="HttpRequestException">配布なしを示す 404 以外の HTTP エラー。</exception>
    internal async Task<IReadOnlyList<PlaylistExternalPackageLookupResult>> LookupCandidatesAsync(
        string providerId, string chartMd5, Uri bodyUrl, Uri diffUrl, CancellationToken cancellationToken, Func<bool> canRequest = null)
    {
        chartMd5 = (chartMd5 ?? string.Empty).ToLowerInvariant();
        if (providerId == Urls)
        {
            var results = new List<PlaylistExternalPackageLookupResult>();
            AddCandidate(results, Urls, chartMd5, bodyUrl, PlaylistPackageCandidateRole.Body);
            AddCandidate(results, Urls, chartMd5, diffUrl, PlaylistPackageCandidateRole.Diff);
            return results.AsReadOnly();
        }
        if (GetLookupHost(providerId) == null || !PlaylistCollectionJson.IsChartMd5(chartMd5))
        {
            return [];
        }

        string json;
        switch (providerId)
        {
            case GingerRush:
                json = await RequestAsync(BuildLookupUri(GingerRush, "/api/v1/files/package/" + chartMd5), canRequest, cancellationToken).ConfigureAwait(false);
                return ParseGinger(GingerRush, chartMd5, json) is { } ginger ? [ginger] : [];
            case Konmai:
                json = await RequestAsync(KonmaiPlaylistExternalPackageLookupProvider.BuildRequestUri(chartMd5), canRequest, cancellationToken).ConfigureAwait(false);
                return ParseKonmai(chartMd5, json) is { } konmai ? [konmai] : [];
            case BmsSearch:
                return await LookupBmsSearchAsync(chartMd5, canRequest, cancellationToken).ConfigureAwait(false);
            case Lr2Ir:
                json = await RequestAsync(BuildLookupUri(Lr2Ir, "/api/charts/" + chartMd5), canRequest, cancellationToken).ConfigureAwait(false);
                return ParseLr2Ir(chartMd5, json);
            default:
                return [];
        }
    }

    /// <summary>Gingerの配布URLと正規化済みの同梱譜面情報を解析します。</summary>
    internal static PlaylistExternalPackageLookupResult ParseGinger(string providerId, string chartMd5, string json)
    {
        if (PlaylistCollectionJson.Parse(json) is not JObject root
            || IsGingerDistributionStopped(root["banned"])
            || !PlaylistCollectionJson.TryResolveHttpUri(null, root["downloadURL"], out Uri downloadUri))
        {
            return null;
        }

        long? fileSize = null;
        if (root["fileSize"] is { Type: not JTokenType.Null } size)
        {
            if (!TryReadGingerFileSize(size, out long bytes))
            {
                return null;
            }
            fileSize = bytes;
        }

        string[] includedMd5s = root["songs"] is JArray songs
            ? songs.OfType<JObject>().Select(song => PlaylistCollectionJson.ReadString(song["md5"]))
                .Where(PlaylistCollectionJson.IsChartMd5).Select(md5 => md5.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToArray()
            : [];
        return new PlaylistExternalPackageLookupResult(providerId, chartMd5, downloadUri,
            PlaylistCollectionJson.ReadString(root["fileName"]), fileSize, includedMd5s: includedMd5s);
    }

    /// <summary>Konmaiの成功応答から本体パッケージの配布URLを解析します。</summary>
    internal static PlaylistExternalPackageLookupResult ParseKonmai(string chartMd5, string json)
    {
        if (PlaylistCollectionJson.Parse(json) is not JObject root
            || !string.Equals(PlaylistCollectionJson.ReadString(root["result"]), "success", StringComparison.OrdinalIgnoreCase)
            || root["data"] is not JObject data
            || !PlaylistCollectionJson.TryResolveHttpUri(null, data["song_url"], out Uri downloadUri))
        {
            return null;
        }
        return new PlaylistExternalPackageLookupResult(Konmai, chartMd5, downloadUri, PlaylistCollectionJson.ReadString(data["song_name"]));
    }

    private static bool TryReadGingerFileSize(JToken size, out long bytes)
    {
        bytes = 0;
        return size.Type is JTokenType.Integer or JTokenType.String
            && long.TryParse(size.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out bytes);
    }

    private static bool IsGingerDistributionStopped(JToken banned)
    {
        return banned?.Type switch
        {
            null or JTokenType.Null => false,
            JTokenType.Boolean => (bool)banned,
            JTokenType.Integer or JTokenType.String => banned.ToString() != "0",
            _ => true
        };
    }

    private async Task<IReadOnlyList<PlaylistExternalPackageLookupResult>> LookupBmsSearchAsync(
        string chartMd5, Func<bool> canRequest, CancellationToken cancellationToken)
    {
        Uri patternUri = BuildLookupUri(BmsSearch, "/v1/patterns/" + chartMd5);
        string json = await RequestAsync(patternUri, canRequest, cancellationToken).ConfigureAwait(false);
        if (PlaylistCollectionJson.Parse(json) is not JObject pattern
            || pattern["file"] is JObject file && !MatchesWhenPresent(file["hashMd5"], chartMd5))
        {
            return [];
        }

        var results = new List<PlaylistExternalPackageLookupResult>();
        if (pattern["bms"] is JObject bms && ReadWorkId(bms["id"]) is { Length: > 0 } id && id is not ("." or ".."))
        {
            Uri workUri = BuildLookupUri(BmsSearch, "/v1/bmses/" + Uri.EscapeDataString(id));
            string workJson = await RequestAsync(workUri, canRequest, cancellationToken).ConfigureAwait(false);
            if (PlaylistCollectionJson.Parse(workJson) is JObject work
                && (work["id"] == null || string.Equals(ReadWorkId(work["id"]), id, StringComparison.Ordinal)))
            {
                AddBmsSearchDownloads(results, chartMd5, work["downloads"], PlaylistPackageCandidateRole.Body);
            }
        }
        AddBmsSearchDownloads(results, chartMd5, pattern["downloads"], PlaylistPackageCandidateRole.Diff);
        return results.AsReadOnly();
    }

    private static string ReadWorkId(JToken token) => token?.Type switch
    {
        JTokenType.Integer => token.ToString(),
        JTokenType.String => (string)token,
        _ => null
    };

    private static void AddBmsSearchDownloads(List<PlaylistExternalPackageLookupResult> results, string chartMd5, JToken downloads, PlaylistPackageCandidateRole role)
    {
        if (downloads is not JArray entries)
        {
            return;
        }
        foreach (JObject link in entries.OfType<JObject>())
        {
            if (PlaylistCollectionJson.TryResolveHttpUri(null, link["url"], out Uri uri))
            {
                AddCandidate(results, BmsSearch, chartMd5, uri, role);
            }
        }
    }

    private static IReadOnlyList<PlaylistExternalPackageLookupResult> ParseLr2Ir(string chartMd5, string json)
    {
        if (PlaylistCollectionJson.Parse(json) is not JObject root || root["chart"] is not JObject chart
            || !MatchesWhenPresent(chart["md5"], chartMd5))
        {
            return [];
        }

        var results = new List<PlaylistExternalPackageLookupResult>();
        if (PlaylistCollectionJson.TryResolveHttpUri(null, chart["body_url"], out Uri bodyUrl))
        {
            AddCandidate(results, Lr2Ir, chartMd5, bodyUrl, PlaylistPackageCandidateRole.Body);
        }
        if (PlaylistCollectionJson.TryResolveHttpUri(null, chart["diff_url"], out Uri diffUrl))
        {
            AddCandidate(results, Lr2Ir, chartMd5, diffUrl, PlaylistPackageCandidateRole.Diff);
        }
        return results.AsReadOnly();
    }

    private static bool MatchesWhenPresent(JToken digest, string chartMd5)
        => digest == null || string.Equals(PlaylistCollectionJson.ReadString(digest), chartMd5, StringComparison.OrdinalIgnoreCase);

    private static void AddCandidate(List<PlaylistExternalPackageLookupResult> results, string providerId, string chartMd5, Uri uri, PlaylistPackageCandidateRole role)
    {
        if (PlaylistCollectionJson.IsHttpUri(uri))
        {
            results.Add(new PlaylistExternalPackageLookupResult(providerId, chartMd5, uri, role: role));
        }
    }

    private static Uri BuildLookupUri(string providerId, string path) => new("https://" + GetLookupHost(providerId) + path);

    private async Task<string> RequestAsync(Uri uri, Func<bool> canRequest, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (canRequest?.Invoke() == false)
        {
            return null;
        }
        try
        {
            return await lookupHttpClient.GetStringAsync(uri, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }
}

/// <summary>外部提供元と配布ページで使う、取得済み JSON の値と参照を読み取ります。</summary>
internal static class PlaylistCollectionJson
{
    /// <summary>JSON 本文を解析し、空または構文不正なら <see langword="null"/> を返します。</summary>
    internal static JToken Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }
        try
        {
            return JToken.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>JSON 文字列だけを取得します。別の型は文字列へ変換しません。</summary>
    internal static string ReadString(JToken token) => token?.Type == JTokenType.String ? (string)token : null;

    /// <summary>MD5 が32桁の16進文字だけで構成されることを確認します。</summary>
    internal static bool IsChartMd5(string value) => value?.Length == 32 && value.All(Uri.IsHexDigit);

    /// <summary>絶対 HTTP(S) URI かどうかを確認します。</summary>
    internal static bool IsHttpUri(Uri uri) => uri is { IsAbsoluteUri: true, Scheme: "http" or "https" };

    /// <summary>JSON 文字列の URL を HTTP(S) で解決します。基準 URI があれば相対参照も扱います。</summary>
    internal static bool TryResolveHttpUri(Uri baseUri, JToken token, out Uri uri)
        => TryResolveHttpUri(baseUri, ReadString(token), out uri);

    /// <summary>明示リンクを HTTP(S) で解決します。基準 URI があれば相対参照も扱います。</summary>
    internal static bool TryResolveHttpUri(Uri baseUri, string text, out Uri uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        bool created = baseUri == null
            ? Uri.TryCreate(text.Trim(), UriKind.Absolute, out uri)
            : Uri.TryCreate(baseUri, text.Trim(), out uri);
        return created && IsHttpUri(uri);
    }
}
