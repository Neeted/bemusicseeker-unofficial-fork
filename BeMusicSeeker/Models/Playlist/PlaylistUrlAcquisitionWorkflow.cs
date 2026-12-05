using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AngleSharp.Html.Parser;
using BeMusicSeeker.Models.Utils;
using Ribbit.Net;

namespace BeMusicSeeker.Models;

internal enum PlaylistUrlDownloadResultKind
{
    Downloaded,
    BrowserFallback,
    BlockedBySizeLimit,
    Duplicate,
    Failed
}

internal interface IPlaylistUrlDownloadGateway
{
    /// <summary>応答ヘッダーを <paramref name="headerTimeout"/> まで待ち、本文は期限で切らずに開きます。</summary>
    Task<AppHttpResponse> OpenReadAsync(Uri uri, TimeSpan headerTimeout, CancellationToken cancellationToken);

    /// <summary>収集の各HTTP送信前に転送先を含めて許可を調べます。HTTPの転送を扱わない実装は入口だけを調べます。</summary>
    /// <param name="uri">元の取得先。</param>
    /// <param name="headerTimeout">各送信から応答ヘッダーまでの時間の合計に適用する期限。送信枠の待ち時間は含めません。</param>
    /// <param name="canRequest">各送信前に調べる操作側の許可条件。</param>
    /// <param name="cancellationToken">取得を中断するトークン。</param>
    /// <param name="collectionRequest">実送信を操作の枠および停止判定に参加させる文脈。</param>
    Task<AppHttpResponse> OpenCollectionReadAsync(Uri uri, TimeSpan headerTimeout, Func<Uri, bool> canRequest,
        CancellationToken cancellationToken, CollectionHttpRequestContext collectionRequest = null)
        => canRequest(uri) ? OpenReadAsync(uri, headerTimeout, cancellationToken) : Task.FromResult<AppHttpResponse>(null);
    string GetTemporaryDirectory();
    FileStream OpenWrite(string path, FileMode mode, FileAccess access, FileShare share);
    bool FileExists(string path);
    void DeleteFile(string path);
}

internal sealed class AppPlaylistUrlDownloadGateway(AppHttpClient httpClient, AppHttpClient collectionHttpClient = null) : IPlaylistUrlDownloadGateway
{
    /// <summary>アプリ共通のHTTPクライアントで取得するgatewayを構成します。</summary>
    internal AppPlaylistUrlDownloadGateway()
        : this(AppHttpClient.Shared)
    {
    }

    public Task<AppHttpResponse> OpenReadAsync(Uri uri, TimeSpan headerTimeout, CancellationToken cancellationToken)
    {
        return httpClient.OpenReadAsync(uri, headerTimeout, cancellationToken);
    }

    /// <inheritdoc />
    /// <remarks>通常URL取得とは別のHTTP接続を使い、各実送信の許可を調べます。</remarks>
    public Task<AppHttpResponse> OpenCollectionReadAsync(Uri uri, TimeSpan headerTimeout, Func<Uri, bool> canRequest,
        CancellationToken cancellationToken, CollectionHttpRequestContext collectionRequest = null)
        => (collectionHttpClient ?? AppHttpClient.SharedCollection).OpenCollectionReadAsync(uri, headerTimeout, canRequest, cancellationToken, collectionRequest);

    public string GetTemporaryDirectory()
    {
        return TempDirectoryPublisher.Get();
    }

    public FileStream OpenWrite(string path, FileMode mode, FileAccess access, FileShare share)
    {
        return LongPathFileSystem.Open(path, mode, access, share);
    }

    public bool FileExists(string path)
    {
        return LongPathFileSystem.FileExists(path);
    }

    public void DeleteFile(string path)
    {
        LongPathFileSystem.DeleteFile(path);
    }
}

internal sealed partial class PlaylistUrlAcquisitionWorkflow
{
    private static readonly string[] DownloadAndInstallArchiveExtensions = [".zip", ".7z", ".rar", ".lzh"];

    private readonly IPlaylistUrlDownloadGateway _downloadGateway;

    private readonly Action<string> log;

    private readonly TimeProvider timeProvider;

    private readonly HtmlParserOptions htmlParserOptions;

