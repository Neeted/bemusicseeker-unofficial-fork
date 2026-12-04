using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using Ribbit.Net;

namespace BeMusicSeeker.ViewModels;

internal sealed partial class PlaylistCollectionWorkflow
{
    private static readonly PlaylistCollectionPages EmptyDownloadPage = new(new PlaylistCollectionPage([]), null, null, null);

    private readonly Dictionary<(string Uri, bool Reopen), Task<Hop>> requests = [];
    private readonly Dictionary<Task<Hop>, string> downloadRequests = [];
    private readonly ConcurrentDictionary<(Representation Response, bool Reopen), TaskCompletionSource<Payload>> payloads = new();
    private readonly ConcurrentDictionary<string, byte> stagedFiles = new(StringComparer.OrdinalIgnoreCase);
    private int reportedInsufficientSpace;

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

    // 共有する受信結果には実受信量の判定を持たせ、保存名と宣言長の判定は要求ごとのHopに持たせます。
    private sealed record Payload(string File = null, PlaylistCollectionPages Page = null, BodyUse? ReopenFor = null,
        bool FileSizeExceeded = false, bool TransportFailed = false)
    {
        // この原本を指す検査は実行中も同じスケジューラーで管理し、別名の待ちには並列枠を使いません。
        internal Dictionary<string, Task<PlaylistCollectionArtifact>> Inspections { get; set; }
        internal Task<PlaylistCollectionArtifact> LastInspection { get; set; }
        internal HashSet<PlaylistCollectionArtifact> InspectedArchives { get; set; }
        // 別名の検査は直列で行うため、除外の有無が確定してから原本単位で一度だけ診断できます。
        internal bool InvalidChartsLogged { get; set; }
    }

    private sealed record Hop(Uri ResponseUri, string FileName, bool DownloadPage, bool IsStableName, Task<Payload> Content,
        Rejection Rejection = Rejection.NoCandidate, bool DeclaredFileSizeExceeded = false)
    {
        internal static Hop Rejected(Rejection reason) => new(null, null, false, false, null, reason);
    }

    private Task<Hop> GetHop(Uri uri, Offer offer, Target target, bool reopen)
    {
        (string AbsoluteUri, bool reopen) key = (uri.AbsoluteUri, reopen);
        if (!requests.TryGetValue(key, out Task<Hop> result))
        {
            if (StopSearching(target)) { return Task.FromResult<Hop>(null); }
            result = StartWork(work => FetchHopAsync(uri, offer, target.Md5, work));
            requests.Add(key, result);
        }
        if (selected != null && offer.Kind == PlaylistCollectionDocumentKind.Download)
        {
            downloadRequests.TryAdd(result, offer.Source);
        }
        return result;
    }

