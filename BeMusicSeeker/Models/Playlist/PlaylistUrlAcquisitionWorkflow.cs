using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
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

internal sealed class PlaylistUrlDownloadResult
{
    private PlaylistUrlDownloadResult(PlaylistUrlDownloadResultKind kind, string filePath = null, string downloadKey = null, bool isUnsupportedScheme = false)
    {
        Kind = kind;
        FilePath = filePath ?? string.Empty;
        DownloadKey = downloadKey ?? string.Empty;
        IsUnsupportedScheme = isUnsupportedScheme;
    }

    internal PlaylistUrlDownloadResultKind Kind { get; }

    internal string FilePath { get; }

    internal string DownloadKey { get; }

    /// <summary>
    /// Gets whether a failed acquisition was caused by a URI scheme rejected at an ingress boundary.
    /// </summary>
    internal bool IsUnsupportedScheme { get; }

    internal static PlaylistUrlDownloadResult Downloaded(string filePath, string downloadKey)
    {
        return new PlaylistUrlDownloadResult(PlaylistUrlDownloadResultKind.Downloaded, filePath, downloadKey);
    }

    internal static PlaylistUrlDownloadResult BrowserFallback(string downloadKey = null)
    {
        return new PlaylistUrlDownloadResult(PlaylistUrlDownloadResultKind.BrowserFallback, downloadKey: downloadKey);
    }

    internal static PlaylistUrlDownloadResult BlockedBySizeLimit(string downloadKey = null)
    {
        return new PlaylistUrlDownloadResult(PlaylistUrlDownloadResultKind.BlockedBySizeLimit, downloadKey: downloadKey);
    }

    internal static PlaylistUrlDownloadResult Duplicate(string downloadKey)
    {
        return new PlaylistUrlDownloadResult(PlaylistUrlDownloadResultKind.Duplicate, downloadKey: downloadKey);
    }

    internal static PlaylistUrlDownloadResult Failed(string downloadKey = null, bool isUnsupportedScheme = false)
    {
        return new PlaylistUrlDownloadResult(PlaylistUrlDownloadResultKind.Failed, downloadKey: downloadKey, isUnsupportedScheme: isUnsupportedScheme);
    }
}

internal interface IPlaylistUrlDownloadGateway
{
    /// <summary>応答ヘッダーを <paramref name="headerTimeout"/> まで待ち、本文は期限で切らずに開きます。</summary>
    Task<AppHttpResponse> OpenReadAsync(Uri uri, TimeSpan headerTimeout, CancellationToken cancellationToken);

    /// <summary>収集の各HTTP送信前に転送先を含めて許可を調べます。HTTPの転送を扱わない実装は入口だけを調べます。</summary>
    Task<AppHttpResponse> OpenCollectionReadAsync(Uri uri, TimeSpan headerTimeout, Func<Uri, bool> canRequest, CancellationToken cancellationToken)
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

    /// <summary>共通URL取得とは独立した接続で、転送先への送信可否も検査します。</summary>
    public Task<AppHttpResponse> OpenCollectionReadAsync(Uri uri, TimeSpan headerTimeout, Func<Uri, bool> canRequest, CancellationToken cancellationToken)
        => (collectionHttpClient ?? AppHttpClient.SharedCollection).OpenCollectionReadAsync(uri, headerTimeout, canRequest, cancellationToken);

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
    /// <summary>共有ページと明示された収集文書を解決する宣言長・実受信量の上限です。</summary>
    internal const int SharedDownloadPageResolverMaxBytes = 2097152;

    private static readonly string[] DownloadAndInstallArchiveExtensions = [".zip", ".7z", ".rar", ".lzh"];

