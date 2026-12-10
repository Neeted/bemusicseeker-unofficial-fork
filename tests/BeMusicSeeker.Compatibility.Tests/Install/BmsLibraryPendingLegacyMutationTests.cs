using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.TestSupport.Components;
using static BeMusicSeeker.TestSupport.Components.BmsLibraryPendingLegacyMutationTestSupport;

namespace BeMusicSeeker.Tests;

[TestClass]
[TestCategory("Suite.DirectorySymbolicLink")]
public sealed class BmsLibraryPendingLegacyMutationTests
{
    /// <summary>子譜面の移動先に元譜面自身を指すファイルリンクがある場合はI/O失敗を1件報告し、元譜面を重複として削除せず、リンクと所属を元のまま保ちます。</summary>
    [TestMethod]
    [TestCategory("EnvironmentIntegration")]
    public void NestedChartAdjustment_ReportsDestinationLinkToSourceAndPreservesBoth()
    {
        WithTemporaryDirectory(root =>
        {
            string child = InstallServiceComponentTestSupport.CreateBmsFile(Path.Combine(root, "sub"), "child.bms",
                "#TITLE Child\n#BPM 120\n#WAV01 kick.wav\n#00111:01");
            string audio = Path.Combine(root, "kick.wav");
            File.WriteAllBytes(audio, [1]);
            byte[] original = File.ReadAllBytes(child);
            var package = new ChartPackage { path = root };
            List<NestedChartAdjustment> adjustments = BmsLibraryPackageInstallService.PlanNestedChartAdjustments(
                package, disableZeroNotes: false, moveToRoot: true, CancellationToken.None);
            string link = Path.Combine(root, "child.bms");
            Assert.AreEqual(link, adjustments.Single().DestinationPath);
            File.CreateSymbolicLink(link, child);
            try
            {
                var failures = new List<Exception>();
                BmsLibraryPackageInstallService.ApplyNestedChartAdjustments(package, adjustments, new BmsLibraryLibraryFileOperationsService(),
                    new InstallServiceComponentTestSupport.RealFileMutationService(), new FileMutationOptions(ReadOnlyNormalizationScope.TargetOnly),
                    CancellationToken.None, failures.Add);

                Assert.HasCount(1, failures);
                Assert.IsInstanceOfType<IOException>(failures.Single());
                Assert.AreEqual(child, package.ChartEntries.Single().Chart.Path);
                CollectionAssert.AreEquivalent(new[] { audio, link, child }, Directory.GetFiles(root, "*", SearchOption.AllDirectories));
                Assert.AreEqual(child, File.ResolveLinkTarget(link, returnFinalTarget: true)?.FullName);
                CollectionAssert.AreEqual(original, File.ReadAllBytes(child));
                CollectionAssert.AreEqual(original, File.ReadAllBytes(link));
            }
            finally { File.Delete(link); }
        });
    }

