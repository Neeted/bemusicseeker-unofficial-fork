using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using Ribbit.Logging;
using SevenZipExtractor;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>書庫入力自体を拒否し、ローカルI/Oの故障と区別して導入入口へ理由を伝えます。</summary>
internal sealed class ArchiveInputRejectedException(PlaylistCollectionEmptyReason reason, string entryName = null)
    : Exception(entryName == null ? reason.ToString() : reason + ": " + entryName)
{
    /// <summary>配布物の検査結果へ渡す理由です。</summary>
    internal PlaylistCollectionEmptyReason Reason { get; } = reason;

    /// <summary>通常導入の警告で対象を識別するエントリ名です。</summary>
    internal string EntryName { get; } = entryName;
}

/// <summary>展開先で確認した容量不足を、原因の配布物とともに収集側で診断するための入出力故障です。</summary>
internal sealed class ArchiveInsufficientSpaceException(UInt128 requiredBytes, ulong availableBytes)
    : IOException(Resources.Warn_ArchiveExtractionDiskSpaceInsufficientDetail)
{
    /// <summary>展開前は新規ファイルの宣言サイズの合計、短い出力の検査時はその不足分です。</summary>
    internal UInt128 RequiredBytes { get; } = requiredBytes;

    /// <summary>不足を判定した時点で利用者が書き込めるバイト数です。</summary>
    internal ulong AvailableBytes { get; } = availableBytes;
}

