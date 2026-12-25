using System.Collections.Generic;
using System.Diagnostics;
using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.Models.Utils;

/// <summary>
/// Canonical resource index built from one library file enumeration.
/// </summary>
internal sealed class LibraryResourceIndex
{
    public DirectoryResourceLookupCache DirectoryLookupCache { get; private set; } = new DirectoryResourceLookupCache();

    public long BuildMs { get; private set; }

    public long ResourceLookupMs { get; private set; }

    public string Source { get; private set; } = "managed";

    public int DirectoryCount => DirectoryLookupCache?.Count ?? 0;

    /// <summary>
    /// Creates a derived runtime generation while preserving the source index provenance.
    /// </summary>
    internal LibraryResourceIndex DeriveWithDirectoryLookupCache(
        DirectoryResourceLookupCache directoryLookupCache)
    {
        return new LibraryResourceIndex
        {
            DirectoryLookupCache = directoryLookupCache ?? new DirectoryResourceLookupCache(),
            BuildMs = BuildMs,
            ResourceLookupMs = ResourceLookupMs,
            Source = Source
        };
    }

    public static LibraryResourceIndex CreateFromScanResult(ChartScanResult scanResult)
    {
        var index = new LibraryResourceIndex();
        var stopwatch = Stopwatch.StartNew();
        index.DirectoryLookupCache = DirectoryResourceLookupCache.CreateFromScanResult(scanResult);
        stopwatch.Stop();
        index.ResourceLookupMs = stopwatch.ElapsedMilliseconds;
        index.BuildMs = stopwatch.ElapsedMilliseconds;
        return index;
    }

    /// <summary>
    /// ディレクトリ順に対応する、ソート済み・重複なしの6配列と3逆引きからresource indexを作成する。
    /// </summary>
    /// <remarks>
    /// 配列・辞書・候補配列の所有権を受け取り、複製しない。呼出元は受渡し後に変更しない。
    /// 総所有と自己所有、複数の逆引きキーが同じ配列を共有してよい。以後の更新は索引の世代が差し替える。
    /// </remarks>
    public static LibraryResourceIndex CreateFromCanonicalArrays(
        string[] chartDirectories,
        uint[][] audioRelativePathHashesByDirectoryIndex,
        uint[][] imageRelativePathHashesByDirectoryIndex,
        uint[][] movieRelativePathHashesByDirectoryIndex,
        uint[][] selfOwnedAudioRelativePathHashesByDirectoryIndex,
        uint[][] selfOwnedImageRelativePathHashesByDirectoryIndex,
        uint[][] selfOwnedMovieRelativePathHashesByDirectoryIndex,
        IReadOnlyDictionary<uint, string[]> audioRelativeReverseDirectories,
        IReadOnlyDictionary<uint, string[]> imageRelativeReverseDirectories,
        IReadOnlyDictionary<uint, string[]> movieRelativeReverseDirectories)
    {
        var index = new LibraryResourceIndex();
        var stopwatch = Stopwatch.StartNew();
        index.Source = "canonical";
        index.DirectoryLookupCache = DirectoryResourceLookupCache.CreateFromCanonicalArrays(
            chartDirectories,
            audioRelativePathHashesByDirectoryIndex,
            imageRelativePathHashesByDirectoryIndex,
            movieRelativePathHashesByDirectoryIndex,
            selfOwnedAudioRelativePathHashesByDirectoryIndex,
            selfOwnedImageRelativePathHashesByDirectoryIndex,
            selfOwnedMovieRelativePathHashesByDirectoryIndex,
            audioRelativeReverseDirectories,
            imageRelativeReverseDirectories,
            movieRelativeReverseDirectories);
        stopwatch.Stop();
        index.ResourceLookupMs = stopwatch.ElapsedMilliseconds;
        index.BuildMs = stopwatch.ElapsedMilliseconds;
        return index;
    }
}
