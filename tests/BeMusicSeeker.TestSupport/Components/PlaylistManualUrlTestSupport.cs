using System.Collections.Concurrent;
using BeMusicSeeker.Models;
using BeMusicSeeker.ViewModels;
using Ribbit.Net;

namespace BeMusicSeeker.TestSupport.Components;

/// <summary>通信・保存・受付を検証するケースで、アーカイブ検査の結果だけを置き換えます。</summary>
internal sealed class ManualUrlInspectionFake(PlaylistUrlAcquisitionWorkflow transfer, Action? inspect = null) : IPlaylistManualInstallSession
{
    private readonly ConcurrentDictionary<string, byte> owned = new(StringComparer.OrdinalIgnoreCase);

    public Task<PlaylistCollectionArtifact> InspectAsync(string downloadedFilePath, CancellationToken token)
        => ReadInput(downloadedFilePath, token);

    public Task<PlaylistCollectionArtifact> InspectBorrowedAsync(string physicalPath, string effectiveFileName,
        CancellationToken token, IReadOnlyCollection<PlaylistCollectionArtifact>? previouslyOpenedArchives = null)
    {
        token.ThrowIfCancellationRequested();
        string folder = Path.Combine(Path.GetDirectoryName(physicalPath)!, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string copy = Path.Combine(folder, effectiveFileName);
        File.Copy(physicalPath, copy);
        return ReadInput(copy, token);
    }

    private Task<PlaylistCollectionArtifact> ReadInput(string path, CancellationToken token)
    {
        owned.TryAdd(path, 0);
        token.ThrowIfCancellationRequested();
        inspect?.Invoke();
        var chart = new ChartFile(ChartFileKind.Bms, "chart.bms", new string('a', 32), sha256: null,
            title: "Song", rawTitle: "Song", artist: "Artist", genre: null, folder: null, tag: null,
            levelText: null, level: null, mode: null, chartInfo: null);
        ChartPackage package = ChartPackageTestExtensions.CreatePackage([chart]);
        return Task.FromResult(new PlaylistCollectionArtifact([package], new HashSet<ChartPackage>(), 100,
            installSource: path, installSourceRoot: path));
    }

    public DroppedInstallBatchRequest CreateInstallRequest(IReadOnlyList<PlaylistManualDownload> downloads, Action<string, Exception> reportCleanupFailure)
    {
        string[] paths = [.. downloads.Select(download => download.Artifact.InstallSource)];
        foreach (string path in paths) { owned.TryRemove(path, out _); }
        return new DroppedInstallBatchRequest(paths, downloads.Select(download => download.FileName), paths,
            transfer.ReclaimStagedFile, reportCleanupFailure);
    }

    public void Dispose()
    {
        foreach (string path in owned.Keys) { transfer.ReclaimStagedFile(path); }
    }
}

/// <summary>行を作ることが目的でないテストのURL入力と、通常の取得境界を使う検証補助です。</summary>
internal static class PlaylistManualUrlTestSupport
{
    internal static Task RunSinglePlaylistUrlAsync(this PlaylistWorkspaceViewModel workspace, Uri uri)
        => workspace.RunSinglePlaylistUrlAsync(Input(uri, false));

    internal static Task RunPlaylistUrlBatchAsync(this PlaylistWorkspaceViewModel workspace, IEnumerable<Uri> uris, bool isDiffUrl)
        => workspace.RunPlaylistUrlBatchAsync([.. uris.Where(uri => uri is { IsAbsoluteUri: true }).Select(uri => Input(uri, isDiffUrl))], isDiffUrl);

    internal static PlaylistManualUrlTarget Input(Uri uri, bool diff)
        => new(uri, null, diff ? PlaylistPackageCandidateRole.Diff : PlaylistPackageCandidateRole.Body, false);

    /// <summary>応答URIと本文を、本番の収集と同じ入口へ渡して用途別のページを得ます。通信は禁止し、時計は進めないので解析期限は成立しません。</summary>
    internal static Task<PlaylistCollectionPages?> ParseCollectionPagesAsync(Uri responseUri, string text, CancellationToken cancellationToken)
        => new PlaylistUrlAcquisitionWorkflow(new NoNetworkGateway(), _ => { }, new ManualRequestTimeProvider())
            .ParseCollectionPagesAsync(responseUri, text, cancellationToken);

