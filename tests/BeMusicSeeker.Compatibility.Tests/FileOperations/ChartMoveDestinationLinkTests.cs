using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.TestSupport.Files;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class ChartMoveDestinationLinkTests
{
    /// <summary>実ジャンクションの末端・経由・ルート本体を拒否し、直下の候補から除きます。</summary>
    [TestMethod]
    [TestCategory("Suite.Junction")]
    [TestCategory("ProcessIntegration")]
    [TestCategory("EnvironmentIntegration")]
    public void Junction_IsRejectedAtTheLinkInTheDestinationRoute()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        (string root, string link, string target) = Prepare(workspace);
        DirectoryJunctionFixture.Run(workspace, link, target, () => AssertLinkBehavior(root, link));
    }

    /// <summary>列挙後に移転された実ジャンクションの再解析データを取得できない場合は確認不能と判定し、正常な兄弟だけを候補に残します。</summary>
    [TestMethod]
    [TestCategory("Suite.Junction")]
    [TestCategory("ProcessIntegration")]
    [TestCategory("EnvironmentIntegration")]
    public void Junction_ChangedAfterEnumerationIsUnverifiable()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        (string root, string link, string target) = Prepare(workspace);
        DirectoryJunctionFixture.Run(workspace, link, target, () =>
        {
            DirectoryInfo enumerated = new DirectoryInfo(root).EnumerateDirectories().Single(child => child.FullName == link);
            string moved = Path.Combine(root, "moved-alias");
            Directory.Move(link, moved);
            try
            {
                Assert.IsTrue(enumerated.Attributes.HasFlag(FileAttributes.ReparsePoint), "元の列挙結果の属性を保持しています。");
                FolderLinkInspection inspection = FolderLinkInspector.InspectMoveDestinationFolder(enumerated.FullName, enumerated);
                Assert.AreEqual(FolderLinkInspectionOutcome.Unverifiable, inspection.Outcome);
                Assert.AreEqual(link, inspection.Path);
                Assert.IsInstanceOfType<IOException>(inspection.Failure);

                LibraryChartRefIndexSnapshot index = LibraryChartRefIndexSnapshot.Empty;
                Assert.AreEqual(new ChartMoveDestination(link, ChartMoveDestinationFailure.Unavailable),
                    ChartMoveDestinations.Check(link, [root], index.FindDirectoriesWithDirectCharts));
                CollectionAssert.AreEqual(new[] { Path.Combine(root, "ordinary") },
                    ChartMoveDestinations.GetChildren(root, root, index.FindDirectoriesWithDirectCharts).ToArray());
            }
            finally
            {
                Directory.Move(moved, link);
            }
        });
    }

    /// <summary>実ディレクトリシンボリックリンクをジャンクションと同じ境界で拒否します。</summary>
    [TestMethod]
    [TestCategory("Suite.DirectorySymbolicLink")]
    [TestCategory("EnvironmentIntegration")]
    public void SymbolicLink_IsRejectedAtTheLinkInTheDestinationRoute()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        (string root, string link, string target) = Prepare(workspace);
        Directory.CreateSymbolicLink(link, target);
        try
        {
            AssertLinkBehavior(root, link);
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    private static (string Root, string Link, string Target) Prepare(TestWorkspace workspace)
    {
        string root = Directory.CreateDirectory(Path.Combine(workspace.RootDirectory, "songs")).FullName;
        string target = Directory.CreateDirectory(Path.Combine(workspace.RootDirectory, "other")).FullName;
        Directory.CreateDirectory(Path.Combine(target, "child"));
        Directory.CreateDirectory(Path.Combine(root, "ordinary"));
        return (root, Path.Combine(root, "alias"), target);
    }

    private static void AssertLinkBehavior(string root, string link)
    {
        string reachedThroughLink = Path.Combine(link, "child");
        var expected = new ChartMoveDestination(link, ChartMoveDestinationFailure.Link);
        LibraryChartRefIndexSnapshot index = LibraryChartRefIndexSnapshot.Empty;
        Assert.AreEqual(expected, ChartMoveDestinations.Check(link, [root], index.FindDirectoriesWithDirectCharts));
        Assert.AreEqual(expected, ChartMoveDestinations.Check(reachedThroughLink, [root], index.FindDirectoriesWithDirectCharts));
        Assert.AreEqual(expected, ChartMoveDestinations.Check(link, [link], index.FindDirectoriesWithDirectCharts));
        Assert.AreEqual(new ChartMoveDestination(reachedThroughLink),
            ChartMoveDestinations.Check(reachedThroughLink, [reachedThroughLink], index.FindDirectoriesWithDirectCharts));
        CollectionAssert.AreEqual(new[] { Path.Combine(root, "ordinary") },
            ChartMoveDestinations.GetChildren(root, root, index.FindDirectoriesWithDirectCharts).ToArray());
    }
}
