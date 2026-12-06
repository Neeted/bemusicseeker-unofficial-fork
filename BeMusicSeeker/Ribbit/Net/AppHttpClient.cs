using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models.Utils;
using Ribbit.Logging;

namespace Ribbit.Net;

/// <summary>HTTP の非成功応答を、応答コード、転送後の URI、取得した本文と再試行の指示の有無とともに通知します。</summary>
internal sealed class AppHttpRequestException : HttpRequestException
{
    /// <summary>HTTP ステータスと応答元 URI が確定している失敗を表します。</summary>
    /// <param name="statusCode">応答の HTTP ステータス。</param>
    /// <param name="responseUri">リダイレクト後を含む応答元の URI。</param>
    internal AppHttpRequestException(HttpStatusCode statusCode, Uri responseUri)
        : base("HTTP request failed statusCode=" + (int)statusCode + " status=" + statusCode, null, statusCode)
    {
        ResponseUri = responseUri;
    }

    /// <summary>受信した非成功応答から、診断と再試行の判断に使う情報を保持します。</summary>
    /// <param name="response">破棄前の HTTP 応答。</param>
    /// <param name="responseUri">リダイレクト後を含む応答元の URI。</param>
    /// <param name="responseBody">呼出元が読み取った応答本文。</param>
    internal AppHttpRequestException(HttpResponseMessage response, Uri responseUri, string responseBody = null)
        : this(response.StatusCode, responseUri)
    {
        ResponseBody = responseBody;
        HasRetryAfter = response.Headers.NonValidated.Contains("Retry-After");
    }

    /// <summary>リダイレクト後を含む応答元の URI です。</summary>
    internal Uri ResponseUri { get; }

    /// <summary>取得を指定した非成功応答の本文です。診断用のメッセージとは別に保持します。</summary>
    internal string ResponseBody { get; }

    /// <summary>再試行するよう求める Retry-After ヘッダーが応答に含まれていたかを返します。</summary>
    internal bool HasRetryAfter { get; }
}

/// <summary>配布URLのHTTP転送がHTTP(S)以外を指定した場合の拒否です。</summary>
internal sealed class UnsupportedCollectionRedirectException() : HttpRequestException("Playlist distribution redirected to an unsupported URI scheme.");

/// <summary>
/// メタデータ付きの HTTP 応答ストリームを表します。
/// 応答メッセージとストリームの寿命をまとめて管理し、呼び出し側は <see cref="IDisposable"/> として扱えます。
/// </summary>
internal sealed class AppHttpResponse : IDisposable
{
    /// <summary>
    /// 元の要求 URI です。
    /// </summary>
    internal Uri RequestUri { get; }

    /// <summary>
    /// リダイレクト後を含む最終的な応答 URI です。
    /// </summary>
    internal Uri ResponseUri { get; }

    /// <summary>
    /// HTTP ステータスコードです。
    /// </summary>
    internal HttpStatusCode StatusCode { get; }

    /// <summary>
    /// 応答の Content-Length です。未設定時は <see langword="null"/> です。
    /// </summary>
    internal long? ContentLength { get; }

    /// <summary>本文の読み取り進捗に対応する全長です。収集で元の応答を伸張するときは実長が分かるまで未設定です。</summary>
    internal long? BodyLength { get; }

    /// <summary>
    /// HTTP レスポンスヘッダーです。
    /// </summary>
    internal HttpResponseHeaders Headers { get; }

    /// <summary>
    /// コンテンツヘッダーです。
    /// </summary>
    internal HttpContentHeaders ContentHeaders { get; }

    /// <summary>
    /// 応答本文ストリームです。
    /// </summary>
    internal Stream ResponseStream { get; }

    /// <summary>
    /// 背後に保持しているレスポンスメッセージです。
    /// </summary>
    private readonly HttpResponseMessage httpResponseMessage;

    /// <summary>
    /// 破棄済みかどうかを保持します。
    /// </summary>
    private bool disposed;

    /// <summary>
    /// HTTP 応答に基づいてハンドルを初期化します。
    /// </summary>
    /// <param name="requestUri">元の要求 URI。</param>
    /// <param name="httpResponseMessage">保持する応答メッセージ。</param>
    /// <param name="responseStream">保持する応答ストリーム。</param>
    /// <param name="finalUri">応答が要求を保持していない場合に使う、最後に送信したURI。</param>
    /// <param name="decompressing">元のヘッダーを保持し、本文だけを伸張する場合はtrue。</param>
    internal AppHttpResponse(Uri requestUri, HttpResponseMessage httpResponseMessage, Stream responseStream, Uri finalUri = null, bool decompressing = false)
    {
        if (httpResponseMessage == null)
        {
            throw new ArgumentNullException(nameof(httpResponseMessage));
        }

        RequestUri = requestUri ?? throw new ArgumentNullException(nameof(requestUri));
        ResponseUri = httpResponseMessage.RequestMessage?.RequestUri ?? finalUri ?? requestUri;
        StatusCode = httpResponseMessage.StatusCode;
        Headers = httpResponseMessage.Headers;
        ContentHeaders = httpResponseMessage.Content?.Headers;
        ContentLength = httpResponseMessage.Content?.Headers?.ContentLength;
        BodyLength = decompressing ? null : ContentLength;
        ResponseStream = responseStream ?? throw new ArgumentNullException(nameof(responseStream));
        this.httpResponseMessage = httpResponseMessage;
    }

    /// <summary>
    /// ローカルファイル読み取り用のハンドルを初期化します。
    /// </summary>
    /// <param name="fileUri">対象ファイル URI。</param>
    /// <param name="responseStream">保持するファイルストリーム。</param>
    internal AppHttpResponse(Uri fileUri, Stream responseStream)
    {
        if (responseStream == null)
        {
            throw new ArgumentNullException(nameof(responseStream));
        }
        RequestUri = fileUri ?? throw new ArgumentNullException(nameof(fileUri));
        ResponseUri = fileUri;
        StatusCode = HttpStatusCode.OK;
        Headers = null;
        ContentHeaders = null;
        ContentLength = responseStream.CanSeek ? responseStream.Length : null;
        BodyLength = ContentLength;
        ResponseStream = responseStream;
    }

    private CollectionHttpRequestContext collectionRequest;
    private AppHttpClient.RequestDeadline collectionDeadline;
    private bool collectionReadFailed;
    private bool collectionReadCanceled;

    /// <summary>収集の本文が終わるまで、実ホストの枠とメタ取得の期限を応答へ移します。</summary>
    internal void OwnCollectionRequest(CollectionHttpRequestContext request, AppHttpClient.RequestDeadline deadline)
    {
        collectionRequest = request;
        collectionDeadline = deadline;
    }

