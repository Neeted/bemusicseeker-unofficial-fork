using System.IO;
using System.Reflection;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Components.MaintenanceRescanWorkflowOwnerTestSupport;
using static BeMusicSeeker.TestSupport.Components.OwnedChartCollectionTestSupport;

namespace BeMusicSeeker.Tests;

/// <summary>
/// 文字コードの指定・修正済みマーク・再判定を、実所有者から実ライブラリ・実SQLiteまで通して確認します。
/// 保存する値と保存の条件、保留項目への反映、受付の使用中、所持の保存失敗での不変性、DBが利用できない保留だけの操作を扱います。
/// </summary>
[TestClass]
[TestCategory("Windows.Library")]
public sealed class ChartEncodingWorkflowRealStoreTests
{
    private readonly ApplicationDatabaseScope databaseScope = new();

    private static ChartMaintenanceWorkflowOwner CreateOwner(BMSLibrary library, AcceptedDialogService dialogs)
    {
        var owner = new ChartMaintenanceWorkflowOwner(
            (current, progress, token, capability, readFailures) => current.RescanAllOwnedChartMaintenance(progress, token, capability, readFailures),
            action => Task.Run(action), action => action(), dialogs: dialogs);
        owner.AttachLibrary(library);
        return owner;
    }

    /// <summary>
    /// モデルの書込み窓口が公開する失敗記録（LR2同期の状態の段階表示とログの入力）を集めます。
    /// 本番の購読者はモデルの内部で接続されるため、同じイベントを非公開のフィールドから購読します。
    /// </summary>
    private static List<CatalogWriteFailureFact> CaptureCatalogWriteFailures(BMSLibrary library)
    {
        var facts = new List<CatalogWriteFailureFact>();
        var catalogMutationOwner = (CatalogMutationOwner)typeof(BMSLibrary)
            .GetField("catalogMutationOwner", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(library)!;
        catalogMutationOwner.CatalogWriteFailurePublished += (_, fact) => { lock (facts) { facts.Add(fact); } };
        return facts;
    }

    /// <summary>所持の保存失敗で、文字コード操作の失敗記録が一回だけ、従来の段階名で公開されたことを確かめます。</summary>
    private static void AssertSingleEncodingWriteFailure(List<CatalogWriteFailureFact> facts)
    {
        lock (facts)
        {
            Assert.AreEqual(1, facts.Count, "文字コード操作の保存失敗では、失敗記録を一回だけ公開する。");
            Assert.AreEqual("lr2_song_db_encoding_upsert_failed", facts[0].Stage);
            Assert.AreEqual("lr2_song_db_encoding_upsert_failed", facts[0].LogReason);
        }
    }

    /// <summary>同じ譜面ファイルを新規解析（導入・走査と同じ区分）で評価した現在値を返します。再判定の期待値の基準で、再判定の結果から作りません。</summary>
    private static ChartFile NewAnalysisBaseline(string path)
    {
        ChartFile parsed = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path)) with { Token = new OwnedChartToken() };
        MaintenanceWorkflowResult result = new BmsLibraryMaintenanceService().UpdateMaintenanceInfo(
            [parsed], MaintenanceEvaluationKind.NewAnalysis,
            request => new CatalogMaintenanceWriteReceipt(true, request.MaintenanceInfos.Count, request.SongMetadataUpdates.Count, 0, 0));
        return result.ChangedCharts.Single();
    }

    /// <summary>最新詳細をhydrateしたDB起動状態から同じ文字コードを明示再指定し、生メタデータとmtimeだけの保存、他のsong全列・背景行の保持を本番owner・store・SQLiteで確認します。</summary>
    [TestMethod]
    public async Task Assign_AfterDbLoadPreservesUnchangedSongColumns()
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            using var fixture = new MaintenanceMetadataSongFixture(databaseScope, songDbPath);
            TestBmsLibrary library = fixture.Library;
            var target = new ChartOperationTarget(fixture.Chart, null, ChartOperationSourceScope.Library,
                true, false, false, ChartOperationCapabilities.RunBmsEncodingFix);
            AcceptedDialogService dialogs = new();
            ChartMaintenanceWorkflowOwner owner = CreateOwner(library, dialogs);
            SelectedChartResourceHealthWorkflowResult result = await owner.RequestEncodingAsync(new SelectedChartEncodingRequest([target], "utf-8"));
            Assert.IsTrue(result.Succeeded, result.Failure?.ToString());
            fixture.AssertSaved();
        });
    }

    /// <summary>実ownerから本番adapter・モデル・DBへ同じLを渡します。資源だけが変わるBig5でも保存・現在値・健康度索引を更新し、余分なsong更新をせず、Busyと公開終端を守ります。</summary>
    /// <remarks>
    /// ライブラリの公開の時点は、worker上の保存と同期して観測できません。そのため公開終端は、所有者の完了の公開が一回であることと、
    /// 結果を受け取った時点でLが解放済みであることで確認します。
    /// </remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Assign_RealStorePersistsEncodingAndFixedMarkUnderSameAdmission(bool resourcesOnly)
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            string path = Path.Combine(Path.GetDirectoryName(songDbPath)!, "encoding.bms");
            string requestedEncoding = resourcesOnly ? "big5" : "utf-8";
            File.WriteAllText(path, "#TITLE encoding\n" + (resourcesOnly ? "#WAV01 中文.wav\n#00111:01\n" : string.Empty), System.Text.Encoding.GetEncoding(requestedEncoding));
            if (resourcesOnly) { File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(path)!, "中文.ogg"), []); }
            ChartFile parsed = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path));
            ResourceHealthMaintenanceSnapshot initial = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(parsed) with { Encoding = "shift_jis" };
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(),
                new FileDbReportRecordingDialogs(), new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false })
            { BmsCharts = [ChartFileProjection.WithMaintenance(parsed, initial)], BmsonCharts = [] };
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath);
            gateway.UpsertSongs(library.BmsCharts);
            ChartFile chart = library.BmsCharts.Single();
            ResourceHealthIndexSnapshot beforeIndex = library.GetResourceHealthIndexSnapshotForView("encoding-before");
            Assert.AreEqual(resourcesOnly, beforeIndex.GetProjection(chart).HasIssues);
            if (resourcesOnly)
            {
                BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, db =>
                {
                    db.Execute("CREATE TRIGGER reject_encoding_only_song_update BEFORE UPDATE ON song BEGIN SELECT RAISE(ABORT, 'unexpected song update'); END;");
                    db.Execute("CREATE TRIGGER reject_encoding_only_song_insert BEFORE INSERT ON song BEGIN SELECT RAISE(ABORT, 'unexpected song insert'); END;");
                });
            }
            var target = new ChartOperationTarget(chart, null, ChartOperationSourceScope.Library,
                true, false, false, ChartOperationCapabilities.RunBmsEncodingFix);
            AcceptedDialogService dialogs = new();
            ChartMaintenanceWorkflowOwner owner = CreateOwner(library, dialogs);
            int published = 0;
            owner.CompletionPublished += _ => published++;
            try
            {
                Assert.IsTrue(library.OperationAdmission.TryEnter(out IDisposable busy));
                using (busy)
                {
                    SelectedChartResourceHealthWorkflowResult rejected = await owner.RequestEncodingAsync(new SelectedChartEncodingRequest([target], requestedEncoding));
                    Assert.IsFalse(rejected.Succeeded);
                    Assert.IsTrue(rejected.Busy);
                    Assert.IsNull(rejected.Failure, "使用中の拒否を汎用の失敗にしません。");
                    using LR2SongDBExtended read = gateway.OpenSongDbReadOnly();
                    Assert.IsFalse(read.Table<LR2SongDBExtended.maintenance>().Any(row => row.path == path));
                }
                Assert.IsTrue((await owner.RequestEncodingAsync(new SelectedChartEncodingRequest([target], requestedEncoding))).Succeeded);
                using (LR2SongDBExtended read = gateway.OpenSongDbReadOnly())
                {
                    LR2SongDBExtended.maintenance row = read.Table<LR2SongDBExtended.maintenance>().Single(row => row.path == path);
                    Assert.AreEqual(requestedEncoding, row.encoding);
                    Assert.AreEqual(resourcesOnly ? 1 : 0, MaintenanceStorageMapping.ToCommon(row).WavFilesExisting);
                    Assert.IsTrue(row.is_encoding_fixed);
                }
                ChartFile current = library.BmsCharts.Single();
                Assert.AreEqual("encoding", current.RawTitle);
                Assert.AreEqual(chart.Md5, current.Md5);
                Assert.AreEqual(chart.Sha256, current.Sha256);
                Assert.AreEqual(resourcesOnly ? 100 : (int?)null, current.WAVHealth);
                Assert.IsNull(current.Resources);
                Assert.IsFalse(library.GetResourceHealthIndexSnapshotForView("encoding-after").GetProjection(current).HasIssues);
                Assert.AreEqual(1, published, "所有者の完了の公開は一回で、結果を受け取った時点でLは解放済みです。");
                Assert.IsFalse(library.OperationAdmission.IsActive);
            }
            finally { library.RequestShutdown("encoding-entry-test"); }

        });
    }

    /// <summary>保留だけ・所持混在でBig5の明示再復号と現指定の確定を実ownerからSQLiteまで確認します。保留pathのINSERT/UPDATE拒否で同値を含む無書込みと既存sentinel不変を観測し、現在項目・既存表示行・推定入力・配置・所属を確認します。所持保存失敗では両方の現在値とDBを保持し、成功公開を行わず、失敗記録を従来の段階名 lr2_song_db_encoding_upsert_failed で一回だけ公開します（LR2同期の状態の段階表示の入力）。失敗記録の公開漏れ・二重公開と、成功時の誤った公開を検出します。</summary>
    [TestMethod]
    [DataRow(true, false, "existing", false)]
    [DataRow(false, false, "absent", false)]
    [DataRow(true, true, "different_hash", false)]
    [DataRow(false, true, "existing", false)]
    [DataRow(true, false, "absent", false)]
    [DataRow(false, false, "different_hash", false)]
    [DataRow(true, true, "existing", true)]
    public async Task Assign_RealStoreUpdatesSelectedPendingEntriesWithoutChangingPlacement(bool decode, bool includeOwned, string storedState, bool ownedSaveFails)
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath)!;
            string source = Path.Combine(root, "Pending");
            string destination = Path.Combine(root, "Destination");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            const string title = "繁體中文譜面 title";
            const string artist = "作曲者 artist";
            string pendingPath = Path.Combine(source, "pending.bms");
            File.WriteAllText(pendingPath, "#TITLE " + title + "\n#ARTIST " + artist + "\n#WAV01 tone.wav\n#00111:01\n", System.Text.Encoding.GetEncoding("big5"));
            ChartFile parsed = BmsChartFileParser.ApplyEncoding(ChartFileContentReader.ReadSnapshot(pendingPath),
                PackageChartEntry.FromPath(pendingPath).Chart, "big5");
            ResourceHealthMaintenanceSnapshot initial = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(parsed) with
            { Encoding = decode ? "utf-8" : "big5", EncodingFixed = false };
            ChartFile pending = ChartFileProjection.WithMaintenance(parsed, initial);
            if (decode) { pending = pending with { Title = "before", RawTitle = "before" }; }
            var entry = PackageChartEntry.FromChart(pending);
            BmsLibraryPackageInstallService.InitializePendingResourceHealth(entry);
            ResourceHealthMaintenanceSnapshot original = entry.GetOriginalResourceHealth();
            Assert.AreEqual(0, original.GetWavHealth());
            var package = ChartPackage.FromChartEntries([entry]);
            package.path = pendingPath;
            entry.ApplyCurrentChart(entry.Chart with { InstallDestinationSuggestions = [destination] });
            entry.ApplyInstallDestinationMetadata(destination, "配置先", "配置先作者");
            var cache = new DirectoryResourceLookupCache();
            cache.AddDir(destination, ["tone.wav"]);
            BmsLibraryPackageInstallService.RefreshPendingResourceHealth([entry], package, cache);
            ResourceHealthMaintenanceSnapshot currentHealth = entry.Chart.ResourceHealthMaintenanceSnapshot with
            { Encoding = decode ? "utf-8" : "big5", EncodingFixed = false };
            entry.ApplyCurrentChart(ChartFileProjection.WithMaintenance(entry.Chart, currentHealth));
            entry.ReplaceResourceHealthProjection(currentHealth, BmsLibraryMaintenanceService.BuildResourceHealthWarnings(currentHealth), entry.ResourcePlacement);
            ChartFile before = entry.Chart;
            Assert.AreEqual(100, before.WAVHealth);
            ChartResourcePlacement placement = entry.ResourcePlacement;
            LibraryChartRow row = new MainChartRowProjectionOwner().CreatePackageRow(null, entry);
            string ownedPath = Path.Combine(root, "owned.bms");
            File.Copy(pendingPath, ownedPath);
            ChartFile owned = ChartFileProjection.WithMaintenance(parsed with { Path = ownedPath }, initial with { Path = ownedPath });
            if (decode) { owned = owned with { Title = "before", RawTitle = "before" }; }
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(),
                new FileDbReportRecordingDialogs(), new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false })
            { BmsCharts = includeOwned ? [owned] : [], BmsonCharts = [], ChartPackagesPending = [package] };
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, db =>
            {
                db.CreateTable<LR2SongDBExtended.install>();
                db.InsertOrReplace(package, typeof(LR2SongDBExtended.install));
            });
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath);
            gateway.UpsertSongs(library.BmsCharts);
            ResourceHealthMaintenanceSnapshot stored = initial with
            {
                Hash = storedState == "different_hash" ? new string('f', 32) : initial.Hash.ToUpperInvariant(),
                WavFilesDefined = 3,
                WavFilesExisting = 1,
                BgaFilesDefined = 2,
                BgaFilesExisting = 0,
                MovieFilesDefined = 5,
                MovieFilesExisting = 4,
                StagefileDefined = true,
                StagefileExisting = false,
                BannerDefined = true,
                BannerExisting = true,
                BackbmpDefined = false,
                BackbmpExisting = null,
                FilesWarningIgnored = true,
                Lr2WarningFlags = (int)Lr2CompatibilityWarningFlags.ResourcePathTooLong,
                Lr2ResourceMaxRelativeCp932Bytes = 300,
                Lr2ResourceHasParentTraversal = true
            };
            if (storedState != "absent") { gateway.UpsertMaintenanceInfos([stored]); }
            ChartFile? ownedBefore = includeOwned ? library.BmsCharts.Single() : null;
            string pendingSqlPath = pendingPath.Replace("'", "''", StringComparison.Ordinal);
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, db =>
            {
                db.Execute($"CREATE TRIGGER reject_pending_maintenance_insert BEFORE INSERT ON maintenance WHEN NEW.path = '{pendingSqlPath}' BEGIN SELECT RAISE(ABORT, 'unexpected pending insert'); END;");
                db.Execute($"CREATE TRIGGER reject_pending_maintenance_update BEFORE UPDATE ON maintenance WHEN NEW.path = '{pendingSqlPath}' BEGIN SELECT RAISE(ABORT, 'unexpected pending update'); END;");
                db.Execute($"CREATE TRIGGER reject_pending_song_insert BEFORE INSERT ON song WHEN NEW.path = '{pendingSqlPath}' BEGIN SELECT RAISE(ABORT, 'unexpected pending song insert'); END;");
                db.Execute($"CREATE TRIGGER reject_pending_song_update BEFORE UPDATE ON song WHEN NEW.path = '{pendingSqlPath}' BEGIN SELECT RAISE(ABORT, 'unexpected pending song update'); END;");
                if (ownedSaveFails)
                {
                    db.Execute("CREATE TRIGGER reject_owned_maintenance_insert BEFORE INSERT ON maintenance BEGIN SELECT RAISE(ABORT, 'owned save failed'); END;");
                }
            });
            var targets = new List<ChartOperationTarget>
            {
                new(before, null, ChartOperationSourceScope.PendingPackage, false, true, false,
                    ChartOperationCapabilities.RunBmsEncodingFix, entry)
            };
            if (includeOwned)
            {
                targets.Add(new(library.BmsCharts.Single(), null, ChartOperationSourceScope.Library, true, false, false,
                    ChartOperationCapabilities.RunBmsEncodingFix));
            }
            AcceptedDialogService dialogs = new();
            ChartMaintenanceWorkflowOwner owner = CreateOwner(library, dialogs);
            int published = 0;
            owner.CompletionPublished += _ => published++;
            List<CatalogWriteFailureFact> writeFailures = CaptureCatalogWriteFailures(library);
            try
            {
                SelectedChartResourceHealthWorkflowResult result = await owner.RequestEncodingAsync(new SelectedChartEncodingRequest(targets, decode ? "big5" : string.Empty));
                using LR2SongDBExtended read = gateway.OpenSongDbReadOnly();
                LR2SongDBExtended.maintenance? saved = read.Table<LR2SongDBExtended.maintenance>().SingleOrDefault(value => value.path == pendingPath);
                Assert.AreEqual(storedState == "absent" ? null : stored, saved == null ? null : MaintenanceStorageMapping.ToCommon(saved),
                    "保留の保存行は新設せず、別内容や同値の既存行も変更しません。");
                if (ownedSaveFails)
                {
                    Assert.IsFalse(result.Succeeded);
                    Assert.AreEqual(before.RawTitle, entry.Chart.RawTitle);
                    Assert.AreEqual(before.RawArtist, entry.Chart.RawArtist);
                    Assert.AreEqual(before.EncodingName, entry.Chart.EncodingName);
                    Assert.IsFalse(entry.Chart.ResourceHealthMaintenanceSnapshot.EncodingFixed);
                    Assert.AreEqual(before.RawTitle, row.Chart.RawTitle);
                    Assert.AreSame(original, entry.GetOriginalResourceHealth());
                    Assert.AreSame(placement, entry.ResourcePlacement);
                    Assert.AreSame(ownedBefore, library.BmsCharts.Single());
                    Assert.IsNotNull(ownedBefore);
                    Assert.AreEqual(ownedBefore.RawTitle, read.Table<LR2SongDB.song>().Single().title);
                    Assert.IsFalse(read.Table<LR2SongDBExtended.maintenance>().Any(value => value.path == ownedPath));
                    Assert.AreEqual(0, published);
                    AssertSingleEncodingWriteFailure(writeFailures);
                    return;
                }
                Assert.IsTrue(result.Succeeded, result.Failure?.ToString());
                Assert.AreEqual(1, published);
                lock (writeFailures) { Assert.AreEqual(0, writeFailures.Count, "成功では失敗記録を公開しない。"); }
                ChartFile current = entry.Chart;
                Assert.AreEqual(title, current.RawTitle);
                Assert.AreEqual("big5", current.EncodingName);
                Assert.AreEqual(artist, current.RawArtist);
                Assert.AreEqual(title, row.Chart.RawTitle);
                Assert.AreEqual(artist, row.Chart.RawArtist);
                Assert.AreEqual("big5", row.Chart.EncodingName);
                Assert.IsTrue(row.Chart.ResourceHealthMaintenanceSnapshot.EncodingFixed);
                InstallEstimationMetadataProfile profile = PackageInstallEstimationSnapshotBuilder.BuildTargetMetadataProfile([entry]);
                Assert.AreEqual(title, profile.DominantPairDisplayTitle);
                Assert.AreEqual(artist, profile.DominantPairDisplayArtist);
                Assert.IsTrue(current.ResourceHealthMaintenanceSnapshot.EncodingFixed);
                Assert.AreEqual(0, entry.GetOriginalResourceHealth().GetWavHealth());
                Assert.AreEqual("big5", entry.GetOriginalResourceHealth().Encoding);
                Assert.IsTrue(entry.GetOriginalResourceHealth().EncodingFixed);
                Assert.AreSame(placement, entry.ResourcePlacement);
                Assert.AreEqual(before.WAVHealth, current.WAVHealth);
                CollectionAssert.AreEqual(before.Warnings.ToArray(), current.Warnings.ToArray());
                Assert.AreEqual(before.InstallDestination, current.InstallDestination);
                CollectionAssert.AreEqual(before.InstallDestinationSuggestions.ToArray(), current.InstallDestinationSuggestions.ToArray());
                Assert.AreSame(package, library.ChartPackagesPending.Single());
                Assert.AreSame(entry, package.ChartEntries.Single());
                Assert.IsNull(current.Token);
                Assert.AreEqual(0, library.ChartPackagesInstalled.Count);
                Assert.AreEqual(includeOwned ? 1 : 0, library.BmsCharts.Count);
                Assert.AreEqual(includeOwned ? 1 : 0, read.Table<LR2SongDB.song>().Count());
                Assert.AreEqual(pendingPath, read.Table<LR2SongDBExtended.install>().Single().path);
                if (includeOwned)
                {
                    Assert.AreEqual(title, library.BmsCharts.Single().RawTitle);
                    Assert.IsTrue(library.BmsCharts.Single().ResourceHealthMaintenanceSnapshot.EncodingFixed);
                    LR2SongDBExtended.maintenance ownedSaved = read.Table<LR2SongDBExtended.maintenance>().Single(value => value.path == ownedPath);
                    Assert.AreEqual("big5", ownedSaved.encoding);
                    Assert.IsTrue(ownedSaved.is_encoding_fixed);
                    Assert.AreEqual(title, read.Table<LR2SongDB.song>().Single().title);
                }
            }
            finally { library.RequestShutdown("pending-encoding-test"); }

        });
    }

    /// <summary>実DBファイルを利用不能にした状態でも、保留のBig5指定または再判定と続く音源の追加・削除の再調査が成功し、同じ項目と生成済み行の復号値・固定印を保持します。DBファイルを新設しないことを観測して、空の保存要求を失敗にする経路を検出します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task EncodingOperations_AndPendingResourceRescanWorkWithoutDatabase(bool redetect)
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            string? root = Path.GetDirectoryName(songDbPath);
            Assert.IsNotNull(root);
            string path = Path.Combine(root, "pending.bms");
            string audioPath = Path.Combine(root, "tone.wav");
            const string title = "繁體中文譜面 title";
            File.WriteAllText(path, "#TITLE " + title + "\n#ARTIST 作曲者 artist\n#WAV01 tone.wav\n#00111:01\n", System.Text.Encoding.GetEncoding("big5"));
            // 再判定は新規解析（同じ入力の PackageChartEntry.FromPath）と同じ値になる。指定は Big5 の固定値になる。
            var reference = PackageChartEntry.FromPath(path);
            string expectedEncoding = redetect ? reference.Chart.EncodingName : "big5";
            string expectedTitle = redetect ? reference.Chart.RawTitle : title;
            bool expectedFixed = redetect ? reference.Chart.ResourceHealthMaintenanceSnapshot.EncodingFixed : true;
            var entry = PackageChartEntry.FromPath(path);
            BmsLibraryPackageInstallService.InitializePendingResourceHealth(entry);
            var package = ChartPackage.FromChartEntries([entry]);
            package.path = path;
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(),
                new FileDbReportRecordingDialogs(), new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false })
            { BmsCharts = [], BmsonCharts = [], ChartPackagesPending = [package] };
            LibraryChartRow row = new MainChartRowProjectionOwner().CreatePackageRow(null, entry);
            ResourceHealthMaintenanceSnapshot original = entry.GetOriginalResourceHealth();
            AcceptedDialogService dialogs = new();
            ChartMaintenanceWorkflowOwner owner = CreateOwner(library, dialogs);
            string unavailableDatabase = songDbPath + ".unavailable";
            File.Move(songDbPath, unavailableDatabase);
            try
            {
                var target = new ChartOperationTarget(entry.Chart, null, ChartOperationSourceScope.PendingPackage,
                    false, true, false, ChartOperationCapabilities.RunBmsEncodingFix, entry);
                SelectedChartResourceHealthWorkflowResult encodingResult = await owner.RequestEncodingAsync(
                    new SelectedChartEncodingRequest([target], redetect ? string.Empty : "big5", redetect));
                Assert.IsTrue(encodingResult.Succeeded, encodingResult.Failure?.ToString());
                Assert.AreEqual(expectedTitle, entry.Chart.RawTitle);
                foreach (bool resourceExists in new[] { true, false })
                {
                    if (resourceExists) { File.WriteAllText(audioPath, "audio"); }
                    else { File.Delete(audioPath); }
                    Assert.IsTrue(ChartResourceHealthRequest.TryCreate([new ChartOperationTarget(entry.Chart, null,
                        ChartOperationSourceScope.PendingPackage, false, true, false,
                        ChartOperationCapabilities.RunResourceHealthCheck, entry)], out ChartResourceHealthRequest request));
                    SelectedChartResourceHealthWorkflowResult result = await owner.RequestSelectedAsync(request);
                    Assert.IsTrue(result.Succeeded, result.Failure?.ToString());
                    Assert.AreEqual(resourceExists ? 100 : 0, entry.Chart.WAVHealth);
                    Assert.AreEqual(resourceExists ? 100 : 0, row.WAVHealth);
                    Assert.AreEqual(expectedTitle, row.Chart.RawTitle);
                    Assert.AreEqual(expectedEncoding, row.Chart.EncodingName);
                    Assert.AreEqual(expectedFixed, row.Chart.ResourceHealthMaintenanceSnapshot.EncodingFixed);
                    Assert.AreEqual(expectedEncoding, entry.GetOriginalResourceHealth().Encoding);
                    Assert.AreSame(entry, package.ChartEntries.Single());
                    Assert.IsFalse(File.Exists(songDbPath), "保留だけの操作はDBを開いて新設しません。");
                }
            }
            finally
            {
                File.Move(unavailableDatabase, songDbPath, overwrite: true);
                library.RequestShutdown("pending-without-database-test");
            }
        });
    }

    /// <summary>
    /// 保存済みの確定指定・未確定の状態が実際の符号化と一致しない所持譜面を、DB読込み後の実所有者から文字コード再判定すると、
    /// 保存した文字コード名・修正済み・文字メタデータが同じ譜面ファイルの新規解析と一致し、songは生メタデータ5列と更新時刻だけを更新して他の全列・背景行を保ち、無視指定を保つ。
    /// 同じ再判定の二回目は書込みを拒否するDBの下でも成功し、通知の版を進めない。
    /// 確定指定の継続、旧い修正済みの引継ぎ、状態が非CP932の確定へ変わるときの保存漏れ、同値の書込み、無視指定の消失を検出する。
    /// </summary>
    [TestMethod]
    [DataRow("big5", true, false)]
    [DataRow("unknown", false, true)]
    public async Task Redetect_AfterDbLoadMatchesNewAnalysisAndSavesOnlyRawMetadataAndDate(string savedEncoding, bool fixedEncoding, bool matchingMetadata)
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            using var fixture = new MaintenanceMetadataSongFixture(databaseScope, songDbPath, matchingMetadata: matchingMetadata,
                fixedEncoding: fixedEncoding, savedEncoding: savedEncoding, ignored: true);
            TestBmsLibrary library = fixture.Library;
            ChartFile baseline = NewAnalysisBaseline(fixture.Path);
            Assert.AreEqual("utf-8", baseline.ResourceHealthMaintenanceSnapshot.Encoding, "UTF-8の日本語は新規解析で非CP932と確定する。");
            Assert.IsTrue(baseline.ResourceHealthMaintenanceSnapshot.EncodingFixed);
            var target = new ChartOperationTarget(fixture.Chart, null, ChartOperationSourceScope.Library,
                true, false, false, ChartOperationCapabilities.RunBmsEncodingFix);
            AcceptedDialogService dialogs = new();
            ChartMaintenanceWorkflowOwner owner = CreateOwner(library, dialogs);

            SelectedChartResourceHealthWorkflowResult result = await owner.RequestEncodingAsync(
                new SelectedChartEncodingRequest([target], string.Empty, redetect: true));

            Assert.IsTrue(result.Succeeded, result.Failure?.ToString());
            fixture.AssertSaved();
            fixture.AssertCurrentRedecoded(existing: 0);
            fixture.AssertMaintenance(baseline.ResourceHealthMaintenanceSnapshot.Encoding, baseline.ResourceHealthMaintenanceSnapshot.EncodingFixed, ignored: true, existing: 0);
            ChartFile current = fixture.Chart;
            Assert.AreEqual(baseline.RawTitle, current.RawTitle);
            Assert.AreEqual(baseline.Title, current.Title);
            Assert.AreEqual(baseline.Artist, current.Artist);
            Assert.AreEqual(baseline.Genre, current.Genre);
            Assert.IsTrue(current.ResourceHealthWarningsIgnored, "無視指定は再判定で保持する。");

            fixture.RejectSongAndMaintenanceWrites();
            // 健全性索引が構築済みなら、同値の操作は索引も通知も更新しない（未構築の索引の無効化は、同値かどうかと無関係な既存の扱い）。
            library.GetResourceHealthIndexSnapshotForView("redetect-second");
            int notificationVersion = library.NormalLibraryRefreshNotificationVersion;
            SelectedChartResourceHealthWorkflowResult second = await owner.RequestEncodingAsync(
                new SelectedChartEncodingRequest([new ChartOperationTarget(fixture.Chart, null, ChartOperationSourceScope.Library,
                    true, false, false, ChartOperationCapabilities.RunBmsEncodingFix)], string.Empty, redetect: true));
            Assert.IsTrue(second.Succeeded, "同値の再判定は書込みを拒否するDBの下でも成功する: " + second.Failure);
            Assert.AreEqual(notificationVersion, library.NormalLibraryRefreshNotificationVersion, "同値の再判定は通知を増やさない。");
            Assert.AreEqual(0, dialogs.Messages.Count);
        });
    }

    /// <summary>
    /// 選択した保留BMSの文字コード再判定は、以前Big5を確定指定した項目を同じ譜面ファイルの新規解析（PackageChartEntry.FromPath）と同じ文字コード名・メタデータへ置き換え、
    /// 保留パスのsong・maintenanceをDBへ書かず、元の配置の健康度を新しい資源名で評価し直し、導入先・候補・所属・配置を保つ。所持と混在する場合は所持分の保存が成功してから反映し、
    /// 所持の保存が失敗すれば所持・保留とも変えず失敗を返し、失敗記録を段階名 lr2_song_db_encoding_upsert_failed で一回だけ公開する。登録後に消えた保留ファイルは変更せず読込み失敗の案内を一回出して成功する。
    /// 現在の指定の継続、保留行のDB書込み、確定後の読み直し、配置・所属の消失、所持の保存失敗での保留だけの反映や失敗記録の公開漏れ、読めない対象の黙った無視を検出する。
    /// </summary>
    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(true, false, false)]
    [DataRow(true, true, false)]
    [DataRow(false, false, true)]
    public async Task Redetect_RealStoreUpdatesSelectedPendingEntryFromNewAnalysisWithoutChangingPlacement(bool includeOwned, bool ownedSaveFails, bool pendingFileDeleted)
    {
        await WithTemporarySongDbAsync(async songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath)!;
            string source = Path.Combine(root, "Pending");
            string destination = Path.Combine(root, "Destination");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            string pendingPath = Path.Combine(source, "pending.bms");
            const string title = "日本語の題名 title";
            const string artist = "作曲者 artist";
            File.WriteAllText(pendingPath, "#TITLE " + title + "\n#ARTIST " + artist + "\n#WAV01 音.wav\n#00111:01\n", new System.Text.UTF8Encoding(false));
            File.WriteAllBytes(Path.Combine(source, "音.ogg"), []);
            // 基準値は同じ入力の新規解析です。再判定の結果から作りません。
            var reference = PackageChartEntry.FromPath(pendingPath);
            Assert.AreEqual(title, reference.Chart.RawTitle, "UTF-8の日本語は新規解析で原文のまま復号される。");
            ChartFile parsed = BmsChartFileParser.ApplyEncoding(ChartFileContentReader.ReadSnapshot(pendingPath),
                PackageChartEntry.FromPath(pendingPath).Chart, "big5");
            ResourceHealthMaintenanceSnapshot initial = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(parsed) with
            { Encoding = "big5", EncodingFixed = true };
            ChartFile pending = ChartFileProjection.WithMaintenance(parsed, initial);
            Assert.AreNotEqual(title, pending.RawTitle, "利用者が以前にBig5を指定した状態は、新規解析と異なる復号値を持つ。");
            var entry = PackageChartEntry.FromChart(pending);
            BmsLibraryPackageInstallService.InitializePendingResourceHealth(entry);
            ResourceHealthMaintenanceSnapshot original = entry.GetOriginalResourceHealth();
            Assert.AreEqual(0, original.GetWavHealth());
            var package = ChartPackage.FromChartEntries([entry]);
            package.path = pendingPath;
            entry.ApplyCurrentChart(entry.Chart with { InstallDestinationSuggestions = [destination] });
            entry.ApplyInstallDestinationMetadata(destination, "配置先", "配置先作者");
            var cache = new DirectoryResourceLookupCache();
            cache.AddDir(destination, ["音.wav"]);
            BmsLibraryPackageInstallService.RefreshPendingResourceHealth([entry], package, cache);
            ChartFile before = entry.Chart;
            ChartResourcePlacement placement = entry.ResourcePlacement;
            LibraryChartRow row = new MainChartRowProjectionOwner().CreatePackageRow(null, entry);
            string ownedPath = Path.Combine(root, "owned.bms");
            File.Copy(pendingPath, ownedPath);
            ChartFile owned = ChartFileProjection.WithMaintenance(parsed with { Path = ownedPath }, initial with { Path = ownedPath });
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new TestFileMutationService(),
                new FileDbReportRecordingDialogs(), new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                () => new BmsLibraryOptionsSnapshot { OperationModeLR2DB = false })
            { BmsCharts = includeOwned ? [owned] : [], BmsonCharts = [], ChartPackagesPending = [package] };
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, db =>
            {
                db.CreateTable<LR2SongDBExtended.install>();
                db.InsertOrReplace(package, typeof(LR2SongDBExtended.install));
            });
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath);
            gateway.UpsertSongs(library.BmsCharts);
            string pendingSqlPath = pendingPath.Replace("'", "''", StringComparison.Ordinal);
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, db =>
            {
                foreach (string table in new[] { "maintenance", "song" })
                {
                    foreach (string operation in new[] { "INSERT", "UPDATE" })
                    {
                        db.Execute($"CREATE TRIGGER reject_pending_{table}_{operation} BEFORE {operation} ON {table} WHEN NEW.path = '{pendingSqlPath}' BEGIN SELECT RAISE(ABORT, 'unexpected pending write'); END;");
                    }
                }
                if (ownedSaveFails)
                {
                    db.Execute("CREATE TRIGGER reject_owned_maintenance_insert BEFORE INSERT ON maintenance BEGIN SELECT RAISE(ABORT, 'owned save failed'); END;");
                }
            });
            ChartFile? ownedBefore = includeOwned ? library.BmsCharts.Single() : null;
            if (pendingFileDeleted) { File.Delete(pendingPath); }
            var targets = new List<ChartOperationTarget>
            {
                new(before, null, ChartOperationSourceScope.PendingPackage, false, true, false,
                    ChartOperationCapabilities.RunBmsEncodingFix, entry)
            };
            if (includeOwned)
            {
                targets.Add(new(library.BmsCharts.Single(), null, ChartOperationSourceScope.Library, true, false, false,
                    ChartOperationCapabilities.RunBmsEncodingFix));
            }
            AcceptedDialogService dialogs = new();
            ChartMaintenanceWorkflowOwner owner = CreateOwner(library, dialogs);
            int published = 0;
            owner.CompletionPublished += _ => published++;
            List<CatalogWriteFailureFact> writeFailures = CaptureCatalogWriteFailures(library);
            void AssertPendingUnchanged(string message)
            {
                ChartFile now = entry.Chart;
                Assert.AreEqual(before.RawTitle, now.RawTitle, message);
                Assert.AreEqual(before.RawArtist, now.RawArtist, message);
                Assert.AreEqual(before.EncodingName, now.EncodingName, message);
                Assert.AreEqual(before.ResourceHealthMaintenanceSnapshot.EncodingFixed, now.ResourceHealthMaintenanceSnapshot.EncodingFixed, message);
                Assert.AreEqual(before.WAVHealth, now.WAVHealth, message);
            }
            try
            {
                SelectedChartResourceHealthWorkflowResult result = await owner.RequestEncodingAsync(
                    new SelectedChartEncodingRequest(targets, string.Empty, redetect: true));
                using LR2SongDBExtended read = gateway.OpenSongDbReadOnly();
                Assert.IsFalse(read.Table<LR2SongDBExtended.maintenance>().Any(value => value.path == pendingPath), "保留パスの保守行は新設しない。");
                if (ownedSaveFails)
                {
                    Assert.IsFalse(result.Succeeded);
                    Assert.IsNotNull(result.Failure);
                    AssertPendingUnchanged("所持の保存が失敗したら保留も変えない。");
                    Assert.AreEqual(before.RawTitle, row.Chart.RawTitle);
                    Assert.AreSame(original, entry.GetOriginalResourceHealth());
                    Assert.AreSame(placement, entry.ResourcePlacement);
                    Assert.AreSame(ownedBefore, library.BmsCharts.Single());
                    Assert.IsFalse(read.Table<LR2SongDBExtended.maintenance>().Any(value => value.path == ownedPath));
                    Assert.AreEqual(0, published);
                    AssertSingleEncodingWriteFailure(writeFailures);
                    return;
                }
                Assert.IsTrue(result.Succeeded, result.Failure?.ToString());
                lock (writeFailures) { Assert.AreEqual(0, writeFailures.Count, "読込み失敗や成功では失敗記録を公開しない。"); }
                if (pendingFileDeleted)
                {
                    AssertPendingUnchanged("読めない保留項目は変更しない。");
                    Assert.AreEqual(before.RawTitle, row.Chart.RawTitle);
                    Assert.AreSame(original, entry.GetOriginalResourceHealth());
                    Assert.AreEqual(1, dialogs.Messages.Count, "読込み失敗の案内を一回だけ出す。");
                    StringAssert.Contains(dialogs.Messages.Single().MessageBoxText, pendingPath);
                    Assert.AreEqual(1, published);
                    return;
                }
                Assert.AreEqual(1, published);
                Assert.AreEqual(0, dialogs.Messages.Count);
                ChartFile current = entry.Chart;
                ChartFile expected = reference.Chart;
                Assert.AreEqual(title, current.RawTitle);
                Assert.AreEqual(artist, current.RawArtist);
                Assert.AreEqual(expected.RawTitle, current.RawTitle);
                Assert.AreEqual(expected.Title, current.Title);
                Assert.AreEqual(expected.Artist, current.Artist);
                Assert.AreEqual(expected.EncodingName, current.EncodingName);
                Assert.AreEqual(expected.ResourceHealthMaintenanceSnapshot.EncodingFixed, current.ResourceHealthMaintenanceSnapshot.EncodingFixed);
                Assert.AreEqual(expected.RawTitle, row.Chart.RawTitle);
                Assert.AreEqual(expected.EncodingName, row.Chart.EncodingName);
                InstallEstimationMetadataProfile profile = PackageInstallEstimationSnapshotBuilder.BuildTargetMetadataProfile([entry]);
                Assert.AreEqual(expected.Title, profile.DominantPairDisplayTitle);
                Assert.AreEqual(expected.Artist, profile.DominantPairDisplayArtist);
                Assert.AreEqual(0, original.GetWavHealth());
                Assert.AreEqual(100, entry.GetOriginalResourceHealth().GetWavHealth(), "元の配置の健康度は新しい資源名で評価し直す。");
                Assert.AreEqual(expected.EncodingName, entry.GetOriginalResourceHealth().Encoding);
                Assert.AreSame(placement, entry.ResourcePlacement);
                Assert.AreEqual(before.InstallDestination, current.InstallDestination);
                CollectionAssert.AreEqual(before.InstallDestinationSuggestions.ToArray(), current.InstallDestinationSuggestions.ToArray());
                Assert.AreSame(package, library.ChartPackagesPending.Single());
                Assert.AreSame(entry, package.ChartEntries.Single());
                Assert.IsNull(current.Token);
                Assert.AreEqual(0, library.ChartPackagesInstalled.Count);
                Assert.AreEqual(includeOwned ? 1 : 0, library.BmsCharts.Count);
                Assert.AreEqual(pendingPath, read.Table<LR2SongDBExtended.install>().Single().path);
                if (includeOwned)
                {
                    ChartFile ownedAfter = library.BmsCharts.Single();
                    Assert.AreEqual(title, ownedAfter.RawTitle);
                    LR2SongDBExtended.maintenance ownedSaved = read.Table<LR2SongDBExtended.maintenance>().Single(value => value.path == ownedPath);
                    Assert.AreEqual(expected.EncodingName, ownedSaved.encoding);
                    Assert.AreEqual(title, read.Table<LR2SongDB.song>().Single().title);
                }
            }
            finally { library.RequestShutdown("pending-redetect-test"); }
        });
    }

}
