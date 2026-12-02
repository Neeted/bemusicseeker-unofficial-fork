using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BeMusicSeeker.Properties;
using SevenZipExtractor;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>導入とメタデータ取込みに共通の、安全性検査と一括展開を行います。</summary>
internal static class SevenZipArchiveExtractor
{
    private const string NativeArchitectureDirectoryName = "x64";

    /// <summary>確定済みの読取り素材配下から同梱のx64展開ライブラリを解決し、未配置なら処理を失敗させます。</summary>
    public static string ResolveBundledSevenZipLibraryPath()
    {
        string bundledLibraryPath = Path.Combine(ApplicationPathPolicy.Current.AssetsDirectory, "libs", NativeArchitectureDirectoryName, "7z.dll");
        if (File.Exists(bundledLibraryPath))
        {
            return bundledLibraryPath;
        }

        throw new FileNotFoundException(Resources.Warn_ArchiveBundledSevenZipMissingDetail, bundledLibraryPath);
    }

    /// <summary>借用元を消費せず同梱ライブラリで展開し、日時復元用のエントリ情報を返します。収集検査では入力自体を拒否した場合だけnullを返します。</summary>
    public static List<ArchiveEntryMetadata> ExtractArchiveEntries(string archivePath, string extractedTempDirectoryPath)
        => ExtractArchiveEntries(archivePath, () => extractedTempDirectoryPath, null);

    /// <summary>実ファイルを開き、借用入力では実効名からデコーダを選びます。同じ原本とデコーダの再利用時は展開先を作成しません。</summary>
    internal static List<ArchiveEntryMetadata> ExtractArchiveEntries(string archivePath, Func<string> getExtractionRoot, PlaylistCollectionArchiveInspection inspection)
    {
        try
        {
            return ExtractArchiveEntries(archivePath, ResolveBundledSevenZipLibraryPath(), getExtractionRoot, inspection);
        }
        catch (OutOfMemoryException exception)
        {
            Environment.FailFast("アーカイブ展開の準備中にメモリが不足しました。", exception);
            throw;
        }
    }

    /// <summary>指定ライブラリで借用元を検査済みの宛先へ一括展開し、同じ相対配置を日時復元へ返します。取得した入力Streamと書庫は通常の失敗でも解放します。</summary>
    /// <remarks>ファイル／ディレクトリ種別は同梱7zが返すEntry.IsFolderに従い、元書庫の属性を再解析して分類し直しません。
    /// 返らないコンストラクター内部のnative資源回収は依存の保証範囲に従います。捕捉したOOMは入力失敗として呼出元へ渡しません。</remarks>
    public static List<ArchiveEntryMetadata> ExtractArchiveEntries(string archivePath, string nativeLibraryPath, string extractedTempDirectoryPath)
        => ExtractArchiveEntries(archivePath, nativeLibraryPath, () => extractedTempDirectoryPath, null);

    private static List<ArchiveEntryMetadata> ExtractArchiveEntries(string archivePath, string nativeLibraryPath, Func<string> getExtractionRoot, PlaylistCollectionArchiveInspection inspection)
    {
        try
        {
            List<ArchiveEntryMetadata> archiveEntries = [];
            // native生成より先に入力を所有し、書庫生成・解放の失敗でも外側の通常解放へ進みます。
            using (FileStream source = File.OpenRead(archivePath))
            {
                SevenZipFormat? format = Path.GetExtension(inspection?.BorrowedFileName ?? archivePath).TrimStart('.').Trim().ToLowerInvariant() switch
                {
                    "zip" => SevenZipFormat.Zip,
                    "7z" => SevenZipFormat.SevenZip,
                    "lzh" => SevenZipFormat.Lzh,
                    // RAR/RAR5と未知拡張は従来どおり依存の署名判定へ渡します。
                    _ => null
                };
                // SevenZipExtractor 1.0.19は形式同定不能とnative Openの拒否を専用型・コードで区別しない。
                // 固定版のそれぞれの発行箇所と直接例外に限定し、初期化や展開・I/Oの故障は呼出元へ渡す。
                ArchiveFile archiveFile;
                try { archiveFile = new ArchiveFile(source, format, nativeLibraryPath); }
                catch (SevenZipException ex) when (inspection != null && format == null && ex.InnerException == null && ex.Message == "Unable to guess format automatically")
                { return null; }
                using (archiveFile)
                {
                    // 明示ZIPで開ける原本でもRAR名の署名判定は失敗し得る。依存が今回選んだ形式まで一致して初めて展開を省く。
                    if (inspection?.TryReuse(archiveFile.Format) == true) { return null; }
                    IList<Entry> entries;
                    try { entries = archiveFile.Entries; }
                    catch (SevenZipException ex) when (inspection != null && ex.InnerException == null && ex.Message == "Unable to open archive")
                    { return null; }
                    string extractedTempDirectoryPath = getExtractionRoot();
                    string rejected = ResolveArchiveDestinations(entries, extractedTempDirectoryPath, out Dictionary<Entry, string> destinations);
                    if (rejected == null)
                    {
                        archiveFile.Extract(entry =>
                        {
                            string destination = destinations[entry];
                            // 既存の上書き禁止を保ち、検査済みの絶対宛先だけをnativeへ渡します。
                            return entry.IsFolder || !File.Exists(destination) ? destination : null;
                        }, null);
                        rejected = CheckExtractedReparsePoints(extractedTempDirectoryPath);
                    }
                    if (rejected != null)
                    {
                        if (inspection != null) { return null; }
                        throw new InvalidDataException(rejected);
                    }

                    foreach (Entry entry in entries ?? [])
                    {
                        archiveEntries.Add(new ArchiveEntryMetadata
                        {
                            FileName = Path.GetRelativePath(extractedTempDirectoryPath, destinations[entry]),
                            IsFolder = entry.IsFolder,
                            CreationTime = entry.CreationTime,
                            LastAccessTime = entry.LastAccessTime,
                            LastWriteTime = entry.LastWriteTime
                        });
                    }
                    if (inspection != null) { inspection.OpenedFormat = archiveFile.Format; }
                }
            }

            return archiveEntries;
        }
        catch (OutOfMemoryException exception)
        {
            Environment.FailFast("アーカイブ展開中にメモリが不足しました。", exception);
            throw;
        }
        catch (SevenZipException exception) when (exception.InnerException is OutOfMemoryException)
        {
            // 固定依存のnative初期化だけが直接内部例外として運ぶOOMを扱います。
            Environment.FailFast("アーカイブ展開ライブラリの初期化中にメモリが不足しました。", exception.InnerException);
            throw;
        }
    }

