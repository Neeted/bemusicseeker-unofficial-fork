using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Net;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using Newtonsoft.Json;
using Ribbit.Net;
using static BeMusicSeeker.TestSupport.Components.BmsPlaylistTestSupport;
using static BeMusicSeeker.TestSupport.Components.PlaylistTestFixture;

namespace BeMusicSeeker.Tests;


/// <summary>外部表取得の対象失敗と操作失敗を、実取得・SQLite・Workspace・STATUSの境界で確認します。</summary>
[TestClass]
public sealed class PlaylistExternalFailureBoundaryTests
{
    // MSTestが各ケースの実行前に必ず注入します。
    public TestContext TestContext { get; set; } = null!;

    private readonly ApplicationDatabaseScope databaseScope = new();

    /// <summary>
    /// 通常の取得失敗で全体同期が例外終了せず、旧表・成功表のDB・STATUSと受付解放を保つことを確認します。
    /// 全対象失敗も全件成功とは通知しません。明示的な再取得では同じ表の失敗状態が解消します。
    /// 進捗表示が失敗する行でも対象成否・DB・後続購読者への終端を保ち、成功した次操作へ失敗を持ち越しません。
    /// 原因一覧外の実NULパス失敗と起動schedulerの実work Taskも同じ混在入力で確認します。
    /// 予約済みバックグラウンド処理の内部故障と、終了要求なしの取消しを検出します。
    /// HTTPは既存loopback fixture、JSONは実ファイルを使い、WPF Windowや外部ネットワークは使いません。
    /// </summary>
    [TestMethod]
    [DataRow(404, "http", true, (int)PlaylistSyncStatusKind.Http404, false)]
    [DataRow(403, "http", true, (int)PlaylistSyncStatusKind.Http403, false)]
    [DataRow(400, "http", true, (int)PlaylistSyncStatusKind.HttpError, false)]
    [DataRow(200, "header", true, (int)PlaylistSyncStatusKind.HeaderParseError, false)]
    [DataRow(200, "data", true, (int)PlaylistSyncStatusKind.DataParseError, false)]
    [DataRow(200, "entry", true, (int)PlaylistSyncStatusKind.DataParseError, false)]
    [DataRow(200, "url", true, (int)PlaylistSyncStatusKind.InvalidDataUrl, false)]
    [DataRow(200, "page-scheme", true, (int)PlaylistSyncStatusKind.InvalidDataUrl, false)]
    [DataRow(200, "header-scheme", true, (int)PlaylistSyncStatusKind.InvalidDataUrl, false)]
    [DataRow(200, "data-scheme", true, (int)PlaylistSyncStatusKind.InvalidDataUrl, false)]
    [DataRow(200, "missing-file", true, (int)PlaylistSyncStatusKind.UnknownError, false)]
    [DataRow(200, "unknown-path", true, (int)PlaylistSyncStatusKind.UnknownError, false)]
    [DataRow(200, "unknown-startup", true, (int)PlaylistSyncStatusKind.UnknownError, false)]
    [DataRow(200, "oversized-html", true, (int)PlaylistSyncStatusKind.UnknownError, false)]
    [DataRow(200, "array-header", true, (int)PlaylistSyncStatusKind.HeaderParseError, false)]
    [DataRow(200, "json-with-html-meta", true, (int)PlaylistSyncStatusKind.HeaderParseError, false)]
    [DataRow(200, "header-not-found", true, (int)PlaylistSyncStatusKind.HeaderNotFound, false)]
    [DataRow(404, "http", false, (int)PlaylistSyncStatusKind.Http404, false)]
    [DataRow(200, "data", true, (int)PlaylistSyncStatusKind.DataParseError, true)]
    [DataRow(200, "data", false, (int)PlaylistSyncStatusKind.DataParseError, true)]
    [TestCategory("Playlist")]
    public async Task ExternalSync_SourceFailurePreservesStatusAndCommittedTables(
        int statusCode, string malformedPart, bool includeSuccessfulTarget, int expectedKind, bool failProgress)
    {
        var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var httpServers = new List<SingleRequestHttpServer>();
        var httpRequests = new List<Task>();
        SingleRequestHttpServer OwnHttpServer(SingleRequestHttpServer ownedServer) { httpServers.Add(ownedServer); return ownedServer; }

        using var httpOperation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        httpOperation.CancelAfter(TimeSpan.FromSeconds(30));

        string directory = Path.Combine(migrationWorkspace.RootDirectory, nameof(PlaylistExternalFailureBoundaryTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        SingleRequestHttpServer? server = null;
        PlaylistWorkspaceViewModel? workspace = null;
        Func<Task>? scheduledWork = null;
        Task? startupTask = null;
        var reservedTasks = new ReservedBackgroundTaskJoin();
        TestBmsPlaylist? acceptedPlaylist = null;
        TestBmsLibrary? acceptedLibrary = null;
        Exception? primary = null;
        try
        {
            Settings settings = TestSettingsFactory.OpenSettings(Path.Combine(directory, "user.config"));
            string songPath = CreateTempSongDbPath(databaseScope, directory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songPath);
            string header = Path.Combine(directory, "good-header.json");
            string data = Path.Combine(directory, "good-data.json");
            string badHeader = Path.Combine(directory, "bad-header.json");
            string badData = Path.Combine(directory, "bad-data.json");
            const string oldData = "[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"Before\",\"level\":\"1\"}]";
            File.WriteAllText(header, "{\"name\":\"Good\",\"symbol\":\"G\",\"data_url\":\"good-data.json\"}");
            File.WriteAllText(data, oldData);
            File.WriteAllText(badHeader, "{\"name\":\"Bad\",\"symbol\":\"B\",\"data_url\":\"bad-data.json\"}");
            File.WriteAllText(badData, oldData);
            var library = new TestBmsLibrary(databaseScope, songPath, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null), settings: settings);
            acceptedLibrary = library;
            var playlist = new TestBmsPlaylist(databaseScope, songPath, null, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(), () => new BeatorajaBmtOptionsSnapshot(), () => new CustomFolderOutputSettingsSnapshot(), CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope, songPath, CustomFolderOutputPhysicalSurface.Empty), settings: settings, uiScheduler: new TestUiScheduler(() => null));
            acceptedPlaylist = playlist;
            playlist.StartupBackgroundTaskScheduler = (_, _, _, work) => reservedTasks.Reserve(work);
            BMSTable good = await SingleRequestHttpServer.AwaitOperationAsync(playlist.ExternalSyncOwner.LoadExternalTableAsync(new Uri(header), cancellationToken: httpOperation.Token), httpRequests, httpOperation.Token);
            BMSTable bad = await SingleRequestHttpServer.AwaitOperationAsync(playlist.ExternalSyncOwner.LoadExternalTableAsync(new Uri(badHeader), cancellationToken: httpOperation.Token), httpRequests, httpOperation.Token);
            good.playlist_id = 7901;
            bad.playlist_id = 7902;
            good.is_bmt_output = false;
            bad.is_bmt_output = false;
            bad.entries[0].memo = "keep-local-memo";
            if (malformedPart == "http")
            {
                server = OwnHttpServer(new SingleRequestHttpServer(httpOperation.Token, [], responseStatusCode: (HttpStatusCode)statusCode));
                bad.Page_url = server.Address;
                bad.Header_url = server.Address;
            }
            Assert.IsTrue(good.EnableExternalSync());
            Assert.IsTrue(bad.EnableExternalSync());
            playlist.BMSTables = new ObservableCollection<BMSTable>(includeSuccessfulTarget ? [good, bad] : [bad]);
            playlist.CommitBMSTablesWithEntriesToDB(playlist.BMSTables);
            DateTime oldUpdate = bad.last_update;
            string oldHash = bad.data_sha256;
            File.WriteAllText(data, "[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"After\",\"level\":\"1\"},{\"md5\":\"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\",\"title\":\"Added\",\"level\":\"2\"}]");
            switch (malformedPart)
            {
                case "array-header": File.WriteAllText(badHeader, "[]"); break;
                case "oversized-html": File.WriteAllText(badHeader, "<html>" + new string(' ', PlaylistExternalNetworkOptionsSnapshot.Default.HtmlLimitBytes) + "<meta name=\"bmstable\" content=\"good-header.json\">"); break;
                case "json-with-html-meta": File.WriteAllText(badHeader, "{ invalid json }<html><meta name=\"bmstable\" content=\"good-header.json\"></html>"); break;
                case "header": File.WriteAllText(badHeader, "{ invalid json }"); break;
                case "data": File.WriteAllText(badData, "{ invalid json }"); break;
                case "missing-file": File.Delete(badData); break;
                case "unknown-path":
                case "unknown-startup":
                    // 明示file URIでは%00がNULへ展開され、読取りが原因一覧外のArgumentExceptionになる。
                    // DOS path由来の暗黙file URIでは%00がliteralのため、この境界を通らない。
                    bad.Page_url = new Uri(new Uri(badHeader).AbsoluteUri);
                    bad.Header_url = bad.Page_url;
                    File.WriteAllText(badHeader, "{\"name\":\"Bad\",\"symbol\":\"B\",\"data_url\":\"bad%00-data.json\"}");
                    break;
                case "header-not-found": File.WriteAllText(badHeader, "<html><body>No table</body></html>"); break;
                case "entry": File.WriteAllText(badData, "[1]"); break;
                case "url": File.WriteAllText(badHeader, "{\"name\":\"Bad\",\"symbol\":\"B\"}"); break;
                case "page-scheme": bad.Page_url = new Uri("ftp://example.invalid/table.json"); break;
                case "header-scheme": File.WriteAllText(badHeader, "<html><head><meta name=\"bmstable\" content=\"ftp://example.invalid/header.json\"></head></html>"); break;
                case "data-scheme": File.WriteAllText(badHeader, "{\"name\":\"Bad\",\"symbol\":\"B\",\"data_url\":\"ftp://example.invalid/data.json\"}"); break;
            }
            if (malformedPart == "unknown-startup")
            {
                workspace = SharedPlaylistWorkspaceFixture.CreateDetailWorkspace(out _,
                    playlistStoreProvider: () => playlist, playlistLibraryProvider: () => library,
                    externalSyncScheduler: (_, work) => { scheduledWork = work; return true; });
                workspace.RefreshPlaylistTreeTables(playlist, library);
            }
            else { workspace = CreatePlaylistWorkspace(playlist, library); }
            var progress = new List<PlaylistSyncProgressSnapshot>();
            var execution = new List<bool>();
            int queuedCount = 0;
            int referenceAppliedCount = 0;
            if (failProgress)
            {
                workspace.PlaylistExternalSyncQueued += (_, _) => throw new InvalidOperationException("queued display failed");
                workspace.PlaylistExternalSyncReferenceApplied += (_, _) => throw new InvalidOperationException("reference progress failed");
                workspace.PlaylistExternalSyncCompleted += (_, _) => throw new InvalidOperationException("completed display failed");
                workspace.PlaylistSyncProgressChanged += (_, _) => throw new InvalidOperationException("progress display failed");
            }
            workspace.PlaylistExternalSyncQueued += (_, _) => queuedCount++;
            workspace.PlaylistExternalSyncReferenceApplied += (_, _) => referenceAppliedCount++;
            workspace.PlaylistSyncProgressChanged += (_, change) => progress.Add(change.Snapshot);
            workspace.RequestProgressReporter = (_, running) =>
            {
                execution.Add(running);
                if (failProgress) { throw new InvalidOperationException("request display failed"); }
            };
            int completedCount = 0;
            bool reportedSkipped = true;
            bool reportedSuccess = true;
            workspace.PlaylistExternalSyncCompleted += (_, completion) =>
            {
                completedCount++;
                reportedSuccess = completion.Succeeded;
                reportedSkipped = completion.WasSkipped;
            };

            // 全体再読込みが使う同期入口を直接待つ。失敗をAssert.Throwsで成功条件にしません。
            if (malformedPart == "unknown-startup")
            {
                // 起動時と同じ予約入口で、schedulerが所有する実work Taskを終端まで待つ。
                workspace.QueueExternalPlaylistSync("Initialize", false, true, 1);
                Assert.IsNotNull(scheduledWork);
                startupTask = Task.Run(scheduledWork);
                await SingleRequestHttpServer.AwaitOperationAsync(startupTask, httpRequests, httpOperation.Token);
                Assert.IsTrue(startupTask.IsCompletedSuccessfully);
            }
            else { await SingleRequestHttpServer.AwaitOperationAsync(workspace.RunExternalPlaylistSyncAsync("source-failure", true, true, 1), httpRequests, httpOperation.Token); }
            Assert.AreEqual(1, completedCount);
            Assert.IsFalse(reportedSuccess);
            Assert.IsFalse(reportedSkipped);
            Assert.AreEqual(1, queuedCount);
            Assert.AreEqual(1, referenceAppliedCount);
            Assert.IsTrue(progress.Any(snapshot => snapshot.IsActive));
            Assert.IsFalse(progress.Last().IsActive);
            CollectionAssert.AreEqual(new[] { true, false }, execution);
            Assert.IsFalse(playlist.IsPlaylistUpdating);
            bool admissionAccepted = playlist.TryEnterPlaylistMutation(out IDisposable admission);
            admission?.Dispose();
            Assert.IsTrue(admissionAccepted, "失敗した同期の受付を解放します。");
            Assert.AreSame(bad, playlist.BMSTables.Single(table => table.playlist_id == 7902));
            Assert.AreEqual(oldUpdate, bad.last_update);
            Assert.AreEqual(oldHash, bad.data_sha256);
            Assert.AreEqual("keep-local-memo", bad.entries.Single().memo);
            PlaylistSyncRuntimeStatus status = workspace.CapturePlaylistSyncStatusSnapshot()["id:7902"];
            Assert.AreEqual((PlaylistSyncStatusKind)expectedKind, status.Kind);
            Assert.IsTrue(status.HasFailureStatus);
            Assert.IsFalse(string.IsNullOrWhiteSpace(status.StatusText));
            Assert.IsFalse(status.Detail.Contains("System.AggregateException", StringComparison.Ordinal));
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songPath).OpenSongDbReadOnly())
            {
                Assert.AreEqual(1, db.Table<LR2SongDBExtended.playlist_entry>().Count(entry => entry.playlist_id == 7902));
                LR2SongDBExtended.playlist retained = db.Find<LR2SongDBExtended.playlist>(7902);
                Assert.AreEqual(oldHash, retained.data_sha256);
                Assert.AreEqual(oldUpdate, retained.last_update);
                LR2SongDBExtended.playlist_entry retainedEntry = db.Table<LR2SongDBExtended.playlist_entry>().Where(entry => entry.playlist_id == 7902).Single();
                Assert.AreEqual("Before", retainedEntry.title);
                Assert.AreEqual("keep-local-memo", retainedEntry.memo);
                if (includeSuccessfulTarget)
                {
                    Assert.AreEqual(2, db.Table<LR2SongDBExtended.playlist_entry>().Count(entry => entry.playlist_id == 7901));
                    Assert.AreEqual(2, playlist.BMSTables.Single(table => table.playlist_id == 7901).entries.Count);
                    Assert.IsFalse(workspace.CapturePlaylistSyncStatusSnapshot()["id:7901"].HasFailureStatus);
                }
            }