/// <summary>導入とメタデータ取込みに共通の、安全性検査と一括展開を行います。</summary>
internal static class SevenZipArchiveExtractor
{
    private const string NativeArchitectureDirectoryName = "x64";
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private static readonly char[] invalidFileNameChars = Path.GetInvalidFileNameChars();
    private static readonly Regex reservedDeviceName = new(@"^(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[1-9¹²³]|LPT[1-9¹²³]) *(?:\.|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Windowsの導入先で使用できる一つの名前の最大UTF-16コード単位数です。</summary>
    internal const int MaximumWindowsFileNameLength = 255;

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

    /// <summary>導入の日時要件を課さず、同梱ライブラリで借用元を展開します。</summary>
    public static List<ArchiveEntryMetadata> ExtractArchiveEntries(string archivePath, string extractedTempDirectoryPath)
        => ExtractArchiveEntriesWithBundledLibrary(archivePath, () => extractedTempDirectoryPath, null, requireLastWriteTime: false);

    /// <summary>導入用に展開し、ファイルの更新日時を要求します。借用入力は実効名からデコーダを選び、検査済みの原本を再利用する場合はnullを返します。</summary>
    /// <remarks>書庫内で同じ宛先にファイルとディレクトリが必要な場合は、内容を書き出す前に入力を拒否します。</remarks>
    /// <param name="archivePath">借用する書庫の実パスです。</param>
    /// <param name="getExtractionRoot">展開する場合に宛先を取得します。</param>
    /// <param name="inspection">収集で同じ原本を再利用する条件です。</param>
    /// <param name="getAvailableBytes">書込みに使える空きを取得します。省略時はWindowsに照会し、照会失敗のWin32Exceptionは容量不明として扱います。</param>
    internal static List<ArchiveEntryMetadata> ExtractArchiveEntriesForInstall(string archivePath, Func<string> getExtractionRoot,
        PlaylistCollectionArchiveInspection inspection, Func<string, ulong> getAvailableBytes = null)
        => ExtractArchiveEntriesWithBundledLibrary(archivePath, getExtractionRoot, inspection, requireLastWriteTime: true, getAvailableBytes);

    private static List<ArchiveEntryMetadata> ExtractArchiveEntriesWithBundledLibrary(string archivePath, Func<string> getExtractionRoot,
        PlaylistCollectionArchiveInspection inspection, bool requireLastWriteTime, Func<string, ulong> getAvailableBytes = null)
    {
        try
        {
            return ExtractArchiveEntries(archivePath, ResolveBundledSevenZipLibraryPath(), getExtractionRoot, inspection, requireLastWriteTime,
                getAvailableBytes);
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
        => ExtractArchiveEntries(archivePath, nativeLibraryPath, () => extractedTempDirectoryPath, null, requireLastWriteTime: false);

    private static List<ArchiveEntryMetadata> ExtractArchiveEntries(string archivePath, string nativeLibraryPath, Func<string> getExtractionRoot,
        PlaylistCollectionArchiveInspection inspection, bool requireLastWriteTime, Func<string, ulong> getAvailableBytes = null)
    {
        try
        {
            getAvailableBytes ??= GetAvailableBytes;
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
                { throw new ArchiveInputRejectedException(PlaylistCollectionEmptyReason.UnknownArchiveFormat); }
                using (archiveFile)
                {
                    // 明示ZIPで開ける原本でもRAR名の署名判定は失敗し得る。依存が今回選んだ形式まで一致して初めて展開を省く。
                    if (inspection != null)
                    {
                        if (inspection.TryReuse(archiveFile.Format)) { return null; }
                        inspection.ArchiveFormat = archiveFile.Format;
                    }
                    IList<Entry> entries;
                    try { entries = archiveFile.Entries; }
                    catch (SevenZipException ex) when (inspection != null && ex.InnerException == null && ex.Message == "Unable to open archive")
                    { throw new ArchiveInputRejectedException(PlaylistCollectionEmptyReason.UnreadableArchive); }
                    if (inspection != null) { inspection.EntriesOpened = true; }
                    foreach (Entry entry in entries)
                    {
                        if (entry.IsEncrypted)
                        { throw new ArchiveInputRejectedException(PlaylistCollectionEmptyReason.EncryptedArchiveEntry, entry.FileName); }
                        if (requireLastWriteTime && !entry.IsFolder && entry.LastWriteTime == DateTime.MinValue)
                        { throw new ArchiveInputRejectedException(PlaylistCollectionEmptyReason.MissingArchiveLastWriteTime, entry.FileName); }
                    }
                    string extractedTempDirectoryPath = getExtractionRoot();
                    Dictionary<Entry, string> destinations = ResolveArchiveDestinations(entries, extractedTempDirectoryPath, out UInt128 requiredBytes);
                    bool reportedSpaceQueryFailure = false;
                    if (requiredBytes > 0)
                    { CheckAvailableSpace(extractedTempDirectoryPath, requiredBytes, getAvailableBytes, ref reportedSpaceQueryFailure); }

                    var filesSelectedForExtraction = new HashSet<Entry>();
                    archiveFile.Extract(entry =>
                    {
                        string destination = destinations[entry];
                        // 既存の上書き禁止を保ち、検査済みの絶対宛先だけをnativeへ渡します。
                        if (!entry.IsFolder)
                        {
                            if (File.Exists(destination)) { return null; }
                            filesSelectedForExtraction.Add(entry);
                        }
                        return destination;
                    }, null);
                    CheckExtractedReparsePoints(extractedTempDirectoryPath);

                    foreach (Entry entry in entries)
                    {
                        string destination = destinations[entry];
                        if (!entry.IsFolder)
                        {
                            // 消失・アクセス拒否は全ファイルで検出し、実長は内容を書き込んだエントリの宣言と照合します。
                            ulong actualSize = (ulong)LongPathFileSystem.GetFileMetadata(destination).Length;
                            if (actualSize != entry.Size && filesSelectedForExtraction.Contains(entry))
                            {
                                // 同梱ライブラリが展開中の書込み故障を返さず、途中のファイルが残る場合があります。
                                if (actualSize < entry.Size)
                                { CheckAvailableSpace(Path.GetDirectoryName(destination), entry.Size - actualSize, getAvailableBytes, ref reportedSpaceQueryFailure); }
                                throw new ArchiveInputRejectedException(PlaylistCollectionEmptyReason.ArchiveEntrySizeMismatch, entry.FileName);
                            }
                        }
                        archiveEntries.Add(new ArchiveEntryMetadata
                        {
                            FileName = Path.GetRelativePath(extractedTempDirectoryPath, destination),
                            IsFolder = entry.IsFolder,
                            CreationTime = entry.CreationTime,
                            LastAccessTime = entry.LastAccessTime,
                            LastWriteTime = entry.LastWriteTime
                        });
                    }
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
        catch (ArchiveInputRejectedException rejection) when (!requireLastWriteTime)
        {
            throw new InvalidDataException(rejection.Message, rejection);
        }
    }

    private static void CheckAvailableSpace(string directory, UInt128 requiredBytes, Func<string, ulong> getAvailableBytes, ref bool reportedFailure)
    {
        ulong availableBytes;
        try { availableBytes = getAvailableBytes(directory); }
        catch (Win32Exception failure)
        {
            if (!reportedFailure)
            {
                reportedFailure = true;
                try { NLogWrapper.FileLogger?.Warn("archive_space_query_failed error_code=" + failure.NativeErrorCode); }
                catch (Exception logFailure) when (logFailure is not OutOfMemoryException) { }
            }
            return;
        }
        if (requiredBytes > availableBytes) { throw new ArchiveInsufficientSpaceException(requiredBytes, availableBytes); }
    }

    private static ulong GetAvailableBytes(string directoryPath)
    {
        string directory = Path.GetFullPath(directoryPath);
        while (true)
        {
            // UNCの共有ルートには末尾の区切りが必要です。ユーザーのクォータを反映した空きを受け取ります。
            string extendedPath = LongPathFileSystem.ToExtendedPath(directory);
            if (!Path.EndsInDirectorySeparator(extendedPath)) { extendedPath += Path.DirectorySeparatorChar; }
            if (GetDiskFreeSpaceEx(extendedPath, out ulong availableBytes, IntPtr.Zero, IntPtr.Zero)) { return availableBytes; }

            int errorCode = Marshal.GetLastWin32Error();
            // 展開先がまだ無い場合は、作成せずに同じボリューム上の直近の既存親を照会します。
            string parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(directory));
            if (parent == null || errorCode is not (ErrorFileNotFound or ErrorPathNotFound))
            {
                throw new Win32Exception(errorCode);
            }
            directory = parent;
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(string directoryPath, out ulong availableBytes, IntPtr totalBytes, IntPtr totalFreeBytes);

    private static void CheckExtractedReparsePoints(string extractedTempDirectoryPath)
    {
        if (!Directory.Exists(extractedTempDirectoryPath))
        {
            return;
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
                    throw new ArchiveInputRejectedException(PlaylistCollectionEmptyReason.UnsafeArchivePath,
                        Path.GetRelativePath(extractedTempDirectoryPath, entry.FullName));
                }

                if (entry is DirectoryInfo)
                {
                    directoriesToVisit.Push(entry.FullName);
                }
            }
        }
    }

    private static Dictionary<Entry, string> ResolveArchiveDestinations(IEnumerable<Entry> entries, string extractedTempDirectoryPath,
        out UInt128 requiredBytes)
    {
        if (string.IsNullOrWhiteSpace(extractedTempDirectoryPath))
        {
            throw new ArgumentException("An archive extraction directory is required.", nameof(extractedTempDirectoryPath));
        }

        string extractionRoot = Path.GetFullPath(extractedTempDirectoryPath);
        var destinations = new Dictionary<Entry, string>();
        var directoryByPath = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        requiredBytes = 0;
        foreach (Entry entry in entries)
        {
            string entryName = entry?.FileName;
            if (string.IsNullOrWhiteSpace(entryName))
            {
                throw new ArchiveInputRejectedException(PlaylistCollectionEmptyReason.InvalidArchiveEntryName);
            }

            string normalizedEntryName = entryName.Replace('\\', '/');
            string[] segments = normalizedEntryName.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (Path.IsPathRooted(entryName)
                || normalizedEntryName.StartsWith("/", StringComparison.Ordinal)
                || normalizedEntryName.Contains(':', StringComparison.Ordinal)
                || segments.Any(IsWindowsPathTraversalOrAmbiguousSegment))
            {
                throw new ArchiveInputRejectedException(PlaylistCollectionEmptyReason.UnsafeArchivePath, entryName);
            }

            if (segments.Any(segment => segment.Length > MaximumWindowsFileNameLength
                || segment.IndexOfAny(invalidFileNameChars) >= 0 || reservedDeviceName.IsMatch(segment)))
            {
                throw new ArchiveInputRejectedException(PlaylistCollectionEmptyReason.InvalidArchiveEntryName, entryName);
            }

            string fullEntryPath = Path.GetFullPath(Path.Combine(extractionRoot, normalizedEntryName.Replace('/', Path.DirectorySeparatorChar)));
            string relativePath = Path.GetRelativePath(extractionRoot, fullEntryPath);
            // 現在位置を解決しても種別は変えず、展開ルートへのファイル書込みを拒否します。
            if (Path.IsPathRooted(relativePath)
                || relativePath == ".."
                || relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || (relativePath == "." && !entry.IsFolder))
            {
                throw new ArchiveInputRejectedException(PlaylistCollectionEmptyReason.UnsafeArchivePath, entryName);
            }
            destinations.Add(entry, fullEntryPath);
            // 子の展開には全ての親ディレクトリが必要です。登録済みの親より上は検査済みです。
            string path = Path.TrimEndingDirectorySeparator(relativePath);
            bool isDirectory = entry.IsFolder;
            while (!string.IsNullOrEmpty(path))
            {
                if (!directoryByPath.TryAdd(path, isDirectory))
                {
                    if (directoryByPath[path] != isDirectory)
                    { throw new ArchiveInputRejectedException(PlaylistCollectionEmptyReason.ArchivePathTypeConflict, entryName); }
                    break;
                }
                if (!isDirectory && !File.Exists(fullEntryPath)) { requiredBytes += entry.Size; }
                path = Path.GetDirectoryName(path);
                isDirectory = true;
            }
        }
        return destinations;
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
