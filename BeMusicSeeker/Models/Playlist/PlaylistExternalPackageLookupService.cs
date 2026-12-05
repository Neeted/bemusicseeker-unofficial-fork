using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Ribbit.Net;

namespace BeMusicSeeker.Models;

/// <summary>
/// 外部 API 検索用の HTTP 取得境界です。
/// テストではライブ API に依存せず JSON 解析と優先順だけを確認できるようにします。
/// </summary>
internal interface IPlaylistExternalPackageLookupHttpClient
{
    /// <summary>
    /// 指定 URI のレスポンス本文を文字列として取得します。
    /// </summary>
    /// <param name="uri">取得先 URI。</param>
    /// <param name="cancellationToken">取得を中断するためのトークン。</param>
    /// <param name="canRequest">最初と転送先を含む、各HTTP送信の許可条件。</param>
    /// <param name="collectionRequest">実通信を操作単位の送信受付に参加させる文脈。</param>
    /// <returns>レスポンス本文。送信不可で応答がなければnull。</returns>
    Task<string> GetStringAsync(Uri uri, CancellationToken cancellationToken, Func<Uri, bool> canRequest = null,
        CollectionHttpRequestContext collectionRequest = null);
}

/// <summary>
/// <see cref="AppHttpClient"/> を外部パッケージ検索用 HTTP 境界として使うアダプタです。
/// </summary>
internal sealed class AppPlaylistExternalPackageLookupHttpClient : IPlaylistExternalPackageLookupHttpClient
{
    private readonly AppHttpClient httpClient;

    /// <summary>
    /// 共有 HTTP クライアントを使って初期化します。
    /// </summary>
    internal AppPlaylistExternalPackageLookupHttpClient()
        : this(AppHttpClient.SharedCollection)
    {
    }

    /// <summary>
    /// 指定した HTTP クライアントを使って初期化します。
    /// </summary>
    /// <param name="httpClient">レスポンス本文の取得に使う HTTP クライアント。</param>
    internal AppPlaylistExternalPackageLookupHttpClient(AppHttpClient httpClient)
    {
        this.httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    /// <inheritdoc />
    /// <remarks>送信から本文の読取り完了まで、クライアント生成時の既定期限を使います。</remarks>
    /// <exception cref="InvalidDataException">宣言長または展開後の本文が 2 MiB を超えます。</exception>
    /// <exception cref="TaskCanceledException">要求期限を超えた場合。内部例外は <see cref="TimeoutException"/> です。</exception>
    public async Task<string> GetStringAsync(Uri uri, CancellationToken cancellationToken, Func<Uri, bool> canRequest = null,
        CollectionHttpRequestContext collectionRequest = null)
    {
        const int maxMetadataBytes = 2 * 1024 * 1024;
        AppHttpResponse response = await httpClient.OpenCollectionReadAsync(uri, Timeout.InfiniteTimeSpan, canRequest, cancellationToken,
            collectionRequest, useMetadataDeadline: true, omitQueryFromDiagnostics: PlaylistExternalPackageLookupService.IsBmsSearchQueryUri(uri)).ConfigureAwait(false);
        if (response == null) { return null; }

        Exception readFailure = null;
        try
        {
            if (response.ContentLength > maxMetadataBytes)
            {
                throw new InvalidDataException("Playlist lookup metadata exceeds 2 MiB.");
            }
            CancellationToken requestToken = response.CollectionBodyToken;
            (string text, bool _) = await ExternalPlaylistContentReader.ReadAsync(
                response.ResponseStream, detectKind: false, maxMetadataBytes, maxMetadataBytes, requestToken).ConfigureAwait(false);
            requestToken.ThrowIfCancellationRequested();
            return text.TrimStart('\uFEFF');
        }
        catch (Exception failure)
        {
            response.RecordCollectionReadFailure(failure,
                canceledByCaller: failure is OperationCanceledException && cancellationToken.IsCancellationRequested);
            readFailure = failure;
            if (failure is OperationCanceledException && response.CollectionDeadlineExceeded)
            {
                readFailure = new TaskCanceledException("Playlist lookup request timed out.",
                    new TimeoutException("The request timed out.", failure), response.CollectionBodyToken);
                throw readFailure;
            }
            throw;
        }
        finally
        {
            try { response.Dispose(); }
            catch (Exception cleanupFailure)
            {
                const string message = "Playlist lookup response could not be released.";
                throw readFailure == null
                    ? new AggregateException(message, cleanupFailure)
                    : new AggregateException(message, readFailure, cleanupFailure);
            }
        }
    }
}

/// <summary>
/// 外部取得元から得た配布候補を表します。
/// </summary>
internal sealed class PlaylistExternalPackageLookupResult
{
    /// <summary>
    /// 検索結果を作成します。
    /// </summary>
    /// <param name="downloadUri">配布物または配布ページを示す HTTP(S) の候補 URL。</param>
    /// <param name="role">取得元で示された候補の役割。</param>
    /// <param name="includedMd5s">取得元が示した同梱譜面の MD5。未提供の場合は空。</param>
    internal PlaylistExternalPackageLookupResult(Uri downloadUri,
        PlaylistPackageCandidateRole role = PlaylistPackageCandidateRole.Package, IReadOnlyList<string> includedMd5s = null)
    {
        DownloadUri = downloadUri ?? throw new ArgumentNullException(nameof(downloadUri));
        Role = role;
        IncludedMd5s = includedMd5s == null ? [] : Array.AsReadOnly(includedMd5s.ToArray());
    }

    /// <summary>
    /// 配布物または配布ページを示す HTTP(S) の候補 URL です。
    /// </summary>
    internal Uri DownloadUri { get; }

    /// <summary>取得元で示されたパッケージ・本体・差分の役割です。</summary>
    internal PlaylistPackageCandidateRole Role { get; }

    /// <summary>取得元が示した同梱譜面の正規 MD5 です。実際の同梱内容は取得後に検査します。</summary>
    internal IReadOnlyList<string> IncludedMd5s { get; }
}

/// <summary>収集対象の譜面に対応する配布候補を、指定された取得元から取得します。</summary>
internal sealed partial class PlaylistExternalPackageLookupService
{
    private readonly IPlaylistExternalPackageLookupHttpClient lookupHttpClient;

    /// <summary>各外部取得元の応答に使うHTTP境界を指定します。</summary>
    internal PlaylistExternalPackageLookupService(IPlaylistExternalPackageLookupHttpClient lookupHttpClient)
    {
        this.lookupHttpClient = lookupHttpClient ?? throw new ArgumentNullException(nameof(lookupHttpClient));
    }

    /// <summary>アプリ共通のHTTP境界を使う候補取得サービスを構成します。</summary>
    internal static PlaylistExternalPackageLookupService CreateDefault()
        => new(new AppPlaylistExternalPackageLookupHttpClient());
}
