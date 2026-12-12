using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>譜面の移動先の判定です。拒否時は原因となったパスを保持します。</summary>
internal readonly record struct ChartMoveDestination(string Path, ChartMoveDestinationFailure Failure = ChartMoveDestinationFailure.None);

/// <summary>確認の前に移動先として拒否した理由です。</summary>
internal enum ChartMoveDestinationFailure
{
    None,
    OutsideRoots,
    OwnedCharts,
    Link,
    Unavailable,
}

/// <summary>右クリックの譜面移動に使う、登録ルートからの移動先の判定と一段の候補列挙です。</summary>
internal static class ChartMoveDestinations
{
    private static readonly EnumerationOptions ChildDirectoryOptions = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
    };

    /// <summary>選択時点のルート候補と実在する経路を使い、確定できた絶対パスまたは拒否理由を返します。</summary>
    internal static ChartMoveDestination Check(string destination, IReadOnlyList<string> roots,
        Func<IReadOnlyList<string>, HashSet<string>> findOwnedDirectories)
    {
        string path = Lr2FolderPath.NormalizeDirectoryPath(destination);
        if (path == null)
        {
            return new(destination, ChartMoveDestinationFailure.Unavailable);
        }
        string root = roots.Select(Lr2FolderPath.NormalizeDirectoryPath)
            .FirstOrDefault(candidate => Lr2FolderPath.IsSameOrDescendantNormalized(path, candidate));
        if (root == null)
        {
            return new(path, ChartMoveDestinationFailure.OutsideRoots);
        }
        List<string> route = GetRoute(path, root);
        ChartMoveDestination result = InspectRoute(path, route);
        if (result.Failure != ChartMoveDestinationFailure.None || route.Count == 1)
        {
            return result;
        }

        HashSet<string> owned = findOwnedDirectories(route);
        string blockedPath = route.Find(owned.Contains);
        return blockedPath == null ? result : new(blockedPath, ChartMoveDestinationFailure.OwnedCharts);
    }

    /// <summary>展開した枝の直下にある分類フォルダだけを返します。ファイルと孫フォルダは探しません。</summary>
    internal static IReadOnlyList<string> GetChildren(string parent, string root,
        Func<IReadOnlyList<string>, HashSet<string>> findOwnedDirectories)
    {
        parent = Lr2FolderPath.NormalizeDirectoryPath(parent);
        root = Lr2FolderPath.NormalizeDirectoryPath(root);
        if (!Lr2FolderPath.IsSameOrDescendantNormalized(parent, root))
        {
            return [];
        }
        List<string> route = GetRoute(parent, root);
        if (InspectRoute(parent, route).Failure != ChartMoveDestinationFailure.None)
        {
            return [];
        }

        List<string> children = [.. new DirectoryInfo(LongPathFileSystem.ToExtendedPath(parent))
            .EnumerateDirectories("*", ChildDirectoryOptions)
            .Where(child => FolderLinkInspector.InspectMoveDestinationFolder(child.FullName, child).Outcome == FolderLinkInspectionOutcome.Clear)
            .Select(directory => Path.Combine(parent, directory.Name))];
        if (children.Count == 0)
        {
            return [];
        }

        HashSet<string> owned = findOwnedDirectories([.. route, .. children]);
        return route.Any(owned.Contains)
            ? []
            : [.. children.Where(child => !owned.Contains(child)).OrderBy(child => child, StringComparer.OrdinalIgnoreCase)];
    }

    private static List<string> GetRoute(string path, string root)
    {
        List<string> route = [root];
        string current = root;
        foreach (string name in path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, name);
            route.Add(current);
        }
        return route;
    }

    private static ChartMoveDestination InspectRoute(string path, IEnumerable<string> route)
    {
        foreach (string directory in route)
        {
            FolderLinkInspection inspection = FolderLinkInspector.InspectMoveDestinationFolder(directory);
            switch (inspection.Outcome)
            {
                case FolderLinkInspectionOutcome.LinkFound:
                    return new(inspection.Path, ChartMoveDestinationFailure.Link);
                case FolderLinkInspectionOutcome.Unverifiable:
                    return new(inspection.Path, ChartMoveDestinationFailure.Unavailable);
            }
        }
        return new(path);
    }
}