    private static readonly Regex dropBoxRegex = new("https?://(?:(?:www|dl)\\.dropbox\\.com|dl\\.dropboxusercontent\\.com)/(sh?)/([^?]*)\\.([^?]*)(.*)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex gdriveRegex = new("https?://drive\\.google\\.com/(file/d/|open\\?id=)([^/]*)(.*)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex odriveRegex = new("https?://onedrive\\.live\\.com/redir\\?(.*)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);


    /// <summary>設定を渡さない取得が使う、設定が未保存の既定値です。</summary>
    private static readonly PlaylistUrlAcquisitionOptionsSnapshot DefaultOptions = new();

    private readonly IPlaylistUrlDownloadGateway _downloadGateway;

    private readonly Action<string> log;

    private readonly TimeProvider timeProvider;

    internal PlaylistUrlAcquisitionWorkflow(
        IPlaylistUrlDownloadGateway downloadGateway,
        Action<string> log,
        TimeProvider timeProvider = null)
    {
        _downloadGateway = downloadGateway ?? throw new ArgumentNullException(nameof(downloadGateway));
        this.log = log ?? throw new ArgumentNullException(nameof(log));
        this.timeProvider = timeProvider ?? TimeProvider.System;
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

    internal bool IsStagedFileReady(string path)
    {
        return !string.IsNullOrWhiteSpace(path) && _downloadGateway.FileExists(path);
    }

    /// <summary>scheme/hostの表記とfragmentを正規化し、path/queryと共有file IDの大小文字を保持する実体キーを返します。</summary>
    internal static string CreatePlaylistUrlDownloadKey(Uri uri)
    {
        return CreateDownloadKeyCore(uri);
    }
    /// <summary>通常の通信・入力失敗を取得結果へ変換し、内部故障と未解決の回収は呼出元へ返します。</summary>
    /// <param name="options">この取得が使う1ファイル上限と応答待ち・無受信時間。操作の開始時に捕捉した値を渡し、省略時は既定値です。</param>
    internal async Task<PlaylistUrlDownloadResult> DownloadCandidateAsync(Uri uri, HashSet<string> downloadedKeys = null, bool allowSharedPageResolution = true, CancellationToken cancellationToken = default, PlaylistUrlAcquisitionOptionsSnapshot options = null)
    {
        options ??= DefaultOptions;
        if (uri == null || !uri.IsAbsoluteUri)
        {
            return PlaylistUrlDownloadResult.BrowserFallback();
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsHttpOrHttps(uri))
        {
            LogDownload("playlist_url_download rejected_unsupported_scheme source=" + uri);
            return PlaylistUrlDownloadResult.Failed(CreatePlaylistUrlDownloadKey(uri), isUnsupportedScheme: true);
        }
        Uri normalizedUri = NormalizeDownloadUri(uri);
        if (!IsHttpOrHttps(normalizedUri))
        {
            LogDownload("playlist_url_download rejected_unsupported_scheme source=" + uri + " normalized=" + normalizedUri);
            return PlaylistUrlDownloadResult.Failed(CreatePlaylistUrlDownloadKey(normalizedUri), isUnsupportedScheme: true);
        }
        if (IsBrowserFallbackDownloadUri(normalizedUri))
        {
            return PlaylistUrlDownloadResult.BrowserFallback(CreatePlaylistUrlDownloadKey(normalizedUri));
        }
        string tempDirectory = _downloadGateway.GetTemporaryDirectory();
        PlaylistUrlDownloadResult result = null;
        try
        {
            AppHttpResponse response = await _downloadGateway.OpenReadAsync(normalizedUri, options.IdleTimeout, cancellationToken).ConfigureAwait(false);
            result = await DownloadPlaylistUrlResponseCandidateAsync(normalizedUri, response, tempDirectory,
                allowSharedPageResolution ? 4 : 0, new HashSet<string>(StringComparer.Ordinal),
                downloadedKeys, options, cancellationToken).ConfigureAwait(false);
            // 再帰元を含む全応答の解放後だけ、次候補が使う成功済みキーを確定します。
            if (result.Kind == PlaylistUrlDownloadResultKind.Downloaded && !string.IsNullOrWhiteSpace(result.DownloadKey))
            {
                downloadedKeys?.Add(result.DownloadKey);
            }
            return result;
        }
        catch (Exception failure)
        {
            if (result?.Kind == PlaylistUrlDownloadResultKind.Downloaded)
            {
                try { await ReclaimStagedFilesAsync([result.FilePath]).ConfigureAwait(false); }
                catch (Exception cleanupFailure) { throw new AggregateException(failure, cleanupFailure); }
            }
            if (failure is OperationCanceledException && cancellationToken.IsCancellationRequested) { throw; }
            if (failure is not (HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException or FormatException)) { throw; }
            LogDownload("playlist_url_download failed source=" + uri + " normalized=" + normalizedUri + Environment.NewLine + failure);
            return PlaylistUrlDownloadResult.Failed(CreatePlaylistUrlDownloadKey(normalizedUri));
        }
    }

    // 応答の破棄が失敗した場合も、呼出元へ渡せなかった取得物を所有者が回収します。
    private async Task<PlaylistUrlDownloadResult> DownloadPlaylistUrlResponseCandidateAsync(Uri requestedUri, AppHttpResponse response, string tempDirectory, int remainingSharedPageResolutionDepth, HashSet<string> resolvedPageUris, HashSet<string> downloadedKeys, PlaylistUrlAcquisitionOptionsSnapshot options, CancellationToken cancellationToken)
    {
        PlaylistUrlDownloadResult result = null;
        Exception operationFailure = null;
        try
        {
            try
            {
                result = await DownloadPlaylistUrlResponseCandidateCoreAsync(requestedUri, response, tempDirectory,
                    remainingSharedPageResolutionDepth, resolvedPageUris, downloadedKeys, options, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                operationFailure = failure;
                throw;
            }
            finally
            {
                try { response?.Dispose(); }
                catch (Exception cleanupFailure)
                {
                    if (operationFailure == null) { throw; }
                    // 応答の解放失敗で、先行する内部故障や未解決のファイル回収を上書きしません。
                    throw new AggregateException(operationFailure, cleanupFailure);
                }
            }
            return result;
        }
        catch (Exception failure)
        {
            if (result?.Kind == PlaylistUrlDownloadResultKind.Downloaded)
            {
                try { await ReclaimStagedFilesAsync([result.FilePath]).ConfigureAwait(false); }
                catch (Exception cleanupFailure) { throw new AggregateException(failure, cleanupFailure); }
            }
            throw;
        }
    }

    private async Task<PlaylistUrlDownloadResult> DownloadPlaylistUrlResponseCandidateCoreAsync(Uri requestedUri, AppHttpResponse response, string tempDirectory, int remainingSharedPageResolutionDepth, HashSet<string> resolvedPageUris, HashSet<string> downloadedKeys, PlaylistUrlAcquisitionOptionsSnapshot options, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Uri responseUri = response?.ResponseUri;
        if (!IsHttpOrHttps(requestedUri) || !IsHttpOrHttps(responseUri))
        {
            LogDownload("playlist_url_download rejected_unsupported_response_scheme requested=" + requestedUri + " response=" + (responseUri?.ToString() ?? string.Empty));
            return PlaylistUrlDownloadResult.Failed(CreatePlaylistUrlDownloadKey(responseUri ?? requestedUri), isUnsupportedScheme: true);
        }
        AddUriWithoutFragment(resolvedPageUris, requestedUri);
        AddUriWithoutFragment(resolvedPageUris, responseUri);
        if (response.ContentLength.HasValue)
        {
            if (response.ContentLength.Value == 0L)
            {
                return PlaylistUrlDownloadResult.BrowserFallback(CreatePlaylistUrlDownloadKey(response?.ResponseUri ?? requestedUri));
            }
            // 共有ページのHTMLは解析用の別上限で読むため、2 MiB以下の宣言長なら1ファイル上限で先に拒否しない。
            // 実体と判明した場合は、書込み前に同じ宣言長の判定を行う。
            if (response.ContentLength.Value > options.MaxFileSizeBytes && !MayBeSharedDownloadPage(requestedUri, response))
            {
                LogDownload("playlist_url_download blocked_size_limit source=" + requestedUri + " response=" + (response?.ResponseUri?.ToString() ?? string.Empty) + " contentLength=" + response.ContentLength.Value + " limitBytes=" + options.MaxFileSizeBytes);
                return PlaylistUrlDownloadResult.BlockedBySizeLimit(CreatePlaylistUrlDownloadKey(response?.ResponseUri ?? requestedUri));
            }
        }
        if (remainingSharedPageResolutionDepth > 0 && ShouldResolveSharedDownloadPageBeforeFileName(requestedUri, response))
        {
            (Uri resolvedUri, bool unsupportedScheme) resolution = await TryResolveSharedDownloadPageUriAsync(requestedUri, response, options, cancellationToken).ConfigureAwait(false);
            if (resolution.unsupportedScheme)
            {
                LogDownload("playlist_url_download rejected_unsupported_recursive_scheme source=" + requestedUri + " response=" + responseUri);
                return PlaylistUrlDownloadResult.Failed(CreatePlaylistUrlDownloadKey(responseUri ?? requestedUri), isUnsupportedScheme: true);
            }
            Uri resolvedUri = resolution.resolvedUri;
            if (resolvedUri != null && AddUriWithoutFragment(resolvedPageUris, resolvedUri))
            {
                string resolvedDownloadKey = CreatePlaylistUrlDownloadKey(resolvedUri);
                if (!string.IsNullOrWhiteSpace(resolvedDownloadKey) && downloadedKeys != null && downloadedKeys.Contains(resolvedDownloadKey))
                {
                    LogDownload("playlist_url_download duplicate source=" + requestedUri + " resolved=" + resolvedUri + " key=" + resolvedDownloadKey);
                    return PlaylistUrlDownloadResult.Duplicate(resolvedDownloadKey);
                }
                LogDownload("playlist_url_download resolved source=" + requestedUri + " resolved=" + resolvedUri + " depth=" + remainingSharedPageResolutionDepth);
                AppHttpResponse resolvedResponse = await _downloadGateway.OpenReadAsync(resolvedUri, options.IdleTimeout, cancellationToken).ConfigureAwait(false);
                return await DownloadPlaylistUrlResponseCandidateAsync(resolvedUri, resolvedResponse, tempDirectory, remainingSharedPageResolutionDepth - 1, resolvedPageUris, downloadedKeys, options, cancellationToken).ConfigureAwait(false);
            }
            LogDownload("playlist_url_download unresolved_shared_page source=" + requestedUri + " response=" + (response?.ResponseUri?.ToString() ?? string.Empty) + " contentType=" + GetContentTypeLogValue(response));
            return PlaylistUrlDownloadResult.BrowserFallback(CreatePlaylistUrlDownloadKey(response?.ResponseUri ?? requestedUri));
        }
        string fileName = ResolveDownloadedArchiveFileName(requestedUri, response);
        if (IsHtmlContentType(response))
        {
            LogDownload("playlist_url_download skipped_html source=" + requestedUri + " response=" + (response?.ResponseUri?.ToString() ?? string.Empty) + " fileName=" + fileName);
            return PlaylistUrlDownloadResult.BrowserFallback(CreatePlaylistUrlDownloadKey(response?.ResponseUri ?? requestedUri));
        }
        if (!IsDownloadAndInstallCandidateFileName(fileName))
        {
            (Uri resolvedUri, bool unsupportedScheme) resolution = remainingSharedPageResolutionDepth > 0
                ? await TryResolveSharedDownloadPageUriAsync(requestedUri, response, options, cancellationToken).ConfigureAwait(false)
                : (null, false);
            if (resolution.unsupportedScheme)
            {
                LogDownload("playlist_url_download rejected_unsupported_recursive_scheme source=" + requestedUri + " response=" + responseUri);
                return PlaylistUrlDownloadResult.Failed(CreatePlaylistUrlDownloadKey(responseUri ?? requestedUri), isUnsupportedScheme: true);
            }
            Uri resolvedUri = resolution.resolvedUri;
            if (resolvedUri != null && AddUriWithoutFragment(resolvedPageUris, resolvedUri))
            {
                string resolvedDownloadKey = CreatePlaylistUrlDownloadKey(resolvedUri);
                if (!string.IsNullOrWhiteSpace(resolvedDownloadKey) && downloadedKeys != null && downloadedKeys.Contains(resolvedDownloadKey))
                {
                    LogDownload("playlist_url_download duplicate source=" + requestedUri + " resolved=" + resolvedUri + " key=" + resolvedDownloadKey);
                    return PlaylistUrlDownloadResult.Duplicate(resolvedDownloadKey);
                }
                LogDownload("playlist_url_download resolved source=" + requestedUri + " resolved=" + resolvedUri + " depth=" + remainingSharedPageResolutionDepth);
                AppHttpResponse resolvedResponse = await _downloadGateway.OpenReadAsync(resolvedUri, options.IdleTimeout, cancellationToken).ConfigureAwait(false);
                return await DownloadPlaylistUrlResponseCandidateAsync(resolvedUri, resolvedResponse, tempDirectory, remainingSharedPageResolutionDepth - 1, resolvedPageUris, downloadedKeys, options, cancellationToken).ConfigureAwait(false);
            }
            LogDownload("playlist_url_download skipped_unsupported source=" + requestedUri + " response=" + (response?.ResponseUri?.ToString() ?? string.Empty) + " fileName=" + fileName + " contentType=" + GetContentTypeLogValue(response));
            return PlaylistUrlDownloadResult.BrowserFallback(CreatePlaylistUrlDownloadKey(response?.ResponseUri ?? requestedUri));
        }
        string downloadKey = CreatePlaylistUrlDownloadKey(response?.ResponseUri ?? requestedUri);
        if (!string.IsNullOrWhiteSpace(downloadKey) && downloadedKeys != null)
        {
            if (downloadedKeys.Contains(downloadKey))
            {
                LogDownload("playlist_url_download duplicate source=" + requestedUri + " response=" + (response?.ResponseUri?.ToString() ?? string.Empty) + " key=" + downloadKey);
                return PlaylistUrlDownloadResult.Duplicate(downloadKey);
            }
        }
        if (response.ContentLength > options.MaxFileSizeBytes)
        {
            // 共有ページの可能性で先送りした宣言長の判定です。書込みを始める前に拒否します。
            LogDownload("playlist_url_download blocked_size_limit source=" + requestedUri + " response=" + (response?.ResponseUri?.ToString() ?? string.Empty) + " contentLength=" + response.ContentLength.Value + " limitBytes=" + options.MaxFileSizeBytes);
            return PlaylistUrlDownloadResult.BlockedBySizeLimit(downloadKey);
        }
        string filePath = Path.Combine(tempDirectory, fileName);
        if (!await TryCopyStreamToFileWithLimitAsync(response.ResponseStream, filePath, options.MaxFileSizeBytes, options.IdleTimeout, cancellationToken).ConfigureAwait(false))
        {
            LogDownload("playlist_url_download blocked_size_limit source=" + requestedUri + " response=" + (response?.ResponseUri?.ToString() ?? string.Empty) + " file=" + fileName + " limitBytes=" + options.MaxFileSizeBytes);
            return PlaylistUrlDownloadResult.BlockedBySizeLimit(downloadKey);
        }
        LogDownload("playlist_url_download downloaded source=" + requestedUri + " response=" + (response?.ResponseUri?.ToString() ?? string.Empty) + " key=" + (downloadKey ?? string.Empty) + " file=" + fileName + " contentType=" + GetContentTypeLogValue(response));
        return PlaylistUrlDownloadResult.Downloaded(filePath, downloadKey);
    }

    /// <summary>共有ページの解決対象として読める大きさ（2 MiB以下）の応答かを返します。</summary>
    private static bool MayBeSharedDownloadPage(Uri requestedUri, AppHttpResponse response)
    {
        return response?.ContentLength <= SharedDownloadPageResolverMaxBytes
            && (IsSharedDownloadPageResolutionCandidate(requestedUri) || IsSharedDownloadPageResolutionCandidate(response.ResponseUri));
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

    private static string GetContentTypeLogValue(AppHttpResponse response)
    {
        return response?.ContentHeaders?.ContentType?.ToString() ?? string.Empty;
    }

    /// <summary>取得診断の失敗を、取得済み入力や導入引渡しの成否へ戻しません。</summary>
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

    internal static bool IsBrowserFallbackDownloadUri(Uri uri)
    {
        if (uri == null || !uri.IsAbsoluteUri)
        {
            return true;
        }
        if (IsGoogleDriveFolderLink(uri))
        {
            return true;
        }
        if (IsSharedDownloadPageResolutionCandidate(uri))
        {
            return false;
        }
        string path = uri.AbsolutePath;
        return path.EndsWith("/", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".htm", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".html", StringComparison.OrdinalIgnoreCase);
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

    private static string NormalizeDownloadUrlString(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return input;
        }
        string text = NormalizeDropboxDownloadUrlString(input);
        text = NormalizeGoogleDriveDownloadUrlString(text);
        text = odriveRegex.Replace(text, "https://onedrive.live.com/download?$1");
        return text;
    }

    private static string NormalizeDropboxDownloadUrlString(string input)
    {
        string text = dropBoxRegex.Replace(input, "https://dl.dropboxusercontent.com/$1/$2.$3");
        if (!string.Equals(text, input, StringComparison.Ordinal))
        {
            return text;
        }
        if (!Uri.TryCreate(input, UriKind.Absolute, out Uri uri))
        {
            return input;
        }
        string host = uri.Host ?? string.Empty;
        if (!IsExactHostOrSubdomain(host, "dropbox.com")
            || !uri.AbsolutePath.StartsWith("/scl/fi/", StringComparison.OrdinalIgnoreCase))
        {
            return input;
        }
        return SetUriQueryParameter(uri, "dl", "1").ToString();
    }

    private static string NormalizeGoogleDriveDownloadUrlString(string input)
    {
        if (!Uri.TryCreate(input, UriKind.Absolute, out Uri uri))
        {
            return gdriveRegex.Replace(input, "https://drive.usercontent.google.com/download?id=$2&export=download");
        }
        string host = uri.Host ?? string.Empty;
        if (host.Equals("drive.google.com", StringComparison.OrdinalIgnoreCase))
        {
            string fileId = ExtractGoogleDriveFileId(uri);
            if (!string.IsNullOrWhiteSpace(fileId))
            {
                return BuildGoogleDriveDownloadUri(fileId, GetQueryParameter(uri, "resourcekey")).ToString();
            }
        }
        if (host.Equals("docs.google.com", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.Equals("/uc", StringComparison.OrdinalIgnoreCase))
        {
            string fileId = GetQueryParameter(uri, "id");
            if (!string.IsNullOrWhiteSpace(fileId))
            {
                return BuildGoogleDriveDownloadUri(fileId, GetQueryParameter(uri, "resourcekey")).ToString();
            }
        }
        if (host.Equals("drive.usercontent.google.com", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.Equals("/download", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(GetQueryParameter(uri, "id")))
        {
            return SetUriQueryParameter(uri, "export", "download").ToString();
        }
        return input;
    }

    /// <summary>対応する共有URLを取得用へ変換し、DriveのresourcekeyやPixeldrainのファイルIDを保持します。</summary>
    internal static Uri NormalizeDownloadUri(Uri uri)
    {
        if (uri == null || !uri.IsAbsoluteUri)
        {
            return uri;
        }
        try
        {
            string pixelDrainId = ReadPixelDrainFileId(uri, "/u/");
            return pixelDrainId != null
                ? new Uri("https://pixeldrain.com/api/file/" + pixelDrainId)
                : new Uri(NormalizeDownloadUrlString(uri.ToString()), UriKind.Absolute);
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

    private async Task<(Uri resolvedUri, bool unsupportedScheme)> TryResolveSharedDownloadPageUriAsync(Uri requestedUri, AppHttpResponse response, PlaylistUrlAcquisitionOptionsSnapshot options, CancellationToken cancellationToken = default)
    {
        if (!IsSharedDownloadPageResolutionCandidate(requestedUri) && !IsSharedDownloadPageResolutionCandidate(response?.ResponseUri))
        {
            return (null, false);
        }
        if (response?.ContentLength > SharedDownloadPageResolverMaxBytes)
        {
            return (null, false);
        }
        string html = await ReadTextWithLimitAsync(response?.ResponseStream, response?.ContentHeaders?.ContentType?.CharSet, SharedDownloadPageResolverMaxBytes, options.IdleTimeout, cancellationToken).ConfigureAwait(false);
        if (html == null)
        {
            return (null, false);
        }
        (Uri resolvedUri, bool unsupportedScheme) result = ResolveSharedDownloadPage(response.ResponseUri ?? requestedUri, html);
        return result.resolvedUri != null && IsSameUriWithoutFragment(result.resolvedUri, requestedUri) ? (null, false) : result;
    }

    /// <summary>
    /// Determines whether a URL acquisition hop is permitted to use the HTTP transport.
    /// </summary>
    /// <param name="uri">The URI to validate.</param>
    /// <returns><see langword="true"/> when <paramref name="uri"/> uses HTTP or HTTPS.</returns>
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
    internal static Uri ResolveSharedDownloadPageUri(Uri pageUri, string text) => ResolveSharedDownloadPage(pageUri, text).resolvedUri;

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

    private static bool TryCreateResolvableDownloadUri(Uri pageUri, string href, bool allowDownloadSourcePageUri, out Uri resolvedUri)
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
        if (!IsResolvableDownloadUri(normalizedCandidate, allowDownloadSourcePageUri))
        {
            return false;
        }
        resolvedUri = normalizedCandidate;
        return true;
    }

    private static bool IsResolvableDownloadUri(Uri uri, bool allowDownloadSourcePageUri)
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
        if (ReadPixelDrainFileId(uri, "/api/file/") != null || IsKnownDownloadLandingPageUri(uri))
        {
            return true;
        }
        return allowDownloadSourcePageUri && IsDownloadSourcePageUri(uri);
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

    private async Task<string> ReadTextWithLimitAsync(Stream source, string charSet, int maxBytes, TimeSpan idleTimeout, CancellationToken cancellationToken = default)
    {
        if (source == null || maxBytes <= 0)
        {
            return null;
        }
        byte[] buffer = new byte[8192];
        using var memoryStream = new MemoryStream();
        int count;
        while ((count = await ReadBodyAsync(source, buffer, Math.Min(buffer.Length, maxBytes + 1 - (int)memoryStream.Length), idleTimeout, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await memoryStream.WriteAsync(buffer, 0, count, cancellationToken).ConfigureAwait(false);
            if (memoryStream.Length > maxBytes)
            {
                return null;
            }
        }
        return PlaylistHtmlDocument.DecodeDownloadDocument(memoryStream.GetBuffer().AsSpan(0, (int)memoryStream.Length), charSet);
    }

    // 無受信の期限は一回の実読取りだけに適用する。ヘッダー待ちの期限や書込み・解析、次の読取りへ時計を持ち越さない。
    private async Task<int> ReadBodyAsync(Stream source, byte[] buffer, int count, TimeSpan idleTimeout, CancellationToken cancellationToken)
    {
        using var deadline = new CancellationTokenSource(idleTimeout, timeProvider);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        return await source.ReadAsync(buffer, 0, count, cancellation.Token).ConfigureAwait(false);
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

    private static bool IsSameUriWithoutFragment(Uri first, Uri second)
    {
        if (first == null || second == null)
        {
            return false;
        }
        var firstBuilder = new UriBuilder(first) { Fragment = string.Empty };
        var secondBuilder = new UriBuilder(second) { Fragment = string.Empty };
        return string.Equals(firstBuilder.Uri.AbsoluteUri, secondBuilder.Uri.AbsoluteUri, StringComparison.Ordinal);
    }

    private static bool AddUriWithoutFragment(HashSet<string> uriSet, Uri uri)
    {
        if (uriSet == null || uri == null)
        {
            return false;
        }
        var builder = new UriBuilder(uri) { Fragment = string.Empty };
        return uriSet.Add(builder.Uri.AbsoluteUri);
    }

    private async Task<bool> TryCopyStreamToFileWithLimitAsync(Stream source, string destinationPath, long maxBytes, TimeSpan idleTimeout, CancellationToken cancellationToken = default, Action<long> received = null)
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
                        int readSize = received == null ? buffer.Length : (int)Math.Min(buffer.Length - 1, maxBytes - totalBytes) + 1;
                        count = await ReadBodyAsync(source, buffer, readSize, idleTimeout, cancellationToken).ConfigureAwait(false);
                    }
                    catch (IOException failure) when (received != null)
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
