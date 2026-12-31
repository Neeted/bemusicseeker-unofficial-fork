using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.Models.Utils;

internal static class ChartDirectoryScanBuilder
{
    internal const string ChartGroupName = "chart";

    internal const string AudioGroupName = "audio";

    internal const string ImageGroupName = "image";

    internal const string MovieGroupName = "movie";

    internal const string TextGroupName = "text";

    internal static readonly string[] ChartExtensions = [.. ChartFileKindResolver.ChartExtensions];

    internal static readonly string[] AudioExtensions = [.. ChartResourceExtensions.AudioExtensions];

    internal static readonly string[] ImageExtensions = [.. ChartResourceExtensions.ImageExtensions];

    internal static readonly string[] MovieExtensions = [.. ChartResourceExtensions.MovieExtensions];

    internal static readonly string[] TextExtensions = [".txt"];

    /// <summary>指定rootの実列挙が完全な場合だけ、譜面所有境界を含む六分類の走査結果を返します。</summary>
    /// <param name="rootFileEnumerator">呼出し元と共有する任意の列挙境界。未指定なら通常のFS列挙を使います。</param>
    internal static bool TryBuildFromRoots(IEnumerable<string> roots, out ChartScanResult result, out string failureReason,
        IRootFileEnumerator rootFileEnumerator = null)
    {
        if (!TryEnumerateRoots(roots, CreateDefaultEnumerationGroups(), out RootFileEnumerationResult enumerationResult, out failureReason, rootFileEnumerator))
        {
            result = null;
            return false;
        }
        result = BuildFromGroupedPaths(enumerationResult);
        return true;
    }

    /// <summary>
    /// 指定rootの実列挙が完全な場合だけ、譜面と資源のパスを返します。譜面フォルダのない資源も捨てないため、
    /// 譜面がなくなったフォルダの資源を上位のフォルダへ戻す反映に使えます。
    /// </summary>
    /// <param name="rootFileEnumerator">呼出し元と共有する任意の列挙境界。未指定なら通常のFS列挙を使います。</param>
    internal static bool TryEnumerateChartsAndResources(IEnumerable<string> roots, out RootFileEnumerationResult enumeration, out string failureReason,
        IRootFileEnumerator rootFileEnumerator = null)
        => TryEnumerateRoots(roots, CreateDefaultEnumerationGroups(includeTextFiles: false), out enumeration, out failureReason, rootFileEnumerator);

    /// <summary><see cref="TryEnumerateChartsAndResources"/> の結果から、音声・画像・動画のパスをまとめて返します。</summary>
    internal static IReadOnlyCollection<string> GetResourcePaths(RootFileEnumerationResult enumeration)
        => [.. enumeration.GetPaths(AudioGroupName), .. enumeration.GetPaths(ImageGroupName), .. enumeration.GetPaths(MovieGroupName)];

    private static bool TryEnumerateRoots(IEnumerable<string> roots, IReadOnlyList<RootFileEnumerationGroup> groups,
        out RootFileEnumerationResult enumeration, out string failureReason, IRootFileEnumerator rootFileEnumerator)
    {
        enumeration = (rootFileEnumerator ?? new FastRootFileEnumerator()).EnumerateFiles(roots, groups, verboseLog: false);
        if (RootFileEnumerationService.IsAuthoritativeComplete(enumeration))
        {
            failureReason = string.Empty;
            return true;
        }
        failureReason = RootFileEnumerationService.GetNonAuthoritativeReason(enumeration);
        enumeration = null;
        return false;
    }

    internal static IReadOnlyList<RootFileEnumerationGroup> CreateDefaultEnumerationGroups(bool includeAllFiles = false, bool includeTextFiles = true, bool includeDirectoryMetadata = false)
    {
        return CreateEnumerationGroups(ChartExtensions, includeAllFiles, includeTextFiles, includeDirectoryMetadata);
    }

