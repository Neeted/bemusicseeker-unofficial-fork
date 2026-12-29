using System;
using System.Collections.Generic;
using System.IO;
using BeMusicSeeker.Models.LR2;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BeMusicSeeker.Models;

/// <summary>
/// プレイリスト URL 補完で使う入力解析と URI の解決・同一性比較をまとめます。
/// <see cref="BMSPlaylist"/> 本体から分離し、単体テストしやすい純粋ロジックとして保持します。
/// </summary>
internal static class PlaylistUrlCompletionSupport
{
    /// <summary>
    /// MD5 と URL の対応表を取得する既定の TSV URI です。
    /// 設定未指定時でも補完機能が最低限動くよう、既定配布先をここに集約します。
    /// </summary>
    internal const string DefaultMd5UrlMappingTsvUri = "https://raw.githubusercontent.com/Neeted/bemusicseeker-unofficial-fork/main/bms-md5-url-map.tsv";

    /// <summary>
    /// Stella Uploader の URL1/URL2 付き送信一覧 JSON 取得先です。
    /// </summary>
    internal const string StellaScoreUploadFullJsonUri = "https://stellabms.xyz/score_upload_full.json";

    /// <summary>
    /// 補完元キャッシュと補完候補の同一性を同じ条件で判定します。
    /// 従来の絶対 URI 全体の比較に加え、HTTP(S) の path/query は通常文字の大小文字を区別します。
    /// 実際の %hh の16進数字だけは大小文字を同一とし、非HTTPの従来条件は維持します。
    /// </summary>
    /// <param name="left">比較する絶対 URI。値なしは null。</param>
    /// <param name="right">比較する絶対 URI。値なしは null。</param>
    /// <returns>同じ補完値として保持できる場合は true。</returns>
    internal static bool UriEquals(Uri left, Uri right)
    {
        if (ReferenceEquals(left, right)) { return true; }
        if (left == null || right == null) { return false; }
        if (Uri.Compare(left, right, UriComponents.AbsoluteUri, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) != 0)
        {
            return false;
        }
        if (left.Scheme != Uri.UriSchemeHttp && left.Scheme != Uri.UriSchemeHttps) { return true; }
        return PathAndQueryEquals(
            left.GetComponents(UriComponents.PathAndQuery, UriFormat.SafeUnescaped),
            right.GetComponents(UriComponents.PathAndQuery, UriFormat.SafeUnescaped));
    }

