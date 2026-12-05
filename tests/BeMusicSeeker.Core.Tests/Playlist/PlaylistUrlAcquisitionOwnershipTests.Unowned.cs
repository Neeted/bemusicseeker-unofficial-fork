using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.LR2;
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
    /// <summary>MD5が空または末尾改行付きでも未所持URL2を一括導入し、確認中の明細・所持・URL補完・選択変更で取得先を入れ替えません。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    public async Task UnownedDiffImport_CapturesEffectiveUrlAndOwnershipBeforeConfirmation(bool withBrowserOnlyUrl, bool malformedMd5)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var expected = new Uri("https://diff.invalid/completed.bms");
        var browserOnly = new Uri("https://browser.invalid/login");
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) =>
        {
            if (uri == expected)
            {
                return Task.FromResult(new AppHttpResponse(uri, new MemoryStream([1, 2, 3], writable: false)));
            }
            if (uri == browserOnly && withBrowserOnlyUrl)
            {
                return Task.FromResult(CollectionTextResponse(uri, "<p>Login required</p>", "text/html"));
            }
            throw new AssertFailedException("対象外のURLを取得しました。 " + uri);
        });
        var confirmation = new TaskCompletionSource<UiConfirmationRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var decision = new TaskCompletionSource<UiDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialogs = new RecordingPlaylistUrlDialogService
        {
            ConfirmationObserver = request => confirmation.TrySetResult(request),
            PendingConfirmation = decision
        };
        BMSPlaylist store = null!;
        BMSLibrary library = null!;
        int installed = 0;
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            captureStore: value => store = value, libraryProvider: () => library,
            acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), dialogService: dialogs,
            browserSink: _ => throw new AssertFailedException("表の一括操作がブラウザーを開きました。"),
            installSink: paths =>
            {
                Assert.HasCount(1, paths);
                Assert.IsTrue(File.Exists(paths[0]));
                installed++;
                return true;
            });
        library = CreateUnownedAcquisitionLibrary();
        string owned = CollectionMd5s[1];
        library.BmsCharts = [CollectionChart(owned)];
        const string bodyUrl = "https://body.invalid/original.zip";
        const string diffUrl = "https://diff.invalid/persisted.bms";
        BMSTableEntry target = malformedMd5
            ? LoadEntryWithTrailingLfInMd5(bodyUrl, diffUrl)
            : CreatePlaylistEntry(string.Empty, bodyUrl, diffUrl);
        target.folder = "[NO SONG]";
        target.ApplyRuntimeUrlCompletion(null, expected, overwriteExisting: true);
        BMSTableEntry removed = CreatePlaylistEntry(CollectionMd5s[2], diffUrl: "https://diff.invalid/removed.bms");
        removed.is_removed = true;
        BMSTableEntry[] entries =
        [
            target,
            removed,
            CreatePlaylistEntry(owned, diffUrl: "https://diff.invalid/owned.bms"),
            CreatePlaylistEntry(CollectionMd5s[3], url: "https://body.invalid/body-only.zip"),
            CreatePlaylistEntry(new string('1', 32), diffUrl: "relative/chart.bms"),
            CreatePlaylistEntry(CollectionMd5s[4], diffUrl: "ftp://diff.invalid/unsupported.bms"),
            CreatePlaylistEntry(BMSTableEntry.DUMMY_MD5_FOR_EMPTY_FOLDER, diffUrl: "https://diff.invalid/dummy.bms")
        ];
        BMSTable table = RegisterUnownedAcquisitionTable(store, 41, "Single", entries, persistAndUnload: false);
        if (withBrowserOnlyUrl)
        {
            table.entries = [.. table.entries, CreatePlaylistEntry(CollectionMd5s[5], diffUrl: browserOnly.AbsoluteUri)];
        }
        BMSTable other = RegisterUnownedAcquisitionTable(store, 42, "Unselected",
            [CreatePlaylistEntry(CollectionMd5s[0], diffUrl: "https://diff.invalid/other.bms")], persistAndUnload: true);
        workspace.IsPlaylistDetailViewActive = true;
        workspace.RequestDetailSelection(table, PlaylistFolderNode.CreateSpecial(PlaylistFolderNodeSpecialKind.NotOwned));
        var progress = new List<PlaylistUrlDownloadStatusSnapshot>();
        workspace.PlaylistUrlDownloadStatusChanged += (_, status) => progress.Add(status);

        Task operation = workspace.RunCurrentUnownedPlaylistAcquisitionAsync(collectAutomatically: false);
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(confirmation.Task, operation, "unowned-diff-confirmation");
            UiConfirmationRequest shown = await confirmation.Task;
            int targetCount = withBrowserOnlyUrl ? 2 : 1;
            Assert.AreEqual(string.Format(Resources.Confirm_SelectedPlaylistUrlDownload, targetCount, Resources.Diff_URL,
                string.Format(Resources.Playlist_acquisition_scope_table, "Single")), shown.MessageBoxText);
            Assert.IsEmpty(gateway.Requests);
            Assert.IsEmpty(progress);
            Assert.IsFalse(other.ArePlaylistEntriesLoaded);

            target.ApplyRuntimeUrlCompletion(null, new Uri("https://diff.invalid/after-confirmation.bms"), overwriteExisting: true);
            library.BmsCharts = [];
            table.entries = [.. table.entries, CreatePlaylistEntry(CollectionMd5s[0], diffUrl: "https://diff.invalid/added.bms")];
            workspace.RequestDetailSelection(other, PlaylistFolderNode.CreateSpecial(PlaylistFolderNodeSpecialKind.NotOwned));
            decision.SetResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK));
            await operation.WaitAsync(TestContext.CancellationToken);
            CollectionAssert.AreEquivalent(withBrowserOnlyUrl ? new[] { expected, browserOnly } : new[] { expected },
                gateway.Requests.Select(item => item.Uri).ToArray());
            Assert.IsFalse(other.ArePlaylistEntriesLoaded);
            Assert.AreEqual(1, installed);
            Assert.HasCount(1, dialogs.Confirmations);
            Assert.AreEqual(string.Format(Resources.Msg_SelectedPlaylistUrlDownloadResult, targetCount, 1,
                withBrowserOnlyUrl ? 1 : 0, 0, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
            Assert.IsTrue(progress[0].IsActive);
            Assert.AreEqual(targetCount, progress[0].TotalCount);
            Assert.AreEqual(1, progress.Count(item => !item.IsActive));
            Assert.IsFalse(progress[^1].IsActive);
        }
        finally
        {
            decision.TrySetResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel));
            await operation;
        }
    }

    /// <summary>選択表だけから候補と除外行数を確定し、表をまたぐ重複MD5をまとめます。確認中の取得元の変更はその取得に影響しません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UnownedCollection_HydratesOnlySelectedTablesAndCombinesMd5s(bool selectTwo)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], b = CollectionMd5s[1], c = CollectionMd5s[2];
        var gateway = new CollectionGateway(files.RootDirectory, (uri, _) =>
            Task.FromResult(CollectionResponse(uri, uri.AbsolutePath.StartsWith("/a", StringComparison.Ordinal) ? "a" : "b")));
        var api = new CollectionLookupHttp((uri, _) => Task.FromResult("{\"downloadURL\":\"https://files.invalid/"
            + uri.Segments[^1][0] + ".zip\"}"));
        var install = new CollectionInstall();
        PlaylistUrlAcquisitionOptionsSnapshot options = CollectionOptions(1, "GingerRush");
        var dialogs = new RecordingPlaylistUrlDialogService
        {
            ConfirmationObserver = _ => options = CollectionOptions(1)
        };
        BMSPlaylist store = null!;
        BMSLibrary library = null!;
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            captureStore: value => store = value, libraryProvider: () => library, collectionInstall: _ => install,
            acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), dialogService: dialogs,
            optionsProvider: () => options,
            externalLookupService: new PlaylistExternalPackageLookupService(api));
        library = CreateUnownedAcquisitionLibrary();
        string ownedSha = new('2', 64);
        library.BmsCharts = [new ChartFile(ChartFileKind.Bms, "owned.bms", md5: c, sha256: ownedSha,
            title: "Owned", rawTitle: "Owned", artist: null, genre: null, folder: "Charts", tag: null,
            levelText: null, level: null, mode: null, chartInfo: null)];
        BMSTableEntry ownedWithoutMd5 = CreatePlaylistEntry(string.Empty);
        ownedWithoutMd5.sha256 = ownedSha;
        BMSTableEntry removedWithoutMd5 = CreatePlaylistEntry(string.Empty);
        removedWithoutMd5.sha256 = new string('3', 64);
        removedWithoutMd5.is_removed = true;
        BMSTableEntry shaOnly = CreatePlaylistEntry(string.Empty);
        shaOnly.sha256 = new string('1', 64);
        BMSTable first = RegisterUnownedAcquisitionTable(store, 51, "First",
            [CreatePlaylistEntry(a.ToUpperInvariant()), CreatePlaylistEntry(c), shaOnly, ownedWithoutMd5,
             removedWithoutMd5, CreatePlaylistEntry(BMSTableEntry.DUMMY_MD5_FOR_EMPTY_FOLDER)], persistAndUnload: true);
        BMSTable second = RegisterUnownedAcquisitionTable(store, 52, "Second",
            [CreatePlaylistEntry(a), CreatePlaylistEntry(b)], persistAndUnload: true);
        BMSTable other = RegisterUnownedAcquisitionTable(store, 53, "Other",
            [CreatePlaylistEntry(CollectionMd5s[3])], persistAndUnload: true);
        var progress = new List<PlaylistUrlDownloadStatusSnapshot>();
        workspace.PlaylistUrlDownloadStatusChanged += (_, status) => progress.Add(status);

        await workspace.RunUnownedPlaylistAcquisitionAsync(selectTwo ? [first, second] : [first],
            collectAutomatically: true).WaitAsync(TestContext.CancellationToken);

        Assert.IsTrue(first.ArePlaylistEntriesLoaded);
        Assert.AreEqual(selectTwo, second.ArePlaylistEntriesLoaded);
        Assert.IsFalse(other.ArePlaylistEntriesLoaded);
        int count = selectTwo ? 2 : 1;
        string scope = selectTwo ? string.Format(Resources.Playlist_acquisition_scope_tables, 2)
            : string.Format(Resources.Playlist_acquisition_scope_table, "First");
        Assert.AreEqual(string.Format(Resources.Confirm_SelectedPlaylistExternalPackageLookup, count, scope)
            + Environment.NewLine + string.Format(Resources.Msg_PlaylistCollectionExcludedRows, 1),
            dialogs.Confirmations.Single().MessageBoxText);
        CollectionAssert.AreEqual(selectTwo ? new[] { a, b } : new[] { a }, api.Requests.Select(uri => uri.Segments[^1]).ToArray());
        Assert.AreEqual(CollectionSummary(count, 0, count, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
        Assert.IsTrue(progress[0].IsActive);
        Assert.AreEqual(1, progress.Count(item => !item.IsActive));
        Assert.IsFalse(progress[^1].IsActive);
    }

    /// <summary>表JSONが受理した末尾改行付きMD5の譜面を、自動収集の確認や通信の対象から除きます。</summary>
    [TestMethod]
    public async Task UnownedCollection_RejectsTrailingLfInMd5FromPlaylistJson()
    {
        var dialogs = new RecordingPlaylistUrlDialogService();
        BMSPlaylist store = null!;
        BMSLibrary library = null!;
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            collectionAdmission: AdmitCollectionConfirmation,
            captureStore: value => store = value, libraryProvider: () => library, dialogService: dialogs,
            optionsProvider: () => throw new AssertFailedException("無効なMD5で取得を始めました。"));
        library = CreateUnownedAcquisitionLibrary();
        BMSTable table = RegisterUnownedAcquisitionTable(store, 54, "Trailing LF",
            [LoadEntryWithTrailingLfInMd5()], persistAndUnload: false);

        await workspace.RunUnownedPlaylistAcquisitionAsync([table], collectAutomatically: true).WaitAsync(TestContext.CancellationToken);

        Assert.IsEmpty(dialogs.Confirmations);
        Assert.AreEqual(Resources.Warn_UnownedPlaylistCollectionNoTargets + Environment.NewLine
            + string.Format(Resources.Msg_PlaylistCollectionExcludedRows, 1), dialogs.Messages.Single().MessageBoxText);
    }

    /// <summary>取得候補のある先行表を選んでいても、後続表が解決不能または読取り失敗なら操作は確認・取得・導入へ進みません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UnownedAcquisition_TableFailurePreventsPartialAcquisition(bool failReadingSecondTable)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        using var releaseRead = new ManualResetEventSlim();
        var dialogs = new RecordingPlaylistUrlDialogService();
        var gateway = new CollectionGateway(files.RootDirectory, (_, _) => throw new AssertFailedException("失敗した操作が通信しました。"));
        BMSPlaylist store = null!;
        BMSLibrary library = null!;
        var progress = new List<PlaylistUrlDownloadStatusSnapshot>();
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            captureStore: value => store = value, libraryProvider: () => library, dialogService: dialogs,
            acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }),
            installSink: _ => throw new AssertFailedException("失敗した操作が導入を始めました。"));
        workspace.PlaylistUrlDownloadStatusChanged += (_, status) => progress.Add(status);
        library = CreateUnownedAcquisitionLibrary();
        BMSTable first = RegisterUnownedAcquisitionTable(store, 71, "First",
            [CreatePlaylistEntry(CollectionMd5s[0], diffUrl: "https://diff.invalid/first.bms")], persistAndUnload: true);

        if (failReadingSecondTable)
        {
            BMSTable second = RegisterUnownedAcquisitionTable(store, 72, "Second",
                [CreatePlaylistEntry(CollectionMd5s[1], diffUrl: "https://diff.invalid/second.bms")], persistAndUnload: true);
            Task secondReadStarted = PauseUnownedTableLoad(second, releaseRead);
            Task operation = workspace.RunUnownedPlaylistAcquisitionAsync([first, second], collectAutomatically: false);
            try
            {
                await TestUiDispatcherHost.AwaitNotificationAsync(secondReadStarted, operation, "unowned-acquisition-second-table-read");
                Assert.IsTrue(first.ArePlaylistEntriesLoaded);
                // テスト専有DBの二表目だけを読取り前に止め、先行表の読取り成功後にSQLの失敗を起こします。
                using (LR2SongDBExtended db = databaseScope.OpenSongWrite(ownedPlaylistStores[^1].SongDbPath))
                {
                    db.Execute("DROP TABLE playlist_entry");
                }
                releaseRead.Set();
                await Assert.ThrowsExactlyAsync<SQLite.SQLiteException>(() => operation);
                Assert.AreEqual(PlaylistEntriesLoadState.Failed, second.PlaylistEntriesLoadState);
            }
            finally
            {
                releaseRead.Set();
                try { await operation; }
                catch (SQLite.SQLiteException) { /* 失敗した読取りの実終端を回収しました。 */ }
            }
        }
        else
        {
            var missing = new BMSTable { playlist_id = 72, name = "Second" };
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                workspace.RunUnownedPlaylistAcquisitionAsync([first, missing], collectAutomatically: false));
        }

        Assert.IsEmpty(dialogs.Confirmations);
        Assert.IsEmpty(dialogs.Messages);
        Assert.IsEmpty(progress);
        Assert.IsEmpty(gateway.Requests);
        Assert.IsTrue(workspace.CanStartPlaylistUrlAcquisition);
    }

    /// <summary>終了要求は受理済みの表読取りを実終端まで追跡し、取得可能な候補を読んだ後も確認や通信を始めません。</summary>
    [TestMethod]
    public async Task UnownedAcquisition_ShutdownAwaitsTableReadBeforeDisallowingAcquisition()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        using var releaseRead = new ManualResetEventSlim();
        var dialogs = new RecordingPlaylistUrlDialogService();
        var gateway = new CollectionGateway(files.RootDirectory, (_, _) => throw new AssertFailedException("終了中に通信しました。"));
        BMSPlaylist store = null!;
        BMSLibrary library = null!;
        var progress = new List<PlaylistUrlDownloadStatusSnapshot>();
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            captureStore: value => store = value, libraryProvider: () => library, dialogService: dialogs,
            acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }),
            installSink: _ => throw new AssertFailedException("終了中に導入を始めました。"));
        workspace.PlaylistUrlDownloadStatusChanged += (_, status) => progress.Add(status);
        library = CreateUnownedAcquisitionLibrary();
        BMSTable table = RegisterUnownedAcquisitionTable(store, 81, "Starting",
            [CreatePlaylistEntry(CollectionMd5s[0], diffUrl: "https://diff.invalid/active.bms")], persistAndUnload: true);
        Task readStarted = PauseUnownedTableLoad(table, releaseRead);
        Task operation = workspace.RunUnownedPlaylistAcquisitionAsync([table], collectAutomatically: false);
        Task? idle = null;
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(readStarted, operation, "unowned-acquisition-shutdown-read");
            workspace.RequestPlaylistUrlShutdown();
            idle = workspace.WaitForPlaylistUrlIdleAsync();
            Assert.IsFalse(idle.IsCompleted);
            Assert.IsFalse(operation.IsCompleted);
            Assert.IsFalse(table.ArePlaylistEntriesLoaded);
        }
        finally
        {
            workspace.RequestPlaylistUrlShutdown();
            releaseRead.Set();
            try { await Task.WhenAll(operation, idle ?? workspace.WaitForPlaylistUrlIdleAsync()); }
            catch (OperationCanceledException) { /* 終了取消しと表読取りの実終端を回収しました。 */ }
        }

        Assert.IsTrue(table.ArePlaylistEntriesLoaded);
        Assert.IsEmpty(dialogs.Confirmations);
        Assert.IsEmpty(dialogs.Messages);
        Assert.IsEmpty(progress);
        Assert.IsEmpty(gateway.Requests);
    }

    /// <summary>空の表に対して確認・進捗・取得を開始せず、各操作の対象なし通知を一度だけ表示します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UnownedAcquisition_EmptyShowsOnlyNoTargetsNotice(bool collectAutomatically)
    {
        var dialogs = new RecordingPlaylistUrlDialogService();
        BMSPlaylist store = null!;
        BMSLibrary library = null!;
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            collectionAdmission: AdmitCollectionConfirmation,
            captureStore: value => store = value, dialogService: dialogs, libraryProvider: () => library,
            optionsProvider: () => throw new AssertFailedException("空の操作が取得を始めました。"));
        library = CreateUnownedAcquisitionLibrary();
        BMSTable table = RegisterUnownedAcquisitionTable(store, 61, "Empty", [], persistAndUnload: false);
        var progress = new List<PlaylistUrlDownloadStatusSnapshot>();
        workspace.PlaylistUrlDownloadStatusChanged += (_, status) => progress.Add(status);

        await workspace.RunUnownedPlaylistAcquisitionAsync([table], collectAutomatically).WaitAsync(TestContext.CancellationToken);

        Assert.IsEmpty(dialogs.Confirmations);
        Assert.IsEmpty(progress);
        Assert.AreEqual(collectAutomatically ? Resources.Warn_UnownedPlaylistCollectionNoTargets
            : Resources.Warn_UnownedPlaylistDiffsNoTargets, dialogs.Messages.Single().MessageBoxText);
        Assert.IsTrue(workspace.CanStartPlaylistUrlAcquisition);
    }

    /// <summary>選択行の両操作で、確定した49件には注意を出さず50件から一時容量と時間の注意を出します。</summary>
    [TestMethod]
    [DataRow(false, 49)]
    [DataRow(false, 50)]
    [DataRow(true, 49)]
    [DataRow(true, 50)]
    public async Task PlaylistAcquisitionConfirmation_WarnsAtFiftyTargets(bool collectAutomatically, int count)
    {
        var dialogs = new RecordingPlaylistUrlDialogService
        {
            ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel)
        };
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var gateway = new CollectionGateway(files.RootDirectory, (_, _) => throw new AssertFailedException("辞退した操作が通信しました。"));
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(), dialogService: dialogs,
            collectionAdmission: AdmitCollectionConfirmation,
            acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }),
            optionsProvider: () => CollectionOptions(1, "Urls"));
        object[] rows = [.. Enumerable.Range(1, count).Select(index =>
            CollectionRow(index.ToString("x32"), diff: $"https://diff.invalid/{index}.bms"))];
        await (collectAutomatically ? workspace.RunPlaylistExternalPackageLookupAsync(rows)
            : workspace.RunPlaylistUrlActionAsync(rows, isDiffUrl: true)).WaitAsync(TestContext.CancellationToken);

        UiConfirmationRequest confirmation = dialogs.Confirmations.Single();
        Assert.AreEqual(collectAutomatically
            ? string.Format(Resources.Confirm_SelectedPlaylistExternalPackageLookup, count, Resources.Playlist_acquisition_scope_selected_rows)
            : string.Format(Resources.Confirm_SelectedPlaylistUrlDownload, count, Resources.Diff_URL, Resources.Playlist_acquisition_scope_selected_rows),
            confirmation.MessageBoxText);
        Assert.AreEqual(count == 50 ? string.Format(Resources.Warn_PlaylistAcquisitionLargeSelection, 50) : string.Empty,
            confirmation.WarningMessageBoxText ?? string.Empty);
        Assert.IsEmpty(dialogs.Messages);
        Assert.IsEmpty(gateway.Requests);
    }

    /// <summary>表の読取りと確認の間は後着の実取得を抑止し、セルの拒否だけを警告します。進捗のない確認中は、単体を警告なしでブラウザーへ配送できます。</summary>
    [TestMethod]
    public async Task UnownedAcquisition_RejectsOtherRequestsDuringReadAndConfirmation()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        using var releaseRead = new ManualResetEventSlim();
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var decision = new TaskCompletionSource<UiDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var decline = UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel);
        var dialogs = new RecordingPlaylistUrlDialogService
        {
            ConfirmationObserver = _ => shown.TrySetResult(),
            PendingConfirmation = decision,
            ConfirmationResult = decline
        };
        var browser = new List<Uri>();
        var gateway = new CollectionGateway(files.RootDirectory, (_, _) => throw new AssertFailedException("確認中に通信しました。"));
        BMSPlaylist store = null!;
        BMSLibrary library = null!;
        bool autoInstall = true;
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            collectionAdmission: AdmitCollectionConfirmation,
            captureStore: value => store = value, libraryProvider: () => library, dialogService: dialogs,
            acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), browserSink: browser.Add,
            optionsProvider: () => new() { AutoInstall = autoInstall, ScanBmsFilesOnStartup = true });
        library = CreateUnownedAcquisitionLibrary();
        BMSTable first = RegisterUnownedAcquisitionTable(store, 91, "First",
            [CreatePlaylistEntry(CollectionMd5s[0], diffUrl: "https://diff.invalid/first.bms")], persistAndUnload: true);
        BMSTable later = RegisterUnownedAcquisitionTable(store, 92, "Later",
            [CreatePlaylistEntry(CollectionMd5s[1], diffUrl: "https://diff.invalid/later.bms")], persistAndUnload: true);
        var browserUrl = new Uri("https://example.invalid/browser.bms");
        object row = CollectionRow(CollectionMd5s[2], browserUrl.AbsoluteUri, browserUrl.AbsoluteUri);
        object[] selection = [row, CollectionRow(CollectionMd5s[3], browserUrl.AbsoluteUri, browserUrl.AbsoluteUri)];

        Task reading = PauseUnownedTableLoad(first, releaseRead);
        Task firstOperation = workspace.RunUnownedPlaylistAcquisitionAsync([first], collectAutomatically: false);
        var operations = new List<Task> { firstOperation };
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(reading, firstOperation, "unowned-acquisition-reading");
            Assert.IsFalse(first.ArePlaylistEntriesLoaded);
            await AssertOtherAcquisitionsWereRejectedAsync();
            Assert.IsEmpty(dialogs.Confirmations);
            PlaylistBusyNoticeAssertions.AssertOnlyBusyWarnings(dialogs.Messages, 1);

            releaseRead.Set();
            await TestUiDispatcherHost.AwaitNotificationAsync(shown.Task, firstOperation, "unowned-acquisition-confirming");
            await AssertOtherAcquisitionsWereRejectedAsync();
            PlaylistBusyNoticeAssertions.AssertOnlyBusyWarnings(dialogs.Messages, 2);
            PlaylistUrlContextMenuAvailability single = workspace.CapturePlaylistUrlContextMenuAvailability(row, [row]);
            Assert.IsTrue(single.CanOpenUrl);
            Assert.IsTrue(single.CanOpenDiffUrl);
            Assert.IsFalse(single.CanFindExternalPackage);
            PlaylistUrlContextMenuAvailability multiple = workspace.CapturePlaylistUrlContextMenuAvailability(row, selection);
            Assert.IsFalse(multiple.CanOpenUrl);
            Assert.IsFalse(multiple.CanOpenDiffUrl);
            Assert.IsFalse(multiple.CanFindExternalPackage);
            await workspace.RunPlaylistUrlActionAsync([row], isDiffUrl: false).WaitAsync(TestContext.CancellationToken);
            autoInstall = false;
            await workspace.RunSinglePlaylistUrlAsync(row, isDiffUrl: true).WaitAsync(TestContext.CancellationToken);
            CollectionAssert.AreEqual(new[] { browserUrl, browserUrl }, browser);
            Assert.HasCount(1, dialogs.Confirmations);
            PlaylistBusyNoticeAssertions.AssertOnlyBusyWarnings(dialogs.Messages, 2);
            Assert.IsEmpty(gateway.Requests);

            decision.SetResult(decline);
            await firstOperation.WaitAsync(TestContext.CancellationToken);
            Assert.IsTrue(workspace.CanStartPlaylistUrlAcquisition);
            await workspace.RunUnownedPlaylistAcquisitionAsync([later], collectAutomatically: true).WaitAsync(TestContext.CancellationToken);
            Assert.IsTrue(later.ArePlaylistEntriesLoaded);
            Assert.HasCount(2, dialogs.Confirmations);
            Assert.IsEmpty(gateway.Requests);
        }
        finally
        {
            releaseRead.Set();
            decision.TrySetResult(decline);
            await Task.WhenAll(operations);
        }

        async Task AssertOtherAcquisitionsWereRejectedAsync()
        {
            Task[] rejected =
            [
                workspace.RunUnownedPlaylistAcquisitionAsync([later], collectAutomatically: true),
                workspace.RunPlaylistExternalPackageLookupAsync(selection),
                workspace.RunPlaylistUrlActionAsync(selection, isDiffUrl: true),
                workspace.RunSinglePlaylistUrlAsync(row, isDiffUrl: false)
            ];
            operations.AddRange(rejected);
            await Task.WhenAll(rejected).WaitAsync(TestContext.CancellationToken);
            Assert.IsEmpty(browser);
            Assert.IsFalse(workspace.CanStartPlaylistUrlAcquisition);
            Assert.IsFalse(later.ArePlaylistEntriesLoaded);
            Assert.IsEmpty(gateway.Requests);
        }
    }

    /// <summary>本文の読取り中と取消後の合流前は後着の表取得とブラウザー配送を抑止します。セルだけに警告が届き、実終端後に取得受付が復帰します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UnownedAcquisition_RejectsOtherRequestsUntilExecutionJoins(bool cancel)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        using var body = new StagedBodyStream();
        var uri = new Uri("https://diff.invalid/active.bms");
        var gateway = new RecordingPlaylistUrlDownloadGateway(files.RootDirectory);
        gateway.AddResponse(uri, () => new AppHttpResponse(uri, body));
        var dialogs = new RecordingPlaylistUrlDialogService();
        var browser = new List<Uri>();
        BMSPlaylist store = null!;
        BMSLibrary library = null!;
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            captureStore: value => store = value, libraryProvider: () => library, dialogService: dialogs,
            acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), browserSink: browser.Add,
            optionsProvider: () => new PlaylistUrlAcquisitionOptionsSnapshot { AutoInstall = false });
        library = CreateUnownedAcquisitionLibrary();
        BMSTable later = RegisterUnownedAcquisitionTable(store, 93, "Later",
            [CreatePlaylistEntry(CollectionMd5s[0], diffUrl: "https://diff.invalid/later.bms")], persistAndUnload: true);
        Task operation = workspace.RunPlaylistUrlBatchAsync([uri], isDiffUrl: true);
        var operations = new List<Task> { operation };
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(body.Started[0].Task, operation, "unowned-acquisition-body");
            await AssertOtherRequestsWereRejectedAsync();
            PlaylistBusyNoticeAssertions.AssertOnlyBusyWarnings(dialogs.Messages, 1);
            if (cancel)
            {
                workspace.CancelPlaylistUrlDownload();
                await TestUiDispatcherHost.AwaitNotificationAsync(body.Cancelled.Task, operation, "unowned-acquisition-cancel");
                Assert.IsFalse(operation.IsCompleted);
                Assert.IsFalse(body.IsDisposed);
                await AssertOtherRequestsWereRejectedAsync();
                PlaylistBusyNoticeAssertions.AssertOnlyBusyWarnings(dialogs.Messages, 2);
                body.Terminal.SetResult();
            }
            else
            {
                body.Release[0].SetResult(0);
            }
            await operation.WaitAsync(TestContext.CancellationToken);
            Assert.IsTrue(body.IsDisposed);
            Assert.IsTrue(workspace.CanStartPlaylistUrlAcquisition);

            dialogs.ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel);
            await workspace.RunUnownedPlaylistAcquisitionAsync([later], collectAutomatically: false).WaitAsync(TestContext.CancellationToken);
            Assert.IsTrue(later.ArePlaylistEntriesLoaded);
            Assert.HasCount(2, dialogs.Confirmations);
            CollectionAssert.AreEqual(new[] { uri }, gateway.RequestedUris);
        }
        finally
        {
            dialogs.ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel);
            body.Terminal.TrySetResult();
            foreach (TaskCompletionSource<int> release in body.Release) { release.TrySetResult(0); }
            await Task.WhenAll(operations);
        }

        async Task AssertOtherRequestsWereRejectedAsync()
        {
            Task nextTable = workspace.RunUnownedPlaylistAcquisitionAsync([later], collectAutomatically: false);
            object row = CollectionRow(CollectionMd5s[1], "https://example.invalid/browser.bms");
            Task openBrowser = workspace.RunPlaylistUrlActionAsync([row], isDiffUrl: false);
            Task cellBrowser = workspace.RunSinglePlaylistUrlAsync(row, isDiffUrl: false);
            operations.Add(nextTable);
            operations.Add(openBrowser);
            operations.Add(cellBrowser);
            await Task.WhenAll(nextTable, openBrowser, cellBrowser).WaitAsync(TestContext.CancellationToken);
            Assert.IsEmpty(browser);
            Assert.IsFalse(later.ArePlaylistEntriesLoaded);
            Assert.IsFalse(workspace.CanStartPlaylistUrlAcquisition);
            Assert.HasCount(1, dialogs.Confirmations);
            CollectionAssert.AreEqual(new[] { uri }, gateway.RequestedUris);
        }
    }

    /// <summary>収集対象があっても取得元がすべて無効なら、表と選択の両入口で確認や通信を始めず、設定を戻すと再開します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UnownedCollection_NoSourcesWarnsBeforeConfirmation(bool useTable)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var gateway = new CollectionGateway(files.RootDirectory, (_, _) => throw new AssertFailedException("取得元なしで通信しました。"));
        var api = new CollectionLookupHttp((_, _) => throw new AssertFailedException("取得元なしで照会しました。"));
        var dialogs = new RecordingPlaylistUrlDialogService
        {
            ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel)
        };
        BMSPlaylist store = null!;
        BMSLibrary library = null!;
        PlaylistUrlAcquisitionOptionsSnapshot options = CollectionOptions(1);
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            collectionAdmission: AdmitCollectionConfirmation,
            captureStore: value => store = value, libraryProvider: () => library, dialogService: dialogs,
            acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), optionsProvider: () => options,
            externalLookupService: new PlaylistExternalPackageLookupService(api));
        library = CreateUnownedAcquisitionLibrary();
        const string diff = "https://diff.invalid/target.bms";
        BMSTable table = RegisterUnownedAcquisitionTable(store, 94, "Candidate",
            [CreatePlaylistEntry(CollectionMd5s[0], diffUrl: diff)], persistAndUnload: false);
        object row = CollectionRow(CollectionMd5s[0], diff: diff);

        await RunCollection().WaitAsync(TestContext.CancellationToken);

        Assert.IsEmpty(dialogs.Confirmations);
        Assert.AreEqual(Resources.Warn_PlaylistCollectionNoSources, dialogs.Messages.Single().MessageBoxText);
        Assert.IsEmpty(gateway.Requests);
        Assert.IsEmpty(api.Requests);
        Assert.IsTrue(workspace.CanStartPlaylistUrlAcquisition);

        options = CollectionOptions(1, "Urls");
        await RunCollection().WaitAsync(TestContext.CancellationToken);
        Assert.HasCount(1, dialogs.Confirmations);
        Assert.IsEmpty(gateway.Requests);
        Assert.IsEmpty(api.Requests);

        Task RunCollection() => useTable
            ? workspace.RunUnownedPlaylistAcquisitionAsync([table], collectAutomatically: true)
            : workspace.RunPlaylistExternalPackageLookupAsync([row]);
    }

    /// <summary>選択行・表の両入口で、開始前のLと確認中に先着したL/Pは副作用なしの一度の警告にします。</summary>
    [TestMethod]
    [DataRow(false, "before-L")]
    [DataRow(true, "before-L")]
    [DataRow(false, "after-L")]
    [DataRow(true, "after-L")]
    [DataRow(false, "after-P")]
    [DataRow(true, "after-P")]
    [DataRow(false, "closed")]
    [DataRow(true, "detached")]
    public async Task CollectionAdmission_RejectsCompetingRequestsAtTheEntry(bool tableScope, string condition)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, false, false);
        await fixture.InitializeAsync();
        fixture.Options = fixture.CreateOptions(false, false, lr2: true);
        var gateway = new CollectionGateway(files.RootDirectory, (_, _) => throw new AssertFailedException("受付拒否で通信しました。"));
        var confirmation = new TaskCompletionSource<UiConfirmationRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var decision = new TaskCompletionSource<UiDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialogs = new RecordingPlaylistUrlDialogService { ConfirmationObserver = request => confirmation.TrySetResult(request), PendingConfirmation = decision };
        BMSPlaylist store = null!;
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            captureStore: value => store = value, libraryProvider: () => fixture.Library, dialogService: dialogs,
            acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), optionsProvider: () => CollectionOptions(1, "Urls"),
            collectionAdmission: fixture.Owner.AdmitPlaylistCollection);
        const string diff = "https://diff.invalid/target.bms";
        string md5 = CollectionMd5s[0];
        BMSTable table = RegisterUnownedAcquisitionTable(store, 97, "Candidate",
            [CreatePlaylistEntry(md5, diffUrl: diff)], persistAndUnload: false);
        int activeProgress = 0;
        int dropEvents = 0;
        workspace.PlaylistUrlDownloadStatusChanged += (_, progress) => { if (progress.IsActive) { Interlocked.Increment(ref activeProgress); } };
        fixture.Owner.BatchStarted += _ => Interlocked.Increment(ref dropEvents);
        ChartFileOperationSynchronizer libraryAdmission = fixture.Library.OperationAdmission;
        ChartFileOperationSynchronizer playlistAdmission = fixture.Library.Lr2Synchronization.PlaylistOperationAdmission;
        IDisposable? blocker = null;
        Task operation = Task.CompletedTask;
        bool duringConfirmation = condition is "after-L" or "after-P";
        try
        {
            if (condition == "before-L") { Assert.IsTrue(libraryAdmission.TryEnter(out blocker)); }
            if (condition == "closed") { libraryAdmission.CloseAdmission(); }
            if (condition == "detached") { fixture.Owner.DetachLibrary(); }
            operation = tableScope
                ? workspace.RunUnownedPlaylistAcquisitionAsync([table], collectAutomatically: true)
                : workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5, diff: diff)]);
            if (duringConfirmation)
            {
                await AwaitCollectionSignalAsync(confirmation.Task, operation, "collection.confirmed-admission");
                Assert.IsFalse(libraryAdmission.IsActive);
                Assert.IsFalse(playlistAdmission.IsActive);
                Assert.IsTrue((condition == "after-P" ? playlistAdmission : libraryAdmission).TryEnter(out blocker));
                decision.SetResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK));
            }
            await operation.WaitAsync(TestContext.CancellationToken);
            Assert.HasCount(duringConfirmation ? 1 : 0, dialogs.Confirmations);
            if (condition is "closed" or "detached") { Assert.IsEmpty(dialogs.Messages); }
            else { Assert.AreEqual(Resources.Warn_LibraryOperationBusy, dialogs.Messages.Single().MessageBoxText); }
            Assert.AreEqual(condition is "before-L" or "after-L", libraryAdmission.IsActive);
            Assert.AreEqual(condition == "after-P", playlistAdmission.IsActive);
            blocker?.Dispose();
            blocker = null;
            await workspace.WaitForPlaylistUrlIdleAsync().WaitAsync(TestContext.CancellationToken);
            Assert.IsEmpty(gateway.Requests);
            Assert.AreEqual(0, fixture.Playback.StopCount);
            Assert.AreEqual(0, activeProgress);
            Assert.AreEqual(0, dropEvents);
            Assert.IsFalse(libraryAdmission.IsActive);
            Assert.IsFalse(playlistAdmission.IsActive);
        }
        finally
        {
            decision.TrySetResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel));
            blocker?.Dispose();
            await operation;
        }
    }

    /// <summary>収集受理後の再生停止が失敗すると通信と導入を始めず、受付を解放して要約を表示せずに元の故障を返します。利用者取消と別の取消例外が重なっても同じ結果を保ちます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CollectionAdmission_ReportsOriginalPlaybackStopFailureAfterRelease(bool unrelatedCancellation)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, false, false, holdPlayback: true);
        await fixture.InitializeAsync();
        fixture.Options = fixture.CreateOptions(false, false, lr2: true);
        var gateway = new CollectionGateway(files.RootDirectory, (_, _) => throw new AssertFailedException("再生停止前に通信しました。"));
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            libraryProvider: () => fixture.Library, dialogService: dialogs,
            acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), optionsProvider: () => CollectionOptions(1, "Urls"),
            collectionAdmission: fixture.Owner.AdmitPlaylistCollection);
        Exception original = unrelatedCancellation
            ? new OperationCanceledException("collection-playback-stop", new CancellationToken(true))
            : new IOException("collection-playback-stop");
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(CollectionMd5s[0], diff: "https://diff.invalid/target.bms")]);
        try
        {
            await AwaitCollectionSignalAsync(fixture.PlaybackEntered.Task, operation, "collection.playback-stop");
            Assert.IsTrue(fixture.Library.OperationAdmission.IsActive);
            Assert.IsTrue(fixture.Library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
            if (unrelatedCancellation) { workspace.CancelPlaylistUrlDownload(); }
            fixture.ReleasePlayback.SetException(original);
            Exception failure = await Assert.ThrowsAsync<Exception>(() => operation.WaitAsync(TestContext.CancellationToken));
            Assert.AreSame(original, failure);
            Assert.IsTrue(operation.IsFaulted);
            Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
            Assert.IsFalse(fixture.Library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
            Assert.IsEmpty(gateway.Requests);
            Assert.IsEmpty(dialogs.Messages);
            Assert.AreEqual(1, fixture.Playback.StopCount);
        }
        finally
        {
            fixture.ReleasePlayback.TrySetResult();
            try { await operation; }
            catch (Exception error) when (ReferenceEquals(error, original)) { }
        }
    }

    /// <summary>再生停止待ちに利用者が取り消し、停止が正常に終わると、通信せずに全対象を取消に数えた要約を一度表示し、受付を解放します。</summary>
    [TestMethod]
    public async Task CollectionAdmission_ReportsAllTargetsCanceledDuringPlaybackStop()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, false, false, holdPlayback: true);
        await fixture.InitializeAsync();
        fixture.Options = fixture.CreateOptions(false, false, lr2: true);
        var gateway = new CollectionGateway(files.RootDirectory, (_, _) => throw new AssertFailedException("取り消した収集が通信しました。"));
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            libraryProvider: () => fixture.Library, dialogService: dialogs,
            acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), optionsProvider: () => CollectionOptions(1, "Urls"),
            collectionAdmission: fixture.Owner.AdmitPlaylistCollection);
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync(
            [CollectionRow(CollectionMd5s[0], "https://files.invalid/first.zip"),
             CollectionRow(CollectionMd5s[1], "https://files.invalid/second.zip")]);
        try
        {
            await AwaitCollectionSignalAsync(fixture.PlaybackEntered.Task, operation, "collection.playback-stop-cancel");
            Assert.IsTrue(fixture.Library.OperationAdmission.IsActive);
            Assert.IsTrue(fixture.Library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
            workspace.CancelPlaylistUrlDownload();
            fixture.ReleasePlayback.SetResult();
            await operation.WaitAsync(TestContext.CancellationToken);
            await workspace.WaitForPlaylistUrlIdleAsync().WaitAsync(TestContext.CancellationToken);

            Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
            Assert.IsFalse(fixture.Library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
            Assert.IsEmpty(gateway.Requests);
            Assert.AreEqual(1, fixture.Playback.StopCount);
            Assert.HasCount(1, dialogs.Messages);
            Assert.AreEqual(CollectionSummary(2, 0, 0, 0, 0, 2), dialogs.Messages.Single().MessageBoxText);
            Assert.AreEqual(MessageBoxImage.Warning, dialogs.Messages.Single().Icon);
        }
        finally
        {
            fixture.ReleasePlayback.TrySetResult();
            await operation;
        }
    }

    /// <summary>表から固定した候補の所持を確認後に再判定し、非LR2の収集では別のPが使用中でもLだけで開始します。</summary>
    [TestMethod]
    public async Task CollectionAdmission_RechecksOwnershipAndLeavesPlaylistAdmissionAloneOutsideLr2()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        await using var fixture = new PackageInstallComponentTestSupport.AutomaticContinuationFixture(databaseScope, false, false);
        await fixture.InitializeAsync();
        var gateway = new CollectionGateway(files.RootDirectory, (_, _) => throw new AssertFailedException("確認後の所持済み譜面を通信しました。"));
        var confirmation = new TaskCompletionSource<UiConfirmationRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var decision = new TaskCompletionSource<UiDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialogs = new RecordingPlaylistUrlDialogService { ConfirmationObserver = request => confirmation.TrySetResult(request), PendingConfirmation = decision };
        BMSPlaylist store = null!;
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            captureStore: value => store = value, libraryProvider: () => fixture.Library, dialogService: dialogs,
            acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), optionsProvider: () => CollectionOptions(1, "Urls"),
            collectionAdmission: fixture.Owner.AdmitPlaylistCollection);
        string md5 = CollectionMd5s[0];
        BMSTable table = RegisterUnownedAcquisitionTable(store, 98, "Candidate",
            [CreatePlaylistEntry(md5, diffUrl: "https://diff.invalid/target.bms")], persistAndUnload: false);
        ChartFileOperationSynchronizer playlistAdmission = fixture.Library.Lr2Synchronization.PlaylistOperationAdmission;
        Assert.IsTrue(playlistAdmission.TryEnter(out IDisposable playlistLease));
        using (playlistLease)
        {
            Task operation = workspace.RunUnownedPlaylistAcquisitionAsync([table], collectAutomatically: true);
            try
            {
                await AwaitCollectionSignalAsync(confirmation.Task, operation, "collection.ownership-confirmation");
                fixture.Library.BmsCharts = [.. fixture.Library.BmsCharts, CollectionChart(md5)];
                table.entries = [.. table.entries, CreatePlaylistEntry(CollectionMd5s[1], diffUrl: "https://diff.invalid/late.bms")];
                decision.SetResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK));
                await operation.WaitAsync(TestContext.CancellationToken);
                Assert.AreEqual(CollectionSummary(1, 1, 0, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
                Assert.IsEmpty(gateway.Requests);
                Assert.AreEqual(1, fixture.Playback.StopCount);
                Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
                Assert.IsTrue(playlistAdmission.IsActive);
            }
            finally
            {
                decision.TrySetResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel));
                await operation;
            }
        }
    }

    /// <summary>選択した明細がすべて無効MD5でも、手動URLは従来どおりブラウザー配送と一括確認の対象に残ります。</summary>
    [TestMethod]
    public void UnownedCollection_InvalidSelectedRowsDisableOnlyAutomaticCollection()
    {
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(), dialogService: dialogs);
        object invalid = new PlaylistDetailSourceRow(LoadEntryWithTrailingLfInMd5(
            "https://body.invalid/song.zip", "https://diff.invalid/chart.bms"), null).CreateViewRow();
        object noMd5 = CollectionRow(string.Empty);
        PlaylistUrlContextMenuAvailability single = workspace.CapturePlaylistUrlContextMenuAvailability(invalid, [invalid]);
        PlaylistUrlContextMenuAvailability multiple = workspace.CapturePlaylistUrlContextMenuAvailability(invalid, [invalid, noMd5]);
        Assert.IsFalse(single.CanFindExternalPackage);
        Assert.IsFalse(multiple.CanFindExternalPackage);
        Assert.IsTrue(single.CanOpenUrl);
        Assert.IsTrue(single.CanOpenDiffUrl);
        Assert.IsTrue(multiple.CanOpenUrl);
        Assert.IsTrue(multiple.CanOpenDiffUrl);
        Assert.IsEmpty(dialogs.Confirmations);
    }

    // この継ぎ目を使うケースは、対象検査や確認で操作を終える。
    private static PlaylistCollectionAdmission AdmitCollectionConfirmation(BMSLibrary _, bool checkOnly)
        => checkOnly ? new(PlaylistCollectionAdmissionStatus.Ready)
            : throw new AssertFailedException("確認なしで収集を受け付けました。");

    private BMSLibrary CreateUnownedAcquisitionLibrary()
        => new TestBmsLibrary(databaseScope, ownedPlaylistStores[^1].SongDbPath, null, null, null,
            new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null));

    private static BMSTableEntry LoadEntryWithTrailingLfInMd5(string? bodyUrl = null, string? diffUrl = null)
    {
        string malformed = new string('f', 32) + "\n";
        var parsed = new BMSTable();
        parsed.LoadDataJSON(JsonSerializer.Serialize(new[] { new { title = "Trailing LF", md5 = malformed, url = bodyUrl, url_diff = diffUrl } }));
        BMSTableEntry entry = parsed.entries.Single();
        Assert.AreEqual(malformed, entry.md5);
        return entry;
    }

    private static Task PauseUnownedTableLoad(BMSTable table, ManualResetEventSlim releaseRead)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        table.PropertyChanged += OnLoadStateChanged;
        return started.Task;

        void OnLoadStateChanged(object? sender, PropertyChangedEventArgs change)
        {
            if (change.PropertyName == nameof(BMSTable.PlaylistEntriesLoadState)
                && table.PlaylistEntriesLoadState == PlaylistEntriesLoadState.Loading)
            {
                table.PropertyChanged -= OnLoadStateChanged;
                started.TrySetResult();
                releaseRead.Wait();
            }
        }
    }

    private static BMSTable RegisterUnownedAcquisitionTable(BMSPlaylist store, int id, string name,
        IReadOnlyList<BMSTableEntry> entries, bool persistAndUnload)
    {
        var table = new BMSTable { playlist_id = id, name = name, is_bmt_output = false, entries = entries };
        store.BMSTables.Add(table);
        if (persistAndUnload)
        {
            store.CommitBMSTableWithEntriesToDB(table);
            table.MarkEntriesNotLoaded();
        }
        return table;
    }
}
