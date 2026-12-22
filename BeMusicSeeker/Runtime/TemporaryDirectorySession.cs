#nullable enable
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.Runtime;

/// <summary>プロセスで確定した管理ルートと、確定がフォールバックだった場合の原因です。</summary>
/// <param name="ConfiguredFolder">利用者が指定したフォルダー。指定がなければ <see langword="null"/>。</param>
/// <param name="EffectiveRoot">セッションを作る親ディレクトリ（管理ルート）。</param>
/// <param name="Failure">指定フォルダーを使えず既定ルートへ戻した原因。フォールバックでなければ <see langword="null"/>。</param>
internal sealed record TemporaryDirectoryResolution(string? ConfiguredFolder, string EffectiveRoot, Exception? Failure)
{
    /// <summary>指定フォルダーを使えず既定ルートで確定したかを示します。</summary>
    internal bool IsFallback => Failure != null;
}

/// <summary>一つの所有者の一時領域と生存lease、起動時の管理ルートの確定、開始済み回収の終端を管理します。</summary>
/// <remarks>
/// 管理ルートはプロセスにつき1回だけ確定します。確定は、起動時の入口が受け取った指定フォルダー、またはなければ既定ルートで行い、
/// 確定後は取得のたびに再選択しません。確定と最初の取得は同じ排他の下で行い、確定が先でも取得が先でも同じ規則に従います。
/// </remarks>
internal sealed class TemporaryDirectorySession
{
    private const string MarkerFileName = ".bemusicseeker-temp-session";
    private const string MarkerContent = "BeMusicSeeker managed temporary session v2";
    private const string ManagedFolderName = "BeMusicSeeker";

    /// <summary>確定した管理ルートと、そこへ作る自セッションの組です。確定の成功時だけ一括で公開し、以後は変わりません。</summary>
    private sealed record ResolvedRoots(string DefaultRoot, string ManagedRoot, string Session);

    private readonly object syncRoot = new();
    private readonly string defaultRootPath;
    private readonly TaskCompletionSource<TemporaryDirectoryResolution> resolutionSource = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile ResolvedRoots? roots;
    private string? pendingConfiguredFolder;
    private Action<string, Exception>? startupLogWarning;
    private bool resolved;
    private FileStream? lease;
    private Task? startupTask;
    private Task? removeTask;
    private bool stopping;

    /// <summary>既定ルートを指定して新しい所有者を作ります。既存セッションには再接続せず、I/Oも例外もありません。</summary>
    /// <remarks>パスの正規化は確定時に行います。静的窓口の <see cref="Lazy{T}"/> が例外を記憶しないための制約です。</remarks>
    internal TemporaryDirectorySession(string defaultRootPath)
    {
        this.defaultRootPath = defaultRootPath;
    }

    /// <summary>管理ルートの確定結果です。起動時の確定または最初の取得（どちらか先）か、終了で完了します。</summary>
    internal Task<TemporaryDirectoryResolution> Resolution => resolutionSource.Task;

    /// <summary>指定用途の独立した領域を、作成印の書込みと排他保持の確立後に返します。I/O失敗は呼出し元へ伝播します。</summary>
    /// <param name="purpose">独立した管理子の用途。</param>
    /// <param name="validateLocation">既に確定したセッションで、子の最終パスを作成前に読み取り検査する場合だけ指定します。指定時は同名の子を再利用しません。</param>
    /// <remarks>検査はパスの読み取りだけを行い、別の所有者の状態や完了を待ちません。</remarks>
    internal string Get(string? purpose, Action<string>? validateLocation = null)
    {
        lock (syncRoot)
        {
            ObjectDisposedException.ThrowIf(stopping, this);
            ResolvedRoots resolvedRoots = roots ?? (validateLocation == null ? ResolveLocked()
                : throw new InvalidOperationException("The managed temporary root is not resolved."));
            string? path = null;
            if (validateLocation != null)
            {
                path = BuildChildPath();
                validateLocation(path);
            }
            lease ??= EstablishSession(resolvedRoots.Session);
            path ??= BuildChildPath();
            if (validateLocation == null) { Directory.CreateDirectory(path); }
            else { LongPathFileSystem.CreateNewDirectory(path); }
            return path;

            string BuildChildPath() => Path.Combine(resolvedRoots.Session, NormalizePurpose(purpose) + "-" + Path.GetRandomFileName());
        }
    }

