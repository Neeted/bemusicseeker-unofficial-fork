using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using Ribbit.Net;

namespace BeMusicSeeker.ViewModels;

internal sealed partial class PlaylistCollectionWorkflow
{
    private readonly Dictionary<(string Uri, bool Reopen), Task<Hop>> requests = [];
    private readonly ConcurrentDictionary<(Representation Response, bool Reopen), TaskCompletionSource<Payload>> payloads = new();
    private readonly ConcurrentDictionary<string, byte> stagedFiles = new(StringComparer.OrdinalIgnoreCase);

    private enum BodyUse { Download, Document }

    // 同じ要求先でもサーバーが選んだ表現が違えば別の本文です。入口由来の名前はHop側に残します。
    private sealed record Representation(string Uri, string MediaType, string Charset, long? Length, string ETag,
        DateTimeOffset? LastModified, string ContentEncoding, string DispositionName, string LocationName)
    {
        internal static Representation From(AppHttpResponse response, PlaylistUrlAcquisitionWorkflow.CollectionResponseInfo info)
        {
            MediaTypeHeaderValue type = response.ContentHeaders?.ContentType;
            return new(info.Key, type?.MediaType?.ToUpperInvariant(), type?.CharSet?.Trim('"').ToUpperInvariant(),
                response.ContentLength, response.Headers?.ETag?.ToString(), response.ContentHeaders?.LastModified,
                response.ContentHeaders?.ContentEncoding is { Count: > 0 } encodings ? string.Join(",", encodings).ToUpperInvariant() : null,
                info.DispositionName, info.LocationName);
        }
    }

    private sealed record Payload(string File = null, PlaylistCollectionPages Page = null, BodyUse? ReopenFor = null, bool BlockedBySizeLimit = false)
    {
        // この原本を指す検査は実行中も同じスケジューラーで管理し、別名の待ちには並列枠を使いません。
        internal Dictionary<string, Task<PlaylistCollectionArtifact>> Inspections { get; set; }
        internal Task<PlaylistCollectionArtifact> LastInspection { get; set; }
        internal string ChartMd5 { get; set; }
        internal HashSet<PlaylistCollectionArtifact> OpenedArchives { get; set; }
    }

    private sealed record Hop(Uri ResponseUri, string FileName, bool DownloadPage, bool IsStableName, Task<Payload> Content,
        bool UnsupportedScheme = false, bool BlockedBySizeLimit = false);

    private Task<Hop> GetHop(Uri uri, Offer offer, Target target, bool reopen)
    {
        (string AbsoluteUri, bool reopen) key = (uri.AbsoluteUri, reopen);
        if (requests.TryGetValue(key, out Task<Hop> result)) { return result; }
        if (!CanSendTo(uri) || StopSearching(target)) { return Task.FromResult<Hop>(null); }
        result = StartWork(() => FetchHopAsync(uri, offer));
        requests.Add(key, result);
        return result;
    }

