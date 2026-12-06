using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;

namespace BeMusicSeeker.Tests;

[TestClass]
[TestCategory("Core.Library")]
public sealed class ChartMoveDestinationTests
{
    /// <summary>実在する直下だけを一回のキー照合で選び、直下所持・未走査・無効譜面・孫の所持を区別します。</summary>
    [TestMethod]
    public void Children_UseDirectOwnedDirectoriesOneLevelAtATime()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = workspace.RootDirectory;
        string group = Directory.CreateDirectory(Path.Combine(root, "classification")).FullName;
        string ownedBms = Directory.CreateDirectory(Path.Combine(root, "bms")).FullName;
        string ownedBmson = Directory.CreateDirectory(Path.Combine(group, "bmson")).FullName;
        string empty = Directory.CreateDirectory(Path.Combine(group, "empty")).FullName;
        string untracked = Directory.CreateDirectory(Path.Combine(root, "untracked")).FullName;
        File.WriteAllText(Path.Combine(untracked, "unscanned.bms"), "unscanned");
        string disabled = Directory.CreateDirectory(Path.Combine(root, "disabled")).FullName;
        File.WriteAllText(Path.Combine(disabled, "disabled.bmx"), "disabled");
        var index = LibraryChartRefIndexSnapshot.FromCharts(
        [
            CreateChart(ownedBms, "tracked.bms", ChartFileKind.Bms),
            CreateChart(ownedBmson, "tracked.bmson", ChartFileKind.Bmson),
        ]);
        List<string[]> calls = [];
        CollectionAssert.AreEquivalent(new[] { group, untracked, disabled }, ChartMoveDestinations.GetChildren(root, root, FindOwned).ToArray());
        CollectionAssert.AreEquivalent(new[] { root, group, ownedBms, untracked, disabled }, calls.Single());
        calls.Clear();
        CollectionAssert.AreEqual(new[] { empty }, ChartMoveDestinations.GetChildren(group, root, FindOwned).ToArray());
        CollectionAssert.AreEquivalent(new[] { root, group, ownedBmson, empty }, calls.Single());

        HashSet<string> FindOwned(IReadOnlyList<string> paths)
        {
            calls.Add([.. paths]);
            return index.FindDirectoriesWithDirectCharts(paths);
        }
    }

    /// <summary>判定時に実在する正規化経路を確認し、ルート直行、ルートと子の直下所持、範囲外、消失、同名ファイルを区別します。</summary>
    [TestMethod]
    public void Check_UsesWithinRootRouteAndReportsTheBlockingPath()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = Directory.CreateDirectory(Path.Combine(workspace.RootDirectory, "songs")).FullName;
        string prefixSibling = Directory.CreateDirectory(Path.Combine(workspace.RootDirectory, "songs-other")).FullName;
        string outerGroup = Directory.CreateDirectory(Path.Combine(root, "group")).FullName;
        string innerGroup = Directory.CreateDirectory(Path.Combine(outerGroup, "inner")).FullName;
        string leaf = Directory.CreateDirectory(Path.Combine(innerGroup, "leaf")).FullName;
        string file = Path.Combine(innerGroup, "file");
        File.WriteAllText(file, "file");
        string[] roots = [root];
        var index = LibraryChartRefIndexSnapshot.FromCharts([CreateChart(root, "tracked.bms", ChartFileKind.Bms)]);

        Assert.AreEqual(new ChartMoveDestination(root), Check(root + Path.DirectorySeparatorChar));
        Assert.AreEqual(new ChartMoveDestination(root, ChartMoveDestinationFailure.OwnedCharts), Check(leaf));
        CollectionAssert.AreEqual(Array.Empty<string>(), ChartMoveDestinations.GetChildren(root, root, index.FindDirectoriesWithDirectCharts).ToArray());
        Assert.AreEqual(new ChartMoveDestination(prefixSibling, ChartMoveDestinationFailure.OutsideRoots), Check(prefixSibling));

        index = LibraryChartRefIndexSnapshot.FromCharts([CreateChart(innerGroup, "tracked.bmson", ChartFileKind.Bmson)]);
        Assert.AreEqual(new ChartMoveDestination(outerGroup), Check(Path.Combine(root, "group", ".", "inner", "..")));
        Assert.AreEqual(new ChartMoveDestination(innerGroup, ChartMoveDestinationFailure.OwnedCharts), Check(innerGroup));
        Assert.AreEqual(new ChartMoveDestination(innerGroup, ChartMoveDestinationFailure.OwnedCharts), Check(leaf));
        Assert.AreEqual(new ChartMoveDestination(file, ChartMoveDestinationFailure.Unavailable), Check(file));
        Directory.Delete(leaf);
        Assert.AreEqual(new ChartMoveDestination(leaf, ChartMoveDestinationFailure.Unavailable), Check(leaf));

        ChartMoveDestination Check(string destination) => ChartMoveDestinations.Check(destination, roots, index.FindDirectoriesWithDirectCharts);
    }

    private static ChartFile CreateChart(string directory, string file, ChartFileKind kind)
    {
        string path = Path.Combine(directory, file);
        File.WriteAllText(path, "owned");
        return ChartTestValues.Empty(kind) with { Path = path };
    }
}
