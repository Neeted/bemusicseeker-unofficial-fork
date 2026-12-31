using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;
using static BeMusicSeeker.TestSupport.Components.BmsLibraryInitializationTestSupport;
using static BeMusicSeeker.TestSupport.Components.PackageInstallComponentTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class BmsLibraryPackageInstallServiceTests
{
    /// <summary>実ZIPを導入すると、移動・無効化後の配置と実MD5で所持と保留を確定します。通常ドロップと自動収集では処理開始時の設定を使い、手動URLでは事前照合の時点では調整せず通常導入の受付で反映します。</summary>
    /// <remarks>実デコーダから後段の配置・SQLite確定までを通し、収集の初回検査と適用の境界でパスやMD5が古いまま渡る誤りを検出します。</remarks>
    [TestMethod]
    [DataRow("drop")]
    [DataRow("collection")]
    [DataRow("manual-url")]
    public async Task NestedArchiveIntake_UsesAdjustedPathsAndRealMd5AcrossInspectionAndInstall(string entryPoint)
    {
        var scope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(scope, true, false);
        fixture.Options = fixture.CreateOptions(true, false, keepNewPending: false) with
        {
            DisableZeroNoteNestedCharts = true,
            MoveNestedChartsWithMissingAudio = true
        };
        await fixture.InitializeAsync();
        string archiveDirectory = entryPoint == "drop" ? fixture.Root : TempDirectoryPublisher.Get("nested-chart-intake");
        try
        {
            string archive = Path.Combine(archiveDirectory, "works.zip");
            byte[] parent = Chart("Nested", "root-tone.wav", "parent");
            byte[] moved = Chart("Nested", "root-tone.wav", "active-child");
            byte[] zero = Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(Chart("Nested", "root-tone.wav", "disabled-child"))
                .Replace("#00111:01", "#00101:01", StringComparison.Ordinal));
            byte[] partialParent = Chart("Partial", "partial.wav", "parent");
            byte[] partial = [.. Chart("Partial", "partial.wav", "partial-child"), .. "#WAV02 missing.wav\n#00211:02\n"u8];
            using (ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                Put(zip, "Nested/parent.bms", parent);
                Put(zip, "Nested/root-tone.ogg", [2]);
                Put(zip, "Nested/sub/deep/moved.bms", moved);
                Put(zip, "Nested/sub/zero.pms", zero);
                Put(zip, "Partial/parent.bms", partialParent);
                Put(zip, "Partial/partial.wav", [3]);
                Put(zip, "Partial/sub/partial.bms", partial);
            }
            byte[] originalArchive = File.ReadAllBytes(archive);
            string movedMd5 = Hash(moved);
            string zeroMd5 = Hash(zero);
            string partialMd5 = Hash(partial);
            if (entryPoint == "collection")
            {
                PlaylistCollectionAdmission admission = fixture.Owner.AdmitPlaylistCollection(fixture.Library);
                Assert.AreEqual(PlaylistCollectionAdmissionStatus.Ready, admission.Status);
                using IPlaylistCollectionInstallSession session = admission.Session;
                Assert.IsTrue(await session.PrepareAsync(default));
                DisableAdjustments();
                PlaylistCollectionArtifact input = await session.InspectBorrowedAsync(archive, "works.zip", default);
                Assert.IsTrue(input.IsOpenedArchive);
                CollectionAssert.AreEquivalent(new[] { Hash(parent), movedMd5, Hash(partialParent), partialMd5 }, input.Md5s.ToArray());
                ChartPackage matching = input.FindChart(movedMd5);
                Assert.IsNotNull(matching);
                Assert.AreEqual(Path.Combine(matching.path, "moved.bms"), matching.ChartEntries.Single(entry => entry.Chart.Md5 == movedMd5).Chart.Path);
                CollectionAssert.AreEqual(zero, File.ReadAllBytes(Path.Combine(matching.path, "sub", "zero.pmx")));
                PlaylistCollectionInstallResult result = await session.ApplyAsync([new(movedMd5, input), new(partialMd5, input)], true, default, [input]);
                Assert.IsNull(result.Failure, result.Failure?.ToString());
                Assert.IsTrue(result.Owned.Contains(movedMd5));
                Assert.IsTrue(result.Pending.Contains(partialMd5));
            }
            else
            {
                if (entryPoint == "manual-url")
                {
                    using IPlaylistManualInstallSession session = fixture.Owner.CreatePlaylistManualInstallSession(fixture.Library);
                    PlaylistCollectionArtifact input = await session.InspectBorrowedAsync(archive, "works.zip", default);
                    ChartPackage matching = input.FindChart(movedMd5);
                    Assert.IsNotNull(matching);
                    Assert.AreEqual(Path.Combine(matching.path, "sub", "deep", "moved.bms"), matching.ChartEntries.Single(entry => entry.Chart.Md5 == movedMd5).Chart.Path);
                    Assert.IsTrue(input.Md5s.Contains(zeroMd5));
                    Assert.IsTrue(fixture.Owner.TryEnqueue(session.CreateInstallRequest([new(input, "works.zip")],
                        (_, failure) => throw new AssertFailedException(failure.ToString()))));
                }
                else
                {
                    // 実展開の途中で保存済み設定を変更し、受付済みドロップへの遡及を検出します。
                    fixture.Files.BeforeTimestamp = _ => DisableAdjustments();
                    Assert.IsTrue(fixture.Owner.AcquireAndTryEnqueueDroppedPaths([archive]).Succeeded);
                }
                await fixture.Owner.WaitForIdleAsync();
                Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            }

            ChartFile owned = fixture.Library.BmsCharts.Single(chart => chart.Md5 == movedMd5);
            string destination = Path.Combine(fixture.LibraryRoot, "Nested", "moved.bms");
            Assert.AreEqual(destination, owned.Path);
            CollectionAssert.AreEqual(moved, File.ReadAllBytes(destination));
            CollectionAssert.AreEqual(zero, File.ReadAllBytes(Path.Combine(fixture.LibraryRoot, "Nested", "sub", "zero.pmx")));
            Assert.IsFalse(fixture.Library.BmsCharts.Any(chart => chart.Md5 == zeroMd5 || chart.Md5 == partialMd5));
            ChartPackage pending = fixture.Library.ChartPackagesPending.Single();
            ChartFile pendingChart = pending.ChartEntries.Single(entry => entry.Chart.Md5 == partialMd5).Chart;
            Assert.AreEqual(Path.Combine(pending.path, "partial.bms"), pendingChart.Path);
            CollectionAssert.AreEqual(partial, File.ReadAllBytes(pendingChart.Path));
            Assert.IsTrue(pendingChart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
            Assert.IsFalse(pendingChart.Warnings.Any(warning => warning.Kind == ChartWarningKind.NestedChartFileInPackage));
            using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
            Assert.AreEqual(movedMd5, db.Find<LR2SongDB.song>(destination)?.hash);
            Assert.AreEqual(pending.path, db.Table<LR2SongDBExtended.install>().Single().path);
            CollectionAssert.AreEqual(originalArchive, File.ReadAllBytes(archive));
            Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
        }
        finally
        {
            fixture.Files.BeforeTimestamp = null;
            if (entryPoint != "drop") { TempDirectoryPublisher.TryDeleteManagedPath(archiveDirectory); }
        }

        void DisableAdjustments() => fixture.Options = fixture.Options with
        {
            DisableZeroNoteNestedCharts = false,
            MoveNestedChartsWithMissingAudio = false
        };
    }

    /// <summary>同名と大小文字だけが違う重複を持つ実ZIPを通常導入と収集で受理し、各ファイルは先頭の内容と末尾の更新日時で導入します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DuplicateArchiveEntries_InstallFirstContentsWithLastTimestamp(bool collection)
    {
        await using var fixture = new AutomaticContinuationFixture(new ApplicationDatabaseScope(), true, false);
        fixture.Options = fixture.CreateOptions(enabled: true, deleteSource: false, keepNewPending: false);
        await fixture.InitializeAsync();
        string source = TempDirectoryPublisher.Get("duplicate-archive");
        try
        {
            string archive = Path.Combine(source, "duplicates.zip");
            byte[] chart = Chart("Duplicate entries", "tone.wav", "first");
            byte[] sound = [1, 2, 3];
            var firstTime = new DateTime(2021, 2, 10, 12, 0, 0, DateTimeKind.Local);
            var lastTime = new DateTime(2020, 1, 10, 12, 0, 0, DateTimeKind.Local);
            using (ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                WriteEntry("work.bms", chart, firstTime);
                WriteEntry("work.bms", Chart("Second entry", "other.wav", "longer content"), lastTime);
                WriteEntry("tone.wav", sound, firstTime);
                WriteEntry("TONE.WAV", [4, 5, 6, 7], lastTime);

                void WriteEntry(string name, byte[] bytes, DateTime timestamp)
                {
                    ZipArchiveEntry entry = zip.CreateEntry(name);
                    entry.LastWriteTime = timestamp;
                    using Stream output = entry.Open();
                    output.Write(bytes);
                }
            }

            string md5 = Hash(chart);
            if (collection)
            {
                using IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session;
                PlaylistCollectionArtifact input = await session.InspectBorrowedAsync(archive, "duplicates.zip", default);
                CollectionAssert.AreEquivalent(new[] { md5 }, input.Md5s.ToArray());
                PlaylistCollectionInstallResult result = await session.ApplyAsync([new(md5, input)], false, default);
                Assert.IsTrue(result.Owned.Contains(md5), result.Failure?.ToString());
            }
            else
            {
                Assert.IsTrue(fixture.Owner.AcquireAndTryEnqueueDroppedPaths([archive]).Succeeded);
                await fixture.Owner.WaitForIdleAsync();
                Assert.IsNull(fixture.Failure);
            }

            string chartPath = fixture.Library.BmsCharts.Single(owned => owned.Md5 == md5).Path;
            string directory = Path.GetDirectoryName(chartPath) ?? throw new AssertFailedException("導入済み譜面のフォルダがありません。");
            string soundPath = Path.Combine(directory, "tone.wav");
            CollectionAssert.AreEqual(chart, File.ReadAllBytes(chartPath));
            CollectionAssert.AreEqual(sound, File.ReadAllBytes(soundPath));
            Assert.AreEqual(lastTime, File.GetLastWriteTime(chartPath));
            Assert.AreEqual(lastTime, File.GetLastWriteTime(soundPath));
        }
        finally { TempDirectoryPublisher.TryDeleteManagedPath(source); }
    }

    /// <summary>同じZIPを通常ドロップと自動収集の別ライブラリへ導入し、改題・別作者を含む平坦な一式と、選択外の独立した一式のファイルとDB確定を確認します。収集中に除外設定を切り替えても開始時の値で処理し、借用元を保って展開先を回収します。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task PlaylistCollection_UsesTheSameArchivePackagesAsAutomaticDrop(bool excludeUnnecessaryInstallFiles)
    {
        var dropScope = new ApplicationDatabaseScope();
        var collectionScope = new ApplicationDatabaseScope();
        await using var drop = new AutomaticContinuationFixture(dropScope, true, false);
        await using var collection = new AutomaticContinuationFixture(collectionScope, true, false);
        drop.Options = drop.CreateOptions(enabled: true, deleteSource: false, keepNewPending: false) with
        {
            ExcludeUnnecessaryInstallFiles = excludeUnnecessaryInstallFiles
        };
        collection.Options = collection.CreateOptions(enabled: true, deleteSource: false, keepNewPending: false) with
        {
            ExcludeUnnecessaryInstallFiles = excludeUnnecessaryInstallFiles
        };
        await drop.InitializeAsync();
        await collection.InitializeAsync();
        string source = TempDirectoryPublisher.Get("collection-drop-parity");
        try
        {
            string archive = Path.Combine(source, "works.zip");
            byte[] selected = Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(Chart("Shared Base", "tone.wav", "selected"))
                + "#BMP01 art.png\n#00104:01\n#PREVIEW preview.ogg\n");
            byte[] companion = Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(Chart("Shared Remix", "tone.wav", "companion"))
                .Replace("#ARTIST Artist", "#ARTIST Remixer"));
            byte[] independent = Chart("Standalone", "solo.wav", "independent");
            byte[] hidden = Chart("Hidden metadata", "solo.wav", "excluded");
            var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                ["Shared/picked.bms"] = selected,
                ["Shared/remix.bms"] = companion,
                ["Shared/tone.wav"] = [1, 2],
                ["Shared/art.png"] = [3, 4],
                ["Shared/preview.ogg"] = [5, 6],
                ["Shared/readme.txt"] = [7, 8],
                ["Shared/._notes.txt"] = [0x00, 0x05, 0x16, 0x08],
                ["Standalone/other.bms"] = independent,
                ["Standalone/solo.wav"] = [9, 10],
                ["Standalone/readme.txt"] = [11, 12]
            };
            var metadata = new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                ["Shared/.DS_Store"] = [13],
                ["Shared/._art.png"] = [0x00, 0x05, 0x16, 0x07],
                ["Standalone/__mAcOsX/nested/readme.txt"] = [14]
            };
            if (excludeUnnecessaryInstallFiles) { metadata.Add("Standalone/__mAcOsX/nested/hidden.bms", hidden); }
            using (ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                foreach ((string name, byte[] bytes) in files.Concat(metadata)) { Put(zip, name, bytes); }
            }

            string droppedArchive = Path.Combine(drop.Root, "works.zip");
            File.Copy(archive, droppedArchive);
            byte[] archiveBytes = File.ReadAllBytes(archive);
            Assert.AreEqual(excludeUnnecessaryInstallFiles, collection.Options.ExcludeUnnecessaryInstallFiles);
            Assert.IsTrue(drop.Owner.AcquireAndTryEnqueueDroppedPaths([droppedArchive]).Succeeded);
            await drop.Owner.WaitForIdleAsync();
            string selectedMd5 = Hash(selected);
            string extracted;
            using (IPlaylistCollectionInstallSession session = collection.Owner.AdmitPlaylistCollection(collection.Library).Session)
            {
                collection.Options = collection.Options with { ExcludeUnnecessaryInstallFiles = !excludeUnnecessaryInstallFiles };
                PlaylistCollectionArtifact input = await session.InspectBorrowedAsync(archive, "works.zip", default);
                if (excludeUnnecessaryInstallFiles) { Assert.IsFalse(input.Md5s.Contains(Hash(hidden))); }
                extracted = Path.GetDirectoryName(input.FindChartCopies(selectedMd5).Single().path) ?? throw new AssertFailedException();
                Assert.IsTrue(Directory.Exists(extracted));
                PlaylistCollectionInstallResult result = await session.ApplyAsync([new(selectedMd5, input)], false, default);
                Assert.IsNull(result.Failure, result.Failure?.ToString());
                CollectionAssert.AreEquivalent(new[] { selectedMd5, Hash(companion) }, result.NewlyOwnedPackageMd5s.ToArray());
                Assert.IsFalse(session.IsOwned(Hash(independent)));
                PlaylistCollectionInstallResult final = await session.ApplyAsync([], true, default, [input]);
                Assert.IsNull(final.Failure, final.Failure?.ToString());
                CollectionAssert.AreEquivalent(new[] { Hash(independent) }, final.NewlyOwnedPackageMd5s.ToArray());
            }
            Assert.IsFalse(Directory.Exists(extracted));
            CollectionAssert.AreEqual(archiveBytes, File.ReadAllBytes(archive));
            (string, string)[] expectedSongs = new[] { ("Shared/picked.bms", selectedMd5), ("Shared/remix.bms", Hash(companion)),
                ("Standalone/other.bms", Hash(independent)) };
            Dictionary<string, byte[]> expectedFiles = excludeUnnecessaryInstallFiles ? files
                : files.Concat(metadata).ToDictionary(file => file.Key, file => file.Value, StringComparer.Ordinal);
            CollectionAssert.AreEquivalent(ReadResult(drop, dropScope), ReadResult(collection, collectionScope));

            (string Path, string Md5)[] ReadResult(AutomaticContinuationFixture fixture, ApplicationDatabaseScope scope)
            {
                Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
                Assert.IsTrue(fixture.Result?.HasDurableCommit);
                Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
                Assert.IsEmpty(fixture.Library.ChartPackagesPending);
                Assert.HasCount(2, fixture.Library.ChartPackagesInstalled);
                string Relative(string path) => Path.GetRelativePath(fixture.LibraryRoot, path).Replace('\\', '/');
                string[] actualFiles = Directory.EnumerateDirectories(fixture.LibraryRoot).Where(directory => directory != fixture.Destination)
                    .SelectMany(directory => Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)).Select(Relative).ToArray();
                CollectionAssert.AreEquivalent(expectedFiles.Keys.ToArray(), actualFiles);
                foreach ((string name, byte[] bytes) in expectedFiles)
                {
                    CollectionAssert.AreEqual(bytes, File.ReadAllBytes(Path.Combine(fixture.LibraryRoot, name)), name);
                }
                using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
                Assert.IsEmpty(db.Table<LR2SongDBExtended.install>().ToArray());
                (string, string)[] actualSongs = db.Table<LR2SongDB.song>().ToArray()
                    .Where(row => row.path != Path.Combine(fixture.Destination, "owned.bms"))
                    .Select(row => (Relative(row.path), row.hash)).ToArray();
                CollectionAssert.AreEquivalent(expectedSongs, actualSongs);
                return actualSongs;
            }
        }
        finally { Assert.IsTrue(TempDirectoryPublisher.TryDeleteManagedPath(source)); }
    }

    /// <summary>取得済みの別本体は受付内の実確定を基に判定し、全未所持は独立導入、混在の固有差分は既所持先、全所持は追加ゼロになります。先行が別受付のときは通常ドロップとも比較します。</summary>
    [TestMethod]
    [DataRow("independent")]
    [DataRow("mixed-final")]
    [DataRow("mixed-earlier")]
    [DataRow("mixed-intermediate")]
    [DataRow("owned")]
    public async Task PlaylistCollection_ClassifiesAcquiredPackagesBySuccessfullyInstalledHashes(string scenario)
    {
        var scope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(scope, false, false);
        await fixture.InitializeAsync();
        byte[] first = Chart("Established Song", "common.wav", "a");
        bool independent = scenario == "independent";
        byte[] second = Chart(independent ? "Sibling Base" : "Established Song", "common.wav", "b");
        byte[] third = Chart("Sibling Base", "common.wav", "c");
        string a = Hash(first), b = Hash(second), c = Hash(third);
        bool entirelyOwned = scenario == "owned";
        bool sameBatch = scenario is "mixed-final" or "mixed-intermediate";
        string source = TempDirectoryPublisher.Get("collection-overlapping-bodies");
        try
        {
            string firstArchive = Path.Combine(source, "first.zip");
            using (ZipArchive zip = ZipFile.Open(firstArchive, ZipArchiveMode.Create))
            {
                Put(zip, "a.bms", first);
                Put(zip, "common.wav", [18]);
            }
            string secondArchive = Path.Combine(source, "second.zip");
            using (ZipArchive zip = ZipFile.Open(secondArchive, ZipArchiveMode.Create))
            {
                if (!independent) { Put(zip, "a-copy.bms", first); }
                if (!entirelyOwned) { Put(zip, "b.bms", second); }
                if (independent) { Put(zip, "c.bms", third); }
                Put(zip, "common.wav", [18]);
                Put(zip, "second.txt", [19]);
            }
            if (!sameBatch)
            {
                var dropScope = new ApplicationDatabaseScope();
                await using var drop = new AutomaticContinuationFixture(dropScope, true, false);
                drop.Options = drop.CreateOptions(enabled: true, deleteSource: false, keepNewPending: false);
                await drop.InitializeAsync();
                foreach (string from in new[] { firstArchive, secondArchive })
                {
                    string archive = Path.Combine(drop.Root, Path.GetFileName(from));
                    File.Copy(from, archive);
                    Assert.IsTrue(drop.Owner.AcquireAndTryEnqueueDroppedPaths([archive]).Succeeded);
                    await drop.Owner.WaitForIdleAsync();
                    Assert.IsNull(drop.Failure, drop.Failure?.Exception.ToString());
                }
                AssertInstalled(drop, dropScope);
            }
            using (IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session)
            {
                PlaylistCollectionArtifact firstInput = await session.InspectAsync(firstArchive, default);
                // 別本体も選択が確定する前から検査済みとし、受付時の所持で選び直せることを見ます。
                PlaylistCollectionArtifact secondInput = await session.InspectAsync(secondArchive, default);
                if (!sameBatch)
                {
                    PlaylistCollectionInstallResult early = await session.ApplyAsync([new(a, firstInput)], false, default);
                    Assert.IsNull(early.Failure, early.Failure?.ToString());
                    CollectionAssert.AreEquivalent(new[] { a }, early.NewlyOwnedPackageMd5s.ToArray());
                }
                PlaylistCollectionInstallResult terminal = scenario == "mixed-intermediate"
                    ? await session.ApplyAsync([new(a, firstInput), new(b, secondInput)], true, default)
                    : await session.ApplyAsync(sameBatch ? [new(a, firstInput), new(b, secondInput)] : [new(a, firstInput)], true, default,
                        sameBatch ? [firstInput, secondInput] : [secondInput]);
                Assert.IsNull(terminal.Failure, terminal.Failure?.ToString());
                Assert.IsEmpty(terminal.Pending);
                string[] expectedNew = independent ? [b, c] : entirelyOwned ? [] : sameBatch ? [a, b] : [b];
                CollectionAssert.AreEquivalent(expectedNew, terminal.NewlyOwnedPackageMd5s.ToArray());
            }

            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            Assert.IsEmpty(fixture.Library.ChartPackagesPending);
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly())
            {
                Assert.IsEmpty(db.Table<LR2SongDBExtended.install>().ToArray());
            }
            AssertInstalled(fixture, scope);
        }
        finally { Assert.IsTrue(TempDirectoryPublisher.TryDeleteManagedPath(source)); }

        void AssertInstalled(AutomaticContinuationFixture current, ApplicationDatabaseScope databaseScope)
        {
            Assert.IsFalse(current.Library.OperationAdmission.IsActive);
            using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), current.Database).OpenSongDbReadOnly();
            LR2SongDB.song[] rows = db.Table<LR2SongDB.song>().ToArray()
                .Where(row => row.path != Path.Combine(current.Destination, "owned.bms")).ToArray();
            AssertSong("Established Song", "a.bms", a, first);
            string secondDestination = independent ? "Sibling Base" : "Established Song";
            if (!entirelyOwned)
            {
                AssertSong(secondDestination, "b.bms", b, second);
                CollectionAssert.AreEqual(new byte[] { 19 }, File.ReadAllBytes(Path.Combine(current.LibraryRoot, secondDestination, "second.txt")));
            }
            if (independent) { AssertSong(secondDestination, "c.bms", c, third); }
            Assert.HasCount(independent ? 3 : entirelyOwned ? 1 : 2, rows);
            Assert.IsEmpty(Directory.GetFiles(current.LibraryRoot, "a-copy.bms", SearchOption.AllDirectories));
            Assert.HasCount(entirelyOwned ? 0 : 1, Directory.GetFiles(current.LibraryRoot, "second.txt", SearchOption.AllDirectories));

            void AssertSong(string directory, string file, string md5, byte[] bytes)
            {
                string path = Path.Combine(current.LibraryRoot, directory, file);
                Assert.AreEqual(path, rows.Single(row => row.hash == md5).path);
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
                Assert.IsTrue(current.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(md5));
            }
        }
    }

    /// <summary>途中受付で本体の実配置により混在差分の全譜面が既所持になれば、保留行を登録しません。最終受付まで確定した配置を保ち、終了後は不要になった展開先を回収します。</summary>
    [TestMethod]
    public async Task PlaylistCollection_IntermediatePlacementCoversTheLastUnownedPendingChart()
    {
        var scope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(scope, false, false);
        await fixture.InitializeAsync();
        byte[] owned = File.ReadAllBytes(Path.Combine(fixture.Destination, "owned.bms"));
        byte[] a = Chart("New Body", "sound.wav", "A");
        byte[] b = Chart("Song", "sound.wav", "B");
        string root = TempDirectoryPublisher.Get("collection-covered-pending");
        string? mixedRoot = null;
        try
        {
            string mixedZip = Path.Combine(root, "mixed.zip");
            using (ZipArchive zip = ZipFile.Open(mixedZip, ZipArchiveMode.Create))
            {
                Put(zip, "owned-copy.bms", owned);
                Put(zip, "difference.bms", b);
            }
            string bodyZip = Path.Combine(root, "body.zip");
            using (ZipArchive zip = ZipFile.Open(bodyZip, ZipArchiveMode.Create))
            {
                Put(zip, "a.bms", a);
                Put(zip, "b.bms", b);
                Put(zip, "sound.wav", [5]);
            }
            using (IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session)
            {
                PlaylistCollectionArtifact mixed = await session.InspectAsync(mixedZip, default);
                PlaylistCollectionArtifact body = await session.InspectAsync(bodyZip, default);
                mixedRoot = mixed.FindChart(Hash(b)).path;
                PlaylistCollectionInstallResult selection = await session.ApplyAsync([new(Hash(b), mixed), new(Hash(a), body)], false, default);
                Assert.IsNull(selection.Failure, selection.Failure?.ToString());
                CollectionAssert.AreEquivalent(new[] { Hash(a), Hash(b) }, selection.Owned.ToArray());
                AssertNoPendingAndBothSongsInstalled();
                PlaylistCollectionInstallResult final = await session.ApplyAsync([], true, default, [mixed, body]);
                Assert.IsNull(final.Failure, final.Failure?.ToString());
                AssertNoPendingAndBothSongsInstalled();
            }
            Assert.IsFalse(Directory.Exists(mixedRoot));
        }
        finally
        {
            if (mixedRoot != null) { TempDirectoryPublisher.TryDeleteManagedPath(mixedRoot); }
            TempDirectoryPublisher.TryDeleteManagedPath(root);
        }

        void AssertNoPendingAndBothSongsInstalled()
        {
            using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
            Assert.IsEmpty(db.Table<LR2SongDBExtended.install>().ToArray());
            Assert.IsEmpty(fixture.Library.ChartPackagesPending);
            string first = db.Table<LR2SongDB.song>().Single(row => row.hash == Hash(a)).path;
            string second = Path.Combine(Path.GetDirectoryName(first) ?? throw new AssertFailedException(), "b.bms");
            Assert.AreEqual(Hash(b), db.Find<LR2SongDB.song>(second)?.hash);
            CollectionAssert.AreEqual(a, File.ReadAllBytes(first));
            CollectionAssert.AreEqual(b, File.ReadAllBytes(second));
        }
    }

    /// <summary>共通の本体を待つ二つの選択差分を同じ受付で処理し、その本体の確定後に今回の差分だけを再推定します。独立作品、先行保留、設定OFF、実展開の一回性を確認します。</summary>
    [TestMethod]
    [DoNotParallelize]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PlaylistCollection_InstallsOnlyVerifiedWorksAndRetriesSelectedCharts(bool cancelAfterBody)
    {
        var scope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(scope, false, false);
        await fixture.InitializeAsync();
        string existing = fixture.WriteInput("Existing", "existing.bms", "other");
        Assert.IsTrue(fixture.Owner.Enqueue([existing]));
        await fixture.Owner.WaitForIdleAsync();
        ChartPackage previous = fixture.Library.ChartPackagesPending.Single();
        string previousDestination = previous.ChartEntries.Single().Chart.InstallDestination;
        string ingress = TempDirectoryPublisher.Get("collection-fixture");
        try
        {
            string[] songs = ["Alpha", "Bravo"];
            var choices = new List<PlaylistCollectionInstallChoice>();
            var expectedBytes = new Dictionary<string, byte[]>();
            PlaylistCollectionInstallResult last;
            string[] prohibited;
            var timestamps = new Dictionary<string, int>();
            using (IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session)
            {
                foreach (string song in songs)
                {
                    string sound = song + ".wav";
                    string diffPath = Path.Combine(ingress, song + ".bms");
                    byte[] diffBytes = Chart("Together", sound, "diff");
                    File.WriteAllBytes(diffPath, diffBytes);
                    string md5 = Hash(diffBytes);
                    expectedBytes.Add(md5, diffBytes);
                    PlaylistCollectionArtifact diff = await session.InspectAsync(diffPath, default);
                    CollectionAssert.AreEquivalent(new[] { md5 }, diff.Md5s.ToArray());
                    choices.Add(new(md5, diff));
                }
                PlaylistCollectionInstallResult first = await session.ApplyAsync(choices, false, default);
                Assert.IsNull(first.Failure, first.Failure?.ToString());
                Assert.AreEqual(0, first.Owned.Count);
                Assert.AreEqual(0, first.Pending.Count);
                Assert.AreEqual(0, first.NewlyOwnedPackageMd5s.Count);
                CollectionAssert.AreEqual(new[] { previous }, fixture.Library.ChartPackagesPending.ToArray());
                fixture.Files.BeforeTimestamp = path =>
                {
                    string name = Path.GetFileName(path);
                    timestamps[name] = timestamps.GetValueOrDefault(name) + 1;
                };
                string archivePath = Path.Combine(ingress, "works.zip");
                var excluded = new List<string>();
                using (ZipArchive archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
                {
                    foreach (string song in songs.Append("NotSelected"))
                    {
                        string sound = song + ".wav";
                        string work = song == "NotSelected" ? song : "Together";
                        byte[] chart = Chart(work, sound, "body");
                        Put(archive, work + "/" + song + "-body.bms", chart);
                        Put(archive, work + "/" + sound, [42]);
                        if (song == "NotSelected") { excluded.Add(Hash(chart)); }
                        else { expectedBytes.Add(Hash(chart), chart); }
                    }
                }
                PlaylistCollectionArtifact body = await session.InspectAsync(archivePath, default);
                Assert.IsTrue(body.IsOpenedArchive);
                Assert.IsFalse(File.Exists(archivePath));
                for (int i = 0; i < choices.Count; i++)
                {
                    Assert.IsTrue(body.MatchesBody(choices[i].Chart, choices[i].Md5));
                    choices[i] = choices[i] with { Body = body };
                }
                using var cancellation = new CancellationTokenSource();
                if (cancelAfterBody) { fixture.Observer.Applied = cancellation.Cancel; }
                prohibited = excluded.ToArray();
                last = await session.ApplyAsync(choices, true, cancellation.Token);
                Assert.IsNull(last.Failure, last.Failure?.ToString());
            }
            string[] expectedNew = cancelAfterBody ? expectedBytes.Keys.Except(choices.Select(choice => choice.Md5)).ToArray() : expectedBytes.Keys.ToArray();
            CollectionAssert.AreEquivalent(expectedNew, last.NewlyOwnedPackageMd5s.ToArray());
            if (cancelAfterBody)
            {
                Assert.IsNull(fixture.Failure);
                Assert.IsNotNull(fixture.Result);
                Assert.IsNull(FileDbMutationReport.CreatePackageInstall("collection-cancel", fixture.Result));
                Assert.AreEqual(0, last.Owned.Count);
                CollectionAssert.AreEquivalent(choices.Select(c => c.Md5).ToArray(), last.Pending.ToArray());
                using LR2SongDBExtended cancelledDb = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
                foreach (string bodyHash in expectedBytes.Keys.Except(last.Pending, StringComparer.OrdinalIgnoreCase))
                {
                    string path = fixture.Library.BmsCharts.Single(c => string.Equals(c.Md5, bodyHash, StringComparison.OrdinalIgnoreCase)).Path;
                    CollectionAssert.AreEqual(expectedBytes[bodyHash], File.ReadAllBytes(path));
                    Assert.IsNotNull(cancelledDb.Find<LR2SongDB.song>(path));
                }
                foreach (ChartPackage? package in fixture.Library.ChartPackagesPending.Where(p => p != previous))
                {
                    Assert.IsTrue(File.Exists(package.path));
                    Assert.IsNotNull(cancelledDb.Find<LR2SongDBExtended.install>(package.path));
                }
                return;
            }
            CollectionAssert.AreEquivalent(choices.Select(c => c.Md5).ToArray(), last.Owned.ToArray());
            Assert.AreEqual(0, last.AlreadyOwned.Count);
            Assert.AreEqual(0, last.Pending.Count);
            CollectionAssert.AreEqual(new[] { previous }, fixture.Library.ChartPackagesPending.ToArray());
            Assert.AreEqual(previousDestination, previous.ChartEntries.Single().Chart.InstallDestination);
            Assert.IsTrue(File.Exists(Path.Combine(existing, "existing.bms")));
            Assert.AreEqual(1, fixture.Result?.SessionReceipt.ApplyCounts.InstalledTargetApplyCount);
            Assert.IsTrue(fixture.Result?.EstimatedInstallReceipt?.DurableCommit);
            Assert.AreEqual(1, timestamps["Alpha-body.bms"]);
            Assert.AreEqual(1, timestamps["Bravo-body.bms"]);
            using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
            Assert.AreEqual(previous.path, db.Table<LR2SongDBExtended.install>().Single().path);
            foreach ((string? md5, byte[]? bytes) in expectedBytes)
            {
                string installed = fixture.Library.BmsCharts.Single(c => string.Equals(c.Md5, md5, StringComparison.OrdinalIgnoreCase)).Path;
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(installed));
                Assert.IsNotNull(db.Find<LR2SongDB.song>(installed));
                Assert.IsTrue(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(md5));
            }
            Assert.IsFalse(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(prohibited.Single()));
            Assert.IsFalse(Directory.Exists(Path.Combine(fixture.LibraryRoot, "NotSelected")));
        }
        finally
        {
            foreach (ChartPackage package in fixture.Library.ChartPackagesPending.Where(p => p != previous))
            { TempDirectoryPublisher.TryDeleteManagedPath(Path.GetDirectoryName(package.path)); }
            TempDirectoryPublisher.TryDeleteManagedPath(ingress);
        }
    }

    /// <summary>本体候補が複数作品に同じ音源を含む場合は選べず、最終保留の差分だけが解放後も読めます。無関係な取得物を保留へ入れません。</summary>
    [TestMethod]
    [DoNotParallelize]
    public async Task PlaylistCollection_AmbiguousBodyKeepsOnlyActualSelectedInput()
    {
        var scope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(scope, false, false);
        await fixture.InitializeAsync();
        string root = TempDirectoryPublisher.Get("collection-fixture");
        string? retained = null;
        try
        {
            byte[] diffBytes = Chart("Missing", "unique.wav", "target");
            string md5 = Hash(diffBytes);
            using (IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session)
            {
                string diff = Path.Combine(root, "patch.bms");
                File.WriteAllBytes(diff, diffBytes);
                PlaylistCollectionArtifact chart = await session.InspectAsync(diff, default);
                string body = Path.Combine(root, "both.zip");
                using (ZipArchive zip = ZipFile.Open(body, ZipArchiveMode.Create))
                {
                    foreach (string title in new[] { "First", "Second" })
                    {
                        Put(zip, title + "/" + title + "-base.bms", Chart(title, "unique.wav", title));
                        Put(zip, title + "/unique.wav", [5, 7]);
                    }
                }
                PlaylistCollectionArtifact ambiguous = await session.InspectAsync(body, default);
                Assert.IsFalse(ambiguous.MatchesBody(chart, md5));
                PlaylistCollectionInstallResult result = await session.ApplyAsync([new(md5, chart, ambiguous), new(new string('0', 32), ambiguous)], true, default);
                Assert.IsNull(result.Failure, result.Failure?.ToString());
                Assert.AreEqual(0, result.Owned.Count);
                CollectionAssert.AreEquivalent(new[] { md5 }, result.Pending.ToArray());
                Assert.AreEqual(0, fixture.Library.ChartPackagesInstalled.Count);
                retained = fixture.Library.ChartPackagesPending.Single().path;
            }
            Assert.IsNotNull(retained);
            CollectionAssert.AreEqual(diffBytes, File.ReadAllBytes(retained));
            using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
            Assert.AreEqual(retained, db.Table<LR2SongDBExtended.install>().Single().path);
        }
        finally
        {
            if (retained != null) { TempDirectoryPublisher.TryDeleteManagedPath(Path.GetDirectoryName(retained)); }
            TempDirectoryPublisher.TryDeleteManagedPath(root);
        }
    }

    /// <summary>取得済みの本体が不足音源を満たしても、既存DSTに導入できる実差分だけを導入します。同梱譜面は受付前に未所持だったものだけを新規所持として返します。</summary>
    [TestMethod]
    [DoNotParallelize]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PlaylistCollection_RechecksCurrentDestinationBeforeInstallingDownloadedBody(bool bundled)
    {
        await using var fixture = new AutomaticContinuationFixture(new ApplicationDatabaseScope(), false, false);
        await fixture.InitializeAsync();
        string root = TempDirectoryPublisher.Get("collection-fixture");
        try
        {
            using IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session;
            byte[] diff = Chart("Song", "sound.wav", "diff");
            byte[] companion = Chart("Song", "sound.wav", "companion");
            string path = Path.Combine(root, bundled ? "patch.zip" : "diff.bms");
            if (bundled)
            {
                byte[] owned = File.ReadAllBytes(Path.Combine(fixture.Destination, "owned.bms"));
                Assert.IsTrue(session.IsOwned(Hash(owned)));
                using ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create);
                Put(zip, "owned.bms", owned);
                Put(zip, "diff.bms", diff);
                Put(zip, "companion.bms", companion);
            }
            else { File.WriteAllBytes(path, diff); }
            PlaylistCollectionArtifact chart = await session.InspectAsync(path, default);
            string archive = Path.Combine(root, "body.zip");
            byte[] other = Chart("Downloaded body", "sound.wav", "base");
            using (ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                Put(zip, "body.bms", other);
                Put(zip, "sound.wav", [42]);
            }
            PlaylistCollectionArtifact body = await session.InspectAsync(archive, default);
            string md5 = Hash(diff);
            Assert.IsTrue(body.MatchesBody(chart, md5));
            PlaylistCollectionInstallResult result = await session.ApplyAsync([new(md5, chart, body)], true, default);
            Assert.IsNull(result.Failure, result.Failure?.ToString());
            Assert.IsTrue(result.Owned.Contains(md5));
            CollectionAssert.AreEquivalent(bundled ? new[] { md5, Hash(companion) } : new[] { md5 }, result.NewlyOwnedPackageMd5s.ToArray());
            Assert.IsFalse(session.IsOwned(Hash(other)));
            Assert.AreEqual(0, fixture.Library.ChartPackagesPending.Count);
            CollectionAssert.AreEqual(diff, File.ReadAllBytes(Path.Combine(fixture.Destination, "diff.bms")));
            if (bundled) { CollectionAssert.AreEqual(companion, File.ReadAllBytes(Path.Combine(fixture.Destination, "companion.bms"))); }
        }
        finally { TempDirectoryPublisher.TryDeleteManagedPath(root); }
    }

    /// <summary>平坦な共有資源で発見した一式を導入し、BMSとbmsonの先頭区切り付き使用音源、相対位置のプレビュー、別題の同梱譜面を実バイトで確認します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PlaylistCollection_MixedWorkPreservesReferencedPreview(bool bmson)
    {
        await using var fixture = new AutomaticContinuationFixture(new ApplicationDatabaseScope(), false, false);
        await fixture.InitializeAsync();
        string root = TempDirectoryPublisher.Get("collection-fixture");
        try
        {
            string archive = Path.Combine(root, "mixed.zip");
            string filename = bmson ? "selected.bmson" : "selected.bms";
            byte[] chart = Encoding.UTF8.GetBytes(bmson
                ? CreateBmsonJsonWithSound("/tone.wav").Replace("\"Resource\"", "\"Selected\",\"preview_music\":\"sample/listen.ogg\"")
                : CreateValidBmsText("Selected").Replace("sound.wav", "\\tone.wav") + "#PREVIEW sample/listen.ogg\n");
            byte[] sound = [8, 5];
            byte[] preview = [3, 1, 4, 2];
            byte[] unrelated = Chart("Other", "other.wav", "other");
            using (ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                Put(zip, filename, chart);
                Put(zip, "tone.wav", sound);
                Put(zip, "sample/listen.ogg", preview);
                Put(zip, "other.bms", unrelated);
                Put(zip, "other.wav", [9]);
            }
            using IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session;
            PlaylistCollectionArtifact input = await session.InspectAsync(archive, default);
            string md5 = Hash(chart);
            PlaylistCollectionInstallResult result = await session.ApplyAsync([new(md5, input)], false, default);
            Assert.IsTrue(result.Owned.Contains(md5), fixture.Failure?.Exception.ToString());
            string installed = fixture.Library.ChartPackagesInstalled.Single().ChartEntries.Single(entry => entry.Chart.Md5 == md5).Chart.Path;
            string directory = Path.GetDirectoryName(installed) ?? throw new AssertFailedException();
            CollectionAssert.AreEqual(chart, File.ReadAllBytes(installed));
            CollectionAssert.AreEqual(sound, File.ReadAllBytes(Path.Combine(directory, "tone.wav")));
            CollectionAssert.AreEqual(preview, File.ReadAllBytes(Path.Combine(directory, "sample", "listen.ogg")));
            CollectionAssert.AreEqual(new byte[] { 9 }, File.ReadAllBytes(Path.Combine(directory, "other.wav")));
            CollectionAssert.AreEqual(unrelated, File.ReadAllBytes(Path.Combine(directory, "other.bms")));
            Assert.IsTrue(session.IsOwned(Hash(unrelated)));
        }
        finally { TempDirectoryPublisher.TryDeleteManagedPath(root); }
    }

    /// <summary>通常の発見位置のまま、解放後の保留から親音源とプレビューを読みます。兄弟が導入済みでも元の配置を保ち、一式に属する子譜面だけに入れ子警告を付けます。書庫外参照のファイルは元の位置に残します。</summary>
    [TestMethod]
    [DataRow("mixed", true)]
    [DataRow("single", true)]
    [DataRow("siblings", true)]
    [DataRow("siblings", false)]
    public async Task PlaylistCollection_PendingWorkKeepsRelativeParentAudio(string layout, bool collection)
    {
        var scope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(scope, false, false);
        fixture.Options = fixture.CreateOptions(enabled: true, deleteSource: true, keepNewPending: false);
        await fixture.InitializeAsync();
        string root = TempDirectoryPublisher.Get("collection-fixture");
        try
        {
            string marker = Path.Combine(root, "external.wav");
            File.WriteAllBytes(marker, [71]);
            bool mixed = layout == "mixed";
            string leadingSeparator = mixed ? "/" : string.Empty;
            string externalRelative = leadingSeparator + "../../" + Path.GetFileName(root) + "/external.wav";
            string chartName = layout == "siblings" ? "selected.bmson" : "selected.bms";
            byte[] selected = Encoding.UTF8.GetBytes(layout == "siblings"
                ? CreateBmsonJsonWithSound("../shared/tone.wav").Replace("\"Resource\"", "\"Selected\",\"preview_music\":\"../shared/sample.ogg\"")
                : CreateValidBmsText("Selected").Replace("sound.wav", leadingSeparator + "../shared/tone.wav") + "#PREVIEW ../shared/sample.ogg\n"
                    + "#WAV02 " + externalRelative + "\n#WAV03 " + marker + "\n#WAV04 /rooted.wav\n"
                    + "#WAV05 \\\\host\\share\\unc.wav\n#WAV06 C:drive.wav\n#00211:02030506\n");
            byte[] sound = [5, 8, 13];
            byte[] preview = [6, 2, 5];
            byte[] rootedSound = [3, 9];
            byte[] readme = [7, 3];
            byte[] other = Chart("Other", "other.wav", "other");
            string md5 = Hash(selected);
            string archive = Path.Combine(root, "mixed.zip");
            using (ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                if (layout != "single")
                {
                    string prefix = mixed ? string.Empty : "other/";
                    Put(zip, prefix + "other.bms", other);
                    Put(zip, prefix + "other.wav", [1]);
                    Put(zip, prefix + "other.txt", [9]);
                }
                Put(zip, "sub/" + chartName, selected);
                Put(zip, "sub/readme.txt", readme);
                if (mixed)
                {
                    Put(zip, "sub/rooted.wav", rootedSound);
                    Put(zip, "sub/host/share/unc.wav", [17]);
                    Put(zip, "sub/drive.wav", [19]);
                }
                Put(zip, "shared/tone.wav", sound);
                Put(zip, "shared/sample.ogg", preview);
                Put(zip, "shared/unused.wav", [2]);
            }
            if (collection)
            {
                using IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session;
                PlaylistCollectionArtifact input = await session.InspectAsync(archive, default);
                PlaylistCollectionInstallResult result = await session.ApplyAsync([new(md5, input)], true, default, [input]);
                Assert.IsNull(result.Failure, result.Failure?.ToString());
                CollectionAssert.AreEquivalent(new[] { md5 }, result.Pending.ToArray());
                Assert.IsEmpty(result.Owned);
            }
            else
            {
                Assert.IsTrue(fixture.Owner.AcquireAndTryEnqueueDroppedPaths([archive]).Succeeded);
                await fixture.Owner.WaitForIdleAsync();
            }
            Assert.IsNull(fixture.Failure, fixture.Failure?.Exception.ToString());
            using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
            ChartPackage pending = fixture.Library.ChartPackagesPending.Single();
            string dbRoot = db.Table<LR2SongDBExtended.install>().Single().path;
            Assert.AreEqual(dbRoot, pending.path);
            ChartFile chart = pending.ChartEntries.Single(entry => entry.Chart.Md5 == md5).Chart;
            Assert.AreEqual(md5, chart.Md5);
            Assert.IsTrue(string.IsNullOrEmpty(chart.InstallDestination));
            Assert.IsTrue(chart.Warnings.Any(w => w.Kind == ChartWarningKind.UnsupportedResourcePath));
            Assert.AreEqual(mixed, chart.Warnings.Any(w => w.Kind == ChartWarningKind.NestedChartFileInPackage));
            Assert.IsFalse(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(md5));
            bool siblingInstalled = layout == "siblings";
            Assert.AreEqual(siblingInstalled, fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(Hash(other)));
            Assert.HasCount(siblingInstalled ? 1 : 0, fixture.Library.ChartPackagesInstalled);
            if (siblingInstalled)
            {
                string installed = Path.Combine(fixture.LibraryRoot, "Other", "other.bms");
                Assert.AreEqual(Hash(other), db.Find<LR2SongDB.song>(installed)?.hash);
                CollectionAssert.AreEqual(other, File.ReadAllBytes(installed));
            }

            string chartDirectory = Path.GetDirectoryName(chart.Path) ?? throw new AssertFailedException();
            string extracted = Path.GetDirectoryName(chartDirectory) ?? throw new AssertFailedException();
            Assert.AreEqual(mixed ? extracted : chartDirectory, dbRoot);
            Assert.AreEqual(Path.Combine(extracted, "sub", chartName), chart.Path);
            CollectionAssert.AreEqual(selected, File.ReadAllBytes(chart.Path));
            CollectionAssert.AreEqual(readme, File.ReadAllBytes(Path.Combine(chartDirectory, "readme.txt")));
            CollectionAssert.AreEqual(sound, File.ReadAllBytes(Path.Combine(chartDirectory, "../shared/tone.wav")));
            CollectionAssert.AreEqual(preview, File.ReadAllBytes(Path.Combine(chartDirectory, "../shared/sample.ogg")));
            CollectionAssert.AreEqual(new byte[] { 2 }, File.ReadAllBytes(Path.Combine(chartDirectory, "../shared/unused.wav")));
            if (mixed)
            {
                Assert.AreEqual(Hash(other), pending.ChartEntries.Single(entry => entry.Chart.Md5 != md5).Chart.Md5);
                CollectionAssert.AreEqual(other, File.ReadAllBytes(Path.Combine(extracted, "other.bms")));
                CollectionAssert.AreEqual(rootedSound, File.ReadAllBytes(Path.Combine(chartDirectory, "rooted.wav")));
                CollectionAssert.AreEqual(new byte[] { 17 }, File.ReadAllBytes(Path.Combine(chartDirectory, "host", "share", "unc.wav")));
                CollectionAssert.AreEqual(new byte[] { 19 }, File.ReadAllBytes(Path.Combine(chartDirectory, "drive.wav")));
            }
            if (siblingInstalled) { Assert.IsFalse(File.Exists(Path.Combine(extracted, "other", "other.bms"))); }
            Assert.IsFalse(File.Exists(Path.Combine(extracted, "external.wav")));
            Assert.IsFalse(File.Exists(Path.Combine(chartDirectory, "external.wav")));
            CollectionAssert.AreEqual(new byte[] { 71 }, File.ReadAllBytes(marker));
        }
        finally { TempDirectoryPublisher.TryDeleteManagedPath(root); }
    }

    /// <summary>DB確定前後の故障でも先行確定を保ち、復旧用の譜面から元の相対位置の音源とプレビューを読めます。同じ書庫の兄弟と添付物を保持し、検査だけの別書庫を回収します。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task PlaylistCollection_FailedFinalBatchPreservesDurabilityAndRecoveryInputs(bool afterCommit, bool cancelDuringCopy)
    {
        var scope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(scope, false, false);
        await fixture.InitializeAsync();
        string root = TempDirectoryPublisher.Get("collection-fixture");
        string? finalExtraction = null;
        try
        {
            byte[] earlier = Chart("Earlier", "earlier.wav", "committed");
            byte[] body = Chart("Body", "body.wav", "body");
            byte[] patch = Encoding.ASCII.GetBytes(CreateValidBmsText("Patch").Replace("sound.wav", "../shared/tone.wav")
                + "#PREVIEW ../shared/sample.ogg\n#WAV02 missing.wav\n#00211:02\n");
            byte[] tone = [3, 5, 8];
            byte[] preview = [1, 4, 9];
            byte[] readme = [6, 2];
            byte[] unrelated = Chart("Unrelated", "unrelated.wav", "mismatch");
            string installedBody = Path.Combine(fixture.LibraryRoot, "Body", "base.bms");
            string bodyMd5 = Hash(body);
            string patchMd5 = Hash(patch);
            string cause = "collection-batch-failure";
            string bodySource;
            string patchSource;
            string patchChart;
            string? unusedArchiveRoot = null;
            string unusedWork;
            PlaylistCollectionInstallResult terminal;
            var notifications = new List<(bool LibraryReleased, bool InputsReclaimed)>();
            fixture.Owner.CompletionPublished += _ => ObserveTerminal();
            fixture.Owner.FailurePublished += _ => ObserveTerminal();
            void ObserveTerminal() => notifications.Add((!fixture.Library.OperationAdmission.IsActive, !Directory.Exists(unusedArchiveRoot)));
            using (IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session)
            {
                string unusedArchive = Path.Combine(root, "mismatch.zip");
                using (ZipArchive zip = ZipFile.Open(unusedArchive, ZipArchiveMode.Create))
                {
                    Put(zip, "unrelated.bms", unrelated);
                    Put(zip, "unrelated.wav", [4]);
                }
                PlaylistCollectionArtifact mismatch = await session.InspectAsync(unusedArchive, default);
                Assert.IsFalse(mismatch.Md5s.Contains(bodyMd5));
                Assert.IsFalse(mismatch.Md5s.Contains(patchMd5));
                unusedArchiveRoot = mismatch.FindChart(Hash(unrelated)).path;
                Assert.IsTrue(File.Exists(Path.Combine(unusedArchiveRoot, "unrelated.bms")));

                string first = Path.Combine(root, "earlier.zip");
                using (ZipArchive zip = ZipFile.Open(first, ZipArchiveMode.Create))
                {
                    Put(zip, "earlier.bms", earlier);
                    Put(zip, "earlier.wav", [1]);
                }
                PlaylistCollectionArtifact previous = await session.InspectAsync(first, default);
                PlaylistCollectionInstallResult committed = await session.ApplyAsync([new(Hash(earlier), previous)], false, default);
                Assert.IsTrue(committed.Owned.Contains(Hash(earlier)), fixture.Failure?.Exception.ToString());

                string final = Path.Combine(root, "final.zip");
                using (ZipArchive zip = ZipFile.Open(final, ZipArchiveMode.Create))
                {
                    Put(zip, "Body/base.bms", body);
                    Put(zip, "Body/body.wav", [2, 3]);
                    Put(zip, "Patch/patch.bms", patch);
                    Put(zip, "shared/tone.wav", tone);
                    Put(zip, "shared/sample.ogg", preview);
                    Put(zip, "readme.txt", readme);
                    Put(zip, "Unused/unrelated.bms", unrelated);
                    Put(zip, "Unused/unrelated.wav", [5]);
                }
                PlaylistCollectionArtifact input = await session.InspectAsync(final, default);
                bodySource = input.FindChart(bodyMd5).path;
                ChartPackage patchPackage = input.FindChart(patchMd5);
                patchSource = patchPackage.path;
                patchChart = patchPackage.ChartEntries.Single().Chart.Path;
                Assert.AreEqual("Patch", Path.GetFileName(patchSource));
                finalExtraction = Path.GetDirectoryName(patchSource);
                unusedWork = input.FindChart(Hash(unrelated)).path;
                Assert.IsTrue(File.Exists(Path.Combine(unusedWork, "unrelated.bms")));
                string table = afterCommit ? "maintenance" : "song";
                ExecuteSongDbFixtureTransaction(scope, fixture.Database, db => db.Execute(
                    $"CREATE TRIGGER fail_collection_batch BEFORE INSERT ON {table} WHEN NEW.path = '{installedBody.Replace("'", "''")}' "
                    + (afterCommit ? "AND NEW.wav_files_existing = 1 " : "")
                    + $"BEGIN SELECT RAISE(ABORT, '{cause}'); END;"));
                using var cancellation = new CancellationTokenSource();
                if (cancelDuringCopy) { fixture.Files.BeforeCopy = _ => cancellation.Cancel(); }
                terminal = await session.ApplyAsync([new(bodyMd5, input), new(patchMd5, input)], true, cancellation.Token);
                Assert.AreEqual(cancelDuringCopy, cancellation.IsCancellationRequested);
                Assert.IsEmpty(notifications);
                Assert.IsTrue(Directory.Exists(unusedArchiveRoot));
            }
            Assert.IsNotNull(terminal.Failure);
            Assert.IsTrue(notifications.All(notification => notification.LibraryReleased && notification.InputsReclaimed));
            Assert.HasCount(2, notifications);
            StringAssert.Contains(terminal.Failure.ToString(), cause);
            Assert.IsNotNull(fixture.Result);
            LibraryMutationSessionReceipt receipt = fixture.Result.SessionReceipt;
            Assert.IsTrue(receipt.HasRequiredFailure);
            Assert.AreEqual(afterCommit, receipt.DurableCommit);
            Assert.AreEqual(afterCommit, receipt.HasDurableFinalizationFailure);
            StringAssert.Contains(receipt.PrimaryFailure.ToString(), cause);
            Assert.AreEqual(0, terminal.AlreadyOwned.Count);
            CollectionAssert.AreEquivalent(afterCommit ? new[] { bodyMd5 } : Array.Empty<string>(), terminal.Owned.ToArray());
            CollectionAssert.AreEquivalent(afterCommit ? new[] { bodyMd5 } : Array.Empty<string>(), terminal.NewlyOwnedPackageMd5s.ToArray());
            Assert.AreEqual(0, terminal.Pending.Count);
            Assert.AreEqual(0, fixture.Library.ChartPackagesPending.Count);
            Assert.IsFalse(Directory.Exists(unusedArchiveRoot));
            OwnedChartHashIndexVersionedSnapshot owned = fixture.Library.GetOwnedChartHashIndexSnapshot();
            Assert.IsTrue(owned.ContainsMd5(Hash(earlier)));
            Assert.AreEqual(afterCommit, owned.ContainsMd5(bodyMd5));
            Assert.IsFalse(owned.ContainsMd5(patchMd5));
            using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
            string prior = Path.Combine(fixture.LibraryRoot, "Earlier", "earlier.bms");
            Assert.IsNotNull(db.Find<LR2SongDB.song>(prior));
            CollectionAssert.AreEqual(earlier, File.ReadAllBytes(prior));
            Assert.AreEqual(afterCommit, db.Find<LR2SongDB.song>(installedBody) != null);
            string bodyDirectory = Path.Combine(fixture.LibraryRoot, "Body");
            Assert.IsTrue(receipt.ConfirmedTargets.Any(t => string.Equals(t.DestinationPath, bodyDirectory, StringComparison.OrdinalIgnoreCase)));
            CollectionAssert.AreEqual(body, File.ReadAllBytes(installedBody));
            CollectionAssert.AreEqual(new byte[] { 2, 3 }, File.ReadAllBytes(Path.Combine(bodyDirectory, "body.wav")));
            var pendingRows = db.Table<LR2SongDBExtended.install>().ToList();
            Assert.AreEqual(afterCommit ? 1 : 0, pendingRows.Count);
            if (afterCommit)
            {
                string registeredPath = pendingRows.Single().path;
                Assert.AreEqual(patchSource, registeredPath);
                CollectionAssert.AreEqual(patch, File.ReadAllBytes(Path.Combine(registeredPath, "patch.bms")));
            }
            else
            {
                Assert.IsTrue(receipt.RecoveryCandidatePaths.Contains(bodySource, StringComparer.OrdinalIgnoreCase));
                CollectionAssert.AreEqual(body, File.ReadAllBytes(Path.Combine(bodySource, "base.bms")));
                CollectionAssert.AreEqual(new byte[] { 2, 3 }, File.ReadAllBytes(Path.Combine(bodySource, "body.wav")));
            }
            CollectionAssert.AreEqual(patch, File.ReadAllBytes(patchChart));
            string chartDirectory = Path.GetDirectoryName(patchChart) ?? throw new AssertFailedException();
            CollectionAssert.AreEqual(tone, File.ReadAllBytes(Path.Combine(chartDirectory, "../shared/tone.wav")));
            CollectionAssert.AreEqual(preview, File.ReadAllBytes(Path.Combine(chartDirectory, "../shared/sample.ogg")));
            CollectionAssert.AreEqual(unrelated, File.ReadAllBytes(Path.Combine(unusedWork, "unrelated.bms")));
            CollectionAssert.AreEqual(readme, File.ReadAllBytes(Path.Combine(chartDirectory, "../readme.txt")));
        }
        finally
        {
            if (finalExtraction != null) { TempDirectoryPublisher.TryDeleteManagedPath(finalExtraction); }
            TempDirectoryPublisher.TryDeleteManagedPath(root);
        }
    }

    /// <summary>収集は壊れたZIP、署名不明RAR、危険なエントリを含むZIPを譜面ゼロとし、読取り排他は故障として返します。終了後に管理元を回収し、譜面や保留を登録しません。</summary>
    [TestMethod]
    [DoNotParallelize]
    [DataRow("broken.zip")]
    [DataRow("unknown.rar")]
    [DataRow("truncated-rar5.rar")]
    [DataRow("unsafe.zip")]
    [DataRow("locked.zip")]
    public async Task PlaylistCollection_DistinguishesRejectedArchiveFromReadFailure(string name)
    {
        var scope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(scope, false, false);
        await fixture.InitializeAsync();
        string root = TempDirectoryPublisher.Get("collection-fixture");
        try
        {
            byte[] target = Chart("Target", "target.wav", "selected");
            string md5 = Hash(target);
            string path = Path.Combine(root, name);
            if (name is "unsafe.zip" or "locked.zip")
            {
                using ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create);
                Put(zip, "target.bms", target);
                Put(zip, "target.wav", [1]);
                if (name == "unsafe.zip") { Put(zip, "../outside.wav", [2]); }
            }
            else if (name == "truncated-rar5.rar") { File.WriteAllBytes(path, File.ReadAllBytes(GetArchiveFixturePath("fixture.rar"))[..8]); }
            else { File.WriteAllBytes(path, [1, 2, 3]); }
            using (IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session)
            {
                if (name == "locked.zip")
                {
                    using FileStream locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
                    await Assert.ThrowsExactlyAsync<IOException>(() => session.InspectAsync(path, default));
                }
                else
                {
                    PlaylistCollectionArtifact input = await session.InspectAsync(path, default);
                    Assert.IsFalse(input.IsOpenedArchive);
                    Assert.AreEqual(0, input.Md5s.Count);
                    Assert.AreEqual(0, input.Packages.Count);
                    PlaylistCollectionInstallResult result = await session.ApplyAsync([new(md5, input)], true, default);
                    Assert.IsNull(result.Failure, result.Failure?.ToString());
                    Assert.AreEqual(0, result.Owned.Count);
                    Assert.AreEqual(0, result.Pending.Count);
                }
                Assert.IsFalse(session.IsOwned(md5));
            }
            Assert.IsFalse(File.Exists(path));
            using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
            Assert.AreEqual(0, db.Table<LR2SongDB.song>().Count(row => row.hash == md5));
            Assert.AreEqual(0, db.Table<LR2SongDBExtended.install>().Count());
        }
        finally { TempDirectoryPublisher.TryDeleteManagedPath(root); }
    }

    /// <summary>収集セッションが実ZIPの内容を拒否すると、展開先を直ちに回収します。削除を実ファイルの排他で妨げた場合は、別の借用候補を引き続き検査し、排他解放後のセッション終端で展開先を回収します。両方の借用原本の実バイトを保持します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PlaylistCollection_ReclaimsRejectedBorrowedArchiveExtraction(bool blockEarlyCleanup)
    {
        await using var fixture = new AutomaticContinuationFixture(new ApplicationDatabaseScope(), false, false);
        await fixture.InitializeAsync();
        string root = TempDirectoryPublisher.Get("collection-fixture");
        List<string> cleanupAttempts = [];
        FileStream? locked = null;
        try
        {
            string rejectedRaw = Path.Combine(root, "rejected.raw");
            using (ZipArchive zip = ZipFile.Open(rejectedRaw, ZipArchiveMode.Create))
            {
                Put(zip, "target.bms", Chart("Target", "tone.wav", "rejected"));
                Put(zip, "../outside.wav", [2]);
            }
            string acceptedRaw = Path.Combine(root, "accepted.raw");
            byte[] chart = Chart("Accepted", "tone.wav", "next");
            using (ZipArchive zip = ZipFile.Open(acceptedRaw, ZipArchiveMode.Create))
            {
                Put(zip, "target.bms", chart);
                Put(zip, "tone.wav", [7]);
            }
            byte[] rejectedOriginal = File.ReadAllBytes(rejectedRaw);
            byte[] acceptedOriginal = File.ReadAllBytes(acceptedRaw);
            fixture.Files.BeforeDeleteDirectory = path =>
            {
                cleanupAttempts.Add(path);
                if (blockEarlyCleanup && cleanupAttempts.Count == 1)
                {
                    // 最初の実削除を妨げる排他を作り、セッション終端の回収前に解放します。
                    locked = File.Open(Path.Combine(path, "cleanup-lock"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                }
            };

            string rejectedExtraction;
            using (IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session)
            {
                try
                {
                    PlaylistCollectionArtifact rejected = await session.InspectBorrowedAsync(rejectedRaw, "rejected.zip", default);
                    Assert.AreEqual(PlaylistCollectionEmptyReason.UnsafeArchivePath, rejected.EmptyReason);
                    Assert.IsEmpty(rejected.Packages);
                    Assert.HasCount(1, cleanupAttempts);
                    rejectedExtraction = cleanupAttempts.Single();
                    if (blockEarlyCleanup) { Assert.IsNotNull(locked); }
                    Assert.AreEqual(blockEarlyCleanup, Directory.Exists(rejectedExtraction));
                    CollectionAssert.AreEqual(rejectedOriginal, File.ReadAllBytes(rejectedRaw));

                    PlaylistCollectionArtifact accepted = await session.InspectBorrowedAsync(acceptedRaw, "accepted.zip", default);
                    Assert.IsTrue(accepted.IsOpenedArchive);
                    CollectionAssert.AreEquivalent(new[] { Hash(chart) }, accepted.Md5s.ToArray());
                    string acceptedChart = accepted.Packages.Single().ChartEntries.Single().Chart.Path;
                    CollectionAssert.AreEqual(chart, File.ReadAllBytes(acceptedChart));
                    Assert.AreEqual(blockEarlyCleanup, Directory.Exists(rejectedExtraction));
                }
                finally { locked?.Dispose(); }
            }
            Assert.IsFalse(Directory.Exists(rejectedExtraction));
            CollectionAssert.AreEqual(rejectedOriginal, File.ReadAllBytes(rejectedRaw));
            CollectionAssert.AreEqual(acceptedOriginal, File.ReadAllBytes(acceptedRaw));
        }
        finally
        {
            fixture.Files.BeforeDeleteDirectory = null;
            foreach (string path in cleanupAttempts) { TempDirectoryPublisher.TryDeleteManagedPath(path); }
            TempDirectoryPublisher.TryDeleteManagedPath(root);
        }
    }

    /// <summary>同じ借用原本を異なる形式で開き、選ばれた実デコーダが一致する場合だけ既成立の書庫を再利用します。正常な譜面ゼロ書庫と入力拒否を区別します。</summary>
    [TestMethod]
    [DataRow("auto-first")]
    [DataRow("empty")]
    [DataRow("prefixed")]
    public async Task PlaylistCollection_BorrowedArchiveReusesOnlyItsEffectiveDecoder(string layout)
    {
        await using var fixture = new AutomaticContinuationFixture(new ApplicationDatabaseScope(), false, false);
        await fixture.InitializeAsync();
        string root = TempDirectoryPublisher.Get("collection-fixture");
        try
        {
            string raw = Path.Combine(root, "response.raw");
            byte[] target = Chart("Song", "sound.wav", "borrowed");
            using (ZipArchive zip = ZipFile.Open(raw, ZipArchiveMode.Create))
            {
                Put(zip, "sound.wav", [7]);
                if (layout != "empty") { Put(zip, "target.bms", target); }
            }
            if (layout == "prefixed")
            {
                File.WriteAllBytes(raw, [.. Enumerable.Repeat((byte)0x42, 64), .. File.ReadAllBytes(raw)]);
            }
            byte[] original = File.ReadAllBytes(raw);
            int extractions = 0;
            string? extracted = null;
            fixture.Files.BeforeTimestamp = path =>
            {
                if (Path.GetFileName(path) == "sound.wav") { extractions++; extracted = Path.GetDirectoryName(path); }
            };
            using (IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session)
            {
                PlaylistCollectionArtifact wrong = await session.InspectBorrowedAsync(raw, "wrong.7z", default);
                Assert.IsFalse(wrong.IsOpenedArchive);
                Assert.AreEqual(0, wrong.Md5s.Count);
                PlaylistCollectionArtifact opened = await session.InspectBorrowedAsync(raw, layout == "auto-first" ? "first.rar" : "first.zip", default);
                Assert.IsTrue(opened.IsOpenedArchive);
                CollectionAssert.AreEquivalent(layout == "empty" ? Array.Empty<string>() : new[] { Hash(target) }, opened.Md5s.ToArray());
                Assert.AreSame(opened, await session.InspectBorrowedAsync(raw, "alias.zip", default, [opened]));
                PlaylistCollectionArtifact rar = await session.InspectBorrowedAsync(raw, "alias.rar", default, [opened]);
                if (layout == "prefixed") { Assert.IsFalse(rar.IsOpenedArchive); Assert.AreEqual(0, rar.Md5s.Count); }
                else { Assert.AreSame(opened, rar); }
                Assert.IsFalse((await session.InspectBorrowedAsync(raw, "still-wrong.7z", default, [opened])).IsOpenedArchive);
                Assert.AreEqual(1, extractions);
            }
            Assert.IsNotNull(extracted);
            Assert.IsFalse(Directory.Exists(extracted));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(raw));
        }
        finally { TempDirectoryPublisher.TryDeleteManagedPath(root); }
    }

    /// <summary>借用する単体譜面は実効名で私有コピーを導入し、元のバイトを収集元へ残します。</summary>
    [TestMethod]
    public async Task PlaylistCollection_BorrowedChartInstallsItsNamedCopy()
    {
        var scope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(scope, false, false);
        await fixture.InitializeAsync();
        string root = TempDirectoryPublisher.Get("collection-fixture");
        try
        {
            string raw = Path.Combine(root, "response.raw");
            byte[] target = Chart("Song", "sound.wav", "borrowed");
            File.WriteAllBytes(raw, target);
            string md5 = Hash(target);
            using (IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session)
            {
                foreach (string name in new[] { "../escaped.bms", "NUL.bms", "unsupported.txt" })
                {
                    Assert.AreEqual(0, (await session.InspectBorrowedAsync(raw, name, default)).Md5s.Count);
                }
                PlaylistCollectionArtifact chart = await session.InspectBorrowedAsync(raw, "accepted.bms", default);
                Assert.IsFalse(chart.IsOpenedArchive);
                Assert.AreEqual("accepted.bms", Path.GetFileName(chart.FindChart(md5).path));
                PlaylistCollectionInstallResult result = await session.ApplyAsync([new(md5, chart)], true, default);
                Assert.IsNull(result.Failure, result.Failure?.ToString());
                CollectionAssert.AreEquivalent(new[] { md5 }, result.Owned.ToArray());
            }
            string installed = Path.Combine(fixture.Destination, "accepted.bms");
            CollectionAssert.AreEqual(target, File.ReadAllBytes(installed));
            using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
            Assert.IsNotNull(db.Find<LR2SongDB.song>(installed));
            CollectionAssert.AreEqual(target, File.ReadAllBytes(raw));
        }
        finally { TempDirectoryPublisher.TryDeleteManagedPath(root); }
    }

    /// <summary>展開途中の取消または必須日時の復元失敗でも、実際の展開先と譲受元を終了時に回収し、ライブラリ登録を始めません。</summary>
    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task PlaylistCollection_FailedInspectionReleasesItsManagedInputs(bool cancel, bool fail)
    {
        await using var fixture = new AutomaticContinuationFixture(new ApplicationDatabaseScope(), false, false);
        await fixture.InitializeAsync();
        string root = TempDirectoryPublisher.Get("collection-fixture");
        try
        {
            string archive = Path.Combine(root, "input.zip");
            using (ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            { Put(zip, "target.bms", Chart("Target", "sound.wav", "target")); }
            string? expanded = null;
            using var cancellation = new CancellationTokenSource();
            fixture.Files.BeforeTimestamp = path =>
            {
                expanded = Path.GetDirectoryName(path);
                if (cancel) { cancellation.Cancel(); }
                if (fail) { throw new IOException("collection-timestamp"); }
            };
            using (IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session)
            {
                if (fail)
                {
                    InvalidDataException failure = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => session.InspectAsync(archive, cancellation.Token));
                    Assert.IsInstanceOfType<IOException>(failure.GetBaseException());
                    Assert.AreEqual("collection-timestamp", failure.GetBaseException().Message);
                }
                else { await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => session.InspectAsync(archive, cancellation.Token)); }
            }
            Assert.IsNotNull(expanded);
            Assert.IsFalse(Directory.Exists(expanded));
            Assert.IsFalse(File.Exists(archive));
            Assert.AreEqual(0, fixture.Library.ChartPackagesPending.Count);
            Assert.AreEqual(0, fixture.Library.ChartPackagesInstalled.Count);
        }
        finally { TempDirectoryPublisher.TryDeleteManagedPath(root); }
    }

    /// <summary>同一MD5の二作品を取得後、最初の作品の同梱難易度だけを導入します。選択譜面の導入時も追加本体の配置失敗時も、残る新規可能作品を採用し、その所持・保留を実終端で返します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PlaylistCollection_UsesCurrentCopyAfterPriorInstall(bool failBodyCopy)
    {
        var scope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(scope, false, false);
        await fixture.InitializeAsync();
        string root = TempDirectoryPublisher.Get("collection-fixture");
        string? patchRoot = null;
        try
        {
            byte[] target = Chart("Target", "target.wav", "selected");
            string md5 = Hash(target);
            var sounds = new Dictionary<string, byte[]> { ["First"] = [1, 2], ["Second"] = [3, 4] };
            string archive = Path.Combine(root, "copies.zip");
            using (ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                foreach ((string name, byte[] sound) in sounds)
                {
                    Put(zip, name + "/target.bms", target);
                    Put(zip, name + "/target.wav", sound);
                    Put(zip, name + "/companion.bms", Chart("Target", name + ".wav", name));
                    Put(zip, name + "/" + name + ".wav", sound);
                }
            }
            string first;
            string other;
            string priorPath;
            byte[] companion;
            using (IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session)
            {
                PlaylistCollectionArtifact copies = await session.InspectAsync(archive, default);
                foreach (string name in sounds.Keys) { Assert.IsTrue(copies.MatchesBody(copies, Hash(Chart("Target", name + ".wav", name)))); }
                first = Path.GetFileName(copies.FindChart(md5).path);
                other = sounds.Keys.Single(name => name != first);
                var choice = new PlaylistCollectionInstallChoice(md5, copies);
                if (failBodyCopy)
                {
                    string patch = Path.Combine(root, "standalone.bms");
                    File.WriteAllBytes(patch, target);
                    PlaylistCollectionArtifact diff = await session.InspectAsync(patch, default);
                    patchRoot = Path.GetDirectoryName(diff.FindChart(md5).path);
                    Assert.IsTrue(copies.MatchesBody(diff, md5));
                    choice = new(md5, diff, copies);
                }
                companion = Chart("Target", first + ".wav", first);
                string previous = Path.Combine(root, "prior.zip");
                using (ZipArchive zip = ZipFile.Open(previous, ZipArchiveMode.Create))
                {
                    Put(zip, "prior.bms", companion);
                    Put(zip, first + ".wav", sounds[first]);
                }
                string priorMd5 = Hash(companion);
                PlaylistCollectionArtifact prior = await session.InspectAsync(previous, default);
                PlaylistCollectionInstallResult seeded = await session.ApplyAsync([new(priorMd5, prior)], false, default);
                Assert.IsNull(seeded.Failure, seeded.Failure?.ToString());
                CollectionAssert.AreEquivalent(new[] { priorMd5 }, seeded.Owned.ToArray());
                Assert.IsTrue(session.IsOwned(priorMd5));
                Assert.IsFalse(session.IsOwned(md5));
                priorPath = fixture.Library.BmsCharts.Single(c => c.Md5 == priorMd5).Path;
                fixture.Options = fixture.Options with { FolderNameFormat = "copy-%TITLE%" };
                bool faultInjected = false;
                if (failBodyCopy)
                {
                    fixture.Files.BeforeCopy = _ => { faultInjected = true; throw new IOException("collection-copy-failure"); };
                }
                PlaylistCollectionInstallResult result = await session.ApplyAsync([choice], true, default);
                Assert.AreEqual(failBodyCopy, faultInjected);
                Assert.AreEqual(failBodyCopy, result.Failure != null, result.Failure?.ToString());
                Assert.AreEqual(0, result.AlreadyOwned.Count);
                string otherMd5 = Hash(Chart("Target", other + ".wav", other));
                CollectionAssert.AreEquivalent(failBodyCopy ? Array.Empty<string>() : new[] { md5, otherMd5 }, result.NewlyOwnedPackageMd5s.ToArray());
                CollectionAssert.AreEquivalent(failBodyCopy ? Array.Empty<string>() : new[] { md5 }, result.Owned.ToArray());
                CollectionAssert.AreEquivalent(failBodyCopy ? new[] { md5 } : Array.Empty<string>(), result.Pending.ToArray());
                Assert.AreEqual(!failBodyCopy, session.IsOwned(md5));
                Assert.IsTrue(session.IsOwned(priorMd5));
                if (failBodyCopy)
                {
                    // 直前に保留した作品の別難易度を次の要求で選んでも、受付前の取消でその保留を再計上しない。
                    PlaylistCollectionInstallResult cancelled = await session.ApplyAsync([new(otherMd5, copies)], true, new CancellationToken(canceled: true));
                    Assert.IsNull(cancelled.Failure, cancelled.Failure?.ToString());
                    Assert.AreEqual(0, cancelled.Pending.Count);
                    Assert.AreEqual(0, cancelled.NewlyOwnedPackageMd5s.Count);
                }
            }
            using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
            CollectionAssert.AreEqual(companion, File.ReadAllBytes(priorPath));
            Assert.IsNotNull(db.Find<LR2SongDB.song>(priorPath));
            string directory = Path.Combine(fixture.LibraryRoot, "copy-Target");
            if (failBodyCopy)
            {
                Assert.AreEqual(0, db.Table<LR2SongDB.song>().Count(row => row.hash == md5));
                Assert.IsFalse(File.Exists(Path.Combine(directory, "target.bms")));
                directory = db.Table<LR2SongDBExtended.install>().Single().path;
                Assert.AreEqual(fixture.Library.ChartPackagesPending.Single().path, directory);
            }
            else
            {
                Assert.AreEqual(0, db.Table<LR2SongDBExtended.install>().Count());
                Assert.AreEqual(md5, db.Find<LR2SongDB.song>(Path.Combine(directory, "target.bms"))?.hash);
            }
            CollectionAssert.AreEqual(target, File.ReadAllBytes(Path.Combine(directory, "target.bms")));
            CollectionAssert.AreEqual(sounds[other], File.ReadAllBytes(Path.Combine(directory, "target.wav")));
            CollectionAssert.AreEqual(Chart("Target", other + ".wav", other), File.ReadAllBytes(Path.Combine(directory, "companion.bms")));
        }
        finally
        {
            if (patchRoot != null) { TempDirectoryPublisher.TryDeleteManagedPath(patchRoot); }
            TempDirectoryPublisher.TryDeleteManagedPath(root);
        }
    }

    /// <summary>選択MD5必須の本体はその譜面を含む新規可能作品だけを導入します。同梱難易度が検査前・検査後に所持済みとなれば、音源を補える別作品を導入せず差分を保留します。</summary>
    [TestMethod]
    [DataRow("eligible")]
    [DataRow("owned-before-inspection")]
    [DataRow("owned-after-inspection")]
    public async Task PlaylistCollection_RequiresSelectedMd5InInstallableBody(string timing)
    {
        var scope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(scope, false, false);
        await fixture.InitializeAsync();
        string root = TempDirectoryPublisher.Get("collection-fixture");
        string? patchRoot = null;
        try
        {
            byte[] target = Chart("Target", "target.wav", "selected");
            byte[] companion = Chart("Target", "companion.wav", "companion");
            byte[] other = Chart("Other", "target.wav", "supplement");
            string md5 = Hash(target);
            string otherMd5 = Hash(other);
            string patchSource;
            bool eligible = timing == "eligible";
            using (IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session)
            {
                string patch = Path.Combine(root, "patch.bms");
                File.WriteAllBytes(patch, target);
                PlaylistCollectionArtifact diff = await session.InspectAsync(patch, default);
                patchSource = diff.FindChart(md5).path;
                patchRoot = Path.GetDirectoryName(patchSource);
                if (timing == "owned-before-inspection") { await InstallCompanionAsync(); }
                string archive = Path.Combine(root, "body.zip");
                using (ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Create))
                {
                    Put(zip, "Rescue/target.bms", target);
                    Put(zip, "Rescue/target.wav", [1, 2]);
                    Put(zip, "Rescue/companion.bms", companion);
                    Put(zip, "Rescue/companion.wav", [2]);
                    Put(zip, "Other/other.bms", other);
                    Put(zip, "Other/target.wav", [3, 4]);
                }
                PlaylistCollectionArtifact body = await session.InspectAsync(archive, default);
                Assert.IsTrue(body.MatchesBody(diff, md5));
                Assert.AreEqual(timing != "owned-before-inspection", body.MatchesBody(diff, md5, requireSelectedMd5: true));
                if (timing == "owned-after-inspection") { await InstallCompanionAsync(); }
                PlaylistCollectionInstallResult result = await session.ApplyAsync([new(md5, diff, body, BodyRequiresSelectedMd5: true)], true, default);
                Assert.IsNull(result.Failure, result.Failure?.ToString());
                CollectionAssert.AreEquivalent(eligible ? new[] { md5 } : Array.Empty<string>(), result.Owned.ToArray());
                CollectionAssert.AreEquivalent(eligible ? Array.Empty<string>() : new[] { md5 }, result.Pending.ToArray());
                Assert.IsFalse(session.IsOwned(otherMd5));
                Assert.IsTrue(session.IsOwned(Hash(companion)));

                async Task InstallCompanionAsync()
                {
                    string previous = Path.Combine(root, "previous.zip");
                    using (ZipArchive zip = ZipFile.Open(previous, ZipArchiveMode.Create))
                    {
                        Put(zip, "prior.bms", companion);
                        Put(zip, "companion.wav", [2]);
                    }
                    PlaylistCollectionArtifact earlier = await session.InspectAsync(previous, default);
                    PlaylistCollectionInstallResult seeded = await session.ApplyAsync([new(Hash(companion), earlier)], false, default);
                    Assert.IsTrue(seeded.Owned.Contains(Hash(companion)), fixture.Failure?.Exception.ToString());
                    Assert.IsFalse(session.IsOwned(md5));
                }
            }
            using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
            Assert.AreEqual(0, db.Table<LR2SongDB.song>().Count(row => row.hash == otherMd5));
            Assert.IsFalse(Directory.Exists(Path.Combine(fixture.LibraryRoot, "Other")));
            string directory = Path.Combine(fixture.LibraryRoot, "Target");
            if (eligible)
            {
                string installed = Path.Combine(directory, "target.bms");
                CollectionAssert.AreEqual(target, File.ReadAllBytes(installed));
                CollectionAssert.AreEqual(new byte[] { 1, 2 }, File.ReadAllBytes(Path.Combine(directory, "target.wav")));
                Assert.AreEqual(md5, db.Find<LR2SongDB.song>(installed)?.hash);
                Assert.AreEqual(0, db.Table<LR2SongDBExtended.install>().Count());
            }
            else
            {
                CollectionAssert.AreEqual(companion, File.ReadAllBytes(Path.Combine(directory, "prior.bms")));
                Assert.AreEqual(0, db.Table<LR2SongDB.song>().Count(row => row.hash == md5));
                Assert.AreEqual(patchSource, db.Table<LR2SongDBExtended.install>().Single().path);
                CollectionAssert.AreEqual(target, File.ReadAllBytes(patchSource));
            }
        }
        finally
        {
            if (patchRoot != null) { TempDirectoryPublisher.TryDeleteManagedPath(patchRoot); }
            TempDirectoryPublisher.TryDeleteManagedPath(root);
        }
    }

    /// <summary>生成後・初回照合前に新規認定の二設定を変えても、同一MD5の実コピーは今回の音源100%・画像欠損許可、次回の音源90%・画像完全の条件で選ばれます。導入名には受付時の設定を使います。</summary>
    [TestMethod]
    public async Task PlaylistCollection_CapturesNewInstallRequirementsBeforeFirstInspection()
    {
        var scope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(scope, false, false);
        await fixture.InitializeAsync();
        fixture.Options = fixture.Options with { AutoNewInstallMinAudioHealth = 100, RequireCompleteUsedResourcesForAutoInstall = false };
        string root = TempDirectoryPublisher.Get("collection-fixture");
        try
        {
            foreach (bool next in new[] { false, true })
            {
                string song = next ? "Following" : "Current";
                string[] sounds = Enumerable.Range(1, 10).Select(i => song + i + ".wav").ToArray();
                byte[] chart = ChartWithTenSounds(song, sounds, "#BMP01 image.png\n#00204:01\n");
                byte[] fullDifficulty = Chart(song, sounds[0], "full");
                byte[] partialDifficulty = Chart(song, sounds[0], "partial");
                string md5 = Hash(chart);
                string archive = Path.Combine(root, song + ".zip");
                using (ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Create))
                {
                    foreach (string folder in new[] { "B-nine", "A-ten" })
                    {
                        bool fullAudio = folder == "A-ten";
                        Put(zip, folder + "/chart.bms", chart);
                        Put(zip, folder + "/another.bms", fullAudio ? fullDifficulty : partialDifficulty);
                        foreach (string sound in sounds.Take(fullAudio ? 10 : 9)) { Put(zip, folder + "/" + sound, [fullAudio ? (byte)10 : (byte)9]); }
                        if (!fullAudio) { Put(zip, folder + "/image.png", [3]); }
                    }
                }
                using IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session;
                fixture.Options = fixture.Options with { AutoNewInstallMinAudioHealth = 90, RequireCompleteUsedResourcesForAutoInstall = true, FolderNameFormat = "now-%TITLE%" };
                PlaylistCollectionArtifact input = await session.InspectAsync(archive, default);
                // 各コピー固有の難易度は自身の音源が揃っている。実MD5でそれぞれの新規認定を確認し、発見順に左右されない。
                Assert.AreEqual(!next, input.MatchesBody(input, Hash(fullDifficulty)));
                Assert.AreEqual(next, input.MatchesBody(input, Hash(partialDifficulty)));
                PlaylistCollectionInstallResult result = await session.ApplyAsync([new(md5, input)], false, default);
                Assert.IsNull(result.Failure, result.Failure?.ToString());
                CollectionAssert.AreEquivalent(new[] { md5 }, result.Owned.ToArray());
                Assert.IsTrue(session.IsOwned(md5));
                Assert.AreEqual(0, result.Pending.Count);
                string installed = Path.Combine(fixture.LibraryRoot, "now-" + song);
                string path = Path.Combine(installed, "chart.bms");
                CollectionAssert.AreEqual(chart, File.ReadAllBytes(path));
                CollectionAssert.AreEqual(new byte[] { next ? (byte)9 : (byte)10 }, File.ReadAllBytes(Path.Combine(installed, sounds[0])));
                Assert.AreEqual(next, File.Exists(Path.Combine(installed, "image.png")));
                Assert.AreEqual(!next, File.Exists(Path.Combine(installed, sounds[^1])));
                using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
                Assert.IsNotNull(db.Find<LR2SongDB.song>(path));
                Assert.AreEqual(0, db.Table<LR2SongDBExtended.install>().Count());
            }
        }
        finally { TempDirectoryPublisher.TryDeleteManagedPath(root); }
    }

    /// <summary>初段未確定の差分へ追加本体が音源9/10を供給すると、開始後に閾値を90%から100%へ上げても、今回は照合・本体確定後の再推定で実導入し、次回は本体を採用せず差分だけを保留します。</summary>
    [TestMethod]
    public async Task PlaylistCollection_CapturesAudioThresholdForBodyMatchAndReestimation()
    {
        var scope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(scope, false, false);
        await fixture.InitializeAsync();
        fixture.Options = fixture.Options with { InstallDestinationAutoApplyMinAudioHealth = 90 };
        string root = TempDirectoryPublisher.Get("collection-fixture");
        string? patchRoot = null;
        try
        {
            foreach (bool next in new[] { false, true })
            {
                using IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session;
                string song = next ? "Following" : "Current";
                string[] sounds = Enumerable.Range(1, 10).Select(i => song + i + ".wav").ToArray();
                byte[] patch = ChartWithTenSounds(song, sounds, "#GENRE patch\n");
                string md5 = Hash(patch);
                string patchFile = Path.Combine(root, "patch.bms");
                File.WriteAllBytes(patchFile, patch);
                PlaylistCollectionArtifact diff = await session.InspectAsync(patchFile, default);
                string source = diff.FindChart(md5).path;
                patchRoot = Path.GetDirectoryName(source);
                PlaylistCollectionInstallResult first = await session.ApplyAsync([new(md5, diff)], false, default);
                Assert.IsNull(first.Failure, first.Failure?.ToString());
                Assert.AreEqual(0, first.Pending.Count);
                Assert.AreEqual(0, first.Owned.Count);
                fixture.Options = fixture.Options with { InstallDestinationAutoApplyMinAudioHealth = 100 };
                byte[] baseChart = Chart(song, sounds[0], "base");
                string archive = Path.Combine(root, "base.zip");
                using (ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Create))
                {
                    Put(zip, "base.bms", baseChart);
                    foreach (string sound in sounds.Take(9)) { Put(zip, sound, [1]); }
                }
                PlaylistCollectionArtifact body = await session.InspectAsync(archive, default);
                bool match = body.MatchesBody(diff, md5);
                Assert.AreEqual(!next, match);
                PlaylistCollectionInstallResult final = await session.ApplyAsync([new(md5, diff, match ? body : null)], true, default);
                Assert.IsNull(final.Failure, final.Failure?.ToString());
                Assert.AreEqual(!next, session.IsOwned(md5));
                Assert.AreEqual(!next, session.IsOwned(Hash(baseChart)));
                CollectionAssert.AreEquivalent(next ? Array.Empty<string>() : new[] { md5 }, final.Owned.ToArray());
                CollectionAssert.AreEquivalent(next ? new[] { md5 } : Array.Empty<string>(), final.Pending.ToArray());
                string destination = Path.Combine(fixture.LibraryRoot, song);
                using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
                if (next)
                {
                    Assert.IsFalse(Directory.Exists(destination));
                    Assert.AreEqual(source, db.Table<LR2SongDBExtended.install>().Single().path);
                    CollectionAssert.AreEqual(patch, File.ReadAllBytes(source));
                }
                else
                {
                    foreach ((string name, byte[] bytes) in new[] { ("patch.bms", patch), ("base.bms", baseChart) })
                    {
                        string path = Path.Combine(destination, name);
                        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
                        Assert.IsNotNull(db.Find<LR2SongDB.song>(path));
                    }
                    Assert.AreEqual(0, db.Table<LR2SongDBExtended.install>().Count());
                }
            }
        }
        finally
        {
            if (patchRoot != null) { TempDirectoryPublisher.TryDeleteManagedPath(patchRoot); }
            TempDirectoryPublisher.TryDeleteManagedPath(root);
        }
    }

    /// <summary>差分の不足音源を __MACOSX だけが補う実ZIPでは、収集開始時の設定で事前照合と導入時の本体選定を行い、除外が有効なら差分だけを保留します。</summary>
    /// <remarks>事前照合の結果にかかわらず本体候補を導入受付へ渡し、再選択でも除外設定が適用されることを実配置とDBで確認します。</remarks>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task PlaylistCollection_ExcludesUnnecessaryAudioFromBodySelection(bool excludeUnnecessaryInstallFiles)
    {
        var scope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(scope, false, false);
        fixture.Options = fixture.Options with { ExcludeUnnecessaryInstallFiles = excludeUnnecessaryInstallFiles };
        await fixture.InitializeAsync();
        string root = TempDirectoryPublisher.Get("collection-body-exclusion");
        string? patchRoot = null;
        try
        {
            const string title = "Body exclusion";
            const string neededAudio = "__MACOSX/kick.wav";
            byte[] patch = Chart(title, neededAudio, "patch");
            byte[] baseChart = Chart(title, "base.wav", "base");
            byte[] audio = [7, 9];
            string patchMd5 = Hash(patch);
            string baseMd5 = Hash(baseChart);
            string patchPath = Path.Combine(root, "patch.bms");
            string archive = Path.Combine(root, "base.zip");
            File.WriteAllBytes(patchPath, patch);
            using (ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                Put(zip, "base.bms", baseChart);
                Put(zip, "base.wav", [1]);
                Put(zip, neededAudio, audio);
            }

            using IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session;
            fixture.Options = fixture.Options with { ExcludeUnnecessaryInstallFiles = !excludeUnnecessaryInstallFiles };
            PlaylistCollectionArtifact diff = await session.InspectAsync(patchPath, default);
            string source = diff.FindChart(patchMd5).path;
            patchRoot = Path.GetDirectoryName(source);
            PlaylistCollectionArtifact body = await session.InspectAsync(archive, default);
            Assert.IsTrue(body.MatchesBody(body, baseMd5));
            Assert.IsFalse(session.IsOwned(baseMd5));
            Assert.AreEqual(!excludeUnnecessaryInstallFiles, body.MatchesBody(diff, patchMd5));

            PlaylistCollectionInstallResult result = await session.ApplyAsync([new(patchMd5, diff, body)], true, default);
            Assert.IsNull(result.Failure, result.Failure?.ToString());
            Assert.AreEqual(!excludeUnnecessaryInstallFiles, session.IsOwned(baseMd5));
            string destination = Path.Combine(fixture.LibraryRoot, title);
            using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
            if (excludeUnnecessaryInstallFiles)
            {
                CollectionAssert.AreEquivalent(new[] { patchMd5 }, result.Pending.ToArray());
                Assert.IsFalse(Directory.Exists(destination));
                Assert.AreEqual(source, db.Table<LR2SongDBExtended.install>().Single().path);
            }
            else
            {
                CollectionAssert.AreEquivalent(new[] { patchMd5 }, result.Owned.ToArray());
                Assert.IsEmpty(result.Pending);
                Assert.AreEqual(baseMd5, db.Find<LR2SongDB.song>(Path.Combine(destination, "base.bms"))?.hash);
                Assert.AreEqual(patchMd5, db.Find<LR2SongDB.song>(Path.Combine(destination, "patch.bms"))?.hash);
                CollectionAssert.AreEqual(audio, File.ReadAllBytes(Path.Combine(destination, neededAudio)));
            }
        }
        finally
        {
            if (patchRoot != null) { TempDirectoryPublisher.TryDeleteManagedPath(patchRoot); }
            TempDirectoryPublisher.TryDeleteManagedPath(root);
        }
    }

    /// <summary>全使用資源を要求する収集で、同梱音源が揃い使用画像が欠けた候補を初段で見送り、推定状態を変えずに保持します。最終受付でDBへの登録と通常の推定見送りを確定します。</summary>
    [TestMethod]
    public async Task PlaylistCollection_DefersCompleteSourceAudioOnlyAfterPendingRegistration()
    {
        var scope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(scope, false, false);
        await fixture.InitializeAsync();
        fixture.Options = fixture.Options with { RequireCompleteUsedResourcesForAutoInstall = true, AutoNewInstallMinAudioHealth = 100 };
        string root = TempDirectoryPublisher.Get("collection-fixture");
        string? retained = null;
        try
        {
            string archive = Path.Combine(root, "missing-image.zip");
            byte[] chart = Chart("Missing image", "tone.wav", "new work\n#BMP01 missing.png\n#00204:01");
            string md5 = Hash(chart);
            using (ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                Put(zip, "target.bms", chart);
                Put(zip, "tone.wav", [11]);
            }
            using IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session;
            PlaylistCollectionArtifact input = await session.InspectAsync(archive, default);
            ChartPackage package = input.FindChart(md5);
            retained = package.path;
            PackageChartEntry entry = package.ChartEntries.Single();
            ResourceHealthMaintenanceSnapshot health = entry.Chart.ResourceHealthMaintenanceSnapshot;
            Assert.AreEqual(1, health.WavFilesExisting);
            Assert.AreEqual(1, health.BgaFilesDefined);
            Assert.AreEqual(0, health.BgaFilesExisting);
            ChartWarning[] warnings = entry.Chart.Warnings.ToArray();

            PlaylistCollectionInstallResult first = await session.ApplyAsync([new(md5, input)], false, default);
            Assert.IsNull(first.Failure, first.Failure?.ToString());
            Assert.IsEmpty(first.Owned);
            Assert.IsEmpty(first.Pending);
            Assert.IsEmpty(fixture.Library.ChartPackagesPending);
            Assert.AreEqual(PendingEstimateDeferredReason.None, package.DeferredEstimateReason);
            Assert.IsTrue(string.IsNullOrEmpty(entry.Chart.InstallDestination));
            Assert.IsEmpty(entry.Chart.InstallDestinationSuggestions);
            Assert.AreEqual(health, entry.Chart.ResourceHealthMaintenanceSnapshot);
            CollectionAssert.AreEqual(warnings, entry.Chart.Warnings.ToArray());

            PlaylistCollectionInstallResult final = await session.ApplyAsync([new(md5, input)], true, default, [input]);
            Assert.IsNull(final.Failure, final.Failure?.ToString());
            Assert.IsEmpty(final.Owned);
            CollectionAssert.AreEquivalent(new[] { md5 }, final.Pending.ToArray());
            ChartPackage pending = fixture.Library.ChartPackagesPending.Single();
            Assert.AreEqual(PendingEstimateDeferredReason.CompleteSourceAudio, pending.DeferredEstimateReason);
            Assert.IsTrue(string.IsNullOrEmpty(pending.ChartEntries.Single().Chart.InstallDestination));
            using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
            Assert.AreEqual(pending.path, db.Table<LR2SongDBExtended.install>().Single().path);
        }
        finally
        {
            if (retained != null) { TempDirectoryPublisher.TryDeleteManagedPath(retained); }
            TempDirectoryPublisher.TryDeleteManagedPath(root);
        }
    }

    /// <summary>途中受付で先行本体を配置した後にDB保存が失敗した場合、後続本体の固有譜面と同梱資源は未登録のまま復旧先に残ります。</summary>
    [TestMethod]
    public async Task PlaylistCollection_IntermediateBodyDatabaseFailureRetainsUnregisteredMixedPackage()
    {
        var scope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(scope, false, false);
        await fixture.InitializeAsync();
        byte[] body = Chart("Collection Body", "tone.wav", "base");
        byte[] difference = Chart("Collection Body", "tone.wav", "unique");
        byte[] sound = [3, 5, 8];
        string bodyMd5 = Hash(body);
        string differenceMd5 = Hash(difference);
        string installed = Path.Combine(fixture.LibraryRoot, "Collection Body", "base.bms");
        const string cause = "collection-intermediate-body-save-failure";
        string root = TempDirectoryPublisher.Get("collection-intermediate-db-failure");
        string? mixedSource = null;
        try
        {
            string bodyArchive = Path.Combine(root, "body.zip");
            using (ZipArchive archive = ZipFile.Open(bodyArchive, ZipArchiveMode.Create))
            {
                Put(archive, "base.bms", body);
                Put(archive, "tone.wav", [2]);
            }
            string mixedArchive = Path.Combine(root, "mixed.zip");
            using (ZipArchive archive = ZipFile.Open(mixedArchive, ZipArchiveMode.Create))
            {
                Put(archive, "base-copy.bms", body);
                Put(archive, "difference.bms", difference);
                Put(archive, "tone.wav", sound);
            }
            using (IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session)
            {
                PlaylistCollectionArtifact first = await session.InspectAsync(bodyArchive, default);
                PlaylistCollectionArtifact second = await session.InspectAsync(mixedArchive, default);
                mixedSource = second.FindChart(differenceMd5).path;
                ExecuteSongDbFixtureTransaction(scope, fixture.Database, db => db.Execute(
                    $"CREATE TRIGGER fail_intermediate_body BEFORE INSERT ON song WHEN NEW.path = '{installed.Replace("'", "''")}' "
                    + $"BEGIN SELECT RAISE(ABORT, '{cause}'); END;"));

                // 全取得物を渡す最終受付の前に、選択中の二つの一式を同じ受付で適用します。
                PlaylistCollectionInstallResult result = await session.ApplyAsync([new(bodyMd5, first), new(differenceMd5, second)], true, default);
                Assert.IsNotNull(result.Failure);
                StringAssert.Contains(result.Failure.ToString(), cause);
                Assert.IsEmpty(result.Owned);
                Assert.IsEmpty(result.NewlyOwnedPackageMd5s);
                Assert.IsEmpty(result.PendingPackageMd5s);
                CollectionAssert.AreEqual(body, File.ReadAllBytes(installed));
                CollectionAssert.AreEqual(difference, File.ReadAllBytes(Path.Combine(mixedSource, "difference.bms")));
                Assert.IsEmpty(Directory.GetFiles(fixture.LibraryRoot, "difference.bms", SearchOption.AllDirectories));
            }

            Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
            Assert.IsNotNull(fixture.Result);
            LibraryMutationSessionReceipt receipt = fixture.Result.SessionReceipt;
            Assert.IsFalse(receipt.DurableCommit);
            StringAssert.Contains(receipt.ApplyFailure.ToString(), cause);
            Assert.IsEmpty(fixture.Library.ChartPackagesPending);
            Assert.IsFalse(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(bodyMd5));
            Assert.IsFalse(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(differenceMd5));
            using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
            Assert.IsFalse(db.Table<LR2SongDB.song>().Any(row => row.hash == bodyMd5 || row.hash == differenceMd5));
            Assert.IsEmpty(db.Table<LR2SongDBExtended.install>().ToArray());

            Assert.IsTrue(Directory.Exists(mixedSource), $"収集解放後の復旧元がありません。元パス={mixedSource}、復旧候補={string.Join(", ", receipt.RecoveryCandidatePaths)}");
            CollectionAssert.Contains(receipt.RecoveryCandidatePaths.ToArray(), mixedSource);
            CollectionAssert.AreEqual(difference, File.ReadAllBytes(Path.Combine(mixedSource, "difference.bms")));
            CollectionAssert.AreEqual(sound, File.ReadAllBytes(Path.Combine(mixedSource, "tone.wav")));
        }
        finally
        {
            if (mixedSource != null) { TempDirectoryPublisher.TryDeleteManagedPath(mixedSource); }
            TempDirectoryPublisher.TryDeleteManagedPath(root);
        }
    }

    /// <summary>本体のDB保存が失敗しても最終受付の固有差分・競合コピーと、配置に失敗した別の本体の原本を保持します。取消が重なっても元の故障を保ち、受付解放後の通知で回収先を示し、ログに全件を残します。</summary>
    [TestMethod]
    [DoNotParallelize]
    [DataRow(false, false, false)]
    [DataRow(true, false, false)]
    [DataRow(true, true, false)]
    [DataRow(true, false, true)]
    public async Task PlaylistCollection_BodyDatabaseFailureRetainsFinalDifferences(
        bool duplicateCopies, bool failOtherBody, bool cancelDuringCopy)
    {
        var scope = new ApplicationDatabaseScope();
        await using var fixture = new AutomaticContinuationFixture(scope, false, false);
        await fixture.InitializeAsync();
        string previous = fixture.WriteInput("Previous", "previous.bms", "old-pending");
        Assert.IsTrue(fixture.Owner.Enqueue([previous]));
        await fixture.Owner.WaitForIdleAsync();
        ChartPackage existing = fixture.Library.ChartPackagesPending.Single();
        string root = TempDirectoryPublisher.Get("collection-fixture");
        var differences = new Dictionary<string, (byte[] Chart, byte[] Sound)>();
        byte[] brokenBody = Chart("Broken", "broken.wav", "broken");
        byte[] brokenSound = [7];
        string? failedSource = null;
        string? unusedSource = null;
        using var cancellation = new CancellationTokenSource();
        var terminals = new List<(PackageInstallCommandResult Result, Exception? Failure, bool Released, bool Reclaimed)>();
        fixture.Owner.CompletionPublished += completed => ObserveTerminal(completed.CommandResult, null);
        fixture.Owner.FailurePublished += failed => ObserveTerminal(failed.CommandResult, failed.Exception);
        void ObserveTerminal(PackageInstallCommandResult result, Exception? failure) =>
            terminals.Add((result, failure, !fixture.Library.OperationAdmission.IsActive, !Directory.Exists(unusedSource)));
        try
        {
            string bodyDestination = Path.Combine(fixture.LibraryRoot, "Body", "base.bms");
            const string cause = "collection-body-save-failure";
            const string copyCause = "collection-other-body-copy-failure";
            using (IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session)
            {
                byte[] unused = Chart("Unused", "unused.wav", "unused");
                string unusedPath = Path.Combine(root, "unused.zip");
                using (ZipArchive zip = ZipFile.Open(unusedPath, ZipArchiveMode.Create))
                {
                    Put(zip, "unused.bms", unused);
                    Put(zip, "unused.wav", [8]);
                }
                PlaylistCollectionArtifact unusedArtifact = await session.InspectAsync(unusedPath, default);
                unusedSource = unusedArtifact.FindChart(Hash(unused)).path;
                Assert.IsTrue(Directory.Exists(unusedSource));

                var acquired = new List<PlaylistCollectionArtifact>();
                for (int i = 0; i < 4; i++)
                {
                    int version = duplicateCopies && i == 1 ? 0 : i;
                    byte[] patch = Encoding.ASCII.GetBytes(CreateValidBmsText("Patch" + version).Replace("sound.wav", "missing.wav")
                        + "#WAV02 bundled.wav\n#00211:02\n");
                    byte[] sound = [(byte)(i + 1)];
                    string path = Path.Combine(root, $"diff{i}.zip");
                    using (ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create))
                    {
                        Put(zip, "patch.bms", patch);
                        Put(zip, "bundled.wav", sound);
                    }
                    PlaylistCollectionArtifact artifact = await session.InspectAsync(path, default);
                    differences.Add(artifact.FindChart(Hash(patch)).path, (patch, sound));
                    acquired.Add(artifact);
                }

                byte[] body = Chart("Body", "body.wav", "base");
                string bodyPath = Path.Combine(root, "body.zip");
                using (ZipArchive zip = ZipFile.Open(bodyPath, ZipArchiveMode.Create))
                {
                    Put(zip, "base.bms", body);
                    Put(zip, "body.wav", [9]);
                }
                PlaylistCollectionArtifact bodyArtifact = await session.InspectAsync(bodyPath, default);
                acquired.Add(bodyArtifact);
                bool failedCopy = false;
                if (failOtherBody)
                {
                    string brokenPath = Path.Combine(root, "broken.zip");
                    using (ZipArchive zip = ZipFile.Open(brokenPath, ZipArchiveMode.Create))
                    {
                        Put(zip, "broken.bms", brokenBody);
                        Put(zip, "broken.wav", brokenSound);
                    }
                    PlaylistCollectionArtifact broken = await session.InspectAsync(brokenPath, default);
                    failedSource = broken.FindChart(Hash(brokenBody)).path;
                    acquired.Add(broken);
                    fixture.Files.BeforeCopy = source =>
                    {
                        if (string.Equals(source, failedSource, StringComparison.OrdinalIgnoreCase)
                            || source.StartsWith(failedSource + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        {
                            failedCopy = true;
                            throw new IOException(copyCause);
                        }
                    };
                }
                if (cancelDuringCopy) { fixture.Files.BeforeCopy = _ => cancellation.Cancel(); }
                ExecuteSongDbFixtureTransaction(scope, fixture.Database, db => db.Execute(
                    $"CREATE TRIGGER fail_body BEFORE INSERT ON song WHEN NEW.path = '{bodyDestination.Replace("'", "''")}' "
                    + $"BEGIN SELECT RAISE(ABORT, '{cause}'); END;"));
                PlaylistCollectionInstallResult result = await session.ApplyAsync([new(Hash(body), bodyArtifact)], true, cancellation.Token, acquired);
                Assert.IsNotNull(result.Failure);
                StringAssert.Contains(result.Failure.ToString(), failOtherBody ? copyCause : cause);
                Assert.AreEqual(cancelDuringCopy, cancellation.IsCancellationRequested);
                Assert.IsTrue(fixture.Library.OperationAdmission.IsActive);
                Assert.IsEmpty(terminals);
                Assert.IsTrue(Directory.Exists(unusedSource));
                Assert.AreEqual(failOtherBody, failedCopy);
                Assert.AreEqual(0, result.NewlyOwnedPackageMd5s.Count);
                Assert.AreEqual(0, result.PendingPackageMd5s.Count);
                CollectionAssert.AreEqual(body, File.ReadAllBytes(bodyDestination));
            }

            Assert.HasCount(1, terminals);
            (PackageInstallCommandResult command, Exception? failure, bool released, bool reclaimed) = terminals.Single();
            Assert.IsTrue(released);
            Assert.IsTrue(reclaimed);
            Assert.IsNotNull(command);
            Assert.AreSame(fixture.Result, command);
            Assert.AreSame(fixture.Failure?.Exception, failure);
            StringAssert.Contains(command.SessionReceipt.ApplyFailure.ToString(), cause);
            Assert.IsNull(command.CollectionPendingReceipt);
            using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
            Assert.IsNull(db.Find<LR2SongDB.song>(bodyDestination));
            Assert.AreEqual(existing.path, db.Table<LR2SongDBExtended.install>().Single().path);
            CollectionAssert.AreEqual(new[] { existing }, fixture.Library.ChartPackagesPending.ToArray());
            foreach ((string path, (byte[] patch, byte[] sound)) in differences)
            {
                CollectionAssert.Contains(command.SessionReceipt.RecoveryCandidatePaths.ToArray(), path);
                CollectionAssert.AreEqual(patch, File.ReadAllBytes(Path.Combine(path, "patch.bms")));
                CollectionAssert.AreEqual(sound, File.ReadAllBytes(Path.Combine(path, "bundled.wav")));
            }
            if (failOtherBody)
            {
                Assert.IsNotNull(failedSource);
                CollectionAssert.Contains(command.SessionReceipt.RecoveryCandidatePaths.ToArray(), failedSource);
                CollectionAssert.AreEqual(brokenBody, File.ReadAllBytes(Path.Combine(failedSource, "broken.bms")));
                CollectionAssert.AreEqual(brokenSound, File.ReadAllBytes(Path.Combine(failedSource, "broken.wav")));
            }
            await ApplicationLoggingTestScope.RunAsync(async logging =>
            {
                string logPath = logging.ConfigureFileLog();
                var dialogs = new FileDbReportRecordingDialogs();
                await FileDbMutationReport.ShowPackageInstallAsync(dialogs, "collection", command, failure);
                string message = dialogs.Messages.Single().MessageBoxText;
                StringAssert.Contains(message, cause);
                if (failOtherBody) { StringAssert.Contains(message, copyCause); }
                string[] lines = message.Split(Environment.NewLine);
                int heading = Array.IndexOf(lines, BeMusicSeeker.Properties.Resources.FileDbMutationReport_CandidatePaths);
                Assert.IsTrue(heading >= 0);
                string[] shown = [.. lines.Skip(heading + 1).TakeWhile(Path.IsPathFullyQualified)];
                Assert.HasCount(3, shown.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
                Assert.HasCount(3, shown);
                CollectionAssert.IsSubsetOf(shown, command.SessionReceipt.CandidatePaths.ToArray());
                if (failOtherBody) { Assert.IsTrue(shown.Any(differences.ContainsKey)); }
                else { CollectionAssert.IsSubsetOf(shown, differences.Keys.ToArray()); }
                StringAssert.Contains(message, BeMusicSeeker.Properties.Resources.FileDbMutationReport_Guidance);
                string log = ApplicationLoggingTestScope.ReadFileLog(logPath);
                StringAssert.Contains(log, cause);
                if (failOtherBody) { StringAssert.Contains(log, copyCause); }
                foreach (string path in command.SessionReceipt.CandidatePaths) { StringAssert.Contains(log, path); }
            });
        }
        finally
        {
            foreach (string path in differences.Keys) { TempDirectoryPublisher.TryDeleteManagedPath(path); }
            if (failedSource != null) { TempDirectoryPublisher.TryDeleteManagedPath(failedSource); }
            TempDirectoryPublisher.TryDeleteManagedPath(root);
        }
    }

    /// <summary>
    /// 最終受付で同一MD5の二実体を比較・登録できなかった場合は、先行確定を保ち、未登録の両実体を解放後も回収できます。
    /// 保存故障、比較故障、段間取消を区別し、取消だけなら故障とせず、終了で配送を抑止しても復旧先を記録します。
    /// 二段目が確定した場合は、採用した一作品だけを保留し、重複を回収します。
    /// </summary>
    [TestMethod]
    [DoNotParallelize]
    [DataRow("save")]
    [DataRow("compare")]
    [DataRow("cancel")]
    [DataRow("shutdown")]
    [DataRow("success")]
    public Task PlaylistCollection_ResolvesOrRetainsDeferredPendingCopies(string scenario)
        => ApplicationLoggingTestScope.RunAsync(async logging =>
        {
            string logPath = logging.ConfigureFileLog();
            var scope = new ApplicationDatabaseScope();
            await using var fixture = new AutomaticContinuationFixture(scope, false, false);
            await fixture.InitializeAsync();
            Assert.IsTrue(fixture.Owner.Enqueue([fixture.WriteInput("Previous", "previous.bms", "old-pending")]));
            await fixture.Owner.WaitForIdleAsync();
            ChartPackage existing = fixture.Library.ChartPackagesPending.Single();
            string root = TempDirectoryPublisher.Get("collection-fixture");
            var copies = new Dictionary<string, byte[]>();
            using var cancellation = new CancellationTokenSource();
            const string saveCause = "collection-pending-save-failure";
            var compareFailure = new IOException("collection-pending-comparison-failure");
            byte[] patch = Encoding.ASCII.GetBytes(CreateValidBmsText("Patch").Replace("sound.wav", "missing.wav")
                + "#WAV02 assets/bundled.wav\n#00211:02\n");
            byte[] body = Chart("Body", "body.wav", "independent");
            byte[] bodySound = [9, 8];
            string patchMd5 = Hash(patch), bodyMd5 = Hash(body);
            string installedBody = Path.Combine(fixture.LibraryRoot, "Body", "base.bms");
            bool shutdown = scenario == "shutdown";
            bool successful = scenario == "success";
            bool bodyPublished = false;
            if (scenario is "cancel" or "shutdown")
            {
                fixture.Library.PropertyChanged += (_, change) =>
                {
                    if (change.PropertyName != nameof(BMSLibrary.CatalogRevision) || bodyPublished) { return; }
                    bodyPublished = true;
                    cancellation.Cancel();
                    if (shutdown) { fixture.Owner.RequestShutdown(); }
                };
            }
            string? unusedSource = null;
            var dialogs = new FileDbReportRecordingDialogs();
            var terminals = new List<(PackageInstallCommandResult Command, Exception? Failure, bool Released, bool Reclaimed, Task Notification)>();
            fixture.Owner.CompletionPublished += completed => ObserveTerminal(completed.CommandResult, null);
            fixture.Owner.FailurePublished += failed => ObserveTerminal(failed.CommandResult, failed.Exception);
            void ObserveTerminal(PackageInstallCommandResult command, Exception? failure) =>
                terminals.Add((command, failure, !fixture.Library.OperationAdmission.IsActive, !Directory.Exists(unusedSource),
                    FileDbMutationReport.ShowPackageInstallAsync(dialogs, "collection", command, failure)));

            try
            {
                PlaylistCollectionInstallResult result;
                using (IPlaylistCollectionInstallSession session = fixture.Owner.AdmitPlaylistCollection(fixture.Library).Session)
                {
                    var acquired = new List<PlaylistCollectionArtifact>();
                    for (int i = 0; i < 2; i++)
                    {
                        byte[] sound = [(byte)(i + 11), 0];
                        PlaylistCollectionArtifact copy = await Inspect(session, $"copy-{i}", "patch.bms", patch, "assets/bundled.wav", sound);
                        copies.Add(copy.FindChart(patchMd5).path, sound);
                        acquired.Add(copy);
                    }
                    PlaylistCollectionArtifact bodyArtifact = await Inspect(session, "body", "base.bms", body, "body.wav", bodySound);
                    acquired.Add(bodyArtifact);
                    PlaylistCollectionArtifact unused = await Inspect(session, "unused", "unused.bms", body, "body.wav", bodySound);
                    unusedSource = unused.FindChart(bodyMd5).path;
                    Assert.IsTrue(Directory.Exists(unusedSource));

                    if (scenario == "save")
                    {
                        string targets = string.Join(", ", copies.Keys.Select(path => "'" + path.Replace("'", "''") + "'"));
                        ExecuteSongDbFixtureTransaction(scope, fixture.Database, db => db.Execute(
                            $"CREATE TRIGGER fail_pending BEFORE INSERT ON install WHEN NEW.path IN ({targets}) "
                            + $"BEGIN SELECT RAISE(ABORT, '{saveCause}'); END;"));
                    }
                    if (scenario == "compare")
                    {
                        fixture.Observer.Preparing = path =>
                        {
                            if (copies.ContainsKey(path)) { throw compareFailure; }
                        };
                    }
                    result = await session.ApplyAsync([new(patchMd5, acquired[0]), new(bodyMd5, bodyArtifact)],
                        true, cancellation.Token, acquired);
                    Assert.IsTrue(fixture.Library.OperationAdmission.IsActive);
                    Assert.IsTrue(Directory.Exists(unusedSource));
                    Assert.IsEmpty(terminals);
                }

                Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
                Assert.IsFalse(Directory.Exists(unusedSource));
                Assert.AreEqual(scenario is "cancel" or "shutdown", bodyPublished);
                CollectionAssert.AreEqual(new[] { bodyMd5 }, result.Owned.ToArray());
                CollectionAssert.AreEqual(new[] { bodyMd5 }, result.NewlyOwnedPackageMd5s.ToArray());
                CollectionAssert.AreEqual(successful ? new[] { patchMd5 } : Array.Empty<string>(), result.PendingPackageMd5s.ToArray());
                Assert.IsFalse(fixture.Library.GetOwnedChartHashIndexSnapshot().ContainsMd5(patchMd5));
                using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), fixture.Database).OpenSongDbReadOnly();
                Assert.AreEqual(bodyMd5, db.Find<LR2SongDB.song>(installedBody)?.hash);
                CollectionAssert.AreEqual(body, File.ReadAllBytes(installedBody));
                CollectionAssert.AreEqual(bodySound, File.ReadAllBytes(Path.Combine(fixture.LibraryRoot, "Body", "body.wav")));
                ChartPackage[] pending = fixture.Library.ChartPackagesPending.ToArray();
                CollectionAssert.AreEquivalent(pending.Select(package => package.path).ToArray(), db.Table<LR2SongDBExtended.install>().Select(row => row.path).ToArray());
                CollectionAssert.Contains(pending, existing);
                Assert.HasCount(successful ? 2 : 1, pending);
                string? registeredCopy = pending.SingleOrDefault(package => package != existing)?.path;
                foreach ((string path, byte[] sound) in copies)
                {
                    if (successful && path != registeredCopy)
                    {
                        Assert.IsFalse(Directory.Exists(path));
                        continue;
                    }
                    CollectionAssert.AreEqual(patch, File.ReadAllBytes(Path.Combine(path, "patch.bms")));
                    CollectionAssert.AreEqual(sound, File.ReadAllBytes(Path.Combine(path, "assets", "bundled.wav")));
                }

                if (scenario == "save")
                {
                    Assert.IsNotNull(result.Failure);
                    StringAssert.Contains(result.Failure.ToString(), saveCause);
                }
                else if (scenario == "compare") { Assert.AreSame(compareFailure, result.Failure); }
                else { Assert.IsNull(result.Failure, result.Failure?.ToString()); }

                // 配送先が動く前の終端ログだけで各復旧先を見つけられます。
                string log = ApplicationLoggingTestScope.ReadFileLog(logPath);
                foreach (string path in copies.Keys)
                {
                    Assert.AreEqual(!successful, log.Contains("playlist_collection_recovery_candidate path=" + path, StringComparison.Ordinal));
                }
                if (shutdown)
                {
                    Assert.IsEmpty(terminals);
                    Assert.IsEmpty(dialogs.Messages);
                    return;
                }

                (PackageInstallCommandResult command, Exception? failure, bool released, bool reclaimed, Task notification) = terminals.Single();
                await notification;
                Assert.IsTrue(released);
                Assert.IsTrue(reclaimed);
                Assert.IsTrue(command.SessionReceipt.DurableCommit);
                Assert.AreEqual(scenario is "save" or "compare", command.HasRequiredFailure);
                if (successful)
                {
                    Assert.IsTrue(command.CollectionPendingReceipt?.DurableCommit);
                    Assert.IsEmpty(command.CollectionPendingRecoveryPaths);
                    Assert.IsEmpty(dialogs.Messages);
                    return;
                }

                CollectionAssert.AreEquivalent(copies.Keys.ToArray(), command.CollectionPendingRecoveryPaths.ToArray());
                CollectionAssert.IsSubsetOf(copies.Keys.ToArray(), command.RecoveryPaths.ToArray());
                if (scenario == "save")
                {
                    Assert.IsNotNull(command.CollectionPendingReceipt);
                    Assert.IsFalse(command.CollectionPendingReceipt.DurableCommit);
                    Assert.AreSame(result.Failure, command.CollectionPendingReceipt.ApplyFailure);
                }
                else
                {
                    Assert.IsNull(command.CollectionPendingReceipt);
                    Assert.AreSame(result.Failure, failure);
                }
                UiMessageRequest message = dialogs.Messages.Single();
                foreach (string path in copies.Keys) { StringAssert.Contains(message.MessageBoxText, path); }
                if (result.Failure != null) { StringAssert.Contains(message.MessageBoxText, result.Failure.Message); }
                if (scenario == "cancel") { Assert.AreEqual(System.Windows.MessageBoxImage.Warning, message.Icon); }

                async Task<PlaylistCollectionArtifact> Inspect(IPlaylistCollectionInstallSession session, string name, string chartName, byte[] chart, string soundName, byte[] sound)
                {
                    string archive = Path.Combine(root, name + ".zip");
                    using (ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Create))
                    {
                        Put(zip, chartName, chart);
                        Put(zip, soundName, sound);
                    }
                    return await session.InspectAsync(archive, default);
                }
            }
            finally
            {
                foreach (string path in copies.Keys) { TempDirectoryPublisher.TryDeleteManagedPath(path); }
                TempDirectoryPublisher.TryDeleteManagedPath(root);
            }
        });

    private static byte[] ChartWithTenSounds(string title, string[] sounds, string extra)
    {
        var text = new StringBuilder(CreateValidBmsText(title).Replace("sound.wav", sounds[0]));
        for (int i = 1; i < sounds.Length; i++) { text.AppendLine($"#WAV{i + 1:D2} {sounds[i]}"); }
        return Encoding.ASCII.GetBytes(text.Append("#00211:020304050607080910\n").Append(extra).ToString());
    }

    private static byte[] Chart(string title, string sound, string identity) =>
        Encoding.ASCII.GetBytes(CreateValidBmsText(title).Replace("sound.wav", sound) + "#GENRE " + identity + "\n");
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(MD5.HashData(bytes));
    private static void Put(ZipArchive archive, string path, byte[] bytes)
    {
        using Stream output = archive.CreateEntry(path).Open();
        output.Write(bytes);
    }
}
