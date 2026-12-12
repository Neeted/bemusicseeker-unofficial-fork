using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.Utils;
using Ribbit.Logging;

namespace BeMusicSeeker.ViewModels;

/// <summary>一時試聴の相対配置を作り、所有したファイルと空ディレクトリだけを回収します。既存素材と借用ディレクトリは所有しません。</summary>
internal sealed class temporarilyCopyFiles : IDisposable
{
    private readonly int sleep;
    private readonly Action<string, Stream> transfer;
    private readonly Dictionary<string, (string Path, HashSet<string> CaseVariants)> ownedFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> createdDirectories = [];
    private int disposed;
    private readonly List<Exception> cleanupFailures = [];

    /// <summary>回収終端後、所有した一時物を回収できなかったかを返します。詳細はログに残し、操作所有者が一度だけ通知します。</summary>
    internal bool HasCleanupFailure { get { lock (cleanupFailures) { return cleanupFailures.Count != 0; } } }

    /// <summary>回収終端後の独立した元原因を返します。開始入力不良と併存する場合に呼出元が停止を判断します。</summary>
    internal Exception CleanupFailure
    {
        get
        {
            lock (cleanupFailures)
            {
                return cleanupFailures.Count switch
                {
                    0 => null,
                    1 => cleanupFailures[0],
                    _ => new AggregateException(cleanupFailures)
                };
            }
        }
    }

    /// <summary>コピー前に回収の所有者を作成します。コピー失敗時にも呼出元が回収結果を参照できます。</summary>
    /// <param name="wait">開始境界後に回収まで保持する既存の時間（ミリ秒）。</param>
    /// <param name="transfer">転送だけを置き換える境界。所有・公開・回収は常にこの所有者が実行します。</param>
    internal temporarilyCopyFiles(int wait = 0, Action<string, Stream> transfer = null)
    {
        sleep = Math.Max(0, wait);
        this.transfer = transfer ?? TransferFile;
    }