    private async Task<Hop> FetchHopAsync(Uri uri, Offer offer)
    {
        TaskCompletionSource<Payload> owner = null;
        using Activity activity = BeginActivity(PlaylistCollectionStage.Download, offer.Source, uri.Host + uri.AbsolutePath);
        Uri final;
        Payload payload;
        Hop hop;
        try
        {
            token.ThrowIfCancellationRequested();
            AppHttpResponse response = await transfer.OpenCollectionResponseAsync(uri, options, CanSendTo, token).ConfigureAwait(false);
            if (response == null) { return null; }
            using (var scope = new CollectionResponseScope(response))
            {
                try
                {
                    final = response.ResponseUri;
                    if (final == null || !final.IsAbsoluteUri || !PlaylistUrlAcquisitionWorkflow.IsHttpOrHttpsUri(final))
                    {
                        transfer.LogDownload("playlist_collection unsupported_response_uri source=" + uri.Host);
                        return new Hop(final, null, false, false, null, UnsupportedScheme: true);
                    }
                    if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                    {
                        StopHost(final.IdnHost);
                        return null;
                    }
                    if ((int)response.StatusCode >= 400)
                    {
                        if (response.StatusCode != HttpStatusCode.NotFound)
                        {
                            transfer.LogDownload("playlist_collection response_failure host=" + final.Host + " status=" + (int)response.StatusCode);
                        }
                        return null;
                    }

                    PlaylistUrlAcquisitionWorkflow.CollectionResponseInfo info = PlaylistUrlAcquisitionWorkflow.DescribeCollectionResponse(uri, response);
                    bool document = offer.Kind != PlaylistCollectionDocumentKind.Download;
                    bool readPage = document || info.DownloadPage;
                    long? length = response.ContentLength;
                    bool pageAllowed = !(length > PlaylistUrlAcquisitionWorkflow.SharedDownloadPageResolverMaxBytes);
                    bool canStage = info.MayHaveFile && length != 0 && !(length > options.MaxFileSizeBytes);
                    string acceptedName = info.DownloadPage ? null : info.FileName;
                    hop = new Hop(final, acceptedName, info.DownloadPage, info.StableName, null);
                    if (readPage ? !pageAllowed : !canStage || acceptedName == null)
                    {
                        // 名前・型または宣言長で拒否した入口の結果は、その要求にだけ対応します。
                        BodyUse? later = readPage && canStage && acceptedName != null ? BodyUse.Download
                            : !readPage && pageAllowed ? BodyUse.Document : null;
                        transfer.LogDownload("playlist_collection unsupported_response host=" + final.Host);
                        return hop with
                        {
                            Content = Task.FromResult(new Payload(ReopenFor: later)),
                            BlockedBySizeLimit = readPage ? !pageAllowed : length > options.MaxFileSizeBytes
                        };
                    }

                    var key = Representation.From(response, info);
                    var promise = new TaskCompletionSource<Payload>(TaskCreationOptions.RunContinuationsAsynchronously);
                    // 未完読の共有結果だけに、成立し得る別用途の一回の受信を結びます。
                    TaskCompletionSource<Payload> shared = payloads.GetOrAdd((key, false), promise);
                    BodyUse use = readPage ? BodyUse.Document : BodyUse.Download;
                    if (shared.Task.IsCompletedSuccessfully && shared.Task.Result?.ReopenFor == use)
                    {
                        shared = payloads.GetOrAdd((key, true), promise);
                    }
                    if (!ReferenceEquals(promise, shared)) { return hop with { Content = shared.Task }; }
                    owner = promise;
                    activity?.Change(PlaylistCollectionStage.Download, info.FileName ?? final.Host + final.AbsolutePath, total: response.BodyLength);
                    token.ThrowIfCancellationRequested();
                    if (canStage)
                    {
                        payload = await ReceiveFileAsync(response, info, readPage, pageAllowed, activity).ConfigureAwait(false);
                    }
                    else
                    {
                        string text = await transfer.ReadCollectionPageAsync(response, options, token).ConfigureAwait(false);
                        payload = text == null ? new Payload(BlockedBySizeLimit: true)
                            : new Payload(Page: PlaylistUrlAcquisitionWorkflow.ParseCollectionPages(final, text, true));
                        if (text == null) { transfer.LogDownload("playlist_collection page_blocked host=" + final.Host); }
                    }
                }
                catch (Exception failure)
                {
                    scope.OperationFailure = failure;
                    throw;
                }
            }
            owner.SetResult(payload);
            return hop with { Content = owner.Task };
        }
        catch (UnsupportedCollectionRedirectException failure)
        {
            RecordCandidateFailure(failure, uri.Host, offer.Source);
            return new Hop(null, null, false, false, null, UnsupportedScheme: true);
        }
        catch (Exception failure) when (IsCandidateFailure(failure))
        {
            RecordCandidateFailure(failure, uri.Host, offer.Source);
            return null;
        }
        finally { owner?.TrySetResult(null); }
    }