    /// <summary>メタ取得では、ヘッダーから本文へ持ち越した期限を返します。</summary>
    internal CancellationToken CollectionBodyToken => collectionDeadline?.Token ?? CancellationToken.None;

    /// <summary>メタ本文の実読取りで、呼出元の取消より先に通信期限へ達したかを返します。</summary>
    internal bool CollectionDeadlineExceeded => collectionDeadline?.TimedOut == true;

    /// <summary>ローカル処理と区別できる本文読取り境界で、通信失敗または利用者の取消を記録します。</summary>
    internal void RecordCollectionReadFailure(Exception failure, bool timedOut = false, bool canceledByCaller = false)
    {
        collectionReadFailed = !canceledByCaller && (timedOut || (failure is OperationCanceledException && CollectionDeadlineExceeded)
            || AppHttpClient.IsCollectionConnectionFailure(failure, readingBody: true));
        collectionReadCanceled = canceledByCaller || (!collectionReadFailed && failure is OperationCanceledException);
    }

    /// <summary>
    /// 保持しているストリームとレスポンスを解放します。
    /// </summary>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        try
        {
            ResponseStream?.Dispose();
        }
        finally
        {
            try { httpResponseMessage?.Dispose(); }
            finally
            {
                collectionDeadline?.Dispose();
                collectionRequest?.CompleteAndRelease(collectionReadCanceled ? null : StatusCode, collectionReadFailed);
            }
        }
    }
}

/// <summary>
/// アプリ全体で共有する同期ラッパー付き HTTP クライアントです。
/// 内部では <see cref="HttpClient"/> を使い、既存の同期呼び出し経路から段階移行しやすい API を提供します。
/// </summary>
internal sealed partial class AppHttpClient
{
    /// <summary>
    /// 既定のタイムアウト時間（ミリ秒）です。
    /// </summary>
    internal const int DefaultTimeoutMs = 30000;

    /// <summary>
    /// 既定の User-Agent 文字列です。
    /// </summary>
    private static readonly string DefaultUserAgent = BuildDefaultUserAgent();

    /// <summary>
    /// 標準設定を使う共有インスタンスです。
    /// </summary>
    internal static AppHttpClient Shared { get; } = new AppHttpClient(DefaultTimeoutMs);

    /// <summary>転送と本文の伸張を収集側で扱い、実応答のヘッダーを保持します。索引と配布物で同じ接続を再利用します。</summary>
    internal static AppHttpClient SharedCollection { get; } = new AppHttpClient(DefaultTimeoutMs, collection: true);

    /// <summary>
    /// このインスタンスが内部で使う <see cref="HttpClient"/> です。
    /// 実時間の全体期限は持たせず、期限は要求ごとの取消で <see cref="timeProvider"/> を使って計時します。
    /// </summary>
    private readonly HttpClient httpClient;

    /// <summary>期限を指定しない要求へ使う、クライアント生成時に決めた期限です。要求ごとの期限は共有状態を書き換えません。</summary>
    private readonly TimeSpan defaultTimeout;

    private readonly TimeProvider timeProvider;

    /// <summary>
    /// 本文を自前で制限する呼出し側へ、要求ごとの総期限を渡します。返した期限は呼出し側が破棄します。
    /// </summary>
    /// <param name="timeout">この要求だけの期限。省略時はクライアント生成時の既定期限です。</param>
    internal CancellationTokenSource CreateRequestDeadline(TimeSpan? timeout = null)
        => new(ResolveTimeout(timeout), timeProvider);

    /// <summary>
    /// 指定タイムアウトで HTTP クライアントを初期化します。
    /// </summary>
    /// <param name="requestTimeoutMs">期限を指定しない要求へ使う既定の期限（ミリ秒）。</param>
    /// <param name="collection">収集が転送と伸張を扱う場合はtrue。</param>
    private AppHttpClient(int requestTimeoutMs, bool collection = false)
        : this(
            new HttpClientHandler
            {
                AutomaticDecompression = collection ? DecompressionMethods.None : DecompressionMethods.GZip | DecompressionMethods.Deflate,
                AllowAutoRedirect = !collection
            },
            requestTimeoutMs,
            TimeProvider.System)
    {
    }

    /// <summary>
    /// 呼出し側が所有する handler と時計で、本番と同じ <see cref="HttpClient"/> の構成と送信・本文読取り経路を作ります。
    /// 並列テストでも共有クライアントや実時間を変更せず、要求ごとの期限を検証できます。
    /// </summary>
    /// <param name="handler">送信を担う handler。破棄は <see cref="HttpClient"/> を通じて行われます。</param>
    /// <param name="requestTimeoutMs">期限を指定しない要求へ使う既定の期限（ミリ秒）。</param>
    /// <param name="timeProvider">期限を計測する時計。</param>
    internal AppHttpClient(HttpMessageHandler handler, int requestTimeoutMs, TimeProvider timeProvider)
        : this(
            CreateHttpClient(handler ?? throw new ArgumentNullException(nameof(handler))),
            TimeSpan.FromMilliseconds(requestTimeoutMs > 0 ? requestTimeoutMs : DefaultTimeoutMs),
            timeProvider)
    {
    }

    /// <summary>
    /// 呼出し側が所有する <see cref="HttpClient"/> と時計で、同じ送信・本文読取り経路を構成します。
    /// <paramref name="httpClient"/> の <see cref="HttpClient.Timeout"/> は期限を指定しない要求の既定期限として引き継ぎ、
    /// 実時間の全体期限を残さないよう無期限へ戻します。
    /// </summary>
    /// <param name="httpClient">未使用のクライアント。破棄は呼出し側が所有します。</param>
    /// <param name="timeProvider">要求ごとの期限を計測する時計。</param>
    internal AppHttpClient(HttpClient httpClient, TimeProvider timeProvider)
        : this(
            httpClient ?? throw new ArgumentNullException(nameof(httpClient)),
            AdoptTimeout(httpClient),
            timeProvider)
    {
    }

    private AppHttpClient(HttpClient httpClient, TimeSpan defaultTimeout, TimeProvider timeProvider)
    {
        this.httpClient = httpClient;
        this.defaultTimeout = defaultTimeout;
        this.timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    /// <summary>本番と test 構成で共有する <see cref="HttpClient"/> の作成です。内部の期限は無期限にし、要求ごとの取消へ任せます。</summary>
    private static HttpClient CreateHttpClient(HttpMessageHandler handler)
    {
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", DefaultUserAgent);
        return client;
    }

    private static TimeSpan AdoptTimeout(HttpClient client)
    {
        TimeSpan timeout = client.Timeout;
        client.Timeout = Timeout.InfiniteTimeSpan;
        return timeout == Timeout.InfiniteTimeSpan ? TimeSpan.FromMilliseconds(DefaultTimeoutMs) : timeout;
    }

    private TimeSpan ResolveTimeout(TimeSpan? timeout)
    {
        TimeSpan value = timeout ?? defaultTimeout;
        if (value != Timeout.InfiniteTimeSpan && value <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "The request timeout must be positive or infinite.");
        }
        return value;
    }