    /// <summary>実symlinkの選択譜面を拒否し、外部のリンク先を残してファイルや親ディレクトリの削除へ進まない。</summary>
    /// <remarks>実ファイルで物理変更と残存を観測する。ライブラリ経由のケースでは実SQLite保存行も確認し、ごみ箱そのものは局所portで代替する。</remarks>
    [TestMethod]
    [TestCategory("EnvironmentIntegration")]
    public void DeletePendingCharts_ReparseSourceIsFailureWithoutMutation()
    {
        WithTemporaryDirectory(tempDirectoryPath =>
        {
            string packageDirectoryPath = Path.Combine(tempDirectoryPath, "target");
            Directory.CreateDirectory(packageDirectoryPath);
            string targetPath = Path.Combine(tempDirectoryPath, "external.bms");
            File.WriteAllText(targetPath, "#PLAYER 1\r\n");
            string linkPath = Path.Combine(packageDirectoryPath, "linked.bms");
            try
            {
                File.CreateSymbolicLink(linkPath, targetPath);
            }
            catch (Exception exception) when (exception is IOException
                || exception is UnauthorizedAccessException
                || exception is PlatformNotSupportedException)
            {
                Assert.Fail("実ファイルsymlinkを作成できない環境のため、専用環境の準備が不足しています: " + exception.Message);
                return;
            }
            ChartFile chartFile = ChartTestValues.Empty() with
            {
                Path = linkPath
            };
            chartFile = chartFile with { Md5 = new string('a', 32) };
            ChartPackage package = ChartPackageTestExtensions.CreatePackage([chartFile]);
            package.path = chartFile.Path;
            var fileMutationService = new RecordingDeleteFileMutationService();
            var service = new BmsLibraryPackageInstallService();

            PendingFileDeletionResult result = service.DeletePendingCharts(
                [(chartFile)],
                [package],
                sendToRecycleBin: false,
                deleteContainingPackageFoldersWhenNoBms: true,
                fileMutationService,
                null,
                null);

            Assert.AreEqual(1, result.Requested);
            Assert.AreEqual(1, result.Processed);
            Assert.AreEqual(0, result.Removed);
            Assert.AreEqual(1, result.Failed);
            Assert.IsInstanceOfType(result.Failures[0].Exception, typeof(IOException));
            Assert.AreEqual(0, fileMutationService.DeleteFileShellPaths.Count);
            Assert.AreEqual(0, fileMutationService.DeleteDirectoryDirectPaths.Count);
            Assert.IsTrue(File.Exists(targetPath));
        });
    }

    /// <summary>拡張子変更で実symlinkを拒否し、移動・重複削除を行わず外部のリンク先を保持する。</summary>
    /// <remarks>実ファイルで物理変更と残存を観測する。ライブラリ経由のケースでは実SQLite保存行も確認し、ごみ箱そのものは局所portで代替する。</remarks>
    [TestMethod]
    [TestCategory("EnvironmentIntegration")]
    public void InvalidExtensionPlan_ReparseSourceIsFailureWithoutMutation()
    {
        WithTemporaryDirectory(tempDirectoryPath =>
        {
            string targetPath = Path.Combine(tempDirectoryPath, "external.bms");
            File.WriteAllText(targetPath, "#PLAYER 1\r\n");
            string sourcePath = Path.Combine(tempDirectoryPath, "linked.bms");
            try
            {
                File.CreateSymbolicLink(sourcePath, targetPath);
            }
            catch (Exception exception) when (exception is IOException
                || exception is UnauthorizedAccessException
                || exception is PlatformNotSupportedException)
            {
                Assert.Fail("実ファイルsymlinkを作成できない環境のため、専用環境の準備が不足しています: " + exception.Message);
                return;
            }
            ChartFile sourceFile = ChartTestValues.Empty() with
            {
                Path = sourcePath
            };
            sourceFile = sourceFile with { Md5 = new string('a', 32) };
            var service = new BmsLibraryLibraryFileOperationsService();
            var snapshot = LibraryFileOperationTargetSnapshot.FromChart(
                (sourceFile),
                captureSourceFileExistence: true);
            LegacyInvalidExtensionRenamePlan plan = service.BuildInvalidExtensionRenamePlan(
                [snapshot],
                ".bmx",
                rejectUnsafeSource: true);
            var fileMutationService = new RecordingDeleteFileMutationService();

            LegacyInvalidExtensionRenameExecutionResult result = service.ExecuteInvalidExtensionRenamePlan(
                plan,
                fileMutationService,
                null);

            Assert.AreEqual(1, result.SkippedCount);
            Assert.AreEqual(1, result.FailedCount);
            Assert.AreEqual(0, result.RenamedCount);
            Assert.AreEqual(0, result.DuplicateDeletedCount);
            Assert.AreEqual(0, fileMutationService.DeleteFileDirectPaths.Count);
            Assert.AreEqual(0, fileMutationService.MoveFilePaths.Count);
            Assert.IsInstanceOfType(result.Items[0].Outcome.FailureException, typeof(IOException));
            Assert.IsTrue(File.Exists(targetPath));
        });
    }

}
