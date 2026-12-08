#nullable enable

using System;
using System.IO;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.Models;

/// <summary>発火したBGAの素材を、再生中の譜面の配置から解決します。</summary>
internal sealed class PlaybackBgaResources
{
    private readonly string chartDirectory;
    private readonly PackagePlacement? package;

    /// <summary>通常配置の譜面を基点にします。素材はここでは調べません。</summary>
    internal PlaybackBgaResources(string chartPath)
    {
        chartDirectory = Path.GetDirectoryName(LongPathFileSystem.NormalizePathForStorage(chartPath))
            ?? throw new ArgumentException("譜面ファイルのパスを指定してください。", nameof(chartPath));
    }

    /// <summary>フォルダパッケージの一時導入試聴で、配置先と回収の影響を受けない原本を使います。</summary>
    /// <param name="chartPath">一時配置先で実際に再生する譜面のパスです。</param>
    /// <param name="sourceRoot">入力元のパッケージルートです。</param>
    /// <param name="destinationRoot">一時配置のルートです。</param>
    /// <param name="findOwnedPath">コピー合流後の所有記録から、同じ配置先を指す一時コピーの実パスを返します。</param>
    internal PlaybackBgaResources(string chartPath, string sourceRoot, string destinationRoot, Func<string, string?> findOwnedPath)
        : this(chartPath)
    {
        package = new(
            LongPathFileSystem.NormalizePathForStorage(sourceRoot),
            LongPathFileSystem.NormalizePathForStorage(destinationRoot),
            findOwnedPath);
    }

    /// <summary>指定名を優先し、不在の静止画は同じ名前の対応拡張子を探します。欠落、非対応、パス取得失敗はnullです。</summary>
    internal string? Resolve(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) { return null; }
        string extension = Path.GetExtension(name);
        bool movie = ChartResourceExtensions.IsMovieExtension(extension);
        if (!movie && !ChartResourceExtensions.IsImageExtension(extension)) { return null; }

        try
        {
            string path = LongPathFileSystem.NormalizePathForStorage(Path.Combine(chartDirectory, name));
            string? exact = ResolveCandidate(path, movie);
            if (exact != null || movie) { return exact; }

            foreach (string alternative in ChartResourceExtensions.ImageExtensions)
            {
                if (string.Equals(extension, alternative, StringComparison.OrdinalIgnoreCase)) { continue; }
                string? resolved = ResolveCandidate(Path.ChangeExtension(path, alternative), movie: false);
                if (resolved != null) { return resolved; }
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            // パスや取得の失敗は、別の素材の採用理由にしません。
        }
        return null;
    }

    private string? ResolveCandidate(string path, bool movie)
    {
        if (package == null || !LongPathFileSystem.IsSameOrDescendantNormalizedDirectoryPath(path, package.DestinationRoot))
        {
            return FindFile(path);
        }

        if (!movie && package.FindOwnedPath(path) is string owned)
        {
            // 一時コピーを開くと回収を妨げるため、回収の前から原本を開きます。
            return RequireFile(Path.Combine(package.SourceRoot, Path.GetRelativePath(package.DestinationRoot, owned)));
        }
        string? destination = FindFile(path);
        // Windowsの相対化は大小を無視するため、実際の配置ルートと同じ綴りとして扱える場合だけ原本へ移します。
        return destination == null && movie
            && LongPathFileSystem.HasMatchingPathCasing(path.AsSpan(0, package.DestinationRoot.Length), package.DestinationRoot)
            ? FindFile(Path.Combine(package.SourceRoot, Path.GetRelativePath(package.DestinationRoot, path)))
            : destination;
    }

    private static string? FindFile(string path)
    {
        try { return RequireFile(path); }
        catch (Exception failure) when (LongPathFileSystem.IsNotFoundFailure(failure)) { return null; }
    }

    private static string RequireFile(string path)
    {
        if ((LongPathFileSystem.GetAttributes(path) & FileAttributes.Directory) != 0)
        {
            throw new IOException("BGAの素材パスをディレクトリが占有しています。");
        }
        return path;
    }

    private sealed record PackagePlacement(string SourceRoot, string DestinationRoot, Func<string, string?> FindOwnedPath);
}
