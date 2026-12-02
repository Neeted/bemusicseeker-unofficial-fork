using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Ribbit.Net;

namespace BeMusicSeeker.Models;

internal sealed partial class PlaylistUrlAcquisitionWorkflow
{
    /// <summary>収集用の要求URIを作ります。異なる共有ページの確認クエリは別々に送ります。</summary>
    internal static Uri NormalizeCollectionRequest(Uri uri)
    {
        if (uri == null || !uri.IsAbsoluteUri || !IsHttpOrHttps(uri) || IsGoogleDriveFolderLink(uri)) { return null; }
        return new UriBuilder(NormalizeDownloadUri(uri)) { Fragment = string.Empty }.Uri;
    }

    /// <summary>収集の1要求を開きます。応答の本文・解放は呼出元が管理します。</summary>
    internal Task<AppHttpResponse> OpenCollectionResponseAsync(Uri uri, PlaylistUrlAcquisitionOptionsSnapshot options,
        Func<Uri, bool> canRequest, CancellationToken token)
        => _downloadGateway.OpenCollectionReadAsync(uri, options.IdleTimeout, canRequest, token);

    /// <summary>入口が解決できる保存名とページ用途、および応答だけで決まる実体キー・名前の根拠です。</summary>
    internal sealed record CollectionResponseInfo(string Key, string FileName, bool DownloadPage, bool MayHaveFile,
        bool StableName, string DispositionName, string LocationName, bool ReadText);

    /// <summary>手動取得と共通の保存名規則を使い、開始URI固有の候補と共有できる応答の情報を分けます。</summary>
    internal static CollectionResponseInfo DescribeCollectionResponse(Uri requested, AppHttpResponse response)
    {
        DownloadName name = ResolveDownloadName(requested, response);
        bool html = IsHtmlContentType(response);
        string fileName = !html && IsDownloadAndInstallCandidateFileName(name.Value) ? name.Value : null;
        string media = response.ContentHeaders?.ContentType?.MediaType;
        bool textMedia = media?.Contains("json", StringComparison.OrdinalIgnoreCase) == true
            || media?.StartsWith("text/", StringComparison.OrdinalIgnoreCase) == true;
        bool downloadPage = ShouldReadCollectionPage(requested, response, PlaylistCollectionDocumentKind.Download)
            || (fileName == null && textMedia);
        Uri final = response.ResponseUri;
        string finalKey = new UriBuilder(final) { Fragment = string.Empty }.Uri.AbsoluteUri;
        // HTMLや配布ページの確認クエリを保ち、ファイルを示す転送後の共有サービスURIだけを同じIDへまとめます。
        bool finalPage = html || ShouldResolveSharedDownloadPageBeforeFileName(final, response);
        bool useFileKey = !finalPage
            && (!IsSharedDownloadPageResolutionCandidate(final) || (!textMedia && media != null)
                || (!name.FromRequest && fileName != null));
        string key = useFileKey ? CreatePlaylistUrlDownloadKey(final) : finalKey;
        bool stableName = !name.FromRequest && (name.Disposition != null || name.Location != null || key == finalKey);
        return new(key, fileName, downloadPage, !finalPage && (fileName != null || !stableName),
            stableName, name.Disposition, name.Location, downloadPage || textMedia);
    }

    /// <summary>上限以内の収集用文書の本文を受け取ります。</summary>
    internal Task<string> ReadCollectionPageAsync(AppHttpResponse response, PlaylistUrlAcquisitionOptionsSnapshot options, CancellationToken token)
        => response.ContentLength > SharedDownloadPageResolverMaxBytes
            ? Task.FromResult<string>(null)
            : ReadTextWithLimitAsync(response.ResponseStream, response.ContentHeaders?.ContentType?.CharSet,
                SharedDownloadPageResolverMaxBytes, options.IdleTimeout, token);

    /// <summary>管理入力を導入に渡す前に、文書になり得る小さい本文を読みます。書庫のバイナリは先頭の判定で読み終えます。</summary>
    internal static string ReadCollectionFilePage(string path, string charset, bool readText)
    {
        try
        {
            if (!readText)
            {
                using FileStream source = File.OpenRead(path);
                Span<byte> prefix = stackalloc byte[4];
                int prefixLength = source.ReadAtLeast(prefix, prefix.Length, false);
                (Encoding bomEncoding, int preambleLength) = PlaylistHtmlDocument.GetBom(prefix[..prefixLength]);
                Encoding charsetEncoding = bomEncoding == null ? PlaylistHtmlDocument.GetEncoding(charset) : null;
                if (!MayReadCollectionFileDocument(source, bomEncoding ?? Encoding.UTF8, preambleLength)
                    && (charsetEncoding == null || charsetEncoding.CodePage == Encoding.UTF8.CodePage
                        || !MayReadCollectionFileDocument(source, charsetEncoding, preambleLength)))
                {
                    return null;
                }
            }
            return PlaylistHtmlDocument.DecodeDownloadDocument(File.ReadAllBytes(path), charset);
        }
        catch (IOException failure)
        {
            throw new InvalidOperationException("Playlist collection input could not be read from staging.", failure);
        }
    }

    private static bool MayReadCollectionFileDocument(Stream source, Encoding encoding, int preambleLength)
    {
        source.Position = preambleLength;
        using var reader = new StreamReader(source, encoding, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        while (reader.Peek() >= 0 && char.IsWhiteSpace((char)reader.Peek()))
        {
            reader.Read();
        }
        // スラッシュはJSONコメントとHTML断片の両方で使われるため、本文を読んで種別を判定します。
        return reader.Peek() is '<' or '{' or '[' or '/';
    }

    /// <summary>実体を独立の一時領域に保存し、上限・無受信・途中回収は手動URL取得と同じ境界で扱います。</summary>
    internal async Task<string> SaveCollectionFileAsync(AppHttpResponse response, string fileName,
        long limit, TimeSpan idleTimeout, CancellationToken token, Action<long> received)
    {
        try
        {
            string path = Path.Combine(_downloadGateway.GetTemporaryDirectory(), fileName);
            if (await TryCopyStreamToFileWithLimitAsync(response.ResponseStream, path, limit,
                idleTimeout, token, received).ConfigureAwait(false))
            {
                return path;
            }
        }
        catch (IOException failure) when (failure is not CollectionContentReadException)
        {
            throw new InvalidOperationException("Playlist collection input could not be staged.", failure);
        }
        LogDownload("playlist_collection blocked_size_limit host=" + response.ResponseUri.Host);
        return null;
    }

    // 受信の失敗とローカル保存の故障を分けます。
    private sealed class CollectionContentReadException(IOException failure) : IOException(failure.Message, failure);
}
