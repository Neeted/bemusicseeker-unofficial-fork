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

    /// <summary>選択した未ロード表だけを読み、表をまたぐMD5の大小文字違いを一件にまとめます。URLなしでも有効MD5を収集します。</summary>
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
        var dialogs = new RecordingPlaylistUrlDialogService();
        BMSPlaylist store = null!;
        BMSLibrary library = null!;
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            captureStore: value => store = value, libraryProvider: () => library, collectionInstall: _ => install,
            acquisitionWorkflow: new PlaylistUrlAcquisitionWorkflow(gateway, _ => { }), dialogService: dialogs,
            optionsProvider: () => CollectionOptions(1, "GingerRush"),
            externalLookupService: new PlaylistExternalPackageLookupService(api));
        library = CreateUnownedAcquisitionLibrary();
        library.BmsCharts = [CollectionChart(c)];
        BMSTableEntry shaOnly = CreatePlaylistEntry(string.Empty);
        shaOnly.sha256 = new string('1', 64);
        BMSTable first = RegisterUnownedAcquisitionTable(store, 51, "First",
            [CreatePlaylistEntry(a.ToUpperInvariant()), CreatePlaylistEntry(c), shaOnly], persistAndUnload: true);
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
        Assert.AreEqual(string.Format(Resources.Confirm_SelectedPlaylistExternalPackageLookup, count, scope),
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
            captureStore: value => store = value, libraryProvider: () => library, dialogService: dialogs,
            optionsProvider: () => throw new AssertFailedException("無効なMD5で取得を始めました。"));
        library = CreateUnownedAcquisitionLibrary();
        BMSTable table = RegisterUnownedAcquisitionTable(store, 54, "Trailing LF",
            [LoadEntryWithTrailingLfInMd5()], persistAndUnload: false);

        await workspace.RunUnownedPlaylistAcquisitionAsync([table], collectAutomatically: true).WaitAsync(TestContext.CancellationToken);

        Assert.IsEmpty(dialogs.Confirmations);
        Assert.AreEqual(Resources.Warn_SelectedPlaylistExternalPackageLookupNoTargets, dialogs.Messages.Single().MessageBoxText);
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
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            captureStore: value => store = value, dialogService: dialogs,
            optionsProvider: () => throw new AssertFailedException("空の操作が取得を始めました。"));
        BMSTable table = RegisterUnownedAcquisitionTable(store, 61, "Empty", [], persistAndUnload: false);
        workspace.PlaylistUrlDownloadStatusChanged += (_, _) => Assert.Fail("空の操作に進捗が発生しました。");

        await workspace.RunUnownedPlaylistAcquisitionAsync([table], collectAutomatically).WaitAsync(TestContext.CancellationToken);

        Assert.IsEmpty(dialogs.Confirmations);
        Assert.AreEqual(collectAutomatically ? Resources.Warn_SelectedPlaylistExternalPackageLookupNoTargets
            : Resources.Warn_SelectedPlaylistUrlDownloadNoTargets, dialogs.Messages.Single().MessageBoxText);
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
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(), dialogService: dialogs,
            optionsProvider: () => throw new AssertFailedException("辞退した操作が取得を始めました。"));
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
    }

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