    private async Task<Payload> ReceiveFileAsync(AppHttpResponse response, PlaylistUrlAcquisitionWorkflow.CollectionResponseInfo info, bool readPage, bool pageAllowed, Activity activity)
    {
        long? length = response.BodyLength;
        long limit = readPage ? PlaylistUrlAcquisitionWorkflow.SharedDownloadPageResolverMaxBytes : options.MaxFileSizeBytes;
        long fileSize = 0;
        string path = await transfer.SaveCollectionFileAsync(response, info.FileName ?? Guid.NewGuid().ToString("N"), limit, options.IdleTimeout, token,
            received => { fileSize = received; activity?.ReportBytes(received, length); }).ConfigureAwait(false);
        if (path == null)
        {
            BodyUse? later = readPage && limit < options.MaxFileSizeBytes ? BodyUse.Download
                : !readPage && pageAllowed && limit < PlaylistUrlAcquisitionWorkflow.SharedDownloadPageResolverMaxBytes ? BodyUse.Document : null;
            return new Payload(ReopenFor: later, BlockedBySizeLimit: true);
        }
        stagedFiles.TryAdd(path, 0);
        // 導入が単体譜面を移動する前に、小さい実体の文書用途を確定します。
        string text = pageAllowed && fileSize <= PlaylistUrlAcquisitionWorkflow.SharedDownloadPageResolverMaxBytes
            ? PlaylistUrlAcquisitionWorkflow.ReadCollectionFilePage(path, response.ContentHeaders?.ContentType?.CharSet, info.ReadText) : null;
        bool blockedBySize = fileSize > options.MaxFileSizeBytes;
        if (blockedBySize)
        {
            stagedFiles.TryRemove(path, out _);
            await transfer.ReclaimStagedFilesAsync([path]).ConfigureAwait(false);
            path = null;
        }
        return new Payload(path, text == null ? null : PlaylistUrlAcquisitionWorkflow.ParseCollectionPages(response.ResponseUri, text, true), BlockedBySizeLimit: blockedBySize);
    }

    private async Task<PlaylistCollectionArtifact> InspectPayloadAsync(Payload payload, Hop hop, string source)
    {
        token.ThrowIfCancellationRequested();
        using Activity activity = BeginActivity(PlaylistCollectionStage.Estimate, source, hop.FileName);
        token.ThrowIfCancellationRequested();
        PlaylistCollectionArtifact artifact;
        if (hop.IsStableName)
        {
            stagedFiles.TryRemove(payload.File, out _);
            artifact = await install.InspectAsync(payload.File, token).ConfigureAwait(false);
        }
        else
        {
            // 要求URIに依存する保存名では、次に別の形式で参照する間も同じ原本を保持します。
            if (selected != null && ChartFileKindResolver.IsSupportedChartFilePath(hop.FileName))
            {
                // 単体入力には他譜面に足す音源がありません。選択外の実MD5なら譜面用のコピーを省けます。
                if (payload.ChartMd5 == null)
                {
                    using FileStream file = File.OpenRead(payload.File);
                    payload.ChartMd5 = Convert.ToHexStringLower(await MD5.HashDataAsync(file, token).ConfigureAwait(false));
                }
                if (!selected.ContainsKey(payload.ChartMd5)) { return null; }
            }
            artifact = await install.InspectBorrowedAsync(payload.File, hop.FileName, token, payload.OpenedArchives).ConfigureAwait(false);
            if (artifact?.IsOpenedArchive == true) { (payload.OpenedArchives ??= []).Add(artifact); }
        }
        if (artifact?.Packages.Count > 0) { return artifact; }
        transfer.LogDownload("playlist_collection no_inspectable_input host=" + hop.ResponseUri.Host + " file=" + PlaylistUrlAcquisitionWorkflow.SanitizeDownloadLogValue(hop.FileName));
        return null;
    }

    // 応答の解放不良は通信失敗として扱わず、収集全体へ伝えます。
    private sealed class CollectionResponseScope(AppHttpResponse response) : IDisposable
    {
        internal Exception OperationFailure { get; set; }

        public void Dispose()
        {
            try { response.Dispose(); }
            catch (Exception failure)
            {
                const string message = "Playlist collection response could not be released.";
                throw OperationFailure == null
                    ? new AggregateException(message, failure)
                    : new AggregateException(message, OperationFailure, failure);
            }
        }
    }
}