    /// <summary>応答の本文を本番の入口で解析し、先頭の本体リンクを返します。配布ページが得られない場合は表明に失敗します。</summary>
    internal static async Task<Uri?> FirstBodyLinkAsync(Uri uri, string page, CancellationToken cancellationToken)
    {
        PlaylistCollectionPages pages = await ParseCollectionPagesAsync(uri, page, cancellationToken).ConfigureAwait(false)
            ?? throw new AssertFailedException("応答の本文が解析されませんでした。");
        PlaylistCollectionPage download = pages.Download ?? throw new AssertFailedException("配布ページが得られませんでした。");
        return download.GetLinks(null, PlaylistPackageCandidateRole.Body).FirstOrDefault(link => link is
        { Role: PlaylistPackageCandidateRole.Body, Kind: PlaylistCollectionDocumentKind.Download })?.Uri;
    }

    /// <summary>解析だけを行うケースで、通信・保存へ触れた場合に失敗させるgatewayです。</summary>
    private sealed class NoNetworkGateway : IPlaylistUrlDownloadGateway
    {
        public Task<AppHttpResponse> OpenReadAsync(Uri uri, TimeSpan headerTimeout, CancellationToken cancellationToken) => throw Forbidden();

        public string GetTemporaryDirectory() => throw Forbidden();

        public FileStream OpenWrite(string path, FileMode mode, FileAccess access, FileShare share) => throw Forbidden();

        public bool FileExists(string path) => throw Forbidden();

        public void DeleteFile(string path) => throw Forbidden();

        private static AssertFailedException Forbidden() => new("解析だけのケースが通信または保存を使いました。");
    }

    internal static async Task<PlaylistUrlDownloadResult> DownloadCandidateAsync(this PlaylistUrlAcquisitionWorkflow transfer,
        Uri uri, CancellationToken cancellationToken = default, PlaylistUrlAcquisitionOptionsSnapshot? options = null)
    {
        PlaylistUrlDownloadResult[] results = await DownloadCandidatesAsync(transfer, [uri], cancellationToken, options).ConfigureAwait(false);
        return results[0];
    }

    internal static async Task<PlaylistUrlDownloadResult[]> DownloadCandidatesAsync(PlaylistUrlAcquisitionWorkflow transfer,
        IReadOnlyList<Uri> uris, CancellationToken cancellationToken = default, PlaylistUrlAcquisitionOptionsSnapshot? options = null)
    {
        using var inspect = new ManualUrlInspectionFake(transfer);
        var workflow = new PlaylistCollectionWorkflow(transfer, null, inspect, options ?? new(), null);
        var accepted = new HashSet<PlaylistCollectionArtifact>();
        var results = new List<PlaylistUrlDownloadResult>();
        Exception? operationFailure = null;
        try
        {
            IReadOnlyList<PlaylistManualUrlResult> downloads = await workflow.RunManualAsync(
                [.. uris.Select(uri => Input(uri, false))], cancellationToken).ConfigureAwait(false);
            foreach (PlaylistManualUrlResult result in downloads)
            {
                if (result == null) { throw new OperationCanceledException(cancellationToken); }
                if (result.Download is not { } download)
                {
                    results.Add(new(result.Kind, IsUnsupportedScheme: result.UnsupportedScheme));
                }
                else if (accepted.Add(download.Artifact))
                {
                    DroppedInstallBatchRequest request = inspect.CreateInstallRequest([download], (_, _) => { });
                    results.Add(new(result.Kind, request.Paths.Single()));
                }
                else { results.Add(new(PlaylistUrlDownloadResultKind.Duplicate)); }
            }
        }
        catch (Exception failure)
        {
            operationFailure = failure;
            throw;
        }
        finally
        {
            try { await workflow.ReclaimManualStagingAsync().ConfigureAwait(false); }
            catch (Exception cleanupFailure) when (operationFailure != null)
            {
                throw new AggregateException(operationFailure, cleanupFailure);
            }
        }
        return [.. results];
    }
}

internal sealed record PlaylistUrlDownloadResult(PlaylistUrlDownloadResultKind Kind, string FilePath = "", bool IsUnsupportedScheme = false);