    private async Task<Hop> FetchHopAsync(Uri uri, Offer offer, string md5, WorkAdmission.Work work)
    {
        TaskCompletionSource<Payload> owner = null;
        bool driveFolderRequest = PlaylistUrlAcquisitionWorkflow.IsGoogleDriveEmbeddedFolderPageUri(uri);
        bool folderRedirectRejected = false;
        string lastHost = uri.IdnHost;
        string responseHost = null;
        Activity activity = null;
        void EndActivity()
        {
            activity?.Dispose();
            activity = null;
        }
        work.PauseActivity = EndActivity;
        bool CanSendTo(Uri destination)
        {
            if (token.IsCancellationRequested) { return false; }
            if (PlaylistUrlAcquisitionWorkflow.IsGoogleDriveFolderLink(destination)
                && (!driveFolderRequest || !PlaylistUrlAcquisitionWorkflow.IsGoogleDriveEmbeddedFolderPageUri(destination)))
            {
                // フォルダ一覧への送信は、正規化済みの明示一覧から始まった枝だけに許可します。
                folderRedirectRejected = true;
                return false;
            }
            lastHost = destination.IdnHost;
            activity ??= BeginActivity(PlaylistCollectionStage.Download, offer.Source, uri.Host + uri.AbsolutePath);
            return true;
        }

        Rejection RecordFailure(Exception failure)
            => RecordCandidateFailure(md5, offer.Source, work.LastSentHost ?? responseHost ?? lastHost,
                failure: failure);
        Payload payload;
        Hop hop;
        try
        {
            token.ThrowIfCancellationRequested();
            AppHttpResponse response;
            try { response = await transfer.OpenCollectionResponseAsync(uri, options, CanSendTo, token, work).ConfigureAwait(false); }
            catch (OperationCanceledException failure) when (selected != null
                && PlaylistUrlAcquisitionWorkflow.IsCollectionTransportCancellation(failure, token))
            {
                return null;
            }
            if (response == null)
            {
                if (folderRedirectRejected) { return Hop.Rejected(Rejection.NoCandidate); }
                return work.WasStopped ? Hop.Rejected(Rejection.Unavailable) : null;
            }
            using (var scope = new CollectionResponseScope(response))
            {
                try
                {
                    Uri final = response.ResponseUri;
                    responseHost = GetHttpHost(final);
                    if (responseHost == null)
                    {
                        transfer.LogDownload("playlist_collection unsupported_response_uri source=" + uri.Host);
                        return Hop.Rejected(Rejection.UnsupportedScheme);
                    }
                    if (driveFolderRequest ? !PlaylistUrlAcquisitionWorkflow.IsGoogleDriveEmbeddedFolderPageUri(final)
                        : PlaylistUrlAcquisitionWorkflow.IsGoogleDriveFolderLink(final))
                    {
                        // 用途が異なる応答を共有すると、同じ実体を指す通常ミラーで保存できなくなります。
                        return Hop.Rejected(Rejection.NoCandidate);
                    }
                    if ((int)response.StatusCode >= 400)
                    {
                        Rejection reason = RecordCandidateFailure(md5, offer.Source, responseHost, response.StatusCode);
                        return reason == Rejection.NoCandidate ? null : Hop.Rejected(reason);
                    }

                    PlaylistUrlAcquisitionWorkflow.CollectionResponseInfo info = PlaylistUrlAcquisitionWorkflow.DescribeCollectionResponse(uri, response);
                    bool document = offer.Kind != PlaylistCollectionDocumentKind.Download;
                    bool readPage = document || info.DownloadPage;
                    long? length = response.ContentLength;
                    bool pageAllowed = !(length > options.MaxPageSizeBytes);
                    bool declaredFileSizeExceeded = length > options.MaxFileSizeBytes;
                    bool canStage = info.MayHaveFile && length != 0 && !declaredFileSizeExceeded;
                    string acceptedName = info.DownloadPage ? null : info.FileName;
                    hop = new Hop(final, acceptedName, info.DownloadPage, info.StableName, null, DeclaredFileSizeExceeded: declaredFileSizeExceeded);
                    if (readPage ? !pageAllowed : !canStage || acceptedName == null)
                    {
                        // 名前・型または宣言長で拒否した入口の結果は、その要求にだけ対応します。
                        BodyUse? later = readPage && canStage && acceptedName != null ? BodyUse.Download
                            : !readPage && pageAllowed ? BodyUse.Document : null;
                        transfer.LogDownload("playlist_collection unsupported_response host=" + final.Host);
                        return hop with { Content = Task.FromResult(new Payload(ReopenFor: later)) };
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
                        payload = new Payload(Page: await ParseResponsePageAsync(final, text).ConfigureAwait(false));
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
            RecordFailure(failure);
            return Hop.Rejected(Rejection.UnsupportedScheme);
        }
        catch (OperationCanceledException failure) when (selected != null && token.IsCancellationRequested
            && failure.CancellationToken == token && failure.InnerException == null)
        {
            // 読取りや保存が探索の取消で止まった応答は引渡し対象に入りません。
            return null;
        }
        catch (Exception failure) when (IsCandidateFailure(failure))
        {
            Rejection reason = RecordFailure(failure);
            // 別の入口が既に同じ応答を待っていても、受信の失敗を共有します。
            if (reason == Rejection.Unavailable) { owner?.TrySetResult(new Payload(TransportFailed: true)); }
            return reason == Rejection.NoCandidate ? null : Hop.Rejected(reason);
        }
        finally
        {
            owner?.TrySetResult(null);
            EndActivity();
        }
    }

    private async Task<Payload> ReceiveFileAsync(AppHttpResponse response, PlaylistUrlAcquisitionWorkflow.CollectionResponseInfo info, bool readPage, bool pageAllowed, Activity activity)
    {
        long? length = response.BodyLength;
        long limit = readPage ? options.MaxPageSizeBytes : options.MaxFileSizeBytes;
        long fileSize = 0;
        string path = await transfer.SaveCollectionFileAsync(response, info.FileName ?? Guid.NewGuid().ToString("N"), limit, options.IdleTimeout, token,
            received => { fileSize = received; activity?.ReportBytes(received, length); }).ConfigureAwait(false);
        if (path == null)
        {
            transfer.LogDownload((readPage ? "playlist_collection page_blocked host=" : "playlist_collection blocked_size_limit host=")
                + response.ResponseUri.Host);
            BodyUse? later = readPage && limit < options.MaxFileSizeBytes ? BodyUse.Download
                : !readPage && pageAllowed && limit < options.MaxPageSizeBytes ? BodyUse.Document : null;
            // 打切り時は受信上限を1バイト超えたことまで分かります。
            return new Payload(ReopenFor: later, FileSizeExceeded: limit >= options.MaxFileSizeBytes);
        }
        stagedFiles.TryAdd(path, 0);
        // 導入が単体譜面を移動する前に、小さい実体の文書用途を確定します。
        string text = pageAllowed && fileSize <= options.MaxPageSizeBytes
            ? PlaylistUrlAcquisitionWorkflow.ReadCollectionFilePage(path, response.ContentHeaders?.ContentType?.CharSet) : null;
        bool fileSizeExceeded = fileSize > options.MaxFileSizeBytes;
        if (fileSizeExceeded)
        {
            stagedFiles.TryRemove(path, out _);
            await transfer.ReclaimStagedFilesAsync([path]).ConfigureAwait(false);
            path = null;
        }
        PlaylistCollectionPages page;
        try { page = await ParseResponsePageAsync(response.ResponseUri, text).ConfigureAwait(false); }
        catch (OperationCanceledException failure) when (selected != null && path != null && IsCancellation(failure, token))
        {
            // 利用者取消でも完読済み実体を最終受付へ渡せるようにします。終了要求は最終受付で判定します。
            page = null;
        }
        return new Payload(path, page, FileSizeExceeded: fileSizeExceeded);
    }

    private async Task<PlaylistCollectionPages> ParseResponsePageAsync(Uri uri, string text)
    {
        if (text == null) { return null; }
        if (string.IsNullOrWhiteSpace(text)) { return EmptyDownloadPage; }
        if (PlaylistCollectionJson.Parse(text) is { } json)
        {
            return PlaylistUrlAcquisitionWorkflow.ParseCollectionJsonPages(uri, json);
        }
        if (PlaylistHtmlDocument.StartsLikeJson(text)) { return EmptyDownloadPage; }

        PlaylistCollectionPage page = await transfer.ParseDownloadHtmlPageAsync(uri, text, token).ConfigureAwait(false);
        return page == null ? EmptyDownloadPage : new PlaylistCollectionPages(page, null, null, null);
    }

    // 同じ書庫形式は名前が異なっても一度検査します。単体譜面は実効名で検査します。
    private static string GetInspectionKey(Hop hop) =>
        ChartFileKindResolver.IsSupportedChartFilePath(hop.FileName) ? hop.FileName : Path.GetExtension(hop.FileName);

    private Task<PlaylistCollectionArtifact> GetInspection(Payload payload, Hop hop, string source, bool additional = false)
    {
        string key = GetInspectionKey(hop);
        payload.Inspections ??= new(StringComparer.OrdinalIgnoreCase);
        if (payload.Inspections.TryGetValue(key, out Task<PlaylistCollectionArtifact> existing)) { return existing; }
        Task<PlaylistCollectionArtifact> inspection = additional
            ? InspectPayloadAsync(payload, hop, source)
            : StartWork(_ => InspectPayloadAsync(payload, hop, source));
        payload.Inspections.Add(key, inspection);
        payload.LastInspection = inspection;
        return inspection;
    }

    // 正常に完読した配布物だけを対象にし、終了した探索の待ち手にも依存しません。
    private async Task<IReadOnlyCollection<PlaylistCollectionArtifact>> InspectAcquiredPackagesAsync()
    {
        var byPayload = new Dictionary<Payload, List<(Hop Hop, string Source)>>(ReferenceEqualityComparer.Instance);
        foreach ((Task<Hop> request, string source) in downloadRequests)
        {
            if (!request.IsCompletedSuccessfully || request.Result is not { FileName: not null, Content.IsCompletedSuccessfully: true } hop
                || hop.Content.Result is not { File: not null } payload) { continue; }
            if (!byPayload.TryGetValue(payload, out List<(Hop Hop, string Source)> aliases))
            {
                byPayload.Add(payload, aliases = []);
            }
            aliases.Add((hop, source));
        }

        var artifacts = new HashSet<PlaylistCollectionArtifact>(ReferenceEqualityComparer.Instance);
        foreach ((Payload payload, List<(Hop Hop, string Source)> aliases) in byPayload)
        {
            shutdownToken.ThrowIfCancellationRequested();
            foreach ((Hop hop, string source) in aliases.Where(alias => !ChartFileKindResolver.IsSupportedChartFilePath(alias.Hop.FileName)))
            {
                PlaylistCollectionArtifact artifact = await GetInspection(payload, hop, source, additional: true).ConfigureAwait(false);
                if (artifact != null) { artifacts.Add(artifact); }
            }
            // 開けた書庫は内容で拒否した場合も、同じバイト列を単体譜面の別名から最終受付へ渡さない。
            if (payload.InspectedArchives?.Any(artifact => artifact.HasOpenedArchiveEntries) == true) { continue; }
            foreach ((Hop hop, string source) in aliases.Where(alias => ChartFileKindResolver.IsSupportedChartFilePath(alias.Hop.FileName)))
            {
                PlaylistCollectionArtifact artifact = await GetInspection(payload, hop, source, additional: true).ConfigureAwait(false);
                if (artifact == null) { continue; }
                artifacts.Add(artifact);
                break;
            }
        }
        return artifacts;
    }

    private async Task<PlaylistCollectionArtifact> InspectPayloadAsync(Payload payload, Hop hop, string source)
    {
        // 保存を終えた自動収集の原本は、利用者取消後も同じ検査を合流して使います。
        CancellationToken inspectionToken = selected == null ? token : shutdownToken;
        inspectionToken.ThrowIfCancellationRequested();
        using Activity activity = BeginActivity(PlaylistCollectionStage.Estimate, source, hop.FileName);
        inspectionToken.ThrowIfCancellationRequested();
        PlaylistCollectionArtifact artifact;
        try
        {
            if (hop.IsStableName && string.Equals(Path.GetFileName(payload.File), hop.FileName, StringComparison.Ordinal))
            {
                stagedFiles.TryRemove(payload.File, out _);
                artifact = await install.InspectAsync(payload.File, inspectionToken).ConfigureAwait(false);
            }
            else
            {
                // 物理名を短縮した場合や別の実効名で参照され得る場合は、原本を借用して実効名を検査します。
                artifact = await install.InspectBorrowedAsync(payload.File, hop.FileName, inspectionToken, payload.InspectedArchives).ConfigureAwait(false);
            }
        }
        catch (ArchiveInsufficientSpaceException failure) when (selected != null)
        {
            if (Interlocked.Exchange(ref reportedInsufficientSpace, 1) == 0)
            {
                transfer.LogDownload(FormattableString.Invariant($"playlist_collection insufficient_disk_space {FormatDownloadForLog(hop)} required_bytes={failure.RequiredBytes} available_bytes={failure.AvailableBytes}"));
            }
            throw;
        }

        if (artifact is { ExcludedChartCount: > 0 } && !payload.InvalidChartsLogged)
        {
            payload.InvalidChartsLogged = true;
            string archivePaths = artifact.ExcludedArchiveChartPaths.Count == 0 ? string.Empty
                : " archive_paths=" + string.Join(" | ", artifact.ExcludedArchiveChartPaths.Select(PlaylistUrlAcquisitionWorkflow.SanitizeDownloadLogValue));
            transfer.LogDownload("playlist_collection invalid_chart_excluded " + FormatDownloadForLog(hop)
                + " count=" + artifact.ExcludedChartCount + archivePaths);
        }
        bool firstInspection = artifact?.InspectedArchiveFormat == null || (payload.InspectedArchives ??= []).Add(artifact);
        if (artifact?.Packages.Count > 0) { return artifact; }
        if (firstInspection)
        {
            transfer.LogDownload("playlist_collection no_inspectable_input " + FormatDownloadForLog(hop)
                + " reason=" + (artifact?.EmptyReason ?? PlaylistCollectionEmptyReason.NoReadableCharts));
        }
        return null;
    }

    private static string FormatDownloadForLog(Hop hop)
    {
        string uri = hop.ResponseUri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped);
        return "url=" + uri + " file=" + PlaylistUrlAcquisitionWorkflow.SanitizeDownloadLogValue(hop.FileName);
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
