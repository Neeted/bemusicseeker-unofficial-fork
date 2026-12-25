using System.IO;
using System.Linq;

namespace BeMusicSeeker.Models.Utils;

/// <summary>
/// 登録ルートの配下を対象にするEverythingの検索式を作ります。
/// </summary>
/// <remarks>
/// ファイルの検索では、同名接頭辞の兄弟（<c>Songs2</c>）を含めないよう、パスの末尾へ区切りを付けます。
/// フォルダの検索ではルート自身も対象にするため付けません。
/// </remarks>
internal static class EverythingQueryBuilder
{
    /// <summary>指定した拡張子のファイルを探す式を作ります。</summary>
    internal static string BuildFilesQuery(string[] roots, string[] extensions, string[] excludedDirectories = null)
        => BuildAllFilesQuery(roots, excludedDirectories)
            + " <ext:" + string.Join(";", (extensions ?? []).Select(extension => extension.TrimStart('.'))) + ">";

    /// <summary>すべてのファイルを探す式を作ります。</summary>
    internal static string BuildAllFilesQuery(string[] roots, string[] excludedDirectories = null)
        => "file: " + BuildPaths(roots, trailingSeparator: true) + BuildExclusions(excludedDirectories, trailingSeparator: true);

    /// <summary>ルート自身を含むフォルダを探す式を作ります。</summary>
    internal static string BuildDirectoriesQuery(string[] roots, string[] excludedDirectories = null)
        => "folder: " + BuildPaths(roots, trailingSeparator: false) + BuildExclusions(excludedDirectories, trailingSeparator: false);

    private static string BuildExclusions(string[] directories, bool trailingSeparator)
    {
        string[] exclusions = [.. (directories ?? []).Where(path => !string.IsNullOrWhiteSpace(path))];
        return exclusions.Length == 0 ? string.Empty : " !" + BuildPaths(exclusions, trailingSeparator);
    }

    private static string BuildPaths(string[] directories, bool trailingSeparator)
        => "<" + string.Join("|", (directories ?? []).Select(path => "path:" + Quote(trailingSeparator
            ? WithTrailingSeparator(path)
            : WithoutTrailingSeparator(path)))) + ">";

    private static string WithTrailingSeparator(string path)
        => string.IsNullOrEmpty(path) || path[^1] is '\\' or '/' ? path ?? string.Empty : path + "\\";

    /// <summary>末尾の区切りを除きます。ドライブルートの <c>C:\</c> は区切りがパスの一部のため残します。</summary>
    private static string WithoutTrailingSeparator(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return string.Empty;
        }
        string trimmed = path.TrimEnd('\\', '/');
        string root = Path.GetPathRoot(path);
        return !string.IsNullOrEmpty(root) && trimmed.Length < root.Length ? root.TrimEnd('/') : trimmed;
    }

    private static string Quote(string path) => "\"" + path.Replace("\"", "\"\"") + "\"";
}
