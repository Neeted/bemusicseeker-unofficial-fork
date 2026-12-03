using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
    Diff,

    /// <summary>追加素材として案内された配布物です。通常候補の後でパッケージと同じ条件で照合します。</summary>
    Additional
}

internal sealed partial class PlaylistExternalPackageLookupService
{
    private const string GingerRush = "GingerRush";
    private const string Konmai = "Konmai";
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
    /// <param name="canRequest">最初と転送先を含む各送信URIを許可するか判定する関数。</param>
    /// <param name="reportLookupFailure">
    /// BMS SEARCH の譜面応答から得た候補を保持して、続く作品照会の要求 URI と元の例外を通知する関数。
    /// 通知対象は 404 以外の HTTP エラー、本文の読み取り・上限による失敗、利用者未取消の期限切れです。
    /// 通知先を省略した場合や譜面応答から得た候補がない場合は、これらの例外を呼出し元へ伝えます。
    /// </param>
    /// <param name="reportUnsupportedScheme">対象譜面の配布欄にHTTP(S)以外の絶対URIがあるときに通知します。</param>
    /// <returns>取得済みの候補。取得元が未定義、未掲載、または応答から配布URLを読み取れなければ空。</returns>
    /// <exception cref="HttpRequestException">404 以外の HTTP エラー。譜面応答の候補を保持して通知対象となった作品照会の失敗は除きます。</exception>
    internal async Task<IReadOnlyList<PlaylistExternalPackageLookupResult>> LookupCandidatesAsync(
        string providerId, string chartMd5, Uri bodyUrl, Uri diffUrl, CancellationToken cancellationToken, Func<Uri, bool> canRequest = null,
        Action<Uri, Exception> reportLookupFailure = null, Action reportUnsupportedScheme = null)
    {
        chartMd5 ??= string.Empty;
        if (providerId == Urls)
        {
            var results = new List<PlaylistExternalPackageLookupResult>();
            AddRowCandidate(results, chartMd5, bodyUrl, PlaylistPackageCandidateRole.Body, reportUnsupportedScheme);
            AddRowCandidate(results, chartMd5, diffUrl, PlaylistPackageCandidateRole.Diff, reportUnsupportedScheme);
            return results.AsReadOnly();
        }
        if (GetLookupHost(providerId) == null || chartMd5.Length != 32)
        {
            return [];
        }

        string json;
        switch (providerId)
        {
            case GingerRush:
                json = await RequestAsync(BuildLookupUri(GingerRush, "/api/v1/files/package/" + chartMd5), canRequest, cancellationToken).ConfigureAwait(false);
                return ParseGinger(GingerRush, chartMd5, json, reportUnsupportedScheme) is { } ginger ? [ginger] : [];
            case Konmai:
                json = await RequestAsync(BuildLookupUri(Konmai, "/api/hash?md5=" + chartMd5), canRequest, cancellationToken).ConfigureAwait(false);
                return ParseKonmai(chartMd5, json, reportUnsupportedScheme) is { } konmai ? [konmai] : [];
            case BmsSearch:
                return await LookupBmsSearchAsync(chartMd5, canRequest, cancellationToken, reportLookupFailure, reportUnsupportedScheme).ConfigureAwait(false);
            case Lr2Ir:
                json = await RequestAsync(BuildLookupUri(Lr2Ir, "/api/charts/" + chartMd5), canRequest, cancellationToken).ConfigureAwait(false);
                return ParseLr2Ir(chartMd5, json, reportUnsupportedScheme);
            default:
                return [];
        }
    }