    /// <summary>
    /// 指定タイムアウトを持つクライアントを生成します。
    /// </summary>
    /// <param name="requestTimeoutMs">期限を指定しない要求へ使う既定の期限（ミリ秒）。</param>
    /// <returns>指定タイムアウトで構成された <see cref="AppHttpClient"/>。</returns>
    internal static AppHttpClient Create(int requestTimeoutMs)
    {
        return new AppHttpClient(requestTimeoutMs);
    }

    /// <summary>
    /// 指定 URI のバイト列を取得します。HTTP は送信開始から本文完了まで一つの期限で読み取ります。
    /// </summary>
    /// <param name="uri">取得元 URI。</param>
    /// <returns>取得したバイト列。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> が <see langword="null"/> の場合。</exception>
    internal byte[] GetBytes(Uri uri)
    {
        if (uri == null)
        {
            throw new ArgumentNullException(nameof(uri));
        }
        if (uri.IsFile)
        {
            return LongPathFileSystem.ReadAllBytes(uri.LocalPath);
        }
        return SendAndReadResponseBytesAsync(HttpMethod.Get, uri).ConfigureAwait(false).GetAwaiter().GetResult();
    }

    /// <summary>
    /// 指定 URI の内容を文字列として取得します。
    /// </summary>
    /// <param name="uri">取得元 URI。</param>
    /// <param name="encoding">レスポンスを文字列化する文字コード。省略時は UTF-8。</param>
    /// <returns>指定文字コードで解釈した文字列。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> が <see langword="null"/> の場合。</exception>
    internal string GetString(Uri uri, Encoding encoding = null)
    {
        return DecodeStringAndTrimBom(GetBytes(uri), encoding);
    }

    /// <summary>
    /// 指定 URI の内容を、要求開始から本文完了まで一つの期限で非同期に取得します。
    /// </summary>
    /// <param name="uri">取得元 URI。</param>
    /// <param name="encoding">レスポンスを文字列化する文字コード。省略時は UTF-8。</param>
    /// <param name="cancellationToken">キャンセル用トークン。</param>
    /// <returns>指定文字コードで解釈した文字列。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> が <see langword="null"/> の場合。</exception>
    internal async Task<string> GetStringAsync(Uri uri, Encoding encoding = null, CancellationToken cancellationToken = default)
    {
        if (uri == null)
        {
            throw new ArgumentNullException(nameof(uri));
        }
        if (uri.IsFile)
        {
            byte[] bytes = await Task.Run(() => LongPathFileSystem.ReadAllBytes(uri.LocalPath), cancellationToken).ConfigureAwait(false);
            return DecodeStringAndTrimBom(bytes, encoding);
        }
        byte[] responseBytes = await SendAndReadResponseBytesAsync(HttpMethod.Get, uri, cancellationToken: cancellationToken).ConfigureAwait(false);
        return DecodeStringAndTrimBom(responseBytes, encoding);
    }

    /// <summary>
    /// 指定 URI へフォームエンコードされた POST を送信し、本文完了まで一つの期限で読み取ります。
    /// </summary>
    /// <param name="uri">送信先 URI。</param>
    /// <param name="formData">送信するフォーム値。</param>
    /// <param name="responseEncoding">レスポンスを文字列化する文字コード。省略時は UTF-8。</param>
    /// <returns>レスポンス本文。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> または <paramref name="formData"/> が <see langword="null"/> の場合。</exception>
    internal string PostForm(Uri uri, NameValueCollection formData, Encoding responseEncoding = null)
    {
        return PostFormAsync(uri, formData, responseEncoding).ConfigureAwait(false).GetAwaiter().GetResult();
    }

    /// <summary>
    /// フォーム POST を、送信開始から本文完了まで一つの期限で非同期に実行します。
    /// </summary>
    /// <param name="uri">送信先 URI。</param>
    /// <param name="formData">送信するフォーム値。</param>
    /// <param name="responseEncoding">レスポンスを文字列化する文字コード。省略時は UTF-8。</param>
    /// <param name="cancellationToken">送信と本文読み取りを中断するためのトークン。</param>
    /// <returns>レスポンス本文。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> または <paramref name="formData"/> が <see langword="null"/> の場合。</exception>
    internal async Task<string> PostFormAsync(Uri uri, NameValueCollection formData, Encoding responseEncoding = null, CancellationToken cancellationToken = default)
    {
        if (uri == null)
        {
            throw new ArgumentNullException(nameof(uri));
        }
        if (formData == null)
        {
            throw new ArgumentNullException(nameof(formData));
        }
        List<KeyValuePair<string, string>> list = [];
        foreach (string allKey in formData.AllKeys)
        {
            string[] values = formData.GetValues(allKey);
            if (values == null || values.Length == 0)
            {
                list.Add(new KeyValuePair<string, string>(allKey ?? string.Empty, string.Empty));
                continue;
            }
            foreach (string value in values)
            {
                list.Add(new KeyValuePair<string, string>(allKey ?? string.Empty, value ?? string.Empty));
            }
        }
        using var formUrlEncodedContent = new FormUrlEncodedContent(list);
        byte[] responseBytes = await SendAndReadResponseBytesAsync(HttpMethod.Post, uri, formUrlEncodedContent, cancellationToken: cancellationToken).ConfigureAwait(false);
        return DecodeStringAndTrimBom(responseBytes, responseEncoding);
    }

    /// <summary>
    /// 指定 URI へ文字列本文を POST し、本文完了まで一つの期限で読み取ります。
    /// </summary>
    /// <param name="uri">送信先 URI。</param>
    /// <param name="body">送信する本文。</param>
    /// <param name="contentType">送信時の Content-Type。</param>
    /// <param name="responseEncoding">レスポンスを文字列化する文字コード。省略時は UTF-8。</param>
    /// <param name="headers">追加するリクエストヘッダー。</param>
    /// <returns>レスポンス本文。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> または <paramref name="contentType"/> が <see langword="null"/> の場合。</exception>
    internal string PostString(Uri uri, string body, string contentType, Encoding responseEncoding = null, IDictionary<string, string> headers = null)
    {
        if (uri == null)
        {
            throw new ArgumentNullException(nameof(uri));
        }
        if (contentType == null)
        {
            throw new ArgumentNullException(nameof(contentType));
        }
        Encoding requestEncoding = ResolveContentEncoding(contentType);
        byte[] bytes = requestEncoding.GetBytes(body ?? string.Empty);
        using var byteArrayContent = new ByteArrayContent(bytes);
        byteArrayContent.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        byte[] responseBytes = SendAndReadResponseBytesAsync(HttpMethod.Post, uri, byteArrayContent, headers).ConfigureAwait(false).GetAwaiter().GetResult();
        return DecodeStringAndTrimBom(responseBytes, responseEncoding);
    }

