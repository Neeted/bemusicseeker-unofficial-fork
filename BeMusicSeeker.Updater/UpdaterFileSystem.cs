using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace BeMusicSeeker.Updater;

internal static class UpdaterFileSystem
{
    private const string ExtendedPathPrefix = @"\\?\";
    private const string ExtendedUncPathPrefix = @"\\?\UNC\";
    private const string UncPathPrefix = @"\\";

    public static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Path is required.");
        }
        return Path.GetFullPath(RemoveExtendedPathPrefix(path));
    }

    public static string ToExtendedPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Path is required.");
        }

        string normalized = Path.GetFullPath(RemoveExtendedPathPrefix(path));
        if (normalized.StartsWith(UncPathPrefix, StringComparison.Ordinal))
        {
            return ExtendedUncPathPrefix + normalized.Substring(UncPathPrefix.Length);
        }
        return ExtendedPathPrefix + normalized;
    }

    public static bool FileExists(string path)
    {
        return !string.IsNullOrWhiteSpace(path) && File.Exists(ToExtendedPath(path));
    }

    public static bool DirectoryExists(string path)
    {
        return !string.IsNullOrWhiteSpace(path) && Directory.Exists(ToExtendedPath(path));
    }

    public static bool EntryExists(string path)
    {
        return FileExists(path) || DirectoryExists(path);
    }

    public static FileStream OpenRead(string path)
    {
        return new FileStream(ToExtendedPath(path), FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    /// <summary>再試行なしで開きます。排他権の取得や決定マーカーの読取りなど、一回で判定する対象に使います。</summary>
    public static FileStream Open(string path, FileMode mode, FileAccess access, FileShare share)
    {
        return new FileStream(ToExtendedPath(path), mode, access, share);
    }

    /// <summary>書込み用に開きます。一時的なファイル競合は<see cref="UpdaterFileRetry"/>の期限まで待ってやり直します。</summary>
    public static FileStream OpenForWrite(string path, FileMode mode, FileShare share)
    {
        return UpdaterFileRetry.Run(
            UpdaterRetryScope.Common,
            () => new FileStream(ToExtendedPath(path), mode, FileAccess.Write, share));
    }

    public static void CreateDirectory(string path)
    {
        Directory.CreateDirectory(ToExtendedPath(path));
    }

    /// <summary>コピー先の作成（書込み用のオープン）だけを再試行します。コピー元の読取りは再試行しません。
    /// 一時的なファイル競合（共有違反・ロック違反・アクセス拒否など）は、<see cref="UpdaterFileRetry"/>が期限まで待って同じ操作をやり直します。期限後は最後の例外をそのまま送出します。</summary>
    public static void CopyFile(string sourcePath, string destinationPath, bool overwrite)
    {
        using FileStream source = new(ToExtendedPath(sourcePath), FileMode.Open, FileAccess.Read, FileShare.Read);
        using FileStream destination = OpenForWrite(
            destinationPath,
            overwrite ? FileMode.Create : FileMode.CreateNew,
            FileShare.None);
        source.CopyTo(destination);
        destination.Flush(flushToDisk: true);
    }

    /// <summary>ファイルを移動します。
    /// 一時的なファイル競合（共有違反・ロック違反・アクセス拒否など）は、<see cref="UpdaterFileRetry"/>が期限まで待って同じ操作をやり直します。期限後は最後の例外をそのまま送出します。</summary>
    public static void MoveFile(string sourcePath, string destinationPath)
    {
        UpdaterFileRetry.Run(
            UpdaterRetryScope.Common,
            () => File.Move(ToExtendedPath(sourcePath), ToExtendedPath(destinationPath)));
    }

    /// <summary>ファイルを移動し、必要なら上書きします。
    /// 一時的なファイル競合（共有違反・ロック違反・アクセス拒否など）は、<see cref="UpdaterFileRetry"/>が期限まで待って同じ操作をやり直します。期限後は最後の例外をそのまま送出します。</summary>
    public static void MoveFile(string sourcePath, string destinationPath, bool overwrite)
    {
        UpdaterFileRetry.Run(
            UpdaterRetryScope.Common,
            () => File.Move(ToExtendedPath(sourcePath), ToExtendedPath(destinationPath), overwrite));
    }

    /// <summary>ファイルを置換して完了を永続化します。やり直しごとに置換先の有無を確認し、置換先がなければ移動として行います（置換元を移動できない失敗の後の状態に対応するため）。
    /// 一時的なファイル競合（共有違反・ロック違反・アクセス拒否など）は、<see cref="UpdaterFileRetry"/>が期限まで待って同じ操作をやり直します。期限後は最後の例外をそのまま送出します。</summary>
    public static void ReplaceFile(string sourcePath, string destinationPath)
    {
        // 置換先を削除できない失敗（1175）では置換先が残り、置換元を移動できない失敗（1176）では
        // 置換先が消えて置換元が元の名前で残ります。やり直しごとに置換先の有無を確認し、後者は移動として完了させます。
        UpdaterFileRetry.Run(
            UpdaterRetryScope.FileReplace,
            () =>
            {
                if (File.Exists(ToExtendedPath(destinationPath)))
                {
                    File.Replace(ToExtendedPath(sourcePath), ToExtendedPath(destinationPath), destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(ToExtendedPath(sourcePath), ToExtendedPath(destinationPath));
                }
            });
        FlushFile(destinationPath);
    }

    /// <summary>書込み用に開いてディスクへ書き出します。
    /// 一時的なファイル競合（共有違反・ロック違反・アクセス拒否など）は、<see cref="UpdaterFileRetry"/>が期限まで待って同じ操作をやり直します。期限後は最後の例外をそのまま送出します。</summary>
    public static void FlushFile(string path)
    {
        using FileStream stream = UpdaterFileRetry.Run(
            UpdaterRetryScope.Common,
            () => new FileStream(ToExtendedPath(path), FileMode.Open, FileAccess.ReadWrite, FileShare.Read));
        stream.Flush(flushToDisk: true);
    }

    /// <summary>ディレクトリを移動します。
    /// 一時的なファイル競合（共有違反・ロック違反・アクセス拒否など）は、<see cref="UpdaterFileRetry"/>が期限まで待って同じ操作をやり直します。期限後は最後の例外をそのまま送出します。</summary>
    public static void MoveDirectory(string sourcePath, string destinationPath)
    {
        UpdaterFileRetry.Run(
            UpdaterRetryScope.Common,
            () => Directory.Move(ToExtendedPath(sourcePath), ToExtendedPath(destinationPath)));
    }

    /// <summary>ファイルを削除します。
    /// 一時的なファイル競合（共有違反・ロック違反・アクセス拒否など）は、<see cref="UpdaterFileRetry"/>が期限まで待って同じ操作をやり直します。期限後は最後の例外をそのまま送出します。</summary>
    public static void DeleteFile(string path)
    {
        UpdaterFileRetry.Run(UpdaterRetryScope.Common, () => File.Delete(ToExtendedPath(path)));
    }

    /// <summary>ディレクトリを削除します。空でない失敗（145）も再試行の対象です。
    /// 一時的なファイル競合（共有違反・ロック違反・アクセス拒否など）は、<see cref="UpdaterFileRetry"/>が期限まで待って同じ操作をやり直します。期限後は最後の例外をそのまま送出します。</summary>
    public static void DeleteDirectory(string path, bool recursive)
    {
        UpdaterFileRetry.Run(
            UpdaterRetryScope.DirectoryDelete,
            () => Directory.Delete(ToExtendedPath(path), recursive));
    }

    public static FileAttributes GetAttributes(string path)
    {
        return File.GetAttributes(ToExtendedPath(path));
    }

    public static IEnumerable<string> EnumerateFiles(string path, string searchPattern, SearchOption searchOption)
    {
        return Directory.EnumerateFiles(ToExtendedPath(path), searchPattern, searchOption)
            .Select(RemoveExtendedPathPrefix);
    }

    public static IEnumerable<string> EnumerateDirectories(string path, string searchPattern, SearchOption searchOption)
    {
        return Directory.EnumerateDirectories(ToExtendedPath(path), searchPattern, searchOption)
            .Select(RemoveExtendedPathPrefix);
    }

    public static IEnumerable<string> EnumerateFileSystemEntries(string path)
    {
        return Directory.EnumerateFileSystemEntries(ToExtendedPath(path))
            .Select(RemoveExtendedPathPrefix);
    }

    public static string[] ReadAllLines(string path)
    {
        using FileStream stream = OpenRead(path);
        using var reader = new StreamReader(stream);
        var lines = new List<string>();
        string line;
        while ((line = reader.ReadLine()) != null)
        {
            lines.Add(line);
        }
        return [.. lines];
    }

    public static void WriteAllLines(string path, IEnumerable<string> lines)
    {
        using FileStream stream = OpenForWrite(path, FileMode.Create, FileShare.None);
        using var writer = new StreamWriter(stream);
        foreach (string line in lines ?? [])
        {
            writer.WriteLine(line);
        }
        writer.Flush();
        stream.Flush(flushToDisk: true);
    }

    private static string RemoveExtendedPathPrefix(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return path;
        }
        if (path.StartsWith(ExtendedUncPathPrefix, StringComparison.Ordinal))
        {
            return UncPathPrefix + path.Substring(ExtendedUncPathPrefix.Length);
        }
        return path.StartsWith(ExtendedPathPrefix, StringComparison.Ordinal)
            ? path.Substring(ExtendedPathPrefix.Length)
            : path;
    }
}