    internal static IReadOnlyList<RootFileEnumerationGroup> CreateEnumerationGroups(
        IEnumerable<string> chartExtensions,
        bool includeAllFiles = false,
        bool includeTextFiles = true,
        bool includeDirectoryMetadata = false)
    {
        List<RootFileEnumerationGroup> groups =
        [
            new RootFileEnumerationGroup(ChartGroupName, ResolveChartExtensions(chartExtensions)),
            // 資源はパスだけを索引に使います。件数が譜面よりはるかに多いため、日時・サイズを取得しません。
            new RootFileEnumerationGroup(AudioGroupName, AudioExtensions, requiresFileMetadata: false),
            new RootFileEnumerationGroup(ImageGroupName, ImageExtensions, requiresFileMetadata: false),
            new RootFileEnumerationGroup(MovieGroupName, MovieExtensions, requiresFileMetadata: false)
        ];
        if (includeTextFiles)
        {
            groups.Add(new RootFileEnumerationGroup(TextGroupName, TextExtensions));
        }
        if (includeDirectoryMetadata)
        {
            groups.Add(new RootFileEnumerationGroup(RootFileEnumerationService.DirectoriesGroupName, [], includeDirectories: true));
        }
        if (includeAllFiles)
        {
            groups.Add(new RootFileEnumerationGroup(RootFileEnumerationService.AllFilesGroupName, [], includeAllFiles: true));
        }
        return groups;
    }

    internal static string[] ResolveChartExtensions(IEnumerable<string> chartExtensions)
    {
        string[] extensions = [.. (chartExtensions ?? [])
            .Where(extension => !string.IsNullOrWhiteSpace(extension))
            .Select(extension => extension.Trim())
            .Select(extension => extension.StartsWith(".") ? extension : "." + extension)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        return extensions.Length == 0 ? ChartExtensions : extensions;
    }

    internal static ChartScanResult BuildFromGroupedPaths(RootFileEnumerationResult enumerationResult)
    {
        return BuildFromAbsolutePaths(
            enumerationResult?.GetEntries(ChartGroupName) ?? [],
            enumerationResult?.GetPaths(AudioGroupName) ?? [],
            enumerationResult?.GetPaths(ImageGroupName) ?? [],
            enumerationResult?.GetPaths(MovieGroupName) ?? [],
            enumerationResult?.GetEntries(TextGroupName) ?? [],
            enumerationResult?.GetEntries(RootFileEnumerationService.DirectoriesGroupName) ?? []);
    }

    internal static ChartScanResult BuildFromAbsolutePaths(
        IEnumerable<string> chartFilePaths,
        IEnumerable<string> audioFilePaths,
        IEnumerable<string> imageFilePaths,
        IEnumerable<string> movieFilePaths,
        IEnumerable<string> textFilePaths = null)
    {
        return BuildFromAbsolutePaths(
            chartFilePaths,
            audioFilePaths,
            imageFilePaths,
            movieFilePaths,
            NormalizeTextFilePaths(textFilePaths).Select(path => new RootFileEnumerationEntry(path)));
    }

    internal static ChartScanResult BuildFromAbsolutePaths(
        IEnumerable<string> chartFilePaths,
        IEnumerable<string> audioFilePaths,
        IEnumerable<string> imageFilePaths,
        IEnumerable<string> movieFilePaths,
        IEnumerable<RootFileEnumerationEntry> textFileEntries)
    {
        return BuildFromAbsolutePaths(
            NormalizeChartFilePaths(chartFilePaths).Select(path => new RootFileEnumerationEntry(path)),
            audioFilePaths,
            imageFilePaths,
            movieFilePaths,
            textFileEntries);
    }

    internal static ChartScanResult BuildFromAbsolutePaths(
        IEnumerable<RootFileEnumerationEntry> chartFileEntries,
        IEnumerable<string> audioFilePaths,
        IEnumerable<string> imageFilePaths,
        IEnumerable<string> movieFilePaths,
        IEnumerable<RootFileEnumerationEntry> textFileEntries)
    {
        return BuildFromAbsolutePaths(
            chartFileEntries,
            audioFilePaths,
            imageFilePaths,
            movieFilePaths,
            textFileEntries,
            null);
    }

    internal static ChartScanResult BuildFromAbsolutePaths(
        IEnumerable<RootFileEnumerationEntry> chartFileEntries,
        IEnumerable<string> audioFilePaths,
        IEnumerable<string> imageFilePaths,
        IEnumerable<string> movieFilePaths,
        IEnumerable<RootFileEnumerationEntry> textFileEntries,
        IEnumerable<RootFileEnumerationEntry> directoryEntries)
    {
        var result = new ChartScanResult();
        RootFileEnumerationEntry[] normalizedChartEntries = NormalizeChartFileEntries(chartFileEntries);
        foreach (RootFileEnumerationEntry chartEntry in normalizedChartEntries.OrderBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase))
        {
            string chartPath = chartEntry.Path;
            result.ChartFilePaths.Add(chartPath);
            result.ChartFileEntriesByPath[chartPath] = chartEntry;
            string chartDirectory = Path.GetDirectoryName(chartPath);
            if (!string.IsNullOrWhiteSpace(chartDirectory))
            {
                result.ChartDirectories.Add(chartDirectory);
            }
        }

        AssignResourceFiles(result.ChartDirectories, audioFilePaths, result.AudioRelativePathHashesByChartDirectory, result.SelfOwnedAudioRelativePathHashesByChartDirectory);
        AssignResourceFiles(result.ChartDirectories, imageFilePaths, result.ImageRelativePathHashesByChartDirectory, result.SelfOwnedImageRelativePathHashesByChartDirectory);
        AssignResourceFiles(result.ChartDirectories, movieFilePaths, result.MovieRelativePathHashesByChartDirectory, result.SelfOwnedMovieRelativePathHashesByChartDirectory);
        RootFileEnumerationEntry[] normalizedTextFileEntries = NormalizeTextFileEntries(textFileEntries);
        AddTextFileEntries(result, normalizedTextFileEntries);
        AddDirectoryEntries(result, NormalizeDirectoryEntries(directoryEntries));

        result.ResourceHashArraysAreSortedDistinct = true;
        return result;
    }

