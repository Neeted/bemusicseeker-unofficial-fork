using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using System.Text;
using System.Windows;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;
using Ribbit.Net;
using static BeMusicSeeker.TestSupport.Components.PlaylistUrlOwnershipTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaylistUrlAcquisitionOwnershipTests
{
    private static readonly string[] CollectionMd5s = [.. "abcdef".Select(value => new string(value, 32))];

    /// <summary>表の有効MD5を優先し、空または無効なMD5を解決済み譜面の有効MD5で補完します。重複行のURLの組を選択順に保ちます。確認辞退は通信と導入を開始しません。</summary>
    [TestMethod]
    public async Task CollectionSelection_SnapshotsRowPairsAndConfirmsBeforeSideEffects()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], b = CollectionMd5s[1], c = CollectionMd5s[2];
        object[] rows =
        [
            CollectionRow(a.ToUpperInvariant(), "https://origin.invalid/body-A.zip", "https://origin.invalid/diff-A.zip", b),
            new PlaylistDetailSourceRow(LoadEntryWithTrailingLfInMd5("https://origin.invalid/body-B.zip"), CollectionChart(b)).CreateViewRow(),
            CollectionRow(a, "https://origin.invalid/body-2.zip", "https://origin.invalid/diff-2.zip"),
            CollectionRow(string.Empty, "https://origin.invalid/body-C.zip", resolved: c),
            CollectionRow(BMSTableEntry.DUMMY_MD5_FOR_EMPTY_FOLDER, "https://origin.invalid/empty.zip"),
            CollectionChart(a),
            CollectionRow(string.Empty),
            new PlaylistDetailSourceRow(LoadEntryWithTrailingLfInMd5(), null).CreateViewRow()
        ];
        (List<PlaylistCollectionTarget>? targets, int _) = PlaylistContextMenuTargetResolver.BuildPlaylistCollectionTargets(rows);
        CollectionAssert.AreEqual(new[] { a, b, c }, targets.Select(target => target.Md5).ToArray());
        CollectionAssert.AreEqual(new[]
        {
            ("https://origin.invalid/body-A.zip", "https://origin.invalid/diff-A.zip"),
            ("https://origin.invalid/body-2.zip", "https://origin.invalid/diff-2.zip")
        }, targets[0].Rows.Select(row => (row.Body.AbsoluteUri, row.Diff.AbsoluteUri)).ToArray());

        int openedSessions = 0;
        var gateway = new CollectionGateway(files.RootDirectory, (_, _) => throw new AssertFailedException("確認前に通信しました。"));
        var dialogs = new RecordingPlaylistUrlDialogService { ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel) };
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            optionsProvider: () => CollectionOptions(1, "Urls"),
            acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }),
            dialogService: dialogs, collectionInstall: _ => { openedSessions++; throw new AssertFailedException(); });
        await workspace.RunPlaylistExternalPackageLookupAsync(rows).WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual(1, dialogs.Confirmations.Count);
        Assert.AreEqual(string.Format(Resources.Confirm_SelectedPlaylistExternalPackageLookup,
            3, Resources.Playlist_acquisition_scope_selected_rows) + Environment.NewLine
            + string.Format(Resources.Msg_PlaylistCollectionExcludedRows, 2), dialogs.Confirmations[0].MessageBoxText);
        Assert.IsTrue(string.IsNullOrEmpty(dialogs.Confirmations[0].WarningMessageBoxText));
        Assert.IsEmpty(dialogs.Messages);
        Assert.IsEmpty(gateway.Requests);
        Assert.AreEqual(0, openedSessions);
    }

    /// <summary>Gingerの同梱情報は実MD5で確認し、不一致の行は未実行の照会へ戻ります。実在する選択外譜面は追加照会せず最終受付と集計に反映します。</summary>
    [TestMethod]
    public async Task CollectionGingerHints_UseActualMd5sAndRetryTheUnqueriedSourceOnly()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], b = CollectionMd5s[1], c = CollectionMd5s[2], owned = CollectionMd5s[3];
        string extra = CollectionMd5s[5];
        const string shared = "https://files.invalid/Multiple.zip";
        const string next = "https://files.invalid/Next.zip";
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(CollectionResponse(uri, uri.AbsoluteUri == shared ? "abf" : "c")));
        var api = new CollectionLookupHttp((uri, _) => Task.FromResult(uri.Segments[^1] switch
        {
            var md5 when md5 == a => "{\"downloadURL\":\"" + shared + "\",\"songs\":[{\"md5\":\"" + b + "\"},{\"md5\":\"" + c + "\"},{\"md5\":\"" + extra + "\"}]}",
            var md5 when md5 == c => "{\"downloadURL\":\"" + next + "\"}",
            _ => throw new AssertFailedException("不要な照会 " + uri)
        }));
        var install = new CollectionInstall
        {
            Owned = [owned],
            ApplyAcquired = artifacts =>
            {
                CollectionAssert.AreEquivalent(new[] { a, b, c, extra }, artifacts.SelectMany(artifact => artifact.Md5s).ToArray());
                return CollectionInstallResult() with { NewlyOwnedPackageMd5s = new HashSet<string> { extra } };
            }
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "GingerRush", "Urls"), api);

        await workspace.RunPlaylistExternalPackageLookupAsync(new[] { a, b, c, owned }.Select(md5 => CollectionRow(md5))).WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { a, c }, api.Requests.Select(uri => uri.Segments[^1]).ToArray());
        CollectionAssert.AreEqual(new[] { shared, next }, gateway.Requests.Select(item => item.Uri.AbsoluteUri).ToArray());
        CollectionAssert.AreEqual(new[] { "abf", "c" }, install.Inspections.ToArray());
        CollectionAssert.AreEqual(new[] { a, b, c }, install.Applies.SelectMany(batch => batch.Choices).Select(choice => choice.Md5).ToArray());
        Assert.IsTrue(install.Disposed);
        Assert.AreEqual(CollectionSummary(4, 1, 3, 0, 0, 0, extraInstalled: 1), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>転送後に一致する実体の本文は一回だけ消費し、共有待ちでは次行を開始できます。pathのcaseと開始時並列・期限を保持し、親子表示は終端で消えます。</summary>
    [TestMethod]
    public async Task CollectionRedirectAliases_ShareTransferredBytesAndFreeTheNextSlot()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], b = CollectionMd5s[1], c = CollectionMd5s[2];
        Uri final = new("https://files.invalid/Shared.zip?Name=P");
        Uri caseDistinct = new("https://files.invalid/shared.zip?Name=P");
        var first = new StagedBodyStream();
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var third = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateway = new CollectionGateway(files.RootDirectory, async (uri, _) =>
        {
            if (uri == caseDistinct)
            {
                third.TrySetResult();
                return CollectionResponse(uri, "cc");
            }
            if (uri.AbsolutePath == "/one.zip")
            {
                return CollectionResponse(uri, first, final);
            }
            second.TrySetResult();
            await releaseSecond.Task;
            return CollectionResponse(uri, new UnexpectedCollectionReadStream(), final);
        });
        var install = new CollectionInstall
        {
            Inspect = bytes => CollectionArtifact(bytes == "  " ? "ab" : "c", installable: true)
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistUrlAcquisitionOptionsSnapshot options = CollectionOptions(2, "Urls");
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => options);
        var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        hub.AttachPlaylistProgressSources(workspace, action => action(), () => false);
        var progress = new ConcurrentQueue<PlaylistUrlDownloadStatusSnapshot>();
        workspace.PlaylistUrlDownloadStatusChanged += (_, status) => progress.Enqueue(status);
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync(
            [CollectionRow(a, "https://redirect.invalid/one.zip"), CollectionRow(b, "https://redirect.invalid/two.zip"),
             CollectionRow(c, caseDistinct.AbsoluteUri)]);
        try
        {
            await AwaitCollectionSignalAsync(first.Started[0].Task, operation, "collection.shared-body");
            await AwaitCollectionSignalAsync(second.Task, operation, "collection.second-header");
            Assert.IsFalse(third.Task.IsCompleted, "並列2枠が実作業中は次の要求を送信しません。");
            Assert.IsTrue(progress.Last().Activities.Any(item => item.DisplayName.EndsWith("/two.zip", StringComparison.Ordinal)));
            options = new PlaylistUrlAcquisitionOptionsSnapshot
            {
                CollectionConcurrency = 1,
                EnabledCollectionSources = [],
                IdleTimeout = TimeSpan.FromSeconds(50),
                MaxFileSizeBytes = 1
            };
            releaseSecond.TrySetResult();
            await AwaitCollectionSignalAsync(third.Task, operation, "collection.next-free-slot");
            Assert.IsTrue(hub.Rows.Any(row => row.Key == "url"));
            Assert.IsTrue(hub.PlaylistCollectionRows.Any(row => row.ParentKey == "url"));
            Assert.AreEqual(1, progress.Last().Activities.Count(item => item.DisplayName == "Shared.zip"));
            first.Release[0].TrySetResult(2);
            first.Release[1].TrySetResult(0);
            await operation.WaitAsync(TestContext.CancellationToken);
            Assert.AreEqual(3, gateway.Requests.Count);
            Assert.IsTrue(gateway.Requests.All(item => item.Timeout == TimeSpan.FromSeconds(20)));
            Assert.AreEqual(2, gateway.Writes);
            CollectionAssert.AreEquivalent(new[] { "  ", "cc" }, install.Inspections.ToArray());
            PlaylistCollectionInstallChoice[] choices = [.. install.Applies.SelectMany(batch => batch.Choices)];
            CollectionAssert.AreEquivalent(new[] { a, b, c }, choices.Select(choice => choice.Md5).ToArray());
            Assert.AreSame(choices.Single(choice => choice.Md5 == a).Chart, choices.Single(choice => choice.Md5 == b).Chart);
            Assert.IsFalse(hub.HasRows);
            Assert.IsEmpty(hub.PlaylistCollectionRows);
            Assert.IsFalse(progress.Last().IsActive);
            Assert.IsEmpty(progress.Last().Activities);

            // 次の操作はUrlsを有効に戻し、変更済みの1バイト上限と50秒の応答待ちを使います。
            options = new PlaylistUrlAcquisitionOptionsSnapshot
            {
                CollectionConcurrency = 1,
                EnabledCollectionSources = ["Urls"],
                MaxFileSizeBytes = options.MaxFileSizeBytes,
                IdleTimeout = options.IdleTimeout
            };
            await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(c, caseDistinct.AbsoluteUri)])
                .WaitAsync(TestContext.CancellationToken);
            Assert.AreEqual(4, gateway.Requests.Count);
            Assert.AreEqual(TimeSpan.FromSeconds(50), gateway.Requests.Last().Timeout);
            Assert.AreEqual(2, gateway.Writes);
            Assert.AreEqual(2, install.Inspections.Count);
            Assert.AreEqual(CollectionSummary(1, 0, 0, 0, 1, 0, reasons: (0, 1, 0, 0, 0)), dialogs.Messages.Last().MessageBoxText);
        }
        finally
        {
            releaseSecond.TrySetResult();
            first.Release[0].TrySetResult(2);
            first.Release[1].TrySetResult(0);
            first.Terminal.TrySetResult();
            await operation;
        }
    }

    /// <summary>429/503の最終応答ホストへの新規要求を止め、同じcaseの失敗の再試行を省き、別ホスト・別caseの候補に続行します。</summary>
    [TestMethod]
    [DataRow(429)]
    [DataRow(503)]
    public async Task CollectionOverloadedHost_StopsNewRequestsOnlyForThatHost(int statusCode)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], b = CollectionMd5s[1], c = CollectionMd5s[2], d = CollectionMd5s[3];
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => uri.Host switch
        {
            "proxy.invalid" => throw new AppHttpRequestException((HttpStatusCode)statusCode, new Uri("https://rate.invalid/final.zip")),
            "rate.invalid" => throw new AssertFailedException("抑止済みホストへ要求しました。"),
            _ when uri.AbsolutePath == "/Case.zip" => throw new HttpRequestException("候補を取得できません。"),
            _ => Task.FromResult(CollectionResponse(uri, "b"))
        });
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

        await workspace.RunPlaylistExternalPackageLookupAsync(
            [CollectionRow(a, "https://proxy.invalid/redirect.zip"),
             CollectionRow(b, "https://rate.invalid/next.zip"), CollectionRow(b, "https://files.invalid/case.zip"),
             CollectionRow(c, "https://files.invalid/Case.zip"), CollectionRow(d, "https://files.invalid/Case.zip#different")]).WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { "https://proxy.invalid/redirect.zip", "https://files.invalid/case.zip", "https://files.invalid/Case.zip" },
            gateway.Requests.Select(item => item.Uri.AbsoluteUri).ToArray());
        Assert.AreEqual(b, install.Applies.Single().Choices.Single().Md5);
        Assert.AreEqual(CollectionSummary(4, 0, 1, 0, 3, 0, reasons: (0, 0, 3, 0, 0), stoppedHost: "rate.invalid"), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>同じ最終URI・宣言長でも、HTML応答で選択した表の譜面と、別の入口のバイナリ応答の譜面をどちらの順でも取得します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionRedirects_DistinguishHtmlAndFileRepresentations(bool fileFirst)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], b = CollectionMd5s[1];
        Uri final = new("https://cdn.invalid/download");
        string author = "<meta name='bmstable' content='header'>";
        var htmlReads = new List<long>();
        var fileReads = new List<long>();
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) =>
        {
            if (uri.Host == "entrance.invalid")
            {
                bool html = uri.AbsolutePath == "/author";
                byte[] bytes = Encoding.UTF8.GetBytes(html ? author : new string('b', author.Length));
                var message = new HttpResponseMessage { RequestMessage = new HttpRequestMessage(HttpMethod.Get, final), Content = new ByteArrayContent(bytes) };
                message.Content.Headers.ContentType = new(html ? "text/html" : "application/octet-stream");
                return Task.FromResult(new AppHttpResponse(uri, message, new ObservedCollectionStream(bytes, (html ? htmlReads : fileReads).Add)));
            }
            return Task.FromResult(uri.AbsolutePath switch
            {
                "/header" => CollectionTextResponse(uri, "{\"data_url\":\"list\"}", "application/json"),
                "/list" => CollectionTextResponse(uri, "[{\"md5\":\"" + a + "\",\"url\":\"a.zip\"}]", "application/json"),
                "/a.zip" => CollectionResponse(uri, "a"),
                _ => throw new AssertFailedException(uri.ToString())
            });
        });
        var install = new CollectionInstall { Inspect = content => CollectionArtifact(content == "a" ? "a" : "b", true) };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));
        object page = CollectionRow(a, "https://entrance.invalid/author");
        object file = CollectionRow(b, "https://entrance.invalid/archive.zip");
        await workspace.RunPlaylistExternalPackageLookupAsync(fileFirst ? [file, page] : [page, file])
            .WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual((long)author.Length, htmlReads.Sum());
        Assert.AreEqual((long)author.Length, fileReads.Sum());
        CollectionAssert.AreEquivalent(new[] { a, b }, install.Applies.SelectMany(batch => batch.Choices).Select(choice => choice.Md5).ToArray());
        Assert.AreEqual(CollectionSummary(2, 0, 2, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>通常のURLと明示の表データが同じoctet-streamを指す両方の順序で、対象行を解決します。保存名がある完読済み実体は一度だけ受け取り、保存名のない通常候補は本文に触れません。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task CollectionTableData_SharesTheBodyAcrossDocumentAndDownloadUses(bool documentFirst, bool named)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], missing = CollectionMd5s[2];
        string dataPath = named ? "/data.zip" : "/data";
        string table = "[{\"md5\":\"" + a + "\",\"url\":\"a.zip\"}]";
        int dataRequests = 0;
        var reads = new List<long>();
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) =>
        {
            if (uri.AbsolutePath == dataPath)
            {
                dataRequests++;
                if (!named && !documentFirst && dataRequests == 1)
                {
                    return Task.FromResult(CollectionResponse(uri, new UnexpectedCollectionReadStream(), uri));
                }
                byte[] bytes = Encoding.UTF8.GetBytes(table);
                return Task.FromResult(CollectionResponse(uri, new ObservedCollectionStream(bytes, reads.Add), uri, bytes.Length, "application/octet-stream"));
            }
            return Task.FromResult(uri.AbsolutePath switch
            {
                "/author" => CollectionTextResponse(uri, "<meta name='bmstable' content='header'>", "text/html"),
                "/header" => CollectionTextResponse(uri, "{\"data_url\":\"" + dataPath + "\"}", "application/json"),
                "/a.zip" => CollectionResponse(uri, "a"),
                _ => throw new AssertFailedException(uri.ToString())
            });
        });
        var install = new CollectionInstall { Inspect = content => CollectionArtifact(content == "a" ? "a" : "", installable: true) };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));
        object author = CollectionRow(a, "https://table.invalid/author");
        object direct = CollectionRow(missing, "https://table.invalid" + dataPath);

        await workspace.RunPlaylistExternalPackageLookupAsync(documentFirst ? [author, direct] : [direct, author])
            .WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual(named || documentFirst ? 1 : 2, dataRequests);
        CollectionAssert.AreEqual(new[] { (long)Encoding.UTF8.GetByteCount(table) }, reads);
        Assert.IsEmpty(Directory.EnumerateFiles(files.RootDirectory, "*", SearchOption.AllDirectories));
        Assert.AreEqual(named ? 1 : 0, install.Inspections.Count(body => body == table));
        Assert.AreEqual(a, install.Applies.Single().Choices.Single().Md5);
        Assert.AreEqual(CollectionSummary(2, 0, 1, 0, 1, 0, reasons: named ? (0, 0, 0, 1, 0) : (1, 0, 0, 0, 0)), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>設定した文書の3 MiB上限とファイルの上限を独立に適用します。宣言長で拒否した本文は読まず、未知長を打ち切った後も、同じ通常ページを再試行せず、有効な別用途では実体を完読・採用します。</summary>
    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(false, true, false)]
    [DataRow(true, false, false)]
    [DataRow(true, true, false)]
    [DataRow(false, true, true)]
    public async Task CollectionBodyLimits_LeaveTheOtherUseAvailable(bool declaredLength, bool documentFirst, bool ordinaryPage)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0];
        string table = "[{\"md5\":\"" + a + "\",\"url\":\"chart.zip\"}]";
        const int pageLimit = 3 * (int)Mebibyte;
        // 誤った表参照は大きな書庫を先取りせず、反対の順序では上限ちょうどの表を取り出せます。
        byte[] body = documentFirst ? new byte[pageLimit + 8192] : Encoding.UTF8.GetBytes(table.PadRight(pageLimit));
        long fileLimit = documentFirst ? body.LongLength : Mebibyte;
        var completedReads = new List<long>();
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) =>
        {
            if (uri.AbsolutePath is "/shared.zip" or "/plain")
            {
                var stream = new ObservedCollectionStream(body, completedReads.Add);
                Uri final = ordinaryPage ? new Uri("https://files.invalid/download") : uri;
                return Task.FromResult(CollectionResponse(uri, stream, final, declaredLength ? body.Length : null, ordinaryPage ? "text/plain" : null));
            }
            return Task.FromResult(uri.AbsolutePath switch
            {
                "/author" => CollectionTextResponse(uri, "<meta name='bmstable' content='header'>", "text/html"),
                "/header" => CollectionTextResponse(uri, "{\"data_url\":\"shared.zip\"}", "application/json"),
                "/chart.zip" => CollectionResponse(uri, "a"),
                _ => throw new AssertFailedException(uri.ToString())
            });
        });
        var install = new CollectionInstall
        {
            Inspect = content => CollectionArtifact(
            content == "a" || (documentFirst && content.Length == body.Length) ? "a" : "", installable: true)
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs,
            () => new PlaylistUrlAcquisitionOptionsSnapshot
            {
                CollectionConcurrency = 1,
                EnabledCollectionSources = ["Urls"],
                MaxFileSizeBytes = fileLimit,
                MaxPageSizeBytes = pageLimit
            });
        object author = CollectionRow(a, ordinaryPage ? "https://files.invalid/plain" : "https://files.invalid/author");
        object direct = CollectionRow(a, "https://files.invalid/shared.zip");
        await workspace.RunPlaylistExternalPackageLookupAsync(documentFirst ? [author, direct] : [direct, author])
            .WaitAsync(TestContext.CancellationToken);

        long firstLimit = documentFirst ? pageLimit : fileLimit;
        CollectionAssert.AreEqual(new[] { declaredLength ? 0L : firstLimit + 1, body.LongLength }, completedReads);
        Assert.AreEqual(1, install.Inspections.Count);
        Assert.AreEqual(a, install.Applies.Single().Choices.Single().Md5);
        Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    private sealed class ObservedCollectionStream(byte[] bytes, Action<long> closed) : MemoryStream(bytes, writable: false)
    {
        protected override void Dispose(bool disposing)
        {
            if (disposing && CanRead) { closed(Position); }
            base.Dispose(disposing);
        }
    }

    /// <summary>差分がある行では既存導入先を先に評価し、未確定の選択MD5だけが関連本体を実照合します。別表行のURLや不一致本体の導入を検出します。</summary>
    [TestMethod]
    public async Task CollectionTableLinks_TryDifferenceBeforeRelatedBodyAndUseMatchingRow()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], b = CollectionMd5s[1], c = CollectionMd5s[2];
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri.AbsolutePath switch
        {
            "/table.html" => CollectionTextResponse(uri, "<html><head><meta name=\"bmstable\" content=\"header.json\"></head></html>", "text/html"),
            "/header.json" => CollectionTextResponse(uri, "{\"data_url\":\"data.json\"}", "application/json"),
            "/data.json" => CollectionTextResponse(uri, "[{\"md5\":\"" + a + "\",\"url\":\"mismatch.zip\",\"url_diff\":\"a.zip\"},"
                + "{\"md5\":\"" + a + "\",\"url\":\"body.zip\"},{\"md5\":\"" + b + "\",\"url\":\"unused.zip\",\"url_diff\":\"b.zip\"},"
                + "{\"md5\":\"" + c + "\",\"url\":\"unrelated.zip\"}]", "application/json"),
            "/a.zip" => CollectionResponse(uri, "a"),
            "/b.zip" => CollectionResponse(uri, "b"),
            "/mismatch.zip" => CollectionResponse(uri, "c"),
            "/body.zip" => CollectionResponse(uri, "A"),
            _ => throw new AssertFailedException("不要な配布リンク " + uri)
        }));
        var install = new CollectionInstall
        {
            Inspect = bytes => CollectionArtifact(bytes, installable: bytes != "a"),
            Apply = (choices, keep, _) =>
            {
                if (!keep)
                {
                    Assert.IsTrue(choices.All(choice => choice.Body == null));
                    if (choices.Any(choice => choice.Md5 == a))
                    {
                        Assert.IsFalse(gateway.Requests.Any(item => item.Uri.AbsolutePath is "/body.zip" or "/mismatch.zip"));
                    }
                    return Task.FromResult(CollectionInstallResult(owned: choices.Where(choice => choice.Md5 == b).Select(choice => choice.Md5).ToArray()));
                }
                Assert.AreEqual(a, choices.Single().Md5);
                Assert.IsNotNull(choices[0].Body);
                Assert.AreNotSame(choices[0].Chart, choices[0].Body);
                return Task.FromResult(CollectionInstallResult(owned: [a]));
            }
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(2, "Urls"));

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(a, diff: "https://table.invalid/table.html"),
            CollectionRow(b, diff: "https://table.invalid/table.html#same")]).WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEquivalent(new[] { a, b }, install.Applies.Where(batch => !batch.KeepUnresolved).SelectMany(batch => batch.Choices).Select(choice => choice.Md5).ToArray());
        Assert.AreEqual(1, install.Applies.Count(batch => batch.KeepUnresolved));
        CollectionAssert.AreEquivalent(new[] { "/table.html", "/header.json", "/data.json", "/a.zip", "/b.zip", "/mismatch.zip", "/body.zip" },
            gateway.Requests.Select(item => item.Uri.AbsolutePath).ToArray());
        Assert.AreEqual(CollectionSummary(2, 0, 2, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>最終導入では利用者取消を無効にし、終了要求は実導入と入力回収を待ちます。導入側が報告する失敗は、終了要求がなければ確定件数とともに要約に含めます。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task CollectionApplyTerminal_KeepsFactsAndReportsInstallFailure(bool shutdown, bool failed)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], b = CollectionMd5s[1], c = CollectionMd5s[2], missing = CollectionMd5s[3], owned = CollectionMd5s[4];
        string extraInstalled = CollectionMd5s[5], extraPending = new string('1', 32);
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(CollectionResponse(uri, uri.AbsolutePath.Substring(1, 1))));
        var reportedFailure = new IOException("collection-install-test");
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken searchToken = default;
        var install = new CollectionInstall
        {
            Owned = [owned],
            Inspect = bytes => CollectionArtifact(bytes switch { "a" => "af", "b" => "b1", _ => bytes }, installable: bytes == "a"),
            Apply = async (choices, keep, token) =>
            {
                if (!keep)
                {
                    searchToken = token;
                    return choices.Any(choice => choice.Md5 == a)
                        ? CollectionInstallResult(owned: [a]) with { NewlyOwnedPackageMd5s = new HashSet<string> { a, extraInstalled } }
                        : CollectionInstallResult();
                }
                CollectionAssert.AreEqual(new[] { b, c }, choices.Select(choice => choice.Md5).ToArray());
                Assert.IsTrue(choices.All(choice => choice.Body == null));
                using CancellationTokenRegistration registration = token.Register(() => canceled.TrySetResult());
                entered.TrySetResult(token);
                await release.Task;
                Exception? failure = failed ? shutdown ? new OperationCanceledException("collection-install-test", token) : reportedFailure : null;
                return CollectionInstallResult(pending: [b]) with { Failure = failure, PendingPackageMd5s = new HashSet<string> { b, extraPending } };
            }
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));
        var progress = new ConcurrentQueue<PlaylistUrlDownloadStatusSnapshot>();
        using var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
        workspace.PlaylistUrlDownloadStatusChanged += (_, status) =>
        {
            hub.UpdatePlaylistUrlDownloadStatus(status);
            progress.Enqueue(status);
        };
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync(
            [CollectionRow(owned), CollectionRow(missing), CollectionRow(a, "https://files.invalid/a.zip"),
             CollectionRow(b, "https://files.invalid/b.zip"), CollectionRow(c, "https://files.invalid/c.zip")]);
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, operation, "collection.install-started")
                .WaitAsync(TestContext.CancellationToken);
            CancellationToken finalToken = await entered.Task;
            Assert.IsTrue(finalToken.CanBeCanceled);
            workspace.CancelPlaylistUrlDownload();
            Assert.IsFalse(searchToken.IsCancellationRequested);
            Assert.IsFalse(finalToken.IsCancellationRequested);
            Assert.IsTrue(progress.Last().IsActive);
            Assert.IsFalse(progress.Last().CanCancel);
            Assert.AreEqual(OperationProgressAction.None, hub.Rows.Single(row => row.Key == "url").Action);
            OperationProgressRow child = hub.PlaylistCollectionRows.Single();
            Assert.AreEqual(Resources.Playlist_collection_install, child.Label);
            Assert.AreEqual(OperationProgressAction.None, child.Action);
            if (shutdown)
            {
                workspace.RequestPlaylistUrlShutdown();
                await TestUiDispatcherHost.AwaitNotificationAsync(canceled.Task, operation, "collection.final-shutdown")
                    .WaitAsync(TestContext.CancellationToken);
                Assert.IsTrue(finalToken.IsCancellationRequested);
            }
            Assert.IsFalse(workspace.WaitForPlaylistUrlIdleAsync().IsCompleted);
            Assert.IsFalse(install.Disposed);
            Assert.IsEmpty(dialogs.Messages);
            release.TrySetResult();
            await operation.WaitAsync(TestContext.CancellationToken);
            Assert.IsTrue(install.Disposed);
            Assert.IsTrue(workspace.WaitForPlaylistUrlIdleAsync().IsCompleted);
            Assert.AreEqual(4, install.Applies.Count);
            if (shutdown) { Assert.IsEmpty(dialogs.Messages); }
            else
            {
                Assert.AreEqual(CollectionSummary(5, 1, 1, 1, failed ? 1 : 2, 0, extraInstalled: 1, extraPending: 1,
                    reasons: (1, 0, 0, failed ? 0 : 1, 0), installFailed: failed),
                    dialogs.Messages.Single().MessageBoxText);
            }
            Assert.IsFalse(progress.Last().IsActive);
            Assert.IsEmpty(progress.Last().Activities);
            Assert.IsFalse(hub.Rows.Any(row => row.Key == "url"));
            Assert.IsEmpty(hub.PlaylistCollectionRows);
        }
        finally
        {
            release.TrySetResult();
            await operation;
        }
    }

    /// <summary>本文の取消を観測しても読取りの実終端と途中ファイルの回収を待ち、次の要求・検査・導入へ進みません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionCancellation_StopsBeforeApplyAndJoinsTheBody(bool shutdown)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var first = new StagedBodyStream();
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) =>
            Task.FromResult(CollectionResponse(uri, first, uri)));
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));
        object[] rows = [CollectionRow(CollectionMd5s[0], "https://files.invalid/first.zip"),
            CollectionRow(CollectionMd5s[1], "https://files.invalid/next.zip")];

        Task operation = workspace.RunPlaylistExternalPackageLookupAsync(rows);
        try
        {
            await AwaitCollectionSignalAsync(first.Started[0].Task, operation, "collection.cancel-started");
            if (shutdown) { workspace.RequestPlaylistUrlShutdown(); }
            else { workspace.CancelPlaylistUrlDownload(); }
            await AwaitCollectionSignalAsync(first.Cancelled.Task, operation, "collection.cancel-observed");
            Assert.IsFalse(workspace.WaitForPlaylistUrlIdleAsync().IsCompleted);
            Assert.AreEqual(1, gateway.Requests.Count);
            Assert.IsEmpty(install.Inspections);
            Assert.IsEmpty(install.Applies);
            Assert.IsFalse(install.Disposed);
            first.Terminal.TrySetResult();
            await operation.WaitAsync(TestContext.CancellationToken);
            Assert.IsTrue(first.IsDisposed);
            Assert.IsTrue(install.Disposed);
            Assert.IsEmpty(Directory.EnumerateFiles(files.RootDirectory, "*.zip", SearchOption.AllDirectories));
            if (shutdown)
            {
                await workspace.RunPlaylistExternalPackageLookupAsync(rows);
                Assert.IsEmpty(dialogs.Messages);
                Assert.AreEqual(1, dialogs.Confirmations.Count);
            }
            else
            {
                Assert.AreEqual(CollectionSummary(2, 0, 0, 0, 0, 2), dialogs.Messages.Single().MessageBoxText);
            }
        }
        finally
        {
            first.Release[0].TrySetResult(0);
            first.Terminal.TrySetResult();
            await operation;
        }
    }

    /// <summary>保存後の応答解放中や検査中に利用者が取り消しても、実終端を待って完読済み配布物を既存の検査結果で一度だけ最終受付へ渡します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionCancellation_ReusesAnInspectionForACompletedResponse(bool cancelDuringInspection)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        using var releaseResponse = new ManualResetEventSlim();
        string selected = CollectionMd5s[0], extra = CollectionMd5s[1];
        var closingResponse = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inspecting = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseInspection = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(CollectionResponse(uri,
            new ObservedCollectionStream(Encoding.UTF8.GetBytes("ab"), _ =>
            {
                closingResponse.TrySetResult();
                releaseResponse.Wait();
            }), uri, mediaType: "application/zip")));
        PlaylistCollectionArtifact artifact = CollectionArtifact("ab", installable: true);
        int finalCalls = 0;
        var install = new CollectionInstall
        {
            InspectWithToken = async (_, token) =>
            {
                inspecting.TrySetResult(token);
                await releaseInspection.Task;
                token.ThrowIfCancellationRequested();
                return artifact;
            },
            Apply = (_, _, _) => throw new AssertFailedException("探索取消後に先行適用が開始されました。"),
            ApplyFinal = async (_, acquired, token) =>
            {
                Interlocked.Increment(ref finalCalls);
                Assert.AreSame(artifact, acquired.Single());
                Assert.AreEqual(await inspecting.Task, token);
                return CollectionInstallResult() with { NewlyOwnedPackageMd5s = new HashSet<string> { selected, extra } };
            }
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));
        var progress = new ConcurrentQueue<PlaylistUrlDownloadStatusSnapshot>();
        workspace.PlaylistUrlDownloadStatusChanged += (_, status) => progress.Enqueue(status);
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync(
            [CollectionRow(selected, "https://files.invalid/completed.zip")]);
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(closingResponse.Task, operation, "collection.completed-response-disposal")
                .WaitAsync(TestContext.CancellationToken);
            if (cancelDuringInspection)
            {
                releaseResponse.Set();
                await TestUiDispatcherHost.AwaitNotificationAsync(inspecting.Task, operation, "collection.early-inspection")
                    .WaitAsync(TestContext.CancellationToken);
            }
            workspace.CancelPlaylistUrlDownload();
            Assert.IsFalse(workspace.WaitForPlaylistUrlIdleAsync().IsCompleted);
            Assert.AreEqual(0, Volatile.Read(ref finalCalls));
            releaseResponse.Set();
            await TestUiDispatcherHost.AwaitNotificationAsync(inspecting.Task, operation, "collection.held-inspection")
                .WaitAsync(TestContext.CancellationToken);
            if (!cancelDuringInspection)
            {
                PlaylistUrlDownloadStatusSnapshot status = progress.Last();
                Assert.IsFalse(status.CanCancel);
                Assert.IsTrue(status.Activities.Any(activity => activity.Stage == PlaylistCollectionStage.Install));
                workspace.CancelPlaylistUrlDownload();
            }
            CancellationToken inspectionToken = await inspecting.Task;
            Assert.IsTrue(inspectionToken.CanBeCanceled);
            Assert.IsFalse(inspectionToken.IsCancellationRequested);
            Assert.IsFalse(install.Disposed);
            releaseInspection.TrySetResult();
            await operation.WaitAsync(TestContext.CancellationToken);

            Assert.AreEqual(1, finalCalls);
            CollectionAssert.AreEqual(new[] { "ab" }, install.Inspections.ToArray());
            Assert.IsTrue(install.Disposed);
            Assert.IsEmpty(Directory.EnumerateFiles(files.RootDirectory, "*.zip", SearchOption.AllDirectories));
            Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0, extraInstalled: 1), dialogs.Messages.Single().MessageBoxText);
        }
        finally
        {
            releaseResponse.Set();
            releaseInspection.TrySetResult();
            await operation;
        }
    }

    /// <summary>差分候補が失敗した行の本体が実MD5を持てば初段へ渡し、採択差分の未確定時には別選択行や下位有効元の関連本体まで探索します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionRelatedBodies_TrySameGroupThenContinueAcrossRowsAndSources(bool fromLowerSource)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], b = CollectionMd5s[1];
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri.AbsolutePath switch
        {
            "/a-diff.zip" => CollectionResponse(uri, "a"),
            "/b-diff.zip" => CollectionResponse(uri, "c"),
            "/b-body.zip" => CollectionResponse(uri, "b"),
            "/row-body.zip" => CollectionResponse(uri, fromLowerSource ? "c" : "A"),
            "/api-body.zip" when fromLowerSource => CollectionResponse(uri, "A"),
            _ => throw new AssertFailedException("対象差分の未確定後に無関係な候補を取得しました " + uri)
        }));
        var api = new CollectionLookupHttp((uri, _) =>
        {
            Assert.IsTrue(fromLowerSource);
            Assert.AreEqual(a, uri.Segments[^1]);
            return Task.FromResult("{\"chart\":{\"md5\":\"" + a + "\",\"body_url\":\"https://files.invalid/api-body.zip\","
                + "\"diff_url\":\"https://files.invalid/ignore.zip\"}}");
        });
        var install = new CollectionInstall
        {
            Inspect = bytes => CollectionArtifact(bytes, installable: bytes != "a"),
            Apply = (choices, keep, _) =>
            {
                if (!keep)
                {
                    Assert.IsTrue(choices.All(choice => choice.Body == null));
                    if (choices.Any(choice => choice.Md5 == a))
                    {
                        Assert.IsFalse(gateway.Requests.Any(item => item.Uri.AbsolutePath == "/row-body.zip"));
                        Assert.IsEmpty(api.Requests);
                    }
                    return Task.FromResult(CollectionInstallResult(owned: choices.Where(choice => choice.Md5 == b).Select(choice => choice.Md5).ToArray()));
                }
                Assert.AreEqual(a, choices.Single().Md5);
                Assert.IsNotNull(choices[0].Body);
                Assert.AreNotSame(choices[0].Chart, choices[0].Body);
                return Task.FromResult(CollectionInstallResult(owned: [a]));
            }
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls", "Lr2Ir"), api);

        await workspace.RunPlaylistExternalPackageLookupAsync(
            [CollectionRow(a, null, "https://files.invalid/a-diff.zip"),
             CollectionRow(a, "https://files.invalid/row-body.zip", "https://files.invalid/ignore.zip"),
             CollectionRow(b, "https://files.invalid/b-body.zip", "https://files.invalid/b-diff.zip")]).WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEquivalent(new[] { a, b }, install.Applies.Where(batch => !batch.KeepUnresolved).SelectMany(batch => batch.Choices).Select(choice => choice.Md5).ToArray());
        Assert.AreEqual(1, install.Applies.Count(batch => batch.KeepUnresolved));
        string[] expected = fromLowerSource
            ? ["/a-diff.zip", "/b-diff.zip", "/b-body.zip", "/row-body.zip", "/api-body.zip"]
            : ["/a-diff.zip", "/b-diff.zip", "/b-body.zip", "/row-body.zip"];
        string[] requested = [.. gateway.Requests.Select(item => item.Uri.AbsolutePath)];
        CollectionAssert.AreEquivalent(expected, requested);
        Assert.IsTrue(Array.IndexOf(requested, "/b-diff.zip") < Array.IndexOf(requested, "/b-body.zip"));
        Assert.IsTrue(Array.IndexOf(requested, "/a-diff.zip") < Array.IndexOf(requested, "/row-body.zip"));
        Assert.AreEqual(fromLowerSource ? 1 : 0, api.Requests.Count);
        Assert.AreEqual(CollectionSummary(2, 0, 2, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>一つのMD5に多数の選択行がある場合、ページ分岐を抑える上限で後続の明示URLや別取得元を失う誤りを検出します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionSelectedUrls_DoNotExhaustLaterRowsOrAnotherSource(bool fromLowerSource)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0];
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => uri.AbsolutePath == "/valid.zip"
            ? Task.FromResult(CollectionResponse(uri, "a"))
            : throw new HttpRequestException("File unavailable", null, HttpStatusCode.NotFound));
        var api = new CollectionLookupHttp((uri, _) =>
        {
            Assert.IsTrue(fromLowerSource);
            return Task.FromResult("{\"chart\":{\"body_url\":\"https://files.invalid/valid.zip\"}}");
        });
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls", "Lr2Ir"), api);
        var rows = Enumerable.Range(0, 65).Select(index => CollectionRow(a, "https://files.invalid/entry-" + index + ".zip")).ToList();
        if (!fromLowerSource) { rows.Add(CollectionRow(a, "https://files.invalid/valid.zip")); }

        await workspace.RunPlaylistExternalPackageLookupAsync(rows).WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual(66, gateway.Requests.Count);
        Assert.AreEqual("/valid.zip", gateway.Requests.Last().Uri.AbsolutePath);
        Assert.AreEqual(fromLowerSource ? 1 : 0, api.Requests.Count);
        Assert.AreEqual(a, install.Applies.Single().Choices.Single().Md5);
        Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>名前を判定できなかった入口と同じ最終URLでも、別の要求の保存名で実体が確定することを確認します。</summary>
    [TestMethod]
    public async Task CollectionUnnamedEntrance_DoesNotPoisonTheFinalArtifact()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0];
        Uri final = new("https://files.invalid/download");
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) =>
            Task.FromResult(CollectionResponse(uri, uri.AbsolutePath == "/name"
                ? new UnexpectedCollectionReadStream() : new MemoryStream(Encoding.ASCII.GetBytes("a")), final)));
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

        await workspace.RunPlaylistExternalPackageLookupAsync(
            [CollectionRow(a, "https://redirect.invalid/name"),
             CollectionRow(a, "https://redirect.invalid/fallback.zip")]).WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual(2, gateway.Requests.Count);
        Assert.AreEqual(1, gateway.Writes);
        Assert.AreEqual(a, install.Applies.Single().Choices.Single().Md5);
        Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>部分確定後は導入側が報告する失敗を要約に含め、上位には独立した回収故障だけを返します。導入・保留の確定件数はどの場合も利用者に届けます。</summary>
    [TestMethod]
    [DataRow("apply")]
    [DataRow("cleanup")]
    [DataRow("both")]
    public async Task CollectionFailure_ReportsConfirmedFactsAndOnlyPropagatesIndependentFailure(string failure)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], b = CollectionMd5s[1];
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) =>
            Task.FromResult(CollectionResponse(uri, "ab")));
        var cleanupFailure = new IOException("Collection input cleanup failed.");
        var install = new CollectionInstall
        {
            Inspect = bytes => CollectionArtifact(bytes, installable: false),
            DisposeFailure = failure == "apply" ? null : cleanupFailure,
            Apply = (_, keepUnresolved, _) =>
            {
                if (failure == "cleanup" && !keepUnresolved)
                {
                    return Task.FromResult(CollectionInstallResult(owned: [a]));
                }
                return Task.FromResult(CollectionInstallResult(owned: keepUnresolved ? [] : [a], pending: [b]) with { Failure = failure != "cleanup" ? new InvalidOperationException("Playlist collection install failed.") : null });
            }
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

        Task operation = workspace.RunPlaylistExternalPackageLookupAsync(
            [CollectionRow(a, "https://files.invalid/a.zip"), CollectionRow(b, "https://files.invalid/b.zip")]);
        if (failure == "apply") { await operation; }
        else { Assert.AreSame(cleanupFailure, await Assert.ThrowsExactlyAsync<IOException>(() => operation)); }

        Assert.IsTrue(install.Disposed);
        Assert.IsEmpty(Directory.EnumerateFiles(files.RootDirectory, "*.zip", SearchOption.AllDirectories));
        Assert.AreEqual(CollectionSummary(2, 0, 1, 1, 0, 0, installFailed: failure != "cleanup"), dialogs.Messages.Single().MessageBoxText);
        Assert.AreEqual(MessageBoxImage.Information, dialogs.Messages.Single().Icon);
    }

    /// <summary>配布ページの上限を3 MiBに上げても索引の2 MiB上限は保ち、有効な候補を含む超過索引を拒否して次の取得元で導入します。</summary>
    [TestMethod]
    public async Task CollectionOversizedMetadata_ContinuesToTheNextSource()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0];
        const string download = "https://files.invalid/konmai.zip";
        const string tooLarge = """{"downloadURL":"https://files.invalid/gingerrush.zip"}""";
        using var handler = new CollectionMetaResponseHandler(uri => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(uri.Host == "gingerrush.com"
                ? tooLarge.PadRight((int)(2 * Mebibyte + 1))
                : "{\"result\":\"success\",\"data\":{\"song_url\":\"" + download + "\"}}", Encoding.UTF8, "application/json")
        });
        var meta = new AppPlaylistExternalPackageLookupHttpClient(new AppHttpClient(handler, 1000, TimeProvider.System));
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(CollectionResponse(uri, "a")));
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs,
            () => new PlaylistUrlAcquisitionOptionsSnapshot
            {
                CollectionConcurrency = 1,
                EnabledCollectionSources = ["GingerRush", "Konmai"],
                MaxPageSizeBytes = 3 * (int)Mebibyte
            }, meta);

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(a)]).WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { "gingerrush.com", "bms.alvorna.com" }, handler.Requests.Select(uri => uri.Host).ToArray());
        Assert.AreEqual(download, gateway.Requests.Single().Uri.AbsoluteUri);
        Assert.AreEqual(a, install.Applies.Single().Choices.Single().Md5);
        Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>通信中の後続を待たずに同梱の選択譜面を確定し、その探索が退役しても完読した配布物は終端で追加導入へ渡します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionReadyBatch_InstallsCompanionsWhileAnotherResponseIsPending(bool companionStarted)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], b = CollectionMd5s[1], c = CollectionMd5s[2], d = CollectionMd5s[3];
        string already = CollectionMd5s[4], addedElsewhere = CollectionMd5s[5];
        string extra = new string('1', 32);
        var gate = new ChartFileOperationSynchronizer();
        Dictionary<string, (TaskCompletionSource Started, TaskCompletionSource Release)> pending = new[] { "/a.zip", "/b.zip", "/c.zip" }.ToDictionary(path => path,
            _ => (Started: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
                Release: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)));
        var aApplied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var externallyOwned = new ConcurrentDictionary<string, byte>();
        externallyOwned.TryAdd(already, 0);
        var gateway = new CollectionGateway(files.RootDirectory, async (uri, _) =>
        {
            Assert.IsTrue(gate.TryEnter(out IDisposable lease), "通信の開始に導入権限を保持しません。");
            lease.Dispose();
            (TaskCompletionSource Started, TaskCompletionSource Release) gatePair = pending[uri.AbsolutePath];
            gatePair.Started.TrySetResult();
            await gatePair.Release.Task;
            return CollectionResponse(uri, uri.AbsolutePath switch
            {
                "/a.zip" => companionStarted ? "acd" : "ad",
                "/b.zip" => "b",
                _ => "1"
            });
        });
        var submitted = new ConcurrentQueue<string[]>();
        var install = new CollectionInstall
        {
            CurrentOwned = md5 => externallyOwned.ContainsKey(md5),
            ApplyAcquired = artifacts =>
            {
                Assert.IsTrue(artifacts.Any(artifact => artifact.Md5s.SetEquals([extra])), "開始済みの応答は待ち手の退役後も追加導入へ渡します。");
                return CollectionInstallResult() with { NewlyOwnedPackageMd5s = new HashSet<string> { extra } };
            },
            Apply = (choices, keep, _) =>
            {
                Assert.IsFalse(keep);
                Assert.IsTrue(gate.TryEnter(out IDisposable lease));
                string[] md5s;
                using (lease)
                {
                    md5s = choices.Select(choice => choice.Md5).ToArray();
                    submitted.Enqueue(md5s);
                    if (md5s.Contains(a))
                    {
                        CollectionAssert.AreEqual(companionStarted ? new[] { a, c, d } : new[] { a, d }, md5s);
                        Assert.IsFalse(pending["/c.zip"].Release.Task.IsCompleted);
                        Assert.AreSame(choices[0].Chart, choices[1].Chart);
                    }
                }
                if (md5s.Contains(a))
                {
                    // 別操作による所持を、空いた実受付から公開します。
                    Assert.IsTrue(gate.TryEnter(out IDisposable other));
                    using (other) { externallyOwned.TryAdd(addedElsewhere, 0); }
                    aApplied.TrySetResult();
                }
                return Task.FromResult(CollectionInstallResult(owned: md5s));
            }
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(2, "Urls"));
        object[] rows = [CollectionRow(a, "https://files.invalid/a.zip"), CollectionRow(b, "https://files.invalid/b.zip"),
            CollectionRow(c, "https://files.invalid/c.zip"), CollectionRow(d, "https://files.invalid/d.zip"),
            CollectionRow(already, "https://files.invalid/already.zip"), CollectionRow(addedElsewhere, "https://files.invalid/other.zip")];
        if (companionStarted) { rows = [.. rows, CollectionRow(c, "https://files.invalid/second-c.zip")]; }

        Task operation = workspace.RunPlaylistExternalPackageLookupAsync(rows);
        try
        {
            await AwaitCollectionSignalAsync(pending["/a.zip"].Started.Task, operation, "collection.batch-a");
            await AwaitCollectionSignalAsync(pending["/b.zip"].Started.Task, operation, "collection.batch-b");
            Assert.IsFalse(pending["/c.zip"].Started.Task.IsCompleted);
            pending["/b.zip"].Release.TrySetResult();
            await AwaitCollectionSignalAsync(pending["/c.zip"].Started.Task, operation, "collection.batch-c");
            pending["/a.zip"].Release.TrySetResult();
            await AwaitCollectionSignalAsync(aApplied.Task, operation, "collection.batch-applied");
            Assert.IsTrue(gate.TryEnter(out IDisposable released), "開始済み通信の終端前でも導入権限を解放します。");
            released.Dispose();
            Assert.IsFalse(operation.IsCompleted);
            pending["/c.zip"].Release.TrySetResult();
            await operation.WaitAsync(TestContext.CancellationToken);

            CollectionAssert.AreEqual(new[] { "/a.zip", "/b.zip", "/c.zip" }, gateway.Requests.Select(item => item.Uri.AbsolutePath).ToArray());
            CollectionAssert.AreEqual(companionStarted ? new[] { b, a, c, d } : new[] { b, a, d }, submitted.SelectMany(md5s => md5s).ToArray());
            Assert.AreEqual(companionStarted ? CollectionSummary(6, 2, 4, 0, 0, 0, extraInstalled: 1) : CollectionSummary(6, 2, 3, 0, 1, 0, extraInstalled: 1, reasons: (0, 0, 0, 1, 0)),
                dialogs.Messages.Single().MessageBoxText);
        }
        finally
        {
            foreach ((TaskCompletionSource Started, TaskCompletionSource Release) entry in pending.Values) { entry.Release.TrySetResult(); }
            await operation;
        }
    }

    /// <summary>先行適用と部分受信の終端を待ち、本体探索中・適用待ちの差分と完読済みの対象外譜面を最終受付へ一度だけ渡します。終了や先行適用の故障が先なら最終受付を開始せず、最終受付中の終了では適用と回収の実終端まで待って先行確定を保ちます。</summary>
    [TestMethod]
    [DataRow("cancel")]
    [DataRow("cancel-then-shutdown")]
    [DataRow("failure")]
    [DataRow("fault")]
    [DataRow("shutdown")]
    public async Task CollectionDeferredApply_UsesAcquiredInputsAfterCancellation(string terminal)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        using var body = new StagedBodyStream();
        using var partial = new StagedBodyStream();
        using var releaseCleanup = new ManualResetEventSlim();
        bool finalShutdown = terminal == "cancel-then-shutdown";
        bool expectsFinal = terminal == "cancel" || finalShutdown;
        string a = CollectionMd5s[0], b = CollectionMd5s[1], c = CollectionMd5s[2], missing = CollectionMd5s[3], extra = CollectionMd5s[4];
        string prior = CollectionMd5s[5];
        var priorCommitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateway = new CollectionGateway(files.RootDirectory, async (uri, _) =>
        {
            switch (uri.AbsolutePath)
            {
                case "/a.zip": return CollectionResponse(uri, "a");
                case "/prior.zip": return CollectionResponse(uri, "f");
                case "/body.zip": return CollectionResponse(uri, body, uri);
                case "/b.zip":
                    await releaseB.Task;
                    return CollectionResponse(uri, "be");
                case "/partial.zip": return CollectionResponse(uri, partial, uri);
                default: throw new AssertFailedException("取消後に新しい候補を要求しました。");
            }
        });
        var early = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseEarly = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var final = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFinal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finalCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanupEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var original = new IOException("先行適用の故障");
        IReadOnlyList<PlaylistCollectionInstallChoice>? beforeCancellation = null;
        int finalCalls = 0;
        var install = new CollectionInstall
        {
            CurrentOwned = md5 => md5 == prior && priorCommitted.Task.IsCompleted,
            Inspect = bytes => CollectionArtifact(bytes, installable: bytes is "be" or "f"),
            BeforeDispose = finalShutdown ? () =>
            {
                cleanupEntered.TrySetResult();
                releaseCleanup.Wait();
            }
            : null,
            Apply = async (choices, keep, token) =>
            {
                Assert.IsFalse(keep);
                if (choices.Any(choice => choice.Md5 == prior))
                {
                    priorCommitted.TrySetResult();
                    return CollectionInstallResult(owned: [prior]);
                }
                if (choices.Any(choice => choice.Md5 == b))
                {
                    beforeCancellation = choices;
                    early.TrySetResult(token);
                    await releaseEarly.Task;
                    if (terminal == "failure") { return CollectionInstallResult() with { Failure = original }; }
                    if (terminal == "fault") { throw original; }
                }
                return CollectionInstallResult();
            },
            ApplyFinal = async (choices, acquired, token) =>
            {
                Interlocked.Increment(ref finalCalls);
                CollectionAssert.AreEqual(new[] { a, b }, choices.Select(choice => choice.Md5).ToArray());
                Assert.IsTrue(choices.All(choice => choice.Body == null));
                Assert.AreSame(beforeCancellation!.Single(choice => choice.Md5 == b).Chart, choices[1].Chart);
                CollectionAssert.AreEquivalent(new[] { a, b, extra, prior }, acquired.SelectMany(artifact => artifact.Md5s).ToArray());
                using CancellationTokenRegistration registration = token.Register(() => finalCanceled.TrySetResult());
                final.TrySetResult(token);
                await releaseFinal.Task;
                if (token.IsCancellationRequested) { return CollectionInstallResult(); }
                return CollectionInstallResult(owned: [b], pending: [a]) with { NewlyOwnedPackageMd5s = new HashSet<string> { b, extra } };
            }
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(3, "Urls"));
        var progress = new ConcurrentQueue<PlaylistUrlDownloadStatusSnapshot>();
        workspace.PlaylistUrlDownloadStatusChanged += (_, status) => progress.Enqueue(status);
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync(
            [CollectionRow(missing), CollectionRow(prior, "https://files.invalid/prior.zip"), CollectionRow(a, "https://files.invalid/body.zip", "https://files.invalid/a.zip"),
             CollectionRow(b, diff: "https://files.invalid/b.zip"), CollectionRow(c, "https://files.invalid/partial.zip")]);
        try
        {
            partial.Release[0].TrySetResult(12);
            await TestUiDispatcherHost.AwaitNotificationAsync(Task.WhenAll(body.Started[0].Task, partial.Started[1].Task, priorCommitted.Task), operation, "collection.prior-body-and-partial")
                .WaitAsync(TestContext.CancellationToken);
            releaseB.TrySetResult();
            await TestUiDispatcherHost.AwaitNotificationAsync(early.Task, operation, "collection.intermediate-apply")
                .WaitAsync(TestContext.CancellationToken);
            if (terminal == "shutdown") { workspace.RequestPlaylistUrlShutdown(); }
            else { workspace.CancelPlaylistUrlDownload(); }
            Assert.IsTrue((await early.Task).IsCancellationRequested);
            await TestUiDispatcherHost.AwaitNotificationAsync(Task.WhenAll(body.Cancelled.Task, partial.Cancelled.Task), operation, "collection.transfer-cancel")
                .WaitAsync(TestContext.CancellationToken);
            releaseEarly.TrySetResult();
            Assert.IsFalse(workspace.WaitForPlaylistUrlIdleAsync().IsCompleted);
            Assert.IsFalse(install.Disposed);
            Assert.AreEqual(0, Volatile.Read(ref finalCalls));

            body.Terminal.TrySetResult();
            partial.Terminal.TrySetResult();
            if (expectsFinal)
            {
                await TestUiDispatcherHost.AwaitNotificationAsync(final.Task, operation, "collection.final-after-cancel")
                    .WaitAsync(TestContext.CancellationToken);
                Assert.IsFalse(progress.Last().CanCancel);
                Assert.IsTrue(progress.Last().Activities.Any(activity => activity.Stage == PlaylistCollectionStage.Install));
                workspace.CancelPlaylistUrlDownload();
                CancellationToken finalToken = await final.Task;
                Assert.IsTrue(finalToken.CanBeCanceled);
                Assert.IsFalse(finalToken.IsCancellationRequested);
                Assert.IsTrue(body.IsDisposed && partial.IsDisposed);
                if (finalShutdown)
                {
                    workspace.RequestPlaylistUrlShutdown();
                    await TestUiDispatcherHost.AwaitNotificationAsync(finalCanceled.Task, operation, "collection.shutdown-after-user-cancel")
                        .WaitAsync(TestContext.CancellationToken);
                    Assert.IsTrue(finalToken.IsCancellationRequested);
                    Assert.IsFalse(workspace.WaitForPlaylistUrlIdleAsync().IsCompleted);
                    Assert.IsFalse(install.Disposed);
                }
            }
            releaseFinal.TrySetResult();
            if (finalShutdown)
            {
                await TestUiDispatcherHost.AwaitNotificationAsync(cleanupEntered.Task, operation, "collection.shutdown-input-cleanup")
                    .WaitAsync(TestContext.CancellationToken);
                Assert.IsFalse(workspace.WaitForPlaylistUrlIdleAsync().IsCompleted);
                Assert.HasCount(3, Directory.GetFiles(files.RootDirectory, "*.zip", SearchOption.AllDirectories));
                Assert.IsTrue(install.IsOwned(prior));
                Assert.IsEmpty(dialogs.Messages);
                releaseCleanup.Set();
            }
            if (terminal == "fault")
            {
                Assert.AreSame(original, await Assert.ThrowsExactlyAsync<IOException>(() => operation).WaitAsync(TestContext.CancellationToken));
            }
            else { await operation.WaitAsync(TestContext.CancellationToken); }

            Assert.IsTrue(install.Disposed);
            Assert.AreEqual(expectsFinal ? 1 : 0, finalCalls);
            Assert.IsTrue(install.IsOwned(prior));
            CollectionAssert.AreEquivalent(new[] { "a", "be", "f" }, install.Inspections.ToArray());
            CollectionAssert.AreEquivalent(new[] { "/a.zip", "/body.zip", "/b.zip", "/partial.zip", "/prior.zip" },
                gateway.Requests.Select(request => request.Uri.AbsolutePath).ToArray());
            Assert.IsEmpty(Directory.EnumerateFiles(files.RootDirectory, "*.zip", SearchOption.AllDirectories));
            if (terminal == "cancel")
            {
                Assert.AreEqual(CollectionSummary(5, 0, 2, 1, 1, 1, extraInstalled: 1), dialogs.Messages.Single().MessageBoxText);
            }
            else if (terminal is "failure" or "fault")
            {
                Assert.AreEqual(CollectionSummary(5, 0, 1, 0, 1, 0, installFailed: terminal == "failure"),
                    dialogs.Messages.Single().MessageBoxText);
            }
            if (terminal == "shutdown" || finalShutdown) { Assert.IsEmpty(dialogs.Messages); }
        }
        finally
        {
            releaseB.TrySetResult();
            releaseEarly.TrySetResult();
            releaseFinal.TrySetResult();
            releaseCleanup.Set();
            body.Release[0].TrySetResult(0);
            body.Terminal.TrySetResult();
            partial.Release[1].TrySetResult(0);
            partial.Terminal.TrySetResult();
            try { await operation; }
            catch (IOException failure) when (ReferenceEquals(failure, original)) { }
        }
    }

    /// <summary>BMS SEARCHで差分・本体から対象譜面を探し、通常候補が不成立のときだけ追加素材を照合します。</summary>
    [TestMethod]
    [DataRow(true, true)]
    [DataRow(false, true)]
    [DataRow(false, false)]
    public async Task CollectionBmsSearch_TriesAdditionalAfterNormalCandidates(bool hasDiff, bool bodyMatches)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        string diff = hasDiff ? """,{"url":"https://diff.invalid/target.zip"}""" : "";
        var http = new CollectionLookupHttp((uri, _) => uri.AbsolutePath switch
        {
            var path when path == "/v1/patterns/" + md5 => Task.FromResult($$"""
                {"bms":{"id":"song"},"downloads":[{"url":"https://extra.invalid/pattern.zip","type":"ADDITIONAL"}{{diff}}]}
                """),
            "/v1/bmses/song" => Task.FromResult("""
                {"id":"song","downloads":[{"url":"https://extra.invalid/work.zip","name":"追加BGA"},{"url":"https://body.invalid/target.zip"}]}
                """),
            _ => throw new AssertFailedException("想定外のメタ照会 " + uri)
        });
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(CollectionResponse(uri, uri.Host switch
        {
            "extra.invalid" => uri.AbsolutePath == "/pattern.zip" ? "a" : "c",
            "body.invalid" => bodyMatches ? "a" : "b",
            "diff.invalid" => "a",
            _ => throw new AssertFailedException("想定外の配布物取得 " + uri)
        })));
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "BmsSearch"), http);

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5)]).WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { "/v1/patterns/" + md5, "/v1/bmses/song" }, http.Requests.Select(uri => uri.AbsolutePath).ToArray());
        string[] expectedPaths = hasDiff || bodyMatches ? ["/target.zip"] : ["/target.zip", "/work.zip", "/pattern.zip"];
        CollectionAssert.AreEqual(expectedPaths, gateway.Requests.Select(request => request.Uri.AbsolutePath).ToArray());
        Assert.AreEqual(hasDiff ? "diff.invalid" : "body.invalid", gateway.Requests.First().Uri.Host);
        CollectionAssert.AreEqual(hasDiff || bodyMatches ? new[] { "a" } : new[] { "b", "c", "a" }, install.Inspections.ToArray());
        Assert.AreEqual(md5, install.Applies.Single().Choices.Single().Md5);
        Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>BMS SEARCHの作品照会が転送後429でも適合差分を導入し、過負荷の実ホストだけを停止します。診断は失敗した照会の対象・取得元・実ホスト・状態を1行で示します。</summary>
    [TestMethod]
    public async Task CollectionPartialLookup_UsesTheDifferenceAndStopsTheRedirectedHost()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], b = CollectionMd5s[1];
        const string blocked = "https://paused.invalid";
        var http = new CollectionLookupHttp((uri, _) => uri.AbsolutePath switch
        {
            var path when path.EndsWith(a, StringComparison.Ordinal) => Task.FromResult(
                "{\"file\":{\"hashMd5\":\"" + a + "\"},\"bms\":{\"id\":\"first\"},"
                + "\"downloads\":[{\"url\":\"https://diff.invalid/a.zip\"}]}"),
            "/v1/bmses/first" => throw new AppHttpRequestException(HttpStatusCode.TooManyRequests, new Uri(blocked + "/metadata")),
            var path when path.EndsWith(b, StringComparison.Ordinal) => Task.FromResult(
                "{\"downloads\":[{\"url\":\"" + blocked + "/ignored.zip\"},{\"url\":\"https://other.invalid/b.zip\"}]}"),
            _ => throw new AssertFailedException("想定外のメタ照会 " + uri)
        });
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            "https://diff.invalid/a.zip" => CollectionResponse(uri, "a"),
            "https://other.invalid/b.zip" => CollectionResponse(uri, "b"),
            _ => throw new AssertFailedException("想定外の配布物取得 " + uri)
        }));
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        var diagnostics = new ConcurrentQueue<string>();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "BmsSearch"),
            http, diagnostics.Enqueue);

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(a), CollectionRow(b)]).WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { "/v1/patterns/" + a, "/v1/bmses/first", "/v1/patterns/" + b },
            http.Requests.Select(uri => uri.AbsolutePath).ToArray());
        CollectionAssert.AreEqual(new[] { "diff.invalid", "other.invalid" }, gateway.Requests.Select(entry => entry.Uri.Host).ToArray());
        CollectionAssert.AreEqual(new[] { a, b }, install.Applies.SelectMany(batch => batch.Choices).Select(item => item.Md5).ToArray());
        Assert.IsTrue(install.Applies.All(batch => !batch.KeepUnresolved));
        Assert.IsTrue(diagnostics.Any(message => message.Contains("paused_host host=paused.invalid", StringComparison.Ordinal)));
        Assert.AreEqual("playlist_collection candidate_failed source=BmsSearch host=paused.invalid md5=" + a + " status=429",
            diagnostics.Single(message => message.StartsWith("playlist_collection candidate_failed", StringComparison.Ordinal)));
        Assert.AreEqual(CollectionSummary(2, 0, 2, 0, 0, 0, stoppedHost: "paused.invalid"), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>成功応答の本文受信に失敗すると、要求元の譜面・取得元・実応答ホスト・受信例外の型を一行で記録し、URLと例外本文を残しません。</summary>
    [TestMethod]
    public async Task CollectionResponseReadFailure_LogsFinalHostAndExceptionType()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        Uri request = new("https://entry.invalid/archive.zip?ticket=request-secret");
        Uri final = new("https://cdn.invalid/private/archive.zip?key=response-secret");
        using var stream = new FailingDownloadStream(new IOException("response read secret"), failOnDispose: false);
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) =>
            Task.FromResult(CollectionResponse(uri, stream, final, mediaType: "application/zip")));
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        var diagnostics = new ConcurrentQueue<string>();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"),
            log: diagnostics.Enqueue);

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5, request.AbsoluteUri)]).WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual(request, gateway.Requests.Single().Uri);
        Assert.AreEqual("playlist_collection candidate_failed source=Urls host=cdn.invalid md5=" + md5 + " exception=CollectionContentReadException",
            diagnostics.Single(message => message.StartsWith("playlist_collection candidate_failed", StringComparison.Ordinal)));
        Assert.AreEqual(CollectionSummary(1, 0, 0, 0, 1, 0, reasons: (0, 0, 1, 0, 0)), dialogs.Messages.Single().MessageBoxText);
        Assert.IsTrue(stream.WasDisposed);
        Assert.IsEmpty(Directory.EnumerateFiles(files.RootDirectory, "*.zip", SearchOption.AllDirectories));
    }

    /// <summary>初段で実際に登録済みの保留を返された場合はその件数を保持し、本体を探さず再提出しません。</summary>
    [TestMethod]
    public async Task CollectionExistingPendingReceipt_DoesNotSearchOrApplyAgain()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0];
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => uri.AbsolutePath == "/a-diff.zip"
            ? Task.FromResult(CollectionResponse(uri, "a"))
            : throw new AssertFailedException("すでに登録済みの保留を再探索しました。"));
        var install = new CollectionInstall
        {
            Inspect = bytes => CollectionArtifact(bytes, installable: false),
            Apply = (_, keep, _) =>
            {
                Assert.IsFalse(keep);
                return Task.FromResult(CollectionInstallResult(pending: [a]));
            }
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls", "Konmai"));

        await workspace.RunPlaylistExternalPackageLookupAsync(
            [CollectionRow(a, "https://files.invalid/ignore-body.zip", "https://files.invalid/a-diff.zip")]).WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual("/a-diff.zip", gateway.Requests.Single().Uri.AbsolutePath);
        Assert.AreEqual(a, install.Applies.Single().Choices.Single().Md5);
        Assert.AreEqual(CollectionSummary(1, 0, 0, 1, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>索引の作品ページでは最初の不完全な譜面に続く通常配布を追加素材より先に試します。パッケージと追加素材は実MD5を含む新規導入可能な作品、明示本体は不足音源による補完も受け付けます。</summary>
    [TestMethod]
    [DataRow("package")]
    [DataRow("package-page")]
    [DataRow("body")]
    [DataRow("additional")]
    [DataRow("additional-page")]
    public async Task CollectionPackageBody_RequiresSelectedMd5InTheInstallableWork(string source)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool explicitBody = source == "body";
        bool packagePage = source == "package-page";
        bool page = source is "additional-page" or "package-page";
        bool sameLookup = source is "additional" or "additional-page";
        string md5 = CollectionMd5s[0];
        ChartPackage difference = CreateCollectionAudioPackage(files.RootDirectory, "diff", md5, hasSound: false);
        ChartPackage nonInstallableCopy = CreateCollectionAudioPackage(files.RootDirectory, "copy", md5, hasSound: false);
        ChartPackage unrelated = CreateCollectionAudioPackage(files.RootDirectory, "unrelated", CollectionMd5s[1], hasSound: true);
        ChartPackage actual = CreateCollectionAudioPackage(files.RootDirectory, "actual", md5, hasSound: true);
        var chart = new PlaylistCollectionArtifact([difference], new HashSet<ChartPackage>(), 100);
        var mixed = new PlaylistCollectionArtifact([nonInstallableCopy, unrelated], new HashSet<ChartPackage> { unrelated }, 100);
        var matched = new PlaylistCollectionArtifact([actual], new HashSet<ChartPackage> { actual }, 100);
        Assert.IsTrue(mixed.MatchesBody(chart, md5), "音源だけを照合すると混成パッケージの別作品が一致する入力を使います。");

        var http = new CollectionLookupHttp((uri, _) => Task.FromResult(uri.Host switch
        {
            "api.bmssearch.net" when page => """{"downloads":[{"type":"ADDITIONAL","url":"https://bmssearch.net/bmses/materials"},{"type":"DIFF","url":"https://files.invalid/diff.zip"}]}""",
            "api.bmssearch.net" => """{"downloads":[{"type":"ADDITIONAL","url":"https://files.invalid/mixed.zip"},{"type":"ADDITIONAL","url":"https://files.invalid/matched.zip"},{"type":"DIFF","url":"https://files.invalid/diff.zip"}]}""",
            "gingerrush.com" when packagePage => """{"downloadURL":"https://bmssearch.net/bmses/materials"}""",
            "gingerrush.com" => "{\"downloadURL\":\"https://files.invalid/mixed.zip\"}",
            "bms.alvorna.com" when !explicitBody => "{\"result\":\"success\",\"data\":{\"song_url\":\"https://files.invalid/matched.zip\"}}",
            "lr2ir.com" when explicitBody => "{\"chart\":{\"body_url\":\"https://files.invalid/matched.zip\"}}",
            _ => throw new AssertFailedException("不要なメタ照会 " + uri)
        }));
        string pagePrefix = packagePage ? """{"type":"ADDITIONAL","url":"https://files.invalid/extra.zip"},{"type":"CORE","url":"https://files.invalid/diff.zip"},""" : "";
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri.Host == "bmssearch.net"
            ? CollectionTextResponse(uri, $$"""<script type="application/json">{"id":"materials","downloads":[{{pagePrefix}}{"type":"CORE","url":"https://files.invalid/mixed.zip"},{"type":"CORE","url":"https://files.invalid/matched.zip"}]}</script>""", "text/html")
            : CollectionResponse(uri, uri.AbsolutePath)));
        var install = new CollectionInstall
        {
            Inspect = bytes => bytes switch
            {
                "/diff.zip" => chart,
                "/mixed.zip" => mixed,
                "/matched.zip" => explicitBody ? mixed : matched,
                _ => throw new AssertFailedException("不要な検査 " + bytes)
            },
            Apply = (choices, keep, _) =>
            {
                PlaylistCollectionInstallChoice choice = choices.Single();
                if (!keep)
                {
                    Assert.IsNull(choice.Body);
                    Assert.AreEqual(sameLookup || packagePage ? 1 : 0, http.Requests.Count);
                    return Task.FromResult(CollectionInstallResult());
                }
                Assert.AreSame(explicitBody ? mixed : matched, choice.Body);
                Assert.AreEqual(!explicitBody, choice.BodyRequiresSelectedMd5);
                return Task.FromResult(CollectionInstallResult(owned: [md5]));
            }
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs,
            () => packagePage ? CollectionOptions(1, "GingerRush") : sameLookup ? CollectionOptions(1, "BmsSearch")
                : CollectionOptions(1, "Urls", "GingerRush", explicitBody ? "Lr2Ir" : "Konmai"), http);

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5, null, "https://files.invalid/diff.zip")])
            .WaitAsync(TestContext.CancellationToken);

        string[] expected = packagePage ? ["/bmses/materials", "/diff.zip", "/mixed.zip", "/matched.zip"]
            : page ? ["/diff.zip", "/bmses/materials", "/mixed.zip", "/matched.zip"] : ["/diff.zip", "/mixed.zip", "/matched.zip"];
        CollectionAssert.AreEqual(expected, gateway.Requests.Select(item => item.Uri.AbsolutePath).ToArray());
        Assert.AreEqual(2, install.Applies.Count);
        Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>検査の内部故障と途中ファイルの回収不良は通常の候補失敗へ変換せず、次の配布物を開始しません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionInspectFailure_StopsBeforeTheNextCandidate(bool cleanup)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        var inspectionError = new InvalidDataException("Unexpected collection inspection failure.");
        var cleanupError = new IOException("Collection input cleanup failure.");
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) =>
        {
            Assert.AreEqual("/first.zip", uri.AbsolutePath);
            return Task.FromResult(cleanup
                ? CollectionResponse(uri, new MemoryStream([1, 2, 3]), uri)
                : CollectionResponse(uri, "a"));
        })
        { DeleteFailure = cleanup ? cleanupError : null };
        var install = new CollectionInstall { Inspect = _ => throw inspectionError };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs,
            () => new PlaylistUrlAcquisitionOptionsSnapshot { CollectionConcurrency = 1, EnabledCollectionSources = ["Urls"], MaxFileSizeBytes = 2 });

        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5, "https://files.invalid/first.zip"),
            CollectionRow(md5, "https://files.invalid/next.zip")]);
        if (cleanup)
        {
            AggregateException failure = await Assert.ThrowsExactlyAsync<AggregateException>(() => operation);
            Assert.IsTrue(failure.Flatten().InnerExceptions.Contains(cleanupError));
            Assert.IsEmpty(install.Inspections);
        }
        else
        {
            Assert.AreSame(inspectionError, await Assert.ThrowsExactlyAsync<InvalidDataException>(() => operation));
            Assert.AreEqual("a", install.Inspections.Single());
        }
        Assert.IsTrue(install.Disposed);
        Assert.IsEmpty(install.Applies);
        Assert.AreEqual(1, gateway.Requests.Count);
        Assert.AreEqual(CollectionSummary(1, 0, 0, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
        Assert.AreEqual(MessageBoxImage.Warning, dialogs.Messages.Single().Icon);
    }

    /// <summary>最初の索引書庫から拾った同梱差分にも、同じ書庫・後続書庫双方の本体照合で索引の役割を保持します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionFirstIndexPackage_KeepsItsRoleForBothSelectedCharts(bool selectedBodyInFirst)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], b = CollectionMd5s[1];
        ChartPackage diffA = CreateCollectionAudioPackage(files.RootDirectory, "diff-a", a, false);
        ChartPackage diffB = CreateCollectionAudioPackage(files.RootDirectory, "diff-b", b, false);
        ChartPackage unrelated = CreateCollectionAudioPackage(files.RootDirectory, "other", CollectionMd5s[2], true);
        ChartPackage bodyA = CreateCollectionAudioPackage(files.RootDirectory, "body-a", a, true);
        ChartPackage bodyB = CreateCollectionAudioPackage(files.RootDirectory, "body-b", b, true);
        var matched = new PlaylistCollectionArtifact([bodyA, bodyB], new HashSet<ChartPackage> { bodyA, bodyB }, 100);
        var mixed = new PlaylistCollectionArtifact([diffA, diffB, unrelated], new HashSet<ChartPackage> { unrelated }, 100);
        PlaylistCollectionArtifact first = selectedBodyInFirst ? matched : mixed;
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(CollectionResponse(uri, uri.AbsolutePath)));
        var lookup = new CollectionLookupHttp((uri, _) => Task.FromResult(uri.Host switch
        {
            "gingerrush.com" => "{\"downloadURL\":\"https://files.invalid/first.zip\"}",
            "bms.alvorna.com" => "{\"result\":\"success\",\"data\":{\"song_url\":\"https://files.invalid/next.zip\"}}",
            _ => throw new AssertFailedException("不要なメタ照会 " + uri)
        }));
        var install = new CollectionInstall
        {
            Inspect = bytes => bytes == "/first.zip" ? first : matched,
            Apply = (choices, keep, _) =>
            {
                if (!keep)
                {
                    CollectionAssert.AreEqual(new[] { a, b }, choices.Select(choice => choice.Md5).ToArray());
                    Assert.IsTrue(choices.All(choice => choice.Chart == first && choice.Body == null));
                    return Task.FromResult(CollectionInstallResult());
                }
                Assert.IsTrue(choices.All(choice => choice.Body == matched && choice.BodyRequiresSelectedMd5));
                return Task.FromResult(CollectionInstallResult(owned: choices.Select(choice => choice.Md5).ToArray()));
            }
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs,
            () => CollectionOptions(1, "GingerRush", "Konmai"), lookup);

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(a), CollectionRow(b)]).WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(selectedBodyInFirst ? new[] { "/first.zip" } : new[] { "/first.zip", "/next.zip" },
            install.Inspections.ToArray());
        Assert.AreEqual(CollectionSummary(2, 0, 2, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>通常候補を掲載順で先に試し、64件の残り枠で追加素材も一件ずつ数え、実体のサイズ上限を守ります。</summary>
    [TestMethod]
    [DataRow(62)]
    [DataRow(63)]
    [DataRow(64)]
    public async Task CollectionPage_CountsAdditionalLinksAfterNormalCandidates(int normalCount)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        var page = new Uri("https://bmssearch.net/bmses/current");
        var downloads = new[] { new { name = "追加素材", url = "https://files.invalid/large.zip" }, new { name = "追加素材", url = "https://files.invalid/target.zip" } }
            .Concat(Enumerable.Range(0, normalCount).Select(i => new { name = "本体", url = $"https://files.invalid/{i}.zip" }));
        string html = "<script type='application/json'>" + System.Text.Json.JsonSerializer.Serialize(new { id = "current", downloads }) + "</script>";
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri == page ? CollectionTextResponse(page, html, "text/html")
            : uri.AbsolutePath == "/large.zip" ? CollectionResponse(uri, "oversized")
            : uri.AbsolutePath == "/target.zip" ? CollectionResponse(uri, "a")
            : throw new HttpRequestException("missing", null, HttpStatusCode.NotFound)));
        var dialogs = new RecordingPlaylistUrlDialogService();
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs,
            () => new PlaylistUrlAcquisitionOptionsSnapshot { CollectionConcurrency = 1, EnabledCollectionSources = ["Urls"], MaxFileSizeBytes = 1 });

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5, page.AbsoluteUri)]).WaitAsync(TestContext.CancellationToken);

        string[] expected = [page.AbsolutePath, .. Enumerable.Range(0, normalCount).Select(i => $"/{i}.zip"), .. new[] { "/large.zip", "/target.zip" }.Take(64 - normalCount)];
        CollectionAssert.AreEqual(expected, gateway.Requests.Select(item => item.Uri.AbsolutePath).ToArray());
        CollectionAssert.AreEqual(normalCount == 62 ? new[] { "a" } : Array.Empty<string>(), install.Inspections.ToArray());
        Assert.AreEqual(normalCount == 62 ? CollectionSummary(1, 0, 1, 0, 0, 0)
            : CollectionSummary(1, 0, 0, 0, 1, 0, reasons: normalCount == 63 ? (0, 1, 0, 0, 0) : (1, 0, 0, 0, 0)), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>先に深さを使い切った共有ページを、同一開始の短い枝と別の開始行から本文を再受信せず再評価します。追加素材の経路にも同じ深さ上限を適用します。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task CollectionPageDepth_AllowsAShallowerPathToAReceivedPage(bool sameRoot, bool additionalOnly)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        const string origin = "https://www.mediafire.com";
        string a = CollectionMd5s[0];
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) =>
        {
            if (uri.AbsolutePath == "/selected.zip") { return Task.FromResult(CollectionResponse(uri, "a")); }
            if (uri.Host == "bmssearch.net")
            {
                return Task.FromResult(CollectionTextResponse(uri,
                    """<a href="https://www.mediafire.com/file/id/one.zip">追加BGA</a>""", "text/html"));
            }
            string[] links = uri.AbsolutePath switch
            {
                "/root" => sameRoot ? ["/one", "/shared"] : ["/one"],
                "/one" or "/file/id/one.zip" => ["/two"],
                "/two" => ["/three"],
                "/three" => ["/shared"],
                "/shared" => ["https://download1.mediafire.com/selected.zip"],
                _ => throw new AssertFailedException("不要な配布候補 " + uri)
            };
            string html = string.Concat(links.Select(path => $"<a class='popsok' href='{path}'>Download</a>"));
            return Task.FromResult(CollectionTextResponse(uri, html, "text/html"));
        });
        var dialogs = new RecordingPlaylistUrlDialogService();
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));
        object[] rows = additionalOnly ? [CollectionRow(a, "https://bmssearch.net/bmses/root")] : sameRoot
            ? [CollectionRow(a, origin + "/root")] : [CollectionRow(a, origin + "/root"), CollectionRow(a, origin + "/shared")];

        await workspace.RunPlaylistExternalPackageLookupAsync(rows).WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(additionalOnly ? new[] { "/bmses/root", "/file/id/one.zip", "/two", "/three", "/shared" }
                : new[] { "/root", "/one", "/two", "/three", "/shared", "/selected.zip" },
            gateway.Requests.Select(item => item.Uri.AbsolutePath).ToArray());
        Assert.AreEqual(additionalOnly ? CollectionSummary(1, 0, 0, 0, 1, 0) : CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>後段の二つの枝で中継を含む64件目の追加素材を採用します。別枝で試した本体の再掲、初段の不成立差分、別の行の明示本体はこの枠を消費しません。</summary>
    [TestMethod]
    [DataRow(31)]
    [DataRow(32)]
    public async Task CollectionBodySearch_SharesThePageBudgetAcrossBranches(int rightCount)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        const string work = "https://bmssearch.net/bmses/";
        const string file = "https://files.invalid/";
        string md5 = CollectionMd5s[0];
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri.AbsolutePath switch
        {
            "/bmses/root" => CollectionWorkResponse(uri, [("DIFF", work + "left"), ("DIFF", work + "right")]),
            "/bmses/left" => CollectionWorkResponse(uri, [("DIFF", file + "failed.zip"),
                .. Enumerable.Range(0, 30).Select(i => ("CORE", file + $"left-{i}.zip"))]),
            "/bmses/right" => CollectionWorkResponse(uri, [("ADDITIONAL", file + "extra.zip"), ("DIFF", file + "chart.zip"), ("CORE", file + "left-0.zip"),
                .. Enumerable.Range(0, rightCount).Select(i => ("CORE", file + $"right-{i}.zip"))]),
            "/chart.zip" or "/extra.zip" or "/independent.zip" => CollectionResponse(uri, uri.AbsolutePath),
            _ => throw new HttpRequestException("missing", null, HttpStatusCode.NotFound)
        }));
        CollectionInstall install = CreateCollectionBodySearchInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5, diff: work + "root"), CollectionRow(md5, file + "independent.zip")])
            .WaitAsync(TestContext.CancellationToken);

        bool usedAdditional = rightCount == 31;
        string chosen = usedAdditional ? "/extra.zip" : "/independent.zip";
        string[] expected = ["/bmses/root", "/bmses/left", "/failed.zip", "/bmses/right", "/chart.zip",
            .. Enumerable.Range(0, 30).Select(i => $"/left-{i}.zip"), .. Enumerable.Range(0, rightCount).Select(i => $"/right-{i}.zip"), chosen];
        CollectionAssert.AreEqual(expected, gateway.Requests.Select(item => item.Uri.AbsolutePath).ToArray());
        CollectionAssert.AreEqual(new[] { "/chart.zip", chosen }, install.Inspections.ToArray());
        PlaylistCollectionInstallChoice choice = install.Applies.Single(batch => batch.KeepUnresolved).Choices.Single();
        Assert.IsNotNull(choice.Body);
        Assert.AreEqual(usedAdditional, choice.BodyRequiresSelectedMd5);
        Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>初段で取得した差分に本体が必要なときも、元の作品ページから深さ4の追加素材を採用し、深さ5へ要求しません。別の浅い枝からの既読ページは再受信せずに使えます。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task CollectionBodySearch_UsesOriginalDepthAndRevisitsShallowerPages(bool deep, bool shorterBranch)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        const string work = "https://bmssearch.net/bmses/root";
        const string shared = "/file/shared/shared.zip";
        const string media = "https://www.mediafire.com";
        string md5 = CollectionMd5s[0];
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) =>
        {
            if (uri.AbsolutePath is "/chart.zip" or "/body.zip") { return Task.FromResult(CollectionResponse(uri, uri.AbsolutePath)); }
            if (uri.AbsoluteUri == work)
            {
                var links = new List<(string, string)> { ("DIFF", "https://files.invalid/chart.zip"), ("ADDITIONAL", media + "/file/start/start.zip") };
                if (shorterBranch) { links.Add(("ADDITIONAL", media + shared)); }
                return Task.FromResult(CollectionWorkResponse(uri, links));
            }
            string next = uri.AbsolutePath switch
            {
                "/file/start/start.zip" => "/two",
                "/two" => deep ? "/three" : shared,
                "/three" => shared,
                shared => "https://download1.mediafire.com/body.zip",
                _ => throw new AssertFailedException("不要な本体候補 " + uri)
            };
            return Task.FromResult(CollectionTextResponse(uri, $"<a class='popsok' href='{next}'>Download</a>", "text/html"));
        });
        CollectionInstall install = CreateCollectionBodySearchInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5, diff: work)]).WaitAsync(TestContext.CancellationToken);

        bool found = !deep || shorterBranch;
        string[] expected = ["/bmses/root", "/chart.zip", "/file/start/start.zip", "/two", .. (deep ? new[] { "/three" } : []),
            shared, .. (found ? new[] { "/body.zip" } : [])];
        CollectionAssert.AreEqual(expected, gateway.Requests.Select(item => item.Uri.AbsolutePath).ToArray());
        PlaylistCollectionInstallChoice choice = install.Applies.Single(batch => batch.KeepUnresolved).Choices.Single();
        Assert.AreEqual(found, choice.Body != null);
        Assert.AreEqual(found ? CollectionSummary(1, 0, 1, 0, 0, 0) : CollectionSummary(1, 0, 0, 0, 1, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>初段の深さ4で受信した差分ページの本体リンクを後段の短い枝から使います。初段だけで転送先が祖先へ戻る場合も、循環しない後段で本体を取得します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionBodySearch_UsesShallowLinkToDifferencePageReadAtDepthLimit(bool redirectsToDeepAncestor)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        const string work = "https://bmssearch.net/bmses/";
        const string file = "https://files.invalid/";
        string md5 = CollectionMd5s[0];
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri.AbsolutePath switch
        {
            "/bmses/root" => CollectionWorkResponse(uri, [("DIFF", work + "one"), ("DIFF", file + "chart.zip"), ("DIFF", work + "shared")]),
            "/bmses/one" => CollectionWorkResponse(uri, [("DIFF", work + "two")]),
            "/bmses/two" => CollectionWorkResponse(uri, [("DIFF", work + "three")]),
            "/bmses/three" => CollectionWorkResponse(uri, [("DIFF", work + "shared")]),
            "/bmses/shared" => CollectionWorkResponse(uri, [("CORE", file + "body.zip")], redirectsToDeepAncestor ? new Uri(work + "one") : null),
            "/chart.zip" or "/body.zip" => CollectionResponse(uri, uri.AbsolutePath),
            _ => throw new AssertFailedException("不要な配布候補 " + uri)
        }));
        CollectionInstall install = CreateCollectionBodySearchInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5, diff: work + "root")]).WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { "/bmses/root", "/bmses/one", "/bmses/two", "/bmses/three", "/bmses/shared", "/chart.zip", "/body.zip" },
            gateway.Requests.Select(item => item.Uri.AbsolutePath).ToArray());
        Assert.IsNotNull(install.Applies.Single(batch => batch.KeepUnresolved).Choices.Single().Body);
        Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>各段で同じ差分を繰り返し掲載しても、祖先の要求URIまたは転送後URIへ戻る枝は本体探索の中継に数えず、通常本体63件の後で64件目の追加素材を受け付けます。</summary>
    [TestMethod]
    [DataRow("start")]
    [DataRow("root")]
    [DataRow("loop")]
    public async Task CollectionBodySearch_SkipsDifferenceRoutesBackToAncestors(string ancestor)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        const string work = "https://bmssearch.net/bmses/";
        const string file = "https://files.invalid/";
        string md5 = CollectionMd5s[0];
        string[] normal = [.. Enumerable.Range(0, 63).Select(i => $"normal-{i}.zip")];
        static IEnumerable<(string, string)> RepeatedDifference(string page) =>
            Enumerable.Range(0, 24).Select(i => ("DIFF", page + "#mirror-" + i));
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri.AbsolutePath switch
        {
            "/bmses/start" => CollectionWorkResponse(uri, [.. RepeatedDifference(work + "branch"), ("DIFF", file + "chart.zip"), ("ADDITIONAL", file + "extra.zip"),
                .. normal.Select(name => ("CORE", file + name))], new Uri(work + "root")),
            "/bmses/branch" => CollectionWorkResponse(uri, [.. RepeatedDifference(work + "middle")], new Uri(work + "loop")),
            "/bmses/middle" => CollectionWorkResponse(uri, [.. RepeatedDifference(work + "end")]),
            "/bmses/end" => CollectionWorkResponse(uri, [("CORE", work + ancestor)]),
            "/chart.zip" or "/extra.zip" => CollectionResponse(uri, uri.AbsolutePath),
            _ => throw new HttpRequestException("missing", null, HttpStatusCode.NotFound)
        }));
        CollectionInstall install = CreateCollectionBodySearchInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5, diff: work + "start")]).WaitAsync(TestContext.CancellationToken);

        string[] expected = ["/bmses/start", "/bmses/branch", "/bmses/middle", "/bmses/end", "/chart.zip", .. normal.Select(name => "/" + name), "/extra.zip"];
        CollectionAssert.AreEqual(expected, gateway.Requests.Select(item => item.Uri.AbsolutePath).ToArray());
        CollectionAssert.AreEqual(new[] { "/chart.zip", "/extra.zip" }, install.Inspections.ToArray());
        PlaylistCollectionInstallChoice choice = install.Applies.Single(batch => batch.KeepUnresolved).Choices.Single();
        Assert.IsNotNull(choice.Body);
        Assert.IsTrue(choice.BodyRequiresSelectedMd5);
        Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
    }

    private static AppHttpResponse CollectionWorkResponse(Uri uri, IReadOnlyList<(string Type, string Url)> links, Uri? final = null)
    {
        var downloads = links.Select(link => new { type = link.Type, url = link.Url });
        string json = System.Text.Json.JsonSerializer.Serialize(new { id = (final ?? uri).Segments[^1], downloads });
        return CreateHttpResponse(uri, Encoding.UTF8.GetBytes($"<script type='application/json'>{json}</script>"), "text/html", responseUri: final);
    }

    private static CollectionInstall CreateCollectionBodySearchInstall() => new()
    {
        Inspect = bytes => CollectionArtifact("a", installable: bytes != "/chart.zip"),
        Apply = (choices, _, _) => Task.FromResult(CollectionInstallResult(owned: choices.Where(choice => choice.Body != null).Select(choice => choice.Md5).ToArray()))
    };

    private static ChartPackage CreateCollectionAudioPackage(string root, string name, string md5, bool hasSound)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        string chartPath = Path.Combine(folder, "chart.bms");
        File.WriteAllBytes(chartPath, [1]);
        if (hasSound) { File.WriteAllBytes(Path.Combine(folder, "tone.wav"), [2]); }
        ChartFile file = CollectionChart(md5) with
        {
            Path = chartPath,
            Resources = ImmutableList.Create(ChartResourceReference.Parse("tone.wav", ChartResourceKind.Audio))
        };
        ChartPackage package = ChartPackageTestExtensions.CreatePackage(file);
        package.path = folder;
        return package;
    }

    /// <summary>中間受付で本体の同梱譜面を導入または保留した後に取消・内部失敗があっても、明示入力にない選択譜面と選択外譜面の確定件数を保持します。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task CollectionAdoptedBody_ReportsIncidentalOwnershipAtAnInterruptedTerminal(bool cancel, bool pending)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], b = CollectionMd5s[1], c = CollectionMd5s[2], unselected = CollectionMd5s[3];
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) => Task.FromResult(uri.AbsolutePath switch
        {
            "/diff.zip" => CollectionResponse(uri, "a"),
            "/body.zip" => CollectionResponse(uri, "abd"),
            _ => throw new AssertFailedException("確定済みの譜面または終端後の譜面を取得しました。")
        }));
        Action? cancelOperation = null;
        var install = new CollectionInstall
        {
            Inspect = text => CollectionArtifact(text, installable: text != "a"),
            ApplyAcquired = _ => CollectionInstallResult() with
            {
                PendingPackageMd5s = pending ? new HashSet<string> { a, b, unselected } : new HashSet<string>()
            },
            Apply = (choices, keep, _) =>
            {
                Assert.AreEqual(a, choices.Single().Md5);
                if (!keep) { return Task.FromResult(CollectionInstallResult()); }
                Assert.IsNotNull(choices[0].Body);
                if (cancel) { cancelOperation?.Invoke(); }
                var packageMd5s = new HashSet<string> { a, b, unselected };
                PlaylistCollectionInstallResult result = pending
                    ? CollectionInstallResult(pending: [a]) with { PendingPackageMd5s = packageMd5s }
                    : CollectionInstallResult(owned: [a]) with { NewlyOwnedPackageMd5s = packageMd5s };
                return Task.FromResult(result with { Failure = cancel ? null : new InvalidOperationException("Playlist collection install failed.") });
            }
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs,
            () => CollectionOptions(1, "Urls"));
        cancelOperation = workspace.CancelPlaylistUrlDownload;
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync(
            [CollectionRow(a, "https://files.invalid/body.zip", "https://files.invalid/diff.zip"),
             CollectionRow(b, "https://files.invalid/individual-b.zip"), CollectionRow(c, "https://files.invalid/next.zip")]);
        await operation.WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { "/diff.zip", "/body.zip" }, gateway.Requests.Select(item => item.Uri.AbsolutePath).ToArray());
        Assert.AreEqual(2, install.Applies.Count);
        Assert.IsTrue(install.Disposed);
        string summary = pending
            ? CollectionSummary(3, 0, 0, 2, 0, cancel ? 1 : 0, extraPending: 1, installFailed: !cancel)
            : CollectionSummary(3, 0, 2, 0, 0, cancel ? 1 : 0, extraInstalled: 1, installFailed: !cancel);
        Assert.AreEqual(summary, dialogs.Messages.Single().MessageBoxText);
    }


    /// <summary>hrefが未終端のHTMLとコメントだけの配布ページを未解決にし、未完のURLを要求せず次候補と後続譜面を取得します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionUnresolvedPage_SkipsPartialLinksAndContinues(bool commentOnly)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var owned = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var page = new Uri("https://manbow.nothing.sh/event/event.cgi?action=More_def&num=1&event=1");
        var partial = new Uri("https://files.invalid/partial.zip");
        const string next = "https://files.invalid/next.zip";
        const string otherChart = "https://files.invalid/other.zip";
        byte[] body = commentOnly ? "<!-- maintenance -->"u8.ToArray()
            : Encoding.UTF8.GetBytes(UnfinishedManbowLink(partial));
        var gateway = new CollectionGateway(owned.RootDirectory, (uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            var value when value == page.AbsoluteUri => CreateHttpResponse(uri, body, "text/html"),
            next => CollectionResponse(uri, "a"),
            otherChart => CollectionResponse(uri, "b"),
            _ => throw new AssertFailedException("不完全なリンクを要求しました " + uri)
        }));
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));
        string a = CollectionMd5s[0], b = CollectionMd5s[1];

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(a, page.AbsoluteUri), CollectionRow(a, next), CollectionRow(b, otherChart)])
            .WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { page.AbsoluteUri, next, otherChart }, gateway.Requests.Select(request => request.Uri.AbsoluteUri).ToArray());
        CollectionAssert.AreEqual(new[] { "a", "b" }, install.Inspections.ToArray());
        Assert.AreEqual(CollectionSummary(2, 0, 2, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
        Assert.IsTrue(install.Disposed);
    }

    /// <summary>既知の共有URLを実応答で振り分け、バイナリ添付だけを同じ保存名とバイト列で収集の実体検査に渡します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionKnownSharedAddress_StagesBinaryAttachmentOnly(bool html)
    {
        using var owned = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var page = new Uri("https://www.mediafire.com/file/ID/landing.zip/file");
        var final = new Uri("https://www.mediafire.com/file/ID/finished");
        byte[] body = html ? "<html><body>Missing</body></html>"u8.ToArray() : [0x50, 0x4b, 0x03, 0x04, 0x80, 0xff];
        var gateway = new CollectionGateway(owned.RootDirectory, (uri, _) => Task.FromResult(
            CreateHttpResponse(uri, body, html ? "text/html" : "application/zip", "attachment; filename=actual.zip", responseUri: final)));
        var install = new CollectionInstall
        {
            ObserveInput = (path, name) =>
            {
                Assert.IsFalse(html);
                Assert.AreEqual("actual.zip", name);
                CollectionAssert.AreEqual(body, File.ReadAllBytes(path));
            },
            Inspect = _ => CollectionArtifact("a", installable: true)
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(CollectionMd5s[0], page.AbsoluteUri)])
            .WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { page.AbsoluteUri }, gateway.Requests.Select(request => request.Uri.AbsoluteUri).ToArray());
        Assert.AreEqual(html ? 0 : 1, gateway.Writes);
        Assert.AreEqual(html ? 0 : 1, install.Inspections.Count);
        Assert.AreEqual(CollectionSummary(1, 0, html ? 0 : 1, 0, html ? 1 : 0, 0), dialogs.Messages.Single().MessageBoxText);
        Assert.IsTrue(install.Disposed);
    }

    /// <summary>表の明示文書と取得物から共有する純JSONでは、日本語・実体参照に見える値を保持し、各最終URIを基準にします。</summary>
    [TestMethod]
    [DataRow(false, "utf8")]
    [DataRow(true, "utf8")]
    [DataRow(true, "shiftjis")]
    [DataRow(true, "bom")]
    public async Task CollectionTableJson_PreservesLiteralValuesInDocumentAndSavedFile(bool sharedFileFirst, string encoding)
    {
        using var owned = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0];
        var author = new Uri("https://files.invalid/site/table");
        var header = new Uri("https://files.invalid/final/ref/header");
        var finalHeader = new Uri("https://files.invalid/table/key/current");
        var data = new Uri("https://files.invalid/table/data/rows.zip");
        var finalData = new Uri("https://files.invalid/releases/current/index.zip");
        var archive = new Uri(finalData, "配布.zip?from=entry&copy=1&raw=&copy;<meta>");
        byte[] chartBody = [0x61, 0x80, 0xff];
        var gateway = new CollectionGateway(owned.RootDirectory, (uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            var value when value == author.AbsoluteUri => CreateHttpResponse(uri,
                "/tables/<base href='../ref/'><meta content='header' name='BmSTable'>"u8.ToArray(), "text/html",
                responseUri: new Uri("https://files.invalid/final/page/index")),
            var value when value == header.AbsoluteUri => CreateHttpResponse(uri,
                """{"note":"<meta charset=Shift_JIS> 日本語","data_url":"../data/rows.zip"}"""u8.ToArray(), "application/json", responseUri: finalHeader),
            var value when value == data.AbsoluteUri => CreateJsonEncodingResponse(uri, finalData,
                "[{\"md5\":\"" + a + "\",\"title\":\"<meta charset=Shift_JIS> 日本語\",\"url\":\"配布.zip?from=entry&copy=1&raw=&copy;<meta>\"}]",
                encoding, "application/octet-stream"),
            var value when value == archive.AbsoluteUri => CreateHttpResponse(uri, chartBody, "application/zip"),
            _ => throw new AssertFailedException("誤った相対参照 " + uri)
        }));
        var install = new CollectionInstall
        {
            ObserveInput = (path, name) =>
            {
                if (name.StartsWith("配布", StringComparison.Ordinal))
                {
                    CollectionAssert.AreEqual(chartBody, File.ReadAllBytes(path));
                }
            },
            Inspect = content => CollectionArtifact(content.StartsWith("a", StringComparison.Ordinal) ? "a" : "", installable: true)
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));
        object authorRow = CollectionRow(a, author.AbsoluteUri);
        object fileRow = CollectionRow(a, data.AbsoluteUri);

        await workspace.RunPlaylistExternalPackageLookupAsync(sharedFileFirst ? [fileRow, authorRow] : [authorRow])
            .WaitAsync(TestContext.CancellationToken);

        string[] requestOrder = sharedFileFirst
            ? [data.AbsoluteUri, author.AbsoluteUri, header.AbsoluteUri, archive.AbsoluteUri]
            : [author.AbsoluteUri, header.AbsoluteUri, data.AbsoluteUri, archive.AbsoluteUri];
        CollectionAssert.AreEqual(requestOrder, gateway.Requests.Select(request => request.Uri.AbsoluteUri).ToArray());
        Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
        Assert.IsTrue(install.Disposed);
    }

    /// <summary>共有ページの純JSONを保存せずに読み、UTF-8 BOMや宣言されたShift_JISの応答も最終URI基準の同じ配布ファイルへ解決します。</summary>
    [TestMethod]
    [DataRow("utf8")]
    [DataRow("shiftjis")]
    [DataRow("bom")]
    public async Task CollectionStructuredJson_DecodesDirectPageBeforeStagingTheArchive(string encoding)
    {
        using var owned = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var page = new Uri("https://venue.bmssearch.net/source/7");
        var final = new Uri("https://venue.bmssearch.net/work/42/");
        var archive = new Uri(final, "配布.zip?from=entry&copy=1&raw=&copy;<meta>");
        const string json = """
            {"number":42,"exhibition":{"alias":"work"},"note":"<meta charset=Shift_JIS> 日本語",
            "downloadLinks":[{"type":"CORE","downloadURL":"配布.zip?from=entry&copy=1&raw=&copy;<meta>"}]}
            """;
        byte[] payload = [0x61, 0x80, 0xff];
        var gateway = new CollectionGateway(owned.RootDirectory, (uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            var address when address == page.AbsoluteUri => CreateJsonEncodingResponse(uri, final, json, encoding),
            var address when address == archive.AbsoluteUri => CreateHttpResponse(uri, payload, "application/zip"),
            _ => throw new AssertFailedException("誤った配布先 " + uri)
        }));
        var install = new CollectionInstall
        {
            ObserveInput = (path, name) =>
            {
                Assert.AreEqual("配布.zip", name);
                CollectionAssert.AreEqual(payload, File.ReadAllBytes(path));
            },
            Inspect = _ => CollectionArtifact("a", installable: true)
        };
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionWorkspace(gateway, install, dialogs, () => CollectionOptions(1, "Urls"));

        await workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(CollectionMd5s[0], page.AbsoluteUri)])
            .WaitAsync(TestContext.CancellationToken);

        CollectionAssert.AreEqual(new[] { page.AbsoluteUri, archive.AbsoluteUri }, gateway.Requests.Select(request => request.Uri.AbsoluteUri).ToArray());
        Assert.AreEqual(1, gateway.Writes);
        Assert.AreEqual(1, install.Inspections.Count);
        Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
        Assert.IsTrue(install.Disposed);
    }

    private PlaylistWorkspaceViewModel CreateCollectionWorkspace(CollectionGateway gateway, CollectionInstall install,
        RecordingPlaylistUrlDialogService dialogs, Func<PlaylistUrlAcquisitionOptionsSnapshot> options,
        IPlaylistExternalPackageLookupHttpClient? http = null, Action<string>? log = null)
        => CreateWorkspace(databaseScope, action => action(), optionsProvider: options,
            acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, log ?? (_ => { })),
            installSink: _ => throw new AssertFailedException("手動取得の導入入口を通りました。"),
            browserSink: _ => throw new AssertFailedException("収集がブラウザーを開きました。"),
            dialogService: dialogs,
            externalLookupService: new PlaylistExternalPackageLookupService(http ?? new CollectionLookupHttp((_, _) => throw new AssertFailedException("無効な外部照会元"))),
            collectionInstall: _ => install);

    private static PlaylistUrlAcquisitionOptionsSnapshot CollectionOptions(int concurrency, params string[] sources)
        => new() { CollectionConcurrency = concurrency, EnabledCollectionSources = sources, IdleTimeout = TimeSpan.FromSeconds(20), MaxFileSizeBytes = 4096 };

    private static object CollectionRow(string md5, string? body = null, string? diff = null, string? resolved = null)
        => new PlaylistDetailSourceRow(CreatePlaylistEntry(md5, body, diff),
            resolved == null ? null : CollectionChart(resolved)).CreateViewRow();

    private static ChartFile CollectionChart(string md5)
        => new(ChartFileKind.Bms, md5 + ".bms", md5: md5, sha256: null, title: "Title", rawTitle: "Title",
            artist: "Artist", genre: "seeker", folder: "Charts", tag: null, levelText: null, level: null, mode: null, chartInfo: null);

    private static PlaylistCollectionArtifact CollectionArtifact(string content, bool installable)
    {
        ChartPackage package = ChartPackageTestExtensions.CreatePackage(content.Select(value => CollectionChart(new string(char.ToLowerInvariant(value), 32))));
        return new PlaylistCollectionArtifact([package], installable ? new HashSet<ChartPackage> { package } : new HashSet<ChartPackage>(), 100);
    }

    private static PlaylistCollectionInstallResult CollectionInstallResult(string[]? owned = null, string[]? pending = null)
        => new(new HashSet<string>(owned ?? []), new HashSet<string>(), new HashSet<string>(pending ?? []));

    private static string CollectionSummary(int total, int owned, int installed, int pending, int missing, int canceled,
        int extraInstalled = 0, int extraPending = 0, (int NoCandidate, int SizeLimit, int Unavailable, int Content, int Unsupported)? reasons = null,
        string? stoppedHost = null, bool installFailed = false)
    {
        var lines = new List<string> { string.Format(Resources.Msg_PlaylistCollectionResultCounts, total, owned, installed, pending, missing, canceled) };
        if (extraInstalled > 0 || extraPending > 0)
        {
            lines.Add(string.Format(Resources.Msg_PlaylistCollectionResultAdditional, extraInstalled, extraPending));
        }
        if (missing > 0)
        {
            (int NoCandidate, int SizeLimit, int Unavailable, int Content, int Unsupported) expected = reasons ?? (missing, 0, 0, 0, 0);
            lines.Add(string.Format(Resources.Msg_PlaylistCollectionResultMissing,
                expected.NoCandidate, expected.SizeLimit, expected.Unavailable, expected.Content, expected.Unsupported));
        }
        if (stoppedHost != null) { lines.Add(string.Format(Resources.Msg_PlaylistCollectionResultStoppedHosts, stoppedHost)); }
        if (installFailed) { lines.Add(Resources.Msg_PlaylistCollectionResultInstallFailed); }
        return string.Join(Environment.NewLine, lines);
    }

    private static AppHttpResponse CollectionResponse(Uri request, string text)
        => CollectionTextResponse(request, text, "application/zip");

    private static AppHttpResponse CollectionTextResponse(Uri request, string text, string contentType)
        => CreateHttpResponse(request, Encoding.UTF8.GetBytes(text), contentType);

    private static AppHttpResponse CollectionResponse(Uri request, Stream stream, Uri final, long? length = null, string? mediaType = null)
    {
        var response = new HttpResponseMessage
        {
            RequestMessage = new HttpRequestMessage(HttpMethod.Get, final),
            Content = new UnknownCollectionContent()
        };
        response.Content.Headers.ContentLength = length;
        if (mediaType != null) { response.Content.Headers.ContentType = new(mediaType); }
        return new AppHttpResponse(request, response, stream);
    }

    private async Task AwaitCollectionSignalAsync(Task signal, Task operation, string description)
    {
        await TestUiDispatcherHost.AwaitNotificationAsync(signal, operation, description)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken);
    }

    private sealed class UnknownCollectionContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => throw new NotSupportedException();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class UnexpectedCollectionReadStream : MemoryStream
    {
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => throw new AssertFailedException("同じ最終応答の本文を二重に読みました。");
    }

    private sealed class CollectionGateway(string root, Func<Uri, CancellationToken, Task<AppHttpResponse>> open,
        AppPlaylistUrlDownloadGateway? http = null) : IPlaylistUrlDownloadGateway
    {
        private int writes;
        internal Exception? DeleteFailure { get; init; }
        internal int Writes => writes;
        internal ConcurrentQueue<(Uri Uri, TimeSpan Timeout)> Requests { get; } = new();

        public Task<AppHttpResponse> OpenReadAsync(Uri uri, TimeSpan timeout, CancellationToken token)
        {
            Requests.Enqueue((uri, timeout));
            return open(uri, token);
        }

        public async Task<AppHttpResponse?> OpenCollectionReadAsync(Uri uri, TimeSpan timeout, Func<Uri, bool> canRequest, CancellationToken token)
        {
            if (http != null) { return await http.OpenCollectionReadAsync(uri, timeout, canRequest, token); }
            return canRequest(uri) ? await OpenReadAsync(uri, timeout, token) : null;
        }

        public string GetTemporaryDirectory() => Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;

        public FileStream OpenWrite(string path, FileMode mode, FileAccess access, FileShare share)
        {
            Interlocked.Increment(ref writes);
            return new FileStream(path, mode, access, share);
        }

        public bool FileExists(string path) => File.Exists(path);
        public void DeleteFile(string path)
        {
            if (DeleteFailure != null) { throw DeleteFailure; }
            File.Delete(path);
        }
    }

    private sealed class CollectionMetaResponseHandler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        internal ConcurrentQueue<Uri> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Uri uri = request.RequestUri ?? throw new AssertFailedException("URIのない照会です。");
            Requests.Enqueue(uri);
            HttpResponseMessage response = respond(uri);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }

    private sealed class CollectionLookupHttp(Func<Uri, CancellationToken, Task<string>> read) : IPlaylistExternalPackageLookupHttpClient
    {
        internal ConcurrentQueue<Uri> Requests { get; } = new();
        public async Task<string?> GetStringAsync(Uri uri, CancellationToken token, Func<Uri, bool>? canRequest = null)
        {
            if (canRequest?.Invoke(uri) == false) { return null; }
            Requests.Enqueue(uri);
            return await read(uri, token);
        }
    }

    private sealed class CollectionInstall : IPlaylistCollectionInstallSession
    {
        private readonly ConcurrentBag<string> inputs = new();
        internal bool Disposed { get; private set; }
        internal Action? BeforeDispose { get; init; }
        internal Exception? DisposeFailure { get; init; }
        internal string[] Owned { get; init; } = [];
        internal Func<string, bool> CurrentOwned { get; init; } = _ => false;
        internal ConcurrentQueue<string> Inspections { get; } = new();
        internal List<(bool KeepUnresolved, IReadOnlyList<PlaylistCollectionInstallChoice> Choices)> Applies { get; } = [];
        internal Action<string, string>? ObserveInput { get; init; }
        internal Func<string, PlaylistCollectionArtifact> Inspect { get; init; } = content => CollectionArtifact(content, installable: true);
        internal Func<string, CancellationToken, Task<PlaylistCollectionArtifact>>? InspectWithToken { get; init; }
        internal Func<IReadOnlyList<PlaylistCollectionInstallChoice>, bool, CancellationToken, Task<PlaylistCollectionInstallResult>> Apply { get; init; }
            = (choices, _, _) => Task.FromResult(CollectionInstallResult(owned: choices.Select(choice => choice.Md5).ToArray()));
        internal Func<IReadOnlyCollection<PlaylistCollectionArtifact>, PlaylistCollectionInstallResult>? ApplyAcquired { get; init; }
        internal Func<IReadOnlyList<PlaylistCollectionInstallChoice>, IReadOnlyCollection<PlaylistCollectionArtifact>, CancellationToken,
            Task<PlaylistCollectionInstallResult>>? ApplyFinal
        { get; init; }

        public Task<bool> PrepareAsync(CancellationToken token) => Task.FromResult(!token.IsCancellationRequested);

        public bool IsOwned(string md5) => Owned.Contains(md5) || CurrentOwned(md5);

        public Task<PlaylistCollectionArtifact> InspectAsync(string downloadedFilePath, CancellationToken token)
        {
            inputs.Add(downloadedFilePath);
            return InspectBorrowedAsync(downloadedFilePath, Path.GetFileName(downloadedFilePath), token);
        }

        public Task<PlaylistCollectionArtifact> InspectBorrowedAsync(string physicalPath, string effectiveFileName, CancellationToken token,
            IReadOnlyCollection<PlaylistCollectionArtifact>? previouslyOpenedArchives = null)
        {
            ObserveInput?.Invoke(physicalPath, effectiveFileName);
            string content = File.ReadAllText(physicalPath);
            Inspections.Enqueue(content);
            return InspectWithToken?.Invoke(content, token) ?? Task.FromResult(Inspect(content));
        }

        public Task<PlaylistCollectionInstallResult> ApplyAsync(IReadOnlyList<PlaylistCollectionInstallChoice> choices, bool keepUnresolved, CancellationToken token,
            IReadOnlyCollection<PlaylistCollectionArtifact>? acquired = null)
        {
            if (acquired != null)
            {
                if (ApplyFinal != null) { return ApplyFinal(choices, acquired, token); }
                if (ApplyAcquired != null) { return Task.FromResult(ApplyAcquired(acquired)); }
            }
            if (choices.Count == 0) { return Task.FromResult(CollectionInstallResult()); }
            Applies.Add((keepUnresolved, choices));
            return Apply(choices, keepUnresolved, token);
        }

        public void Dispose()
        {
            BeforeDispose?.Invoke();
            foreach (string path in inputs) { File.Delete(path); }
            Disposed = true;
            if (DisposeFailure != null) { throw DisposeFailure; }
        }
    }
}