    private static string CheckExtractedReparsePoints(string extractedTempDirectoryPath)
    {
        if (!Directory.Exists(extractedTempDirectoryPath))
        {
            return null;
        }

        var directoriesToVisit = new Stack<string>();
        directoriesToVisit.Push(extractedTempDirectoryPath);
        while (directoriesToVisit.Count > 0)
        {
            string directoryPath = directoriesToVisit.Pop();
            foreach (FileSystemInfo entry in new DirectoryInfo(directoryPath).EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return "Archive extraction produced a reparse point: " + entry.FullName;
                }

                if (entry is DirectoryInfo)
                {
                    directoriesToVisit.Push(entry.FullName);
                }
            }
        }
        return null;
    }

    private static string ResolveArchiveDestinations(IEnumerable<Entry> entries, string extractedTempDirectoryPath, out Dictionary<Entry, string> destinations)
    {
        if (string.IsNullOrWhiteSpace(extractedTempDirectoryPath))
        {
            throw new ArgumentException("An archive extraction directory is required.", nameof(extractedTempDirectoryPath));
        }

        string extractionRoot = Path.GetFullPath(extractedTempDirectoryPath);
        destinations = [];
        foreach (Entry entry in entries ?? [])
        {
            string entryName = entry?.FileName;
            if (string.IsNullOrWhiteSpace(entryName))
            {
                return "Archive contains an entry without a name.";
            }

            string normalizedEntryName = entryName.Replace('\\', '/');
            string[] segments = normalizedEntryName.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (Path.IsPathRooted(entryName)
                || normalizedEntryName.StartsWith("/", StringComparison.Ordinal)
                || normalizedEntryName.Contains(':', StringComparison.Ordinal)
                || segments.Any(IsWindowsPathTraversalOrAmbiguousSegment))
            {
                return "Archive entry escapes the extraction directory: " + entryName;
            }

            string fullEntryPath = Path.GetFullPath(Path.Combine(extractionRoot, normalizedEntryName.Replace('/', Path.DirectorySeparatorChar)));
            string relativePath = Path.GetRelativePath(extractionRoot, fullEntryPath);
            // 現在位置を解決しても種別は変えず、展開ルートへのファイル書込みを拒否します。
            if (Path.IsPathRooted(relativePath)
                || relativePath == ".."
                || relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || (relativePath == "." && !entry.IsFolder))
            {
                return "Archive entry escapes the extraction directory: " + entryName;
            }
            destinations.Add(entry, fullEntryPath);
        }
        return null;
    }

    private static bool IsWindowsPathTraversalOrAmbiguousSegment(string segment)
    {
        if (segment == ".")
        {
            return false;
        }
        string windowsStableSegment = segment.TrimEnd(' ', '.');
        return !string.Equals(segment, windowsStableSegment, StringComparison.Ordinal)
            || string.Equals(windowsStableSegment, ".", StringComparison.Ordinal)
            || string.Equals(windowsStableSegment, "..", StringComparison.Ordinal);
    }
}