    /// <summary>開始境界後の既存保持時間を待ち、所有物の回収を一回行います。回収できない一時物は元原因とpathを診断し、他の回収を続けます。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) { return; }
        if (sleep > 0) { Thread.Sleep(sleep); }
        EnumerateOwnedFiles().AsParallel().ForAll(dstFile =>
        {
            try
            {
                if (LongPathFileSystem.FileExists(dstFile)) { LongPathFileSystem.DeleteFile(dstFile); }
            }
            catch (Exception exception)
            {
                RecordCleanupFailure(exception, dstFile);
            }
        });
        // コピー完了とファイル回収の後、子から親へ空の所有ディレクトリだけを除去します。
        // 一時配置へ第三者が追加したファイルは再帰削除で巻き込みません。
        foreach (string directory in createdDirectories.OrderByDescending(path => path.Length))
        {
            try
            {
                if (LongPathFileSystem.DirectoryExists(directory)
                    && !LongPathFileSystem.EnumerateFileSystemEntries(directory).Any())
                {
                    LongPathFileSystem.DeleteDirectory(directory, recursive: false);
                }
            }
            catch (Exception exception) { RecordCleanupFailure(exception, directory); }
        }
    }

    private void RecordCleanupFailure(Exception failure, string path)
    {
        lock (cleanupFailures) { cleanupFailures.Add(failure); }
        try { NLogWrapper.FileLogger?.Warn(failure, "temporary_preview_cleanup_failed path=" + path); }
        catch { /* 任意の診断失敗で、残る回収や元のコピー・再生結果を変更しません。 */ }
    }

    /// <summary>入力元ルート内のファイルを相対配置のまま並列コピーします。必ずusing内で呼び、成功分の所有物を失敗時も回収します。</summary>
    /// <param name="srcFiles">パッケージ内の対応譜面・音源・画像のファイル。</param>
    /// <param name="sourceRoot">相対配置の基準となるパッケージルート。</param>
    /// <param name="dstDir">既存の試聴先ディレクトリ。</param>
    /// <param name="parallelDegree">このコピーだけの並列度。省略時は既存のPLINQ既定を使い、所有者に設定を残しません。</param>
    /// <exception cref="ObjectDisposedException">既に回収を終えた場合。</exception>
    internal void CopyFiles(IEnumerable<string> srcFiles, string sourceRoot, string dstDir, int? parallelDegree = null)
    {
        if (Volatile.Read(ref disposed) != 0) { throw new ObjectDisposedException(nameof(temporarilyCopyFiles)); }
        ArgumentNullException.ThrowIfNull(srcFiles);
        ArgumentNullException.ThrowIfNull(sourceRoot);
        ArgumentNullException.ThrowIfNull(dstDir);
        string[] sources = srcFiles.ToArray();
        if (!sources.All(LongPathFileSystem.FileExists)) { throw new ArgumentException(nameof(srcFiles)); }
        if (!LongPathFileSystem.DirectoryExists(dstDir)) { throw new DirectoryNotFoundException(dstDir); }
        dstDir = LongPathFileSystem.NormalizePathForStorage(dstDir);
        var copies = new List<(string Source, string Destination)>();
        foreach (string source in sources)
        {
            string relative = Path.GetRelativePath(sourceRoot, source);
            if (Path.IsPathRooted(relative) || relative == ".."
                || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException(nameof(srcFiles));
            }
            string destination = Path.Combine(dstDir, relative);
            if (LongPathFileSystem.EntryExists(destination)) { continue; }
            EnsureDestinationDirectory(Path.GetDirectoryName(destination));
            copies.Add((source, destination));
        }
        ParallelQuery<(string Source, string Destination)> query = copies.AsParallel();
        if (parallelDegree.HasValue) { query = query.WithDegreeOfParallelism(parallelDegree.Value); }
        query.ForAll(copy =>
        {
            string staging = Path.Combine(Path.GetDirectoryName(copy.Destination), ".preview-" + Guid.NewGuid().ToString("N") + ".tmp");
            using (FileStream output = LongPathFileSystem.Open(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                // 作成直後から所有し、転送途中の失敗もDisposeで回収します。
                lock (ownedFiles) { RecordOwnedFile(staging); }
                transfer(copy.Source, output);
            }
            LongPathFileSystem.MoveFile(staging, copy.Destination, overwrite: false);
            lock (ownedFiles)
            {
                ownedFiles.Remove(staging);
                RecordOwnedFile(copy.Destination);
            }
        });
    }

    /// <summary>コピー合流後の所有記録を使って、回収後もBGAの素材を解決できるようにします。</summary>
    /// <param name="playbackPath">一時配置先で実際に再生する譜面です。</param>
    /// <param name="sourceRoot">コピーに使った入力元ルートです。</param>
    /// <param name="destinationRoot">コピーに使った配置先ルートです。</param>
    /// <param name="directoryPackage">フォルダパッケージから試聴する場合は真です。</param>
    /// <remarks>成功したコピーの直後に呼び、以後は同じ所有者で追加のコピーを行いません。</remarks>
    internal PlaybackBgaResources CreateBgaResources(string playbackPath, string sourceRoot, string destinationRoot, bool directoryPackage)
    {
        if (!directoryPackage) { return new(playbackPath); }
        Dictionary<string, (string Path, HashSet<string> CaseVariants)> files = ownedFiles;
        return new(playbackPath, sourceRoot, destinationRoot, path => FindOwnedFile(files, path));
    }

    private void RecordOwnedFile(string path)
    {
        if (ownedFiles.TryAdd(path, (path, null))) { return; }
        (string Path, HashSet<string> CaseVariants) group = ownedFiles[path];
        if (string.Equals(path, group.Path, StringComparison.Ordinal)) { return; }

        // 大小文字を無視したキーは候補探索にだけ使い、回収する実パスは区別して保持します。
        group.CaseVariants ??= new(StringComparer.Ordinal);
        group.CaseVariants.Add(path);
        ownedFiles[path] = group;
    }

    private IEnumerable<string> EnumerateOwnedFiles()
    {
        foreach ((string Path, HashSet<string> CaseVariants) group in ownedFiles.Values)
        {
            yield return group.Path;
            if (group.CaseVariants == null) { continue; }
            foreach (string variant in group.CaseVariants) { yield return variant; }
        }
    }

    private static string FindOwnedFile(IReadOnlyDictionary<string, (string Path, HashSet<string> CaseVariants)> files, string path)
    {
        if (!files.TryGetValue(path, out (string Path, HashSet<string> CaseVariants) group)) { return null; }
        if (string.Equals(path, group.Path, StringComparison.Ordinal) || group.CaseVariants?.Contains(path) == true) { return path; }
        if (LongPathFileSystem.HasMatchingPathCasing(path, group.Path)) { return group.Path; }
        return group.CaseVariants?.FirstOrDefault(candidate => LongPathFileSystem.HasMatchingPathCasing(path, candidate));
    }

    private static void TransferFile(string source, Stream output)
    {
        using FileStream input = LongPathFileSystem.Open(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        input.CopyTo(output);
    }

    private void EnsureDestinationDirectory(string directory)
    {
        var missing = new Stack<string>();
        while (!string.IsNullOrWhiteSpace(directory) && !LongPathFileSystem.DirectoryExists(directory))
        {
            missing.Push(directory);
            directory = Path.GetDirectoryName(directory);
        }
        while (missing.TryPop(out string path))
        {
            LongPathFileSystem.CreateDirectory(path);
            createdDirectories.Add(path);
        }
    }
}