            if (malformedPart is "unknown-path" or "unknown-startup")
            {
                // 原因一覧外の実読取り失敗は対象に残り、一般操作のException/ThrowIfFailedへ戻らない。
                PlaylistExternalSyncOwner.PlaylistReloadOperationResult result =
                    await SingleRequestHttpServer.AwaitOperationAsync(playlist.ExternalSyncOwner.ReloadPlaylistTargetsAsync([bad], cancellationToken: httpOperation.Token), httpRequests, httpOperation.Token);
                Assert.IsInstanceOfType<ArgumentException>(result.Single().Exception);
                Assert.IsTrue(result.Single().IsHandledExternalLoadFailure);
                Assert.IsFalse(result.Single().Succeeded);
                Assert.IsNull(result.Exception);
                result.ThrowIfFailed();
            }

            // 同じ対象の入力を修正して明示的に再取得する。過去の失敗を次操作へ持ち越しません。
            bad.Page_url = new Uri(badHeader);
            bad.Header_url = new Uri(badHeader);
            File.WriteAllText(badHeader, "{\"name\":\"Bad\",\"symbol\":\"B\",\"data_url\":\"bad-data.json\"}");
            File.WriteAllText(badData, oldData);
            playlist.CommitBMSTableHeaderToDB(bad);
            await SingleRequestHttpServer.AwaitOperationAsync(workspace.ResyncPlaylistsAsync([bad]), httpRequests, httpOperation.Token);
            Assert.IsFalse(workspace.CapturePlaylistSyncStatusSnapshot()["id:7902"].HasFailureStatus);