    /// <summary>Gingerの配布URLと同梱譜面を解析し、有効な配布欄の未対応スキームを通知します。</summary>
    internal static PlaylistExternalPackageLookupResult ParseGinger(string providerId, string chartMd5, string json, Action reportUnsupportedScheme = null)
    {
        if (PlaylistCollectionJson.Parse(json) is not JObject root || IsGingerDistributionStopped(root["banned"]))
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

        if (!TryReadDistributionUri(PlaylistCollectionJson.ReadString(root["downloadURL"]), reportUnsupportedScheme, out Uri downloadUri))
        {
            return null;
        }

        string[] includedMd5s = root["songs"] is JArray songs
            ? songs.OfType<JObject>().Select(song => PlaylistCollectionJson.ReadString(song["md5"]))
                .Where(PlaylistCollectionJson.IsChartMd5).Select(md5 => md5.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToArray()
            : [];
        return new PlaylistExternalPackageLookupResult(providerId, chartMd5, downloadUri,
            PlaylistCollectionJson.ReadString(root["fileName"]), fileSize, includedMd5s: includedMd5s);
    }

    /// <summary>Konmaiの成功応答から本体の配布URLを解析し、有効な配布欄の未対応スキームを通知します。</summary>
    internal static PlaylistExternalPackageLookupResult ParseKonmai(string chartMd5, string json, Action reportUnsupportedScheme = null)
    {
        if (PlaylistCollectionJson.Parse(json) is not JObject root
            || !string.Equals(PlaylistCollectionJson.ReadString(root["result"]), "success", StringComparison.OrdinalIgnoreCase)
            || root["data"] is not JObject data
            || !TryReadDistributionUri(PlaylistCollectionJson.ReadString(data["song_url"]), reportUnsupportedScheme, out Uri downloadUri))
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
        string chartMd5, Func<Uri, bool> canRequest, CancellationToken cancellationToken, Action<Uri, Exception> reportLookupFailure,
        Action reportUnsupportedScheme)
    {
        Uri patternUri = BuildLookupUri(BmsSearch, "/v1/patterns/" + chartMd5);
        string json = await RequestAsync(patternUri, canRequest, cancellationToken).ConfigureAwait(false);
        if (PlaylistCollectionJson.Parse(json) is not JObject pattern
            || pattern["file"] is JObject file && !MatchesWhenPresent(file["hashMd5"], chartMd5))
        {
            return [];
        }

        var patternCandidates = new List<PlaylistExternalPackageLookupResult>();
        AddBmsSearchDownloads(patternCandidates, chartMd5, pattern["downloads"], PlaylistPackageCandidateRole.Diff, reportUnsupportedScheme);
        if (pattern["bms"] is JObject bms && ReadWorkId(bms["id"]) is { Length: > 0 } id && id is not ("." or ".."))
        {
            Uri workUri = BuildLookupUri(BmsSearch, "/v1/bmses/" + Uri.EscapeDataString(id));
            Action<Uri, Exception> reportWorkFailure = patternCandidates.Count > 0 ? reportLookupFailure : null;
            string workJson = await RequestAsync(workUri, canRequest, cancellationToken, reportWorkFailure).ConfigureAwait(false);
            if (PlaylistCollectionJson.Parse(workJson) is JObject work
                && (work["id"] == null || string.Equals(ReadWorkId(work["id"]), id, StringComparison.Ordinal)))
            {
                var results = new List<PlaylistExternalPackageLookupResult>();
                AddBmsSearchDownloads(results, chartMd5, work["downloads"], PlaylistPackageCandidateRole.Body, reportUnsupportedScheme);
                results.AddRange(patternCandidates);
                return results.AsReadOnly();
            }
        }
        return patternCandidates.AsReadOnly();
    }

    private static string ReadWorkId(JToken token) => token?.Type switch
    {
        JTokenType.Integer => token.ToString(),
        JTokenType.String => (string)token,
        _ => null
    };

    private static void AddBmsSearchDownloads(List<PlaylistExternalPackageLookupResult> results, string chartMd5, JToken downloads,
        PlaylistPackageCandidateRole inheritedRole, Action reportUnsupportedScheme)
    {
        foreach ((string url, PlaylistPackageCandidateRole role) in PlaylistUrlAcquisitionWorkflow.ReadBmsSearchDownloads(downloads, inheritedRole))
        {
            if (TryReadDistributionUri(url, reportUnsupportedScheme, out Uri uri))
            {
                results.Add(new PlaylistExternalPackageLookupResult(BmsSearch, chartMd5, uri, role: role));
            }
        }
    }

    private static IReadOnlyList<PlaylistExternalPackageLookupResult> ParseLr2Ir(string chartMd5, string json, Action reportUnsupportedScheme)
    {
        if (PlaylistCollectionJson.Parse(json) is not JObject root || root["chart"] is not JObject chart
            || !MatchesWhenPresent(chart["md5"], chartMd5))
        {
            return [];
        }

        var results = new List<PlaylistExternalPackageLookupResult>();
        if (TryReadDistributionUri(PlaylistCollectionJson.ReadString(chart["body_url"]), reportUnsupportedScheme, out Uri bodyUrl))
        {
            results.Add(new PlaylistExternalPackageLookupResult(Lr2Ir, chartMd5, bodyUrl, role: PlaylistPackageCandidateRole.Body));
        }
        if (TryReadDistributionUri(PlaylistCollectionJson.ReadString(chart["diff_url"]), reportUnsupportedScheme, out Uri diffUrl))
        {
            results.Add(new PlaylistExternalPackageLookupResult(Lr2Ir, chartMd5, diffUrl, role: PlaylistPackageCandidateRole.Diff));
        }
        return results.AsReadOnly();
    }

    private static bool MatchesWhenPresent(JToken digest, string chartMd5)
        => digest == null || string.Equals(PlaylistCollectionJson.ReadString(digest), chartMd5, StringComparison.OrdinalIgnoreCase);

    private static void AddRowCandidate(List<PlaylistExternalPackageLookupResult> results, string chartMd5, Uri uri,
        PlaylistPackageCandidateRole role, Action reportUnsupportedScheme)
    {
        if (PlaylistCollectionJson.IsHttpUri(uri))
        {
            results.Add(new PlaylistExternalPackageLookupResult(Urls, chartMd5, uri, role: role));
        }
        else if (uri is { IsAbsoluteUri: true }) { reportUnsupportedScheme?.Invoke(); }
    }

    private static bool TryReadDistributionUri(string url, Action reportUnsupportedScheme, out Uri uri)
    {
        if (PlaylistCollectionJson.TryResolveHttpUri(null, url, out uri)) { return true; }
        if (uri is { IsAbsoluteUri: true }) { reportUnsupportedScheme?.Invoke(); }
        return false;
    }

    private static Uri BuildLookupUri(string providerId, string path) => new("https://" + GetLookupHost(providerId) + path);

    private async Task<string> RequestAsync(Uri uri, Func<Uri, bool> canRequest, CancellationToken cancellationToken,
        Action<Uri, Exception> reportLookupFailure = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Exception admissionFailure = null;
        bool MaySend(Uri destination)
        {
            try { return canRequest?.Invoke(destination) != false; }
            catch (Exception failure)
            {
                // 判定側の故障は送信元が返した失敗と別に扱い、元の原因を保持します。
                admissionFailure = failure;
                throw;
            }
        }

        try
        {
            return await lookupHttpClient.GetStringAsync(uri, cancellationToken, MaySend).ConfigureAwait(false);
        }
        catch (HttpRequestException error) when (!ReferenceEquals(error, admissionFailure) && error.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (Exception error) when (!ReferenceEquals(error, admissionFailure) && reportLookupFailure != null
            && !cancellationToken.IsCancellationRequested
            && error is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
        {
            reportLookupFailure(uri, error);
            return null;
        }
    }
}

/// <summary>外部提供元と配布ページで使う、取得済み JSON の値と参照を読み取ります。</summary>
internal static class PlaylistCollectionJson
{
    /// <summary>取得済みのJSON本文を解析し、空または構文不正なら <see langword="null"/> を返します。</summary>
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

    /// <summary>JSONの文字列値を解決し、HTTP(S)の場合に成功を返します。他のスキームでも、解決したURIは返します。</summary>
    internal static bool TryResolveHttpUri(Uri baseUri, JToken token, out Uri uri)
        => TryResolveHttpUri(baseUri, ReadString(token), out uri);

    /// <summary>明示リンクを解決し、HTTP(S)の場合に成功を返します。基準URIがあれば相対参照も扱います。</summary>
    /// <remarks>HTTP(S)以外の解決結果も、呼出し側で未対応方式を識別できるように <paramref name="uri"/> に残します。</remarks>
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
