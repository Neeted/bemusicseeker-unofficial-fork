using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Components.ApplicationCompositionTestSupport;

namespace BeMusicSeeker.Tests;


public sealed partial class ApplicationCompositionTests
{

    /// <summary>受理済み権限を標準構成の実表出力とLR2同期へ貸し、題名・区分・categoryをファイルとfolderへ保存して外側受付を保つことを確認し、継続権限や出力連携の欠落を検出します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public async Task StandardComposition_PlaylistBindingGeneratesFileAndPersistsFolderUnderAcceptedLr2Capability()
    {

        using var scope = Lr2SongDbSyncTestSupport.TestDatabaseScope.Create();
        string outputBase = Path.Combine(scope.DirectoryPath, "Output");
        var options = new BmsLibraryOptionsSnapshot { OperationModeLR2DB = true, LR2CustomFolderOutputBaseDir = outputBase };
        var outputSettings = new CustomFolderOutputSettingsSnapshot { OperationModeLR2DB = true, LR2CustomFolderOutputBaseDir = outputBase };
        Settings values = TestSettingsFactory.CreateIsolatedSettings(settings =>
        {
            settings.OperationModeLR2DB = true;
            settings.LR2ConfigXmlPath = TestLr2ConfigFactory.CreateLr2Config(scope.DirectoryPath).ConfigFilePath;
            settings.LR2CustomFolderOutputBaseDir = outputBase;
        });
        var composition = new ApplicationComposition(bmsLibraryOptionsProvider: () => options,
            settingsEditSession: new FakeSettingsEditSession { Values = values },
            customFolderOutputSettingsProvider: () => outputSettings,
            runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(TestBmsFactory.MissingEverythingBridge),
            rootFileEnumerator: new EmptyAdmissionRootFileEnumerator(),
            uiScheduler: new TestUiScheduler(() => null),
            applicationLifetime: TestApplicationContext.CreateLifetime(),
            cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
            dialogService: UndeclaredDialogs.Create());
        var profile = new LibraryProfile(true, scope.SongDbPath, [], composition.ResolveLr2Config(values.LR2ConfigXmlPath), null, false, true, false, false, "binding-output-test");
        BMSLibrary library = composition.CreateBmsLibrary(profile);
        BMSPlaylist playlist = composition.CreateBmsPlaylist(profile, library);
        var table = new BMSTable
        {
            playlist_id = 7301,
            name = "AcceptedTable",
            symbol = "AT",
            Output_dir = "AcceptedTable",
            ignore_folder_output = BeMusicSeeker.Models.LR2.LR2SongDBExtended.playlist.CustomFolderType.AllFolders
                & ~BeMusicSeeker.Models.LR2.LR2SongDBExtended.playlist.CustomFolderType.UserFolder
                & ~BeMusicSeeker.Models.LR2.LR2SongDBExtended.playlist.CustomFolderType.AllSongsFolder,
            entries = [PlaylistTestFixture.CreateEntry(new string('a', 32), "Folder A")],
            Folder_order = ["Folder A"]
        };
        playlist.BMSTables = new System.Collections.ObjectModel.ObservableCollection<BMSTable>([table]);
        var runtime = new BmsLr2SongDbSyncWorkflowRuntime(() => library, () => playlist, () => true);
        Assert.IsTrue(composition.OperationAdmission.TryEnter(out IDisposable lease));
        Task? operation = null;
        try
        {
            using LibraryFileMutationCapability capability = composition.OperationAdmission.CreateMutationCapability(lease);
            operation = runtime.QueueAsync("binding-output-test", force: true, prepareGeneratedData: true, capability: capability);
            await operation;
            Assert.IsTrue(composition.OperationAdmission.IsActive, "内部借用の終端は外側の受理済みleaseを解放しません。");
            string outputPath = Path.Combine(outputBase, "AcceptedTable", "0001.lr2folder");
            Assert.IsTrue(File.Exists(outputPath));
            string text = File.ReadAllText(outputPath, System.Text.Encoding.GetEncoding("shift_jis"));
            StringAssert.Contains(text, "#TITLE Folder A");
            using LR2SongDBExtended verify = new BmsLibraryDbGateway(composition.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), scope.SongDbPath).OpenSongDbReadOnly();
            BeMusicSeeker.Models.LR2.LR2SongDB.folder folder = verify.Table<BeMusicSeeker.Models.LR2.LR2SongDB.folder>().Single(row => row.path == outputPath);
            Assert.AreEqual("Folder A", folder.title);
            Assert.AreEqual(2, folder.type);
            Assert.AreEqual("AcceptedTable", folder.category);
            StringAssert.Contains(folder.command, "playlist_entry");
        }
        finally
        {
            try { if (operation != null) { await operation; } }
            finally { lease.Dispose(); library.RequestShutdown("binding-output-cleanup"); }
        }
        Assert.IsFalse(composition.OperationAdmission.IsActive);
    }


    /// <summary>下位の実差分走査中に独立した表登録を完了し、譜面・フォルダ・表参照を局所反映しても未完了の全体同期を開始しません。</summary>
    /// <remarks>メニューと設定の入口が保有するL/Pとは別に、Lだけを保有する差分と独立したPの境界を検査します。</remarks>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task DailyLibraryDiffAndIndependentPlaylistRegistration_CompleteActualChangesConcurrently(bool lr2Mode, bool seedIncomplete)
    {

        using var scope = Lr2SongDbSyncTestSupport.TestDatabaseScope.Create();
        string music = Path.Combine(scope.DirectoryPath, "Music");
        string output = Path.Combine(scope.DirectoryPath, "Output");
        Directory.CreateDirectory(music);
        if (lr2Mode) { Directory.CreateDirectory(output); Directory.CreateDirectory(Path.Combine(scope.DirectoryPath, "RootOutput")); }
        string chart = Path.Combine(music, "chart.bms");
        File.WriteAllText(chart, "#PLAYER 1\n#TITLE Actual Diff\n#ARTIST Fixture\n#BPM 120\n#00111:01\n");
        ChartFileSnapshot chartContent = ChartFileContentReader.ReadSnapshot(chart);
        BeMusicSeeker.Properties.Settings values = TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = lr2Mode;
                values.LR2RootPath = scope.DirectoryPath;
                values.BMSRootPath = music;
                values.StandaloneBmsRootPaths = music;
                values.BMSInstallDir = music;
                values.LR2CustomFolderOutputBaseDir = output;
                values.LR2CustomFolderOutputBaseDirRootType = Path.Combine(scope.DirectoryPath, "RootOutput");
                values.LR2CustomFolderAdditionalOutputBaseDirs = "[]";
                values.EnablePlaylistUrlCompletion = false;
                values.EnableBeatorajaBmtOutput = false;
                values.ScanBmsFilesOnStartup = false;
            });
        TestBmsFactory.CreateRootSettings([music], values);
        var composition = new ApplicationComposition(settingsEditSession: new FakeSettingsEditSession { Values = values },
            runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(TestBmsFactory.AvailableEverythingBridge), rootFileEnumerator: new FastRootFileEnumerator(),
            uiScheduler: new TestUiScheduler(() => null),
            applicationLifetime: TestApplicationContext.CreateLifetime(), cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
            dialogService: UndeclaredDialogs.Create());
        PlaylistPersistenceRepository.EnsureSchema(composition.DatabaseScope, scope.SongDbPath);
        var gateway = new BmsLibraryDbGateway(composition.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), scope.SongDbPath);
        gateway.EnsureAppOwnedSchema();
        if (seedIncomplete)
        {
            using LR2SongDBExtended db = gateway.OpenSongDb();
            Lr2SongDbSyncStatusService.MarkIncomplete(db, "previous-diff-run", 1, 2, "input_surface", "previous shutdown", DateTime.UtcNow);
        }
        string? runBefore = ReadRunRecord();
        var scanner = CapturedChartFileScanner.FromFixture([chart], new Dictionary<string, IEnumerable<string>>(), [music]);
        var scanned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseScan = new System.Threading.ManualResetEventSlim();
        scanner.ScanObserved = () => { scanned.TrySetResult(); releaseScan.Wait(); };
        Lr2ConfigOwner? configOwner = lr2Mode ? composition.ResolveLr2Config(values.LR2ConfigXmlPath) : null;
        var library = new TestBmsLibrary(composition.DatabaseScope, scope.SongDbPath, configOwner, null, null, composition.BmsLibraryOptionsProvider,
            TestBmsFactory.AvailableEverythingBridge, scanner, new TestUiScheduler(() => null), new FastRootFileEnumerator(),
            operationAdmission: composition.OperationAdmission, settings: values)
        { BmsCharts = [], BmsonCharts = [] };
        var profile = new LibraryProfile(lr2Mode, scope.SongDbPath, [music], configOwner, null, false, lr2Mode, false, false, "parallel-daily-test");
        BMSPlaylist playlist = composition.CreateBmsPlaylist(profile, library);
        var table = new BMSTable
        {
            name = "Independent",
            symbol = "I",
            Output_dir = "Independent",
            ignore_folder_output = LR2SongDBExtended.playlist.CustomFolderType.AllFolders
                & ~LR2SongDBExtended.playlist.CustomFolderType.UserFolder
                & ~LR2SongDBExtended.playlist.CustomFolderType.AllSongsFolder,
            entries = [PlaylistTestFixture.CreateEntry(chartContent.Md5, "Daily Folder")],
            Folder_order = ["Daily Folder"]
        };
        var reloadOwner = new FileDiffReloadWorkflowOwner(
            request => Task.Run(() => library.ReloadFileDiff(request.Capability)),
            (_, _) => throw new AssertFailedException("出力基点が同じ差分で出力移行を開始しました。"),
            playlist.ApplyRequiredLibraryReferencesAsync);
        Assert.IsTrue(composition.OperationAdmission.TryEnter(out IDisposable lease));
        using LibraryFileMutationCapability capability = composition.OperationAdmission.CreateMutationCapability(lease);
        Task<LibraryFileInitializationResult>? reload = null;
        Task<BMSTable>? registration = null;
        try
        {
            reload = reloadOwner.ReloadAsync(new FileDiffReloadRequest("parallel-daily", capability));
            await Task.WhenAny(scanned.Task, reload);
            if (!scanned.Task.IsCompleted) { await reload; Assert.Fail("実FileDiffの固定scanへ到達しませんでした。"); }
            Assert.IsTrue(composition.OperationAdmission.IsActive);
            registration = playlist.ExternalSyncOwner.RegistrateExternalTableAsync(table, false, "parallel-daily-registration");
            await registration;
            Assert.IsFalse(reload.IsCompleted, "非交差PはLのscan終端を待ちません。");
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(composition.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), scope.SongDbPath).OpenSongDbReadOnly())
            {
                Assert.AreEqual(1, db.Table<LR2SongDBExtended.playlist>().Count(row => row.name == "Independent"));
                Assert.AreEqual(1, db.Table<LR2SongDBExtended.playlist_entry>().Count(row => row.folder == "Daily Folder"));
                if (lr2Mode)
                {
                    string generated = Path.Combine(output, "Independent", "0001.lr2folder");
                    StringAssert.Contains(File.ReadAllText(generated, System.Text.Encoding.GetEncoding("shift_jis")), "#TITLE Daily Folder");
                    Assert.AreEqual("Daily Folder", db.Table<LR2SongDB.folder>().Single(row => row.path == generated).title);
                }
                else { Assert.IsFalse(Directory.Exists(output)); }
            }
            releaseScan.Set();
            LibraryFileInitializationResult result = await reload;
            Assert.IsTrue(result.CatalogFullyApplied);
            Assert.IsNull(result.ScanSurface);
            Assert.IsEmpty(result.CommittedBmsPaths);
            Assert.AreEqual("Independent", library.GetPlaylistReferenceDisplay(chartContent.Md5, chartContent.Sha256).Names);
            Assert.AreEqual(0, library.Lr2SongDbSyncRequestedVersion);
            Assert.AreEqual(0, library.Lr2SongDbSyncCompletedVersion);
            Assert.IsFalse(library.Lr2SongDbSyncRunning);
            Assert.AreEqual(runBefore, ReadRunRecord());
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(composition.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), scope.SongDbPath).OpenSongDbReadOnly())
            {
                Assert.AreEqual(chart, db.Table<LR2SongDB.song>().Single().path);
                if (lr2Mode) { Assert.IsTrue(db.Table<LR2SongDB.folder>().Any(row => row.type == 1 && row.path.Contains("Music", StringComparison.Ordinal))); }
            }
            lease.Dispose();
            Assert.IsTrue(composition.OperationAdmission.TryEnter(out IDisposable next));
            next.Dispose();
            Assert.IsTrue(playlist.TryEnterPlaylistMutation(out IDisposable nextPlaylist));
            nextPlaylist.Dispose();
        }
        finally
        {
            releaseScan.Set();
            try { if (registration != null) { await registration; } }
            finally
            {
                try { if (reload != null) { await reload; } }
                finally { lease.Dispose(); playlist.RequestShutdown("parallel-daily-cleanup"); library.RequestShutdown("parallel-daily-cleanup"); }
            }
        }

        string? ReadRunRecord()
        {
            using LR2SongDBExtended db = gateway.OpenSongDbReadOnly();
            LR2SongDBExtended.lr2_song_db_sync_status? row =
                db.Find<LR2SongDBExtended.lr2_song_db_sync_status>(Lr2SongDbSyncStatusService.DefaultStatusName);
            return row == null ? null : Newtonsoft.Json.JsonConvert.SerializeObject(row);
        }
    }

}