            // 同じ表示障害を残した全件成功の同期でも、実結果・終端・次の受付を保持します。
            await SingleRequestHttpServer.AwaitOperationAsync(workspace.RunExternalPlaylistSyncAsync("source-recovered", true, true, 2), httpRequests, httpOperation.Token);
            Assert.AreEqual(2, completedCount);
            Assert.IsTrue(reportedSuccess);
            Assert.IsFalse(reportedSkipped);
            Assert.AreEqual(2, queuedCount);
            Assert.AreEqual(2, referenceAppliedCount);
            Assert.IsFalse(progress.Last().IsActive);
            CollectionAssert.AreEqual(new[] { true, false, true, false }, execution);
            bool freshAdmissionAccepted = playlist.TryEnterPlaylistMutation(out IDisposable freshAdmission);
            freshAdmission?.Dispose();
            Assert.IsTrue(freshAdmissionAccepted);
            await reservedTasks.JoinBeforeShutdownAsync(reserved => SingleRequestHttpServer.AwaitOperationAsync(reserved, httpRequests, httpOperation.Token));
        }
        catch (Exception error) { primary = error; throw; }
        finally
        {
            using var httpCleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            acceptedPlaylist?.RequestShutdown("http-fixture-cleanup");
            httpOperation.Cancel();
            Exception? httpJoinFailure = null;
            try { await SingleRequestHttpServer.CompleteCleanupAsync(httpCleanup.Token, primary, httpRequests.Concat(new Task?[] { startupTask }.OfType<Task>().Where(task => !task.IsCompleted)), httpServers.ToArray()); }
            catch (Exception httpJoinError) { httpJoinFailure = httpJoinError; }
            if (httpJoinFailure != null && httpCleanup.IsCancellationRequested) { throw httpJoinFailure; }
            try
            {
                var failures = new List<Exception>();
                async Task Clean(Func<Task> work) { try { await (work()).WaitAsync(httpCleanup.Token); } catch (Exception error) { failures.Add(error); } }

                if (startupTask != null) { await Clean(() => startupTask); }
                if (acceptedPlaylist != null) { await Clean(acceptedPlaylist.WaitForPlaylistMutationIdleAsync); }
                if (workspace != null)
                {
                    await Clean(workspace.WaitForDetailBuildIdleAsync); await Clean(workspace.WaitForPlaylistSummaryDataBuildIdleAsync); await Clean(workspace.WaitForPlaylistReloadCleanupIdleAsync);
                    await Clean(() => { httpCleanup.Token.ThrowIfCancellationRequested(); workspace.RefreshPlaylistTreeTables(null); workspace.Dispose(); return Task.CompletedTask; });
                }
                if (acceptedPlaylist != null) { await reservedTasks.JoinAfterShutdownAsync(acceptedPlaylist.StartupReadiness.ShutdownToken, Clean); }
                acceptedPlaylist?.RequestShutdown("source-failure-test"); acceptedLibrary?.RequestShutdown("source-failure-test");

                await Clean(() => { httpCleanup.Token.ThrowIfCancellationRequested(); Directory.Delete(directory, recursive: true); migrationWorkspace.Dispose(); return Task.CompletedTask; });
                if (failures.Count > 0) { if (primary == null) { throw new AggregateException(failures); } Console.WriteLine(new AggregateException(failures)); }

            }
            catch (Exception httpSecondaryError)
            {
                if (httpJoinFailure != null) { throw new AggregateException(httpJoinFailure, httpSecondaryError); }
                if (primary != null) { throw new AggregateException(primary, httpSecondaryError); }
                throw;
            }
            if (httpJoinFailure != null) { throw httpJoinFailure; }
        }
    }
    /// <summary>
    /// HTTPと不正ヘッダーの実取得で、取得境界が元例外・取得元を診断し、STATUSへ分類だけを渡します。
    /// 診断先が失敗する行でも元原因を置き換えません。Workspaceの表示・参照・DB保持は実再取得テストへ分担します。
    /// </summary>
    [TestMethod]
    [DataRow(403, "", false, (int)PlaylistSyncStatusKind.Http403)]
    [DataRow(403, "", true, (int)PlaylistSyncStatusKind.Http403)]
    [DataRow(200, "{", false, (int)PlaylistSyncStatusKind.HeaderParseError)]
    [DataRow(200, "{", true, (int)PlaylistSyncStatusKind.HeaderParseError)]
    [TestCategory("Playlist")]
    public async Task ExternalLoad_ReportsOriginalFailureWithoutRetainingItInStatus(
        int statusCode, string responseBody, bool failLogging, int expectedKind)
    {
        var httpServers = new List<SingleRequestHttpServer>();
        var httpRequests = new List<Task>();
        SingleRequestHttpServer OwnHttpServer(SingleRequestHttpServer ownedServer) { httpServers.Add(ownedServer); return ownedServer; }

        using var httpOperation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        httpOperation.CancelAfter(TimeSpan.FromSeconds(30));
        SingleRequestHttpServer? server = null;

        Exception? httpFailure = null;
        try
        {
            server = OwnHttpServer(new SingleRequestHttpServer(httpOperation.Token,
                Encoding.UTF8.GetBytes(responseBody), responseStatusCode: (HttpStatusCode)statusCode));
            var recommended = new PlaylistRecommendedTableOwner(
                static _ => Task.FromException<WalkureScoreInput>(new InvalidOperationException("内蔵推薦は対象外です。")),
                new PlaylistOperationNotificationOwner(),
                static () => new CustomFolderOutputSettingsSnapshot());
            var diagnostics = new ConcurrentQueue<(Exception Exception, string Message)>();
            var owner = new PlaylistExternalSyncOwner(AppHttpClient.Shared, recommended,
                (exception, message) =>
                {
                    diagnostics.Enqueue((exception, message));
                    if (failLogging) { throw new IOException("診断先への書込みに失敗しました。"); }
                },
                static () => false, static _ => { });

            Exception failure;
            if (statusCode == (int)HttpStatusCode.OK)
            {
                failure = await SingleRequestHttpServer.AwaitOperationAsync(Assert.ThrowsExactlyAsync<PlaylistHeaderParseException>(
                    () => owner.LoadExternalTableAsync(server.Address, cancellationToken: httpOperation.Token)), httpRequests, httpOperation.Token);
                Assert.IsInstanceOfType(failure.InnerException, typeof(JsonReaderException));
            }
            else
            {
                AppHttpRequestException httpException = await SingleRequestHttpServer.AwaitOperationAsync(Assert.ThrowsExactlyAsync<AppHttpRequestException>(
                    () => owner.LoadExternalTableAsync(server.Address, cancellationToken: httpOperation.Token)), httpRequests, httpOperation.Token);
                Assert.AreEqual((HttpStatusCode)statusCode, httpException.StatusCode);
                Assert.AreEqual(server.Address, httpException.ResponseUri);
                failure = httpException;
            }

            Assert.AreEqual(1, diagnostics.Count);
            (Exception loggedException, string loggedMessage) = diagnostics.Single();
            Assert.AreSame(failure, loggedException, "元原因を含む例外を診断先へ渡します。");
            StringAssert.Contains(loggedMessage, "playlist_external_load_failed");
            StringAssert.Contains(loggedMessage, "pageUri=" + server.Address);

            var status = PlaylistSyncAttemptResult.CreateReportedExternalFailure(
                null, server.Address, failure);
            Assert.AreEqual((PlaylistSyncStatusKind)expectedKind, status.FailureKind);
            Assert.AreEqual(server.Address, status.PageUri);
            Assert.IsFalse(status.Succeeded);
            Assert.IsNull(status.Exception);
            Assert.AreEqual(string.Empty, status.Detail);
        }
        catch (Exception failure) { httpFailure = failure; throw; }
        finally
        {
            using var httpCleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            httpOperation.Cancel();
            await SingleRequestHttpServer.CompleteCleanupAsync(httpCleanup.Token, httpFailure, httpRequests, httpServers.ToArray());
        }
    }

    /// <summary>
    /// 外部取得が成功しても実SQLite保存の失敗を処理済み取得失敗にせず、旧正本と受付終端を保って表面化します。
    /// 故障triggerを除いた次の明示要求で同じ入力を確定でき、保存失敗を取得失敗として捨てる誤りを検出します。
    /// </summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task ExternalReload_DatabaseSaveFailureRemainsUnhandledAndPreservesCommittedTable()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(migrationWorkspace.RootDirectory, nameof(PlaylistExternalFailureBoundaryTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string songPath = CreateTempSongDbPath(databaseScope, directory);
        bool triggerCreated = false;
        try
        {
            Settings settings = TestSettingsFactory.CreateIsolatedSettings();
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songPath);
            string header = Path.Combine(directory, "header.json"), data = Path.Combine(directory, "data.json");
            File.WriteAllText(header, "{\"name\":\"External\",\"symbol\":\"E\",\"data_url\":\"data.json\"}");
            File.WriteAllText(data, "[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"Before\",\"level\":\"1\"}]");
            var playlist = new TestBmsPlaylist(databaseScope, songPath, null, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(), () => new BeatorajaBmtOptionsSnapshot(), () => new CustomFolderOutputSettingsSnapshot(), CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope, songPath, CustomFolderOutputPhysicalSurface.Empty), settings: settings, uiScheduler: new TestUiScheduler(() => null));
            BMSTable oldTable = await playlist.ExternalSyncOwner.LoadExternalTableAsync(new Uri(header));
            oldTable.playlist_id = 7903;
            oldTable.is_bmt_output = false;
            Assert.IsTrue(oldTable.EnableExternalSync());
            playlist.BMSTables = new ObservableCollection<BMSTable>([oldTable]);
            playlist.CommitBMSTableWithEntriesToDB(oldTable);
            string oldHash = oldTable.data_sha256;
            File.WriteAllText(data, "[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"After\",\"level\":\"1\"},{\"md5\":\"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\",\"title\":\"Added\",\"level\":\"2\"}]");
            using (LR2SongDBExtended db = databaseScope.OpenSongWrite(songPath))
            {
                db.Execute("CREATE TRIGGER external_save_failure BEFORE INSERT ON playlist WHEN NEW.playlist_id = 7903 BEGIN SELECT RAISE(ABORT, 'external DB save failure'); END;");
                triggerCreated = true;
            }

            PlaylistExternalSyncOwner.PlaylistReloadOperationResult result =
                await playlist.ExternalSyncOwner.ReloadPlaylistTargetsAsync([oldTable]);
            PlaylistExternalSyncOwner.PlaylistReloadTargetResult target = result.Single();
            Assert.IsFalse(target.IsHandledExternalLoadFailure);
            Assert.IsFalse(target.Succeeded);
            Assert.IsFalse(target.StatePersisted);
            Assert.IsNotNull(target.Exception);
            Assert.IsNotNull(result.Exception);
            StringAssert.Contains(result.Exception.ToString(), "external DB save failure");
            Exception? surfaced = null;
            try { result.ThrowIfFailed(); } catch (Exception failure) { surfaced = failure; }
            Assert.IsNotNull(surfaced);
            StringAssert.Contains(surfaced?.ToString() ?? string.Empty, "external DB save failure");
            Assert.AreSame(oldTable, playlist.BMSTables.Single());
            Assert.AreEqual(oldHash, oldTable.data_sha256);
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songPath).OpenSongDbReadOnly())
            {
                Assert.AreEqual(oldHash, db.Table<BMSTable>().Single().data_sha256);
                Assert.AreEqual("Before", db.Table<LR2SongDBExtended.playlist_entry>().Single().title);
            }
            Assert.IsFalse(playlist.IsPlaylistUpdating);
            bool accepted = playlist.TryEnterPlaylistMutation(out IDisposable admission);
            admission?.Dispose();
            Assert.IsTrue(accepted);
            using (LR2SongDBExtended db = databaseScope.OpenSongWrite(songPath)) { db.Execute("DROP TRIGGER external_save_failure;"); }
            triggerCreated = false;
            PlaylistExternalSyncOwner.PlaylistReloadOperationResult next =
                await playlist.ExternalSyncOwner.ReloadPlaylistTargetsAsync([oldTable]);
            next.ThrowIfFailed();
            Assert.IsTrue(next.Single().Succeeded);
            Assert.AreEqual(2, playlist.BMSTables.Single().entries.Count);
            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songPath).OpenSongDbReadOnly();
            Assert.AreEqual(2, verify.Table<LR2SongDBExtended.playlist_entry>().Count());
        }
        finally
        {
            if (triggerCreated)
            {
                using LR2SongDBExtended cleanup = databaseScope.OpenSongWrite(songPath);
                cleanup.Execute("DROP TRIGGER external_save_failure;");
            }
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>登録済みfile/HTTPの通常同期・手動再取得で任意日時だけを省略し、全行・旧adddate/memo・DB・非失敗STATUS/receipt・次受付を保ちます。
    /// 予約済みバックグラウンド処理の内部故障と、終了要求なしの取消しを検出します。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    [TestCategory("Playlist")]
    public async Task ExternalSync_CompatibleDatesPreserveAdoptedRowsAndLocalState(bool useHttp, bool manual)
    {
        var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var httpServers = new List<SingleRequestHttpServer>();
        var httpRequests = new List<Task>();
        SingleRequestHttpServer OwnHttpServer(SingleRequestHttpServer ownedServer) { httpServers.Add(ownedServer); return ownedServer; }

        using var httpOperation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        httpOperation.CancelAfter(TimeSpan.FromSeconds(30));

        string directory = Path.Combine(migrationWorkspace.RootDirectory, nameof(PlaylistExternalFailureBoundaryTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var reservedTasks = new ReservedBackgroundTaskJoin();
        TestBmsPlaylist? playlist = null; TestBmsLibrary? library = null; PlaylistWorkspaceViewModel? workspace = null;
        SingleRequestHttpServer? server = null;
        Exception? primary = null;
        try
        {
            Settings settings = TestSettingsFactory.OpenSettings(Path.Combine(directory, "user.config"));
            settings.EnablePlaylistUrlCompletion = false;
            settings.OperationModeLR2DB = false;
            string path = CreateTempSongDbPath(databaseScope, directory); PlaylistPersistenceRepository.EnsureSchema(databaseScope, path);
            string headerPath = Path.Combine(directory, "header.json"), dataPath = Path.Combine(directory, "data.json");
            const string validHeader = "{\"name\":\"Date external\",\"data_url\":\"data.json\"}";
            const string originalRows = "[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"Old\",\"adddate\":\"2020-01-02\"}]";
            File.WriteAllText(headerPath, validHeader); File.WriteAllText(dataPath, originalRows);
            playlist = new TestBmsPlaylist(databaseScope, path, null, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(), () => new BeatorajaBmtOptionsSnapshot(), () => new CustomFolderOutputSettingsSnapshot { OperationModeLR2DB = false }, settings: settings, uiScheduler: new TestUiScheduler(() => null))
            { BMSTables = [] };
            playlist.StartupBackgroundTaskScheduler = (_, _, _, work) => reservedTasks.Reserve(work);
            library = new TestBmsLibrary(databaseScope, path, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null), settings: settings);
            var old = new BMSTable(validHeader, null, new Uri(headerPath), originalRows)
            { playlist_id = 7910, last_update = new DateTime(2021, 2, 3), is_bmt_output = false };
            old.entries.Single().memo = "local memo";
            playlist.BMSTables.Add(old); playlist.CommitBMSTableWithEntriesToDB(old);
            const string invalidRows = "[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"Updated\",\"adddate\":\"12/11/2025\"},{\"title\":\"Keep valid\",\"adddate\":\"2026-10-19\"},{\"title\":\"Keep invalid\",\"adddate\":1700000000000}]";
            File.WriteAllText(dataPath, invalidRows);
            string invalidHeader = "{\"name\":\"Date external\",\"last_update\":\"bad header date\",\"data_url\":\"" + new Uri(dataPath).AbsoluteUri + "\"}";
            File.WriteAllText(headerPath, invalidHeader);
            if (useHttp)
            {
                server = OwnHttpServer(new SingleRequestHttpServer(httpOperation.Token, Encoding.UTF8.GetBytes(invalidHeader)));
                old.Page_url = server.Address; old.Header_url = server.Address;
                playlist.CommitBMSTableHeaderToDB(old);
            }
            var dialogs = new PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService();
            workspace = CreatePlaylistWorkspace(playlist, library, playlistWorkspaceDialogService: dialogs);
            var progress = new List<PlaylistSyncProgressSnapshot>();
            workspace.PlaylistSyncProgressChanged += (_, args) => progress.Add(args.Snapshot);
            bool? succeeded = null;
            workspace.PlaylistExternalSyncCompleted += (_, args) => succeeded = args.Succeeded;
            if (manual) { await SingleRequestHttpServer.AwaitOperationAsync(workspace.ResyncPlaylistsAsync([old]), httpRequests, httpOperation.Token); }
            else { await SingleRequestHttpServer.AwaitOperationAsync(workspace.RunExternalPlaylistSyncAsync("compatible-dates", true, true, 1), httpRequests, httpOperation.Token); Assert.AreEqual(true, succeeded); }
            await SingleRequestHttpServer.AwaitOperationAsync(workspace.WaitForDetailBuildIdleAsync(), httpRequests, httpOperation.Token); await SingleRequestHttpServer.AwaitOperationAsync(workspace.WaitForPlaylistSummaryDataBuildIdleAsync(), httpRequests, httpOperation.Token); await SingleRequestHttpServer.AwaitOperationAsync(workspace.WaitForPlaylistReloadCleanupIdleAsync(), httpRequests, httpOperation.Token);
            BMSTable current = playlist.BMSTables.Single();
            CollectionAssert.AreEquivalent(new[] { "Updated", "Keep valid", "Keep invalid" }, current.entries.Select(entry => entry.title).ToArray());
            Assert.AreEqual("local memo", current.entries.Single(entry => entry.title == "Updated").memo);
            Assert.AreEqual(new DateTime(2020, 1, 2), current.entries.Single(entry => entry.title == "Updated").adddate);
            Assert.IsFalse(workspace.CapturePlaylistSyncStatusSnapshot()["id:7910"].HasFailureStatus);
            Assert.AreEqual(0, dialogs.MessageRequests.Count, "任意日時の不適合をUI通知へ流しません。");
            Assert.IsTrue(progress.Any(item => item.IsActive)); Assert.IsFalse(progress.Last().IsActive);
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), path).OpenSongDbReadOnly())
            {
                Assert.AreEqual(3, db.Table<BMSTableEntry>().Count());
                BMSTableEntry persisted = db.Table<BMSTableEntry>().Single(entry => entry.md5 == new string('a', 32));
                Assert.AreEqual("local memo", persisted.memo); Assert.AreEqual(new DateTime(2020, 1, 2), persisted.adddate);
            }
            Assert.IsTrue(playlist.TryEnterPlaylistMutation(out IDisposable admission)); admission.Dispose();
            // 別の明示要求を再取得でき、先行日時の不適合を失敗として持ち越しません。
            current.Page_url = new Uri(headerPath); current.Header_url = new Uri(headerPath); playlist.CommitBMSTableHeaderToDB(current);
            File.WriteAllText(headerPath, validHeader); File.WriteAllText(dataPath, originalRows);
            await SingleRequestHttpServer.AwaitOperationAsync(workspace.ResyncPlaylistsAsync([current]), httpRequests, httpOperation.Token);
            Assert.IsFalse(workspace.CapturePlaylistSyncStatusSnapshot()["id:7910"].HasFailureStatus);
            await reservedTasks.JoinBeforeShutdownAsync(reserved => SingleRequestHttpServer.AwaitOperationAsync(reserved, httpRequests, httpOperation.Token));
        }
        catch (Exception error) { primary = error; throw; }
        finally
        {
            using var httpCleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            playlist?.RequestShutdown("http-fixture-cleanup");
            httpOperation.Cancel();
            Exception? httpJoinFailure = null;
            try { await SingleRequestHttpServer.CompleteCleanupAsync(httpCleanup.Token, primary, httpRequests, httpServers.ToArray()); }
            catch (Exception httpJoinError) { httpJoinFailure = httpJoinError; }
            if (httpJoinFailure != null && httpCleanup.IsCancellationRequested) { throw httpJoinFailure; }
            try
            {
                var failures = new List<Exception>();
                async Task Clean(Func<Task> work) { try { await (work()).WaitAsync(httpCleanup.Token); } catch (Exception error) { failures.Add(error); } }

                if (playlist != null) { await Clean(playlist.WaitForPlaylistMutationIdleAsync); }
                if (workspace != null)
                {
                    await Clean(workspace.WaitForDetailBuildIdleAsync); await Clean(workspace.WaitForPlaylistSummaryDataBuildIdleAsync); await Clean(workspace.WaitForPlaylistReloadCleanupIdleAsync);
                    await Clean(() => { httpCleanup.Token.ThrowIfCancellationRequested(); workspace.RefreshPlaylistTreeTables(null); workspace.Dispose(); return Task.CompletedTask; });
                }
                if (playlist != null) { await reservedTasks.JoinAfterShutdownAsync(playlist.StartupReadiness.ShutdownToken, Clean); }
                playlist?.RequestShutdown("compatible-date-sync"); library?.RequestShutdown("compatible-date-sync");

                await Clean(() => { httpCleanup.Token.ThrowIfCancellationRequested(); Directory.Delete(directory, recursive: true); migrationWorkspace.Dispose(); return Task.CompletedTask; });
                if (failures.Count > 0) { if (primary == null) { throw new AggregateException(failures); } Console.WriteLine(new AggregateException(failures)); }

            }
            catch (Exception httpSecondaryError)
            {
                if (httpJoinFailure != null) { throw new AggregateException(httpJoinFailure, httpSecondaryError); }
                if (primary != null) { throw new AggregateException(primary, httpSecondaryError); }
                throw;
            }
            if (httpJoinFailure != null) { throw httpJoinFailure; }
        }
    }

    /// <summary>
    /// スコアDBを利用できない構成で同期ONのおすすめ表がある起動時の外部同期が、予約した処理のTaskを例外にせず完了し、
    /// 外部表の新しい内容をDBへ反映し、おすすめ表のDBと参照を保つことを実SQLiteとWorkspaceの境界で確認します。
    /// おすすめ表のSTATUSは失敗のまま原因を残し、完了通知は全件成功とせず、更新中状態と次の受付を解放します。
    /// 検出する誤り: 未設定が集約例外として再送出され起動時Taskが失敗する、他の表の同期が妨げられる、失敗を成功へ置き換える、受付の持越し。
    /// 条件の組合せはowner単位のテストが担い、HTTP・WPF Windowは使いません。
    /// </summary>
    [TestMethod]
    [TestCategory("Playlist")]
    public async Task ExternalSync_StartupWithoutScoreDatabaseCompletesAndKeepsRecommendedTable()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(migrationWorkspace.RootDirectory, nameof(PlaylistExternalFailureBoundaryTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        PlaylistWorkspaceViewModel? workspace = null;
        TestBmsPlaylist? playlist = null;
        TestBmsLibrary? library = null;
        Func<Task>? scheduledWork = null;
        Task? startupTask = null;
        Exception? primary = null;
        try
        {
            Settings settings = TestSettingsFactory.OpenSettings(Path.Combine(directory, "user.config"));
            string songPath = CreateTempSongDbPath(databaseScope, directory);
            PlaylistPersistenceRepository.EnsureSchema(databaseScope, songPath);
            string header = Path.Combine(directory, "header.json"), data = Path.Combine(directory, "data.json");
            File.WriteAllText(header, "{\"name\":\"External\",\"symbol\":\"E\",\"data_url\":\"data.json\"}");
            File.WriteAllText(data, "[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"Before\",\"level\":\"1\"}]");
            WalkureScoreInput scoreInput = ReadWalkureInput("standard");
            library = new TestBmsLibrary(databaseScope, songPath, null, null, null, new UnexpectedBmsLibraryDialogService(), new TestUiScheduler(() => null), settings: settings);
            playlist = new TestBmsPlaylist(databaseScope, songPath, null, null, null, () => new PlaylistUrlCompletionOptionsSnapshot(), () => new BeatorajaBmtOptionsSnapshot(), () => new CustomFolderOutputSettingsSnapshot(), CreateDeterministicLr2PlaylistFolderSynchronizationPort(databaseScope, songPath, CustomFolderOutputPhysicalSurface.Empty), settings: settings, uiScheduler: new TestUiScheduler(() => null),
                recommendationScoreReader: _ => Task.FromResult(scoreInput));
            BMSTable external = await playlist.ExternalSyncOwner.LoadExternalTableAsync(new Uri(header), cancellationToken: TestContext.CancellationToken);
            BMSTable recommended = await playlist.ExternalSyncOwner.LoadExternalTableAsync(new Uri("bmseeker:table.recommended"), cancellationToken: TestContext.CancellationToken);
            external.playlist_id = 7921;
            recommended.playlist_id = 7922;
            external.is_bmt_output = false;
            recommended.is_bmt_output = false;
            Assert.IsTrue(external.EnableExternalSync());
            Assert.IsTrue(recommended.is_external_sync);
            playlist.BMSTables = new ObservableCollection<BMSTable>([external, recommended]);
            playlist.CommitBMSTablesWithEntriesToDB(playlist.BMSTables);
            string recommendedHash = recommended.data_sha256;
            DateTime recommendedUpdate = recommended.last_update;
            int recommendedRows = recommended.entries.Count;
            Assert.IsTrue(recommendedRows > 0);
            File.WriteAllText(data, "[{\"md5\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"title\":\"Before\",\"level\":\"1\"},{\"md5\":\"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\",\"title\":\"Added\",\"level\":\"2\"}]");
            scoreInput = new WalkureScoreInput(ScoreTableLoadStatus.NotConfigured, System.Collections.Immutable.ImmutableDictionary<string, WalkureLamp>.Empty);

            workspace = SharedPlaylistWorkspaceFixture.CreateDetailWorkspace(out _,
                playlistStoreProvider: () => playlist, playlistLibraryProvider: () => library,
                externalSyncScheduler: (_, work) => { scheduledWork = work; return true; });
            workspace.RefreshPlaylistTreeTables(playlist, library);
            int completedCount = 0;
            bool reportedSuccess = true, reportedSkipped = true;
            workspace.PlaylistExternalSyncCompleted += (_, completion) =>
            {
                completedCount++;
                reportedSuccess = completion.Succeeded;
                reportedSkipped = completion.WasSkipped;
            };

            // 起動時と同じ予約入口で、schedulerが所有する実work Taskを終端まで待つ。
            workspace.QueueExternalPlaylistSync("Initialize", false, true, 1);
            Assert.IsNotNull(scheduledWork);
            startupTask = Task.Run(scheduledWork);
            await startupTask.WaitAsync(TestContext.CancellationToken);
            Assert.IsTrue(startupTask.IsCompletedSuccessfully);
            Assert.AreEqual(1, completedCount);
            Assert.IsFalse(reportedSuccess);
            Assert.IsFalse(reportedSkipped);

            IReadOnlyDictionary<string, PlaylistSyncRuntimeStatus> statuses = workspace.CapturePlaylistSyncStatusSnapshot();
            PlaylistSyncRuntimeStatus recommendedStatus = statuses["id:7922"];
            Assert.AreEqual(PlaylistSyncStatusKind.UnknownError, recommendedStatus.Kind);
            Assert.IsTrue(recommendedStatus.HasFailureStatus);
            StringAssert.Contains(recommendedStatus.Detail, Resources.Error_RecommendationScoreNotConfigured);
            Assert.IsFalse(statuses["id:7921"].HasFailureStatus);
            Assert.AreEqual(2, playlist.BMSTables.Single(table => table.playlist_id == 7921).entries.Count);
            Assert.AreSame(recommended, playlist.BMSTables.Single(table => table.playlist_id == 7922));
            Assert.AreEqual(recommendedHash, recommended.data_sha256);
            Assert.AreEqual(recommendedRows, recommended.entries.Count);
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songPath).OpenSongDbReadOnly())
            {
                Assert.AreEqual(2, db.Table<LR2SongDBExtended.playlist_entry>().Count(entry => entry.playlist_id == 7921));
                Assert.AreEqual(recommendedRows, db.Table<LR2SongDBExtended.playlist_entry>().Count(entry => entry.playlist_id == 7922));
                LR2SongDBExtended.playlist retained = db.Find<LR2SongDBExtended.playlist>(7922);
                Assert.AreEqual(recommendedHash, retained.data_sha256);
                Assert.AreEqual(recommendedUpdate, retained.last_update);
            }
            Assert.IsFalse(playlist.IsPlaylistUpdating);
            bool admissionAccepted = playlist.TryEnterPlaylistMutation(out IDisposable admission);
            admission?.Dispose();
            Assert.IsTrue(admissionAccepted, "見送りを含む同期の受付を解放します。");
        }
        catch (Exception error) { primary = error; throw; }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var failures = new List<Exception>();
            async Task Clean(Func<Task> work) { try { await work().WaitAsync(cleanup.Token); } catch (Exception error) { failures.Add(error); } }
            if (startupTask != null) { await Clean(() => startupTask); }
            if (playlist != null) { await Clean(playlist.WaitForPlaylistMutationIdleAsync); }
            if (workspace != null)
            {
                await Clean(workspace.WaitForDetailBuildIdleAsync); await Clean(workspace.WaitForPlaylistSummaryDataBuildIdleAsync); await Clean(workspace.WaitForPlaylistReloadCleanupIdleAsync);
                await Clean(() => { workspace.RefreshPlaylistTreeTables(null); workspace.Dispose(); return Task.CompletedTask; });
            }
            playlist?.RequestShutdown("startup-without-score-database"); library?.RequestShutdown("startup-without-score-database");
            await Clean(() => { Directory.Delete(directory, recursive: true); return Task.CompletedTask; });
            if (failures.Count > 0) { if (primary == null) { throw new AggregateException(failures); } Console.WriteLine(new AggregateException(failures)); }
        }
    }

    /// <summary>実readerから既存owner診断窓口へsource・文書URI・field・row・原値を渡し、診断故障でも日時省略の表成功を保ちます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ExternalLoad_CompatibleDateWarningsUseExistingPortWithoutFailure(bool failLogging)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(migrationWorkspace.RootDirectory, nameof(PlaylistExternalFailureBoundaryTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string header = Path.Combine(directory, "header.json"), data = Path.Combine(directory, "data.json");
            File.WriteAllText(header, "{\"name\":\"Diagnostic table\",\"last_update\":\" original invalid \",\"data_url\":\"data.json\"}");
            File.WriteAllText(data, "[{\"title\":\"first\",\"adddate\":1700000000000},{\"title\":\"second\",\"adddate\":1700000000000}]");
            var recommended = new PlaylistRecommendedTableOwner(static _ => Task.FromException<WalkureScoreInput>(new InvalidOperationException("対象外")), new PlaylistOperationNotificationOwner(), static () => new CustomFolderOutputSettingsSnapshot());
            var warnings = new List<string>();
            var owner = new PlaylistExternalSyncOwner(AppHttpClient.Shared, recommended, (_, message) =>
            { warnings.Add(message); if (failLogging) { throw new IOException("logger failed"); } }, static () => false, static _ => { },
                customFolderOutputSettingsProvider: static () => new CustomFolderOutputSettingsSnapshot());
            BMSTable loaded = await owner.LoadExternalTableAsync(new Uri(header));
            Assert.AreEqual(2, loaded.entries.Count); Assert.AreEqual(2, warnings.Count);
            Assert.IsTrue(warnings.All(message => message.Contains("source=" + new Uri(header), StringComparison.Ordinal)));
            StringAssert.Contains(warnings[0], "document=header"); StringAssert.Contains(warnings[0], " original invalid ");
            StringAssert.Contains(warnings[1], "document=data"); StringAssert.Contains(warnings[1], "uri=" + new Uri(data));
            StringAssert.Contains(warnings[1], "1700000000000"); StringAssert.Contains(warnings[1], "Integer");
            StringAssert.Contains(warnings[1], "\"count\":2"); StringAssert.Contains(warnings[1], "\"firstIndex\":0");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

}