    /// <summary>
    /// 指定ファイルを multipart/form-data で POST します。ファイル名は MIME 符号化せず UTF-8 で直接送信し、ファイル本体のバイト列を保持します。
    /// </summary>
    /// <param name="uri">送信先 URI。</param>
    /// <param name="filePath">送信するファイルパス。</param>
    /// <param name="formFieldName">multipart のフィールド名。省略時は <c>file</c>。</param>
    /// <param name="fileName">送信時のファイル名。省略時は元のファイル名。</param>
    /// <param name="additionalFormFields">追加のフォームフィールド。</param>
    /// <param name="responseEncoding">レスポンスを文字列化する文字コード。省略時は UTF-8。</param>
    /// <param name="headers">追加のリクエストヘッダー。</param>
    /// <param name="logErrorResponseBody">非成功時のレスポンス本文を例外と WARN ログへ含める場合は <see langword="true"/>。</param>
    /// <returns>レスポンス本文。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> または <paramref name="filePath"/> が <see langword="null"/> の場合。</exception>
    /// <exception cref="FileNotFoundException"><paramref name="filePath"/> が存在しない場合。</exception>
    internal string PostFile(Uri uri, string filePath, string formFieldName = "file", string fileName = null, IDictionary<string, string> additionalFormFields = null, Encoding responseEncoding = null, IDictionary<string, string> headers = null, bool logErrorResponseBody = false)
    {
        if (uri == null)
        {
            throw new ArgumentNullException(nameof(uri));
        }
        if (filePath == null)
        {
            throw new ArgumentNullException(nameof(filePath));
        }
        if (!LongPathFileSystem.FileExists(filePath))
        {
            throw new FileNotFoundException("File not found.", filePath);
        }
        if (string.IsNullOrWhiteSpace(formFieldName))
        {
            formFieldName = "file";
        }
        if (string.IsNullOrWhiteSpace(fileName))
        {
            fileName = Path.GetFileName(filePath);
        }
        using MultipartFormDataContent multipartFormDataContent = [];
        multipartFormDataContent.HeaderEncodingSelector = (_, _) => Encoding.UTF8;
        if (additionalFormFields != null)
        {
            foreach (KeyValuePair<string, string> additionalFormField in additionalFormFields)
            {
                multipartFormDataContent.Add(new StringContent(additionalFormField.Value ?? string.Empty), additionalFormField.Key ?? string.Empty);
            }
        }
        using var byteArrayContent = new ByteArrayContent(LongPathFileSystem.ReadAllBytes(filePath));
        byteArrayContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        byteArrayContent.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
        {
            Name = QuoteContentDispositionValue(formFieldName),
            FileNameStar = null
        };
        // FileName プロパティの非 ASCII 名への MIME 符号化を避け、登録先が解釈する UTF-8 の filename を送る。
        byteArrayContent.Headers.ContentDisposition.Parameters.Add(
            new NameValueHeaderValue("filename", QuoteContentDispositionValue(fileName)));
        multipartFormDataContent.Add(byteArrayContent);
        using HttpResponseMessage httpResponseMessage = Send(HttpMethod.Post, uri, multipartFormDataContent, headers, throwOnNonSuccess: false);
        byte[] responseBytes = ReadResponseBytes(httpResponseMessage);
        string responseBody = DecodeStringAndTrimBom(responseBytes, responseEncoding);
        if (!httpResponseMessage.IsSuccessStatusCode)
        {
            string formattedResponseBody = logErrorResponseBody ? FormatResponseBodyForLog(responseBody) : null;
            LogRequestFailure(HttpMethod.Post.Method, uri, httpResponseMessage, null, null, formattedResponseBody);
            throw new AppHttpRequestException(httpResponseMessage, httpResponseMessage.RequestMessage?.RequestUri ?? uri,
                logErrorResponseBody ? responseBody : null);
        }
        return responseBody;
    }

    /// <summary>
    /// 指定 URI の内容をファイルへ保存します。
    /// </summary>
    /// <param name="uri">取得元 URI。</param>
    /// <param name="destinationPath">保存先ファイルパス。</param>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> または <paramref name="destinationPath"/> が <see langword="null"/> の場合。</exception>
    internal void DownloadFile(Uri uri, string destinationPath)
    {
        if (uri == null)
        {
            throw new ArgumentNullException(nameof(uri));
        }
        if (destinationPath == null)
        {
            throw new ArgumentNullException(nameof(destinationPath));
        }
        if (uri.IsFile)
        {
            LongPathFileSystem.CopyFile(uri.LocalPath, destinationPath, overwrite: true);
            return;
        }
        using HttpResponseMessage httpResponseMessage = Send(HttpMethod.Get, uri);
        using Stream stream = httpResponseMessage.Content.ReadAsStreamAsync().ConfigureAwait(false).GetAwaiter().GetResult();
        using FileStream fileStream = LongPathFileSystem.Open(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None);
        stream.CopyTo(fileStream);
    }

