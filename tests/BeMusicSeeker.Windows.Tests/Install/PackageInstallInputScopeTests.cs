using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Components.BmsLibraryInitializationTestSupport;
using static BeMusicSeeker.TestSupport.Components.PackageInstallComponentTestSupport;
using static BeMusicSeeker.TestSupport.Components.PackageInstallWorkflowOwnerTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PackageInstallWorkflowOwnerTests
{
    /// <summary>譜面と内包ZIPのfolder／全選択を実確保・保留登録・通常推定・後段導入へ通します。a・bは同じTITLE・ARTIST（Song／Artist）なので規則4でfolderの一式です。投入前の独立treeと照合し、ZIP自身を同梱して内部譜面を別packageへ二重生成しないことを確認します。</summary>
    /// <remarks>保留の実体は確保先に置き、取込みの表示には元フォルダのパスを使います。全選択を親にまとめる前は不定の準備中とし、取込みの総数を途中で変えません。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ProductionIngress_FullChartScopeKeepsEmbeddedArchiveWithoutSeparateExpansion(bool selectAll)
    {
        var databaseScope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(databaseScope, true, false, temporaryIngress: true, destinationSounds: ["a.wav", "b.wav"]);
        string source = fixture.WriteInput(Path.Combine("ExternalTemp", "Pack"), "a.bms", "a");
        fixture.WriteInput(Path.Combine("ExternalTemp", "Pack"), "b.bms", "b");
        foreach (string name in new[] { "a", "b" })
        {
            string path = Path.Combine(source, name + ".bms");
            File.WriteAllText(path, File.ReadAllText(path).Replace("sound.wav", name + ".wav"), Encoding.ASCII);
        }
        File.WriteAllBytes(Path.Combine(source, "embedded.zip"), CreateEmbeddedChartArchive("embedded-only.bms"));
        Dictionary<string, byte[]> expected = CaptureArchiveTree(source);
        Dictionary<string, byte[]> destinationBefore = CaptureArchiveTree(fixture.Destination);
        string[] selected = selectAll ? Directory.GetFileSystemEntries(source) : [source];
        Assert.AreEqual(selectAll ? 3 : 1, selected.Length);
        await fixture.InitializeAsync();
        int ownedBefore = fixture.Library.BmsCharts.Count;
        bool registered = false;
        string staged = Path.Combine(fixture.Root, "Ingress", "Pack");
        var progress = new ConcurrentQueue<DropInstallQueueStatusSnapshot>();
        fixture.Owner.StatusChanged += progress.Enqueue;
        fixture.Observer.Applied = () =>
        {
            if (registered) { return; }
            ChartPackage pending = fixture.Library.ChartPackagesPending.Single();
            Assert.AreEqual(staged, pending.path);
            CollectionAssert.AreEquivalent(new[] { Path.Combine(staged, "a.bms"), Path.Combine(staged, "b.bms") },
                pending.ChartEntries.Select(entry => entry.Chart.Path).ToArray());
            using LR2SongDBExtended before = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
            Assert.AreEqual(staged, before.Table<LR2SongDBExtended.install>().Single().path);
            AssertArchiveTree(expected, staged);
            registered = true;
        };
        try
        {
            DroppedInstallIngressAcquisitionResult acquisition = fixture.Owner.AcquireAndTryEnqueueDroppedPaths(selected);
            Assert.IsTrue(acquisition.Succeeded, acquisition.Exception?.ToString());
            await fixture.Owner.WaitForIdleAsync();
        }
        finally
        {
            fixture.Owner.StatusChanged -= progress.Enqueue;
            fixture.Observer.Applied = null;
        }
        Assert.IsTrue(registered, "通常登録後・後段導入前の推定適用へ到達します。");
        Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
        Assert.IsTrue(progress.First().Stage is { Kind: PackageInstallProgressKind.Prepare, Index: 0, Total: 0 });
        CollectionAssert.AreEqual(new[] { (source, 0, 1), (source, 1, 1) },
            progress.Where(snapshot => snapshot.Stage?.Kind == PackageInstallProgressKind.SourceProcessed)
                .Select(snapshot => snapshot.Stage.GetValueOrDefault())
                .Select(stage => (stage.Path, stage.Index, stage.Total)).ToArray());
        Assert.IsNotNull(fixture.Result?.EstimatedInstallReceipt);
        Assert.IsTrue(fixture.Result.EstimatedInstallReceipt.DurableCommit);
        Assert.AreEqual(1, fixture.Result.EstimatedInstallReceipt.ApplyCounts.InstalledTargetApplyCount);
        Assert.AreEqual(0, fixture.Library.ChartPackagesPending.Count);
        ChartPackage installed = fixture.Library.ChartPackagesInstalled.Single();
        CollectionAssert.AreEquivalent(new[] { Path.Combine(fixture.Destination, "a.bms"), Path.Combine(fixture.Destination, "b.bms") },
            installed.ChartEntries.Select(entry => entry.Chart.Path).ToArray());
        Assert.AreEqual(ownedBefore + 2, fixture.Library.BmsCharts.Count);
        AssertArchiveTree(destinationBefore.Concat(expected).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase), fixture.Destination);
        AssertArchiveTree(expected, source);
        using LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
        Assert.AreEqual(0, db.Table<LR2SongDBExtended.install>().Count());
        Assert.IsNotNull(db.Find<LR2SongDB.song>(Path.Combine(fixture.Destination, "a.bms")));
        Assert.IsNotNull(db.Find<LR2SongDB.song>(Path.Combine(fixture.Destination, "b.bms")));
        Assert.IsFalse(db.Table<LR2SongDB.song>().Any(row => row.path.EndsWith("embedded-only.bms", StringComparison.OrdinalIgnoreCase)));
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
    }

    /// <summary>部分譜面＋ZIPと、直下譜面なしの全ZIP選択は従来の個別展開を維持します。未選択兄弟の混入、親一式への誤統合、書庫順序の変更を実確保から保留DBまで確認します。</summary>
    /// <remarks>実コピー後も展開・取込みの表示には元入力のフルパスを使い、展開して得た別の検出対象を元書庫へ置換しないことを確認します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ProductionIngress_PartialAndChartlessArchiveSelectionsKeepSeparateExpansion(bool chartless)
    {
        var databaseScope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(databaseScope, false, false, temporaryIngress: true);
        string source = Path.Combine(fixture.Root, "ExternalTemp", "Pack");
        Directory.CreateDirectory(source);
        string firstArchive = Path.Combine(source, "first.zip");
        File.WriteAllBytes(firstArchive, CreateEmbeddedChartArchive("first.bms"));
        string[] selected;
        if (chartless)
        {
            string secondArchive = Path.Combine(source, "second.zip");
            File.WriteAllBytes(secondArchive, CreateEmbeddedChartArchive("second.bms"));
            selected = [firstArchive, secondArchive];
        }
        else
        {
            fixture.WriteInput(Path.Combine("ExternalTemp", "Pack"), "a.bms", "a");
            fixture.WriteInput(Path.Combine("ExternalTemp", "Pack"), "b.bms", "unselected");
            File.WriteAllText(Path.Combine(source, "readme.txt"), "unselected");
            selected = [Path.Combine(source, "a.bms"), firstArchive];
        }
        Dictionary<string, byte[]> expected = CaptureArchiveTree(source);
        var extractedPaths = new System.Collections.Generic.List<string>();
        fixture.Files.BeforeTimestamp = extractedPaths.Add;
        await fixture.InitializeAsync();
        var progress = new ConcurrentQueue<DropInstallQueueStatusSnapshot>();
        fixture.Owner.StatusChanged += progress.Enqueue;
        string staged = Path.Combine(fixture.Root, "Ingress", "Pack");
        try
        {
            DroppedInstallIngressAcquisitionResult acquisition = fixture.Owner.AcquireAndTryEnqueueDroppedPaths(selected);
            Assert.IsTrue(acquisition.Succeeded, acquisition.Exception?.ToString());
            await fixture.Owner.WaitForIdleAsync();
            CollectionAssert.AreEqual(selected.Select(path => Path.Combine(staged, Path.GetFileName(path))).ToArray(), acquisition.Request.Paths);
        }
        finally
        {
            fixture.Owner.StatusChanged -= progress.Enqueue;
            fixture.Files.BeforeTimestamp = null;
        }
        Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
        Assert.AreEqual(2, fixture.Library.ChartPackagesPending.Count);
        CollectionAssert.AreEqual(chartless ? new[] { "first.bms", "second.bms" } : new[] { "first.bms" }, extractedPaths.Select(Path.GetFileName).ToArray());
        PackageInstallProgressUpdate[] stages = progress.Where(snapshot => snapshot.Stage.HasValue)
            .Select(snapshot => snapshot.Stage.GetValueOrDefault()).ToArray();
        CollectionAssert.AreEqual(chartless ? selected : new[] { firstArchive },
            stages.Where(stage => stage.Kind == PackageInstallProgressKind.ArchiveExtractStarted).Select(stage => stage.Path).ToArray());
        CollectionAssert.AreEqual(selected,
            stages.Where(stage => stage.Kind == PackageInstallProgressKind.SourceProcessed && stage.Index > 0).Select(stage => stage.Path).ToArray());
        Assert.AreEqual(chartless ? Path.GetDirectoryName(extractedPaths[0]) : selected[0],
            stages.First(stage => stage.Kind == PackageInstallProgressKind.Discover).Path);
        Assert.IsFalse(fixture.Library.ChartPackagesPending.Any(package => package.path == staged));
        CollectionAssert.AreEquivalent(chartless ? new[] { "first.bms", "second.bms" } : new[] { "a.bms", "first.bms" },
            fixture.Library.ChartPackagesPending.SelectMany(package => package.ChartEntries).Select(entry => Path.GetFileName(entry.Chart.Path)).ToArray());
        if (!chartless)
        {
            Assert.IsTrue(fixture.Library.ChartPackagesPending.Any(package => package.path == Path.Combine(staged, "a.bms")));
            Assert.IsFalse(File.Exists(Path.Combine(staged, "b.bms")));
            Assert.IsFalse(File.Exists(Path.Combine(staged, "readme.txt")));
        }
        using LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
        CollectionAssert.AreEquivalent(fixture.Library.ChartPackagesPending.Select(package => package.path).ToArray(),
            db.Table<LR2SongDBExtended.install>().Select(row => row.path).ToArray());
        AssertArchiveTree(expected, source);
        Assert.AreEqual(0, fixture.Library.ChartPackagesInstalled.Count);
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
    }

    /// <summary>未選択兄弟とreadmeを残す部分file登録を同file＋独立directoryで再投入します。成功fileをdirectory探索へ渡さず、単entry・DST・DB・兄弟bytesを保持します。</summary>
    [TestMethod]
    public async Task ProductionImport_KnownFileRedropKeepsFileScopeAndDestination()
    {
        var databaseScope = new ApplicationDatabaseScope();
        var port = new ObservingInstallMutationPort();
        await using var fixture = new AutomaticContinuationFixture(databaseScope, false, false, mutationPort: port);
        string parent = fixture.WriteInput("Partial", "a.bms", "known-file");
        fixture.WriteInput("Partial", "b.bms", "unselected");
        File.WriteAllText(Path.Combine(parent, "readme.txt"), "unselected");
        // 音源・previewはなく、未選択b/readmeがあるので親promotion/全選択になりません。
        string chart = Path.Combine(parent, "a.bms");
        string independent = fixture.WriteInput("Independent", "normal.bms", "known-file-independent");
        Dictionary<string, byte[]> before = Directory.GetFiles(parent).ToDictionary(path => path, File.ReadAllBytes);
        await fixture.InitializeAsync();
        Assert.IsTrue(fixture.Owner.Enqueue([chart]));
        await fixture.Owner.WaitForIdleAsync();
        ChartPackage original = fixture.Library.ChartPackagesPending.Single();
        Assert.AreEqual(chart, original.path);
        Assert.AreEqual(1, original.ChartEntries.Count);
        bool deleteParent = original.delete_parent;
        original.ChartEntries.Single().RestoreInstallDestinationState(new PackageChartInstallDestinationState(fixture.Destination, "Kept file title", "Kept file artist", [fixture.Destination]));
        PackageChartInstallDestinationState destination = original.ChartEntries.Single().CaptureInstallDestinationState();
        Assert.IsTrue(fixture.Owner.Enqueue([chart, independent]));
        await fixture.Owner.WaitForIdleAsync();
        Assert.IsNotNull(port.LatestResult);
        Assert.IsFalse(port.LatestResult.HasRequiredFailure);
        Assert.IsTrue(port.LatestResult.HasDurableCommit);
        ChartPackage retained = fixture.Library.ChartPackagesPending.Single(package => package.path == chart);
        Assert.AreEqual(1, retained.ChartEntries.Count);
        PackageChartEntry entry = retained.ChartEntries.Single();
        Assert.AreEqual(chart, entry.Chart.Path);
        Assert.AreEqual(deleteParent, retained.delete_parent);
        Assert.AreEqual(destination.Destination, entry.Chart.InstallDestination);
        Assert.AreEqual(destination.Title, entry.Chart.InstallDestinationTitle);
        Assert.AreEqual(destination.Artist, entry.Chart.InstallDestinationArtist);
        CollectionAssert.AreEqual(destination.Suggestions.ToArray(), entry.Chart.InstallDestinationSuggestions.ToArray());
        Assert.IsTrue(fixture.Library.ChartPackagesPending.Any(package => package.path == independent));
        var gateway = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database);
        CollectionAssert.AreEquivalent(new[] { chart, independent }, gateway.LoadInstallPackages().Select(row => row.path).ToArray());
        Assert.AreEqual(deleteParent, gateway.LoadInstallPackages().Single(row => row.path == chart).delete_parent);
        foreach ((string path, byte[] bytes) in before) { CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path)); }
        Assert.AreEqual(0, fixture.Library.ChartPackagesInstalled.Count);
    }

    /// <summary>展開の有無を一意に観測できる、譜面一つだけの人工書庫を作ります。</summary>
    private static byte[] CreateEmbeddedChartArchive(string name)
    {
        using var content = new MemoryStream();
        using (var zip = new ZipArchive(content, ZipArchiveMode.Create, leaveOpen: true))
        {
            using Stream stream = zip.CreateEntry(name).Open();
            stream.Write(Encoding.ASCII.GetBytes(CreateValidBmsText("Embedded " + name)));
        }
        return content.ToArray();
    }

    /// <summary>元のfolder／中身全選択／部分選択を実materializerから実owner・port・SQLiteへ通します。a・bは同じTITLE・ARTIST（Song／Artist）なのでfolder・全選択は規則4で一式、部分選択は単体です。部分copyで隣接ファイルが消えても、確保先の見かけで全選択へ逆転させません。</summary>
    [TestMethod]
    [DataRow("folder")]
    [DataRow("all")]
    [DataRow("partial")]
    [DataRow("partial-preview")]
    [DataRow("partial-_preview")]
    public async Task ProductionIngress_PreservesOriginalSelectionAcrossPrivateCopy(string selection)
    {
        var databaseScope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(databaseScope, false, false, temporaryIngress: true);
        string source = fixture.WriteInput(Path.Combine("ExternalTemp", "Pack"), "a.bms", "a");
        fixture.WriteInput(Path.Combine("ExternalTemp", "Pack"), "b.bms", "b");
        string a = Path.Combine(source, "a.bms");
        string b = Path.Combine(source, "b.bms");
        File.WriteAllText(a, File.ReadAllText(a).Replace("sound.wav", "missing-a.wav"), Encoding.ASCII);
        File.WriteAllText(b, File.ReadAllText(b).Replace("sound.wav", "missing-b.wav"), Encoding.ASCII);
        File.WriteAllText(Path.Combine(source, "readme.txt"), "unselected");
        string sub = Path.Combine(source, "sub");
        Directory.CreateDirectory(sub);
        File.WriteAllBytes(Path.Combine(sub, "omakefile.txt"), [7, 4]);
        string previewName = selection == "partial-_preview" ? "_preview.wav" : "preview.ogg";
        if (selection is "partial-preview" or "partial-_preview") { File.WriteAllBytes(Path.Combine(source, previewName), [9]); }
        string[] selected = selection switch { "folder" => [source], "all" => Directory.GetFileSystemEntries(source), _ => [a, b] };
        await fixture.InitializeAsync();
        DroppedInstallIngressAcquisitionResult acquisition = fixture.Owner.AcquireAndTryEnqueueDroppedPaths(selected);
        Assert.IsTrue(acquisition.Succeeded, acquisition.Exception?.ToString());
        await fixture.Owner.WaitForIdleAsync();
        Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
        string staged = Path.Combine(fixture.Root, "Ingress", "Pack");
        bool partial = selection.StartsWith("partial", StringComparison.Ordinal);
        string[] expectedPackages = partial ? [Path.Combine(staged, "a.bms"), Path.Combine(staged, "b.bms")] : [staged];
        CollectionAssert.AreEquivalent(expectedPackages, fixture.Library.ChartPackagesPending.Select(package => package.path).ToArray());
        using LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
        CollectionAssert.AreEquivalent(expectedPackages, db.Table<LR2SongDBExtended.install>().Select(row => row.path).ToArray());
        foreach (string name in new[] { "a.bms", "b.bms" })
        { CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(source, name)), File.ReadAllBytes(Path.Combine(staged, name))); }
        Assert.AreEqual(!partial, File.Exists(Path.Combine(staged, "readme.txt")));
        Assert.AreEqual(!partial, File.Exists(Path.Combine(staged, "sub", "omakefile.txt")));
        Assert.IsFalse(File.Exists(Path.Combine(staged, previewName)));
        if (selection is "partial-preview" or "partial-_preview")
        { CollectionAssert.AreEqual(new byte[] { 9 }, File.ReadAllBytes(Path.Combine(source, previewName))); }
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
    }

    /// <summary>同物理入力の二回の実取込みで、完全読取時だけ旧BMS/BMSON単体を一式へ登録置換します。DST非継承・同内容の指定文字コード保持・無関係保留を確認し、読取り・準備後取消・実DB失敗では旧群を先行変更しません。</summary>
    /// <remarks>a.bmsはwindows-1252のバイト列で書き、指定文字コードを引き継いだ2回目の発見でbmsonと同じTITLE「Café」・ARTISTになるため規則4で一式です。両譜面とも旧保留なので一式への統合だけでは今回の保留数は増えません。preview音声は1回目の部分選択を昇格させるので使いません。</remarks>
    [TestMethod]
    [DataRow("success", false)]
    [DataRow("success", true)]
    [DataRow("read", false)]
    [DataRow("read-missing", false)]
    [DataRow("cancel", false)]
    [DataRow("database", false)]
    public async Task ProductionImport_ReplacesSamePhysicalPendingScopeOnlyAfterAcceptedCompleteRead(string failureKind, bool selectAll)
    {
        var databaseScope = new ApplicationDatabaseScope();
        var port = new ObservingInstallMutationPort();
        await using var fixture = new AutomaticContinuationFixture(databaseScope, false, false, mutationPort: port);
        string source = fixture.WriteInput("Reimport", "a.bms", "a");
        string a = Path.Combine(source, "a.bms");
        File.WriteAllText(a, CreateValidBmsText("Café").Replace("sound.wav", "missing-a.wav"), Encoding.GetEncoding("windows-1252"));
        string b = Path.Combine(source, "b.bmson");
        File.WriteAllText(b, "{\"version\":\"1.0.0\",\"info\":{\"title\":\"Café\",\"artist\":\"Artist\"},\"sound_channels\":[{\"name\":\"missing-b.wav\",\"notes\":[{\"x\":1,\"y\":0,\"l\":0}]}]}", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(source, "readme.txt"), "unselected");
        string unrelated = fixture.WriteInput("Unrelated", "other.bms", "other");
        byte[] aBytes = File.ReadAllBytes(a);
        byte[] bBytes = File.ReadAllBytes(b);
        await fixture.InitializeAsync();
        Assert.IsTrue(fixture.Owner.Enqueue([a, b, unrelated]));
        await fixture.Owner.WaitForIdleAsync();
        Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
        ChartPackage[] originals = fixture.Library.ChartPackagesPending.ToArray();
        CollectionAssert.AreEquivalent(new[] { a, b, unrelated }, originals.Select(package => package.path).ToArray());
        ChartPackage first = originals.Single(package => package.path == a);
        ChartPackage other = originals.Single(package => package.path == unrelated);
        PackageChartEntry oldEntry = first.ChartEntries.Single();
        ChartFile specified = BmsChartFileParser.ApplyEncoding(ChartFileContentReader.ReadSnapshot(a), oldEntry.Chart, "windows-1252") with
        {
            ResourceHealthMaintenanceSnapshot = oldEntry.Chart.ResourceHealthMaintenanceSnapshot with { Encoding = "windows-1252", EncodingFixed = true }
        };
        oldEntry.ApplyCommittedEncoding(specified);
        oldEntry.RestoreInstallDestinationState(new PackageChartInstallDestinationState(fixture.Destination, "Previous", "Previous", [fixture.Destination]));
        string expectedTitle = oldEntry.Chart.Title;
        string[] originalRows;
        using (LR2SongDBExtended before = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly())
        { originalRows = before.Table<LR2SongDBExtended.install>().Select(row => row.path + "|" + row.delete_parent).ToArray(); }
        string? independent = null;
        using var cancellation = new CancellationTokenSource();
        FileStream? held = null;
        try
        {
            if (failureKind.StartsWith("read", StringComparison.Ordinal))
            {
                held = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.None);
                independent = fixture.WriteInput("Independent", "new.bms", "independent");
                if (failureKind == "read-missing") { File.Delete(b); }
            }
            if (failureKind == "database")
            {
                ExecuteSongDbFixtureTransaction(fixture.Library.DatabaseScope, fixture.Database, db => db.Execute(
                    "CREATE TRIGGER fail_scope_replacement BEFORE INSERT ON install WHEN NEW.path = '" + source.Replace("'", "''") + "' BEGIN SELECT RAISE(ABORT, 'scope-replacement'); END;"));
            }
            if (failureKind == "cancel")
            {
                File.WriteAllBytes(Path.Combine(source, "missing-a.wav"), [1]);
                File.WriteAllBytes(Path.Combine(source, "missing-b.wav"), [2]);
                fixture.Options = fixture.CreateOptions(false, false, keepNewPending: false);
                PackageInstallCommandResult canceled = await fixture.Library.InstallChartPackagesAutoWithProgressAsync([source], cancellation.Token,
                    new ScopeProgressWriter(), new LibraryOperationNotices(), beforePhysicalMutation: () => { cancellation.Cancel(); return Task.CompletedTask; });
                Assert.IsTrue(cancellation.IsCancellationRequested, "準備した実候補が停止境界へ到達します。");
                Assert.IsTrue(canceled.WorkflowFailures.Any(failure => failure is OperationCanceledException));
            }
            else
            {
                string[] selected = selectAll ? Directory.GetFileSystemEntries(source) : independent == null ? [source] : [source, independent];
                Assert.IsTrue(fixture.Owner.Enqueue(selected));
                await fixture.Owner.WaitForIdleAsync();
            }
        }
        finally { held?.Dispose(); }
        using LR2SongDBExtended after = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
        if (failureKind == "success")
        {
            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            Assert.AreEqual(2, port.CompletedCount);
            Assert.IsNotNull(port.LatestResult);
            Assert.AreEqual(0, port.LatestResult.PendingCount);
            ChartPackage replacement = fixture.Library.ChartPackagesPending.Single(package => package.path == source);
            Assert.AreEqual(2, replacement.ChartEntries.Count);
            Assert.IsTrue(replacement.ChartEntries.All(entry => string.IsNullOrWhiteSpace(entry.Chart.InstallDestination)));
            PackageChartEntry current = replacement.ChartEntries.Single(entry => entry.Chart.Path == a);
            Assert.AreEqual("windows-1252", current.Chart.EncodingName);
            Assert.AreEqual(expectedTitle, current.Chart.Title);
            Assert.IsTrue(current.Chart.ResourceHealthMaintenanceSnapshot.EncodingFixed);
            Assert.AreEqual(0, current.Chart.WAVHealth);
            CollectionAssert.AreEquivalent(new[] { source, unrelated }, after.Table<LR2SongDBExtended.install>().Select(row => row.path).ToArray());
            Assert.IsFalse(fixture.Library.ChartPackagesPending.Contains(first));
        }
        else
        {
            CollectionAssert.AreEquivalent(originals, fixture.Library.ChartPackagesPending.Where(package => package.path != independent).ToArray());
            CollectionAssert.AreEquivalent(originalRows, after.Table<LR2SongDBExtended.install>().Where(row => row.path != independent).Select(row => row.path + "|" + row.delete_parent).ToArray());
            if (independent != null)
            {
                Assert.IsTrue(fixture.Library.ChartPackagesPending.Any(package => package.path == independent));
                Assert.IsTrue(after.Table<LR2SongDBExtended.install>().Any(row => row.path == independent));
                Assert.IsNotNull(fixture.Result);
                Assert.IsTrue(fixture.Result.HasDurableCommit);
                Assert.IsTrue(fixture.Result.HasRequiredFailure);
                Assert.IsTrue(fixture.Result.WorkflowFailures.Any(failure => failure is IOException));
            }
            Assert.AreEqual(fixture.Destination, oldEntry.Chart.InstallDestination);
            CollectionAssert.AreEqual(new[] { fixture.Destination }, oldEntry.Chart.InstallDestinationSuggestions.ToArray());
            Assert.AreEqual(expectedTitle, oldEntry.Chart.Title);
            if (failureKind == "database")
            {
                Assert.IsNotNull(fixture.Result);
                Assert.IsTrue(fixture.Result.HasRequiredFailure);
                StringAssert.Contains(fixture.Failure?.Exception.ToString() ?? fixture.Result.SessionReceipt.PrimaryFailure.ToString(), "scope-replacement");
            }
        }
        CollectionAssert.AreEqual(aBytes, File.ReadAllBytes(a));
        if (failureKind == "read-missing") { Assert.IsFalse(File.Exists(b), "不完全scopeの旧missing登録は別scopeの成功で解除しません。"); }
        else { CollectionAssert.AreEqual(bBytes, File.ReadAllBytes(b)); }
        Assert.IsTrue(fixture.Library.ChartPackagesPending.Contains(other));
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
    }
    private sealed class ScopeProgressWriter : IPackageInstallProgressWriter
    {
        public void TryWrite(PackageInstallProgressUpdate update) { }
    }

    /// <summary>
    /// 同梱資源も譜面を持つ子もない、別曲A・Bの2譜面とreadme・未参照のcover.pngを同居させたフォルダを、フォルダ指定・直下全項目選択・書庫で実確保から取り込みます。自動導入は有効で、所持側には曲ごとに別のフォルダ（各キー音付き）があります。
    /// 規則5で単体2件を保留登録し（推定適用時点の保留とinstall行で観測）、推定は各曲の所持フォルダを導入先に自動設定して別曲の所持フォルダを候補へ入れず、それぞれの曲フォルダへ導入します。readme・coverは導入先へ入らず、終了後の保留とinstall行は0件です。
    /// 検出する誤り: 別曲を一式にまとめて片方の曲フォルダへ混ぜて導入する、未参照の付属物を導入先へ持ち込む、入口ごとに単位が変わる。
    /// </summary>
    [TestMethod]
    [DataRow("folder")]
    [DataRow("all")]
    [DataRow("zip")]
    public async Task ProductionIngress_SeparateSongsInOneFolderEstimateAndInstallPerSong(string input)
    {
        var databaseScope = new ApplicationDatabaseScope();
        string alphaBody = "#PLAYER 1\n#TITLE Alpha Song\n#ARTIST Alpha Artist\n#BPM 120\n#WAV01 alpha1.wav\n#WAV02 alpha2.wav\n#00111:0102\n";
        string betaBody = "#PLAYER 1\n#TITLE Beta Tune\n#ARTIST Beta Artist\n#BPM 120\n#WAV01 beta1.wav\n#WAV02 beta2.wav\n#00111:0102\n";
        await using var fixture = new AutomaticContinuationFixture(databaseScope, true, false, temporaryIngress: true, destinationSounds: ["unrelated.wav"],
            ownedSongs: [("SongA", alphaBody + "#GENRE owned\n", ["alpha1.wav", "alpha2.wav"]), ("SongB", betaBody + "#GENRE owned\n", ["beta1.wav", "beta2.wav"])]);
        string songA = Path.Combine(fixture.LibraryRoot, "SongA");
        string songB = Path.Combine(fixture.LibraryRoot, "SongB");
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["a.bms"] = Encoding.ASCII.GetBytes(alphaBody),
            ["b.bms"] = Encoding.ASCII.GetBytes(betaBody),
            ["readme.txt"] = Encoding.ASCII.GetBytes("readme"),
            ["cover.png"] = [5, 6]
        };
        string[] selected;
        if (input == "zip")
        {
            string archive = Path.Combine(fixture.Root, "input.zip");
            using (var content = new MemoryStream())
            {
                using (var zip = new ZipArchive(content, ZipArchiveMode.Create, leaveOpen: true))
                {
                    foreach ((string name, byte[] bytes) in files)
                    {
                        using Stream stream = zip.CreateEntry(name).Open();
                        stream.Write(bytes);
                    }
                }
                File.WriteAllBytes(archive, content.ToArray());
            }
            selected = [archive];
        }
        else
        {
            string source = Path.Combine(fixture.Root, "ExternalTemp", "Pack");
            Directory.CreateDirectory(source);
            foreach ((string name, byte[] bytes) in files) { File.WriteAllBytes(Path.Combine(source, name), bytes); }
            selected = input == "folder" ? [source] : Directory.GetFileSystemEntries(source);
        }
        Dictionary<string, byte[]> songABefore = CaptureArchiveTree(songA);
        Dictionary<string, byte[]> songBBefore = CaptureArchiveTree(songB);
        await fixture.InitializeAsync();
        Dictionary<string, byte[]> destinationBefore = CaptureArchiveTree(fixture.Destination);
        string[]? registeredPackages = null;
        string[]? registeredRows = null;
        // 推定適用ごとに、各項目の導入先と（自動設定した導入先を除く）残りの候補を最後の状態で記録します。
        var estimated = new Dictionary<string, (string? Destination, string[] Suggestions)>(StringComparer.OrdinalIgnoreCase);
        fixture.Observer.Applied = () =>
        {
            if (registeredPackages == null)
            {
                registeredPackages = [.. fixture.Library.ChartPackagesPending.Select(package => package.path)];
                using LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
                registeredRows = [.. db.Table<LR2SongDBExtended.install>().Select(row => row.path)];
                foreach (ChartPackage package in fixture.Library.ChartPackagesPending)
                {
                    Assert.AreEqual(package.path, package.ChartEntries.Single().Chart.Path, "別曲は単体として保留します。");
                }
            }
            foreach (PackageChartEntry entry in fixture.Library.ChartPackagesPending.SelectMany(package => package.ChartEntries))
            { estimated[Path.GetFileName(entry.Chart.Path)] = (entry.Chart.InstallDestination, [.. entry.Chart.InstallDestinationSuggestions]); }
        };
        try
        {
            DroppedInstallIngressAcquisitionResult acquisition = fixture.Owner.AcquireAndTryEnqueueDroppedPaths(selected);
            Assert.IsTrue(acquisition.Succeeded, acquisition.Exception?.ToString());
            await fixture.Owner.WaitForIdleAsync();
        }
        finally { fixture.Observer.Applied = null; }
        Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
        Assert.IsNotNull(registeredPackages, "保留登録後・後段導入前の推定適用へ到達します。");
        CollectionAssert.AreEquivalent(new[] { "a.bms", "b.bms" }, registeredPackages.Select(Path.GetFileName).ToArray());
        CollectionAssert.AreEquivalent(registeredPackages, registeredRows);
        foreach ((string name, string song) in new[] { ("a.bms", songA), ("b.bms", songB) })
        {
            Assert.IsTrue(estimated.TryGetValue(name, out (string? Destination, string[] Suggestions) state), name);
            Assert.AreEqual(song, state.Destination, name + ": 曲ごとに自分の所持フォルダへ自動設定します。");
            Assert.IsTrue(state.Suggestions.All(candidate => string.Equals(candidate, song, StringComparison.OrdinalIgnoreCase)), name + ": 別曲の所持フォルダを候補へ入れません。");
        }
        Assert.AreEqual(0, fixture.Library.ChartPackagesPending.Count);
        CollectionAssert.AreEquivalent(new[] { Path.Combine(songA, "a.bms"), Path.Combine(songB, "b.bms") },
            fixture.Library.ChartPackagesInstalled.SelectMany(package => package.ChartEntries).Select(entry => entry.Chart.Path).ToArray());
        Assert.AreEqual(2, fixture.Library.ChartPackagesInstalled.Count);
        songABefore.Add("a.bms", files["a.bms"]);
        songBBefore.Add("b.bms", files["b.bms"]);
        AssertArchiveTree(songABefore, songA);
        AssertArchiveTree(songBBefore, songB);
        AssertArchiveTree(destinationBefore, fixture.Destination);
        using LR2SongDBExtended after = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
        Assert.AreEqual(0, after.Table<LR2SongDBExtended.install>().Count());
        Assert.IsNotNull(after.Find<LR2SongDB.song>(Path.Combine(songA, "a.bms")));
        Assert.IsNotNull(after.Find<LR2SongDB.song>(Path.Combine(songB, "b.bms")));
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
    }

    /// <summary>
    /// 借用入力のフォルダを直下全項目選択で取り込み、各項目へ導入先を設定してから、同じフォルダをフォルダ指定または全項目選択で再ドロップします。自動導入は無効です。
    /// 別曲なら規則5の単体2件、同じ作品（同じTITLE・ARTIST）なら規則4のDの一式で、再ドロップ後もpath・種別（ディレクトリか譜面ファイルか）・譜面集合、各項目の導入先・候補・表示ペア、install行（delete_parentを含む）が1回目と同じです。
    /// 検出する誤り: 再ドロップで単位を組み替える、入口の違いで単位がずれる、同じ単位の導入先・候補や親削除指定を失う。
    /// </summary>
    [TestMethod]
    [DataRow(false, "folder")]
    [DataRow(false, "all")]
    [DataRow(true, "folder")]
    public async Task ProductionImport_FullSelectionRedropReproducesUnitsAndDestinations(bool sameWork, string redrop)
    {
        var databaseScope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(databaseScope, false, false);
        string source = fixture.WriteInput("Redrop", "a.bms", "a");
        fixture.WriteInput("Redrop", "b.bms", "b");
        string a = Path.Combine(source, "a.bms");
        string b = Path.Combine(source, "b.bms");
        foreach ((string path, string title) in new[] { (a, "Alpha"), (b, "Beta") })
        {
            string body = File.ReadAllText(path).Replace("sound.wav", "missing-" + title + ".wav");
            File.WriteAllText(path, sameWork ? body : body.Replace("#TITLE Song", "#TITLE " + title), Encoding.ASCII);
        }
        File.WriteAllText(Path.Combine(source, "readme.txt"), "readme");
        await fixture.InitializeAsync();
        Assert.IsTrue(fixture.Owner.Enqueue(Directory.GetFileSystemEntries(source)));
        await fixture.Owner.WaitForIdleAsync();
        Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
        CollectionAssert.AreEquivalent(sameWork ? new[] { source } : new[] { a, b }, fixture.Library.ChartPackagesPending.Select(package => package.path).ToArray());
        foreach (PackageChartEntry entry in fixture.Library.ChartPackagesPending.SelectMany(package => package.ChartEntries))
        {
            string name = Path.GetFileNameWithoutExtension(entry.Chart.Path);
            entry.RestoreInstallDestinationState(new PackageChartInstallDestinationState(fixture.Destination, "Kept " + name, "Kept artist " + name, [fixture.Destination]));
        }
        string[] first = CaptureUnits();
        string[] firstRows = CaptureRows();

        Assert.IsTrue(fixture.Owner.Enqueue(redrop == "folder" ? [source] : Directory.GetFileSystemEntries(source)));
        await fixture.Owner.WaitForIdleAsync();

        Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
        CollectionAssert.AreEquivalent(first, CaptureUnits());
        CollectionAssert.AreEquivalent(firstRows, CaptureRows());
        Assert.AreEqual(0, fixture.Library.ChartPackagesInstalled.Count);
        Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);

        string[] CaptureUnits() => [.. fixture.Library.ChartPackagesPending.SelectMany(package => package.ChartEntries.Select(entry =>
            string.Join("|", package.path, Directory.Exists(package.path), entry.Chart.Path, entry.Chart.InstallDestination,
                entry.Chart.InstallDestinationTitle, entry.Chart.InstallDestinationArtist, string.Join(",", entry.Chart.InstallDestinationSuggestions))))];
        string[] CaptureRows()
        {
            using LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
            return [.. db.Table<LR2SongDBExtended.install>().Select(row => row.path + "|" + row.delete_parent)];
        }
    }
}