    /// <summary>資源を、そのディレクトリと祖先にあるすべての譜面ディレクトリへ割り当て、照合値を登録します。</summary>
    /// <remarks>
    /// 照合値の規則は <see cref="EverythingResourceIndexBuilder"/> と同じです。資源は同じフォルダのものが続けて渡されるため、
    /// 所有する譜面ディレクトリと相対接頭辞は、親フォルダが変わったときだけ求めます。大文字小文字だけが違うパスは同じ照合値になり、登録時に一つになります。
    /// </remarks>
    /// <param name="hashesByDirectory">配下すべての資源の照合値の登録先です。</param>
    /// <param name="selfOwnedHashesByDirectory">最も近い譜面ディレクトリとして所有する資源の照合値の登録先です。</param>
    private static void AssignResourceFiles(
        HashSet<string> chartDirectories,
        IEnumerable<string> absolutePaths,
        Dictionary<string, uint[]> hashesByDirectory,
        Dictionary<string, uint[]> selfOwnedHashesByDirectory)
    {
        var collected = new Dictionary<string, (List<uint> All, List<uint> SelfOwned)>(StringComparer.OrdinalIgnoreCase);
        foreach (string chartDirectory in chartDirectories)
        {
            collected[chartDirectory] = ([], []);
        }

        string currentPath = null;
        int currentDirectoryLength = 0;
        List<(string UpperPrefix, List<uint> All, List<uint> SelfOwned)> owners = [];
        foreach (string absolutePath in (absolutePaths ?? [])
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(LongPathFileSystem.NormalizePathForStorage))
        {
            ReadOnlySpan<char> directory = Path.GetDirectoryName(absolutePath.AsSpan());
            if (currentPath == null || !directory.SequenceEqual(currentPath.AsSpan(0, currentDirectoryLength)))
            {
                currentPath = absolutePath;
                currentDirectoryLength = directory.Length;
                owners.Clear();
                string directoryPath = directory.ToString();
                for (string owner = directoryPath; !string.IsNullOrEmpty(owner); owner = Path.GetDirectoryName(owner))
                {
                    if (collected.TryGetValue(owner, out (List<uint> All, List<uint> SelfOwned) hashes))
                    {
                        owners.Add((EverythingResourceIndexBuilder.CreateUpperPrefix(directoryPath, owner), hashes.All, owners.Count == 0 ? hashes.SelfOwned : null));
                    }
                }
            }

            ReadOnlySpan<char> stem = Path.GetFileNameWithoutExtension(absolutePath.AsSpan());
            if (stem.IsEmpty)
            {
                continue;
            }
            foreach ((string upperPrefix, List<uint> all, List<uint> selfOwned) in owners)
            {
                uint hash = ChartResourceKeyHash.GetLookupHash(upperPrefix, stem);
                all.Add(hash);
                selfOwned?.Add(hash);
            }
        }

        foreach ((string chartDirectory, (List<uint> all, List<uint> selfOwned)) in collected)
        {
            // 子の譜面ディレクトリの資源を含まない大半の場合は、両者が一致するため同じ配列を使います。
            bool sharesSelfOwned = all.Count == selfOwned.Count;
            uint[] hashes = EverythingResourceIndexBuilder.ToSortedDistinct(all);
            hashesByDirectory[chartDirectory] = hashes;
            selfOwnedHashesByDirectory[chartDirectory] = sharesSelfOwned ? hashes : EverythingResourceIndexBuilder.ToSortedDistinct(selfOwned);
        }
    }

