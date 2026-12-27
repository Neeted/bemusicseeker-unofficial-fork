using System.Collections.Concurrent;
using System.IO.Compression;
using BeMusicSeeker.Diagnostics;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Components.Lr2SongDbSyncTestSupport;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class StartupRequiredInitializationTests
{
    /// <summary>譜面情報の成功時または所属行の反映直前に終了しても、保存済みMD5の読取り失敗を取消に変えず、表や出力を公開しません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RequiredInitialization_ShutdownPreservesEntryReadFailure(bool stopBeforeAssignment)
    {
        using var fixture = new Fixture();
        using var semaphore = new SemaphoreSlim(1, 1);
        var owner = new StartupLibraryInitializationWorkflowOwner(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), semaphore);
        const string invalid = "invalid-startup-entry";
        using (LR2SongDBExtended db = fixture.DatabaseScope.OpenSongWrite(fixture.SongDbPath))
        {
            Assert.AreEqual(1, db.Execute("UPDATE playlist_entry SET md5 = ? WHERE playlist_id = 9901", invalid));
        }
        var runtime = new GatedRuntime(fixture.Library, fixture.Playlist);
        runtime.Release.TrySetResult();
        bool stopping = false;
        bool chartsCompleted = false;
        fixture.Library.StartupRequestProgressReporter = (request, running) =>
        {
            if (request.Source != "chart_info_hydration" || running) { return; }
            chartsCompleted = true;
            stopping = !stopBeforeAssignment;
        };
        fixture.Library.AttachStartupRequestProgressSources();
        var progress = new List<bool>();
        fixture.Playlist.RequestProgressReporter = (_, running) => progress.Add(running);
        fixture.Playlist.PlaylistEntriesHydrationRequested += (_, _) => stopping = true;
        var outputs = new ConcurrentQueue<PlaylistSyncProgressSnapshot>();
        fixture.Playlist.CustomFolderOutputRepairProgressReporter = outputs.Enqueue;
        fixture.Playlist.BmtOutput.ExportProgressReporter = outputs.Enqueue;
        using (StartupRequiredOperationLease accepted = owner.AcquireRequiredOperation(fixture.Library.OperationAdmission,
            fixture.Library.Lr2Synchronization.PlaylistOperationAdmission))
        {
            FormatException error = await Assert.ThrowsExactlyAsync<FormatException>(() => owner.InitializeRequiredAsync(fixture.Library, fixture.Playlist,
                new Lr2SongDbSyncWorkflowOwner(runtime), PerformanceInteraction.Start("test_entry_failure"), accepted.Capability,
                new StartupCompletionTestFixture.CompletionDialogs(), leapYearRepairApproval: new(fixture.SongDbPath),
                repairNotificationObserver: _ => { }, scoreNotificationObserver: fixture.CaptureScoreNotification, isShutdownRequested: () => stopping));
            StringAssert.Contains(error.Message, invalid);
        }
        Assert.IsTrue(chartsCompleted && stopping);
        Assert.IsTrue(fixture.Library.ChartInfoHydrationCompletedVersion > 0);
        CollectionAssert.AreEqual(stopBeforeAssignment ? new[] { true, false } : Array.Empty<bool>(), progress);
        Assert.IsFalse(fixture.Playlist.PlaylistEntriesHydrationRunning);
        Assert.AreEqual(0, fixture.Playlist.PlaylistEntriesHydrationCompletedVersion);
        Assert.AreEqual(PlaylistEntriesLoadState.NotLoaded, fixture.Playlist.BMSTables.Single().PlaylistEntriesLoadState);
        Assert.IsTrue(outputs.IsEmpty);
        Assert.IsFalse(runtime.Entered.Task.IsCompleted);
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
        Assert.IsFalse(fixture.Library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
        Assert.AreEqual(0, fixture.DatabaseScope.ActiveConnectionCount);
    }

    /// <summary>通常起動で表代入直前にDBを変更しても、先に読んだ二表の所属と削除済みを含む順序を一度の結果から反映します。明示開始はその時点で読みます。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task RequiredInitialization_UsesPreparedRowsOnlyAtNormalStartup(bool normalStartup)
    {
        using var fixture = new Fixture(lr2Enabled: false);
        using var semaphore = new SemaphoreSlim(1, 1);
        var owner = new StartupLibraryInitializationWorkflowOwner(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), semaphore);
        using (LR2SongDBExtended db = fixture.DatabaseScope.OpenSongWrite(fixture.SongDbPath))
        {
            var other = new BMSTable { playlist_id = 9902, name = "Other", symbol = "O", Folder_order = ["Folder"] };
            db.InsertOrReplace(other, typeof(LR2SongDBExtended.playlist));
            foreach ((int id, char key, bool removed) in new[] { (9902, 'a', false), (9901, 'b', true), (9902, 'c', true), (9901, 'd', false) })
            {
                BMSTableEntry entry = PlaylistTestFixture.CreateEntry(new string(key, 32), "Folder");
                entry.playlist_id = id;
                entry.is_removed = removed;
                db.InsertOrReplace(entry, typeof(LR2SongDBExtended.playlist_entry));
            }
        }
        int requests = 0;
        fixture.Playlist.PlaylistEntriesHydrationRequested += (_, _) =>
        {
            requests++;
            Assert.IsTrue(fixture.Library.ChartInfoHydrationCompletedVersion > 0);
            Assert.AreEqual(2, fixture.Playlist.BMSTables.Count);
            Assert.IsTrue(fixture.Playlist.BMSTables.All(table => !table.ArePlaylistEntriesLoaded));
            using LR2SongDBExtended db = fixture.DatabaseScope.OpenSongWrite(fixture.SongDbPath);
            Assert.AreEqual(2, db.Execute("DELETE FROM playlist_entry WHERE is_removed = 1"));
        };
        var runtime = new GatedRuntime(fixture.Library, fixture.Playlist);
        runtime.Release.TrySetResult();
        using (StartupRequiredOperationLease accepted = owner.AcquireRequiredOperation(fixture.Library.OperationAdmission,
            fixture.Library.Lr2Synchronization.PlaylistOperationAdmission))
        {
            await owner.InitializeRequiredAsync(fixture.Library, fixture.Playlist,
                new Lr2SongDbSyncWorkflowOwner(runtime), PerformanceInteraction.Start("test_startup_entries"), accepted.Capability,
                new StartupCompletionTestFixture.CompletionDialogs(), leapYearRepairApproval: new(fixture.SongDbPath),
                repairNotificationObserver: _ => { }, scoreNotificationObserver: fixture.CaptureScoreNotification, isNormalStartup: normalStartup);
        }
        Assert.AreEqual(1, requests);
        string saved = ChartFileContentReader.ReadSnapshot(fixture.ChartPath).Md5;
        BMSTable first = fixture.Playlist.BMSTables.Single(table => table.playlist_id == 9901);
        BMSTable second = fixture.Playlist.BMSTables.Single(table => table.playlist_id == 9902);
        CollectionAssert.AreEqual(normalStartup ? new[] { (saved, false), (new string('b', 32), true), (new string('d', 32), false) }
            : new[] { (saved, false), (new string('d', 32), false) }, first.entries.Select(entry => (entry.md5, entry.is_removed)).ToArray());
        CollectionAssert.AreEqual(normalStartup ? new[] { (new string('a', 32), false), (new string('c', 32), true) }
            : new[] { (new string('a', 32), false) }, second.entries.Select(entry => (entry.md5, entry.is_removed)).ToArray());
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
        Assert.IsFalse(fixture.Library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
        Assert.AreEqual(0, fixture.DatabaseScope.ActiveConnectionCount);
    }

    /// <summary>実score採用・保存済み表・BMTを接続し、必要LR2終端までL/Pを保持して純通知は親解放後に実行します。</summary>
    /// <remarks>実DB・保存playlist・BMT出力とLR2同期を接続し、出力後も同期の終端まで受付が閉じることを確認する。</remarks>
    [TestMethod]
    public async Task RequiredInitialization_HoldsBothAdmissionsUntilLr2TerminalAndWritesSavedOutputs()
    {
        using var fixture = new Fixture(withSavedScore: true);
        using var semaphore = new SemaphoreSlim(1, 1);
        var owner = new StartupLibraryInitializationWorkflowOwner(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), semaphore);
        var runtime = new GatedRuntime(fixture.Library, fixture.Playlist);
        StartupRequiredOperationLease accepted = owner.AcquireRequiredOperation(fixture.Library.OperationAdmission,
            fixture.Library.Lr2Synchronization.PlaylistOperationAdmission);
        int scoreNotifications = 0;
        var lr2Statuses = new ConcurrentQueue<Lr2SongDbSyncStatusSnapshot>();
        // queue登録はcatalog wakeから見えてよい。ここでは親へ渡したscore純通知action自体の実行時点を検証します。
        System.ComponentModel.PropertyChangedEventHandler scoreObserver = (_, args) =>
        {
            if (args.PropertyName == nameof(BMSLibrary.ScoreSnapshotVersion)) { Interlocked.Increment(ref scoreNotifications); }
            if (args.PropertyName == nameof(BMSLibrary.Lr2SongDbSyncStatusVersion))
            {
                lr2Statuses.Enqueue(fixture.Library.GetLr2SongDbSyncStatusSnapshot());
            }
        };
        fixture.Library.PropertyChanged += scoreObserver;
        var outputProgress = new ConcurrentQueue<PlaylistSyncProgressSnapshot>();
        fixture.Playlist.CustomFolderOutputRepairProgressReporter = outputProgress.Enqueue;
        fixture.Playlist.BmtOutput.ExportProgressReporter = outputProgress.Enqueue;
        var scoreProgress = new ConcurrentQueue<(OperationProgressRequest Request, bool Running)>();
        fixture.Library.StartupRequestProgressReporter = (request, running) =>
        {
            if (request.Source == "chart_info_hydration") { Assert.AreEqual(request, fixture.Library.ChartInfoHydrationProgressRequest); }
            scoreProgress.Enqueue((request, running));
        };
        fixture.Library.AttachStartupRequestProgressSources();
        var originatingRequest = new OperationProgressRequest(44, 55, "required_initialization", 1);
        Task<StartupRequiredInitializationResult> operation = owner.InitializeRequiredAsync(fixture.Library, fixture.Playlist,
            new Lr2SongDbSyncWorkflowOwner(runtime), PerformanceInteraction.Start("test_required_startup"), accepted.Capability, new StartupCompletionTestFixture.CompletionDialogs(), originatingRequest, leapYearRepairApproval: new(fixture.SongDbPath), repairNotificationObserver: _ => { }, scoreNotificationObserver: fixture.CaptureScoreNotification);
        try
        {
            await Task.WhenAny(runtime.Entered.Task, operation);
            if (!runtime.Entered.Task.IsCompleted) { await operation; Assert.Fail("必要LR2同期へ到達しませんでした。"); }
            Assert.IsFalse(operation.IsCompleted);
            Assert.IsFalse(fixture.Library.OperationAdmission.TryEnter(out _));
            Assert.IsFalse(fixture.Playlist.TryEnterPlaylistMutation(out _));
            Assert.IsTrue(Directory.EnumerateFiles(fixture.OutputDirectory, "*.lr2folder", SearchOption.AllDirectories).Any());
            string bmtFile = Directory.EnumerateFiles(Path.GetDirectoryName(fixture.BmtPath)!, "*.bmt", SearchOption.AllDirectories)
                .First(path => ReadBmtText(path).Contains(fixture.Sha256, StringComparison.Ordinal));
            Assert.IsTrue(File.Exists(bmtFile));
            Assert.IsNotNull(runtime.Input);
            Assert.IsTrue(runtime.Input.CommittedBmsPaths.Contains(fixture.ChartPath));
            Assert.IsNotNull(runtime.PreparedSurface);
            (OperationProgressRequest Request, bool Running)[] scoreSnapshots = scoreProgress.Where(snapshot => snapshot.Request.Source == "score_hydration_deferred").ToArray();
            Assert.IsTrue(scoreSnapshots.Any(snapshot => snapshot.Running));
            Assert.IsFalse(scoreSnapshots.Last().Running);
            Assert.AreEqual(44L, scoreSnapshots.First().Request.Generation);
            Assert.AreEqual(55L, scoreSnapshots.First().Request.OperationToken);
            Assert.IsTrue(scoreSnapshots.All(snapshot => snapshot.Request == scoreSnapshots.First().Request));
            BMSLibrary.ScoreRuntimeState state = fixture.Library.GetScoreRuntimeStateForDiagnostics();
            Assert.IsTrue(state.SnapshotReady);
            Assert.IsTrue(state.SnapshotVersion > 0);
            Assert.AreEqual(state.SnapshotVersion, fixture.Library.ScoreSnapshotVersion);
            Assert.IsTrue(fixture.Library.ScoreSnapshotReady);
            Assert.AreEqual(246, fixture.Library.ResolveChartScoreSnapshot(ChartFileKind.Bms, fixture.ChartPath,
                ChartFileContentReader.ReadSnapshot(fixture.ChartPath).Md5, fixture.Sha256).Score);
            Assert.AreEqual(0, scoreNotifications, "純通知は親L/Pの実解放後です。");
            Assert.AreEqual(123, fixture.Library.GetBMSScores().Single().perfect);
            Assert.AreEqual("Saved", fixture.Library.GetPlaylistReferenceDisplay(
                ChartFileContentReader.ReadSnapshot(fixture.ChartPath).Md5, fixture.Sha256).Names);
            Assert.AreEqual(0, fixture.OptionalRegistrations, "必須coreから任意producerを登録しません。");
            (OperationProgressRequest Request, bool Running)[] chartInfoSnapshots = scoreProgress.Where(snapshot => snapshot.Request.Source == "chart_info_hydration").ToArray();
            Assert.IsTrue(chartInfoSnapshots.Any(snapshot => snapshot.Running));
            Assert.IsFalse(chartInfoSnapshots.Last().Running);
            Assert.AreEqual(44L, chartInfoSnapshots.First().Request.Generation);
            Assert.AreEqual(55L, chartInfoSnapshots.First().Request.OperationToken);
            Assert.IsTrue(chartInfoSnapshots.All(snapshot => snapshot.Request == chartInfoSnapshots.First().Request));
            foreach (string source in new[] { "custom_folder_repair", "bmt" })
            {
                PlaylistSyncProgressSnapshot[] snapshots = outputProgress.Where(snapshot => snapshot.Source == source).ToArray();
                Assert.IsTrue(snapshots.Any(snapshot => snapshot.IsActive), source);
                Assert.IsFalse(snapshots.Last().IsActive, source);
                OperationProgressRequest request = snapshots.First().Request;
                Assert.IsNotNull(request);
                Assert.IsFalse(string.IsNullOrWhiteSpace(request.Source));
                Assert.AreEqual(44L, request.Generation);
                Assert.AreEqual(55L, request.OperationToken);
                Assert.IsTrue(snapshots.All(snapshot => snapshot.Request == request));
            }
            runtime.Release.TrySetResult();
            StartupRequiredInitializationResult result = await operation;
            Assert.IsNull(result.Lr2Failure);
            Assert.IsTrue(result.CatalogConvergenceReady);
            Assert.AreSame(runtime.Input, result.FileResult);
            Assert.IsFalse(lr2Statuses.Any(status => status.Stage?.StartsWith("song_rows", StringComparison.Ordinal) == true));
            Assert.IsTrue(lr2Statuses.Any(status => status.Stage == "final_validation"));
            Assert.IsTrue(lr2Statuses.Any(status => status.Stage == "sync_state_saving"));
            // 実生産した0件同期の状態だけを表示へ渡し、架空の譜面工程と最終検証・保存工程を区別します。
            using var hub = new OperationProgressHubViewModel(TestStartupProgressOwnerFactory.Create());
            foreach (Lr2SongDbSyncStatusSnapshot snapshot in lr2Statuses)
            {
                Lr2SongDbSyncRuntimeStatus presentation = Lr2SongDbSyncStatusMapper.Create(snapshot, DateTime.UtcNow);
                Assert.IsFalse(presentation.ProgressText.Contains(Resources.Lr2_song_db_sync_stage_song_rows));
                hub.UpdateLr2SongDbSyncStatus(presentation);
                if (snapshot.Stage is "final_validation" or "sync_state_saving")
                {
                    Assert.IsFalse(presentation.HasProgress);
                    OperationProgressRow row = hub.Rows.Single(item => item.Key == "lr2");
                    Assert.IsTrue(row.HasGauge);
                    Assert.IsTrue(row.IsIndeterminate);
                    StringAssert.Contains(row.Detail, snapshot.Stage == "final_validation"
                        ? Resources.Lr2_song_db_sync_stage_final_validation : Resources.Lr2_song_db_sync_stage_sync_state_saving);
                }
            }
            Assert.IsTrue(fixture.Library.OperationAdmission.IsActive);
            Assert.IsTrue(fixture.Library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
            using LR2SongDBExtended readback = new BmsLibraryDbGateway(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.SongDbPath).OpenSongDbReadOnly();
            LR2SongDBExtended.lr2_song_db_sync_status durable = readback.Find<LR2SongDBExtended.lr2_song_db_sync_status>(Lr2SongDbSyncStatusService.DefaultStatusName);
            Assert.AreEqual("Completed", durable.status);
            Assert.IsNotNull(durable.completed_at);
            Assert.AreEqual(durable.total_count, durable.processed_cursor);
            Assert.IsTrue(readback.Table<LR2SongDB.folder>().Any());
            Assert.AreEqual("saved chart", readback.Find<LR2SongDB.song>(fixture.ChartPath).title);
        }
        finally
        {
            runtime.Release.TrySetResult();
            try { await operation; }
            finally
            {
                accepted.Dispose();
                try { fixture.PublishScoreNotificationsAfterAdmission(); }
                finally { fixture.Library.PropertyChanged -= scoreObserver; }
            }
        }
        Assert.AreEqual(1, scoreNotifications, "親解放後に保留したscore純通知を一回だけ公開します。");
        Assert.IsTrue(fixture.Library.OperationAdmission.TryEnter(out IDisposable nextLibrary));
        nextLibrary.Dispose();
        Assert.IsTrue(fixture.Playlist.TryEnterPlaylistMutation(out IDisposable nextPlaylist));
        nextPlaylist.Dispose();
    }

    /// <summary>
    /// 条件：旧版が保存した出力名が単一名化で衝突する二表（<c>AB</c> と <c>A\B</c>）、無関係な表、衝突しない旧階層 <c>Parent\Child</c> の表と旧階層の <c>.lr2folder</c>、未登録の追加基点を使う表を持つ保存済みデータで、必須初期化を通す。
    /// 期待結果：例外にならず、衝突した二表と未登録の表だけが出力を止まり、無関係な表と衝突しない旧階層の表は生成する。衝突した共有先と旧階層のファイル・DB行・更新時刻は変わらない。必須のLR2同期は不完全にならずCompletedで終わる。
    /// 止めた表の名前と出力先（衝突）・基点名（未登録）は不変の結果として返し、受付を保持している間は警告を表示しない（受付の解放後に通知する）。
    /// 検出する誤り：保存済みの衝突で毎回の起動が失敗する誤り、衝突した表の共有先への書込み・整理、衝突の除外を投影失敗として数えてLR2同期を不完全にする誤り、旧階層の自動の移動・削除、
    /// 未登録の追加基点が起動時に通知の収集先なしで例外になる誤り、受付の保持中の表示。
    /// </summary>
    [TestMethod]
    public async Task RequiredInitialization_LegacyCollidingOutputsStopOnlyCollidingTablesAndReportThem()
    {
        using var fixture = new Fixture(collidingLayout: true);
        using var semaphore = new SemaphoreSlim(1, 1);
        var owner = new StartupLibraryInitializationWorkflowOwner(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), semaphore);
        var runtime = new GatedRuntime(fixture.Library, fixture.Playlist);
        runtime.Release.TrySetResult();
        var dialogs = new StartupCompletionTestFixture.CompletionDialogs();
        int shownWhileHolding = 0;
        dialogs.MessageObservedAsync = _ => { Interlocked.Increment(ref shownWhileHolding); return Task.CompletedTask; };
        StartupRequiredInitializationResult result;
        using (StartupRequiredOperationLease accepted = owner.AcquireRequiredOperation(fixture.Library.OperationAdmission,
            fixture.Library.Lr2Synchronization.PlaylistOperationAdmission))
        {
            result = await owner.InitializeRequiredAsync(fixture.Library, fixture.Playlist,
                new Lr2SongDbSyncWorkflowOwner(runtime), PerformanceInteraction.Start("test_required_colliding"), accepted.Capability, dialogs, leapYearRepairApproval: new(fixture.SongDbPath), repairNotificationObserver: _ => { }, scoreNotificationObserver: fixture.CaptureScoreNotification);
        }

        Assert.IsNull(result.Lr2Failure, "衝突による除外でLR2同期を失敗させません。");
        Assert.AreEqual(0, shownWhileHolding, "受付の保持中に警告を表示しません。");
        string shared = Path.Combine(fixture.NormalOutputBase, "AB");
        PlaylistStoppedOutput[] collisions = [.. result.StoppedOutputs!.Where(stopped => stopped.Reason == PlaylistOutputStopReason.Collision)];
        CollectionAssert.AreEquivalent(new[] { "CollideA", "CollideB" }, collisions.Select(stopped => stopped.TableName).ToArray());
        Assert.IsTrue(collisions.All(stopped => string.Equals(stopped.OutputDirectory, shared, StringComparison.OrdinalIgnoreCase)));
        PlaylistStoppedOutput unregistered = result.StoppedOutputs!.Single(stopped => stopped.Reason == PlaylistOutputStopReason.UnregisteredBase);
        Assert.AreEqual("Orphan", unregistered.TableName);
        Assert.AreEqual("Missing", unregistered.BaseName);
        Assert.AreEqual(3, result.StoppedOutputs!.Count, "止めた表だけを返します。");
        Assert.AreEqual(2, StartupLibraryInitializationWorkflowOwner.CreateStoppedOutputNotifications(result.StoppedOutputs).Count, "理由ごとに一件です。");
        foreach (string generated in new[] { "Unrelated", "ParentChild" })
        {
            Assert.IsTrue(Directory.EnumerateFiles(Path.Combine(fixture.NormalOutputBase, generated), "*.lr2folder", SearchOption.AllDirectories).Any(), generated + "は生成します。");
        }
        Assert.IsFalse(Directory.Exists(Path.Combine(fixture.NormalOutputBase, "Orphan")));
        foreach ((string path, string text) in new[] { (fixture.LegacyHierarchyFile!, "legacy hierarchy"), (fixture.SharedFile!, "shared preserved") })
        {
            Assert.AreEqual(text, File.ReadAllText(path), "旧階層・衝突先は自動で移動・削除・書換えをしません。");
            Assert.AreEqual(new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc), File.GetLastWriteTimeUtc(path));
        }
        using LR2SongDBExtended readback = new BmsLibraryDbGateway(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.SongDbPath).OpenSongDbReadOnly();
        Assert.IsNull(readback.Find<LR2SongDB.folder>(fixture.SharedFile!), "衝突した表の共有先の行を作りません。");
        Assert.AreEqual("Completed", readback.Find<LR2SongDBExtended.lr2_song_db_sync_status>(Lr2SongDbSyncStatusService.DefaultStatusName).status);
    }

    /// <summary>必須スコアの実行開始で終了要求を起こし、元の取消・同一要求の終端と両受付解放を確認します。</summary>
    /// <remarks>実score読込みから終了要求を発生させ、後続出力とLR2を開始しない取消境界を確認する。</remarks>
    [TestMethod]
    public async Task RequiredInitialization_ScoreCancellationStopsOutputsAndLr2AndPreservesTerminalIdentity()
    {
        using var fixture = new Fixture(withSavedScore: true);
        using var semaphore = new SemaphoreSlim(1, 1);
        var owner = new StartupLibraryInitializationWorkflowOwner(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), semaphore);
        var runtime = new GatedRuntime(fixture.Library, fixture.Playlist);
        var progress = new ConcurrentQueue<(OperationProgressRequest Request, bool Running)>();
        fixture.Library.StartupRequestProgressReporter = (request, running) =>
        {
            progress.Enqueue((request, running));
            if (request.Source == "score_hydration_deferred" && running) { fixture.Library.RequestShutdown("controlled_required_score_cancellation"); }
        };
        var origin = new OperationProgressRequest(14, 38, "required_initialization", 1);
        using (StartupRequiredOperationLease accepted = owner.AcquireRequiredOperation(fixture.Library.OperationAdmission,
            fixture.Library.Lr2Synchronization.PlaylistOperationAdmission))
        {
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => owner.InitializeRequiredAsync(fixture.Library, fixture.Playlist,
                new Lr2SongDbSyncWorkflowOwner(runtime), PerformanceInteraction.Start("test_required_score_cancellation"), accepted.Capability, new StartupCompletionTestFixture.CompletionDialogs(), origin, leapYearRepairApproval: new(fixture.SongDbPath), repairNotificationObserver: _ => { }, scoreNotificationObserver: fixture.CaptureScoreNotification));
            Assert.IsFalse(runtime.Entered.Task.IsCompleted);
            Assert.AreEqual(0, fixture.Playlist.PlaylistEntriesHydrationRequestedVersion);
        }
        (OperationProgressRequest Request, bool Running)[] snapshots = progress.Where(snapshot => snapshot.Request.Source == "score_hydration_deferred").ToArray();
        Assert.IsTrue(snapshots.Any(snapshot => snapshot.Running));
        Assert.IsFalse(snapshots.Last().Running);
        Assert.AreEqual(origin.Generation, snapshots.First().Request.Generation);
        Assert.AreEqual(origin.OperationToken, snapshots.First().Request.OperationToken);
        Assert.IsTrue(snapshots.All(snapshot => snapshot.Request == snapshots.First().Request));
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
        Assert.IsFalse(fixture.Library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
    }

    /// <summary>ローカル出力失敗をLR2単独失敗へ読み替えず、確定したローカルDBを保持します。</summary>
    /// <remarks>実BMT出力の置換を失敗させ、確定済みDBと進捗終端を接続して失敗範囲を確認する。</remarks>
    [TestMethod]
    public async Task RequiredInitialization_LocalOutputFailureDoesNotStartLr2()
    {
        using var fixture = new Fixture(blockBmtOutput: true);
        using var semaphore = new SemaphoreSlim(1, 1);
        var owner = new StartupLibraryInitializationWorkflowOwner(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), semaphore);
        var runtime = new GatedRuntime(fixture.Library, fixture.Playlist);
        var outputProgress = new ConcurrentQueue<PlaylistSyncProgressSnapshot>();
        fixture.Playlist.CustomFolderOutputRepairProgressReporter = outputProgress.Enqueue;
        fixture.Playlist.BmtOutput.ExportProgressReporter = outputProgress.Enqueue;
        var origin = new OperationProgressRequest(12, 34, "required_initialization", 1);
        using (StartupRequiredOperationLease accepted = owner.AcquireRequiredOperation(fixture.Library.OperationAdmission,
            fixture.Library.Lr2Synchronization.PlaylistOperationAdmission))
        {
            PlaylistMutationPostCommitException failure = await Assert.ThrowsExactlyAsync<PlaylistMutationPostCommitException>(() => owner.InitializeRequiredAsync(fixture.Library, fixture.Playlist,
                new Lr2SongDbSyncWorkflowOwner(runtime), PerformanceInteraction.Start("test_required_startup"), accepted.Capability, new StartupCompletionTestFixture.CompletionDialogs(), origin, leapYearRepairApproval: new(fixture.SongDbPath), repairNotificationObserver: _ => { }, scoreNotificationObserver: fixture.CaptureScoreNotification));
            Assert.IsInstanceOfType<IOException>(failure.InnerException);
            Assert.IsFalse(runtime.Entered.Task.IsCompleted);
        }
        foreach (string source in new[] { "custom_folder_repair", "bmt" })
        {
            PlaylistSyncProgressSnapshot[] snapshots = outputProgress.Where(snapshot => snapshot.Source == source).ToArray();
            Assert.IsTrue(snapshots.Length > 0, source);
            Assert.IsFalse(snapshots.Last().IsActive, source);
            OperationProgressRequest request = snapshots.First().Request;
            Assert.IsNotNull(request);
            Assert.IsFalse(string.IsNullOrWhiteSpace(request.Source));
            Assert.AreEqual(origin.Generation, request.Generation);
            Assert.AreEqual(origin.OperationToken, request.OperationToken);
            Assert.IsTrue(snapshots.All(snapshot => snapshot.Request == request));
        }
        using LR2SongDBExtended verify = new BmsLibraryDbGateway(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.SongDbPath).OpenSongDbReadOnly();
        Assert.IsNotNull(verify.Find<LR2SongDB.song>(fixture.ChartPath));
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
    }

    /// <summary>実LR2書込みだけを失敗させ、失敗結果・永続記録とローカル確定の保持を確認します。</summary>
    /// <remarks>実LR2の保存失敗を起こし、ローカル確定とFailedの保存・公開を同時に確認する。</remarks>
    [TestMethod]
    public async Task RequiredInitialization_Lr2FailureReturnsIndependentFailureAndKeepsLocalData()
    {
        using var fixture = new Fixture(failLr2: true);
        using var semaphore = new SemaphoreSlim(1, 1);
        var owner = new StartupLibraryInitializationWorkflowOwner(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), semaphore);
        var runtime = new GatedRuntime(fixture.Library, fixture.Playlist);
        runtime.Release.TrySetResult();
        int failurePublications = 0;
        fixture.Library.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(BMSLibrary.Lr2SongDbSyncStatusVersion)
                && fixture.Library.GetLr2SongDbSyncStatusSnapshot().Status == Lr2SongDbSyncStatusKind.Failed) { failurePublications++; }
        };
        StartupRequiredInitializationResult result;
        using (StartupRequiredOperationLease accepted = owner.AcquireRequiredOperation(fixture.Library.OperationAdmission,
            fixture.Library.Lr2Synchronization.PlaylistOperationAdmission))
        {
            result = await owner.InitializeRequiredAsync(fixture.Library, fixture.Playlist,
                new Lr2SongDbSyncWorkflowOwner(runtime), PerformanceInteraction.Start("test_required_startup"), accepted.Capability, new StartupCompletionTestFixture.CompletionDialogs(), leapYearRepairApproval: new(fixture.SongDbPath), repairNotificationObserver: _ => { }, scoreNotificationObserver: fixture.CaptureScoreNotification);
        }
        Assert.IsNotNull(result.Lr2Failure);
        Assert.IsFalse(result.CatalogConvergenceReady, "必須LR2の失敗後はローカル成功から収束を公開しません。");
        Assert.AreEqual(1, failurePublications, "下位で確定したFailedを必須ownerが再公開しない。");
        StringAssert.Contains(result.Lr2Failure.Message, "lr2-only-failure");
        Assert.AreEqual(Lr2SongDbSyncStatusKind.Failed, fixture.Library.GetLr2SongDbSyncStatusSnapshot().Status);
        using LR2SongDBExtended verify = new BmsLibraryDbGateway(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.SongDbPath).OpenSongDbReadOnly();
        Assert.IsNotNull(verify.Find<LR2SongDB.song>(fixture.ChartPath));
        Assert.AreEqual("Failed", verify.Find<LR2SongDBExtended.lr2_song_db_sync_status>(Lr2SongDbSyncStatusService.DefaultStatusName).status);
        Assert.AreEqual(1, verify.Table<LR2SongDBExtended.playlist>().Count());
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
    }

    /// <summary>LR2受付境界の元の失敗も既存の保存・公開窓口で一度だけFailedにし、ローカル確定と両受付解放を維持します。</summary>
    /// <remarks>LR2受付への接続失敗を起こし、保存・公開窓口とローカル出力の保持を確認する。</remarks>
    [TestMethod]
    public async Task RequiredInitialization_Lr2BoundaryFailureIsSavedAndPublishedOnce()
    {
        using var fixture = new Fixture();
        using var semaphore = new SemaphoreSlim(1, 1);
        var owner = new StartupLibraryInitializationWorkflowOwner(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), semaphore);
        var failure = new IOException("controlled LR2 acceptance failure");
        var runtime = new GatedRuntime(fixture.Library, fixture.Playlist) { BeforeQueueFailure = failure };
        runtime.Release.TrySetResult();
        int failurePublications = 0;
        fixture.Library.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(BMSLibrary.Lr2SongDbSyncStatusVersion)
                && fixture.Library.GetLr2SongDbSyncStatusSnapshot().Status == Lr2SongDbSyncStatusKind.Failed) { failurePublications++; }
        };
        StartupRequiredInitializationResult result;
        using (StartupRequiredOperationLease accepted = owner.AcquireRequiredOperation(fixture.Library.OperationAdmission,
            fixture.Library.Lr2Synchronization.PlaylistOperationAdmission))
        {
            result = await owner.InitializeRequiredAsync(fixture.Library, fixture.Playlist,
                new Lr2SongDbSyncWorkflowOwner(runtime), PerformanceInteraction.Start("test_required_lr2_acceptance_failure"), accepted.Capability, new StartupCompletionTestFixture.CompletionDialogs(), leapYearRepairApproval: new(fixture.SongDbPath), repairNotificationObserver: _ => { }, scoreNotificationObserver: fixture.CaptureScoreNotification);
        }
        Assert.AreSame(failure, result.Lr2Failure);
        Assert.IsFalse(result.CatalogConvergenceReady);
        Assert.AreEqual(1, failurePublications);
        Assert.AreEqual(Lr2SongDbSyncStatusKind.Failed, fixture.Library.GetLr2SongDbSyncStatusSnapshot().Status);
        using LR2SongDBExtended verify = new BmsLibraryDbGateway(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.SongDbPath).OpenSongDbReadOnly();
        LR2SongDBExtended.lr2_song_db_sync_status row = verify.Find<LR2SongDBExtended.lr2_song_db_sync_status>(Lr2SongDbSyncStatusService.DefaultStatusName);
        Assert.AreEqual("Failed", row.status);
        Assert.AreEqual(failure.Message, row.last_error);
        Assert.IsNotNull(verify.Find<LR2SongDB.song>(fixture.ChartPath));
        Assert.IsTrue(Directory.EnumerateFiles(fixture.BmtPath, "*.bmt").Any());
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
        Assert.IsTrue(fixture.Playlist.TryEnterPlaylistMutation(out IDisposable next));
        next.Dispose();
    }

    /// <summary>実LR2の入力取得を保持して終了し、Incompleteの一回保存・公開、取消伝播と両受付のcleanupを確認します。</summary>
    /// <remarks>実LR2の入力取得中に終了要求を発生させ、Incompleteの保存・公開と受付解放を確認する。</remarks>
    [TestMethod]
    public async Task RequiredInitialization_Lr2ShutdownCancellationPropagatesAndRetainsIncomplete()
    {
        using var fixture = new Fixture();
        using var semaphore = new SemaphoreSlim(1, 1);
        using var releaseInput = new ManualResetEventSlim();
        var inputEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var owner = new StartupLibraryInitializationWorkflowOwner(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), semaphore);
        var runtime = new GatedRuntime(fixture.Library, fixture.Playlist);
        runtime.Release.TrySetResult();
        int incompletePublications = 0;
        fixture.Library.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(BMSLibrary.Lr2SongDbSyncStatusVersion)) { return; }
            Lr2SongDbSyncStatusSnapshot status = fixture.Library.GetLr2SongDbSyncStatusSnapshot();
            if (status.Status == Lr2SongDbSyncStatusKind.Incomplete) { incompletePublications++; }
            if (status.Status == Lr2SongDbSyncStatusKind.Running && status.Stage == "input_surface")
            {
                inputEntered.TrySetResult();
                releaseInput.Wait();
            }
        };
        StartupRequiredOperationLease accepted = owner.AcquireRequiredOperation(fixture.Library.OperationAdmission,
            fixture.Library.Lr2Synchronization.PlaylistOperationAdmission);
        Task<StartupRequiredInitializationResult> operation = owner.InitializeRequiredAsync(fixture.Library, fixture.Playlist,
            new Lr2SongDbSyncWorkflowOwner(runtime), PerformanceInteraction.Start("test_required_lr2_shutdown"), accepted.Capability, new StartupCompletionTestFixture.CompletionDialogs(), leapYearRepairApproval: new(fixture.SongDbPath), repairNotificationObserver: _ => { }, scoreNotificationObserver: fixture.CaptureScoreNotification);
        try
        {
            await Task.WhenAny(inputEntered.Task, operation);
            if (!inputEntered.Task.IsCompleted) { await operation; Assert.Fail("実LR2の入力取得へ到達しなかった。"); }
            Assert.IsFalse(fixture.Library.OperationAdmission.TryEnter(out _));
            Assert.IsFalse(fixture.Playlist.TryEnterPlaylistMutation(out _));
            fixture.Library.RequestShutdown("controlled_required_lr2_shutdown");
            releaseInput.Set();
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => operation);
        }
        finally
        {
            releaseInput.Set();
            try { await operation; }
            catch (OperationCanceledException) { }
            finally { accepted.Dispose(); }
        }
        Assert.AreEqual(1, incompletePublications);
        Assert.AreEqual(Lr2SongDbSyncStatusKind.Incomplete, fixture.Library.GetLr2SongDbSyncStatusSnapshot().Status);
        using LR2SongDBExtended verify = new BmsLibraryDbGateway(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.SongDbPath).OpenSongDbReadOnly();
        LR2SongDBExtended.lr2_song_db_sync_status row = verify.Find<LR2SongDBExtended.lr2_song_db_sync_status>(Lr2SongDbSyncStatusService.DefaultStatusName);
        Assert.AreEqual("Incomplete", row.status);
        Assert.AreEqual("shutdown_interrupted", row.last_error);
        Assert.IsNotNull(verify.Find<LR2SongDB.song>(fixture.ChartPath));
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
        Assert.IsFalse(fixture.Library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
    }

    /// <summary>設定親のL/Pを借りた起動後、稼働中の再初期化が完了済みDBの変更譜面と未完了DBの追加譜面を局所反映します。未完了DBの既存行を保護し、全体同期の入力・実行記録は更新しません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Reinitialize_AfterBorrowedStartupAppliesLocalChangesWithoutRestartingLr2(bool seedIncomplete)
    {
        using var fixture = new Fixture(outputOutsideScanRoot: true);
        using var semaphore = new SemaphoreSlim(1, 1);
        var owner = new StartupLibraryInitializationWorkflowOwner(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), semaphore);
        var runtime = new GatedRuntime(fixture.Library, fixture.Playlist);
        runtime.Release.TrySetResult();
        LibraryFileInitializationResult first;
        using (StartupRequiredOperationLease settings = owner.AcquireRequiredOperation(fixture.Library.OperationAdmission,
            fixture.Library.Lr2Synchronization.PlaylistOperationAdmission))
        {
            using (StartupRequiredOperationLease borrowed = owner.AcquireRequiredOperation(fixture.Library.OperationAdmission,
                fixture.Library.Lr2Synchronization.PlaylistOperationAdmission, settings.Capability))
            {
                first = (await owner.InitializeRequiredAsync(fixture.Library, fixture.Playlist,
                    new Lr2SongDbSyncWorkflowOwner(runtime), PerformanceInteraction.Start("test_required_startup"), borrowed.Capability, new StartupCompletionTestFixture.CompletionDialogs(), leapYearRepairApproval: new(fixture.SongDbPath), repairNotificationObserver: _ => { }, scoreNotificationObserver: fixture.CaptureScoreNotification)).FileResult;
            }
            Assert.IsFalse(fixture.Library.OperationAdmission.TryEnter(out _));
            Assert.IsFalse(fixture.Playlist.TryEnterPlaylistMutation(out _));
            settings.Capability.Validate(fixture.Library.OperationAdmission);
        }
        DateTime previousFileTime = File.GetLastWriteTimeUtc(fixture.ChartPath);
        File.WriteAllText(fixture.ChartPath, "#TITLE changed\n#BPM 120\n#00111:01\n");
        File.SetLastWriteTimeUtc(fixture.ChartPath, previousFileTime.AddSeconds(2));
        string appliedPath = fixture.ChartPath;
        string appliedTitle = "changed";
        if (seedIncomplete)
        {
            string chartDirectory = Path.GetDirectoryName(fixture.ChartPath) ?? throw new AssertFailedException();
            string addedFolder = Directory.CreateDirectory(Path.Combine(chartDirectory, "Added")).FullName;
            appliedPath = Path.Combine(addedFolder, "chart.bms");
            appliedTitle = "new chart";
            File.WriteAllText(appliedPath, "#TITLE new chart\n#BPM 120\n#00111:01\n");
            fixture.Scanner.ChartPaths = [fixture.ChartPath, appliedPath];
        }
        ChartFileSnapshot chart = ChartFileContentReader.ReadSnapshot(appliedPath);
        BMSTable table = fixture.Playlist.BMSTables.Single();
        BMSTableEntry entry = PlaylistTestFixture.CreateEntry(chart.Md5, "Folder");
        entry.playlist_id = table.playlist_id;
        table.entries = [entry];
        fixture.Playlist.CommitBMSTableWithEntriesToDB(table);
        string generated = Directory.EnumerateFiles(fixture.OutputDirectory, "*.lr2folder", SearchOption.AllDirectories).First();
        File.Delete(generated);
        var gateway = new BmsLibraryDbGateway(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.SongDbPath);
        if (seedIncomplete)
        {
            using LR2SongDBExtended db = gateway.OpenSongDb();
            Lr2SongDbSyncStatusService.MarkIncomplete(db, "previous-reinitialize-run", 1, 2, "input_surface", "previous shutdown", DateTime.UtcNow);
        }
        string? previousRun = ReadRunRecord(fixture);
        int requestedVersion = fixture.Library.Lr2SongDbSyncRequestedVersion;
        int completedVersion = fixture.Library.Lr2SongDbSyncCompletedVersion;
        Assert.AreEqual(seedIncomplete, fixture.Library.Lr2Synchronization.EvaluateLr2SongDbSyncStatus(true, DateTime.UtcNow).IsNeeded);

        using (StartupRequiredOperationLease next = owner.AcquireRequiredOperation(fixture.Library.OperationAdmission,
            fixture.Library.Lr2Synchronization.PlaylistOperationAdmission))
        {
            StartupRequiredInitializationResult second = await owner.ReinitializeAsync(fixture.Library, fixture.Playlist,
                next.Capability, new StartupCompletionTestFixture.CompletionDialogs(), leapYearRepairApproval: new(fixture.SongDbPath),
                repairNotificationObserver: _ => { }, scoreNotificationObserver: fixture.CaptureScoreNotification);
            Assert.AreNotSame(first, second.FileResult);
            Assert.IsNull(second.FileResult.ScanSurface);
            Assert.IsEmpty(second.FileResult.CommittedBmsPaths);
            Assert.IsNull(second.Lr2Failure);
            Assert.IsTrue(second.CatalogConvergenceReady);
            Assert.IsTrue(fixture.Library.OperationAdmission.IsActive);
            Assert.IsTrue(fixture.Library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
            Assert.AreEqual(appliedTitle, fixture.Library.BmsCharts.Single(value => value.Path == appliedPath).Title);
            Assert.AreEqual("Saved", fixture.Library.GetPlaylistReferenceDisplay(chart.Md5, chart.Sha256).Names);
            Assert.IsTrue(File.Exists(generated));
            Assert.IsTrue(Directory.EnumerateFiles(Path.GetDirectoryName(fixture.BmtPath)!, "*.bmt", SearchOption.AllDirectories)
                .Any(path => ReadBmtText(path).Contains(chart.Sha256, StringComparison.Ordinal)));
            using LR2SongDBExtended readback = gateway.OpenSongDbReadOnly();
            Assert.AreEqual(appliedTitle, readback.Find<LR2SongDB.song>(appliedPath).title);
            Assert.AreEqual(seedIncomplete ? "saved chart" : appliedTitle, readback.Find<LR2SongDB.song>(fixture.ChartPath).title);
            if (seedIncomplete)
            {
                string chartDirectory = Path.GetDirectoryName(appliedPath) ?? throw new AssertFailedException();
                Assert.IsNotNull(readback.Find<LR2SongDB.folder>(Lr2FolderPath.ToFolderPath(chartDirectory)));
            }
            Assert.IsNotNull(readback.Find<LR2SongDB.folder>(generated));
            Assert.AreEqual(requestedVersion, fixture.Library.Lr2SongDbSyncRequestedVersion);
            Assert.AreEqual(completedVersion, fixture.Library.Lr2SongDbSyncCompletedVersion);
            Assert.AreEqual(previousRun, ReadRunRecord(fixture));
        }
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
        Assert.IsFalse(fixture.Library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
    }

    /// <summary>並列に開始した実見出し読込みが失敗しても、保持中の実走査とcleanupの終端までは両受付を解放しません。</summary>
    /// <remarks>実header読込みとscanを別々に保持・失敗させ、開始済み処理の終端と両受付の寿命を確認する。</remarks>
    [TestMethod]
    public async Task RequiredInitialization_HeaderFailureJoinsStartedFileTaskBeforeReleasingAdmissions()
    {
        using var fixture = new Fixture();
        using var semaphore = new SemaphoreSlim(1, 1);
        using var releaseFiles = new ManualResetEventSlim();
        var filesEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var headersEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var headerFailure = new IOException("header read failed");
        fixture.Scanner.ScanObserved = () => { filesEntered.TrySetResult(); releaseFiles.Wait(); };
        fixture.PlaylistScheduler.BeforeInvoke = () => { headersEntered.TrySetResult(); throw headerFailure; };
        var owner = new StartupLibraryInitializationWorkflowOwner(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), semaphore);
        var runtime = new GatedRuntime(fixture.Library, fixture.Playlist);
        StartupRequiredOperationLease accepted = owner.AcquireRequiredOperation(fixture.Library.OperationAdmission,
            fixture.Library.Lr2Synchronization.PlaylistOperationAdmission);
        Task<StartupRequiredInitializationResult> operation = owner.InitializeRequiredAsync(fixture.Library, fixture.Playlist,
            new Lr2SongDbSyncWorkflowOwner(runtime), PerformanceInteraction.Start("test_required_startup"), accepted.Capability, new StartupCompletionTestFixture.CompletionDialogs(), leapYearRepairApproval: new(fixture.SongDbPath), repairNotificationObserver: _ => { }, scoreNotificationObserver: fixture.CaptureScoreNotification);
        try
        {
            await Task.WhenAny(Task.WhenAll(filesEntered.Task, headersEntered.Task), operation);
            if (!filesEntered.Task.IsCompleted || !headersEntered.Task.IsCompleted) { await operation; Assert.Fail("両独立読取りへ到達しませんでした。"); }
            Assert.IsFalse(operation.IsCompleted);
            Assert.IsFalse(fixture.Library.OperationAdmission.TryEnter(out _));
            Assert.IsFalse(fixture.Playlist.TryEnterPlaylistMutation(out _));
            releaseFiles.Set();
            IOException thrown = await Assert.ThrowsExactlyAsync<IOException>(() => operation);
            Assert.AreSame(headerFailure, thrown);
            Assert.IsFalse(runtime.Entered.Task.IsCompleted);
        }
        finally
        {
            releaseFiles.Set();
            try { await operation; }
            catch (IOException exception) when (ReferenceEquals(exception, headerFailure)) { }
            finally { accepted.Dispose(); }
        }
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
        Assert.IsTrue(fixture.Playlist.TryEnterPlaylistMutation(out IDisposable next));
        next.Dispose();
    }

    /// <summary>単独動作でも保存済みBMTを完了し、LR2の不要段階とネットワーク待機を起動条件にしません。</summary>
    /// <remarks>独立modeで実保存playlistからBMTを書き出し、LR2を起動条件にしない接続を確認する。</remarks>
    [TestMethod]
    public async Task RequiredInitialization_StandaloneWritesSavedBmtWithoutLr2Request()
    {
        using var fixture = new Fixture(lr2Enabled: false);
        using var semaphore = new SemaphoreSlim(1, 1);
        var owner = new StartupLibraryInitializationWorkflowOwner(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), semaphore);
        var runtime = new GatedRuntime(fixture.Library, fixture.Playlist);
        runtime.Release.TrySetResult();
        using StartupRequiredOperationLease accepted = owner.AcquireRequiredOperation(fixture.Library.OperationAdmission,
            fixture.Library.Lr2Synchronization.PlaylistOperationAdmission);
        StartupRequiredInitializationResult result = await owner.InitializeRequiredAsync(fixture.Library, fixture.Playlist,
            new Lr2SongDbSyncWorkflowOwner(runtime), PerformanceInteraction.Start("test_required_startup"), accepted.Capability, new StartupCompletionTestFixture.CompletionDialogs(), leapYearRepairApproval: new(fixture.SongDbPath), repairNotificationObserver: _ => { }, scoreNotificationObserver: fixture.CaptureScoreNotification);
        Assert.IsNull(result.Lr2Failure);
        Assert.AreEqual(0, fixture.Library.Lr2SongDbSyncRequestedVersion);
        Assert.IsTrue(Directory.EnumerateFiles(fixture.BmtPath, "*.bmt", SearchOption.AllDirectories)
            .Any(path => ReadBmtText(path).Contains(fixture.Sha256, StringComparison.Ordinal)));
    }

    /// <summary>保存済みCompletedでの起動は全体同期の準備と実行を省略し、欠けた保存済み表出力とBMTを修復します。</summary>
    [TestMethod]
    public async Task RequiredInitialization_SavedCompletedSkipsWholeLr2AndStillRepairsLocalOutputs()
    {
        using var fixture = new Fixture(outputOutsideScanRoot: true);
        using var semaphore = new SemaphoreSlim(1, 1);
        var owner = new StartupLibraryInitializationWorkflowOwner(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), semaphore);
        var runtime = new GatedRuntime(fixture.Library, fixture.Playlist);
        runtime.Release.TrySetResult();
        var lr2 = new Lr2SongDbSyncWorkflowOwner(runtime);
        using (StartupRequiredOperationLease accepted = owner.AcquireRequiredOperation(fixture.Library.OperationAdmission,
            fixture.Library.Lr2Synchronization.PlaylistOperationAdmission))
        {
            StartupRequiredInitializationResult first = await owner.InitializeRequiredAsync(fixture.Library, fixture.Playlist,
                lr2, PerformanceInteraction.Start("test_required_startup"), accepted.Capability, new StartupCompletionTestFixture.CompletionDialogs(), leapYearRepairApproval: new(fixture.SongDbPath), repairNotificationObserver: _ => { }, scoreNotificationObserver: fixture.CaptureScoreNotification);
            Assert.IsNull(first.Lr2Failure);
        }
        int requestedVersion = fixture.Library.Lr2SongDbSyncRequestedVersion;
        int completedVersion = fixture.Library.Lr2SongDbSyncCompletedVersion;
        string? previousRun = ReadRunRecord(fixture);
        Assert.IsTrue(requestedVersion > 0);
        Assert.IsNotNull(previousRun);
        Assert.AreEqual(Lr2SongDbSyncStatusKind.Completed, fixture.Library.GetLr2SongDbSyncStatusSnapshot().Status);
        string generatedFolder = Directory.EnumerateFiles(fixture.OutputDirectory, "*.lr2folder", SearchOption.AllDirectories).First();
        File.Delete(generatedFolder);
        foreach (string path in Directory.EnumerateFiles(Path.GetDirectoryName(fixture.BmtPath)!, "*.bmt", SearchOption.AllDirectories))
        {
            File.Delete(path);
        }
        var completedRuntime = new GatedRuntime(fixture.Library, fixture.Playlist);
        completedRuntime.Release.TrySetResult();
        using (StartupRequiredOperationLease accepted = owner.AcquireRequiredOperation(fixture.Library.OperationAdmission,
            fixture.Library.Lr2Synchronization.PlaylistOperationAdmission))
        {
            StartupRequiredInitializationResult second = await owner.InitializeRequiredAsync(fixture.Library, fixture.Playlist,
                new Lr2SongDbSyncWorkflowOwner(completedRuntime), PerformanceInteraction.Start("test_required_startup"),
                accepted.Capability, new StartupCompletionTestFixture.CompletionDialogs(), leapYearRepairApproval: new(fixture.SongDbPath),
                repairNotificationObserver: _ => { }, scoreNotificationObserver: fixture.CaptureScoreNotification);
            Assert.IsNull(second.Lr2Failure);
            Assert.IsTrue(second.CatalogConvergenceReady);
        }
        Assert.IsTrue(completedRuntime.PreparedSurface == null || ReferenceEquals(completedRuntime.PreparedSurface, Lr2SongDbSyncPreparedDataSurface.Empty));
        Assert.AreEqual(requestedVersion, fixture.Library.Lr2SongDbSyncRequestedVersion);
        Assert.AreEqual(completedVersion, fixture.Library.Lr2SongDbSyncCompletedVersion);
        Assert.AreEqual(previousRun, ReadRunRecord(fixture));
        Assert.IsTrue(File.Exists(generatedFolder));
        Assert.IsTrue(Directory.EnumerateFiles(Path.GetDirectoryName(fixture.BmtPath)!, "*.bmt", SearchOption.AllDirectories)
            .Any(path => ReadBmtText(path).Contains(fixture.Sha256, StringComparison.Ordinal)));
    }

    /// <summary>起動と許可されたScoreOnlyの採用を本体で完了し、純通知の故障と採用後の継続失敗でも、解放・元原因・次の明示要求を保持します。</summary>
    /// <remarks>保存済み実scoreを使い、補完しない診断とlookupで採用を観測します。通知先は状態を記録して失敗し、表明は処理後に行います。</remarks>
    [TestMethod]
    [DataRow(BMSLibrary.LibraryInitializeMode.Startup, "Ready")]
    [DataRow(BMSLibrary.LibraryInitializeMode.ScoreOnly, "Version")]
    [DataRow(BMSLibrary.LibraryInitializeMode.ScoreOnly, "Changed")]
    [DataRow(BMSLibrary.LibraryInitializeMode.ScoreOnly, "Continuation")]
    public async Task Initialize_PublicScoreNotificationFailurePreservesAdoptionReleaseAndNextRequest(BMSLibrary.LibraryInitializeMode mode, string fault)
    {
        using var fixture = new Fixture(withSavedScore: true);
        var observations = new ConcurrentQueue<(bool AllFree, bool MinFree, bool LibraryFree, bool PlaylistFree,
            bool Ready, int Version, int RuntimeVersion, int? Score)>();
        var primary = new IOException("controlled adopted-score continuation failure");
        bool continuationSawAdoption = false;
        void RecordAndFail()
        {
            BMSLibrary.ScoreRuntimeState state = fixture.Library.GetScoreRuntimeStateForDiagnostics();
            observations.Enqueue((!fixture.Library.IsWriteLockHeldInitializeAll, !fixture.Library.IsWriteLockHeldInitializeMin,
                !fixture.Library.OperationAdmission.IsActive, !fixture.Library.Lr2Synchronization.PlaylistOperationAdmission.IsActive,
                state.SnapshotReady && fixture.Library.ScoreSnapshotReady, fixture.Library.ScoreSnapshotVersion, state.SnapshotVersion,
                fixture.Library.ResolveChartScoreSnapshot(ChartFileKind.Bms, fixture.ChartPath,
                    ChartFileContentReader.ReadSnapshot(fixture.ChartPath).Md5, fixture.Sha256).Score));
            throw new InvalidOperationException("controlled initial-score notification failure");
        }
        System.ComponentModel.PropertyChangedEventHandler propertyHandler = (_, args) =>
        {
            if ((fault == "Ready" && args.PropertyName == nameof(BMSLibrary.ScoreSnapshotReady))
                || (fault == "Version" && args.PropertyName == nameof(BMSLibrary.ScoreSnapshotVersion))) { RecordAndFail(); }
        };
        System.ComponentModel.PropertyChangedEventHandler snapshotHandler = ScoreSnapshotTestSupport.CreateChangeHandler(fixture.Library, _ => RecordAndFail());
        fixture.Library.PropertyChanged += propertyHandler;
        if (fault is "Changed" or "Continuation") { fixture.Library.PropertyChanged += snapshotHandler; }
        try
        {
            List<Action> continuations = fault == "Continuation" ? [() =>
            {
                BMSLibrary.ScoreRuntimeState state = fixture.Library.GetScoreRuntimeStateForDiagnostics();
                continuationSawAdoption = state.SnapshotReady && state.SnapshotVersion > 0
                    && fixture.Library.ResolveChartScoreSnapshot(ChartFileKind.Bms, fixture.ChartPath,
                        ChartFileContentReader.ReadSnapshot(fixture.ChartPath).Md5, fixture.Sha256).Score == 246;
                throw primary;
            }] : [];
            var operation = Task.Run(() => fixture.Library.Initialize(continuations, null, mode));
            if (fault == "Continuation")
            {
                Exception? failure = null;
                try { await operation; }
                catch (Exception actual) { failure = actual; }
                Assert.IsNotNull(failure);
                Assert.IsTrue(ContainsException(failure, primary), "主原因は通知故障へ置換しません。例外の入れ子形状は固定しません。");
                Assert.IsTrue(continuationSawAdoption, "必要採用は後段の継続開始より先です。");
            }
            else { await operation; }
            Assert.IsTrue(observations.Count > 0);
            foreach ((bool AllFree, bool MinFree, bool LibraryFree, bool PlaylistFree, bool Ready, int Version, int RuntimeVersion, int? Score) observation in observations)
            {
                Assert.IsTrue(observation.AllFree && observation.MinFree && observation.LibraryFree && observation.PlaylistFree);
                Assert.IsTrue(observation.Ready);
                Assert.IsTrue(observation.Version > 0);
                Assert.AreEqual(observation.Version, observation.RuntimeVersion);
                Assert.AreEqual(246, observation.Score);
            }
            Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
            Assert.IsFalse(fixture.Library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
            Assert.IsTrue(fixture.Library.ScoreSnapshotReady);
        }
        finally
        {
            fixture.Library.PropertyChanged -= propertyHandler;
            fixture.Library.PropertyChanged -= snapshotHandler;
        }
        int previousVersion = fixture.Library.ScoreSnapshotVersion;
        await Task.Run(() => fixture.Library.InitializeScoresOnly(null));
        Assert.IsTrue(fixture.Library.ScoreSnapshotVersion > previousVersion);
        Assert.AreEqual(246, fixture.Library.ResolveChartScoreSnapshot(ChartFileKind.Bms, fixture.ChartPath,
            ChartFileContentReader.ReadSnapshot(fixture.ChartPath).Md5, fixture.Sha256).Score);
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
    }

    private static bool ContainsException(Exception actual, Exception expected)
        => ReferenceEquals(actual, expected)
            || (actual is AggregateException aggregate && aggregate.InnerExceptions.Any(inner => ContainsException(inner, expected)))
            || (actual.InnerException != null && ContainsException(actual.InnerException, expected));

    private static string? ReadRunRecord(Fixture fixture)
    {
        using LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true),
            fixture.SongDbPath).OpenSongDbReadOnly();
        LR2SongDBExtended.lr2_song_db_sync_status? row =
            db.Find<LR2SongDBExtended.lr2_song_db_sync_status>(Lr2SongDbSyncStatusService.DefaultStatusName);
        return row == null ? null : Newtonsoft.Json.JsonConvert.SerializeObject(row);
    }

    private static string ReadBmtText(string path)
    {
        using FileStream file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        return reader.ReadToEnd();
    }

    private sealed class GatedRuntime : ILr2SongDbSyncWorkflowRuntime
    {
        private readonly BmsLr2SongDbSyncWorkflowRuntime actual;
        internal GatedRuntime(BMSLibrary library, BMSPlaylist playlist)
            => actual = new(() => library, () => playlist, () => true);
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal LibraryFileInitializationResult? Input { get; private set; }
        internal Lr2SongDbSyncPreparedDataSurface? PreparedSurface { get; private set; }
        internal Exception? BeforeQueueFailure { get; init; }
        public bool IsLr2ModeEnabled => true;
        public bool IsLibraryAvailable => true;
        public async Task<bool> QueueAsync(string reason, bool force, bool prepareGeneratedData = false,
            LibraryFileInitializationResult? initializationResult = null, LibraryFileMutationCapability? capability = null,
            bool acceptedBackground = false, bool includeBuiltinGeneratedData = false, LibraryFileMutationCapability? playlistCapability = null,
            Lr2SongDbSyncPreparedDataSurface? preparedSurface = null, OperationProgressRequest? originatingRequest = null, BmsLibraryOptionsSnapshot? optionsSnapshot = null, Action<bool>? admissionResult = null)
        {
            Input = initializationResult;
            PreparedSurface = preparedSurface;
            Entered.TrySetResult();
            await Release.Task;
            if (BeforeQueueFailure != null) { throw BeforeQueueFailure; }
            return await actual.QueueAsync(reason, force, prepareGeneratedData, initializationResult,
                capability, acceptedBackground, includeBuiltinGeneratedData, playlistCapability, preparedSurface, originatingRequest, optionsSnapshot, admissionResult);
        }
        public Task SyncExternalFolderRowsForCustomFolderOutputBaseChangeAsync(string reason,
            LibraryFileMutationCapability? capability = null, LibraryFileMutationCapability? playlistCapability = null)
            => actual.SyncExternalFolderRowsForCustomFolderOutputBaseChangeAsync(reason, capability, playlistCapability);
    }

    /// <summary>非WPFモデルの実collection適用へ、到達・失敗を観測する保持点だけを接続します。</summary>
    private sealed class HeaderPublicationScheduler() : ForwardingUiScheduler(new TestUiScheduler(() => null))
    {
        internal Action? BeforeInvoke { get; set; }
        public override void Invoke(Action action, UiSchedulePriority priority = UiSchedulePriority.Normal)
        { BeforeInvoke?.Invoke(); Inner.Invoke(action, priority); }
        public override T Invoke<T>(Func<T> action, UiSchedulePriority priority = UiSchedulePriority.Normal)
        { BeforeInvoke?.Invoke(); return Inner.Invoke(action, priority); }
    }

    /// <summary>要求ごとに今回の物理入力を捕捉し、実Scanの保持点だけをfixtureが制御します。</summary>
    private sealed class FreshChartFileScanner(string chartPath, IReadOnlyList<string> roots) : IChartFileScanner
    {
        internal Action? ScanObserved { get; set; }
        internal IReadOnlyList<string> ChartPaths { get; set; } = [chartPath];

        public ChartScanExecutionResult Scan(IEnumerable<string> rootDirectories, IEnumerable<string> chartExtensions,
            bool verboseLog = false, bool includeTextSurface = true, bool includeDirectorySurface = false)
        {
            ScanObserved?.Invoke();
            return CapturedChartFileScanner.FromFixture(ChartPaths,
                roots.ToDictionary(root => root, _ => (IEnumerable<string>)Array.Empty<string>(), StringComparer.OrdinalIgnoreCase), roots)
                .Scan(rootDirectories, chartExtensions, verboseLog, includeTextSurface, includeDirectorySurface);
        }
    }

    /// <summary>専用FSで今回の探索面を取得します。Everythingへの接続を前提にせず、出力後の物理結果も実際に読みます。</summary>
    private sealed class FixtureRootFileEnumerator : IRootFileEnumerator
    {
        public RootFileEnumerationResult EnumerateFiles(IEnumerable<string> rootDirectories,
            IEnumerable<RootFileEnumerationGroup> groups, bool verboseLog = false)
        {
            string[] roots = [.. rootDirectories.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase)];
            string[] files = [.. roots.SelectMany(root => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                .Distinct(StringComparer.OrdinalIgnoreCase)];
            string[] directories = [.. roots.Concat(roots.SelectMany(root => Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)))
                .Distinct(StringComparer.OrdinalIgnoreCase)];
            var result = new RootFileEnumerationResult { Success = true, IsComplete = true, BackendName = "fixture_fs" };
            foreach (RootFileEnumerationGroup group in groups)
            {
                result.InitializeGroup(group.Name);
                foreach (string path in group.IncludeDirectories ? directories : files)
                {
                    if (group.ExcludedDirectories.Any(excluded => CustomFolderOutputBaseSearchRootSyncService.IsSameOrNestedDirectory(path, excluded))) { continue; }
                    if (!group.IncludeDirectories && !group.IncludeAllFiles
                        && !group.Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)) { continue; }
                    result.AddEntry(group.Name, new RootFileEnumerationEntry(path,
                        group.IncludeDirectories ? Directory.GetLastWriteTimeUtc(path) : File.GetLastWriteTimeUtc(path)));
                }
            }
            return result;
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly TestDatabaseScope scope = TestDatabaseScope.Create();
        internal ApplicationDatabaseScope DatabaseScope => scope.DatabaseScope;
        internal Fixture(bool blockBmtOutput = false, bool failLr2 = false, bool lr2Enabled = true, bool outputOutsideScanRoot = false, bool withSavedScore = false, bool collidingLayout = false)
        {
            string root = Path.Combine(scope.DirectoryPath, "Songs");
            Directory.CreateDirectory(root);
            ChartPath = Path.Combine(root, "chart.bms");
            File.WriteAllText(ChartPath, "#TITLE saved chart\n#BPM 120\n#00111:01\n");
            ChartFileSnapshot content = ChartFileContentReader.ReadSnapshot(ChartPath);
            Sha256 = content.Sha256;
            string normalOutputBase = Path.Combine(scope.DirectoryPath, "#Output");
            string rootOutputBase = Path.Combine(scope.DirectoryPath, "RootOutput");
            OutputDirectory = outputOutsideScanRoot ? normalOutputBase : Path.Combine(rootOutputBase, "Saved");
            Directory.CreateDirectory(OutputDirectory);
            Directory.CreateDirectory(normalOutputBase);
            Directory.CreateDirectory(rootOutputBase);
            BmtPath = Path.Combine(scope.DirectoryPath, "Bmt", "tables");
            new BmsLibraryDbGateway(DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), SongDbPath).EnsureAppOwnedSchema();
            PlaylistPersistenceRepository.EnsureSchema(DatabaseScope, SongDbPath);
            var table = new BMSTable { playlist_id = 9901, name = "Saved", symbol = "S", Output_dir = "Saved", is_root_folder = !outputOutsideScanRoot, Folder_order = ["Folder"] };
            if (blockBmtOutput)
            {
                // 投影開始後の実ファイル置換だけを失敗させ、開始と失敗終端の要求対応を検証します。
                Directory.CreateDirectory(Path.Combine(BmtPath, BmtTableExportService.CreatePlaylistExportMetadata(table).FileName));
            }
            BMSTableEntry entry = PlaylistTestFixture.CreateEntry(content.Md5, "Folder");
            entry.playlist_id = table.playlist_id;
            NormalOutputBase = normalOutputBase;
            using (LR2SongDBExtended setup = DatabaseScope.OpenSongWrite(SongDbPath))
            {
                setup.RunInTransaction(() =>
                {
                    setup.CreateTable<LR2SongDB.folder>();
                    setup.InsertOrReplace(table, typeof(LR2SongDBExtended.playlist));
                    setup.InsertOrReplace(entry, typeof(LR2SongDBExtended.playlist_entry));
                    if (collidingLayout) { SeedCollidingLayout(setup, content.Md5, normalOutputBase); }
                    if (failLr2)
                    {
                        setup.Execute("CREATE TRIGGER fail_lr2 BEFORE INSERT ON lr2_song_db_sync_status WHEN NEW.status = 'Running' BEGIN SELECT RAISE(ABORT, 'lr2-only-failure'); END;");
                    }
                });
            }
            string configPath = Path.Combine(scope.DirectoryPath, "LR2files", "Config", "config.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
            File.WriteAllText(configPath, "<config><system><customfolder>0</customfolder><titleflash>0</titleflash></system><jukebox><path>"
                + System.Security.SecurityElement.Escape(root + Path.DirectorySeparatorChar) + "</path></jukebox></config>");
            LR2Config config = TestLr2ConfigFactory.Load(configPath);
            // 旧版の通常出力基点は、LR2の検索ルートの配下に置かれていた配置を再現します。
            string[] scanRoots = collidingLayout ? [root, OutputDirectory, normalOutputBase] : outputOutsideScanRoot ? [root] : [root, OutputDirectory];
            config.SetBMSSearchDirectories(scanRoots);
            config.Save(config.ConfigFilePath);
            var configOwner = new Lr2ConfigOwner(config);
            string? scorePath = null;
            if (withSavedScore)
            {
                scorePath = Path.Combine(scope.DirectoryPath, "score.db");
                using LR2ScoreDBExtended scoreDb = DatabaseScope.OpenScoreWrite(scorePath);
                scoreDb.RunInTransaction(() =>
                {
                    scoreDb.CreateTable<LR2ScoreDB.player>();
                    scoreDb.CreateTable<LR2ScoreDB.score>();
                    scoreDb.Insert(new LR2ScoreDB.player { id = "required-startup", irid = 0 });
                    scoreDb.Insert(new LR2ScoreDB.score { hash = content.Md5, perfect = 123 });
                });
            }
            Settings settings = TestSettingsFactory.CreateIsolatedSettings(values => values.OperationModeLR2DB = lr2Enabled);
            var options = new BmsLibraryOptionsSnapshot
            {
                OperationModeLR2DB = lr2Enabled,
                LR2RootPath = scope.DirectoryPath,
                LR2CustomFolderOutputBaseDir = normalOutputBase,
                LR2CustomFolderOutputBaseDirRootType = rootOutputBase,
                ScanBmsFilesOnStartup = true
            };
            Scanner = new FreshChartFileScanner(ChartPath, scanRoots);
            Library = new TestBmsLibrary(DatabaseScope, SongDbPath, configOwner, scorePath, null, () => options, TestBmsFactory.IsolatedApplicationPaths,
                chartFileScanner: Scanner, rootFileEnumerator: new FixtureRootFileEnumerator(), settings: TestBmsFactory.CreateRootSettings([.. scanRoots], settings), uiScheduler: new TestUiScheduler(() => null))
            { };
            // 後続保守はこのfixtureで開始しない。必須処理がschedulerを待つとテストが完了しない。
            Library.StartupBackgroundTaskScheduler = (_, _, _, _) => { OptionalRegistrations++; return true; };
            Playlist = new TestBmsPlaylist(new BmsPlaylistLibraryBindings(Library), SongDbPath,
                () => new CustomFolderOutputSettingsSnapshot
                {
                    OperationModeLR2DB = lr2Enabled,
                    LR2RootPath = scope.DirectoryPath,
                    LR2CustomFolderOutputBaseDir = normalOutputBase,
                    LR2CustomFolderOutputBaseDirRootType = rootOutputBase
                }, configOwner,
                () => PlaylistUrlCompletionOptionsSnapshot.CreateCurrent(settings),
                () => new BeatorajaBmtOptionsSnapshot
                {
                    EnableBeatorajaBmtOutput = true,
                    BeatorajaBmtTablePath = BmtPath,
                    BeatorajaBmtHashOutputMode = "PreferSha256Only"
                }, settings: settings, uiScheduler: PlaylistScheduler);
            Playlist.StartupBackgroundTaskScheduler = (_, _, _, _) => { OptionalRegistrations++; return true; };
        }
        /// <summary>
        /// 旧版が保存した出力名を持つ表と物理出力を用意します。
        /// 出力名 <c>AB</c> と <c>A\B</c>（単一名化で同一の出力先）の衝突する二表、無関係な表、衝突しない旧階層 <c>Parent\Child</c>（単一名では <c>ParentChild</c>）の表と旧階層の <c>.lr2folder</c>、
        /// 登録されていない追加基点を使う表です。旧階層と衝突先の旧ファイルは、更新時刻を過去の固定値にして、触れたかを判定できるようにします。
        /// </summary>
        private void SeedCollidingLayout(LR2SongDBExtended setup, string md5, string normalOutputBase)
        {
            BMSTable Extra(int id, string name, string? outputDirectory, string? baseName = null)
            {
                var extra = new BMSTable { playlist_id = id, name = name, symbol = "X", Folder_order = ["Folder"], custom_folder_output_base_name = baseName };
                extra.output_dir = outputDirectory;
                BMSTableEntry extraEntry = PlaylistTestFixture.CreateEntry(md5, "Folder");
                extraEntry.playlist_id = id;
                setup.InsertOrReplace(extra, typeof(LR2SongDBExtended.playlist));
                setup.InsertOrReplace(extraEntry, typeof(LR2SongDBExtended.playlist_entry));
                return extra;
            }
            Extra(9911, "CollideA", "AB");
            Extra(9912, "CollideB", @"A\B");
            Extra(9913, "Unrelated", null);
            Extra(9914, "LegacyHierarchy", @"Parent\Child");
            Extra(9915, "Orphan", null, "Missing");
            LegacyHierarchyFile = Path.Combine(normalOutputBase, "Parent", "Child", "0000.lr2folder");
            SharedFile = Path.Combine(normalOutputBase, "AB", "0000.lr2folder");
            foreach (string path in new[] { LegacyHierarchyFile, SharedFile })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, path == SharedFile ? "shared preserved" : "legacy hierarchy");
                File.SetLastWriteTimeUtc(path, new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc));
            }
        }
        internal string NormalOutputBase { get; }
        internal string? LegacyHierarchyFile { get; private set; }
        internal string? SharedFile { get; private set; }
        private readonly List<Action> scoreNotifications = [];
        internal void CaptureScoreNotification(ScoreAdoptionNotification? notification)
        {
            if (notification?.Publication != null) { scoreNotifications.Add(notification.Publication); }
        }
        internal void PublishScoreNotificationsAfterAdmission()
        {
            Assert.IsFalse(Library.OperationAdmission.IsActive);
            Assert.IsFalse(Library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
            foreach (Action notification in scoreNotifications) { notification(); }
            scoreNotifications.Clear();
        }
        internal int OptionalRegistrations { get; private set; }
        internal FreshChartFileScanner Scanner { get; }
        internal HeaderPublicationScheduler PlaylistScheduler { get; } = new();
        internal string SongDbPath => scope.SongDbPath;
        internal string ChartPath { get; }
        internal string Sha256 { get; }
        internal string OutputDirectory { get; }
        internal string BmtPath { get; }
        internal TestBmsLibrary Library { get; }
        internal TestBmsPlaylist Playlist { get; }
        public void Dispose()
        {
            PublishScoreNotificationsAfterAdmission();
            Playlist.RequestShutdown("test_cleanup");
            Library.RequestShutdown("test_cleanup");
            scope.Dispose();
        }
    }
}
