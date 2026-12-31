using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.TestSupport.Components;
using static BeMusicSeeker.TestSupport.Components.InstallServiceComponentTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class BmsLibraryPackageInstallServiceTests
{
    /// <summary>除外を無効にして実保留を登録し、設定変更後の新規・差分導入で同じ保留を使います。両方の配置と元入力の扱いを実ファイルで確認します。</summary>
    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(false, true, false)]
    [DataRow(false, true, true)]
    [DataRow(true, true, false)]
    [DataRow(true, true, true)]
    public async Task PendingInstall_ControlsUnnecessaryPlacementAndSourceCleanup(bool estimated, bool exclude, bool deleteSource)
    {
        var databaseScope = new ApplicationDatabaseScope();
        await WithTemporarySongDbAsync(async (songDbPath, root) =>
        {
            string libraryRoot = Path.Combine(root, "Library");
            string estimatedDestination = Path.Combine(libraryRoot, "Existing");
            Directory.CreateDirectory(estimatedDestination);
            string source = Path.Combine(root, "PendingWork");
            string chart = CreateBmsFile(source, "chart.bms", "#PLAYER 1\n#TITLE Exclusion\n#WAV01 audio.wav\n#00111:01\n");
            File.WriteAllText(Path.Combine(source, "audio.wav"), "normal audio");
            string[] excludedRelative = [".DS_Store", "._audio.wav", Path.Combine("Artwork", "__MaCoSx", "copy.wav")];
            byte[][] contents = new byte[][] { [21], [0, 5, 22, 7, 85], [52] };
            for (int index = 0; index < excludedRelative.Length; index++)
            {
                string path = Path.Combine(source, excludedRelative[index]);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, contents[index]);
            }
            string normalDotUnderscore = Path.Combine("Artwork", "._normal.png");
            byte[] normalBytes = [17, 26, 99, 2];
            File.WriteAllBytes(Path.Combine(source, normalDotUnderscore), normalBytes);
            byte[] chartBytes = File.ReadAllBytes(chart);

            var options = new BmsLibraryOptionsSnapshot
            {
                OperationModeLR2DB = false,
                BMSInstallDir = libraryRoot,
                FolderNameFormat = "%TITLE%",
                KeepInstallablePackagesPending = true,
                ExcludeUnnecessaryInstallFiles = false,
                DeletePendingPackageSourceAfterInstall = deleteSource
            };
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, new RealFileMutationService(),
                new RecordingDialogService(), new TestUiScheduler(() => null), () => options,
                settings: TestBmsFactory.CreateRootSettings([libraryRoot]))
            {
                BmsCharts = [],
                BmsonCharts = [],
                ChartPackagesPending = CreatePackageCollection([]),
                ChartPackagesInstalled = CreatePackageCollection([])
            };
            try
            {
                PackageInstallCommandResult imported = await library.InstallChartPackagesAutoWithProgressAsync(
                    [source], CancellationToken.None, new RecordingPackageInstallProgressWriter(), new LibraryOperationNotices());
                Assert.IsFalse(imported.HasRequiredFailure);
                ChartPackage pending = library.ChartPackagesPending.Single();
                Assert.AreEqual(source, pending.path);
                Assert.AreEqual(chart, pending.ChartEntries.Single().Chart.Path);
                Assert.IsTrue(excludedRelative.All(relative => File.Exists(Path.Combine(source, relative))));

                options = options with { ExcludeUnnecessaryInstallFiles = exclude };
                Assert.AreSame(pending, library.ChartPackagesPending.Single());
                string destination;
                if (estimated)
                {
                    pending.ChartEntries.Single().SetInstallDestinationPathOnly(estimatedDestination);
                    PendingInstallBatchResult result = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt([pending], new LibraryOperationNotices());
                    Assert.IsTrue(result.HasDurableCommit);
                    Assert.AreEqual(0, result.FailedPackages.Count);
                    destination = estimatedDestination;
                }
                else
                {
                    LibraryMutationSessionReceipt receipt = library.ForceInstallPendingPackagesWithReceipt([pending], true, null, new LibraryOperationNotices());
                    Assert.IsTrue(receipt.DurableCommit);
                    Assert.IsFalse(receipt.HasRequiredFailure);
                    destination = Path.Combine(libraryRoot, "Exclusion");
                }

                Assert.AreEqual(0, library.ChartPackagesPending.Count);
                CollectionAssert.AreEqual(chartBytes, File.ReadAllBytes(Path.Combine(destination, "chart.bms")));
                CollectionAssert.AreEqual(normalBytes, File.ReadAllBytes(Path.Combine(destination, normalDotUnderscore)));
                for (int index = 0; index < excludedRelative.Length; index++)
                {
                    string relative = excludedRelative[index];
                    string expectedFile = Path.Combine(exclude ? source : destination, relative);
                    if (exclude && deleteSource) { Assert.IsFalse(File.Exists(expectedFile), relative); }
                    else { CollectionAssert.AreEqual(contents[index], File.ReadAllBytes(expectedFile), relative); }
                    Assert.IsFalse(File.Exists(Path.Combine(exclude ? destination : source, relative)), relative);
                }
                Assert.AreEqual(exclude && !deleteSource, Directory.Exists(source));
            }
            finally
            {
                library.RequestShutdown("install-file-exclusion-test");
            }
        });
    }

    /// <summary>残存内容が未分類か別保留の範囲なら、設定がオンでも元の除外ファイルとディレクトリを残します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MovePackageFiles_ProtectedResidualRetainsUnnecessaryFiles(bool otherPending)
    {
        WithTemporarySongDb((_, root) =>
        {
            string source = Path.Combine(root, "Source");
            string destination = Path.Combine(root, "Destination");
            Directory.CreateDirectory(destination);
            string chart = CreateBmsFile(source, "new.bms", "#TITLE New\n");
            ChartFile parsed = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(chart));
            ChartPackage package = ChartPackageTestExtensions.CreatePackage([parsed]);
            package.path = source;
            package.delete_parent = false;
            string excluded = Path.Combine(source, ".DS_Store");
            File.WriteAllText(excluded, "metadata");
            string excludedDirectory = Path.Combine(source, "__MACOSX");
            string otherPath = Path.Combine(excludedDirectory, "Other");
            Directory.CreateDirectory(otherPath);
            string residual = Path.Combine(source, "unclassified.txt");
            if (!otherPending) { File.WriteAllText(residual, "unclassified"); }
            PendingInstallInputProtection? protection = otherPending
                ? new PendingInstallInputProtection(package, [new PendingInstallInputReference(new ChartPackage(), otherPath, true)])
                : null;

            FileDbMutationReceipt receipt = new BmsLibraryPackageInstallService().MovePackageFilesWithReceipt(
                package, destination, new BmsLibraryOptionsSnapshot { ExcludeUnnecessaryInstallFiles = true },
                (_, _) => throw new AssertFailedException("明示宛先では命名しません。"), failure => failure.Message,
                new RealFileMutationService(), new LibraryOperationNotices(),
                new FileMutationOptions(ReadOnlyNormalizationScope.TargetOnly), new FileMutationOptions(ReadOnlyNormalizationScope.RecursiveDirectoryTree),
                _ => { }, _ => FileDbMutationCommitResult.Durable(), PackageSourceCleanupPolicy.DeleteVerifiedResidualContents,
                excludedComponentPaths: otherPending ? null : new HashSet<string>([residual]), pendingInputProtection: protection);

            Assert.IsTrue(receipt.DurableCommit);
            Assert.IsTrue(File.Exists(Path.Combine(destination, "new.bms")));
            Assert.IsFalse(File.Exists(Path.Combine(destination, ".DS_Store")));
            Assert.IsFalse(Directory.Exists(Path.Combine(destination, "__MACOSX")));
            Assert.AreEqual("metadata", File.ReadAllText(excluded));
            Assert.IsTrue(Directory.Exists(otherPath));
            if (!otherPending) { Assert.AreEqual("unclassified", File.ReadAllText(residual)); }
        });
    }
}
