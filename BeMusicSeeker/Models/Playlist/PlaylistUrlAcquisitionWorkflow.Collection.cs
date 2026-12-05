using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models.BmsLibraryInternal;
using Ribbit.Net;

namespace BeMusicSeeker.Models;

internal sealed partial class PlaylistUrlAcquisitionWorkflow
{
    /// <summary>収集用の要求URIを作ります。異なる共有ページの確認クエリは別々に送ります。</summary>
    internal static Uri NormalizeCollectionRequest(Uri uri)
    {
        if (uri == null || !uri.IsAbsoluteUri || !IsHttpOrHttps(uri)) { return null; }
        if (IsGoogleDriveFolderLink(uri)) { return NormalizeGoogleDriveFolderUri(uri); }
        return new UriBuilder(NormalizeDownloadUri(uri)) { Fragment = string.Empty }.Uri;
    }

    /// <summary>収集の1要求を操作の送信受付を通して開きます。応答の本文・解放は呼出元が管理します。</summary>
    internal Task<AppHttpResponse> OpenCollectionResponseAsync(Uri uri, PlaylistUrlAcquisitionOptionsSnapshot options,
        Func<Uri, bool> canRequest, CancellationToken token, CollectionHttpRequestContext collectionRequest)
        => _downloadGateway.OpenCollectionReadAsync(uri, options.IdleTimeout, canRequest, token, collectionRequest);

    /// <summary>本文の無受信期限と、同じ操作の送信間隔に使う単調時計です。</summary>
    internal TimeProvider CollectionClock => timeProvider;

    /// <summary>入口が解決できる保存名とページ用途、および応答だけで決まる実体キー・名前の根拠です。</summary>
    internal sealed record CollectionResponseInfo(string Key, string FileName, bool DownloadPage, bool MayHaveFile,
        bool StableName, string DispositionName, string LocationName);

    /// <summary>手動取得と共通の保存名規則を使い、開始URI固有の候補と共有できる応答の情報を分けます。</summary>
    internal static CollectionResponseInfo DescribeCollectionResponse(Uri requested, AppHttpResponse response)
    {
        DownloadName name = ResolveDownloadName(requested, response);
        Uri final = response.ResponseUri;
        // 埋込一覧は添付名を持つ応答や転送先でも配布ファイルとして受理しません。
        bool driveFolder = IsGoogleDriveEmbeddedFolderPageUri(requested) || IsGoogleDriveEmbeddedFolderPageUri(final);
        bool html = IsHtmlContentType(response);
        string fileName = !driveFolder && !html && IsDownloadAndInstallCandidateFileName(name.Value) ? name.Value : null;
        string media = response.ContentHeaders?.ContentType?.MediaType;
        bool textMedia = media?.Contains("json", StringComparison.OrdinalIgnoreCase) == true
            || media?.StartsWith("text/", StringComparison.OrdinalIgnoreCase) == true;
        bool downloadPage = driveFolder || ShouldReadCollectionPage(requested, response, PlaylistCollectionDocumentKind.Download)
            || (fileName == null && textMedia);
        string finalKey = new UriBuilder(final) { Fragment = string.Empty }.Uri.AbsoluteUri;
        // HTMLや配布ページの確認クエリを保ち、ファイルを示す転送後の共有サービスURIだけを同じIDへまとめます。
        bool finalPage = driveFolder || html || ShouldResolveSharedDownloadPageBeforeFileName(final, response);
        bool useFileKey = !finalPage
            && (!IsSharedDownloadPageResolutionCandidate(final) || (!textMedia && media != null)
                || (!name.FromRequest && fileName != null));
        string key = useFileKey ? CreatePlaylistUrlDownloadKey(final) : finalKey;
        bool stableName = !name.FromRequest && (name.Disposition != null || name.Location != null || key == finalKey);
        return new(key, fileName, downloadPage, !finalPage && (fileName != null || !stableName),
            stableName, name.Disposition, name.Location);
    }

    /// <summary>宣言長の検査を済ませた収集用文書を受け取り、実受信量が上限を超えた場合は本文を返しません。</summary>
    internal Task<string> ReadCollectionPageAsync(AppHttpResponse response, PlaylistUrlAcquisitionOptionsSnapshot options, CancellationToken token)
        => ReadTextWithLimitAsync(response, response.ContentHeaders?.ContentType?.CharSet,
            options.MaxPageSizeBytes, options.IdleTimeout, token);

    /// <summary>保存した管理入力の先頭を調べ、文書になり得る本文だけを読みます。</summary>
    internal static string ReadCollectionFilePage(string path, string charset)
    {
        try
        {
            using FileStream source = File.OpenRead(path);
            Span<byte> prefix = stackalloc byte[4];
            int prefixLength = source.ReadAtLeast(prefix, prefix.Length, false);
            (Encoding bomEncoding, int preambleLength) = PlaylistHtmlDocument.GetBom(prefix[..prefixLength]);
            Encoding encoding = bomEncoding ?? PlaylistHtmlDocument.GetEncoding(charset) ?? Encoding.UTF8;
            return MayReadCollectionFileDocument(source, encoding, preambleLength)
                ? PlaylistHtmlDocument.DecodeDownloadDocument(File.ReadAllBytes(path), charset)
                : null;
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
        return reader.Peek() is '<' or '{' or '[' or '/';
    }

    /// <summary>実体を独立の一時領域に保存します。長い配布名は拡張子を保つ短い物理名で保存し、実効名は検査側で保持します。</summary>
    /// <remarks>上限・無受信・途中回収は手動URL取得と同じ境界で扱います。</remarks>
    internal async Task<string> SaveCollectionFileAsync(AppHttpResponse response, string fileName,
        long limit, TimeSpan idleTimeout, CancellationToken token, Action<long> received)
    {
        try
        {
            string physicalName = fileName.Length > SevenZipArchiveExtractor.MaximumWindowsFileNameLength
                ? "download" + Path.GetExtension(fileName)
                : fileName;
            string path = Path.Combine(_downloadGateway.GetTemporaryDirectory(), physicalName);
            if (await TryCopyStreamToFileWithLimitAsync(response, path, limit,
                idleTimeout, token, received).ConfigureAwait(false))
            {
                return path;
            }
        }
        catch (IOException failure) when (failure is not CollectionContentReadException)
        {
            throw new InvalidOperationException("Playlist collection input could not be staged.", failure);
        }
        return null;
    }

    // 受信の失敗とローカル保存の故障を分けます。
    private sealed class CollectionContentReadException(IOException failure) : IOException(failure.Message, failure);
}
