using System.IO;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;
using Ribbit.Logging;
using static BeMusicSeeker.TestSupport.Components.OwnedChartCollectionTestSupport;
using static BeMusicSeeker.TestSupport.Components.SelectedChartResourceHealthWorkflowOwnerTestSupport;

namespace BeMusicSeeker.Tests;

[TestClass]
[TestCategory("Windows.Library")]
public sealed class SelectedChartResourceHealthWorkflowOwnerTests
{
    private readonly ApplicationDatabaseScope databaseScope = new();

    /// <summary>同path/hashの旧BASE62健康度を選択再スキャンで訂正し、警告・索引・保存値を更新します。未選択譜面と詳細行の再構築を拒否します。</summary>
    [TestMethod]
    public async Task RescanAsync_Base62CorrectsPersistedCountsWithoutRebuildingDetails()
    {
        await WithTemporarySongDbAsync(async dbPath =>
        {
            string root = Path.GetDirectoryName(dbPath) ?? throw new InvalidOperationException();
            string path = Path.Combine(root, "base.bms");
            File.WriteAllText(path, "#BASE +62\n#BPM 120\n#WAVAA upper.wav\n#WAVaa lower.wav\n#00111:AA\n");
            File.WriteAllBytes(Path.Combine(root, "upper.wav"), [1]);
            ChartFile parsed = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path));
            ResourceHealthMaintenanceSnapshot old = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(parsed) with { WavFilesDefined = 2, WavFilesExisting = 1 };
            ChartFile chart = ChartFileProjection.WithMaintenance(parsed, old);
            string untouchedPath = Path.Combine(root, "untouched.bms");
            File.WriteAllText(untouchedPath, "#BPM 120\n#00111:01");
            ChartFile untouched = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(untouchedPath));
            var library = new TestBmsLibrary(databaseScope, dbPath, null, null, new TestFileMutationService(),
                new FileDbReportRecordingDialogs(), new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false })
            { BmsCharts = [chart, untouched], BmsonCharts = [] };
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), dbPath);
            gateway.UpsertSongs(library.BmsCharts);
            gateway.UpsertMaintenanceInfos([old]);
            ChartDetails detail = ChartInfoParser.Parse(path, parsed.Md5, parsed.Sha256);
            gateway.UpsertChartInfos([detail]);
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, dbPath, db =>
            {
                db.Execute("CREATE TRIGGER reject_chart_rebuild BEFORE INSERT ON chart_info BEGIN SELECT RAISE(ABORT, 'unexpected detail rebuild'); END;");
            });
            try
            {
                Assert.AreEqual(50, library.BmsCharts.Single(c => c.Path == path).WAVHealth);
                Assert.IsTrue(ChartResourceHealthRequest.TryCreate([new ChartOperationTarget(library.BmsCharts.Single(c => c.Path == path), null,
                    ChartOperationSourceScope.Library, true, false, false, ChartOperationCapabilities.RunResourceHealthCheck)], out ChartResourceHealthRequest request));
                ChartMaintenanceWorkflowOwner owner = CreateRescanOwner(library);
                Assert.IsTrue((await owner.RequestSelectedAsync(request)).Succeeded);
                ChartFile current = library.BmsCharts.Single(c => c.Path == path);
                Assert.AreEqual(100, current.WAVHealth);
                Assert.AreEqual(parsed.Md5, current.Md5);
                Assert.IsFalse(current.Warnings.Any(w => w.Kind == ChartWarningKind.ResourceWavMissing));
                Assert.IsFalse(library.GetChartsNeedResourceFix().Any(c => c.Path == path));
                Assert.AreEqual(untouched.Md5, library.BmsCharts.Single(c => c.Path == untouchedPath).Md5);
                using LR2SongDBExtended read = gateway.OpenSongDbReadOnly();
                LR2SongDBExtended.maintenance saved = read.Table<LR2SongDBExtended.maintenance>().Single();
                Assert.AreEqual(1, saved.wav_files_defined);
                Assert.AreEqual(1, saved.wav_files_existing);
                Assert.AreEqual(detail.charthash, read.Table<LR2SongDBExtended.chart_info>().Single().charthash);
            }
            finally { library.RequestShutdown("base62-rescan"); }
        });
    }

    /// <summary>
    /// 終了中で通知を表示しない場合も、読込み失敗は全件（パスと例外の型）を一つのログ項目へ残す。
    /// 標本の5件だけを残す誤りと、件数ごとに同期のログを出す誤り、ログを表示の有無へ依存させる誤りを検出する。
    /// </summary>
    /// <remarks>共有のログ構成を一時的に差し替えるため、並列実行しない。</remarks>
    [DoNotParallelize]
    [TestMethod]
    public async Task RescanAsync_LogsEveryReadFailureInOneEventEvenWhenNoticeIsSkippedForShutdown()
    {
        await ApplicationLoggingTestScope.RunAsync(async loggingScope =>
        {
            string logPath = Path.Combine(loggingScope.RootDirectory, "application.log");
            NLog.LogManager.Configuration = new NLog.Config.LoggingConfiguration();
            NLogWrapper.AddApplicationFileTarget(new NLog.Targets.FileTarget
            {
                Name = "ApplicationFileTarget",
                FileName = logPath,
                Layout = NLogWrapper.DefaultLayout
            }, NLog.LogLevel.Info);
            await MaintenanceReadFailureFixture.RunAsync(async fixture =>
            {
                var ownerDialogs = new FileDbReportRecordingDialogs();
                ChartMaintenanceWorkflowOwner owner = CreateRescanOwner(
                    fixture.Library,
                    ownerDialogs,
                    ObservingExecutor(() => fixture.Library.RequestStop("read-failure-log-test")));

                SelectedChartResourceHealthWorkflowResult result = await owner.RequestSelectedAsync(fixture.CreateRequest());

                Assert.IsTrue(result.Succeeded, result.Failure?.ToString());
                Assert.AreEqual(0, ownerDialogs.Messages.Count, "終了中は表示しない。");
                NLogWrapper.FlushBeforeExit(TimeSpan.FromSeconds(5));
                string log;
                using (var stream = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream))
                {
                    log = reader.ReadToEnd();
                }
                Assert.AreEqual(1, System.Text.RegularExpressions.Regex.Count(log, "maintenance_read_failed"),
                    "失敗ごとではなく一つのログ項目へまとめる。");
                foreach (ChartFile missing in fixture.Missing)
                {
                    StringAssert.Contains(log, missing.Path);
                }
                Exception? expected = null;
                try { ChartFileContentReader.ReadBuffer(fixture.Missing[0].Path); }
                catch (Exception exception) { expected = exception; }
                Assert.IsNotNull(expected);
                StringAssert.Contains(log, expected.GetType().FullName);
            });
        });
    }

    /// <summary>
    /// DB起動後の選択・全所持のリソーススキャンは、判定済みの文字コード（確定UTF-8・非確定UTF-8・unknown）・修正印・無視指定・文字メタデータを変えず、資源の増減だけを保守行へ保存します。
    /// 最初からsongのUPDATEを拒否するトリガーの下で、不足の間だけ無視一覧へ入り有効な一覧へは入らないことと、変更なしの再実行で書込みが起きないことを本番owner・store・SQLiteで確認します。
    /// </summary>
    /// <remarks>全所持入口は実ライブラリの入口から、選択入口は実ownerから呼びます。Windowは生成しません。</remarks>
    [TestMethod]
    [DataRow("utf-8", true, false)]
    [DataRow("utf-8", true, true)]
    [DataRow("utf-8", false, false)]
    [DataRow("utf-8", false, true)]
    [DataRow("unknown", false, false)]
    [DataRow("unknown", false, true)]
    public async Task Rescan_DeterminedEncodingAfterDbLoadKeepsMetadataAndIgnoreAndOnlyPersistsResourceChanges(string savedEncoding, bool fixedEncoding, bool allOwned)
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            using var fixture = new MaintenanceMetadataSongFixture(databaseScope, songDbPath, fixedEncoding: fixedEncoding, savedEncoding: savedEncoding, ignored: true);
            ChartMaintenanceWorkflowOwner owner = CreateRescanOwner(fixture.Library);
            fixture.RejectSongUpdates();
            string resourcePath = Path.Combine(Path.GetDirectoryName(fixture.Path) ?? throw new InvalidOperationException("譜面の親が必要です。"), "missing.wav");

            void AssertStage(int existing)
            {
                fixture.AssertSongUnchanged();
                fixture.AssertMaintenance(savedEncoding, fixedEncoding, true, existing);
                fixture.AssertCurrentMetadataUnchanged(savedEncoding, fixedEncoding, true, existing);
                Assert.AreEqual(existing == 0, fixture.Library.GetChartsNeedResourceFix(true).Any(chart => chart.Path == fixture.Path), "不足の間だけ無視一覧に入ります。");
                Assert.IsFalse(fixture.Library.GetChartsNeedResourceFix(false).Any(chart => chart.Path == fixture.Path), "無視中は有効な一覧へ入りません。");
            }

            await RescanFixtureAsync(fixture, owner, allOwned);
            AssertStage(0);
            File.WriteAllBytes(resourcePath, [1]);
            await RescanFixtureAsync(fixture, owner, allOwned);
            AssertStage(1);
            File.Delete(resourcePath);
            await RescanFixtureAsync(fixture, owner, allOwned);
            AssertStage(0);
            fixture.RejectSongAndMaintenanceWrites();
            await RescanFixtureAsync(fixture, owner, allOwned);
            AssertStage(0);
        });
    }

    /// <summary>
    /// 文字コードが未判定（保存値がnull）の所持譜面は、最初のリソーススキャンだけ初回解析と同じ判定で補完し、生5項目とdateだけを限定保存して修正印を立て、無視指定は保ちます。
    /// 復号し直した文字列が保存済みと異なる場合も同じ場合も限定保存が行われ、以後の資源の増減・変更なしの再実行ではsongが変わらず、変更なしの再実行は書込みを起こしません。
    /// </summary>
    /// <remarks>全所持入口は実ライブラリの入口から、選択入口は実ownerから呼びます。Windowは生成しません。</remarks>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task Rescan_UndeterminedEncodingAfterDbLoadCompletesOnceAndThenOnlyPersistsResourceChanges(bool matchingMetadata, bool allOwned)
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            using var fixture = new MaintenanceMetadataSongFixture(databaseScope, songDbPath, matchingMetadata, savedEncoding: null, ignored: true);
            ChartMaintenanceWorkflowOwner owner = CreateRescanOwner(fixture.Library);
            string resourcePath = Path.Combine(Path.GetDirectoryName(fixture.Path) ?? throw new InvalidOperationException("譜面の親が必要です。"), "missing.wav");

            await RescanFixtureAsync(fixture, owner, allOwned);
            fixture.AssertSaved();
            fixture.AssertMaintenance("utf-8", true, true, 0);
            fixture.AssertCurrentRedecoded(0);
            Assert.IsTrue(fixture.Chart.ResourceHealthWarningsIgnored);
            Dictionary<string, string> baseline = fixture.CaptureSong();
            fixture.RejectSongUpdates();

            void AssertStage(int existing)
            {
                fixture.AssertSongUnchangedSince(baseline);
                fixture.AssertMaintenance("utf-8", true, true, existing);
                fixture.AssertCurrentRedecoded(existing);
                Assert.IsTrue(fixture.Chart.ResourceHealthWarningsIgnored);
                Assert.AreEqual(existing == 0, fixture.Library.GetChartsNeedResourceFix(true).Any(chart => chart.Path == fixture.Path));
                Assert.IsFalse(fixture.Library.GetChartsNeedResourceFix(false).Any(chart => chart.Path == fixture.Path));
            }

            File.WriteAllBytes(resourcePath, [1]);
            await RescanFixtureAsync(fixture, owner, allOwned);
            AssertStage(1);
            File.Delete(resourcePath);
            await RescanFixtureAsync(fixture, owner, allOwned);
            AssertStage(0);
            fixture.RejectSongAndMaintenanceWrites();
            await RescanFixtureAsync(fixture, owner, allOwned);
            AssertStage(0);
        });
    }

    /// <summary>選択入口は実ownerを、全所持入口は実ライブラリを通して、同じ区分の再スキャンを一回実行します。</summary>
    private static async Task RescanFixtureAsync(MaintenanceMetadataSongFixture fixture, ChartMaintenanceWorkflowOwner owner, bool allOwned)
    {
        if (allOwned)
        {
            MaintenanceWorkflowResult result = await Task.Run(() => fixture.Library.RescanAllOwnedChartMaintenance());
            Assert.IsFalse(result.Canceled);
            return;
        }
        Assert.IsTrue(ChartResourceHealthRequest.TryCreate([new ChartOperationTarget(fixture.Chart, null,
            ChartOperationSourceScope.Library, true, false, false, ChartOperationCapabilities.RunResourceHealthCheck)], out ChartResourceHealthRequest request));
        SelectedChartResourceHealthWorkflowResult selected = await owner.RequestSelectedAsync(request);
        Assert.IsTrue(selected.Succeeded, selected.Failure?.ToString());
    }
    /// <summary>実警告無視・再検査を本番adapterとDBへ転送し、拒否要求が保存を始めないことを確認します。</summary>
    [TestMethod]
    public async Task RealStore_WarningIgnoreAndRescanBorrowAcceptedLibraryAuthority()
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            string path = Path.Combine(Path.GetDirectoryName(songDbPath)!, "health.bms");
            File.WriteAllText(path, "#TITLE health\n#WAV01 missing.wav\n#00111:01");
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(),
                new FileDbReportRecordingDialogs(), new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false })
            { BmsCharts = [CreateFile(new string('d', 32), path)], BmsonCharts = [] };
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath);
            gateway.UpsertSongs(library.BmsCharts);
            ChartFile chart = library.BmsCharts.Single();
            Assert.IsTrue(ChartResourceHealthRequest.TryCreate([new ChartOperationTarget(chart, null,
                ChartOperationSourceScope.Library, true, false, false, ChartOperationCapabilities.RunResourceHealthCheck)], out ChartResourceHealthRequest request));
            ChartMaintenanceWorkflowOwner owner = CreateRescanOwner(library);
            var ignoreOwner = new SelectedChartResourceHealthWorkflowOwner(() => library, new RecordingDialogService());
            try
            {
                Assert.IsTrue(library.OperationAdmission.TryEnter(out IDisposable busy));
                using (busy)
                {
                    Assert.IsTrue(ignoreOwner.SetWarningsIgnored(request).Busy);
                    Assert.IsTrue((await owner.RequestSelectedAsync(request)).Busy);
                    using LR2SongDBExtended read = gateway.OpenSongDbReadOnly();
                    Assert.IsFalse(read.Table<LR2SongDBExtended.maintenance>().Any(row => row.path == path));
                }
                Assert.IsTrue(ignoreOwner.SetWarningsIgnored(request).Succeeded);
                using (LR2SongDBExtended read = gateway.OpenSongDbReadOnly())
                { Assert.IsTrue(read.Table<LR2SongDBExtended.maintenance>().Single(row => row.path == path).is_files_warning_ignored); }
                Assert.IsTrue(ignoreOwner.SetWarningsIgnored(request, unset: true).Succeeded);
                Assert.IsTrue((await owner.RequestSelectedAsync(request)).Succeeded);
                using (LR2SongDBExtended read = gateway.OpenSongDbReadOnly())
                {
                    LR2SongDBExtended.maintenance row = read.Table<LR2SongDBExtended.maintenance>().Single(row => row.path == path);
                    Assert.IsFalse(row.is_files_warning_ignored);
                    Assert.AreEqual(1, row.wav_files_defined);
                    Assert.AreEqual(0, row.wav_files_existing);
                }
                Assert.IsFalse(library.OperationAdmission.IsActive);
            }
            finally { library.RequestShutdown("health-entry-test"); }
        });
    }

    /// <summary>保留のみ・所持混在で実再調査から既存表示行までの反映と、入力元100%・配置先0%の分離、保留pathのINSERT/UPDATE拒否による無書込みを確認します。ASCIIの自動判定と異なる指定文字コード、非CP932入力、修正印の真偽を交差させ、保留のsong非新設と所持の再復号保存、元配置・所属・非選択項目の保持を保証します。所持項目は保守値がなく文字コードが未判定のため、リソーススキャンが初回解析と同じ判定で補完します。保留項目は保守値の文字コードに依らず自動判定しません。</summary>
    [TestMethod]
    [DataRow(false, false, false, true)]
    [DataRow(false, true, false, false)]
    [DataRow(true, false, false, true)]
    [DataRow(true, true, true, false)]
    public async Task RescanAsync_RealStoreUpdatesPendingCurrentAndExistingRow(bool hasDestination, bool includeOwned, bool nonCp932, bool encodingFixed)
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath)!;
            string source = Path.Combine(root, "Source");
            string destination = Path.Combine(root, "Destination");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            string path = Path.Combine(source, "pending.bms");
            string unrelatedPath = Path.Combine(source, "unselected.bms");
            string ownedPath = Path.Combine(root, "owned.bms");
            // CP932として読んだUTF-8末尾の先行バイトが改行を消費し、次の資源定義まで失う入力を避けます。
            string title = nonCp932 ? "after 日本語 title" : "rescan";
            string beforeTitle = nonCp932 ? "before 日本語 title" : "rescan";
            // BOMの優先復号で候補文字コードの検査を迂回せず、内容からUTF-8と判定する入力にします。
            var fileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            string beforeText = "#PLAYER 1\n#TITLE " + beforeTitle + "\n#WAV01 missing.wav\n#WAV02 obsolete.wav\n#WAV03 "
                + new string('x', 300) + ".wav\n#00111:0102\n";
            string afterText = "#PLAYER 1\n#TITLE " + title + "\n#WAV01 tone.wav\n#00111:01\n";
            File.WriteAllText(path, beforeText, fileEncoding);
            File.WriteAllText(unrelatedPath, beforeText, fileEncoding);
            File.WriteAllText(ownedPath, beforeText, fileEncoding);
            var entry = PackageChartEntry.FromPath(path);
            var unrelated = PackageChartEntry.FromPath(unrelatedPath);
            BmsLibraryPackageInstallService.InitializePendingResourceHealth(entry);
            BmsLibraryPackageInstallService.InitializePendingResourceHealth(unrelated);
            ResourceHealthMaintenanceSnapshot original = entry.GetOriginalResourceHealth();
            ChartFile unrelatedBefore = unrelated.Chart;
            var package = ChartPackage.FromChartEntries([entry]);
            package.path = path;
            var unrelatedPackage = ChartPackage.FromChartEntries([unrelated]);
            unrelatedPackage.path = unrelatedPath;
            var cache = new DirectoryResourceLookupCache();
            cache.AddDir(destination, []);
            if (hasDestination)
            {
                entry.ApplyCurrentChart(entry.Chart with { InstallDestinationSuggestions = [destination] });
                entry.ApplyInstallDestinationMetadata(destination, "配置先", "作者");
                BmsLibraryPackageInstallService.RefreshPendingResourceHealth([entry], package, cache);
            }
            ResourceHealthMaintenanceSnapshot marked = entry.Chart.ResourceHealthMaintenanceSnapshot with
            { Encoding = "big5", EncodingFixed = encodingFixed };
            entry.ApplyCurrentChart(ChartFileProjection.WithMaintenance(entry.Chart, marked));
            entry.ReplaceResourceHealthProjection(marked, BmsLibraryMaintenanceService.BuildResourceHealthWarnings(marked), entry.ResourcePlacement);
            ChartFile before = entry.Chart;
            Assert.AreEqual(0, before.WAVHealth);
            Assert.AreEqual(2, before.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
            Assert.IsTrue(before.Warnings.Any(warning => warning.Kind == ChartWarningKind.Lr2ResourcePathTooLong));
            LibraryChartRow row = new MainChartRowProjectionOwner().CreatePackageRow(null, entry);
            Assert.AreEqual(0, row.WAVHealth);
            Assert.IsTrue(row.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.Lr2ResourcePathTooLong));
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(),
                new FileDbReportRecordingDialogs(), new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false })
            {
                BmsCharts = includeOwned ? [PackageChartEntry.FromPath(ownedPath).Chart] : [],
                BmsonCharts = [],
                ChartPackagesPending = [package, unrelatedPackage]
            };
            LibraryResourceIndexTestSupport.GetOwner(library).Replace(new LibraryResourceIndex().DeriveWithDirectoryLookupCache(cache));
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath);
            gateway.UpsertSongs(library.BmsCharts);
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, db =>
            {
                db.CreateTable<LR2SongDBExtended.install>();
                db.InsertOrReplace(package, typeof(LR2SongDBExtended.install));
                db.InsertOrReplace(unrelatedPackage, typeof(LR2SongDBExtended.install));
                RejectPendingWrites(db, path);
            });
            var targets = new List<ChartOperationTarget>
            {
                new(before, null, ChartOperationSourceScope.PendingPackage, false, true, false,
                    ChartOperationCapabilities.RunResourceHealthCheck, entry)
            };
            if (includeOwned)
            {
                targets.Add(new(library.BmsCharts.Single(), null, ChartOperationSourceScope.Library, true, false, false,
                    ChartOperationCapabilities.RunResourceHealthCheck));
            }
            Assert.IsTrue(ChartResourceHealthRequest.TryCreate(targets, out ChartResourceHealthRequest request));
            ChartMaintenanceWorkflowOwner owner = CreateRescanOwner(library);
            try
            {
                File.WriteAllText(path, afterText, fileEncoding);
                File.WriteAllText(Path.Combine(source, "tone.wav"), "audio");
                File.WriteAllText(ownedPath, afterText, fileEncoding);
                Assert.AreEqual(nonCp932 ? 65001 : 932, Encoding.GetEncoding(BmsEncodingDetector.Detect(File.ReadAllBytes(path)).EncodingName).CodePage);
                if (nonCp932) { Assert.AreNotEqual(title, library.BmsCharts.Single().RawTitle); }
                File.WriteAllText(Path.Combine(root, "tone.wav"), "audio");
                MaintenanceWorkflowProgress? terminalProgress = null;
                owner.ProgressChanged += progress => { if (progress.IsCompleted) { terminalProgress = progress; } };
                SelectedChartResourceHealthWorkflowResult result = await owner.RequestSelectedAsync(request);
                Assert.IsNotNull(terminalProgress, "終端の進捗が届く。");
                Assert.AreEqual(includeOwned ? 2 : 1, terminalProgress.TotalCount, "総数は選択した対象数（保留を含む）。");
                Assert.AreEqual(terminalProgress.TotalCount, terminalProgress.ProcessedCount);
                Assert.IsTrue(result.Succeeded, result.Failure?.ToString());
                using LR2SongDBExtended read = gateway.OpenSongDbReadOnly();
                Assert.IsFalse(read.Table<LR2SongDBExtended.maintenance>().Any(info => info.path == path));
                ChartFile current = entry.Chart;
                Assert.AreEqual(hasDestination ? 0 : 100, current.WAVHealth);
                Assert.AreEqual(hasDestination ? 0 : 100, row.WAVHealth);
                Assert.AreEqual(1, current.ResourceHealthMaintenanceSnapshot.WavFilesDefined, "再調査後の配置評価にも新しい参照集合を使います。");
                Assert.AreEqual(hasDestination, row.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
                Assert.IsFalse(current.Warnings.Any(warning => warning.Category == ChartWarningCategory.Lr2Compatibility));
                Assert.IsFalse(row.Chart.Warnings.Any(warning => warning.Category == ChartWarningCategory.Lr2Compatibility));
                Assert.AreEqual("big5", current.EncodingName);
                Assert.AreEqual(encodingFixed, current.ResourceHealthMaintenanceSnapshot.EncodingFixed);
                Assert.AreEqual(before.RawTitle, current.RawTitle, "資源だけの再調査は保留のメタデータを再復号しません。");
                Assert.AreSame(original, entry.GetOriginalResourceHealth());
                Assert.AreEqual(0, original.GetWavHealth());
                Assert.AreEqual(before.InstallDestination, current.InstallDestination);
                CollectionAssert.AreEqual(before.InstallDestinationSuggestions.ToArray(), current.InstallDestinationSuggestions.ToArray());
                Assert.AreSame(unrelatedBefore.ResourceHealthMaintenanceSnapshot, unrelated.Chart.ResourceHealthMaintenanceSnapshot);
                Assert.AreEqual(unrelatedBefore.WAVHealth, unrelated.Chart.WAVHealth);
                CollectionAssert.AreEqual(unrelatedBefore.Warnings.ToArray(), unrelated.Chart.Warnings.ToArray());
                Assert.AreEqual(2, library.ChartPackagesPending.Count);
                CollectionAssert.AreEquivalent(new[] { path, unrelatedPath }, read.Table<LR2SongDBExtended.install>().Select(item => item.path).ToArray());
                Assert.AreSame(entry, package.ChartEntries.Single());
                Assert.AreEqual(0, library.ChartPackagesInstalled.Count);
                Assert.IsNull(current.Token);
                Assert.AreEqual(includeOwned ? 1 : 0, library.BmsCharts.Count);
                Assert.AreEqual(includeOwned ? 1 : 0, read.Table<LR2SongDB.song>().Count());
                if (includeOwned)
                {
                    Assert.AreEqual(100, library.BmsCharts.Single().WAVHealth);
                    Assert.AreEqual(1, read.Table<LR2SongDBExtended.maintenance>().Single(info => info.path == ownedPath).wav_files_existing);
                    if (nonCp932)
                    {
                        Assert.AreEqual(title, library.BmsCharts.Single().RawTitle);
                        Assert.AreEqual(title, read.Table<LR2SongDB.song>().Single().title);
                    }
                }
            }
            finally { library.RequestShutdown("pending-resource-rescan-test"); }
        });
    }

    /// <summary>同じ長さの音声参照だけを書き換え、入力元の保存値が同値でも候補先の不足を既存行へ反映します。DB書込みを拒否するfixtureで同値書込みの抑止も観測し、所持版・文字コード・元配置・所属を保持します。</summary>
    [TestMethod]
    public async Task RescanAsync_WhenOnlyResourceReferencesChange_ReevaluatesPendingDestinationWithoutWritingSameValues()
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath)!;
            string source = Path.Combine(root, "Source");
            string destination = Path.Combine(root, "Destination");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            string path = Path.Combine(source, "pending.bms");
            string beforeText = "#TITLE rescan\n#WAV01 old.wav\n#00111:01\n";
            string afterText = beforeText.Replace("old.wav", "new.wav", StringComparison.Ordinal);
            Assert.AreEqual(beforeText.Length, afterText.Length);
            File.WriteAllText(path, beforeText);
            File.WriteAllText(Path.Combine(source, "old.wav"), "audio");
            File.WriteAllText(Path.Combine(destination, "old.wav"), "audio");
            var entry = PackageChartEntry.FromPath(path);
            BmsLibraryPackageInstallService.InitializePendingResourceHealth(entry);
            ResourceHealthMaintenanceSnapshot original = entry.GetOriginalResourceHealth();
            ResourceHealthMaintenanceSnapshot sourceInfo = entry.Chart.ResourceHealthMaintenanceSnapshot with
            { Encoding = "utf-8", EncodingFixed = false };
            entry.ApplyCurrentChart(ChartFileProjection.WithMaintenance(entry.Chart, sourceInfo));
            entry.ReplaceResourceHealthProjection(sourceInfo, BmsLibraryMaintenanceService.BuildResourceHealthWarnings(sourceInfo), entry.ResourcePlacement);
            var package = ChartPackage.FromChartEntries([entry]);
            package.path = path;
            var cache = new DirectoryResourceLookupCache();
            cache.AddDir(destination, ["old.wav"]);
            entry.ApplyCurrentChart(entry.Chart with { InstallDestinationSuggestions = [destination] });
            entry.ApplyInstallDestinationMetadata(destination, "配置先", "作者");
            BmsLibraryPackageInstallService.RefreshPendingResourceHealth([entry], package, cache);
            ChartFile before = entry.Chart;
            Assert.AreEqual(100, before.WAVHealth);
            Assert.AreEqual("old.wav", before.Resources.Single().RawPath);
            LibraryChartRow row = new MainChartRowProjectionOwner().CreatePackageRow(null, entry);
            Assert.AreEqual(100, row.WAVHealth);
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(),
                new FileDbReportRecordingDialogs(), new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false })
            { BmsCharts = [], BmsonCharts = [], ChartPackagesPending = [package] };
            LibraryResourceIndexTestSupport.GetOwner(library).Replace(new LibraryResourceIndex().DeriveWithDirectoryLookupCache(cache));
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath);
            gateway.UpsertMaintenanceInfos([sourceInfo]);
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, db =>
            {
                db.CreateTable<LR2SongDBExtended.install>();
                db.InsertOrReplace(package, typeof(LR2SongDBExtended.install));
                RejectPendingWrites(db, path);
            });
            Assert.IsTrue(ChartResourceHealthRequest.TryCreate([new ChartOperationTarget(before, null,
                ChartOperationSourceScope.PendingPackage, false, true, false,
                ChartOperationCapabilities.RunResourceHealthCheck, entry)], out ChartResourceHealthRequest request));
            ChartMaintenanceWorkflowOwner owner = CreateRescanOwner(library);
            int catalogRevision = library.CatalogRevision;
            try
            {
                File.WriteAllText(path, afterText);
                File.WriteAllText(Path.Combine(source, "new.wav"), "audio");
                SelectedChartResourceHealthWorkflowResult result = await owner.RequestSelectedAsync(request);
                Assert.IsTrue(result.Succeeded, result.Failure?.ToString());
                using LR2SongDBExtended read = gateway.OpenSongDbReadOnly();
                ResourceHealthMaintenanceSnapshot saved = MaintenanceStorageMapping.ToCommon(read.Table<LR2SongDBExtended.maintenance>().Single());
                Assert.AreEqual(sourceInfo, saved, "入力元の健康度・LR2診断・文字コードは同値であり、書き直しません。");
                Assert.AreEqual(1, saved.WavFilesDefined);
                Assert.AreEqual(1, saved.WavFilesExisting);
                ChartFile current = entry.Chart;
                Assert.AreEqual("new.wav", current.Resources.Single().RawPath);
                Assert.AreEqual(0, current.WAVHealth);
                Assert.AreEqual(0, row.WAVHealth);
                Assert.IsTrue(row.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
                Assert.AreEqual("utf-8", current.EncodingName);
                Assert.IsFalse(current.ResourceHealthMaintenanceSnapshot.EncodingFixed);
                Assert.AreEqual(before.InstallDestination, current.InstallDestination);
                CollectionAssert.AreEqual(before.InstallDestinationSuggestions.ToArray(), current.InstallDestinationSuggestions.ToArray());
                Assert.AreSame(original, entry.GetOriginalResourceHealth());
                Assert.AreEqual(100, original.GetWavHealth());
                Assert.AreEqual(catalogRevision, library.CatalogRevision);
                Assert.AreSame(entry, package.ChartEntries.Single());
                Assert.AreSame(package, library.ChartPackagesPending.Single());
                Assert.AreEqual(path, read.Table<LR2SongDBExtended.install>().Single().path);
                Assert.AreEqual(0, library.ChartPackagesInstalled.Count);
                Assert.IsNull(current.Token);
                Assert.AreEqual(0, library.BmsCharts.Count);
                Assert.AreEqual(0, read.Table<LR2SongDB.song>().Count());
            }
            finally { library.RequestShutdown("pending-resource-reference-rescan-test"); }
        });
    }

    /// <summary>入力元の既存行・今回検査・配置表示を独立させ、削除・追加・同値・未登録・別hashを実再調査で確認します。全条件で保留pathのINSERT/UPDATE拒否と読取り専用接続からの既存行不変を観測し、非選択の所持索引をTryGetから先に観測して同じsnapshotの維持を保証します。</summary>
    [TestMethod]
    [DataRow("same", 1, 0, 0, true)]
    [DataRow("same", 0, 1, 1, false)]
    [DataRow("same", 0, 1, 0, true)]
    [DataRow("absent", 1, 1, 1, true)]
    [DataRow("different", 1, 1, 1, true)]
    public async Task RescanAsync_KeepsStoredRowsUntouchedAndOwnedIndex(string storedState, int storedExisting, int destinationExisting, int sourceExisting, bool initialSourceExists)
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath)!;
            string source = Path.Combine(root, "Source");
            string destination = Path.Combine(root, "Destination");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            string path = Path.Combine(source, "pending.bms");
            string unrelatedPath = Path.Combine(source, "unselected.bms");
            string backgroundPath = Path.Combine(root, "background.bms");
            string audioPath = Path.Combine(source, "tone.wav");
            File.WriteAllText(path, "#TITLE pending\n#WAV01 tone.wav\n#00111:01\n");
            File.WriteAllText(unrelatedPath, "#TITLE unrelated\n#WAV01 untouched.wav\n#00111:01\n");
            File.WriteAllText(backgroundPath, "#TITLE background\n#WAV01 background.wav\n#00111:01\n");
            if (initialSourceExists) { File.WriteAllText(audioPath, "audio"); }
            if (destinationExisting == 1) { File.WriteAllText(Path.Combine(destination, "tone.wav"), "audio"); }
            var entry = PackageChartEntry.FromPath(path);
            var unrelated = PackageChartEntry.FromPath(unrelatedPath);
            var backgroundEntry = PackageChartEntry.FromPath(backgroundPath);
            BmsLibraryPackageInstallService.InitializePendingResourceHealth(entry);
            BmsLibraryPackageInstallService.InitializePendingResourceHealth(unrelated);
            BmsLibraryPackageInstallService.InitializePendingResourceHealth(backgroundEntry);
            ResourceHealthMaintenanceSnapshot original = entry.GetOriginalResourceHealth();
            Assert.AreEqual(1, original.WavFilesDefined);
            Assert.AreEqual(initialSourceExists ? 1 : 0, original.WavFilesExisting);
            ChartFile unrelatedBefore = unrelated.Chart;
            ResourceHealthMaintenanceSnapshot marked = entry.Chart.ResourceHealthMaintenanceSnapshot with { Encoding = "utf-8", EncodingFixed = false };
            entry.ApplyCurrentChart(ChartFileProjection.WithMaintenance(entry.Chart, marked));
            entry.ReplaceResourceHealthProjection(marked, BmsLibraryMaintenanceService.BuildResourceHealthWarnings(marked), entry.ResourcePlacement);
            var package = ChartPackage.FromChartEntries([entry]);
            package.path = path;
            var unrelatedPackage = ChartPackage.FromChartEntries([unrelated]);
            unrelatedPackage.path = unrelatedPath;
            var cache = new DirectoryResourceLookupCache();
            cache.AddDir(destination, destinationExisting == 1 ? ["tone.wav"] : []);
            entry.ApplyCurrentChart(entry.Chart with { InstallDestinationSuggestions = [destination] });
            entry.ApplyInstallDestinationMetadata(destination, "配置先", "作者");
            BmsLibraryPackageInstallService.RefreshPendingResourceHealth([entry], package, cache);
            ChartFile before = entry.Chart;
            Assert.AreEqual(1, before.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
            Assert.AreEqual(destinationExisting, before.ResourceHealthMaintenanceSnapshot.WavFilesExisting);
            LibraryChartRow row = new MainChartRowProjectionOwner().CreatePackageRow(null, entry);
            Assert.AreEqual(destinationExisting * 100, row.WAVHealth);
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(),
                new FileDbReportRecordingDialogs(), new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false })
            { BmsCharts = [backgroundEntry.Chart], BmsonCharts = [], ChartPackagesPending = [package, unrelatedPackage] };
            LibraryResourceIndexTestSupport.GetOwner(library).Replace(new LibraryResourceIndex().DeriveWithDirectoryLookupCache(cache));
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath);
            gateway.UpsertSongs(library.BmsCharts);
            var savedBefore = new ResourceHealthMaintenanceSnapshot
            {
                Path = path,
                Hash = storedState == "different" ? new string('f', 32) : before.Md5.ToUpperInvariant(),
                Encoding = "utf-8",
                EncodingFixed = false,
                WavFilesDefined = 1,
                WavFilesExisting = storedExisting,
                BgaFilesDefined = 0,
                BgaFilesExisting = 0,
                MovieFilesDefined = 0,
                MovieFilesExisting = 0,
                StagefileDefined = false,
                BannerDefined = false,
                BackbmpDefined = false,
                Lr2WarningFlags = 0,
                Lr2ResourceMaxRelativeCp932Bytes = 8,
                Lr2ResourceHasParentTraversal = false,
                Origin = MaintenanceInfoOrigin.Calculated
            };
            if (storedState != "absent") { gateway.UpsertMaintenanceInfos([savedBefore]); }
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, db =>
            {
                db.CreateTable<LR2SongDBExtended.install>();
                db.InsertOrReplace(package, typeof(LR2SongDBExtended.install));
                db.InsertOrReplace(unrelatedPackage, typeof(LR2SongDBExtended.install));
                RejectPendingWrites(db, path);
            });
            Assert.IsTrue(ChartResourceHealthRequest.TryCreate([new ChartOperationTarget(before, null,
                ChartOperationSourceScope.PendingPackage, false, true, false,
                ChartOperationCapabilities.RunResourceHealthCheck, entry)], out ChartResourceHealthRequest request));
            ChartMaintenanceWorkflowOwner owner = CreateRescanOwner(library);
            try
            {
                EnsureCurrentResourceHealthIndex(library);
                ResourceHealthIndexSnapshot indexBefore = library.TryGetCurrentResourceHealthIndexSnapshotForView();
                Assert.AreNotSame(ResourceHealthIndexSnapshot.Empty, indexBefore);
                Assert.AreEqual(1, indexBefore.TargetCount);
                ChartFile backgroundBefore = library.BmsCharts.Single();
                ResourceHealthWarningProjection backgroundProjection = indexBefore.GetProjection(backgroundBefore.Kind, backgroundBefore.Path, backgroundBefore.Md5);
                Assert.IsTrue(backgroundProjection.HasIssues);
                int catalogRevision = library.CatalogRevision;
                if (sourceExisting == 1) { File.WriteAllText(audioPath, "audio"); }
                else { File.Delete(audioPath); }
                SelectedChartResourceHealthWorkflowResult result = await owner.RequestSelectedAsync(request);
                Assert.IsTrue(result.Succeeded, result.Failure?.ToString());
                ResourceHealthIndexSnapshot indexAfter = library.TryGetCurrentResourceHealthIndexSnapshotForView();
                Assert.AreSame(indexBefore, indexAfter, "再構築しない取得で、保留だけの更新後も既存の所持索引を維持します。");
                Assert.AreSame(indexBefore, library.GetResourceHealthIndexSnapshotForView("pending_source_comparison_test"));
                Assert.AreEqual(1, indexAfter.TargetCount);
                Assert.AreSame(backgroundProjection, indexAfter.GetProjection(backgroundBefore.Kind, backgroundBefore.Path, backgroundBefore.Md5));
                Assert.AreEqual(catalogRevision, library.CatalogRevision);
                using LR2SongDBExtended read = gateway.OpenSongDbReadOnly();
                LR2SongDBExtended.maintenance? saved = read.Table<LR2SongDBExtended.maintenance>().SingleOrDefault(info => info.path == path);
                Assert.AreEqual(storedState == "absent" ? null : savedBefore, saved == null ? null : MaintenanceStorageMapping.ToCommon(saved),
                    "入力元の増減・同値にかかわらず、保留の既存行を更新せず未登録行も作りません。");
                ChartFile current = entry.Chart;
                Assert.AreEqual(1, current.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
                Assert.AreEqual(destinationExisting, current.ResourceHealthMaintenanceSnapshot.WavFilesExisting);
                Assert.AreEqual(destinationExisting * 100, current.WAVHealth);
                Assert.AreEqual(destinationExisting * 100, row.WAVHealth);
                Assert.AreEqual(destinationExisting == 0, row.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
                Assert.AreEqual("utf-8", current.EncodingName);
                Assert.IsFalse(current.ResourceHealthMaintenanceSnapshot.EncodingFixed);
                Assert.AreSame(original, entry.GetOriginalResourceHealth());
                Assert.AreEqual(initialSourceExists ? 1 : 0, original.WavFilesExisting);
                Assert.AreEqual(before.InstallDestination, current.InstallDestination);
                CollectionAssert.AreEqual(before.InstallDestinationSuggestions.ToArray(), current.InstallDestinationSuggestions.ToArray());
                Assert.AreSame(unrelatedBefore.ResourceHealthMaintenanceSnapshot, unrelated.Chart.ResourceHealthMaintenanceSnapshot);
                CollectionAssert.AreEqual(unrelatedBefore.Warnings.ToArray(), unrelated.Chart.Warnings.ToArray());
                Assert.AreSame(backgroundBefore.ResourceHealthMaintenanceSnapshot, library.BmsCharts.Single().ResourceHealthMaintenanceSnapshot);
                CollectionAssert.AreEqual(backgroundBefore.Warnings.ToArray(), library.BmsCharts.Single().Warnings.ToArray());
                Assert.AreSame(entry, package.ChartEntries.Single());
                Assert.AreEqual(2, library.ChartPackagesPending.Count);
                CollectionAssert.AreEquivalent(new[] { path, unrelatedPath }, read.Table<LR2SongDBExtended.install>().Select(item => item.path).ToArray());
                Assert.AreEqual(0, library.ChartPackagesInstalled.Count);
                Assert.IsNull(current.Token);
                Assert.AreEqual(1, library.BmsCharts.Count);
                Assert.AreEqual(backgroundPath, read.Table<LR2SongDB.song>().Single().path);
            }
            finally { library.RequestShutdown("pending-source-comparison-rescan-test"); }
        });
    }

    /// <summary>子階層譜面の再調査で入力元の音源削除を評価してもDBへ保存せず、初回に捕捉した同梱音源は最終相対配置で既存行へ反映します。packageなしの再評価でも相対位置・同梱完全性・先頭候補・元配置を維持します。</summary>
    [TestMethod]
    public async Task RescanAsync_NestedPendingChartKeepsCapturedBundledPlacement()
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath)!;
            string source = Path.Combine(root, "Source");
            string sourceSub = Path.Combine(source, "sub");
            string destination = Path.Combine(root, "Destination");
            Directory.CreateDirectory(sourceSub);
            Directory.CreateDirectory(destination);
            string path = Path.Combine(sourceSub, "chart.bms");
            string audioPath = Path.Combine(sourceSub, "tone.wav");
            File.WriteAllText(path, "#TITLE nested\n#WAV01 tone.wav\n#00111:01\n");
            File.WriteAllText(audioPath, "audio");
            var entry = PackageChartEntry.FromPath(path);
            BmsLibraryPackageInstallService.InitializePendingResourceHealth(entry);
            ResourceHealthMaintenanceSnapshot original = entry.GetOriginalResourceHealth();
            Assert.AreEqual(1, original.WavFilesDefined);
            Assert.AreEqual(1, original.WavFilesExisting);
            ResourceHealthMaintenanceSnapshot marked = entry.Chart.ResourceHealthMaintenanceSnapshot with { Encoding = "utf-8", EncodingFixed = false };
            entry.ApplyCurrentChart(ChartFileProjection.WithMaintenance(entry.Chart, marked));
            entry.ReplaceResourceHealthProjection(marked, BmsLibraryMaintenanceService.BuildResourceHealthWarnings(marked), entry.ResourcePlacement);
            var package = ChartPackage.FromChartEntries([entry]);
            package.path = source;
            var cache = new DirectoryResourceLookupCache();
            cache.AddDir(destination, []);
            entry.ApplyCurrentChart(entry.Chart with { InstallDestinationSuggestions = [destination] });
            BmsLibraryPackageInstallService.RefreshPendingResourceHealth([entry], package, cache);
            ChartResourcePlacement placementBefore = entry.ResourcePlacement;
            Assert.AreEqual(ChartResourcePlacementBasis.FirstCandidate, placementBefore.Basis);
            Assert.AreEqual("sub", placementBefore.RelativeDirectory);
            Assert.AreEqual(Path.Combine(destination, "sub"), placementBefore.Directory);
            Assert.IsNotNull(placementBefore.BundledResources);
            Assert.IsTrue(placementBefore.BundledResourcesComplete);
            ChartFile before = entry.Chart;
            Assert.AreEqual(100, before.WAVHealth);
            LibraryChartRow row = new MainChartRowProjectionOwner().CreatePackageRow(null, entry);
            Assert.AreEqual(100, row.WAVHealth);
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(),
                new FileDbReportRecordingDialogs(), new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false })
            { BmsCharts = [], BmsonCharts = [], ChartPackagesPending = [package] };
            LibraryResourceIndexTestSupport.GetOwner(library).Replace(new LibraryResourceIndex().DeriveWithDirectoryLookupCache(cache));
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath);
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, db =>
            {
                db.CreateTable<LR2SongDBExtended.install>();
                db.InsertOrReplace(package, typeof(LR2SongDBExtended.install));
                RejectPendingWrites(db, path);
            });
            Assert.IsTrue(ChartResourceHealthRequest.TryCreate([new ChartOperationTarget(before, null,
                ChartOperationSourceScope.PendingPackage, false, true, false,
                ChartOperationCapabilities.RunResourceHealthCheck, entry)], out ChartResourceHealthRequest request));
            ChartMaintenanceWorkflowOwner owner = CreateRescanOwner(library);
            try
            {
                File.Delete(audioPath);
                SelectedChartResourceHealthWorkflowResult result = await owner.RequestSelectedAsync(request);
                Assert.IsTrue(result.Succeeded, result.Failure?.ToString());
                using LR2SongDBExtended read = gateway.OpenSongDbReadOnly();
                Assert.IsFalse(read.Table<LR2SongDBExtended.maintenance>().Any(info => info.path == path));
                Assert.AreEqual(1, entry.Chart.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
                Assert.AreEqual(1, entry.Chart.ResourceHealthMaintenanceSnapshot.WavFilesExisting);
                Assert.AreEqual(100, entry.Chart.WAVHealth);
                Assert.AreEqual(100, row.WAVHealth);
                Assert.IsFalse(row.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
                Assert.AreEqual("utf-8", entry.Chart.EncodingName);
                Assert.IsFalse(entry.Chart.ResourceHealthMaintenanceSnapshot.EncodingFixed);
                Assert.AreEqual(Path.Combine(destination, "sub"), entry.ResourcePlacement.Directory);
                Assert.AreEqual(placementBefore.RelativeDirectory, entry.ResourcePlacement.RelativeDirectory);
                Assert.AreEqual(placementBefore.Basis, entry.ResourcePlacement.Basis);
                Assert.AreSame(placementBefore.BundledResources, entry.ResourcePlacement.BundledResources);
                Assert.AreEqual(placementBefore.BundledResourcesComplete, entry.ResourcePlacement.BundledResourcesComplete);
                Assert.AreSame(original, entry.GetOriginalResourceHealth());
                Assert.AreEqual(1, original.WavFilesExisting);
                Assert.AreEqual(before.InstallDestination, entry.Chart.InstallDestination);
                CollectionAssert.AreEqual(new[] { destination }, entry.Chart.InstallDestinationSuggestions.ToArray());
                Assert.AreSame(entry, package.ChartEntries.Single());
                Assert.AreSame(package, library.ChartPackagesPending.Single());
                Assert.AreEqual(source, read.Table<LR2SongDBExtended.install>().Single().path);
                Assert.AreEqual(0, library.ChartPackagesInstalled.Count);
                Assert.IsNull(entry.Chart.Token);
                Assert.AreEqual(0, library.BmsCharts.Count);
                Assert.AreEqual(0, read.Table<LR2SongDB.song>().Count());
            }
            finally { library.RequestShutdown("nested-pending-resource-rescan-test"); }
        });
    }

    /// <summary>選択の再スキャンの共有所有者を、実モデルへ接続して作ります。ライブラリへ接続済みで、確認は不要です。</summary>
    private static ChartMaintenanceWorkflowOwner CreateRescanOwner(
        BMSLibrary library,
        IUiDialogService? dialogs = null,
        SelectedMaintenanceRescanExecutor? executeSelected = null)
    {
        var owner = new ChartMaintenanceWorkflowOwner(
            (current, progress, token, capability, readFailures) => current.RescanAllOwnedChartMaintenance(progress, token, capability, readFailures),
            action => Task.Run(action),
            action => action(),
            dialogs: dialogs ?? new RecordingDialogService(),
            executeSelected: executeSelected);
        owner.AttachLibrary(library);
        return owner;
    }

    /// <summary>保留pathだけの同値を含む書込みを拒否し、混在する所持の保存は妨げません。</summary>
    private static void RejectPendingWrites(LR2SongDBExtended db, string path)
    {
        string sqlPath = path.Replace("'", "''", System.StringComparison.Ordinal);
        db.Execute($"CREATE TRIGGER reject_pending_maintenance_insert BEFORE INSERT ON maintenance WHEN NEW.path = '{sqlPath}' BEGIN SELECT RAISE(ABORT, 'unexpected pending maintenance insert'); END;");
        db.Execute($"CREATE TRIGGER reject_pending_maintenance_update BEFORE UPDATE ON maintenance WHEN NEW.path = '{sqlPath}' BEGIN SELECT RAISE(ABORT, 'unexpected pending maintenance update'); END;");
        db.Execute($"CREATE TRIGGER reject_pending_song_insert BEFORE INSERT ON song WHEN NEW.path = '{sqlPath}' BEGIN SELECT RAISE(ABORT, 'unexpected pending song insert'); END;");
        db.Execute($"CREATE TRIGGER reject_pending_song_update BEFORE UPDATE ON song WHEN NEW.path = '{sqlPath}' BEGIN SELECT RAISE(ABORT, 'unexpected pending song update'); END;");
    }

}