    /// <summary>
    /// HTTP(S) の保存先に使う取得元の同一性を、補完元と同じ URI 比較条件で表します。
    /// </summary>
    /// <param name="source">設定から解決された論理取得元。</param>
    /// <returns>正規化済みキー。HTTP(S) の絶対 URI 以外は null。</returns>
    internal static string GetHttpSourceKey(Uri source)
    {
        if (source == null || !source.IsAbsoluteUri || (source.Scheme != Uri.UriSchemeHttp && source.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }
        string absolute = source.GetComponents(UriComponents.AbsoluteUri, UriFormat.SafeUnescaped);
        string normalizedAbsolute = absolute.ToUpperInvariant();
        // OrdinalIgnoreCase は非ASCIIの文字をASCIIと同一視しません（例: ſ と S）。
        if (!string.Equals(absolute, normalizedAbsolute, StringComparison.OrdinalIgnoreCase))
        {
            normalizedAbsolute = string.Create(absolute.Length, (absolute, normalizedAbsolute), static (destination, value) =>
            {
                value.normalizedAbsolute.AsSpan().CopyTo(destination);
                for (int index = 0; index < destination.Length; index++)
                {
                    if (value.absolute[index] > 0x7F && destination[index] <= 0x7F)
                    {
                        destination[index] = value.absolute[index];
                    }
                }
            });
        }
        string pathAndQuery = source.GetComponents(UriComponents.PathAndQuery, UriFormat.SafeUnescaped);
        string normalizedPathAndQuery = string.Create(pathAndQuery.Length, pathAndQuery, static (destination, value) =>
        {
            value.AsSpan().CopyTo(destination);
            for (int index = 0; index < value.Length; index++)
            {
                if (IsPercentEscape(value, index))
                {
                    destination[index + 1] = char.ToUpperInvariant(value[index + 1]);
                    destination[index + 2] = char.ToUpperInvariant(value[index + 2]);
                    index += 2;
                }
            }
        });
        return normalizedAbsolute + "\n" + normalizedPathAndQuery;
    }

    private static bool IsPercentEscape(string value, int index)
    {
        return value[index] == '%' && index + 2 < value.Length
            && Uri.IsHexDigit(value[index + 1]) && Uri.IsHexDigit(value[index + 2]);
    }

    private static bool PathAndQueryEquals(string left, string right)
    {
        if (left.Length != right.Length) { return false; }
        for (int index = 0; index < left.Length; index++)
        {
            // SafeUnescaped が保持する実際の %hh だけを比較し、%25 の後続文字は通常文字として扱います。
            if (IsPercentEscape(left, index) && IsPercentEscape(right, index))
            {
                if (string.Compare(left, index, right, index, 3, StringComparison.OrdinalIgnoreCase) != 0) { return false; }
                index += 2;
            }
            else if (left[index] != right[index]) { return false; }
        }
        return true;
    }

    /// <summary>
    /// 補完元 URI またはローカルファイルパスを解決します。
    /// http/https/file と、Windows の絶対パス表記を受け入れます。
    /// </summary>
    /// <param name="rawValue">設定に保存された生文字列。</param>
    /// <param name="uri">解決できた絶対 URI。</param>
    /// <returns>利用可能な URI として解決できた場合は true。</returns>
    internal static bool TryResolveSourceUri(string rawValue, out Uri uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return false;
        }
        string normalizedValue = rawValue.Trim();
        if (!Uri.TryCreate(normalizedValue, UriKind.Absolute, out Uri resolvedUri))
        {
            if (!Path.IsPathRooted(normalizedValue))
            {
                return false;
            }
            try
            {
                resolvedUri = new Uri(Path.GetFullPath(normalizedValue));
            }
            catch (Exception failure) when (failure is ArgumentException or NotSupportedException or IOException or UriFormatException)
            {
                return false;
            }
        }
        if (!resolvedUri.IsAbsoluteUri)
        {
            return false;
        }
        if (!string.Equals(resolvedUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) && !string.Equals(resolvedUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) && !string.Equals(resolvedUri.Scheme, Uri.UriSchemeFile, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        uri = resolvedUri;
        return true;
    }

    /// <summary>
    /// MD5-URL 対応 TSV を 1 回分のスナップショットへ変換します。
    /// 同一 MD5 は先勝ちにし、不正 MD5 や絶対 URI にならない列は無視します。
    /// </summary>
    /// <param name="content">TSV の全文字列。</param>
    /// <param name="requireTsvStructure">HTTP本文では候補がない場合もタブ区切りの見出しを要求します。ローカル原本の受理条件は変えません。</param>
    /// <returns>適用用のスナップショット。</returns>
    /// <exception cref="FormatException">HTTP本文を TSV と判別できない場合。</exception>
    internal static PlaylistUrlCompletionSourceSnapshot ParseMd5UrlMappingTsv(string content, bool requireTsvStructure = false)
    {
        var candidates = new Dictionary<string, PlaylistUrlCompletionCandidate>(StringComparer.OrdinalIgnoreCase);
        int duplicateCount = 0;
        int ignoredRowCount = 0;
        using var reader = new StringReader(content ?? string.Empty);
        string header = reader.ReadLine();
        string line;
        while ((line = reader.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                ignoredRowCount++;
                continue;
            }
            string[] columns = line.Split('\t');
            if (columns.Length == 0)
            {
                ignoredRowCount++;
                continue;
            }
            string normalizedMd5 = NormalizeMd5(columns[0]);
            if (normalizedMd5 == null)
            {
                ignoredRowCount++;
                continue;
            }
            Uri urlDiff = TryParseAbsoluteUri(columns.Length > 1 ? columns[1] : null);
            Uri url = TryParseAbsoluteUri(columns.Length > 2 ? columns[2] : null);
            if (url == null && urlDiff == null)
            {
                ignoredRowCount++;
                continue;
            }
            if (candidates.ContainsKey(normalizedMd5))
            {
                duplicateCount++;
                continue;
            }
            candidates.Add(normalizedMd5, new PlaylistUrlCompletionCandidate(url, urlDiff));
        }
        if (requireTsvStructure && candidates.Count == 0 && header?.Contains('\t') != true)
        {
            throw new FormatException("HTTP response does not contain a TSV header or any usable rows.");
        }
        return new PlaylistUrlCompletionSourceSnapshot(candidates, duplicateCount, ignoredRowCount);
    }

    /// <summary>
    /// Stella Uploader の score_upload_full.json を URL1/URL2 補完用スナップショットへ変換します。
    /// 同一 MD5 は先勝ちにし、不正 MD5 や絶対 URI にならない列は無視します。
    /// </summary>
    /// <param name="content">JSON の全文字列。</param>
    /// <returns>URL1/URL2 補完用のスナップショット。</returns>
    internal static PlaylistUrlCompletionSourceSnapshot ParseStellaUploadFullJson(string content)
    {
        var candidates = new Dictionary<string, PlaylistUrlCompletionCandidate>(StringComparer.OrdinalIgnoreCase);
        int duplicateCount = 0;
        int ignoredRowCount = 0;
        JArray rows = ParseJsonArray(content ?? "[]");
        foreach (JToken row in rows)
        {
            string normalizedMd5 = NormalizeMd5(GetJsonString(row, "md5"));
            if (normalizedMd5 == null)
            {
                ignoredRowCount++;
                continue;
            }
            Uri url = TryParseAbsoluteUri(GetJsonString(row, "url"));
            Uri urlDiff = TryParseAbsoluteUri(GetJsonString(row, "url_diff"));
            if (url == null && urlDiff == null)
            {
                ignoredRowCount++;
                continue;
            }
            if (candidates.ContainsKey(normalizedMd5))
            {
                duplicateCount++;
                continue;
            }
            candidates.Add(normalizedMd5, new PlaylistUrlCompletionCandidate(url, urlDiff));
        }
        return new PlaylistUrlCompletionSourceSnapshot(candidates, duplicateCount, ignoredRowCount);
    }

    /// <summary>
    /// 補完対象として扱える MD5 を小文字へ正規化します。
    /// </summary>
    /// <param name="value">判定対象の文字列。</param>
    /// <returns>正規化済み MD5。無効なら null。</returns>
    internal static string NormalizeMd5(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        string trimmedValue = value.Trim();
        if (!LR2SongDB.md5HashRegex.IsMatch(trimmedValue))
        {
            return null;
        }
        return trimmedValue.ToLowerInvariant();
    }

    private static string GetJsonString(JToken row, string memberName)
    {
        if (row is not JObject jsonObject || string.IsNullOrWhiteSpace(memberName))
        {
            return null;
        }
        if (!jsonObject.TryGetValue(memberName, out JToken value) || value.Type == JTokenType.Null)
        {
            return null;
        }
        return value.ToString();
    }

    private static JArray ParseJsonArray(string json)
    {
        using var reader = new JsonTextReader(new StringReader(json))
        {
            DateParseHandling = DateParseHandling.None
        };
        var token = JToken.ReadFrom(reader);
        if (reader.Read())
        {
            throw new JsonReaderException("JSON document contains trailing content.");
        }
        return token as JArray ?? throw new FormatException("JSON document must be an array.");
    }

    private static Uri TryParseAbsoluteUri(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        return Uri.TryCreate(value.Trim(), UriKind.Absolute, out Uri resolvedUri) ? resolvedUri : null;
    }
}

/// <summary>
/// 1 つの MD5 に対して補完できた URL 候補群を保持します。
/// TSV と Stella の両方で同じ形式を使い、最終適用時だけ優先順位を決めます。
/// </summary>
internal sealed class PlaylistUrlCompletionCandidate
{
    /// <summary>
    /// 補完候補の URL1 です。
    /// </summary>
    internal Uri Url { get; }

    /// <summary>
    /// 補完候補の URL2 です。
    /// </summary>
    internal Uri UrlDiff { get; }

    /// <summary>
    /// 候補を初期化します。
    /// </summary>
    /// <param name="url">URL1 候補。</param>
    /// <param name="urlDiff">URL2 候補。</param>
    internal PlaylistUrlCompletionCandidate(Uri url, Uri urlDiff)
    {
        Url = url;
        UrlDiff = urlDiff;
    }
}

/// <summary>
/// 1 系統分の補完元を解析した結果を保持します。
/// 適用件数だけでなく duplicate / ignore の統計もログとテストで利用します。
/// </summary>
internal sealed class PlaylistUrlCompletionSourceSnapshot
{
    /// <summary>
    /// 空のスナップショットです。
    /// </summary>
    internal static PlaylistUrlCompletionSourceSnapshot Empty { get; } = new PlaylistUrlCompletionSourceSnapshot(new Dictionary<string, PlaylistUrlCompletionCandidate>(StringComparer.OrdinalIgnoreCase), 0, 0);

    /// <summary>
    /// MD5 ごとの補完候補一覧です。
    /// </summary>
    internal IReadOnlyDictionary<string, PlaylistUrlCompletionCandidate> Candidates { get; }

    /// <summary>
    /// 先勝ちルールで読み飛ばした重複件数です。
    /// </summary>
    internal int DuplicateCount { get; }

    /// <summary>
    /// 不正形式や空欄などで無視した件数です。
    /// </summary>
    internal int IgnoredRowCount { get; }

    /// <summary>
    /// 有効候補として採用できた件数です。
    /// </summary>
    internal int CandidateCount => Candidates.Count;

    /// <summary>
    /// スナップショットを初期化します。
    /// </summary>
    /// <param name="candidates">採用済み候補一覧。</param>
    /// <param name="duplicateCount">重複スキップ件数。</param>
    /// <param name="ignoredRowCount">無視件数。</param>
    internal PlaylistUrlCompletionSourceSnapshot(IReadOnlyDictionary<string, PlaylistUrlCompletionCandidate> candidates, int duplicateCount, int ignoredRowCount)
    {
        Candidates = candidates ?? throw new ArgumentNullException(nameof(candidates));
        DuplicateCount = duplicateCount;
        IgnoredRowCount = ignoredRowCount;
    }
}
