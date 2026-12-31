using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.TestSupport.Files;
using static BeMusicSeeker.TestSupport.Components.InstallServiceComponentTestSupport;

namespace BeMusicSeeker.Tests;

[TestClass]
[TestCategory("Suite.install-acl")]
public sealed class NestedChartAudioLookupAclTests
{
    /// <summary>現位置を確認できない0ノート譜面は無効化せず、基点の一部だけが改善する譜面は移動しません。同じ要求の別拡張子が実在すれば基点で充足し、元のMD5を保って移動します。</summary>
    /// <remarks>発見後の音源照合に実ACLを適用します。通常の健康度は確認不能な要求を未充足に数えます。ファイルの属性読取りを拒否しても親を列挙でき実在が判明する場合は、健康度と整理の両方が充足として扱います。</remarks>
    [TestMethod]
    [TestCategory("EnvironmentIntegration")]
    [DataRow(true, true, false, 0, false)]
    [DataRow(false, true, false, 1, false)]
    [DataRow(false, true, true, 2, true)]
    [DataRow(false, false, false, 2, true)]
    public void NestedChartAdjustment_SkipsUnknownAudioUnlessAnAliasIsPresent(bool denyAtCurrent, bool denyParentListing, bool hasAlternative,
        int ordinaryExisting, bool moves)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = workspace.GetPath("work");
        string sub = Path.Combine(root, "sub");
        const string audioDefinitions = "#BPM 120\n#WAV01 known.wav\n#WAV02 samples/kick.wav\n";
        string parent = CreateBmsFile(root, "parent.bms", "#TITLE Parent\n" + audioDefinitions + "#00111:0102");
        string child = CreateBmsFile(sub, "child.bms", "#TITLE Child\n" + audioDefinitions + (denyAtCurrent ? "#00101:0102" : "#00111:0102"));
        File.WriteAllBytes(Path.Combine(root, "known.wav"), [1]);
        DirectoryInfo samples = Directory.CreateDirectory(Path.Combine(denyAtCurrent ? sub : root, "samples"));
        var denied = new FileInfo(Path.Combine(samples.FullName, "kick.wav"));
        File.WriteAllBytes(denied.FullName, [2]);
        if (hasAlternative) { File.WriteAllBytes(Path.Combine(samples.FullName, "kick.ogg"), [3]); }
        var package = new ChartPackage { path = root };
        Assert.HasCount(2, package.ChartEntries);
        byte[] original = File.ReadAllBytes(child);
        string originalMd5 = Convert.ToHexStringLower(MD5.HashData(original));
        using var identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier user = identity.User ?? throw new AssertFailedException("実行ユーザーのSIDを取得できません。");

        if (denyParentListing)
        {
            WithDeniedAccess(() => samples.GetAccessControl(AccessControlSections.Access), samples.SetAccessControl,
                FileSystemRights.ListDirectory, EvaluateWithDeniedFileAttributes);
        }
        else { EvaluateWithDeniedFileAttributes(); }
        CollectionAssert.Contains(Directory.GetFiles(samples.FullName), denied.FullName);
        CollectionAssert.AreEqual(new byte[] { 2 }, File.ReadAllBytes(denied.FullName));

        void EvaluateWithDeniedFileAttributes() =>
            WithDeniedAccess(() => denied.GetAccessControl(AccessControlSections.Access), denied.SetAccessControl, FileSystemRights.ReadAttributes, () =>
            {
                if (denyParentListing) { Assert.ThrowsExactly<UnauthorizedAccessException>(() => File.GetAttributes(denied.FullName)); }
                else
                {
                    CollectionAssert.Contains(Directory.GetFiles(samples.FullName), denied.FullName);
                    Assert.IsTrue(File.Exists(denied.FullName));
                    Assert.IsFalse(File.GetAttributes(denied.FullName).HasFlag(FileAttributes.Directory));
                }
                var health = PackageChartEntry.FromPath(denyAtCurrent ? child : parent);
                BmsLibraryPackageInstallService.ApplyPendingResourceHealthProjection(health);
                Assert.AreEqual(2, health.Chart.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
                Assert.AreEqual(ordinaryExisting, health.Chart.ResourceHealthMaintenanceSnapshot.WavFilesExisting);
                // 一覧を共有する評価も同じ件数です。列挙を拒否されたフォルダは、名前を指定した確認へ戻ります。
                Assert.AreEqual(ordinaryExisting, BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(health.Chart,
                    placement: new ChartResourcePlacement(ChartResourcePlacementBasis.Current, Path.GetDirectoryName(health.Chart.Path)),
                    listings: new ChartResourceFolderListings())?.WavFilesExisting);

                List<NestedChartAdjustment> adjustments = BmsLibraryPackageInstallService.PlanNestedChartAdjustments(
                    package, disableZeroNotes: true, moveToRoot: true, CancellationToken.None);
                BmsLibraryPackageInstallService.ApplyNestedChartAdjustments(package, adjustments, new BmsLibraryLibraryFileOperationsService(),
                    new RealFileMutationService(), new FileMutationOptions(ReadOnlyNormalizationScope.TargetOnly), CancellationToken.None,
                    failure => Assert.Fail(failure.ToString()));

                string destination = Path.Combine(root, "child.bms");
                string expected = moves ? destination : child;
                Assert.IsFalse(File.Exists(Path.ChangeExtension(child, ".bmx")));
                Assert.IsFalse(File.Exists(moves ? child : destination));
                CollectionAssert.AreEqual(original, File.ReadAllBytes(expected));
                Assert.AreEqual(originalMd5, package.ChartEntries.Single(entry => entry.Chart.Path == expected).Chart.Md5);
            });

        void WithDeniedAccess<TSecurity>(Func<TSecurity> read, Action<TSecurity> write, FileSystemRights right, Action evaluate)
            where TSecurity : FileSystemSecurity, new()
        {
            // Windowsが初回保存で確定する継承フラグを含むDACLを基準にします。復元でも変更済みのAccessを明示して保存します。
            var stable = new TSecurity();
            stable.SetSecurityDescriptorBinaryForm(read().GetSecurityDescriptorBinaryForm(), AccessControlSections.Access);
            write(stable);
            TSecurity access = read();
            string saved = access.GetSecurityDescriptorSddlForm(AccessControlSections.Access);
            access.AddAccessRule(new FileSystemAccessRule(user, right, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny));
            try
            {
                write(access);
                evaluate();
            }
            finally
            {
                try
                {
                    var restored = new TSecurity();
                    restored.SetSecurityDescriptorSddlForm(saved, AccessControlSections.Access);
                    write(restored);
                    Assert.AreEqual(saved, read().GetSecurityDescriptorSddlForm(AccessControlSections.Access));
                }
                catch
                {
                    workspace.PreserveArtifacts();
                    throw;
                }
            }
        }
    }
}