    private static void AssignTextFiles(
        IEnumerable<string> chartDirectories,
        IEnumerable<string> absolutePaths,
        ISet<string> chartDirectoriesWithTextFiles)
    {
        var directorySet = new HashSet<string>(chartDirectories ?? [], StringComparer.OrdinalIgnoreCase);
        foreach (string absolutePath in (absolutePaths ?? [])
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Where(path => string.Equals(Path.GetExtension(path), ".txt", StringComparison.OrdinalIgnoreCase))
            .Select(LongPathFileSystem.NormalizePathForStorage)
            .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string directory = Path.GetDirectoryName(absolutePath);
            if (!string.IsNullOrWhiteSpace(directory) && directorySet.Contains(directory))
            {
                chartDirectoriesWithTextFiles.Add(directory);
            }
        }
    }

    internal static void AddDirectTextFileEntries(ChartScanResult result, IEnumerable<RootFileEnumerationEntry> textFileEntries)
    {
        if (result == null)
        {
            return;
        }
        AddTextFileEntries(result, NormalizeTextFileEntries(textFileEntries));
    }

    internal static void AddDirectDirectoryEntries(ChartScanResult result, IEnumerable<RootFileEnumerationEntry> directoryEntries)
    {
        if (result == null)
        {
            return;
        }
        AddDirectoryEntries(result, NormalizeDirectoryEntries(directoryEntries));
    }

    private static void AddTextFileEntries(ChartScanResult result, IEnumerable<RootFileEnumerationEntry> textFileEntries)
    {
        if (result == null)
        {
            return;
        }

        RootFileEnumerationEntry[] entries = [.. textFileEntries ?? []];
        AssignTextFiles(result.ChartDirectories, entries.Select(entry => entry.Path), result.ChartDirectoriesWithTextFiles);
        foreach (RootFileEnumerationEntry entry in entries)
        {
            string absolutePath = entry?.Path;
            if (string.IsNullOrWhiteSpace(absolutePath))
            {
                continue;
            }
            result.TextFileEntriesByPath[absolutePath] = entry;
            if (IsFolderInfoFilePath(absolutePath))
            {
                result.FolderInfoFilePaths.Add(absolutePath);
                result.FolderInfoFileEntriesByPath[absolutePath] = entry;
            }
        }
    }