    /// <summary>
    /// 指定 URI の内容をストリームとして開き、応答メタデータと一緒に返します。
    /// </summary>
    /// <param name="uri">取得元 URI。</param>
    /// <returns>応答メタデータ付きストリーム。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> が <see langword="null"/> の場合。</exception>
    internal AppHttpResponse OpenRead(Uri uri)
    {
        if (uri == null)
        {
            throw new ArgumentNullException(nameof(uri));
        }
        if (uri.IsFile)
        {
            return new AppHttpResponse(uri, LongPathFileSystem.OpenRead(uri.LocalPath));
        }
        HttpResponseMessage httpResponseMessage = Send(HttpMethod.Get, uri);
        try
        {
            Stream stream = httpResponseMessage.Content.ReadAsStreamAsync().ConfigureAwait(false).GetAwaiter().GetResult();
            return new AppHttpResponse(uri, httpResponseMessage, stream);
        }
        catch
        {
            httpResponseMessage.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 指定 URI の内容を非同期にストリームとして開き、応答メタデータと一緒に返します。
    /// 大容量ファイル取得を UI 側から中断できるよう、HTTP リクエスト開始までのキャンセルを伝播します。
    /// ヘッダー待ちにはクライアント生成時の既定期限を使い、本文読取りは期限で切りません。
    /// </summary>
    /// <param name="uri">取得元 URI。</param>
    /// <param name="cancellationToken">取得を中断するためのトークン。</param>
    /// <returns>応答メタデータ付きストリーム。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> が <see langword="null"/> の場合。</exception>
    internal Task<AppHttpResponse> OpenReadAsync(Uri uri, CancellationToken cancellationToken = default)
        => OpenReadAsync(uri, defaultTimeout, cancellationToken);

    /// <summary>
    /// 指定 URI の内容を非同期にストリームとして開き、応答メタデータと一緒に返します。
    /// ヘッダー待ちだけをこの要求の <paramref name="headerTimeout"/> で切り、本文読取りは期限で切りません。
    /// 本文まで含めた期限は、呼出し側が <paramref name="cancellationToken"/> で与えます。
    /// 期限を指定した要求と指定しない要求が同時に動いても、互いの期限や共有クライアントの設定は変わりません。
    /// </summary>
    /// <param name="uri">取得元 URI。</param>
    /// <param name="headerTimeout">応答ヘッダーを待つ期限。<see cref="Timeout.InfiniteTimeSpan"/> ではヘッダー待ちにも期限を付けません。</param>
    /// <param name="cancellationToken">取得を中断するためのトークン。</param>
    /// <returns>応答メタデータ付きストリーム。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> が <see langword="null"/> の場合。</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="headerTimeout"/> が正でも無期限でもない場合。</exception>
    /// <exception cref="TaskCanceledException">ヘッダー待ちの期限を超えた場合。<see cref="TimeoutException"/> を内部例外に持ちます。</exception>
    internal async Task<AppHttpResponse> OpenReadAsync(Uri uri, TimeSpan headerTimeout, CancellationToken cancellationToken)
    {
        if (uri == null)
        {
            throw new ArgumentNullException(nameof(uri));
        }
        TimeSpan timeout = ResolveTimeout(headerTimeout);
        cancellationToken.ThrowIfCancellationRequested();
        if (uri.IsFile)
        {
            return new AppHttpResponse(uri, LongPathFileSystem.OpenRead(uri.LocalPath));
        }
        HttpResponseMessage httpResponseMessage;
        using (var deadline = new RequestDeadline(timeProvider, timeout, cancellationToken))
        {
            httpResponseMessage = await SendAsync(HttpMethod.Get, uri, null, null, deadline).ConfigureAwait(false);
        }
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Stream stream = await httpResponseMessage.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            return new AppHttpResponse(uri, httpResponseMessage, stream);
        }
        catch
        {
            httpResponseMessage.Dispose();
            throw;
        }
    }

    /// <summary>自動転送なしの接続でHTTP(S)を開き、各実送信の直前に許可を調べます。</summary>
    /// <param name="uri">元の要求URI。</param>
    /// <param name="headerTimeout">最終応答ヘッダーまでの期限。転送を重ねた場合は各送信区間の合計に適用し、送信枠の待ちは数えません。</param>
    /// <param name="canRequest">最初と転送先の送信を許可するか判定する関数。</param>
    /// <param name="cancellationToken">利用者または操作責任者の取消。</param>
    /// <param name="collectionRequest">操作内の送信枠と実通信の結果を所有する文脈。</param>
    /// <param name="useMetadataDeadline">クライアントの既定期限を、送信区間の合計としてヘッダーからメタ本文の完了まで共有する場合は真。</param>
    /// <param name="omitQueryFromDiagnostics">HTTP診断に記録するURIからクエリを除く場合は真。実際の送信URIは変更しません。</param>
    /// <returns>最終応答。送信不可・許容外の転送では <see langword="null"/>。</returns>
    internal async Task<AppHttpResponse> OpenCollectionReadAsync(Uri uri, TimeSpan headerTimeout,
        Func<Uri, bool> canRequest, CancellationToken cancellationToken, CollectionHttpRequestContext collectionRequest = null,
        bool useMetadataDeadline = false, bool omitQueryFromDiagnostics = false)
    {
        const int maxRedirects = 50;
        Uri current = uri;
        // 期限は送信区間にだけ進めます。枠待ちと送信可否の判定の間は止めたままにします。
        RequestDeadline deadline = new(timeProvider, useMetadataDeadline ? defaultTimeout : ResolveTimeout(headerTimeout), cancellationToken, running: false);
        try
        {
            for (int redirects = 0; ; redirects++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsCollectionTransportUri(current)) { return null; }

                bool acquired = collectionRequest == null
                    || await collectionRequest.AcquireAsync(current).ConfigureAwait(false);
                if (!acquired) { return null; }

                HttpStatusCode? status = null;
                bool transportFailure = false;
                bool transferred = false;
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (canRequest?.Invoke(current) == false) { return null; }
                    Uri diagnosticUri = omitQueryFromDiagnostics ? new UriBuilder(current) { Query = string.Empty }.Uri : current;
                    deadline.Resume();

                    HttpResponseMessage response;
                    try
                    {
                        response = await SendAsync(HttpMethod.Get, current, null, CollectionHeaders, deadline, throwOnNonSuccess: false,
                            collectionRequest: collectionRequest, diagnosticUri: diagnosticUri).ConfigureAwait(false);
                        if (response == null) { return null; }
                    }
                    catch (Exception failure)
                    {
                        transportFailure = !cancellationToken.IsCancellationRequested
                            && (failure is OperationCanceledException && deadline.TimedOut || IsCollectionConnectionFailure(failure));
                        throw;
                    }

                    if (response.IsSuccessStatusCode)
                    {
                        try
                        {
                            CancellationToken bodyToken = useMetadataDeadline ? deadline.Token : cancellationToken;
                            bodyToken.ThrowIfCancellationRequested();
                            Stream stream = await response.Content.ReadAsStreamAsync(bodyToken).ConfigureAwait(false);
                            // 自動伸張で失われる元の宣言長・符号化を保ち、最外層だけを本文の読取り時に伸張します。
                            Stream body = response.Content.Headers.ContentEncoding.LastOrDefault()?.ToLowerInvariant() switch
                            {
                                "gzip" => new GZipStream(stream, CompressionMode.Decompress, leaveOpen: true),
                                "deflate" => new CollectionDeflateStream(stream),
                                _ => stream
                            };
                            var result = new AppHttpResponse(uri, response, body, current, decompressing: body != stream);
                            result.OwnCollectionRequest(collectionRequest, useMetadataDeadline ? deadline : null);
                            if (useMetadataDeadline) { deadline = null; }
                            transferred = true;
                            return result;
                        }
                        catch (Exception failure)
                        {
                            transportFailure = !cancellationToken.IsCancellationRequested
                                && (useMetadataDeadline && failure is OperationCanceledException && deadline.TimedOut
                                    || IsCollectionConnectionFailure(failure, readingBody: true));
                            if (!transportFailure && failure is not OperationCanceledException) { status = response.StatusCode; }
                            ReleaseCollectionResponse(response, failure);
                            throw;
                        }
                    }

                    Uri actualUri = response.RequestMessage?.RequestUri ?? current;
                    if (IsCollectionRedirect(response.StatusCode) && response.Headers.Location is Uri location)
                    {
                        bool resolved = Uri.TryCreate(actualUri, location, out Uri target);
                        bool unsupported = resolved && !IsCollectionTransportUri(target);
                        bool canFollow = redirects < maxRedirects && resolved && !unsupported
                            && (actualUri.Scheme != Uri.UriSchemeHttps || target.Scheme == Uri.UriSchemeHttps);
                        if (!canFollow) { LogRequestFailure("GET", diagnosticUri, response, "collection_redirect_rejected", null); }
                        UnsupportedCollectionRedirectException rejected = unsupported ? new UnsupportedCollectionRedirectException() : null;
                        ReleaseCollectionResponse(response, rejected);
                        status = response.StatusCode;
                        if (rejected != null) { throw rejected; }
                        if (!canFollow) { return null; }
                        deadline.Pause();
                        current = target;
                        continue;
                    }

                    // 非成功では本文を読まないため、応答解放中も新規送信が停止を観測できるよう先に結果を確定します。
                    var failureResult = new AppHttpRequestException(response, actualUri);
                    try
                    {
                        collectionRequest?.RecordResult(response.StatusCode);
                        LogRequestFailure("GET", diagnosticUri, response, null, null);
                    }
                    catch (Exception failure)
                    {
                        ReleaseCollectionResponse(response, failure);
                        throw;
                    }
                    ReleaseCollectionResponse(response, failureResult);
                    throw failureResult;
                }
                finally
                {
                    if (!transferred) { collectionRequest?.CompleteAndRelease(status, transportFailure); }
                }
            }
        }
        catch (OperationCanceledException failure) when (deadline?.TimedOut == true && failure.InnerException is not TimeoutException)
        {
            throw new TaskCanceledException("Playlist collection request timed out.", new TimeoutException("The request timed out.", failure), deadline.Token);
        }
        finally { deadline?.Dispose(); }
    }

    /// <summary>送受信境界で取得した例外が接続障害を示すか判定します。本文ではソケット・HTTP実装の読取りI/Oも対象です。</summary>
    internal static bool IsCollectionConnectionFailure(Exception failure, bool readingBody = false)
        => failure switch
        {
            HttpRequestException { StatusCode: null } request => IsCollectionConnectionError(request.HttpRequestError)
                || FindSocketFailure(request.InnerException) != null,
            HttpIOException body => IsCollectionConnectionError(body.HttpRequestError),
            SocketException => true,
            IOException => readingBody,
            _ => false
        };

    /// <summary>受信時のI/O例外で包まれた場合も、元のソケット障害を取得します。</summary>
    internal static SocketException FindSocketFailure(Exception failure)
    {
        for (Exception cause = failure; cause != null; cause = cause.InnerException)
        {
            if (cause is SocketException socketFailure) { return socketFailure; }
        }
        return null;
    }

    private static bool IsCollectionConnectionError(HttpRequestError error)
        => error is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError
            or HttpRequestError.SecureConnectionError or HttpRequestError.ResponseEnded;

    private static readonly Dictionary<string, string> CollectionHeaders = new() { ["Accept-Encoding"] = "gzip, deflate" };

    private static bool IsCollectionTransportUri(Uri uri)
        => uri is { IsAbsoluteUri: true, Scheme: "http" or "https" };

    private static bool IsCollectionRedirect(HttpStatusCode status)
        => (int)status is 300 or 301 or 302 or 303 or 307 or 308;

    private static void ReleaseCollectionResponse(HttpResponseMessage response, Exception operationFailure = null)
    {
        try { response.Dispose(); }
        catch (Exception cleanupFailure)
        {
            const string message = "Playlist collection HTTP response could not be released.";
            throw operationFailure == null
                ? new AggregateException(message, cleanupFailure)
                : new AggregateException(message, operationFailure, cleanupFailure);
        }
    }

    /// <summary>
    /// リクエストを送信し、成功レスポンスだけを返します。
    /// </summary>
    /// <param name="method">HTTP メソッド。</param>
    /// <param name="uri">送信先 URI。</param>
    /// <param name="content">送信本文。</param>
    /// <param name="headers">追加のリクエストヘッダー。</param>
    /// <param name="throwOnNonSuccess"><see langword="true"/> の場合は非成功レスポンスを例外化します。</param>
    /// <returns>レスポンス。既定では成功レスポンスのみ返します。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="method"/> または <paramref name="uri"/> が <see langword="null"/> の場合。</exception>
    private HttpResponseMessage Send(HttpMethod method, Uri uri, HttpContent content = null, IDictionary<string, string> headers = null, bool throwOnNonSuccess = true)
    {
        // ヘッダー待ちだけを既定期限で切り、同期呼出しの本文読取りは従来どおり期限で切りません。
        using var deadline = new RequestDeadline(timeProvider, defaultTimeout, CancellationToken.None);
        return SendAsync(method, uri, content, headers, deadline, throwOnNonSuccess).ConfigureAwait(false).GetAwaiter().GetResult();
    }

    /// <summary>
    /// リクエストを非同期送信し、成功レスポンスだけを返します。
    /// </summary>
    /// <param name="method">HTTP メソッド。</param>
    /// <param name="uri">送信先 URI。</param>
    /// <param name="content">送信本文。</param>
    /// <param name="headers">追加のリクエストヘッダー。</param>
    /// <param name="deadline">この要求の期限と呼出し元の取消を結んだ送信取消。期限だけで取り消された場合は <see cref="TimeoutException"/> を内部例外に持つ <see cref="TaskCanceledException"/> にします。</param>
    /// <param name="throwOnNonSuccess"><see langword="true"/> の場合は非成功レスポンスを例外化します。</param>
    /// <param name="collectionRequest">収集の送信直前の停止と実送信時刻を確定する文脈。</param>
    /// <returns>レスポンス。送信直前の停止で見送った場合は <see langword="null"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="method"/> または <paramref name="uri"/> が <see langword="null"/> の場合。</exception>
    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri uri, HttpContent content, IDictionary<string, string> headers,
        RequestDeadline deadline, bool throwOnNonSuccess = true, CollectionHttpRequestContext collectionRequest = null, Uri diagnosticUri = null)
    {
        if (method == null)
        {
            throw new ArgumentNullException(nameof(method));
        }
        if (uri == null)
        {
            throw new ArgumentNullException(nameof(uri));
        }
        diagnosticUri ??= uri;
        using var httpRequestMessage = new HttpRequestMessage(method, uri);
        httpRequestMessage.Content = content;
        if (headers != null)
        {
            foreach (KeyValuePair<string, string> header in headers)
            {
                httpRequestMessage.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }
        HttpResponseMessage httpResponseMessage;
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            // 枠を得た後の停止も、実送信の直前に反映します。
            if (collectionRequest?.TryStart(deadline.Token) == false) { return null; }
            httpResponseMessage = await httpClient.SendAsync(httpRequestMessage, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (deadline.TimedOut)
        {
            // HttpClient.Timeout が作る例外と同じ形にし、利用者取消と区別できるようにする。
            var timeout = new TaskCanceledException(
                "The request was canceled due to the configured request timeout of " + deadline.Timeout.TotalSeconds + " seconds elapsing.",
                new TimeoutException("The request timed out.", ex),
                deadline.Token);
            LogRequestFailure(method.Method, diagnosticUri, null, "timeout", timeout);
            throw timeout;
        }
        catch (TaskCanceledException ex)
        {
            LogRequestFailure(method.Method, diagnosticUri, null, "timeout_or_canceled", ex);
            throw;
        }
        catch (HttpRequestException ex)
        {
            LogRequestFailure(method.Method, diagnosticUri, null, "http_request_exception", ex);
            throw;
        }
        catch (Exception ex)
        {
            LogRequestFailure(method.Method, diagnosticUri, null, "unexpected_exception", ex);
            throw;
        }
        if (!httpResponseMessage.IsSuccessStatusCode)
        {
            if (throwOnNonSuccess)
            {
                LogRequestFailure(method.Method, diagnosticUri, httpResponseMessage, null, null);
                var failure = new AppHttpRequestException(httpResponseMessage, httpResponseMessage.RequestMessage?.RequestUri ?? uri);
                httpResponseMessage.Dispose();
                throw failure;
            }
            return httpResponseMessage;
        }
        LogRequestSuccess(method.Method, diagnosticUri, httpResponseMessage);
        return httpResponseMessage;
    }

    /// <summary>
    /// バッファリングする HTTP 要求の期限と応答の寿命を、本文読み取りの実完了まで所有します。
    /// </summary>
    private async Task<byte[]> SendAndReadResponseBytesAsync(
        HttpMethod method,
        Uri uri,
        HttpContent content = null,
        IDictionary<string, string> headers = null,
        CancellationToken cancellationToken = default)
    {
        // 時計も期限も要求単位で所有し、ヘッダー待ちと同じ取消しを本文の実 I/O まで維持する。
        using var deadline = new RequestDeadline(timeProvider, defaultTimeout, cancellationToken);
        using HttpResponseMessage response = await SendAsync(method, uri, content, headers, deadline).ConfigureAwait(false);
        return await ReadResponseBytesAsync(response, deadline.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// レスポンス本文をバイト列として読み取ります。
    /// </summary>
    /// <param name="httpResponseMessage">読み取り対象のレスポンス。</param>
    /// <returns>レスポンス本文のバイト列。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="httpResponseMessage"/> が <see langword="null"/> の場合。</exception>
    private static byte[] ReadResponseBytes(HttpResponseMessage httpResponseMessage)
    {
        if (httpResponseMessage == null)
        {
            throw new ArgumentNullException(nameof(httpResponseMessage));
        }
        if (httpResponseMessage.Content == null)
        {
            return [];
        }
        return httpResponseMessage.Content.ReadAsByteArrayAsync().ConfigureAwait(false).GetAwaiter().GetResult();
    }

    /// <summary>
    /// レスポンス本文をキャンセル可能な非同期読み取りでバイト列として取得します。
    /// ResponseHeadersRead 経路では本文読み取りが別段階になるため、外部 API 呼び出しのキャンセルをここでも反映します。
    /// </summary>
    /// <param name="httpResponseMessage">読み取り対象のレスポンス。</param>
    /// <param name="cancellationToken">本文読み取りを中断するためのトークン。</param>
    /// <returns>レスポンス本文のバイト列。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="httpResponseMessage"/> が <see langword="null"/> の場合。</exception>
    private static async Task<byte[]> ReadResponseBytesAsync(HttpResponseMessage httpResponseMessage, CancellationToken cancellationToken)
    {
        if (httpResponseMessage == null)
        {
            throw new ArgumentNullException(nameof(httpResponseMessage));
        }
        if (httpResponseMessage.Content == null)
        {
            return [];
        }
        using Stream responseStream = await httpResponseMessage.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var memoryStream = new MemoryStream();
        byte[] buffer = new byte[81920];
        int count;
        while ((count = await responseStream.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await memoryStream.WriteAsync(buffer, 0, count, cancellationToken).ConfigureAwait(false);
        }
        return memoryStream.ToArray();
    }

    /// <summary>
    /// 一つの要求だけの期限を、クライアントが持つ時計で計時し、呼出し元の取消と結びます。
    /// 共有クライアントの設定を書き換えず、同時に動く要求の期限へ影響しません。
    /// </summary>
    /// <remarks>
    /// 収集の転送では、期限を送信区間の合計にだけ適用します。<see cref="Pause"/> と <see cref="Resume"/> で枠待ちを区間の外へ出し、
    /// 区間ごとに残りの期限で計時を作り直します。<see cref="Token"/> は計時中の区間のものなので、区間をまたいで保持しません。
    /// </remarks>
    internal sealed class RequestDeadline : IDisposable
    {
        private readonly TimeProvider timeProvider;
        private readonly CancellationToken caller;
        private TimeSpan remaining;
        private long segmentStart;
        private CancellationTokenSource timer;
        private CancellationTokenSource linked;

        /// <summary>指定した時計の期限を、呼出元の取消と結びます。</summary>
        /// <param name="timeProvider">期限を計る時計。</param>
        /// <param name="timeout">送信区間の合計に適用する期限。</param>
        /// <param name="caller">呼出元の取消。</param>
        /// <param name="running">真なら直ちに計時します。偽なら <see cref="Resume"/> まで計時せず、<see cref="Token"/> は呼出元の取消だけを表します。</param>
        internal RequestDeadline(TimeProvider timeProvider, TimeSpan timeout, CancellationToken caller, bool running = true)
        {
            this.timeProvider = timeProvider;
            Timeout = timeout;
            this.caller = caller;
            remaining = timeout;
            if (running) { Resume(); }
        }

        /// <summary>この要求の期限です。</summary>
        internal TimeSpan Timeout { get; }

        /// <summary>計時中は期限と呼出し元の取消のどちらでも、停止中は呼出し元の取消だけで取り消されるトークンです。</summary>
        internal CancellationToken Token => linked?.Token ?? caller;

        /// <summary>呼出し元の取消ではなく、期限だけで取り消された場合に真です。</summary>
        internal bool TimedOut => timer?.IsCancellationRequested == true && !caller.IsCancellationRequested;

        /// <summary>残りの期限で送信区間の計時を始めます。計時中は何もしません。</summary>
        internal void Resume()
        {
            if (timer != null) { return; }
            timer = new CancellationTokenSource(remaining, timeProvider);
            linked = CancellationTokenSource.CreateLinkedTokenSource(caller, timer.Token);
            segmentStart = timeProvider.GetTimestamp();
        }

        /// <summary>計時を止め、送信区間に使った時間を期限から引きます。以後の待ちは期限に数えません。</summary>
        internal void Pause()
        {
            if (timer == null) { return; }
            if (remaining != System.Threading.Timeout.InfiniteTimeSpan)
            {
                remaining -= timeProvider.GetElapsedTime(segmentStart);
                if (remaining < TimeSpan.Zero) { remaining = TimeSpan.Zero; }
            }
            Release();
        }

        private void Release()
        {
            linked.Dispose();
            timer.Dispose();
            linked = null;
            timer = null;
        }

        public void Dispose()
        {
            if (timer != null) { Release(); }
        }
    }

    /// <summary>
    /// 未指定時に UTF-8 を返すよう文字コードを正規化します。
    /// </summary>
    /// <param name="encoding">利用したい文字コード。</param>
    /// <returns>有効な文字コード。</returns>
    private static Encoding ResolveEncoding(Encoding encoding)
    {
        return encoding ?? Encoding.UTF8;
    }

    /// <summary>
    /// バイト列を文字列化し、先頭の UTF-8 BOM を吸収します。
    /// 旧 <see cref="WebClient.DownloadString(Uri)"/> は BOM 付きの JSON/Text をそのまま扱えていたため、
    /// HttpClient 置き換え後も同等の互換性を保てるよう AppHttpClient 全体で先頭 BOM を除去します。
    /// </summary>
    /// <param name="bytes">文字列化するバイト列。</param>
    /// <param name="encoding">利用する文字コード。未指定時は UTF-8。</param>
    /// <returns>先頭 BOM を除去した文字列。</returns>
    private static string DecodeStringAndTrimBom(byte[] bytes, Encoding encoding)
    {
        string decoded = ResolveEncoding(encoding).GetString(bytes ?? []);
        if (!string.IsNullOrEmpty(decoded) && decoded[0] == '\uFEFF')
        {
            return decoded.Substring(1);
        }
        return decoded;
    }

    /// <summary>
    /// Content-Disposition 用の値を quoted-string へ正規化します。
    /// </summary>
    /// <param name="value">ヘッダーへ設定したい値。</param>
    /// <returns>quoted-string に変換した値。</returns>
    private static string QuoteContentDispositionValue(string value)
    {
        string normalizedValue = value ?? string.Empty;
        return "\"" + normalizedValue.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    /// <summary>
    /// ログ出力用にレスポンス本文を 1 行へ整形します。
    /// </summary>
    /// <param name="responseBody">整形対象の本文。</param>
    /// <returns>1 行に正規化されたログ用本文。空文字列相当なら <see langword="null"/>。</returns>
    private static string FormatResponseBodyForLog(string responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
        {
            return null;
        }
        string singleLineBody = responseBody.Trim().Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\\n");
        const int maxLogLength = 2048;
        if (singleLineBody.Length > maxLogLength)
        {
            return singleLineBody.Substring(0, maxLogLength) + "...(truncated)";
        }
        return singleLineBody;
    }

    /// <summary>
    /// Content-Type 文字列から本文送信時の文字コードを解決します。
    /// </summary>
    /// <param name="contentType">送信時の Content-Type。</param>
    /// <returns>本文送信に使う文字コード。</returns>
    private static Encoding ResolveContentEncoding(string contentType)
    {
        try
        {
            string charSet = MediaTypeHeaderValue.Parse(contentType)?.CharSet;
            if (!string.IsNullOrWhiteSpace(charSet))
            {
                return Encoding.GetEncoding(charSet.Trim('"'));
            }
        }
        catch
        {
        }
        return Encoding.UTF8;
    }

    /// <summary>
    /// 既定の User-Agent を構築します。
    /// </summary>
    /// <returns>アプリ名とバージョンを含む User-Agent。</returns>
    private static string BuildDefaultUserAgent()
    {
        try
        {
            Version version = Assembly.GetEntryAssembly()?.GetName()?.Version ?? Assembly.GetExecutingAssembly()?.GetName()?.Version;
            if (version != null)
            {
                return "BeMusicSeeker/" + version;
            }
        }
        catch
        {
        }
        return "BeMusicSeeker/unknown";
    }

    /// <summary>
    /// 成功した HTTP 応答を INFO ログへ出力します。
    /// </summary>
    /// <param name="method">HTTP メソッド。</param>
    /// <param name="uri">対象 URI。</param>
    /// <param name="httpResponseMessage">成功レスポンス。</param>
    private static void LogRequestSuccess(string method, Uri uri, HttpResponseMessage httpResponseMessage)
    {
        try
        {
            if (httpResponseMessage != null)
            {
                NLogWrapper.FileLogger?.Info("http_request_succeeded method=" + method + " url=" + uri + " statusCode=" + (int)httpResponseMessage.StatusCode + " status=" + httpResponseMessage.StatusCode);
            }
            else
            {
                NLogWrapper.FileLogger?.Info("http_request_succeeded method=" + method + " url=" + uri);
            }
        }
        catch
        {
        }
    }

    /// <summary>
    /// 失敗した HTTP 応答または送信例外を WARN ログへ出力します。
    /// </summary>
    /// <param name="method">HTTP メソッド。</param>
    /// <param name="uri">対象 URI。</param>
    /// <param name="httpResponseMessage">失敗レスポンス。例外送出前の送信失敗時は <see langword="null"/>。</param>
    /// <param name="reason">任意の失敗理由。</param>
    /// <param name="exception">送信時例外。</param>
    /// <param name="responseBody">レスポンス本文のログ出力用文字列。</param>
    private static void LogRequestFailure(string method, Uri uri, HttpResponseMessage httpResponseMessage, string reason, Exception exception, string responseBody = null)
    {
        try
        {
            string message = "http_request_failed method=" + method + " url=" + uri;
            if (httpResponseMessage != null)
            {
                message = message + " statusCode=" + (int)httpResponseMessage.StatusCode + " status=" + httpResponseMessage.StatusCode;
            }
            if (!string.IsNullOrWhiteSpace(reason))
            {
                message = message + " reason=" + reason;
            }
            if (!string.IsNullOrWhiteSpace(responseBody))
            {
                message = message + " responseBody=" + responseBody;
            }
            if (exception != null)
            {
                NLogWrapper.FileLogger?.Warn(exception, message);
            }
            else
            {
                NLogWrapper.FileLogger?.Warn(message);
            }
        }
        catch
        {
        }
    }
}
