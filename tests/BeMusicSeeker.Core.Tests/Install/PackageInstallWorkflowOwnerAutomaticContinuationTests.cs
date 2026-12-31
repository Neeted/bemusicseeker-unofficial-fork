using System.Collections.Concurrent;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;
using static BeMusicSeeker.TestSupport.Components.BmsLibraryInitializationTestSupport;
using static BeMusicSeeker.TestSupport.Components.PackageInstallComponentTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PackageInstallWorkflowOwnerTests
{
    /// <summary>実ドロップで新規配置と自動推定先配置が同じ要求の工程として通知され、後段配置済みと以前の保留を今回の保留に数えないことを確認します。</summary>
    /// <remarks>実ファイル・SQLiteの最終状態と実管理主体の通知・終端を使い、推定だけで終わるときも後片付けに推定の満杯表示を残さないことを確認します。</remarks>
    [TestMethod]
    public async Task AutomaticContinuation_ReportsExecutedStagesAndCountsOnlyThisDrop()
    {
        var databaseScope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(databaseScope, enabled: false, deleteSource: false);
        await fixture.InitializeAsync();
        string previous = fixture.WriteInput("Previous", "previous.bms", "previous");
        var progress = new ConcurrentQueue<DropInstallQueueStatusSnapshot>();
        fixture.Owner.StatusChanged += progress.Enqueue;
        Assert.IsTrue(fixture.Owner.Enqueue([previous]));
        await fixture.Owner.WaitForIdleAsync();
        Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
        Assert.AreEqual(previous, fixture.Library.ChartPackagesPending.Single().path);
        Assert.AreEqual(0, fixture.Library.ChartPackagesInstalled.Count);
        Assert.IsTrue(progress.Any(snapshot => snapshot.Stage?.Kind == PackageInstallProgressKind.Estimate));
        Assert.AreEqual(new PackageInstallProgressUpdate(PackageInstallProgressKind.FinalizeInstall, string.Empty, 0, 0),
            progress.Last(snapshot => snapshot.IsActive).Stage);
        progress.Clear();

        fixture.Options = fixture.CreateOptions(true, false, keepNewPending: false);
        string fresh = fixture.WriteInput("Fresh", "fresh.bms", "fresh");
        File.WriteAllText(Path.Combine(fresh, "fresh.bms"), CreateValidBmsText("FreshSong"), Encoding.ASCII);
        File.WriteAllBytes(Path.Combine(fresh, "sound.wav"), [1]);
        string estimated = fixture.WriteInput("Estimated", "estimated.bms", "estimated");
        string freshDestination = Path.Combine(fixture.LibraryRoot, "FreshSong");
        Assert.IsTrue(fixture.Owner.Enqueue([fresh, estimated]));
        await fixture.Owner.WaitForIdleAsync();

        Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
        Assert.IsNotNull(fixture.Result);
        Assert.AreEqual(2, fixture.Result.RegisteredPackages.Count);
        Assert.AreEqual(0, fixture.Result.PendingCount);
        Assert.AreEqual(previous, fixture.Library.ChartPackagesPending.Single().path);
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);

        DropInstallQueueStatusSnapshot[] snapshots = progress.ToArray();
        DropInstallQueueStatusSnapshot[] active = snapshots.Where(snapshot => snapshot.IsActive).ToArray();
        Assert.AreEqual(1, active.Select(snapshot => snapshot.BatchId).Distinct().Count());
        Assert.IsFalse(snapshots.Last().IsActive);
        PackageInstallProgressUpdate[] stages = active.Where(snapshot => snapshot.Stage.HasValue)
            .Select(snapshot => snapshot.Stage.GetValueOrDefault()).ToArray();
        Assert.IsTrue(stages.Any(stage => stage is { Kind: PackageInstallProgressKind.SourceProcessed, Total: 2 }));
        Assert.IsTrue(stages.Any(stage => stage is { Kind: PackageInstallProgressKind.Discover, Total: 0 }));
        Assert.IsTrue(stages.Any(stage => stage is { Kind: PackageInstallProgressKind.Classify, Index: 0, Total: 2 }));
        CollectionAssert.Contains(stages, new PackageInstallProgressUpdate(PackageInstallProgressKind.InstallNew, fresh, 0, 1, freshDestination));
        CollectionAssert.Contains(stages, new PackageInstallProgressUpdate(PackageInstallProgressKind.Estimate, estimated, 0, 1));
        CollectionAssert.Contains(stages, new PackageInstallProgressUpdate(PackageInstallProgressKind.InstallEstimated, estimated, 0, 1, fixture.Destination));
        int estimate = Array.FindIndex(stages, stage => stage.Kind == PackageInstallProgressKind.Estimate);
        int estimatedPlacement = Array.FindIndex(stages, stage => stage.Kind == PackageInstallProgressKind.InstallEstimated);
        Assert.IsTrue(Array.FindIndex(stages, stage => stage.Kind == PackageInstallProgressKind.FinalizeInstall) < estimate);
        Assert.IsTrue(estimatedPlacement > estimate);
        Assert.AreEqual(PackageInstallProgressKind.FinalizeInstall, stages.Last().Kind);

        using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
        Assert.IsNotNull(db.Find<LR2SongDB.song>(Path.Combine(freshDestination, "fresh.bms")));
        Assert.IsNotNull(db.Find<LR2SongDB.song>(Path.Combine(fixture.Destination, "estimated.bms")));
        Assert.AreEqual(previous, db.Table<LR2SongDBExtended.install>().Single().path);
    }

    /// <summary>取得済みの入力があっても、取消・ライブラリ切替後には新しい適用を開始せず、セッション終端で管理入力を回収します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PlaylistCollection_UnstartedApplyReleasesItsInput(bool detach)
    {
        await using var fixture = new AutomaticContinuationFixture(new ApplicationDatabaseScope(), false, false);
        await fixture.InitializeAsync();
        using var cancelled = new CancellationTokenSource();
        string root = TempDirectoryPublisher.Get("collection-fixture");
        try
        {
            string path = Path.Combine(root, "target.bms");
            File.WriteAllText(path, CreateValidBmsText("Song") + "#GENRE target\n", Encoding.ASCII);
            string md5 = Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData(File.ReadAllBytes(path)));
            string input;
            using (IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session)
            {
                PlaylistCollectionArtifact chart = await session.InspectAsync(path, default);
                input = chart.FindChart(md5).path;
                if (detach) { fixture.Owner.DetachLibrary(); }
                else { cancelled.Cancel(); }
                PlaylistCollectionInstallResult result = await session.ApplyAsync([new(md5, chart)], false, cancelled.Token);
                Assert.IsNull(result.Failure);
                Assert.IsEmpty(result.Owned);
                Assert.IsEmpty(result.Pending);
                Assert.IsEmpty(result.NewlyOwnedPackageMd5s);
                Assert.IsTrue(File.Exists(input));
                Assert.IsTrue(fixture.Library.OperationAdmission.IsActive);
            }
            Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
            Assert.IsFalse(File.Exists(input));
            Assert.AreEqual(0, fixture.Library.ChartPackagesPending.Count);
            Assert.IsFalse(File.Exists(Path.Combine(fixture.Destination, "target.bms")));
        }
        finally { TempDirectoryPublisher.TryDeleteManagedPath(root); }
    }

    /// <summary>展開先の一部でも復旧候補・保留・導入済み・登録ルートとして参照されていれば、兄弟ファイルを含む展開先全体を元のバイト列で保持します。別に所有する入力は回収します。</summary>
    [TestMethod]
    [DataRow("recovery")]
    [DataRow("pending")]
    [DataRow("installed")]
    [DataRow("root")]
    public async Task PlaylistCollection_PreservesWholeRootWhenAnyPathIsReferenced(string reference)
    {
        await using var fixture = new AutomaticContinuationFixture(new ApplicationDatabaseScope(), false, false);
        await fixture.InitializeAsync();
        string root = TempDirectoryPublisher.Get("collection-fixture");
        string other = TempDirectoryPublisher.Get("collection-unused");
        try
        {
            string retained = Path.Combine(root, "recovery", "restore.bms");
            Directory.CreateDirectory(Path.GetDirectoryName(retained) ?? throw new AssertFailedException());
            File.WriteAllBytes(retained, [1, 3, 9]);
            string sibling = Path.Combine(root, "unused.zip");
            File.WriteAllBytes(sibling, [2, 5]);
            File.WriteAllBytes(Path.Combine(other, "unused.zip"), [7]);
            string directory = Path.GetDirectoryName(retained)!;
            if (reference == "pending") { fixture.Library.ChartPackagesPending = new System.Collections.ObjectModel.ObservableCollection<ChartPackage>([new ChartPackage { path = directory }]); }
            if (reference == "installed") { fixture.Library.ChartPackagesInstalled = new System.Collections.ObjectModel.ObservableCollection<ChartPackage>([new ChartPackage { path = directory }]); }
            if (reference == "root") { fixture.Library.FixtureSettings.StandaloneBmsRootPaths = StandaloneBmsRootPathSettings.Serialize([fixture.LibraryRoot, directory]); }
            fixture.Library.ReleaseCollectionInputs([root, other], reference == "recovery" ? [retained] : []);
            CollectionAssert.AreEqual(new byte[] { 1, 3, 9 }, File.ReadAllBytes(retained));
            CollectionAssert.AreEqual(new byte[] { 2, 5 }, File.ReadAllBytes(sibling));
            Assert.IsFalse(Directory.Exists(other));
        }
        finally
        {
            TempDirectoryPublisher.TryDeleteManagedPath(root);
            TempDirectoryPublisher.TryDeleteManagedPath(other);
        }
    }

    /// <summary>自動収集は実MD5が一致した単体を既存の確定先へ初段で導入し、再要求では受付時の既所持として返します。LR2の実song・folder行を局所反映し、前回のIncompleteと実行記録を保ちます。</summary>
    [TestMethod]
    public async Task PlaylistCollection_ConfirmedDestinationCompletesBeforeRequestingBody()
    {
        var databaseScope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(databaseScope, false, false);
        await fixture.InitializeAsync();
        fixture.Options = fixture.CreateOptions(false, false, lr2: true);
        const string priorRun = "interrupted-before-collection";
        DateTime priorUpdate = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        ExecuteSongDbFixtureTransaction(databaseScope, fixture.Database, db =>
        {
            Lr2SongDbSyncStatusService.MarkIncomplete(db, priorRun, 2, 5, "shutdown", "previous run", priorUpdate);
            Assert.IsFalse(db.Table<LR2SongDB.folder>().ToList()
                .Any(row => Path.TrimEndingDirectorySeparator(row.path) == fixture.Destination));
        });
        string root = TempDirectoryPublisher.Get("collection-chart-fixture");
        try
        {
            string path = Path.Combine(root, "collected.bms");
            byte[] input = Encoding.ASCII.GetBytes(CreateValidBmsText("Song") + "#GENRE collected\n");
            File.WriteAllBytes(path, input);
            string md5 = Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData(input));
            using IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session;
            PlaylistCollectionArtifact chart = await session.InspectAsync(path, default);
            var choice = new PlaylistCollectionInstallChoice(md5, chart);
            PlaylistCollectionInstallResult first = await session.ApplyAsync([choice], false, default);
            Assert.IsNull(first.Failure, first.Failure?.ToString());
            Assert.AreEqual(0, first.AlreadyOwned.Count);
            CollectionAssert.AreEquivalent(new[] { md5 }, first.Owned.ToArray());
            Assert.AreEqual(0, first.Pending.Count);
            string installedPath = Path.Combine(fixture.Destination, "collected.bms");
            CollectionAssert.AreEqual(input, File.ReadAllBytes(installedPath));
            PlaylistCollectionInstallResult repeated = await session.ApplyAsync([choice], false, default);
            CollectionAssert.AreEquivalent(new[] { md5 }, repeated.AlreadyOwned.ToArray());
            Assert.AreEqual(0, fixture.Library.ChartPackagesPending.Count);
            Assert.IsTrue(fixture.Library.OperationAdmission.IsActive);
            Assert.IsTrue(fixture.Library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
            Assert.AreEqual(0, fixture.Library.Lr2SongDbSyncRequestedVersion);
            Assert.AreEqual(0, fixture.Library.Lr2SongDbSyncCompletedVersion);

            using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
            Assert.AreEqual(md5, db.Find<LR2SongDB.song>(installedPath)?.hash);
            Assert.IsTrue(db.Table<LR2SongDB.folder>().ToList()
                .Any(row => Path.TrimEndingDirectorySeparator(row.path) == fixture.Destination));
            LR2SongDBExtended.lr2_song_db_sync_status saved = db.Find<LR2SongDBExtended.lr2_song_db_sync_status>(Lr2SongDbSyncStatusService.DefaultStatusName);
            Assert.IsNotNull(saved);
            Assert.AreEqual(nameof(Lr2SongDbSyncStatusKind.Incomplete), saved.status);
            Assert.AreEqual(priorRun, saved.run_id);
            Assert.AreEqual(2, saved.processed_cursor);
            Assert.AreEqual(5, saved.total_count);
            Assert.AreEqual("shutdown", saved.stage);
            Assert.AreEqual("previous run", saved.last_error);
            Assert.AreEqual(priorUpdate, saved.updated_at);
            Assert.IsNull(saved.completed_at);
        }
        finally { TempDirectoryPublisher.TryDeleteManagedPath(root); }
    }

    /// <summary>音源100%・同じ強さの二候補への自動確定を収集開始後に無効にしても、今回は既存先へ導入し、次回は同条件の二候補を保留に残します。</summary>
    [TestMethod]
    public async Task PlaylistCollection_CapturesAmbiguousDestinationPermissionForExistingFolders()
    {
        var scope = new ApplicationDatabaseScope();
        string[] songs = ["Current", "Following"];
        IEnumerable<(string, string, IEnumerable<string>)> owned = from song in songs
                                                                   from suffix in new[] { "-A", "-B" }
                                                                   select (song + suffix, CreateValidBmsText(song).Replace("sound.wav", song + ".wav") + "#GENRE " + suffix + "\n", (IEnumerable<string>)[song + ".wav"]);
        await using var fixture = new AutomaticContinuationFixture(scope, false, false, ownedSongs: owned);
        await fixture.InitializeAsync();
        fixture.Options = fixture.Options with { AutoApplyAmbiguousInstallDestination = true };
        string root = TempDirectoryPublisher.Get("collection-fixture");
        string? patchRoot = null;
        try
        {
            foreach (string song in songs)
            {
                bool next = song == "Following";
                using IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session;
                byte[] bytes = Encoding.ASCII.GetBytes(CreateValidBmsText(song).Replace("sound.wav", song + ".wav") + "#GENRE patch\n");
                string md5 = Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData(bytes));
                string patch = Path.Combine(root, "patch.bms");
                File.WriteAllBytes(patch, bytes);
                PlaylistCollectionArtifact input = await session.InspectAsync(patch, default);
                string source = input.FindChart(md5).path;
                patchRoot = Path.GetDirectoryName(source);
                fixture.Options = fixture.Options with { AutoApplyAmbiguousInstallDestination = false };
                var choice = new PlaylistCollectionInstallChoice(md5, input);
                PlaylistCollectionInstallResult first = await session.ApplyAsync([choice], false, default);
                Assert.IsNull(first.Failure, first.Failure?.ToString());
                Assert.AreEqual(0, first.Pending.Count);
                Assert.AreEqual(!next, session.IsOwned(md5));
                CollectionAssert.AreEquivalent(next ? Array.Empty<string>() : new[] { md5 }, first.Owned.ToArray());
                string[] destinations = [Path.Combine(fixture.LibraryRoot, song + "-A"), Path.Combine(fixture.LibraryRoot, song + "-B")];
                if (next)
                {
                    PlaylistCollectionInstallResult last = await session.ApplyAsync([choice], true, default);
                    Assert.IsNull(last.Failure, last.Failure?.ToString());
                    CollectionAssert.AreEquivalent(new[] { md5 }, last.Pending.ToArray());
                    Assert.AreEqual(0, last.Owned.Count);
                    ChartFile pending = fixture.Library.ChartPackagesPending.Single().ChartEntries.Single().Chart;
                    Assert.IsTrue(string.IsNullOrEmpty(pending.InstallDestination));
                    CollectionAssert.AreEquivalent(destinations, pending.InstallDestinationSuggestions.ToArray());
                }
                using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
                string[] paths = destinations.Select(directory => Path.Combine(directory, "patch.bms")).ToArray();
                string[] installed = paths.Where(File.Exists).ToArray();
                Assert.AreEqual(next ? 0 : 1, installed.Length);
                CollectionAssert.AreEquivalent(installed, paths.Where(path => db.Find<LR2SongDB.song>(path) != null).ToArray());
                if (next)
                {
                    Assert.AreEqual(source, db.Table<LR2SongDBExtended.install>().Single().path);
                    CollectionAssert.AreEqual(bytes, File.ReadAllBytes(source));
                }
                else
                {
                    Assert.AreEqual(0, db.Table<LR2SongDBExtended.install>().Count());
                    CollectionAssert.AreEqual(bytes, File.ReadAllBytes(installed.Single()));
                }
            }
        }
        finally
        {
            if (patchRoot != null) { TempDirectoryPublisher.TryDeleteManagedPath(patchRoot); }
            TempDirectoryPublisher.TryDeleteManagedPath(root);
        }
    }

    /// <summary>子譜面の移動を切ると、全譜面が未所持のパッケージを作品直下の同梱音源と候補先の子音源で照合し、階層を保って導入します。既定の移動が有効なら作品直下の音源だけで充足し、導入可能な作品を保留する設定に従って自動推定へ送らず登録します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AutomaticContinuation_NestedUnownedPackageUsesPlacedResourceRequests(bool useDefaultMove)
    {
        var databaseScope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(databaseScope, true, false, destinationSounds: [Path.Combine("sub", "kick.wav")]);
        if (!useDefaultMove) { fixture.Options = fixture.Options with { MoveNestedChartsWithMissingAudio = false }; }
        string source = fixture.WriteInput("Input", "root.bms", "unowned-root");
        string childDirectory = fixture.WriteInput(Path.Combine("Input", "sub"), "child.bms", "unowned-child");
        string[] sourceCharts = [Path.Combine(source, "root.bms"), Path.Combine(childDirectory, "child.bms")];
        foreach (string path in sourceCharts) { File.WriteAllText(path, File.ReadAllText(path).Replace("sound.wav", "kick.wav"), Encoding.ASCII); }
        File.WriteAllBytes(Path.Combine(source, "kick.wav"), [2]);
        byte[][] sourceBytes = sourceCharts.Select(File.ReadAllBytes).ToArray();
        await fixture.InitializeAsync();
        string ownedHash = fixture.Library.BmsCharts.Single().Md5;
        Assert.IsTrue(sourceCharts.All(path => PackageChartEntry.FromPath(path).Chart.Md5 != ownedHash));

        Assert.IsTrue(fixture.Owner.Enqueue([source]));
        await fixture.Owner.WaitForIdleAsync();

        Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
        using LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
        if (useDefaultMove)
        {
            string moved = Path.Combine(source, "child.bms");
            Assert.IsFalse(File.Exists(sourceCharts[1]));
            CollectionAssert.AreEqual(sourceBytes[0], File.ReadAllBytes(sourceCharts[0]));
            CollectionAssert.AreEqual(sourceBytes[1], File.ReadAllBytes(moved));
            ChartPackage pending = fixture.Library.ChartPackagesPending.Single();
            Assert.AreEqual(source, pending.path);
            CollectionAssert.AreEquivalent(new[] { sourceCharts[0], moved }, pending.ChartEntries.Select(entry => entry.Chart.Path).ToArray());
            ChartFile child = pending.ChartEntries.Single(entry => entry.Chart.Path == moved).Chart;
            Assert.AreEqual(1, child.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
            Assert.AreEqual(1, child.ResourceHealthMaintenanceSnapshot.WavFilesExisting);
            Assert.IsFalse(child.Warnings.Any(warning => warning.Kind is ChartWarningKind.NestedChartFileInPackage or ChartWarningKind.ResourceWavMissing));
            Assert.IsEmpty(fixture.Observer.PreparedPaths);
            Assert.IsEmpty(fixture.Library.ChartPackagesInstalled);
            Assert.AreEqual(ownedHash, fixture.Library.BmsCharts.Single().Md5);
            Assert.AreEqual(ownedHash, db.Table<LR2SongDB.song>().Single().hash);
            Assert.AreEqual(source, db.Table<LR2SongDBExtended.install>().Single().path);
            return;
        }

        Assert.AreEqual(0, fixture.Library.ChartPackagesPending.Count);
        Assert.AreEqual(1, fixture.Library.ChartPackagesInstalled.Count);
        string[] destinations = [Path.Combine(fixture.Destination, "root.bms"), Path.Combine(fixture.Destination, "sub", "child.bms")];
        for (int index = 0; index < destinations.Length; index++)
        {
            CollectionAssert.AreEqual(sourceBytes[index], File.ReadAllBytes(destinations[index]));
            Assert.IsNotNull(db.Find<LR2SongDB.song>(destinations[index]));
            Assert.IsTrue(fixture.Library.BmsCharts.Any(chart => chart.Path == destinations[index]));
        }
        Assert.IsTrue(File.Exists(Path.Combine(fixture.Destination, "kick.wav")));
        Assert.IsTrue(File.Exists(Path.Combine(fixture.Destination, "sub", "kick.wav")));
        Assert.IsFalse(File.Exists(Path.Combine(fixture.Destination, "child.bms")));
        Assert.AreEqual(0, db.Table<LR2SongDBExtended.install>().Count());
        Assert.IsNotNull(fixture.Result);
        Assert.IsTrue(fixture.Result.EstimatedInstallReceipt?.DurableCommit == true);
    }

    /// <summary>既所持の親譜面から解決した候補でも、子譜面の実配置で音源閾値を満たさなければ元FS・保留・installと候補・子譜面警告を保ち、健康度0・不足警告へ揃えます。子配置に音源がある場合だけ階層を保って導入し、song・所持集合へ反映して所持・live項目の子譜面警告を解除します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AutomaticContinuation_NestedChartUsesFinalAudioPlacement(bool audioInChild)
    {
        var databaseScope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(databaseScope, true, false, nestedAudio: audioInChild);
        string child = fixture.WriteInput(Path.Combine("Input", "sub"), "new.bms", "new");
        string source = Path.Combine(fixture.Root, "Input");
        string existingSource = Path.Combine(source, "owned.bms");
        File.Copy(Path.Combine(fixture.Destination, "owned.bms"), existingSource);
        // 親の同hashを保ったまま、通常演奏値に混ざらない実在の親資源で一式を確定します。
        File.WriteAllBytes(Path.Combine(source, "preview.ogg"), [4]);
        string sourceChart = Path.Combine(child, "new.bms");
        byte[] sourceBytes = File.ReadAllBytes(sourceChart);
        byte[] existingBytes = File.ReadAllBytes(existingSource);
        await fixture.InitializeAsync();

        Assert.IsTrue(fixture.Owner.Enqueue([source]));
        await fixture.Owner.WaitForIdleAsync();

        Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
        Assert.AreEqual(audioInChild ? 0 : 1, fixture.Library.ChartPackagesPending.Count);
        Assert.AreEqual(audioInChild ? 1 : 0, fixture.Library.ChartPackagesInstalled.Count);
        string destinationChart = Path.Combine(fixture.Destination, "sub", "new.bms");
        Assert.AreEqual(audioInChild, File.Exists(destinationChart));
        Assert.IsFalse(File.Exists(Path.Combine(fixture.Destination, "new.bms")), "子譜面を候補直下へ平坦化しません。");
        Assert.AreEqual(audioInChild, fixture.Library.BmsCharts.Any(chart => chart.Path == destinationChart));
        using LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
        Assert.AreEqual(audioInChild, db.Find<LR2SongDB.song>(destinationChart) != null);
        Assert.AreEqual(audioInChild ? 0 : 1, db.Table<LR2SongDBExtended.install>().Count());
        if (audioInChild)
        {
            Assert.IsNotNull(fixture.Result);
            ChartFile current = fixture.Library.BmsCharts.Single(chart => chart.Path == destinationChart);
            PackageChartEntry installedChild = fixture.Library.ChartPackagesInstalled.Single().ChartEntries.Single(entry => entry.Chart.Path == destinationChart);
            Assert.IsFalse((current.Warnings ?? []).Any(warning => warning.Kind == ChartWarningKind.NestedChartFileInPackage));
            Assert.IsFalse((installedChild.Chart.Warnings ?? []).Any(warning => warning.Kind == ChartWarningKind.NestedChartFileInPackage));
            CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(destinationChart));
            Assert.IsTrue(File.Exists(Path.Combine(fixture.Destination, "sub", "sound.wav")));
            Assert.IsTrue(fixture.Result.EstimatedInstallReceipt?.DurableCommit == true);
        }
        else
        {
            Assert.AreEqual(source, fixture.Library.ChartPackagesPending.Single().path);
            PackageChartEntry pendingChild = fixture.Library.ChartPackagesPending.Single().ChartEntries.Single(entry => entry.Chart.Path == sourceChart);
            Assert.AreEqual(ChartWarning.Create(ChartWarningKind.NestedChartFileInPackage),
                pendingChild.Chart.Warnings.Single(warning => warning.Kind == ChartWarningKind.NestedChartFileInPackage));
            Assert.AreEqual(1, pendingChild.Chart.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
            Assert.AreEqual(0, pendingChild.Chart.ResourceHealthMaintenanceSnapshot.WavFilesExisting);
            Assert.AreEqual(0, pendingChild.Chart.WAVHealth);
            Assert.IsTrue(pendingChild.Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
            CollectionAssert.AreEqual(new[] { fixture.Destination }, pendingChild.Chart.InstallDestinationSuggestions.ToArray());
            Assert.AreEqual(source, db.Table<LR2SongDBExtended.install>().Single().path);
            CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(sourceChart));
            CollectionAssert.AreEqual(existingBytes, File.ReadAllBytes(existingSource));
            // 導入0件の正常終端は完了通知を発行しないため、保留・DB・FSを上で直接観測します。
            Assert.IsNull(fixture.Result);
        }
    }

    /// <summary>開始時の自動導入・元削除設定を推定中の変更から分離し、初期検出した混在フォルダの全内容を相対位置のまま導入します。次操作だけが変更後設定を使います。</summary>
    [TestMethod]
    [DataRow(true, false)]
    [DataRow(true, true)]
    [DataRow(false, false)]
    public async Task AutomaticContinuation_UsesCapturedSettingsAndInitialDirectoryScope(bool enabled, bool deleteSource)
    {
        var databaseScope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(databaseScope, enabled, deleteSource);
        string source = fixture.WriteInput("Input", "a.bms", "a");
        fixture.WriteInput("Input", "b.bms", "b");
        // 未同梱音源の参照が別々でも、全譜面が同じTITLE・ARTIST（Song／Artist）なので規則4で明示した一式の範囲を保持します。
        foreach (string name in new[] { "a", "b" })
        {
            string path = Path.Combine(source, name + ".bms");
            File.WriteAllText(path, File.ReadAllText(path).Replace("sound.wav", name + ".wav"), Encoding.ASCII);
        }
        File.WriteAllText(Path.Combine(source, "owned.bms"), CreateValidBmsText("Song"), Encoding.ASCII);
        string extraDirectory = Path.Combine(source, "extra");
        Directory.CreateDirectory(extraDirectory);
        File.WriteAllBytes(Path.Combine(extraDirectory, "keep.bin"), [4, 5]);
        File.WriteAllBytes(Path.Combine(source, "extra.wav"), [2]);
        File.WriteAllBytes(Path.Combine(source, "image.png"), [3]);
        fixture.Observer.Applied = () =>
        {
            Assert.AreEqual(source, fixture.Library.ChartPackagesPending.Single().path);
            fixture.Options = fixture.CreateOptions(!enabled, !deleteSource);
        };
        await fixture.InitializeAsync();
        try
        {
            Assert.IsTrue(fixture.Owner.Enqueue([source]));
            await fixture.Owner.WaitForIdleAsync();
        }
        finally { fixture.Observer.Applied = null; }
        Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
        Assert.AreEqual(enabled ? 0 : 1, fixture.Library.ChartPackagesPending.Count);
        Assert.AreEqual(enabled ? 1 : 0, fixture.Library.ChartPackagesInstalled.Count);
        Assert.AreEqual(!enabled || !deleteSource, Directory.Exists(source));
        using (LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly())
        {
            Assert.AreEqual(enabled ? 0 : 1, db.Table<LR2SongDBExtended.install>().Count());
            foreach (string name in new[] { "a.bms", "b.bms" })
            {
                string destination = Path.Combine(fixture.Destination, name);
                Assert.AreEqual(enabled, File.Exists(destination));
                Assert.AreEqual(enabled, db.Find<LR2SongDB.song>(destination) != null);
                Assert.AreEqual(enabled, fixture.Library.BmsCharts.Any(chart => chart.Path == destination));
            }
        }
        if (enabled)
        {
            Assert.IsTrue(File.Exists(Path.Combine(fixture.Destination, "extra.wav")));
            Assert.IsTrue(File.Exists(Path.Combine(fixture.Destination, "image.png")));
            CollectionAssert.AreEqual(new byte[] { 2 }, File.ReadAllBytes(Path.Combine(fixture.Destination, "extra.wav")));
            CollectionAssert.AreEqual(new byte[] { 3 }, File.ReadAllBytes(Path.Combine(fixture.Destination, "image.png")));
            CollectionAssert.AreEqual(new byte[] { 4, 5 }, File.ReadAllBytes(Path.Combine(fixture.Destination, "extra", "keep.bin")));
            Assert.IsNotNull(fixture.Result?.EstimatedInstallReceipt);
            Assert.IsTrue(fixture.Result.EstimatedInstallReceipt.DurableCommit);
        }
        else { Assert.AreEqual(source, fixture.Library.ChartPackagesPending.Single().path); }
        string next = fixture.WriteInput("Next", "next.bms", "next");
        Assert.IsTrue(fixture.Owner.Enqueue([next]));
        await fixture.Owner.WaitForIdleAsync();
        Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
        Assert.AreEqual(!enabled, File.Exists(Path.Combine(fixture.Destination, "next.bms")));
        Assert.AreEqual(enabled || deleteSource, Directory.Exists(next));
    }

    /// <summary>初段保留からの後段書込みも停止の実Taskを待ち、取消は開始した一パッケージを完了して次を保留に残します。</summary>
    /// <remarks>推定後の停止待ちは件数のない準備中に切り替え、推定の満杯表示を残しません。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AutomaticContinuation_WaitsForStopAndCancelsOnlyBetweenPackages(bool lr2)
    {
        var databaseScope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(databaseScope, true, true, holdPlayback: true);
        string first = fixture.WriteInput("First", "a.bms", "a");
        string second = fixture.WriteInput("Second", "b.bms", "b");
        int cancelled = 0;
        string? processedSource = null;
        fixture.Files.BeforeCopy = path =>
        {
            if ((path.StartsWith(first, StringComparison.OrdinalIgnoreCase) || path.StartsWith(second, StringComparison.OrdinalIgnoreCase))
                && Interlocked.Exchange(ref cancelled, 1) == 0)
            {
                processedSource = path.StartsWith(first, StringComparison.OrdinalIgnoreCase) ? first : second;
                fixture.Owner.CancelAll();
            }
        };
        await fixture.InitializeAsync();
        fixture.Options = fixture.CreateOptions(true, true, lr2: lr2, managed: lr2 ? fixture.Destination : null);
        var progress = new ConcurrentQueue<DropInstallQueueStatusSnapshot>();
        fixture.Owner.StatusChanged += progress.Enqueue;
        Assert.IsTrue(fixture.Owner.Enqueue([first, second]));
        Task idle = fixture.Owner.WaitForIdleAsync();
        await Task.WhenAny(fixture.PlaybackEntered.Task, idle);
        Assert.IsTrue(fixture.PlaybackEntered.Task.IsCompletedSuccessfully);
        Assert.IsFalse(idle.IsCompleted);
        Assert.IsTrue(progress.Any(snapshot => snapshot.Stage?.Kind == PackageInstallProgressKind.Estimate));
        Assert.AreEqual(new PackageInstallProgressUpdate(PackageInstallProgressKind.Prepare, string.Empty, 0, 0),
            progress.Last().Stage);
        Assert.IsTrue(fixture.Library.OperationAdmission.IsActive);
        Assert.AreEqual(lr2, fixture.Library.Lr2Synchronization.PlaylistOperationAdmission.IsActive, "後段で必要なPを先に取得し、停止Task中も保持します。");
        Assert.IsFalse(File.Exists(Path.Combine(fixture.Destination, "a.bms")));
        Assert.IsFalse(fixture.Owner.Enqueue([second]));
        fixture.ReleasePlayback.TrySetResult();
        await idle;
        Assert.AreEqual(1, cancelled);
        Assert.IsNotNull(processedSource);
        string remaining = processedSource == first ? second : first;
        string successfulChart = processedSource == first ? "a.bms" : "b.bms";
        string remainingChart = processedSource == first ? "b.bms" : "a.bms";
        Assert.IsNotNull(fixture.Failure);
        Assert.IsNotNull(fixture.Result);
        Assert.IsNull(fixture.Result.PendingCount, "取消した要求には正常終了の件数を返しません。");
        Assert.IsTrue(fixture.Result.SessionReceipt.DurableCommit);
        Assert.IsNotNull(fixture.Result.EstimatedInstallReceipt);
        Assert.IsTrue(fixture.Result.EstimatedInstallReceipt.DurableCommit);
        Assert.AreEqual(1, fixture.Result.UnprocessedPackages.Count);
        Assert.IsTrue(string.Equals(remaining, fixture.Result.UnprocessedPackages.Single().path, StringComparison.OrdinalIgnoreCase));
        Assert.IsTrue(File.Exists(Path.Combine(fixture.Destination, successfulChart)));
        Assert.IsFalse(File.Exists(Path.Combine(fixture.Destination, remainingChart)));
        Assert.IsFalse(Directory.Exists(processedSource));
        Assert.IsTrue(File.Exists(Path.Combine(remaining, remainingChart)));
        Assert.IsTrue(string.Equals(fixture.Destination, fixture.Library.ChartPackagesPending.Single().ChartEntries.Single().Chart.InstallDestination, StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual(1, fixture.Library.ChartPackagesInstalled.Count);
        Assert.AreEqual(1, fixture.Result.RegisteredPackages.Count);
        using LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
        Assert.IsNotNull(db.Find<LR2SongDB.song>(Path.Combine(fixture.Destination, successfulChart)));
        Assert.IsNull(db.Find<LR2SongDB.song>(Path.Combine(fixture.Destination, remainingChart)));
        Assert.AreEqual(1, db.Table<LR2SongDBExtended.install>().Count());
        Assert.AreEqual(0, fixture.Library.Lr2SongDbSyncRequestedVersion);
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
        Assert.IsFalse(fixture.Library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
    }

    /// <summary>後段DB失敗では全体を未確定に、確定後の保守失敗ではdurable事実を保ち、初段の通常導入、後段の元例外と回復対象を保持します。対象ごとのcommitと不完全成功公開への退行を検出します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AutomaticContinuation_RetainsFirstStageWhenSecondStageTransactionFails(bool finalizationFails)
    {
        var databaseScope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(databaseScope, true, false);
        fixture.Options = fixture.CreateOptions(true, false, keepNewPending: false);
        string normal = fixture.WriteInput("Normal", "normal.bms", "normal");
        File.WriteAllText(Path.Combine(normal, "normal.bms"), CreateValidBmsText("NewSong"), Encoding.ASCII);
        File.WriteAllBytes(Path.Combine(normal, "sound.wav"), [1]);
        string first = fixture.WriteInput("First", "a.bms", "a");
        string second = fixture.WriteInput("Second", "b.bms", "b");
        await fixture.InitializeAsync();
        if (finalizationFails) { fixture.Options = fixture.CreateOptions(true, false, keepNewPending: false, lr2: true); }
        ExecuteSongDbFixtureTransaction(fixture.Library.DatabaseScope, fixture.Database, db => db.Execute(
            "CREATE TRIGGER fail_automatic_continuation BEFORE INSERT ON " + (finalizationFails ? "maintenance" : "song") + " WHEN NEW.path = '"
            + Path.Combine(fixture.Destination, "b.bms").Replace("'", "''")
            + "' " + (finalizationFails ? "AND NEW.wav_files_existing = 1 " : "")
            + "BEGIN SELECT RAISE(ABORT, 'automatic-continuation-transaction'); END;"));
        Assert.IsTrue(fixture.Owner.Enqueue([normal, first, second]));
        await fixture.Owner.WaitForIdleAsync();
        Assert.IsNotNull(fixture.Result);
        Assert.IsTrue(fixture.Result.SessionReceipt.DurableCommit);
        Assert.IsNotNull(fixture.Result.EstimatedInstallReceipt);
        Assert.AreEqual(finalizationFails, fixture.Result.EstimatedInstallReceipt.DurableCommit);
        StringAssert.Contains(fixture.Result.EstimatedInstallReceipt.PrimaryFailure.ToString(), "automatic-continuation-transaction");
        Assert.AreEqual(finalizationFails, fixture.Result.HasDurableFinalizationFailure);
        Assert.IsTrue(fixture.Result.HasDurableCommit);
        Assert.IsTrue(fixture.Result.HasRequiredFailure);
        Assert.IsNull(fixture.Result.PendingCount, "途中で確定分があっても後段失敗を正常終了扱いしません。");
        Assert.AreEqual(1, fixture.Result.RegisteredPackages.Count);
        Assert.AreEqual(1, fixture.Library.ChartPackagesInstalled.Count);
        Assert.AreEqual(2, fixture.Library.ChartPackagesPending.Count);
        Assert.IsTrue(fixture.Result.RecoveryPaths.Any(path => path.StartsWith(fixture.Destination, StringComparison.OrdinalIgnoreCase)));
        using LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
        Assert.AreEqual(1, db.Table<LR2SongDB.song>().Count(row => row.path.EndsWith("normal.bms", StringComparison.OrdinalIgnoreCase)));
        Assert.AreEqual(finalizationFails, db.Find<LR2SongDB.song>(Path.Combine(fixture.Destination, "a.bms")) != null);
        Assert.AreEqual(finalizationFails, db.Find<LR2SongDB.song>(Path.Combine(fixture.Destination, "b.bms")) != null);
        Assert.AreEqual(finalizationFails ? 0 : 2, db.Table<LR2SongDBExtended.install>().Count());
    }

    /// <summary>通常検出で単体となったA/Bは同じ宛先でも範囲を広げず、別保留の子Cを保護します。別宛先と残存整理ON/OFFでも実FS・song/install・保留状態を確認し、後続の明示C導入へ接続します。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task AutomaticContinuation_PreservesDetectedFileScopesAndChildPending(bool differentDestinations, bool deleteSource)
    {
        var databaseScope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(databaseScope, true, deleteSource,
            destinationSounds: differentDestinations ? ["a.wav"] : ["a.wav", "b.wav"], differentDestinations: differentDestinations);
        string source = fixture.WriteInput(Path.Combine("Import", "P"), "a.bms", "a");
        fixture.WriteInput(Path.Combine("Import", "P"), "b.bms", "b");
        string[] sourcePaths = [Path.Combine(source, "a.bms"), Path.Combine(source, "b.bms")];
        foreach (string path in sourcePaths)
        {
            File.WriteAllText(path, File.ReadAllText(path).Replace("sound.wav", Path.GetFileNameWithoutExtension(path) + ".wav"), Encoding.ASCII);
        }
        byte[][] originalBytes = sourcePaths.Select(File.ReadAllBytes).ToArray();
        string child = fixture.WriteInput(Path.Combine("Import", "P", "Child"), "c.bms", "c");
        string childChart = Path.Combine(child, "c.bms");
        File.WriteAllText(childChart, File.ReadAllText(childChart).Replace("sound.wav", "c.wav"), Encoding.ASCII);
        File.WriteAllBytes(Path.Combine(child, "c.wav"), [7, 8, 9]);
        string secondDestination = differentDestinations ? Path.Combine(fixture.LibraryRoot, "SecondSong") : fixture.Destination;
        string[] destinationPaths = [Path.Combine(fixture.Destination, "a.bms"), Path.Combine(secondDestination, "b.bms")];
        await fixture.InitializeAsync();
        CapturedPendingInput? childBefore = null;
        fixture.Observer.Applied = () =>
        {
            if (childBefore != null) { return; }
            CollectionAssert.AreEquivalent(new[] { sourcePaths[0], sourcePaths[1], child },
                fixture.Library.ChartPackagesPending.Select(package => package.path).ToArray());
            using LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
            childBefore = new CapturedPendingInput(fixture.Library.ChartPackagesPending.Single(package => package.path == child), db);
        };
        try
        {
            Assert.IsTrue(fixture.Owner.Enqueue([Path.Combine(fixture.Root, "Import")]));
            await fixture.Owner.WaitForIdleAsync();
        }
        finally { fixture.Observer.Applied = null; }
        Assert.IsNotNull(childBefore, "保留登録後・後段導入前の実推定適用を観測します。");
        Assert.IsNotNull(fixture.Result);
        Assert.IsNotNull(fixture.Result.EstimatedInstallReceipt);
        Assert.IsTrue(fixture.Result.EstimatedInstallReceipt.DurableCommit);
        Assert.AreEqual(1, fixture.Result.EstimatedInstallReceipt.ApplyCounts.InstalledTargetApplyCount, "成功分は一つの導入sessionへ集約します。");
        Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
        Assert.AreEqual(2, fixture.Library.ChartPackagesInstalled.Count);
        Assert.AreEqual(1, fixture.Library.ChartPackagesPending.Count);
        using (LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly())
        {
            for (int index = 0; index < sourcePaths.Length; index++)
            {
                CollectionAssert.AreEqual(originalBytes[index], File.ReadAllBytes(destinationPaths[index]));
                Assert.IsNotNull(db.Find<LR2SongDB.song>(destinationPaths[index]));
                Assert.IsTrue(fixture.Library.BmsCharts.Any(chart => chart.Path == destinationPaths[index]));
                Assert.IsTrue(fixture.Library.ChartPackagesInstalled.Any(package => package.ChartEntries.Any(entry => entry.Chart.Path == destinationPaths[index])));
                Assert.IsFalse(fixture.Library.ChartPackagesPending.Any(package => package.path == sourcePaths[index]));
                Assert.IsFalse(db.Table<LR2SongDBExtended.install>().Any(row => row.path == sourcePaths[index]));
                Assert.IsFalse(File.Exists(sourcePaths[index]));
            }
            childBefore.AssertUnchanged(fixture.Library, db);
            Assert.AreEqual(1, db.Table<LR2SongDBExtended.install>().Count());
            Assert.IsFalse(db.Table<LR2SongDB.song>().Any(row => row.path == childChart));
        }
        foreach (string destination in new[] { fixture.Destination, secondDestination }.Distinct())
        {
            Assert.IsFalse(File.Exists(Path.Combine(destination, "c.bms")));
            Assert.IsFalse(File.Exists(Path.Combine(destination, "c.wav")));
            Assert.IsFalse(Directory.Exists(Path.Combine(destination, "Child")));
        }
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
        // Cを明示選択する新しい要求は、前回の兄弟導入に消費されず正常に完了します。
        Assert.IsTrue(fixture.Library.SetPendingInstallDestination(childBefore.Package.ChartEntries.Single(), fixture.Destination, isOwnedChartEdit: false, notices: new LibraryOperationNotices()));
        var manualProgress = new List<InstallEstimationProgressSnapshot>();
        void ObserveManualProgress(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(BMSLibrary.InstallEstimationProgressVersion))
            {
                manualProgress.Add(fixture.Library.GetInstallEstimationProgressSnapshot());
            }
        }
        fixture.Library.PropertyChanged += ObserveManualProgress;
        PendingInstallBatchResult followup;
        try
        {
            followup = fixture.Library.InstallPendingPackagesToEstimatedDestinationsWithReceipt([childBefore.Package], new LibraryOperationNotices());
        }
        finally { fixture.Library.PropertyChanged -= ObserveManualProgress; }
        await fixture.Owner.WaitForIdleAsync();
        Assert.IsTrue(followup.SessionReceipt.DurableCommit);
        Assert.IsFalse(followup.SessionReceipt.HasRequiredFailure);
        Assert.IsTrue(manualProgress.First().IsActive);
        Assert.AreEqual(InstallEstimationProgressSource.ManualReestimate, manualProgress.First().Source);
        Assert.AreEqual(new PackageInstallProgressUpdate(PackageInstallProgressKind.InstallEstimated, child, 0, 1, fixture.Destination), manualProgress.First().Stage);
        Assert.IsTrue(manualProgress.Any(snapshot => snapshot.Stage?.Kind == PackageInstallProgressKind.FinalizeInstall));
        Assert.IsFalse(manualProgress.Last().IsActive);
        Assert.IsNull(manualProgress.Last().Stage);
        Assert.IsFalse(fixture.Library.ChartPackagesPending.Contains(childBefore.Package));
        CollectionAssert.AreEqual(childBefore.ChartBytes, File.ReadAllBytes(Path.Combine(fixture.Destination, "c.bms")));
        CollectionAssert.AreEqual(new byte[] { 7, 8, 9 }, File.ReadAllBytes(Path.Combine(fixture.Destination, "c.wav")));
        using LR2SongDBExtended after = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
        Assert.IsNotNull(after.Find<LR2SongDB.song>(Path.Combine(fixture.Destination, "c.bms")));
        Assert.IsFalse(after.Table<LR2SongDBExtended.install>().Any(row => row.path == child));
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
    }

    /// <summary>通常登録した別保留の元入力と現在値を、後段導入前後で照合します。</summary>
    private sealed class CapturedPendingInput
    {
        internal ChartPackage Package { get; }
        internal byte[] ChartBytes { get; }
        private readonly string path;
        private readonly string chartPath;
        private readonly bool deleteParent;
        private readonly PendingEstimateDeferredReason deferredReason;
        private readonly ChartFile chart;
        private readonly PackageChartInstallDestinationState destination;
        private readonly ChartWarning[] warnings;
        private readonly byte[] audioBytes;
        private readonly string installPath;
        private readonly bool installDeleteParent;

        internal CapturedPendingInput(ChartPackage package, LR2SongDBExtended db)
        {
            Package = package;
            path = package.path;
            deleteParent = package.delete_parent;
            deferredReason = package.DeferredEstimateReason;
            PackageChartEntry entry = package.ChartEntries.Single();
            chart = entry.Chart;
            chartPath = entry.Chart.Path;
            ChartBytes = File.ReadAllBytes(chartPath);
            audioBytes = File.ReadAllBytes(Path.Combine(path, "c.wav"));
            destination = entry.CaptureInstallDestinationState();
            warnings = entry.Chart.Warnings.ToArray();
            LR2SongDBExtended.install row = db.Table<LR2SongDBExtended.install>().Single(row => row.path == path);
            installPath = row.path;
            installDeleteParent = row.delete_parent;
        }

        internal void AssertUnchanged(BMSLibrary library, LR2SongDBExtended db)
        {
            Assert.IsTrue(library.ChartPackagesPending.Contains(Package));
            Assert.AreEqual(path, Package.path);
            Assert.AreEqual(deleteParent, Package.delete_parent);
            Assert.AreEqual(deferredReason, Package.DeferredEstimateReason);
            PackageChartEntry entry = Package.ChartEntries.Single();
            Assert.AreEqual(chartPath, entry.Chart.Path);
            Assert.AreEqual(chart.Md5, entry.Chart.Md5);
            Assert.AreEqual(chart.Status, entry.Chart.Status);
            Assert.AreEqual(chart.WAVHealth, entry.Chart.WAVHealth);
            CollectionAssert.AreEqual(ChartBytes, File.ReadAllBytes(chartPath));
            CollectionAssert.AreEqual(audioBytes, File.ReadAllBytes(Path.Combine(path, "c.wav")));
            PackageChartInstallDestinationState current = entry.CaptureInstallDestinationState();
            Assert.AreEqual(destination.Destination, current.Destination);
            Assert.AreEqual(destination.Title, current.Title);
            Assert.AreEqual(destination.Artist, current.Artist);
            CollectionAssert.AreEqual(destination.Suggestions.ToArray(), current.Suggestions.ToArray());
            CollectionAssert.AreEqual(warnings, entry.Chart.Warnings.ToArray());
            LR2SongDBExtended.install row = db.Table<LR2SongDBExtended.install>().Single(row => row.path == path);
            Assert.AreEqual(installPath, row.path);
            Assert.AreEqual(installDeleteParent, row.delete_parent);
        }
    }

    /// <summary>管理出力と交差して子譜面の整理を拒否した後、独立作品の再生停止中にPを解放しても、拒否作品は元配置のまま保留・未処理となり、同じ取込みの推定・導入へ進みません。</summary>
    /// <remarks>新規配置前の停止待ちは件数のない準備中とし、直前の確認の満杯表示を残しません。</remarks>
    [TestMethod]
    public async Task AutomaticContinuation_RegistersBusyNestedPackageWithoutEstimationAfterPlaylistRelease()
    {
        var databaseScope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(databaseScope, true, false, holdPlayback: true, nestedAudio: true);
        string managed = Path.Combine(fixture.Root, "Managed");
        string source = Path.Combine(managed, "Crossing");
        string subfolder = fixture.WriteInput(Path.Combine("Managed", "Crossing", "sub"), "new.bms", "new");
        string chart = Path.Combine(subfolder, "new.bms");
        byte[] original = File.ReadAllBytes(chart);
        File.Copy(Path.Combine(fixture.Destination, "owned.bms"), Path.Combine(source, "owned.bms"));
        File.WriteAllBytes(Path.Combine(source, "sound.wav"), [1]);
        string normal = fixture.WriteInput("Independent", "independent.bms", "independent");
        File.WriteAllText(Path.Combine(normal, "independent.bms"), CreateValidBmsText("Independent"), Encoding.ASCII);
        File.WriteAllBytes(Path.Combine(normal, "sound.wav"), [2]);
        await fixture.InitializeAsync();
        fixture.Options = fixture.CreateOptions(true, false, keepNewPending: false, lr2: true, managed: managed);

        var progress = new ConcurrentQueue<DropInstallQueueStatusSnapshot>();
        fixture.Owner.StatusChanged += progress.Enqueue;
        Assert.IsTrue(fixture.Library.Lr2Synchronization.PlaylistOperationAdmission.TryEnter(out IDisposable held));
        Task idle;
        try
        {
            Assert.IsTrue(fixture.Owner.Enqueue([source, normal]));
            idle = fixture.Owner.WaitForIdleAsync();
            await Task.WhenAny(fixture.PlaybackEntered.Task, idle);
            Assert.IsTrue(fixture.PlaybackEntered.Task.IsCompletedSuccessfully);
            Assert.IsFalse(idle.IsCompleted);
            Assert.IsTrue(progress.Any(snapshot => snapshot.Stage?.Kind == PackageInstallProgressKind.Classify));
            Assert.AreEqual(new PackageInstallProgressUpdate(PackageInstallProgressKind.Prepare, string.Empty, 0, 0),
                progress.Last().Stage);
        }
        finally
        {
            held.Dispose();
            fixture.ReleasePlayback.TrySetResult();
        }
        await idle;

        Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
        Assert.IsNotNull(fixture.Result);
        Assert.IsFalse(fixture.Result.HasRequiredFailure);
        ChartPackage pending = fixture.Library.ChartPackagesPending.Single();
        Assert.AreEqual(source, pending.path);
        Assert.AreSame(pending, fixture.Result.UnprocessedPackages.Single());
        ChartFile child = pending.ChartEntries.Single(entry => entry.Chart.Path == chart).Chart;
        Assert.IsTrue(child.Warnings.Any(warning => warning.Kind == ChartWarningKind.NestedChartFileInPackage));
        Assert.IsTrue(child.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
        CollectionAssert.AreEqual(original, File.ReadAllBytes(chart));
        Assert.IsFalse(File.Exists(Path.Combine(source, "new.bms")));
        Assert.IsFalse(File.Exists(Path.Combine(fixture.Destination, "sub", "new.bms")));
        Assert.IsEmpty(fixture.Observer.PreparedPaths);
        Assert.IsNull(fixture.Result.EstimatedInstallReceipt);
        Assert.AreEqual(1, fixture.Playback.StopCount);
        Assert.IsTrue(File.Exists(Path.Combine(fixture.LibraryRoot, "Independent", "independent.bms")));
    }

    /// <summary>交差するXだけをBusyで保留し、独立A/Bを一バッチで確定します。未処理を警告し、P解放後にXを再実行しません。</summary>
    [TestMethod]
    public async Task AutomaticContinuation_ExcludesOnlyPlaylistBusyTargetWithoutReplay()
    {
        var databaseScope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(databaseScope, true, false);
        string crossing = fixture.WriteInput(Path.Combine("Managed", "X"), "x.bms", "x");
        string first = fixture.WriteInput("A", "a.bms", "a");
        string second = fixture.WriteInput("B", "b.bms", "b");
        await fixture.InitializeAsync();
        fixture.Options = fixture.CreateOptions(true, false, lr2: true, managed: Path.Combine(fixture.Root, "Managed"));
        Assert.IsTrue(fixture.Library.Lr2Synchronization.PlaylistOperationAdmission.TryEnter(out IDisposable held));
        try
        {
            Assert.IsTrue(fixture.Owner.Enqueue([crossing, first, second]));
            await fixture.Owner.WaitForIdleAsync();
            Assert.IsNotNull(fixture.Result, fixture.Failure?.Exception.ToString());
            Assert.IsNotNull(fixture.Result.EstimatedInstallReceipt, fixture.Result.EstimationFailure?.ToString());
            Assert.IsTrue(fixture.Result.EstimatedInstallReceipt.DurableCommit);
            Assert.AreEqual(1, fixture.Result.EstimatedInstallReceipt.ApplyCounts.InstalledTargetApplyCount);
            Assert.IsTrue(string.Equals(crossing, fixture.Result.UnprocessedPackages.Single().path, StringComparison.OrdinalIgnoreCase));
            Assert.IsTrue(string.Equals(crossing, fixture.Library.ChartPackagesPending.Single().path, StringComparison.OrdinalIgnoreCase));
            Assert.AreEqual(2, fixture.Library.ChartPackagesInstalled.Count);
            Assert.IsFalse(fixture.Result.HasRequiredFailure);
            UiMessageRequest? report = FileDbMutationReport.CreatePackageInstall("playlist-busy-install", fixture.Result);
            Assert.IsNotNull(report);
            Assert.AreEqual(System.Windows.MessageBoxImage.Exclamation, report.Icon);
            StringAssert.Contains(report.MessageBoxText, string.Format(BeMusicSeeker.Properties.Resources.PackageInstallReport_Unprocessed, 1));
        }
        finally { held.Dispose(); }
        Assert.IsTrue(File.Exists(Path.Combine(crossing, "x.bms")));
        Assert.IsFalse(File.Exists(Path.Combine(fixture.Destination, "x.bms")));
        Assert.IsTrue(File.Exists(Path.Combine(fixture.Destination, "a.bms")));
        Assert.IsTrue(File.Exists(Path.Combine(fixture.Destination, "b.bms")));
        Assert.AreEqual(1, fixture.Library.ChartPackagesPending.Count);
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
        Assert.IsFalse(fixture.Library.Lr2Synchronization.PlaylistOperationAdmission.IsActive);
    }

    /// <summary>同期記録がないLR2の実DBで、通常導入の初段と後段の確定分を局所反映します。推定失敗・取消・補償済みの物理失敗でも先行確定分と元原因を残し、全体同期を要求・記録しません。</summary>
    [TestMethod]
    [DataRow(0)] // 正常後段と同じDBでの次の導入。
    [DataRow(1)] // 初段成功後の推定失敗。
    [DataRow(2)] // 初段成功後の推定取消。
    [DataRow(3)] // 後段の先行成功後の取消。
    [DataRow(4)] // 後段の先行成功後の物理失敗。
    public async Task AutomaticContinuation_PersistsCommittedStagesWithoutFullSync(int failureKind)
    {
        var databaseScope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(databaseScope, true, false);
        string normal = fixture.WriteInput("Normal", "normal.bms", "normal");
        File.WriteAllText(Path.Combine(normal, "normal.bms"), CreateValidBmsText("NewSong"), Encoding.ASCII);
        File.WriteAllBytes(Path.Combine(normal, "sound.wav"), [1]);
        string first = fixture.WriteInput("First", "a.bms", "a");
        string second = fixture.WriteInput("Second", "b.bms", "b");
        await fixture.InitializeAsync();
        fixture.Options = fixture.CreateOptions(true, false, keepNewPending: false, lr2: true);
        ExecuteSongDbFixtureTransaction(databaseScope, fixture.Database, db =>
        {
            BmsLibraryDbGateway.EnsureLr2SongDbSyncStatusSchema(db);
            Assert.IsNull(db.Find<LR2SongDBExtended.lr2_song_db_sync_status>(Lr2SongDbSyncStatusService.DefaultStatusName));
        });
        var expected = new IOException("automatic-estimation-failure");
        if (failureKind == 1) { fixture.Observer.Applied = () => throw expected; }
        if (failureKind == 2) { fixture.Observer.Applied = fixture.Owner.CancelAll; }
        int cancelled = 0;
        string successfulChart = "a.bms";
        string? firstPhysicalSource = null;
        if (failureKind == 3)
        {
            fixture.Files.BeforeCopy = path =>
            {
                if ((path.StartsWith(first, StringComparison.OrdinalIgnoreCase) || path.StartsWith(second, StringComparison.OrdinalIgnoreCase))
                    && Interlocked.Exchange(ref cancelled, 1) == 0)
                {
                    successfulChart = path.StartsWith(first, StringComparison.OrdinalIgnoreCase) ? "a.bms" : "b.bms";
                    fixture.Owner.CancelAll();
                }
            };
        }
        if (failureKind == 4)
        {
            fixture.Files.BeforeCopy = path =>
            {
                string? source = path.StartsWith(first, StringComparison.OrdinalIgnoreCase) ? first
                    : path.StartsWith(second, StringComparison.OrdinalIgnoreCase) ? second : null;
                if (source == null) { return; }
                firstPhysicalSource ??= source;
                successfulChart = firstPhysicalSource == first ? "a.bms" : "b.bms";
                if (source != firstPhysicalSource) { throw new IOException("automatic-second-package-physical"); }
            };
        }
        Assert.IsTrue(fixture.Owner.Enqueue([normal, first, second]));
        await fixture.Owner.WaitForIdleAsync();
        Assert.IsNotNull(fixture.Result);
        Assert.IsTrue(fixture.Result.SessionReceipt.DurableCommit);
        Assert.AreEqual(failureKind != 0, fixture.Result.HasRequiredFailure);
        Assert.AreEqual(0, fixture.Library.Lr2SongDbSyncRequestedVersion);
        Assert.AreEqual(0, fixture.Library.Lr2SongDbSyncCompletedVersion);
        if (failureKind == 1) { Assert.AreSame(expected, fixture.Result.EstimationFailure); }
        if (failureKind is 2 or 3)
        {
            Assert.IsTrue(fixture.Result.EstimationFailure is OperationCanceledException
                || fixture.Result.WorkflowFailures.OfType<OperationCanceledException>().Any());
        }
        using (LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly())
        {
            string normalDestination = Path.Combine(fixture.LibraryRoot, "NewSong");
            Assert.IsNotNull(db.Find<LR2SongDB.song>(Path.Combine(normalDestination, "normal.bms")));
            Assert.IsNull(db.Find<LR2SongDBExtended.lr2_song_db_sync_status>(Lr2SongDbSyncStatusService.DefaultStatusName));
            foreach (string name in new[] { "a.bms", "b.bms" })
            {
                bool installed = failureKind == 0 || (failureKind is 3 or 4 && name == successfulChart);
                Assert.AreEqual(installed, db.Find<LR2SongDB.song>(Path.Combine(fixture.Destination, name)) != null);
            }
            string[] folderPaths = db.Table<LR2SongDB.folder>().ToList().Select(row => Path.TrimEndingDirectorySeparator(row.path)).ToArray();
            CollectionAssert.Contains(folderPaths, normalDestination);
            if (failureKind is 0 or 3 or 4) { CollectionAssert.Contains(folderPaths, fixture.Destination); }
            if (failureKind == 4)
            {
                Assert.AreEqual(2, fixture.Result.RegisteredPackages.Count);
                Assert.IsNotNull(fixture.Result.EstimatedInstallReceipt);
                Assert.IsNotNull(fixture.Result.EstimatedInstallReceipt.PhysicalFailure);
                StringAssert.Contains(fixture.Result.EstimatedInstallReceipt.PhysicalFailure.ToString(), "automatic-second-package-physical");
                Assert.IsFalse(fixture.Result.ManualRecoveryRequired);
            }
        }
        if (failureKind == 0)
        {
            PackageInstallCommandResult firstResult = fixture.Result;
            string followup = fixture.WriteInput("Followup", "followup.bms", "followup");
            Assert.IsTrue(fixture.Owner.Enqueue([followup]));
            await fixture.Owner.WaitForIdleAsync();
            Assert.IsNotNull(fixture.Result);
            Assert.AreNotSame(firstResult, fixture.Result, "二回目の実終端結果を観測します。");
            Assert.IsNull(fixture.Failure);
            Assert.IsFalse(fixture.Result.HasRequiredFailure);
            Assert.IsNull(fixture.Result.EstimationFailure);
            Assert.AreEqual(0, fixture.Result.WorkflowFailures.Count);
            Assert.IsNotNull(fixture.Result.EstimatedInstallReceipt);
            Assert.IsTrue(fixture.Result.EstimatedInstallReceipt.DurableCommit);
            Assert.IsTrue(File.Exists(Path.Combine(fixture.Destination, "followup.bms")));
            using (LR2SongDBExtended verify = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly())
            {
                Assert.IsNotNull(verify.Find<LR2SongDB.song>(Path.Combine(fixture.Destination, "followup.bms")));
                Assert.IsNull(verify.Find<LR2SongDBExtended.lr2_song_db_sync_status>(Lr2SongDbSyncStatusService.DefaultStatusName));
            }
            Assert.AreEqual(0, fixture.Library.Lr2SongDbSyncRequestedVersion);
            Assert.IsNull(FileDbMutationReport.CreatePackageInstall("followup-install", fixture.Result));
        }
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
    }

    /// <summary>後段開始時は未所持の二候補でも、先行成功した同hashを二重導入せず後続を片付けのみへ接続します。別入力元の以前から設定済みの未所持保留は、今回の自動確定へ含めず実元・推定先・保留DB行を維持します。</summary>
    [TestMethod]
    public async Task AutomaticContinuation_ReclassifiesLaterOwnedCandidateInsideSingleBatch()
    {
        var databaseScope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(databaseScope, false, true);
        string existingSource = fixture.WriteInput("ExistingPending", "previous.bms", "independent-previous");
        string existingFile = Path.Combine(existingSource, "previous.bms");
        byte[] existingBytes = File.ReadAllBytes(existingFile);
        string first = fixture.WriteInput("First", "shared.bms", "same");
        string second = fixture.WriteInput("Second", "shared.bms", "same");
        await fixture.InitializeAsync();
        // 先の実取り込みで設定済みの保留DB行を作り、次のON操作が今回外を遡及導入しないことを確認します。
        Assert.IsTrue(fixture.Owner.Enqueue([existingSource]));
        await fixture.Owner.WaitForIdleAsync();
        Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
        ChartPackage existingPending = fixture.Library.ChartPackagesPending.Single();
        string existingPendingPath = existingPending.path;
        string existingDestination = existingPending.ChartEntries.Single().Chart.InstallDestination;
        string existingHash = existingPending.ChartEntries.Single().Chart.Md5;
        Assert.AreEqual(fixture.Destination, existingDestination);
        Assert.IsFalse(fixture.Library.BmsCharts.Any(chart => chart.Md5 == existingHash));
        LR2SongDBExtended.install originalRow;
        using (LR2SongDBExtended before = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly())
        {
            originalRow = before.Table<LR2SongDBExtended.install>().Single();
            Assert.AreEqual(existingPendingPath, originalRow.path);
            Assert.AreEqual(0, before.Table<LR2SongDB.song>().Count(row => row.hash == existingHash));
        }
        fixture.Options = fixture.CreateOptions(true, true);
        Assert.IsTrue(fixture.Owner.Enqueue([first, second]));
        await fixture.Owner.WaitForIdleAsync();
        Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
        Assert.IsNotNull(fixture.Result);
        Assert.IsNotNull(fixture.Result.EstimatedInstallReceipt);
        Assert.IsTrue(fixture.Result.EstimatedInstallReceipt.DurableCommit);
        Assert.AreEqual(1, fixture.Result.EstimatedInstallReceipt.ApplyCounts.InstalledTargetApplyCount);
        ChartPackage remaining = fixture.Library.ChartPackagesPending.Single();
        Assert.AreEqual(existingPendingPath, remaining.path);
        Assert.AreEqual(existingDestination, remaining.ChartEntries.Single().Chart.InstallDestination);
        Assert.AreEqual(existingHash, remaining.ChartEntries.Single().Chart.Md5);
        Assert.AreEqual(1, fixture.Library.ChartPackagesInstalled.Count);
        Assert.AreEqual(1, fixture.Result.RegisteredPackages.Count);
        Assert.IsFalse(Directory.Exists(first));
        Assert.IsFalse(Directory.Exists(second));
        Assert.IsTrue(File.Exists(Path.Combine(fixture.Destination, "shared.bms")));
        CollectionAssert.AreEqual(existingBytes, File.ReadAllBytes(existingFile));
        Assert.IsFalse(File.Exists(Path.Combine(existingDestination, "previous.bms")));
        Assert.IsFalse(fixture.Library.BmsCharts.Any(chart => chart.Md5 == existingHash));
        using LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
        Assert.AreEqual(1, db.Table<LR2SongDB.song>().Count(row => row.path.EndsWith("shared.bms", StringComparison.OrdinalIgnoreCase)));
        Assert.AreEqual(0, db.Table<LR2SongDB.song>().Count(row => row.hash == existingHash));
        LR2SongDBExtended.install remainingRow = db.Table<LR2SongDBExtended.install>().Single();
        Assert.AreEqual(originalRow.path, remainingRow.path);
        Assert.AreEqual(originalRow.delete_parent, remainingRow.delete_parent);
    }

    /// <summary>新設定ONでも手動推定の実適用だけからは導入を開始せず、保留と元ファイルを維持します。</summary>
    [TestMethod]
    public async Task AutomaticContinuation_DoesNotRunAfterManualEstimation()
    {
        var databaseScope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(databaseScope, false, false);
        string source = fixture.WriteInput("Manual", "manual.bms", "manual");
        await fixture.InitializeAsync();
        Assert.IsTrue(fixture.Owner.Enqueue([source]));
        await fixture.Owner.WaitForIdleAsync();
        ChartPackage pending = fixture.Library.ChartPackagesPending.Single();
        fixture.Library.RemoveInstallDestination(pending.ChartEntries, pending);
        fixture.Options = fixture.CreateOptions(true, false);
        fixture.Library.SearchEstimatedInstallationDirectory(pending);
        Assert.AreEqual(fixture.Destination, pending.ChartEntries.Single().Chart.InstallDestination);
        Assert.AreEqual(1, fixture.Library.ChartPackagesPending.Count);
        Assert.AreEqual(0, fixture.Library.ChartPackagesInstalled.Count);
        Assert.IsTrue(File.Exists(Path.Combine(source, "manual.bms")));
        Assert.IsFalse(File.Exists(Path.Combine(fixture.Destination, "manual.bms")));
    }
}