    /// <summary>URL取得を構成します。通信・解析の期限に使う時計と、配布ページのHTML解析設定を指定できます。</summary>
    internal PlaylistUrlAcquisitionWorkflow(
        IPlaylistUrlDownloadGateway downloadGateway,
        Action<string> log,
        TimeProvider timeProvider = null,
        HtmlParserOptions htmlParserOptions = default)
    {
        _downloadGateway = downloadGateway ?? throw new ArgumentNullException(nameof(downloadGateway));
        this.log = log ?? throw new ArgumentNullException(nameof(log));
        this.timeProvider = timeProvider ?? TimeProvider.System;
        this.htmlParserOptions = htmlParserOptions;
    }

    /// <summary>未引渡しの取得物を回収し、全削除の実終端を待ちます。導入へ移転済みの入力には使いません。</summary>
    internal Task ReclaimStagedFilesAsync(IReadOnlyList<string> paths)
    {
        return Task.Run(() =>
        {
            List<Exception> failures = [];
            foreach (string path in paths ?? [])
            {
                try { ReclaimStagedFile(path); }
                catch (Exception exception) { failures.Add(exception); }
            }
            if (failures.Count > 0) { throw new AggregateException(failures); }
        });
    }

    /// <summary>要求が所有する一取得物を回収し、失敗は診断と呼出元の両方へ残します。</summary>
    internal void ReclaimStagedFile(string path)
    {
        try { _downloadGateway.DeleteFile(path); }
        catch (Exception exception)
        {
            LogDownload("playlist_url_download reclaim_failed path=" + path + Environment.NewLine + exception);
            throw;
        }
    }

    /// <summary>共有先の別名と配信モードを吸収し、パス・クエリ・共有ファイルIDの有意な差を保つ実体キーを返します。</summary>
    internal static string CreatePlaylistUrlDownloadKey(Uri uri)
    {
        return CreateDownloadKeyCore(uri);
    }
    private static bool ShouldResolveSharedDownloadPageBeforeFileName(Uri requestedUri, AppHttpResponse response)
    {
        Uri responseUri = response?.ResponseUri;
        if (!IsSharedDownloadPageResolutionCandidate(requestedUri) && !IsSharedDownloadPageResolutionCandidate(responseUri))
        {
            return false;
        }
        return IsHtmlContentType(response)
            || (IsDownloadSourcePageUri(requestedUri) || IsDownloadSourcePageUri(responseUri)
                || IsMediaFireLandingPageUri(requestedUri) || IsMediaFireLandingPageUri(responseUri))
                && !IsExplicitFileResponse(requestedUri, response);
    }

    private static bool IsExplicitFileResponse(Uri requestedUri, AppHttpResponse response)
    {
        HttpContentHeaders headers = response?.ContentHeaders;
        string mediaType = headers?.ContentType?.MediaType?.ToLowerInvariant();
        if (mediaType is not ("application/octet-stream" or "binary/octet-stream" or "application/zip"
            or "application/x-zip" or "application/x-zip-compressed" or "application/x-7z-compressed" or "application/vnd.rar"
            or "application/x-rar" or "application/x-rar-compressed" or "application/x-lzh" or "application/x-lzh-compressed")
            || !string.Equals(headers.ContentDisposition?.DispositionType, "attachment", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return IsDownloadAndInstallCandidateFileName(ResolveDownloadName(requestedUri, response).Disposition);
    }

    private static bool IsHtmlContentType(AppHttpResponse response)
    {
        string mediaType = response?.ContentHeaders?.ContentType?.MediaType;
        return mediaType != null
            && (mediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase)
                || mediaType.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase));
    }

    internal void LogDownload(string message)
    {
        try { log(message); }
        catch (Exception) { }
    }

    internal static string SanitizeDownloadLogValue(string value)
    {
        return (value ?? string.Empty)
            .Replace("\r", " ")
            .Replace("\n", " ")
            .Trim();
    }

    private static string CreateDownloadKeyCore(Uri uri)
    {
        if (uri == null || !uri.IsAbsoluteUri)
        {
            return string.Empty;
        }
        if (IsHttpOrHttps(uri) && IsDropboxDownloadLink(uri))
        {
            string query = string.Join("&", KeepShareQueryParts(uri, "dl", "raw"));
            // 既定ポートのHTTPはHTTPSの同じ配布物へ転送されるため、比較時のschemeを揃えます。
            return new UriBuilder(uri)
            {
                Scheme = uri.IsDefaultPort ? Uri.UriSchemeHttps : uri.Scheme,
                Host = "www.dropbox.com",
                Port = uri.IsDefaultPort ? -1 : uri.Port,
                Query = query.Length == 0 ? string.Empty : "?" + query,
                Fragment = string.Empty
            }.Uri.AbsoluteUri;
        }
        Uri normalizedUri = NormalizeDownloadUri(uri);
        string googleDriveFileId = ExtractGoogleDriveFileId(normalizedUri);
        if (!string.IsNullOrWhiteSpace(googleDriveFileId) && IsGoogleDriveHost(normalizedUri))
        {
            return "gdrive:" + googleDriveFileId;
        }
        string mediaFireFileId = ExtractMediaFireFileId(normalizedUri);
        if (!string.IsNullOrWhiteSpace(mediaFireFileId))
        {
            return "mediafire:" + mediaFireFileId;
        }
        var builder = new UriBuilder(normalizedUri)
        {
            Fragment = string.Empty
        };
        return builder.Uri.AbsoluteUri;
    }

