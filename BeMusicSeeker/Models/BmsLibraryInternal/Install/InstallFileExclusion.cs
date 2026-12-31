#nullable enable

using System;
using System.IO;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>導入時だけに適用する、OSのメタデータとキャッシュの識別規則です。</summary>
internal static class InstallFileExclusion
{
    /// <summary>直接指定された入力も含め、対象自身または祖先が __MACOSX なら除外します。</summary>
    internal static bool IsDirectoryExcluded(string path)
        => ContainsMetadataDirectory(path.AsSpan());

    private static bool ContainsMetadataDirectory(ReadOnlySpan<char> path)
    {
        // 大半の入力には該当する名前がなく、親パスの文字列を階層ごとに作る必要はありません。
        if (!path.Contains("__MACOSX", StringComparison.OrdinalIgnoreCase)) { return false; }
        foreach (Range part in path.SplitAny("\\/"))
        {
            if (path[part].Equals("__MACOSX", StringComparison.OrdinalIgnoreCase)) { return true; }
        }
        return false;
    }

    /// <summary>除外フォルダ配下と既知のファイル名、識別できた AppleDouble だけを除外します。</summary>
    internal static bool IsFileExcluded(string path)
        => IsFileExcluded(path, null);

    /// <summary>借用中の入力は実効名で判定し、祖先と AppleDouble の識別子は原本から確認します。</summary>
    internal static bool IsFileExcluded(string path, string? effectiveFileName)
    {
        ReadOnlySpan<char> name = Path.GetFileName((effectiveFileName ?? path).AsSpan());
        return name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)
            || name.Equals(".DS_Store", StringComparison.OrdinalIgnoreCase)
            || ContainsMetadataDirectory(Path.GetDirectoryName(path.AsSpan()))
            || (name.StartsWith("._", StringComparison.Ordinal) && IsAppleDouble(path));
    }

    private static bool IsAppleDouble(string path)
    {
        try
        {
            using FileStream stream = LongPathFileSystem.OpenRead(path);
            Span<byte> header = stackalloc byte[4];
            return stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length
                && header.SequenceEqual((ReadOnlySpan<byte>)[0x00, 0x05, 0x16, 0x07]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 識別できなければ通常の入力として扱い、読取りや配置の成否は各処理で判定します。
            return false;
        }
    }
}