    /// <summary>この所有者が割り当てたセッションと、その配下のパスかを判定します。管理ルートの確定前は待たずに偽を返します。</summary>
    internal bool IsManagedPath(string? path)
    {
        string? session = roots?.Session;
        if (session == null || string.IsNullOrWhiteSpace(path)) { return false; }
        try
        {
            string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            return string.Equals(fullPath, session, StringComparison.OrdinalIgnoreCase)
                || fullPath.StartsWith(session + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>所有するパスだけを削除します。通常の削除失敗は警告を通知し、falseを返します。</summary>
    internal bool TryDeleteManagedPath(string? path, Action<string>? logInfo = null, Action<string, Exception>? logWarning = null)
    {
        if (path == null || !IsManagedPath(path)) { return false; }
        if (!TryDeletePath(path, logWarning)) { return false; }
        logInfo?.Invoke("temp_cleanup deleted path=" + path);
        return true;
    }

    /// <summary>
    /// 起動時の入口です。指定フォルダーを受け取り、確定と、実効ルートと既定ルートの過去のセッションの回収を一つのバックグラウンド処理で開始します。
    /// </summary>
    /// <param name="configuredFolder">利用者が指定したフォルダー。空（空白のみを含む）なら既定ルートで確定します。</param>
    /// <param name="logInfo">回収の情報ログ。</param>
    /// <param name="logWarning">削除や確定の失敗を報告する処理。フォールバックの確定時にも1回呼びます。</param>
    /// <returns>確定と回収の実完了。入口より前に確定済みの場合は、その後の指定を適用せず回収だけを開始し、終了済みなら完了済みのTaskを返します。</returns>
    internal Task StartAsync(string? configuredFolder, Action<string>? logInfo = null, Action<string, Exception>? logWarning = null)
    {
        lock (syncRoot)
        {
            if (startupTask != null) { return startupTask; }
            if (stopping) { return Task.CompletedTask; }
            if (!resolved)
            {
                pendingConfiguredFolder = configuredFolder;
                startupLogWarning = logWarning;
            }
            return startupTask = Task.Run(() => RunStartup(logInfo, logWarning));
        }
    }

    /// <summary>取得を停止し、確定と開始済み回収の実完了、生存leaseの解放、自セッション削除の順に一度だけ終端します。</summary>
    internal Task RemoveAllAsync(Action<string, Exception>? logWarning = null)
    {
        lock (syncRoot)
        {
            if (removeTask != null) { return removeTask; }
            stopping = true;
            if (!resolved)
            {
                // 起動処理が確定を始める前の終了は確定と回収を飛ばし、結果を既定ルート・フォールバックなしで完了させる。
                try { _ = ResolveLocked(honorConfiguredFolder: false); }
                catch (Exception ex)
                {
                    resolved = true;
                    resolutionSource.TrySetException(ex);
                }
            }
            Task startup = startupTask ?? Task.CompletedTask;
            return removeTask = Task.Run(() => CompleteAsync(startup, logWarning));
        }
    }

    /// <summary>
    /// 指定フォルダーが設定画面の保存に使えるかを、起動時と同じセッション確立の使い捨て試行で確認します。失敗は例外で返します。
    /// </summary>
    /// <remarks>
    /// 試行が作ったセッションディレクトリは成功・失敗とも残しません。試行が作った管理ルートのフォルダーも、空であれば削除します。
    /// 試行の前から存在した管理ルートとその中身は変更せず、プロセスの現在のセッションにも触れません。
    /// </remarks>
    internal static void ProbeEstablishment(string configuredFolder)
    {
        string managedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(configuredFolder, ManagedFolderName)));
        bool managedRootExisted = Directory.Exists(managedRoot);
        string probeSession = Path.Combine(managedRoot, "session-" + Guid.NewGuid().ToString("N"));
        try
        {
            EstablishSession(probeSession).Dispose();
        }
        finally
        {
            TryDeleteDirectoryQuietly(probeSession);
            if (!managedRootExisted)
            {
                try { Directory.Delete(managedRoot, recursive: false); }
                catch (Exception) { /* 残っても次回の確立で再利用される空フォルダーであり、検査結果は変えない。 */ }
            }
        }
    }

    private void RunStartup(Action<string>? logInfo, Action<string, Exception>? logWarning)
    {
        ResolvedRoots resolvedRoots;
        try
        {
            lock (syncRoot)
            {
                if (stopping) { return; }
                resolvedRoots = roots ?? ResolveLocked();
            }
        }
        catch (Exception ex)
        {
            resolutionSource.TrySetException(ex);
            logWarning?.Invoke(defaultRootPath, ex);
            return;
        }

        CleanupStaleDirectories(resolvedRoots.ManagedRoot, logInfo, logWarning);
        if (!string.Equals(resolvedRoots.ManagedRoot, resolvedRoots.DefaultRoot, StringComparison.OrdinalIgnoreCase))
        {
            CleanupStaleDirectories(resolvedRoots.DefaultRoot, logInfo, logWarning);
        }
    }

    /// <summary>管理ルートを確定して返します。呼出し側が排他を保持します。指定フォルダーでの確立に失敗したら既定ルートで確定します。</summary>
    private ResolvedRoots ResolveLocked(bool honorConfiguredFolder = true)
    {
        string? configured = honorConfiguredFolder ? pendingConfiguredFolder?.Trim() : null;
        pendingConfiguredFolder = null;
        string defaultRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(defaultRootPath));

        if (string.IsNullOrEmpty(configured))
        {
            return Complete(AdoptDefault(defaultRoot), new TemporaryDirectoryResolution(null, defaultRoot, null));
        }

        Exception failure;
        try
        {
            if (!Path.IsPathFullyQualified(configured))
            {
                // カレントディレクトリ基準へ解決せず、確立も試さない。設定画面の拒否理由と同じ文言を原因に持つ。
                throw new ArgumentException(Properties.Resources.TempDirectory_error_not_absolute);
            }
            string managedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(configured, ManagedFolderName)));
            string session = Path.Combine(managedRoot, "session-" + Guid.NewGuid().ToString("N"));
            lease = EstablishSession(session);
            return Complete(new ResolvedRoots(defaultRoot, managedRoot, session), new TemporaryDirectoryResolution(configured, managedRoot, null));
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        try { startupLogWarning?.Invoke(configured, failure); }
        catch (Exception) { /* 診断ログの失敗でフォールバックを妨げない。 */ }
        return Complete(AdoptDefault(defaultRoot), new TemporaryDirectoryResolution(configured, defaultRoot, failure));
    }

    private static ResolvedRoots AdoptDefault(string defaultRoot)
        => new(defaultRoot, defaultRoot, Path.Combine(defaultRoot, "session-" + Guid.NewGuid().ToString("N")));

    private ResolvedRoots Complete(ResolvedRoots resolvedRoots, TemporaryDirectoryResolution result)
    {
        roots = resolvedRoots;
        resolved = true;
        resolutionSource.TrySetResult(result);
        return resolvedRoots;
    }

    private async Task CompleteAsync(Task startup, Action<string, Exception>? logWarning)
    {
        try { await startup.ConfigureAwait(false); }
        finally
        {
            lease?.Dispose();
            lease = null;
            if (roots is { } resolvedRoots) { TryDeletePath(resolvedRoots.Session, logWarning); }
        }
    }

    /// <summary>セッションディレクトリを作り、作成印を書いて排他保持したストリームを返します。失敗時は作りかけを残しません。</summary>
    private static FileStream EstablishSession(string session)
    {
        try
        {
            Directory.CreateDirectory(session);
            var marker = new FileStream(Path.Combine(session, MarkerFileName), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            try
            {
                marker.Write(Encoding.UTF8.GetBytes(MarkerContent));
                marker.Flush(flushToDisk: true);
                return marker;
            }
            catch
            {
                marker.Dispose();
                throw;
            }
        }
        catch
        {
            TryDeleteDirectoryQuietly(session);
            throw;
        }
    }

    private static void TryDeleteDirectoryQuietly(string path)
    {
        try
        {
            if (Directory.Exists(path)) { Directory.Delete(path, recursive: true); }
        }
        catch (Exception) { /* 作りかけの巻き戻しは補助であり、元の失敗を隠さない。 */ }
    }

    private void CleanupStaleDirectories(string root, Action<string>? logInfo, Action<string, Exception>? logWarning)
    {
        try
        {
            // Mutexは取得・解放を同じ同期workerで行い、所有者の生存leaseとは独立させる。
            string mutexName = "Local\\BeMusicSeeker.TempCleanup." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant())));
            using var cleanupMutex = new Mutex(false, mutexName);
            try { cleanupMutex.WaitOne(); }
            catch (AbandonedMutexException) { }
            try
            {
                if (!Directory.Exists(root) || IsReparsePoint(root)) { return; }
                string? currentSession = roots?.Session;
                int deletedCount = 0;
                foreach (string path in Directory.EnumerateDirectories(root, "session-*"))
                {
                    if (!string.Equals(path, currentSession, StringComparison.OrdinalIgnoreCase) && TryDeleteStaleSession(path, logWarning))
                    {
                        deletedCount++;
                    }
                }
                if (deletedCount > 0)
                {
                    logInfo?.Invoke("temp_startup_cleanup deletedSessions=" + deletedCount + " root=" + root);
                }
            }
            finally { cleanupMutex.ReleaseMutex(); }
        }
        catch (Exception ex) { logWarning?.Invoke(root, ex); }
    }

    private static bool TryDeleteStaleSession(string path, Action<string, Exception>? logWarning)
    {
        string markerPath = Path.Combine(path, MarkerFileName);
        FileStream marker;
        try
        {
            if (IsReparsePoint(path) || IsReparsePoint(markerPath)) { return false; }
            // 共有違反・権限不明は所有を確認できないため、その候補を保持する。
            marker = new FileStream(markerPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }

        try
        {
            using (marker)
            {
                if (marker.Length != Encoding.UTF8.GetByteCount(MarkerContent)) { return false; }
                using var reader = new StreamReader(marker, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                if (!string.Equals(reader.ReadToEnd(), MarkerContent, StringComparison.Ordinal)) { return false; }
            }
            // 新ownerは既存sessionへ再接続しない。markerを閉じた後もscope排他を保持して削除する。
            Directory.Delete(path, recursive: true);
            return true;
        }
        catch (Exception ex) { logWarning?.Invoke(path, ex); return false; }
    }

    private static bool IsReparsePoint(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static string NormalizePurpose(string? purpose)
    {
        string normalized = string.IsNullOrWhiteSpace(purpose) ? "work" : purpose.Trim();
        foreach (char invalidChar in Path.GetInvalidFileNameChars()) { normalized = normalized.Replace(invalidChar, '_'); }
        return string.IsNullOrWhiteSpace(normalized) ? "work" : normalized;
    }

    private static bool TryDeletePath(string path, Action<string, Exception>? logWarning)
    {
        try
        {
            if (File.Exists(path)) { File.Delete(path); return true; }
            if (Directory.Exists(path)) { Directory.Delete(path, recursive: true); return true; }
        }
        catch (Exception ex) { logWarning?.Invoke(path, ex); }
        return false;
    }
}
