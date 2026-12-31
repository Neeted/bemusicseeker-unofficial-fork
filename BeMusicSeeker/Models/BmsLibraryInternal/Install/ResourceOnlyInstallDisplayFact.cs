using System;
using System.Collections.Generic;
using System.IO;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>
/// 資源のみの導入が成功した事実です。「新規」に表示する所持譜面は、保守後の現在値から後でこの事実を使って解決します。
/// 入力元の後片付けで入力の配置が失われるため、入力パッケージの各譜面の相対ディレクトリと主ハッシュは物理処理の前に捕捉します。
/// </summary>
internal sealed class ResourceOnlyInstallDisplayFact
{
    private ResourceOnlyInstallDisplayFact(string destinationDirectory, IReadOnlyList<ResourceOnlyInstallPlacement> placements)
    {
        DestinationDirectory = destinationDirectory;
        Placements = placements;
    }

    /// <summary>資源を置いた導入先です。表示パッケージの経路になります。</summary>
    internal string DestinationDirectory { get; }

    /// <summary>入力パッケージの各譜面を導入先へ写した、ディレクトリと主ハッシュの組です。重複は含みません。</summary>
    internal IReadOnlyList<ResourceOnlyInstallPlacement> Placements { get; }

    /// <summary>
    /// 入力パッケージの各譜面の相対ディレクトリを導入先へ写します。相対ディレクトリは物理配置と同じ規則
    /// （<see cref="PackageInstallDestinationMap.GetRelativeChartPath(string, string, bool)"/>）で求めます。
    /// 譜面の元のファイル名や別ディレクトリの同じハッシュは使いません。
    /// </summary>
    /// <param name="package">入力パッケージ。入力元が残っている間に呼びます。</param>
    /// <param name="destinationDirectory">資源を置いた導入先。</param>
    /// <param name="excludeUnnecessaryInstallFiles">実際の導入で除外する譜面は表示の対応先からも除外します。</param>
    /// <returns>写像先がなければ <see langword="null"/>。</returns>
    internal static ResourceOnlyInstallDisplayFact Capture(ChartPackage package, string destinationDirectory,
        bool excludeUnnecessaryInstallFiles = false)
    {
        if (package == null || string.IsNullOrWhiteSpace(destinationDirectory))
        {
            return null;
        }
        List<PackageChartEntry> entries = [.. BmsLibraryPackageInstallService.EnumeratePendingInstallEntries(package, excludeUnnecessaryInstallFiles)];
        IReadOnlyDictionary<PackageChartEntry, string> relativeDirectories =
            BmsLibraryPackageInstallService.CapturePendingRelativeDirectories(entries, package);
        var placements = new List<ResourceOnlyInstallPlacement>();
        var seen = new HashSet<(string Directory, string Hash)>(
            new PlacementComparer());
        foreach (PackageChartEntry entry in entries)
        {
            string hash = ChartLookupKey.GetPrimaryHash(entry.Chart);
            if (string.IsNullOrWhiteSpace(hash))
            {
                continue;
            }
            string relativeDirectory = relativeDirectories[entry];
            string directory = string.IsNullOrEmpty(relativeDirectory)
                ? destinationDirectory
                : Path.Combine(destinationDirectory, relativeDirectory);
            if (seen.Add((directory, hash)))
            {
                placements.Add(new ResourceOnlyInstallPlacement(directory, hash));
            }
        }
        return placements.Count == 0 ? null : new ResourceOnlyInstallDisplayFact(destinationDirectory, placements);
    }

    private sealed class PlacementComparer : IEqualityComparer<(string Directory, string Hash)>
    {
        public bool Equals((string Directory, string Hash) x, (string Directory, string Hash) y)
            => string.Equals(x.Directory, y.Directory, StringComparison.OrdinalIgnoreCase)
                && string.Equals(x.Hash, y.Hash, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Directory, string Hash) value)
            => HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(value.Directory),
                StringComparer.OrdinalIgnoreCase.GetHashCode(value.Hash));
    }
}

/// <summary>導入先へ写した入力譜面の位置です。</summary>
/// <param name="Directory">入力の相対ディレクトリを導入先へ写したディレクトリ。</param>
/// <param name="PrimaryHash">入力譜面の主ハッシュ。</param>
internal readonly record struct ResourceOnlyInstallPlacement(string Directory, string PrimaryHash);
