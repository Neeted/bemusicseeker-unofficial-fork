using System.Net;
using System.Windows;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Components.PlaylistUrlOwnershipTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaylistUrlAcquisitionOwnershipTests
{
    /// <summary>未取得のMD5ごとに、別行と別取得元の結果を集めて最も優先する理由を一つだけ表示します。404と文書上限だけの対象は候補なしです。</summary>
    [TestMethod]
    public async Task CollectionResults_ReportsOneReasonPerMd5AcrossSources()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], b = CollectionMd5s[1], c = CollectionMd5s[2], d = CollectionMd5s[3], e = CollectionMd5s[4];
        var lookup = new CollectionLookupHttp((uri, _) =>
        {
            if (uri.AbsolutePath.EndsWith(a, StringComparison.Ordinal) || uri.AbsolutePath.EndsWith(b, StringComparison.Ordinal))
            {
                throw new HttpRequestException("index offline", null, HttpStatusCode.BadGateway);
            }
            if (uri.AbsolutePath.EndsWith(d, StringComparison.Ordinal))
            {
                return Task.FromResult("""{"downloadURL":"ftp://files.invalid/index.zip"}""");
            }
            throw new HttpRequestException("index missing", null, HttpStatusCode.NotFound);
        });
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri.AbsolutePath switch
        {
            "/large.zip" => CollectionResponse(uri, new string('a', 17)),
            "/wrong.zip" => CollectionResponse(uri, "f"),
            "/limited" => CollectionTextResponse(uri, new string('a', 513), "text/html"),
            "/not-found.zip" => throw new HttpRequestException("file missing", null, HttpStatusCode.NotFound),
            _ => throw new AssertFailedException("配布候補でないURLを要求しました。")
        }));
        var dialogs = new RecordingPlaylistUrlDialogService();
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => new()
        {
            CollectionConcurrency = 1,
            EnabledCollectionSources = ["Urls", "GingerRush"],
            MaxFileSizeBytes = 16,
            MaxPageSizeBytes = 512
        }, lookup);
        await workspace.RunPlaylistExternalPackageLookupAsync(
            [CollectionRow(a, "https://files.invalid/large.zip"), CollectionRow(b, "https://files.invalid/wrong.zip"),
             CollectionRow(c, "https://files.invalid/wrong.zip"), CollectionRow(c, "ftp://files.invalid/second.zip"),
             CollectionRow(d), CollectionRow(e, "https://files.invalid/limited"), CollectionRow(e, "https://files.invalid/not-found.zip")])
            .WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual(CollectionSummary(5, 0, 0, 0, 5, 0, reasons: (1, 1, 1, 1, 1)), dialogs.Messages.Single().MessageBoxText);
        Assert.AreEqual(MessageBoxImage.Warning, dialogs.Messages.Single().Icon);
        Assert.HasCount(5, lookup.Requests);
        CollectionAssert.AreEqual(new[] { "/large.zip", "/wrong.zip", "/limited", "/not-found.zip" }, gateway.Requests.Select(entry => entry.Uri.AbsolutePath).ToArray());
        Assert.IsTrue(install.Disposed);
        Assert.IsEmpty(Directory.EnumerateFiles(files.RootDirectory, "*.zip", SearchOption.AllDirectories));
    }

    /// <summary>明示配布URLの未対応方式を表示し、別作品、別MD5、別の役割、無関係なHTMLリンクとURL欠落を数えません。</summary>
    [TestMethod]
    [DataRow("row", true)]
    [DataRow("table", true)]
    [DataRow("other-table-md5", false)]
    [DataRow("other-table-role", false)]
    [DataRow("manifest", true)]
    [DataRow("other-manifest-role", false)]
    [DataRow("other-work", false)]
    [DataRow("unrelated-link", false)]
    [DataRow("absent", false)]
    public async Task CollectionResults_OnlyCountsUnsupportedDistributionUrls(string source, bool unsupported)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        const string address = "ftp://files.invalid/package.zip";
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri.AbsolutePath switch
        {
            "/author" => CollectionTextResponse(uri, """<meta name="bmstable" content="/header">""", "text/html"),
            "/header" => CollectionTextResponse(uri, """{"data_url":"/data"}""", "application/json"),
            "/data" => CollectionTextResponse(uri,
                $$"""[{"md5":"{{(source == "other-table-md5" ? CollectionMd5s[1] : md5)}}","{{(source == "other-table-role" ? "url_diff" : "url")}}":"{{address}}"}]""", "application/json"),
            "/entry/17" => CollectionTextResponse(uri, source == "other-work"
                ? """{"bms":{"number":18,"exhibition":{"alias":"entry"},"downloadLinks":[{"type":"CORE","downloadURL":"ftp://files.invalid/other.zip"}]}}"""
                : """<a href="bndlr://manifest/bms?url=https%3A%2F%2Fvenue.bmssearch.net%2Fentry%2F17%2Fmanifest">配布</a>""",
                source == "other-work" ? "application/json" : "text/html"),
            "/entry/17/manifest" => CollectionTextResponse(uri,
                $$"""{"version":1,"resources":[{"type":"{{(source == "other-manifest-role" ? "diff" : "core")}}","url":"{{address}}"}]}""", "application/json"),
            "/article" => CollectionTextResponse(uri, """<a href="ftp://files.invalid/package.zip">連絡先</a>""", "text/html"),
            _ => throw new AssertFailedException("配布候補でないURLを要求しました。")
        }));
        string? url = source switch
        {
            "row" => address,
            "table" or "other-table-md5" or "other-table-role" => "https://files.invalid/author",
            "manifest" or "other-manifest-role" or "other-work" => "https://venue.bmssearch.net/entry/17",
            "unrelated-link" => "https://files.invalid/article",
            _ => null
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));
        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5, url)]).WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual(CollectionSummary(1, 0, 0, 0, 1, 0, reasons: unsupported ? (0, 0, 0, 0, 1) : (1, 0, 0, 0, 0)),
            dialogs.Messages.Single().MessageBoxText);
        Assert.IsTrue(install.Disposed);
        Assert.IsEmpty(install.Inspections);
    }

    /// <summary>五種類の成果のいずれか一件を成功に使い、独立した回収故障があっても同じ判定と確定件数を表示します。</summary>
    [TestMethod]
    [DataRow("none", false)]
    [DataRow("none", true)]
    [DataRow("owned", true)]
    [DataRow("installed", true)]
    [DataRow("pending", true)]
    [DataRow("extra-installed", true)]
    [DataRow("extra-pending", true)]
    public async Task CollectionResults_UsesOnlyConfirmedOutcomesForSuccess(string outcome, bool cleanupFault)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], extra = CollectionMd5s[1];
        bool owned = outcome == "owned", installed = outcome == "installed", pending = outcome == "pending";
        bool extraInstalled = outcome == "extra-installed", extraPending = outcome == "extra-pending";
        var cleanup = new IOException("test collection recovery");
        var install = new CollectionInstall
        {
            Owned = owned ? [a] : [],
            Apply = (_, _, _) => Task.FromResult(CollectionInstallResult(owned: installed ? [a] : [], pending: pending ? [a] : [])
                with
            { Failure = outcome == "none" ? new IOException("test reported install failure") : null }),
            ApplyAcquired = _ => CollectionInstallResult() with
            {
                NewlyOwnedPackageMd5s = extraInstalled ? new HashSet<string> { extra } : new HashSet<string>(),
                PendingPackageMd5s = extraPending ? new HashSet<string> { extra } : new HashSet<string>()
            },
            DisposeFailure = cleanupFault ? cleanup : null
        };
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) =>
            Task.FromResult(CollectionResponse(uri, extraInstalled || extraPending ? "b" : "a")));
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(a, "https://files.invalid/music.zip")]);
        if (cleanupFault)
        {
            Assert.AreSame(cleanup, await Assert.ThrowsExactlyAsync<IOException>(() => operation.WaitAsync(TestContext.CancellationToken)));
        }
        else { await operation.WaitAsync(TestContext.CancellationToken); }

        Assert.AreEqual(CollectionSummary(1, owned ? 1 : 0, installed ? 1 : 0, pending ? 1 : 0, extraInstalled || extraPending ? 1 : 0, 0,
            extraInstalled ? 1 : 0, extraPending ? 1 : 0, reasons: (0, 0, 0, 1, 0), installFailed: outcome == "none"), dialogs.Messages.Single().MessageBoxText);
        Assert.AreEqual(outcome == "none" ? MessageBoxImage.Warning : MessageBoxImage.Information, dialogs.Messages.Single().Icon);
        Assert.IsTrue(install.Disposed);
        Assert.IsEmpty(Directory.EnumerateFiles(files.RootDirectory, "*.zip", SearchOption.AllDirectories));
    }

    /// <summary>確定した結果が候補なしの未取得だけでも、回収故障では未取得の警告要約を一度表示し、元の故障を返します。</summary>
    [TestMethod]
    public async Task CollectionResults_ShowsConfirmedMissingDespiteCleanupFailure()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var cleanup = new IOException("test collection recovery");
        var install = new CollectionInstall { DisposeFailure = cleanup };
        var gateway = new CollectionGateway(files.RootDirectory, (_, _) => throw new AssertFailedException("配布候補なしで通信しました。"));
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(CollectionMd5s[0])]);

        Assert.AreSame(cleanup, await Assert.ThrowsExactlyAsync<IOException>(() => operation.WaitAsync(TestContext.CancellationToken)));
        Assert.IsTrue(install.Disposed);
        Assert.IsEmpty(gateway.Requests);
        Assert.HasCount(1, dialogs.Messages);
        Assert.AreEqual(CollectionSummary(1, 0, 0, 0, 1, 0, reasons: (1, 0, 0, 0, 0)), dialogs.Messages.Single().MessageBoxText);
        Assert.AreEqual(MessageBoxImage.Warning, dialogs.Messages.Single().Icon);
    }

    /// <summary>最終URIへ合流した別入口の両方に、受信担当の通信失敗を渡します。手動一括でも同じ受信を一回で終え、両件を失敗と数えます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionResults_SharesTransportFailureWithBothEntrances(bool manual)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var joined = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reader = new FailingSharedCollectionBody(release.Task);
        using var waiter = new UnreadSharedCollectionBody(joined);
        Uri first = new("https://files.invalid/first.zip"), second = new("https://files.invalid/second.zip");
        Uri final = new("https://cdn.invalid/object");
        var gateway = new CollectionGateway(files.RootDirectory, async (uri, token) =>
        {
            if (uri == second) { await reader.Started.Task.WaitAsync(token); }
            return CollectionResponse(uri, uri == first ? reader : waiter, final, mediaType: "application/octet-stream");
        });
        var dialogs = new RecordingPlaylistUrlDialogService();
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = manual
            ? CreateWorkspace(databaseScope, action => action(), () => new() { ManualImportConcurrency = 2 },
                new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }),
                installSink: _ => throw new AssertFailedException("取得失敗の実体を導入へ渡しました。"), dialogService: dialogs)
            : CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(2, "Urls"));
        Task operation = manual ? workspace.RunPlaylistUrlBatchAsync(new[] { first, second }, isDiffUrl: false)
            : workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(CollectionMd5s[0], first.AbsoluteUri),
                CollectionRow(CollectionMd5s[1], second.AbsoluteUri)]);
        try
        {
            await AwaitCollectionSignalAsync(joined.Task, operation, "collection.shared-failure-waiter");
            Assert.IsFalse(operation.IsCompleted);
            release.SetResult();
            await operation.WaitAsync(TestContext.CancellationToken);
        }
        finally
        {
            release.TrySetResult();
            await operation;
            await workspace.WaitForPlaylistUrlIdleAsync();
        }

        Assert.AreEqual(manual ? ManualSummary(2, 0, failed: 2) : CollectionSummary(2, 0, 0, 0, 2, 0, reasons: (0, 0, 2, 0, 0)),
            dialogs.Messages.Single().MessageBoxText);
        Assert.AreEqual(MessageBoxImage.Warning, dialogs.Messages.Single().Icon);
        Assert.AreEqual(1, gateway.Writes);
        Assert.IsTrue(manual || install.Disposed);
        Assert.IsEmpty(Directory.EnumerateFiles(files.RootDirectory, "*.zip", SearchOption.AllDirectories));
    }

    private sealed class FailingSharedCollectionBody(Task release) : MemoryStream
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await release.WaitAsync(cancellationToken);
            throw new IOException("test response read failed");
        }
    }

    private sealed class UnreadSharedCollectionBody(TaskCompletionSource joined) : MemoryStream
    {
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => throw new AssertFailedException("同じ応答の待機側が本文を受信しました。");

        protected override void Dispose(bool disposing)
        {
            if (disposing) { joined.TrySetResult(); }
            base.Dispose(disposing);
        }
    }
}
