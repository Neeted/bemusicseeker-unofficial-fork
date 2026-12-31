using System;
using System.Collections.Generic;
using System.IO;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>
/// フォルダごとのファイル名を一度だけ列挙し、多数の資源参照の存在確認を名前の照合へ置き換えます。結果は<see cref="LongPathFileSystem.FileExists"/>と同じです。
/// </summary>
/// <remarks>
/// 参照と互換拡張子の組ごとにディスクへ問い合わせると、数千件の導入で待ち時間の大半を占めるために使います。
/// 内容は初回の照合時点で固定されます。寿命は、フォルダ一つの探索か、パッケージ一つ（同じ親フォルダの単体が続く間はその並び）の分類に限り、譜面・配置・サービスへ保持しません。複数スレッドでは共有しません。
/// </remarks>
internal sealed class ChartResourceFolderListings
{
    /// <summary>今回の一覧が導入の除外規則を適用するかを返します。</summary>
    internal bool ExcludesUnnecessaryInstallFiles { get; }

    // 大小文字を区別するフォルダの子を混ぜないよう、フォルダは表記どおりに区別します。値のnullは列挙できなかったことを表します。
    private readonly Dictionary<string, HashSet<string>> fileNamesByDirectory = new(StringComparer.Ordinal);

    /// <summary>導入の発見と分類に使う場合は、今回の導入から除外するファイルを存在する資源に数えません。</summary>
    internal ChartResourceFolderListings(bool excludeUnnecessaryInstallFiles = false)
    {
        ExcludesUnnecessaryInstallFiles = excludeUnnecessaryInstallFiles;
    }

    /// <summary>正規化済みフォルダの直下にファイルがあるかを返します。</summary>
    /// <param name="directory">末尾に区切りを付けた正規化済みのフォルダです。</param>
    /// <param name="fileName">拡張子を含むファイル名です。</param>
    internal bool FileExists(string directory, string fileName)
    {
        return FileExistsCore(directory, fileName)
            && (!ExcludesUnnecessaryInstallFiles || !InstallFileExclusion.IsFileExcluded(directory + fileName));
    }

    private bool FileExistsCore(string directory, string fileName)
    {
        if (!fileNamesByDirectory.TryGetValue(directory, out HashSet<string> names))
        {
            names = ReadFileNames(directory);
            fileNamesByDirectory.Add(directory, names);
        }
        if (names == null) { return LongPathFileSystem.FileExists(directory + fileName); }
        if (names.TryGetValue(fileName, out string actual))
        {
            // 大小文字だけが違う名前は、区別するフォルダでは別のファイルです。
            return string.Equals(actual, fileName, StringComparison.Ordinal) || LongPathFileSystem.FileExists(directory + fileName);
        }
        // 8.3短縮名は列挙に現れません。
        return fileName.Contains('~') && LongPathFileSystem.FileExists(directory + fileName);
    }

    private static HashSet<string> ReadFileNames(string directory)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            // 名前だけを使うため、件数分のパスの正規化を省きます。
            foreach (string path in Directory.EnumerateFiles(LongPathFileSystem.ToExtendedPath(directory)))
            {
                names.Add(Path.GetFileName(path));
            }
            // 途中でフォルダが消えても列挙は例外なく終わるため、消える前の名前を残さないよう確認します。
            return names.Count == 0 || LongPathFileSystem.DirectoryExists(directory) ? names : [];
        }
        catch (DirectoryNotFoundException) { return []; }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            // 列挙できなくても名前を指定すれば確認できる場合があるため、部分的な一覧を不在の根拠にしません。
            return null;
        }
    }
}
