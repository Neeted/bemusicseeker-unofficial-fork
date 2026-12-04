using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using Ribbit.Net;
using static BeMusicSeeker.TestSupport.Components.PlaylistUrlOwnershipTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaylistUrlAcquisitionOwnershipTests
{
    /// <summary>単体の通常URLからフォルダ様URLへ転送を送らず、不正な直接入力も一覧やファイルへ変換せず、元URLを開きます。</summary>
    [TestMethod]
    [DataRow("https://drive.google.com/embeddedfolderview?id=Parent_Id", false)]
    [DataRow("https://drive.google.com/drive/folders/Parent_Id", false)]
    [DataRow("https://drive.google.com/drive/u//folders/A?id=B", false)]
    [DataRow("https://drive.google.com/drive/u//folders/A?id=B", true)]
    public async Task DriveFolder_HttpRedirectOrMalformedInputOpensTheOriginalAddress(string folder, bool direct)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var start = new Uri("https://source.invalid/distribution");
        var original = new Uri((direct ? folder : start.AbsoluteUri) + "#original");
        using var handler = new CollectionHttpHandler((uri, _) => Task.FromResult(uri == start
            ? WireRedirect(folder, HttpStatusCode.Found)
            : throw new AssertFailedException("未許可の要求 " + uri)));
        var browser = new List<Uri>();
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new() { AutoInstall = true, ScanBmsFilesOnStartup = true },
            CreateDriveHttpTransfer(files.RootDirectory, handler),
            browserSink: browser.Add, installSink: _ => throw new AssertFailedException("一覧を導入へ渡しました。"));

        await workspace.RunSinglePlaylistUrlAsync(original).WaitAsync(TestContext.CancellationToken);

        Uri[] expected = direct ? [] : [start];
        CollectionAssert.AreEqual(expected, handler.Requests.ToArray());
        Assert.AreEqual(original.AbsoluteUri, browser.Single().AbsoluteUri);
    }

    /// <summary>通常開始URLを共有しても、手動のMD5有無・依存、または自動収集で転送先の一覧を取得しません。別の明示フォルダは取得して導入します。</summary>
    [TestMethod]
    [DataRow("known-first")]
    [DataRow("unknown-first")]
    [DataRow("collection")]
    public async Task DriveFolder_HttpRedirectLeavesOnlyTheExplicitFolderEligible(string mode)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var start = new Uri("https://source.invalid/distribution");
        var folder = new Uri(DriveFolderUrl);
        var embedded = new Uri(DriveEmbeddedFolderUrl);
        var child = new Uri(DriveArchiveDownload + "Child&export=download");
        bool automatic = mode == "collection";
        using var handler = new CollectionHttpHandler((uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            _ when uri == start => WireRedirect(DriveEmbeddedFolderUrl, HttpStatusCode.Found),
            DriveEmbeddedFolderUrl => WireResponse(DriveFolderEntry("Child", "work.zip"), "text/html"),
            _ when uri == child => DriveFolderWireArchive(automatic ? "b" : "a"),
            _ => throw new AssertFailedException("未許可の要求 " + uri)
        }));
        var dialogs = new RecordingPlaylistUrlDialogService();

        if (automatic)
        {
            var install = new CollectionInstall();
            PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install,
                dialogs, () => CollectionOptions(1, "Urls"));
            await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(CollectionMd5s[0], start.AbsoluteUri),
                CollectionRow(CollectionMd5s[1], start.AbsoluteUri), CollectionRow(CollectionMd5s[1], folder.AbsoluteUri)])
                .WaitAsync(TestContext.CancellationToken);

            Assert.AreEqual(CollectionSummary(2, 0, 1, 0, 1, 0), dialogs.Messages.Single().MessageBoxText);
            Assert.AreEqual(CollectionMd5s[1], install.Applies.Single().Choices.Single().Md5);
        }
        else
        {
            var handedOff = new List<string>();
            PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
                () => new() { ManualImportConcurrency = 1 }, CreateDriveHttpTransfer(files.RootDirectory, handler),
                dialogService: dialogs, browserSink: _ => throw new AssertFailedException("一括でブラウザーを開きました。"),
                installSink: paths => { handedOff.Add(File.ReadAllText(paths.Single())); return true; });
            string md5 = CollectionMd5s[0];
            var known = new PlaylistManualUrlTarget(start, md5, PlaylistPackageCandidateRole.Body, false);
            var unknown = new PlaylistManualUrlTarget(start, null, PlaylistPackageCandidateRole.Body, false);
            var dependency = new PlaylistManualUrlTarget(start, md5, PlaylistPackageCandidateRole.Body, true);
            var explicitFolder = new PlaylistManualUrlTarget(folder, md5, PlaylistPackageCandidateRole.Body, false);
            PlaylistManualUrlTarget[] inputs = mode == "known-first" ? [known, explicitFolder, unknown, dependency]
                : [unknown, dependency, known, explicitFolder];

            await workspace.RunPlaylistUrlBatchAsync(inputs, isDiffUrl: false).WaitAsync(TestContext.CancellationToken);

            Assert.AreEqual(ManualSummary(4, 1, browser: 3), dialogs.Messages.Single().MessageBoxText);
            Assert.AreEqual("a", handedOff.Single());
        }

        CollectionAssert.AreEqual(new[] { start, embedded, child }, handler.Requests.ToArray());
    }

    /// <summary>一覧からZIPへ転送された応答の後も、同じ最終URIとヘッダーの明示ミラーでバイト列を保存し、一度だけ照合・導入します。</summary>
    [TestMethod]
    public async Task DriveFolder_HttpRedirectDoesNotConsumeTheExplicitMirrorResponse()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var mirror = new Uri(DriveExplicitMirror);
        var archive = new Uri("https://cdn.invalid/work.zip");
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        using (Stream chart = zip.CreateEntry("work.bms").Open())
        {
            chart.Write("#TITLE Work"u8);
        }
        byte[] zipBytes = output.ToArray();
        var archiveStreams = new List<MemoryStream>();
        using var handler = new CollectionHttpHandler((uri, _) =>
        {
            if (uri.AbsoluteUri == DriveEmbeddedFolderUrl || uri == mirror)
            {
                return Task.FromResult(WireRedirect(archive.AbsoluteUri, HttpStatusCode.Found));
            }
            Assert.AreEqual(archive, uri);
            var stream = new MemoryStream(zipBytes, writable: false);
            archiveStreams.Add(stream);
            return Task.FromResult(DriveFolderWireArchive(new StreamContent(stream)));
        });
        var dialogs = new RecordingPlaylistUrlDialogService();
        var install = new CollectionInstall
        {
            ObserveInput = (path, filename) =>
            {
                Assert.AreEqual("work.zip", filename);
                CollectionAssert.AreEqual(zipBytes, File.ReadAllBytes(path));
            },
            Inspect = _ => CollectionArtifact("a", installable: true)
        };
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install,
            dialogs, () => CollectionOptions(1, "Urls"));
        string md5 = CollectionMd5s[0];

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5, DriveFolderUrl), CollectionRow(md5, mirror.AbsoluteUri)])
            .WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual(DriveEmbeddedFolderUrl, handler.Requests.First().AbsoluteUri);
        Assert.IsTrue(handler.Requests.Contains(mirror));
        Assert.HasCount(1, install.Inspections);
        Assert.AreEqual(md5, install.Applies.Single().Choices.Single().Md5);
        Assert.IsTrue(archiveStreams.All(stream => !stream.CanRead));
        Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    private static HttpResponseMessage DriveFolderWireArchive(string body)
        => DriveFolderWireArchive(new StringContent(body));

    private static HttpResponseMessage DriveFolderWireArchive(HttpContent content)
    {
        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = "work.zip" };
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static PlaylistUrlAcquisitionWorkflow CreateDriveHttpTransfer(string root, CollectionHttpHandler handler)
    {
        var client = new AppHttpClient(handler, 30000, TimeProvider.System);
        var gateway = new CollectionGateway(root, (uri, _) => throw new AssertFailedException("取得を送信受付へ渡していません。" + uri),
            new AppPlaylistUrlDownloadGateway(client, client));
        return new PlaylistUrlAcquisitionWorkflow(gateway, _ => { });
    }
}