    private static string ExtractMediaFireFileId(Uri uri)
    {
        if (uri == null || !uri.IsAbsoluteUri || !IsExactHostOrSubdomain(uri.Host, "mediafire.com"))
        {
            return null;
        }
        string[] segments = uri.AbsolutePath.Split(['/'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length >= 2 && segments[0].Equals("file", StringComparison.OrdinalIgnoreCase))
        {
            return Uri.UnescapeDataString(segments[1]);
        }
        if (segments.Length >= 2 && (uri.Host ?? string.Empty).StartsWith("download", StringComparison.OrdinalIgnoreCase))
        {
            return Uri.UnescapeDataString(segments[segments.Length - 2]);
        }
        return null;
    }

    private static bool IsDownloadAndInstallCandidateFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }
        if (ChartFileKindResolver.IsSupportedChartFilePath(fileName))
        {
            return true;
        }
        return DownloadAndInstallArchiveExtensions.Any(extension => fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsDropboxShareHost(Uri uri)
        => uri.Host is "dropbox.com" or "www.dropbox.com";

    private static bool HasDropboxSharePath(Uri uri)
        => uri.AbsolutePath.Split('/') is
            ["", "s" or "sh", { Length: > 0 }, ..] or
            ["", "scl", "fi" or "fo", { Length: > 0 }, ..];

    private static bool IsDropboxDownloadLink(Uri uri)
        => (IsDropboxShareHost(uri) || uri.Host is "dl.dropbox.com" or "dl.dropboxusercontent.com")
            && HasDropboxSharePath(uri);

    private static bool IsOneDriveFileShare(Uri uri)
        => uri.Host == "1drv.ms" && (uri.AbsolutePath.Split('/') switch
        {
            ["", "u", { Length: > 2 } shortId] => shortId.StartsWith("s!", StringComparison.Ordinal),
            ["", "u", "c", { Length: > 0 }, { Length: > 0 }] => true,
            _ => false
        });

    private static Uri SetShareDownloadMode(Uri uri, string mode, string otherMode = null)
        => new UriBuilder(uri)
        {
            Query = "?" + string.Join("&", KeepShareQueryParts(uri, mode, otherMode).Append(mode + "=1"))
        }.Uri;

    private static IEnumerable<string> KeepShareQueryParts(Uri uri, string mode, string otherMode = null)
    {
        if (uri.Query.Length <= 1) { yield break; }

        // 配布先やアクセスキーを変えないよう、制御名の識別にだけ復号を使います。
        foreach (string part in uri.Query[1..].Split('&'))
        {
            int separator = part.IndexOf('=');
            string name = Uri.UnescapeDataString(separator < 0 ? part : part[..separator]);
            if (name != mode && name != otherMode)
            {
                yield return part;
            }
        }
    }

    private static Uri NormalizeGoogleDriveDownloadUri(Uri uri)
    {
        string host = uri.Host ?? string.Empty;
        if (host.Equals("drive.google.com", StringComparison.OrdinalIgnoreCase))
        {
            string fileId = ExtractGoogleDriveFileId(uri);
            if (!string.IsNullOrWhiteSpace(fileId))
            {
                return BuildGoogleDriveDownloadUri(fileId, GetQueryParameter(uri, "resourcekey"));
            }
        }
        if (host.Equals("docs.google.com", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.Equals("/uc", StringComparison.OrdinalIgnoreCase))
        {
            string fileId = GetQueryParameter(uri, "id");
            if (!string.IsNullOrWhiteSpace(fileId))
            {
                return BuildGoogleDriveDownloadUri(fileId, GetQueryParameter(uri, "resourcekey"));
            }
        }
        if (host.Equals("drive.usercontent.google.com", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.Equals("/download", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(GetQueryParameter(uri, "id")))
        {
            return SetUriQueryParameter(uri, "export", "download");
        }
        return uri;
    }

    /// <summary>対応する共有URLを取得用へ変換し、対象ファイルの指定や取得に必要なキーを保持します。Driveフォルダは一覧の要求先へ変換します。</summary>
    internal static Uri NormalizeDownloadUri(Uri uri)
    {
        if (uri == null || !uri.IsAbsoluteUri)
        {
            return uri;
        }
        try
        {
            if (IsGoogleDriveFolderLink(uri))
            {
                return NormalizeGoogleDriveFolderUri(uri) ?? uri;
            }
            string pixelDrainId = ReadPixelDrainFileId(uri, "/u/");
            if (pixelDrainId != null)
            {
                return new Uri("https://pixeldrain.com/api/file/" + pixelDrainId);
            }
            if (IsHttpOrHttps(uri))
            {
                if (IsDropboxShareHost(uri) && HasDropboxSharePath(uri))
                {
                    return SetShareDownloadMode(uri, "dl", "raw");
                }
                if (IsOneDriveFileShare(uri))
                {
                    return SetShareDownloadMode(uri, "download");
                }
            }
            return NormalizeGoogleDriveDownloadUri(uri);
        }
        catch (UriFormatException)
        {
            return uri;
        }
    }

    private static Uri BuildGoogleDriveDownloadUri(string fileId, string resourceKey)
    {
        var builder = new UriBuilder("https://drive.usercontent.google.com/download");
        builder.Query = "id=" + Uri.EscapeDataString(fileId) + "&export=download";
        if (resourceKey != null)
        {
            builder.Query += "&resourcekey=" + Uri.EscapeDataString(resourceKey);
        }
        return builder.Uri;
    }

    private static string ExtractGoogleDriveFileId(Uri uri)
    {
        if (IsGoogleDriveFolderLink(uri))
        {
            return null;
        }
        string[] segments = uri.AbsolutePath.Split(['/'], StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i + 2 < segments.Length; i++)
        {
            if (segments[i].Equals("file", StringComparison.OrdinalIgnoreCase)
                && segments[i + 1].Equals("d", StringComparison.OrdinalIgnoreCase))
            {
                return Uri.UnescapeDataString(segments[i + 2]);
            }
        }
        string fileId = GetQueryParameter(uri, "id");
        return string.IsNullOrWhiteSpace(fileId) ? null : fileId;
    }

    internal static bool IsHttpOrHttpsUri(Uri uri)
    {
        return IsHttpOrHttps(uri);
    }

    private static bool IsHttpOrHttps(Uri uri)
    {
        return uri != null && (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) || uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsExactHostOrSubdomain(string host, string rootDomain)
    {
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(rootDomain))
        {
            return false;
        }
        return host.Equals(rootDomain, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + rootDomain, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSharedDownloadPageResolutionCandidate(Uri uri)
    {
        if (uri == null || !uri.IsAbsoluteUri || !IsHttpOrHttps(uri))
        {
            return false;
        }
        string host = uri.Host ?? string.Empty;
        return host.Equals("drive.google.com", StringComparison.OrdinalIgnoreCase)
            || host.Equals("drive.usercontent.google.com", StringComparison.OrdinalIgnoreCase)
            || IsManbowDownloadPageUri(uri)
            || IsVenueBmsSearchUri(uri)
            || IsBmsSearchInfoUri(uri)
            || host.Equals("www.mediafire.com", StringComparison.OrdinalIgnoreCase)
            || IsExactHostOrSubdomain(host, "mediafire.com");
    }

    /// <summary>配布候補の同じ選択結果から対応する取得先だけを返します。</summary>
    private static bool IsGoogleDriveHost(Uri uri)
    {
        if (uri == null)
        {
            return false;
        }
        string host = uri.Host ?? string.Empty;
        return host.Equals("drive.google.com", StringComparison.OrdinalIgnoreCase)
            || host.Equals("drive.usercontent.google.com", StringComparison.OrdinalIgnoreCase)
            || host.Equals("docs.google.com", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsManbowDownloadPageUri(Uri uri)
    {
        return uri != null
            && IsHttpOrHttps(uri)
            && uri.Host.Equals("manbow.nothing.sh", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.IndexOf("event.cgi", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool IsVenueBmsSearchUri(Uri uri)
    {
        return uri != null
            && IsHttpOrHttps(uri)
            && uri.Host.Equals("venue.bmssearch.net", StringComparison.OrdinalIgnoreCase)
            && IsVenueBmsSearchDetailPath(uri.AbsolutePath);
    }

    private static bool IsBmsSearchInfoUri(Uri uri)
    {
        return uri != null
            && IsHttpOrHttps(uri)
            && uri.Host.Equals("bmssearch.net", StringComparison.OrdinalIgnoreCase)
            && (uri.AbsolutePath.Equals("/bmses", StringComparison.OrdinalIgnoreCase)
                || uri.AbsolutePath.StartsWith("/bmses/", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsVenueBmsSearchDetailPath(string absolutePath)
    {
        string[] segments = (absolutePath ?? string.Empty).Split(['/'], StringSplitOptions.RemoveEmptyEntries);
        return segments.Length >= 2 && int.TryParse(segments[segments.Length - 1], NumberStyles.None, CultureInfo.InvariantCulture, out _);
    }

    private static bool TryCreateResolvableDownloadUri(Uri pageUri, string href, out Uri resolvedUri)
    {
        resolvedUri = null;
        if (pageUri == null || string.IsNullOrWhiteSpace(href))
        {
            return false;
        }
        string decodedHref = href.Trim();
        if (!Uri.TryCreate(pageUri, decodedHref, out Uri candidate) || !IsHttpOrHttps(candidate) || IsGoogleDriveFolderLink(candidate))
        {
            return false;
        }
        Uri normalizedCandidate = NormalizeDownloadUri(candidate);
        if (!IsResolvableDownloadUri(normalizedCandidate))
        {
            return false;
        }
        resolvedUri = normalizedCandidate;
        return true;
    }

    private static bool IsResolvableDownloadUri(Uri uri)
    {
        if (uri == null || !uri.IsAbsoluteUri || !IsHttpOrHttps(uri))
        {
            return false;
        }
        if (IsDownloadAndInstallCandidateFileName(Path.GetFileName(uri.AbsolutePath)))
        {
            return true;
        }
        string host = uri.Host ?? string.Empty;
        if (host.Equals("drive.usercontent.google.com", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.Equals("/download", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(GetQueryParameter(uri, "id")))
        {
            return true;
        }
        if (host.Equals("drive.google.com", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.Equals("/uc", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(GetQueryParameter(uri, "id")))
        {
            return true;
        }
        if (host.Equals("docs.google.com", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.Equals("/uc", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(GetQueryParameter(uri, "id")))
        {
            return true;
        }
        if (ReadPixelDrainFileId(uri, "/api/file/") != null || IsKnownDownloadLandingPageUri(uri)
            || IsDropboxDownloadLink(uri) || IsOneDriveFileShare(uri))
        {
            return true;
        }
        return false;
    }

    private static bool IsKnownDownloadLandingPageUri(Uri uri)
    {
        if (uri == null || !uri.IsAbsoluteUri || !IsHttpOrHttps(uri))
        {
            return false;
        }
        string host = uri.Host ?? string.Empty;
        return host.Equals("www.mediafire.com", StringComparison.OrdinalIgnoreCase)
            || IsExactHostOrSubdomain(host, "mediafire.com");
    }

    private static bool IsMediaFireLandingPageUri(Uri uri)
    {
        if (uri == null || !uri.IsAbsoluteUri || !IsHttpOrHttps(uri) || !IsExactHostOrSubdomain(uri.Host, "mediafire.com"))
        {
            return false;
        }
        string host = uri.Host ?? string.Empty;
        string[] segments = uri.AbsolutePath.Split(['/'], StringSplitOptions.RemoveEmptyEntries);
        return host.Equals("www.mediafire.com", StringComparison.OrdinalIgnoreCase)
            || host.Equals("mediafire.com", StringComparison.OrdinalIgnoreCase)
            || (segments.Length >= 1 && segments[0].Equals("file", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsDownloadSourcePageUri(Uri uri)
    {
        return IsManbowDownloadPageUri(uri)
            || IsVenueBmsSearchUri(uri)
            || IsBmsSearchInfoUri(uri);
    }

    private async Task<string> ReadTextWithLimitAsync(AppHttpResponse response, string charSet, int maxBytes, TimeSpan idleTimeout, CancellationToken cancellationToken = default)
    {
        if (maxBytes <= 0)
        {
            return null;
        }
        byte[] buffer = new byte[8192];
        using var memoryStream = new MemoryStream();
        int count;
        while ((count = await ReadBodyAsync(response, buffer, Math.Min(buffer.Length, maxBytes + 1 - (int)memoryStream.Length), idleTimeout, cancellationToken).ConfigureAwait(false)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (memoryStream.Length + count > maxBytes)
            {
                return null;
            }
            await memoryStream.WriteAsync(buffer, 0, count, cancellationToken).ConfigureAwait(false);
        }
        return PlaylistHtmlDocument.DecodeDownloadDocument(memoryStream.GetBuffer().AsSpan(0, (int)memoryStream.Length), charSet);
    }

    // 無受信の期限は一回の実読取りだけに適用する。ヘッダー待ちの期限や書込み・解析、次の読取りへ時計を持ち越さない。
    private async Task<int> ReadBodyAsync(AppHttpResponse response, byte[] buffer, int count, TimeSpan idleTimeout, CancellationToken cancellationToken)
    {
        using var deadline = new CancellationTokenSource(idleTimeout, timeProvider);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try { return await response.ResponseStream.ReadAsync(buffer, 0, count, cancellation.Token).ConfigureAwait(false); }
        catch (OperationCanceledException failure) when (failure.CancellationToken == cancellation.Token
            && IsCollectionTransportCancellation(failure, cancellationToken))
        {
            // 受信のみを正規化し、一時領域の書込みや回収で起きた故障を呼出元に残します。
            response.RecordCollectionReadFailure(failure, canceledByCaller: true);
            throw new OperationCanceledException(cancellationToken);
        }
        catch (Exception failure)
        {
            response.RecordCollectionReadFailure(failure,
                timedOut: deadline.IsCancellationRequested && failure is OperationCanceledException,
                canceledByCaller: failure is OperationCanceledException canceled && IsCollectionTransportCancellation(canceled, cancellationToken));
            throw;
        }
    }

    /// <summary>収集を止めたとき、HTTPの待機中に停止した通信を判定します。期限切れや資源解放の故障には使いません。</summary>
    internal static bool IsCollectionTransportCancellation(OperationCanceledException failure, CancellationToken token)
    {
        if (!token.IsCancellationRequested || !failure.CancellationToken.IsCancellationRequested) { return false; }

        // HTTPの期限や送信に使う連結tokenの境界で、取消例外を包み直すことがあります。
        Exception cause = failure.InnerException;
        while (cause is OperationCanceledException canceled) { cause = canceled.InnerException; }
        return cause is null or IOException or SocketException;
    }

    private static string GetQueryParameter(Uri uri, string name)
    {
        if (uri == null || string.IsNullOrWhiteSpace(name))
        {
            return null;
        }
        foreach (KeyValuePair<string, string> parameter in ParseQueryParameters(uri.Query))
        {
            if (string.Equals(parameter.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                return parameter.Value;
            }
        }
        return null;
    }

    private static Uri SetUriQueryParameter(Uri uri, string name, string value)
    {
        List<KeyValuePair<string, string>> parameters = ParseQueryParameters(uri?.Query);
        SetQueryParameter(parameters, name, value);
        return BuildUriWithQuery(uri, parameters);
    }

    private static List<KeyValuePair<string, string>> ParseQueryParameters(string query)
    {
        var parameters = new List<KeyValuePair<string, string>>();
        string trimmedQuery = (query ?? string.Empty).TrimStart('?');
        if (string.IsNullOrWhiteSpace(trimmedQuery))
        {
            return parameters;
        }
        foreach (string part in trimmedQuery.Split('&'))
        {
            if (string.IsNullOrEmpty(part))
            {
                continue;
            }
            int separatorIndex = part.IndexOf('=');
            string key = separatorIndex >= 0 ? part.Substring(0, separatorIndex) : part;
            string value = separatorIndex >= 0 ? part.Substring(separatorIndex + 1) : string.Empty;
            parameters.Add(new KeyValuePair<string, string>(Uri.UnescapeDataString(key.Replace("+", " ")), Uri.UnescapeDataString(value.Replace("+", " "))));
        }
        return parameters;
    }

    private static void SetQueryParameter(List<KeyValuePair<string, string>> parameters, string name, string value)
    {
        if (parameters == null || string.IsNullOrWhiteSpace(name))
        {
            return;
        }
        parameters.RemoveAll(parameter => string.Equals(parameter.Key, name, StringComparison.OrdinalIgnoreCase));
        parameters.Add(new KeyValuePair<string, string>(name, value ?? string.Empty));
    }

    private static Uri BuildUriWithQuery(Uri uri, IEnumerable<KeyValuePair<string, string>> parameters)
    {
        if (uri == null)
        {
            return null;
        }
        var builder = new UriBuilder(uri);
        builder.Query = string.Join("&", (parameters ?? []).Select(parameter => Uri.EscapeDataString(parameter.Key ?? string.Empty) + "=" + Uri.EscapeDataString(parameter.Value ?? string.Empty)));
        return builder.Uri;
    }

    private async Task<bool> TryCopyStreamToFileWithLimitAsync(AppHttpResponse response, string destinationPath, long maxBytes, TimeSpan idleTimeout, CancellationToken cancellationToken = default, Action<long> received = null)
    {
        byte[] buffer = new byte[81920];
        long totalBytes = 0;
        bool created = false;
        bool completed = false;
        Exception operationFailure = null;
        try
        {
            using (FileStream fileStream = _downloadGateway.OpenWrite(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                created = true;
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int count;
                    try
                    {
                        // 収集の打切りは別用途のために再取得できるため、上限を超える確認は1バイトに留めます。
                        int readSize = (int)Math.Min(buffer.Length - 1, maxBytes - totalBytes) + 1;
                        count = await ReadBodyAsync(response, buffer, readSize, idleTimeout, cancellationToken).ConfigureAwait(false);
                    }
                    catch (IOException failure)
                    {
                        throw new CollectionContentReadException(failure);
                    }
                    if (count <= 0) { break; }
                    cancellationToken.ThrowIfCancellationRequested();
                    totalBytes += count;
                    if (totalBytes > maxBytes) { return false; }
                    await fileStream.WriteAsync(buffer, 0, count, cancellationToken).ConfigureAwait(false);
                    received?.Invoke(totalBytes);
                }
                cancellationToken.ThrowIfCancellationRequested();
            }
            // 書込みストリームの解放まで成功した入力だけを引渡し可能とします。
            completed = true;
            return true;
        }
        catch (Exception failure)
        {
            operationFailure = failure;
            throw;
        }
        finally
        {
            if (created && !completed)
            {
                try { _downloadGateway.DeleteFile(destinationPath); }
                catch (Exception cleanupFailure)
                {
                    // 回収できない所有入力を通常の通信失敗・サイズ超過へ変換しません。
                    string message = "Download staging could not be reclaimed: " + destinationPath;
                    throw operationFailure == null
                        ? new AggregateException(message, cleanupFailure)
                        : new AggregateException(message, operationFailure, cleanupFailure);
                }
            }
        }
    }

    /// <summary>Content-Dispositionを優先し、対応名の最終応答URI、Location、要求URIの順に保存名を求めます。</summary>
    private readonly record struct DownloadName(string Value, string Disposition = null, string Location = null, bool FromRequest = false);

    private static string ResolveDownloadedArchiveFileName(Uri requestedUri, AppHttpResponse response)
        => ResolveDownloadName(requestedUri, response).Value;

    private static DownloadName ResolveDownloadName(Uri requestedUri, AppHttpResponse response)
    {
        if (TryResolveRawContentDispositionFileName(response?.ContentHeaders, out string rawFileName))
        {
            return new(rawFileName, Disposition: rawFileName);
        }
        ContentDispositionHeaderValue contentDisposition = response?.ContentHeaders?.ContentDisposition;
        string fileName = contentDisposition?.FileNameStar ?? contentDisposition?.FileName;
        if (!string.IsNullOrWhiteSpace(fileName))
        {
            fileName = NormalizeDownloadedFileName(fileName);
            return new(fileName, Disposition: fileName);
        }
        fileName = GetFileNameFromUri(response.ResponseUri);
        if (IsDownloadAndInstallCandidateFileName(fileName)) { return new(fileName); }
        if (response.Headers?.Location is Uri location && Uri.TryCreate(response.ResponseUri, location, out Uri absoluteLocation))
        {
            fileName = GetFileNameFromUri(absoluteLocation);
            if (IsDownloadAndInstallCandidateFileName(fileName)) { return new(fileName, Location: fileName); }
        }
        return new(GetFileNameFromUri(requestedUri), FromRequest: true);
    }

    internal static string ResolveContentDispositionFileName(string contentDisposition)
    {
        return TryResolveContentDispositionFileName(contentDisposition, out string fileName) ? fileName : null;
    }

    private static bool TryResolveRawContentDispositionFileName(HttpContentHeaders headers, out string fileName)
    {
        fileName = null;
        if (headers == null || !headers.TryGetValues("Content-Disposition", out IEnumerable<string> contentDispositionValues))
        {
            return false;
        }
        foreach (string contentDisposition in contentDispositionValues)
        {
            if (TryResolveContentDispositionFileName(contentDisposition, out fileName))
            {
                return true;
            }
        }
        return false;
    }

    private static bool TryResolveContentDispositionFileName(string contentDisposition, out string fileName)
    {
        fileName = null;
        if (string.IsNullOrWhiteSpace(contentDisposition))
        {
            return false;
        }
        if (TryGetContentDispositionParameter(contentDisposition, "filename*", out string fileNameStar)
            && TryDecodeRfc5987Value(fileNameStar, out string decodedFileNameStar))
        {
            fileName = NormalizeDownloadedFileName(decodedFileNameStar);
            return !string.IsNullOrWhiteSpace(fileName);
        }
        if (TryGetContentDispositionParameter(contentDisposition, "filename", out string rawFileName))
        {
            fileName = NormalizeDownloadedFileName(RepairPossiblyMojibakeFileName(rawFileName));
            return !string.IsNullOrWhiteSpace(fileName);
        }
        return false;
    }

    private static bool TryGetContentDispositionParameter(string contentDisposition, string parameterName, out string value)
    {
        value = null;
        foreach (Match match in Regex.Matches(contentDisposition, "(?:^|;)\\s*(?<name>[^=;\\s]+)\\s*=\\s*(?:\"(?<quoted>(?:\\\\.|[^\"])*)\"|(?<bare>[^;]*))", RegexOptions.IgnoreCase))
        {
            if (!match.Groups["name"].Value.Equals(parameterName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            value = match.Groups["quoted"].Success ? match.Groups["quoted"].Value : match.Groups["bare"].Value;
            value = value.Replace("\\\"", "\"").Trim();
            return true;
        }
        return false;
    }

    private static bool TryDecodeRfc5987Value(string value, out string decoded)
    {
        decoded = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }
        Match match = Regex.Match(value.Trim(), "^(?<charset>[^']*)'(?<language>[^']*)'(?<encoded>.*)$");
        if (!match.Success)
        {
            return false;
        }
        try
        {
            var encoding = Encoding.GetEncoding(match.Groups["charset"].Value);
            decoded = DecodePercentEncodedBytes(match.Groups["encoded"].Value, encoding);
            return true;
        }
        catch (Exception failure) when (failure is ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static string DecodePercentEncodedBytes(string value, Encoding encoding)
    {
        var bytes = new List<byte>();
        var builder = new StringBuilder();
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '%' && i + 2 < value.Length && byte.TryParse(value.Substring(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte parsedByte))
            {
                bytes.Add(parsedByte);
                i += 2;
                continue;
            }
            if (bytes.Count > 0)
            {
                builder.Append(encoding.GetString(bytes.ToArray()));
                bytes.Clear();
            }
            builder.Append(value[i]);
        }
        if (bytes.Count > 0)
        {
            builder.Append(encoding.GetString(bytes.ToArray()));
        }
        return builder.ToString();
    }

    private static string RepairPossiblyMojibakeFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || !LooksLikeLatin1Mojibake(fileName))
        {
            return fileName;
        }
        try
        {
            string repaired = Encoding.UTF8.GetString(Encoding.GetEncoding("ISO-8859-1").GetBytes(fileName));
            return ContainsJapaneseText(repaired) ? repaired : fileName;
        }
        catch (Exception failure) when (failure is ArgumentException or NotSupportedException)
        {
            return fileName;
        }
    }

    private static bool LooksLikeLatin1Mojibake(string text)
    {
        return text.IndexOf('ã') >= 0
            || text.IndexOf('ä') >= 0
            || text.IndexOf('å') >= 0
            || text.IndexOf('æ') >= 0
            || text.IndexOf('ç') >= 0
            || text.IndexOf('è') >= 0
            || text.IndexOf('é') >= 0;
    }

    private static bool ContainsJapaneseText(string text)
    {
        return !string.IsNullOrEmpty(text) && text.Any(ch =>
            (ch >= '\u3040' && ch <= '\u30FF')
            || (ch >= '\u3400' && ch <= '\u9FFF'));
    }

    private static string NormalizeDownloadedFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return string.Empty;
        }
        string normalized = fileName.Trim().Trim('"');
        normalized = normalized.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        normalized = Path.GetFileName(normalized);
        foreach (char invalidChar in Path.GetInvalidFileNameChars())
        {
            normalized = normalized.Replace(invalidChar, '_');
        }
        return normalized;
    }

    private static string GetFileNameFromUri(Uri uri)
    {
        if (uri == null)
        {
            return string.Empty;
        }
        return NormalizeDownloadedFileName(Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath)));
    }

}