    private static bool IsFolderInfoFilePath(string path)
    {
        return !string.IsNullOrWhiteSpace(path)
            && string.Equals(Path.GetFileName(path), "folderinfo.txt", StringComparison.OrdinalIgnoreCase);
    }

    private static void AddDirectoryEntries(ChartScanResult result, IEnumerable<RootFileEnumerationEntry> directoryEntries)
    {
        if (result == null)
        {
            return;
        }

        foreach (RootFileEnumerationEntry entry in directoryEntries ?? [])
        {
            string normalized = Lr2FolderPath.NormalizeDirectoryPath(entry?.Path);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                continue;
            }

            result.DirectoryEntriesByPath[normalized] = string.Equals(normalized, entry.Path, StringComparison.OrdinalIgnoreCase)
                ? entry
                : new RootFileEnumerationEntry(normalized, entry.LastWriteTimeUtc, entry.FileSize);
        }
    }

    private static string[] NormalizeTextFilePaths(IEnumerable<string> textFilePaths)
    {
        return [.. (textFilePaths ?? [])
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Where(path => string.Equals(Path.GetExtension(path), ".txt", StringComparison.OrdinalIgnoreCase))
            .Select(LongPathFileSystem.NormalizePathForStorage)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private static string[] NormalizeChartFilePaths(IEnumerable<string> chartFilePaths)
    {
        return [.. (chartFilePaths ?? [])
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(LongPathFileSystem.NormalizePathForStorage)
            .Distinct(StringComparer.Ordinal)];
    }

    private static RootFileEnumerationEntry[] NormalizeChartFileEntries(IEnumerable<RootFileEnumerationEntry> chartFileEntries)
    {
        return [.. (chartFileEntries ?? [])
            .Where(entry => entry != null && !string.IsNullOrWhiteSpace(entry.Path))
            .GroupBy(entry => LongPathFileSystem.NormalizePathForStorage(entry.Path), StringComparer.Ordinal)
            .Select(group =>
            {
                RootFileEnumerationEntry entry = group.First();
                string fullPath = LongPathFileSystem.NormalizePathForStorage(entry.Path);
                return string.Equals(fullPath, entry.Path, StringComparison.OrdinalIgnoreCase)
                    ? entry
                    : new RootFileEnumerationEntry(fullPath, entry.LastWriteTimeUtc, entry.FileSize);
            })];
    }

    private static RootFileEnumerationEntry[] NormalizeTextFileEntries(IEnumerable<RootFileEnumerationEntry> textFileEntries)
    {
        return [.. (textFileEntries ?? [])
            .Where(entry => entry != null && !string.IsNullOrWhiteSpace(entry.Path))
            .Where(entry => string.Equals(Path.GetExtension(entry.Path), ".txt", StringComparison.OrdinalIgnoreCase))
            .GroupBy(entry => LongPathFileSystem.NormalizePathForStorage(entry.Path), StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                RootFileEnumerationEntry entry = group.First();
                string fullPath = LongPathFileSystem.NormalizePathForStorage(entry.Path);
                return string.Equals(fullPath, entry.Path, StringComparison.OrdinalIgnoreCase)
                    ? entry
                    : new RootFileEnumerationEntry(fullPath, entry.LastWriteTimeUtc, entry.FileSize);
            })];
    }

    private static RootFileEnumerationEntry[] NormalizeDirectoryEntries(IEnumerable<RootFileEnumerationEntry> directoryEntries)
    {
        return [.. (directoryEntries ?? [])
            .Where(entry => entry != null && !string.IsNullOrWhiteSpace(entry.Path))
            .Select(entry =>
            {
                string normalized = Lr2FolderPath.NormalizeDirectoryPath(entry.Path);
                return string.IsNullOrWhiteSpace(normalized)
                    ? null
                    : new RootFileEnumerationEntry(normalized, entry.LastWriteTimeUtc, entry.FileSize);
            })
            .Where(entry => entry != null)
            .GroupBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())];
    }
}
