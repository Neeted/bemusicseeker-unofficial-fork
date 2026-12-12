using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using Ribbit.Logging;
using Ribbit.Util.Extensions;
using SQLite;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>必須プレイリスト初期化と推定の準備完了を独立して通知します。未受理の外部取込予約は所有しません。</summary>
internal sealed class StartupReadinessCoordinator
{
    private readonly object syncRoot = new();

    private readonly CancellationTokenSource shutdownCancellation = new();

    private TaskCompletionSource<bool> requiredPlaylistReadiness = CreateCompletedCompletion();

    private TaskCompletionSource<bool> installEstimationReadiness = CreatePendingCompletion();

    private bool requiredPlaylistReady = true;

    private bool playlistInitializationActive;

    private bool requiredPlaylistReadinessFaulted;

    private int shutdownRequested;

    /// <summary>
    /// Gets the required local playlist readiness task.
    /// </summary>
    internal Task RequiredPlaylistReadiness
    {
        get
        {
            lock (syncRoot)
            {
                return requiredPlaylistReadiness.Task;
            }
        }
    }

    /// <summary>
    /// Gets the independent install-estimation readiness task.
    /// </summary>
    internal Task InstallEstimationReadiness
    {
        get
        {
            lock (syncRoot)
            {
                return installEstimationReadiness.Task;
            }
        }
    }

    /// <summary>
    /// Gets the cancellation token shared by readiness waiters and deferred imports.
    /// </summary>
    internal CancellationToken ShutdownToken => shutdownCancellation.Token;

    /// <summary>
    /// Gets whether this coordinator has entered terminal shutdown.
    /// </summary>
    internal bool IsShutdownRequested => Volatile.Read(ref shutdownRequested) != 0;

    /// <summary>
    /// Gets whether required playlist hydration has reached its current boundary.
    /// </summary>
    internal bool IsRequiredPlaylistReady
    {
        get
        {
            lock (syncRoot)
            {
                return requiredPlaylistReady;
            }
        }
    }

    /// <summary>
    /// Gets whether the current required playlist readiness boundary faulted.
    /// </summary>
    internal bool IsRequiredPlaylistReadinessFaulted
    {
        get
        {
            lock (syncRoot)
            {
                return requiredPlaylistReadinessFaulted;
            }
        }
    }

    /// <summary>
    /// Gets whether install-estimation readiness has been published independently.
    /// </summary>
    internal bool IsInstallEstimationReady
    {
        get
        {
            lock (syncRoot)
            {
                return installEstimationReadiness.Task.IsCompletedSuccessfully;
            }
        }
    }

    /// <summary>
    /// Starts a required playlist initialization boundary.
    /// </summary>
    /// <param name="reason">Diagnostic reason for the boundary.</param>
    internal void BeginPlaylistInitialization(string reason = null)
    {
        lock (syncRoot)
        {
            if (IsShutdownRequested || playlistInitializationActive)
            {
                return;
            }
            playlistInitializationActive = true;
            requiredPlaylistReady = false;
            requiredPlaylistReadinessFaulted = false;
            requiredPlaylistReadiness = CreatePendingCompletion();
        }
    }

    /// <summary>
    /// Publishes completion of the required local playlist readiness boundary.
    /// </summary>
    internal void MarkRequiredPlaylistReady()
    {
        TaskCompletionSource<bool> completion;
        lock (syncRoot)
        {
            if (IsShutdownRequested || requiredPlaylistReadiness.Task.IsCompleted)
            {
                return;
            }
            playlistInitializationActive = false;
            requiredPlaylistReady = true;
            requiredPlaylistReadinessFaulted = false;
            completion = requiredPlaylistReadiness;
        }
        completion.TrySetResult(true);
    }

    /// <summary>
    /// Faults the current readiness boundary without converting the failure into success.
    /// </summary>
    /// <param name="exception">The readiness failure.</param>
    internal void FailRequiredPlaylistReadiness(Exception exception)
    {
        if (exception == null)
        {
            return;
        }
        TaskCompletionSource<bool> completion;
        lock (syncRoot)
        {
            if (IsShutdownRequested || requiredPlaylistReadiness.Task.IsCompleted)
            {
                return;
            }
            playlistInitializationActive = false;
            requiredPlaylistReady = false;
            requiredPlaylistReadinessFaulted = true;
            completion = requiredPlaylistReadiness;
        }
        completion.TrySetException(exception);
    }

    /// <summary>
    /// Publishes independent install-estimation readiness.
    /// </summary>
    internal void MarkInstallEstimationReady()
    {
        lock (syncRoot)
        {
            if (IsShutdownRequested)
            {
                return;
            }
            installEstimationReadiness.TrySetResult(true);
        }
    }

    /// <summary>
    /// Resets install-estimation readiness for a new startup operation.
    /// </summary>
    internal void ResetInstallEstimationReadiness()
    {
        lock (syncRoot)
        {
            if (IsShutdownRequested || !installEstimationReadiness.Task.IsCompleted)
            {
                return;
            }
            installEstimationReadiness = CreatePendingCompletion();
        }
    }

    /// <summary>
    /// Waits asynchronously for required playlist readiness or terminal cancellation.
    /// </summary>
    /// <param name="cancellationToken">An optional caller cancellation token.</param>
    internal async Task WaitForRequiredPlaylistReadinessAsync(CancellationToken cancellationToken = default)
    {
        Task readinessTask;
        CancellationToken shutdownToken;
        lock (syncRoot)
        {
            if (IsShutdownRequested)
            {
                throw new OperationCanceledException(shutdownCancellation.Token);
            }
            if (requiredPlaylistReady)
            {
                return;
            }
            readinessTask = requiredPlaylistReadiness.Task;
            shutdownToken = shutdownCancellation.Token;
        }

        using CancellationTokenSource linkedCancellation = cancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdownToken)
            : null;
        await readinessTask.WaitAsync(
            linkedCancellation?.Token ?? shutdownToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Requests terminal shutdown for readiness waiters and deferred import producers/consumers.
    /// </summary>
    /// <param name="reason">Diagnostic shutdown reason.</param>
    internal void RequestShutdown(string reason = null)
    {
        if (Interlocked.Exchange(ref shutdownRequested, 1) != 0)
        {
            return;
        }

        TaskCompletionSource<bool> readinessCompletion;
        TaskCompletionSource<bool> installCompletion;
        lock (syncRoot)
        {
            requiredPlaylistReady = false;
            playlistInitializationActive = false;
            readinessCompletion = requiredPlaylistReadiness;
            installCompletion = installEstimationReadiness;
            readinessCompletion.TrySetCanceled(shutdownCancellation.Token);
            installCompletion.TrySetCanceled(shutdownCancellation.Token);
        }
        shutdownCancellation.Cancel();
    }

    private static TaskCompletionSource<bool> CreatePendingCompletion()
    {
        return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static TaskCompletionSource<bool> CreateCompletedCompletion()
    {
        TaskCompletionSource<bool> completion = CreatePendingCompletion();
        completion.TrySetResult(true);
        return completion;
    }
}

/// <summary>同操作で取得・確定した全folderの全列を、raw完全一致キーのまま生成・差分計画へ渡します。常駐cacheには使いません。</summary>
internal sealed class Lr2FolderTableSnapshot(
    Dictionary<string, LR2SongDB.folder> existingRowsByPath,
    bool readOnly,
    long dbLockWaitMs,
    long elapsedMs)
{
    public IReadOnlyDictionary<string, LR2SongDB.folder> ExistingRowsByPath { get; } =
        existingRowsByPath ?? throw new ArgumentNullException(nameof(existingRowsByPath));

    /// <summary>同じ取得面の全行。通常行以外も衝突保全とcustom依存の判定に使います。</summary>
    public IReadOnlyCollection<LR2SongDB.folder> Rows { get; } = existingRowsByPath.Values;

    public int ExistingRowCount => ExistingRowsByPath.Count;

    public bool ReadOnly { get; } = readOnly;

    public long DbLockWaitMs { get; } = dbLockWaitMs;

    public long ElapsedMs { get; } = elapsedMs;
}

/// <summary>
/// Immutable startup observation for a folder whose timestamp may be the LR2
/// leap-year sentinel. The repair operation revalidates this observation after
/// admission, immediately before changing the filesystem.
/// </summary>
internal sealed class LeapYearFolderRepairCandidate
{
    private readonly FolderCatalogIdentity catalogIdentity;

    /// <summary>
    /// Creates a candidate from the pre-admission filesystem timestamp and
    /// catalog row snapshot.
    /// </summary>
    internal LeapYearFolderRepairCandidate(
        string originalFolderPath,
        string normalizedPath,
        DateTime lastWriteTime,
        LR2SongDB.folder folder)
    {
        OriginalFolderPath = originalFolderPath ?? string.Empty;
        Path = normalizedPath ?? string.Empty;
        LastWriteTime = lastWriteTime;
        catalogIdentity = FolderCatalogIdentity.Capture(folder);
    }

    /// <summary>
    /// Gets the exact path stored by the catalog row. It is used for the
    /// targeted database lookup and is intentionally not normalized.
    /// </summary>
    public string OriginalFolderPath { get; }

    public string Path { get; }

    public DateTime LastWriteTime { get; }

    /// <summary>既存のYesNo確認文を、受付前に捕捉した対象と日時から作ります。</summary>
    internal string ConfirmationMessage => string.Format(Resources.Warn_LR2LeapYearFolderDetected,
        Path, LastWriteTime.ToShortDateString(), DateTime.Now.ToShortDateString());

    /// <summary>
    /// Determines whether the current catalog row is the same row observed
    /// before admission. All persisted folder fields are compared so a path
    /// replacement cannot inherit an approval made for the previous row.
    /// </summary>
    internal bool MatchesCatalogRow(LR2SongDB.folder folder)
        => catalogIdentity.Matches(folder);

    private sealed class FolderCatalogIdentity
    {
        private FolderCatalogIdentity(LR2SongDB.folder folder)
        {
            Title = folder?.title;
            Subtitle = folder?.subtitle;
            Category = folder?.category;
            InfoA = folder?.info_a;
            InfoB = folder?.info_b;
            Command = folder?.command;
            Path = folder?.path;
            Type = folder?.type;
            Banner = folder?.banner;
            Parent = folder?.parent;
            Date = folder?.date;
            Max = folder?.max;
            AddDate = folder?.adddate;
        }

        private string Title { get; }

        private string Subtitle { get; }

        private string Category { get; }

        private string InfoA { get; }

        private string InfoB { get; }

        private string Command { get; }

        private string Path { get; }

        private int? Type { get; }

        private string Banner { get; }

        private string Parent { get; }

        private int? Date { get; }

        private int? Max { get; }

        private int? AddDate { get; }

        internal static FolderCatalogIdentity Capture(LR2SongDB.folder folder)
            => new(folder);

        internal bool Matches(LR2SongDB.folder folder)
        {
            return folder != null
                && string.Equals(Title, folder.title, StringComparison.Ordinal)
                && string.Equals(Subtitle, folder.subtitle, StringComparison.Ordinal)
                && string.Equals(Category, folder.category, StringComparison.Ordinal)
                && string.Equals(InfoA, folder.info_a, StringComparison.Ordinal)
                && string.Equals(InfoB, folder.info_b, StringComparison.Ordinal)
                && string.Equals(Command, folder.command, StringComparison.Ordinal)
                && string.Equals(Path, folder.path, StringComparison.Ordinal)
                && Type == folder.type
                && string.Equals(Banner, folder.banner, StringComparison.Ordinal)
                && string.Equals(Parent, folder.parent, StringComparison.Ordinal)
                && Date == folder.date
                && Max == folder.max
                && AddDate == folder.adddate;
        }

    }
}

/// <summary>親受付後に行った物理フォルダの日時修復結果を、解放後の通知へ渡します。</summary>
internal sealed class LeapYearFolderRepairResult
{
    /// <summary>日時変更に成功した物理フォルダ数です。同所にある承認済み保存行の数とは区別します。</summary>
    public int RepairedCount { get; internal set; }

    /// <summary>日時変更に成功した物理フォルダのpathです。</summary>
    public List<string> RepairedPaths { get; } = [];

    /// <summary>物理フォルダごとの変更失敗と元の原因です。</summary>
    public List<(string Path, Exception Exception)> Failures { get; } = [];
}

/// <summary>受付前の対象限定読取と利用者判断を、同じDBの受理済み修復へ直接渡します。</summary>
internal sealed class LeapYearFolderRepairApproval
{
    private readonly IReadOnlyDictionary<string, LeapYearFolderRepairCandidate> unreadableFoldersByExactPath;
    /// <summary>Yesで承認した対象だけを変更不能な要求へ捕捉します。Noや閉じた確認は含めません。</summary>
    internal LeapYearFolderRepairApproval(string songDbPath, bool detected = false, IEnumerable<LeapYearFolderRepairCandidate> approvedCandidates = null,
        IEnumerable<LeapYearFolderRepairCandidate> unreadableFolders = null)
    {
        SongDbPath = songDbPath;
        Detected = detected;
        ApprovedCandidates = Array.AsReadOnly((approvedCandidates ?? []).ToArray());
        unreadableFoldersByExactPath = (unreadableFolders ?? [])
            .GroupBy(candidate => candidate.OriginalFolderPath, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
    }

    /// <summary>候補を読んだ対象DB。受理後に別DBへ承認を転用しません。</summary>
    internal string SongDbPath { get; }
    /// <summary>確認対象が存在したこと。全てNoでも既存の警告条件を保ちます。</summary>
    internal bool Detected { get; }
    /// <summary>保存行と物理日時の変更不能な承認対象。</summary>
    internal IReadOnlyList<LeapYearFolderRepairCandidate> ApprovedCandidates { get; }
    /// <summary>物理日時を読めなかった保存行。通常ロードの既存削除判定へ渡し、成功した物理probeを繰り返しません。</summary>
    internal bool IsUnchangedUnreadableFolder(LR2SongDB.folder folder)
        => folder.path != null && unreadableFoldersByExactPath.TryGetValue(folder.path, out LeapYearFolderRepairCandidate candidate)
            && candidate.MatchesCatalogRow(folder);
}

/// <summary>
/// 採用済みスコアについて、実親受付の解放後に行う公開と、取得失敗の案内を渡す結果です。
/// 案内は表示を済ませた結果ではなく、表示する側が受付の解放後に表示する事実として渡します。
/// </summary>
/// <param name="Publication">スコアのスナップショットの公開。公開するものがなければnull。</param>
/// <param name="ReadFailure">スコアの取得に失敗した場合の案内。失敗していなければnull。</param>
internal sealed record ScoreAdoptionNotification(Action Publication, BMSLibrary.OperationDialogMessage ReadFailure);

/// <summary>親受付解放後に公開する、実修復と通常日時補正の通知結果です。失敗・終了でも成功へ読み替えません。</summary>
internal sealed record LeapYearFolderRepairNotification(bool ShowWarning, IReadOnlyList<(string Path, Exception Exception)> Failures)
{
    /// <summary>既存の警告条件と元の対象・原因を操作の終端で捕捉します。</summary>
    internal static LeapYearFolderRepairNotification Capture(LeapYearFolderRepairApproval approval, LeapYearFolderRepairResult repair, bool normalizedLeapYearDetected)
        => new(repair.RepairedCount > 0 || ((approval.Detected || normalizedLeapYearDetected) && approval.ApprovedCandidates.Count == 0),
            Array.AsReadOnly(repair.Failures.ToArray()));
}

/// <summary>
/// BMSLibraryが捕捉した入力に、保存データ読込みと走査投影の名前付き手順を適用します。
/// 呼出元が必要なモデル保護を所有し、並列に開始した継続は成功・失敗の全経路で回収します。
/// </summary>
internal sealed class BmsLibraryInitializationService
{
    private const string SongCatalogRawSelectSql =
        "SELECT hash, title, subtitle, artist, subartist, genre, tag, path, type, folder, stagefile, banner, backbmp, parent, level, difficulty, maxbpm, minbpm, mode, judge, longnote, bga, random, date, favorite, txt, karinotes, adddate, exlevel FROM song;";

    private const string MaintenanceRawSelectSql =
        "SELECT hash, path, encoding, is_encoding_fixed, wav_files_existing, wav_files_defined, bga_files_existing, bga_files_defined, movie_files_existing, movie_files_defined, is_stagefile_existing, is_stagefile_defined, is_banner_existing, is_banner_defined, is_backbmp_existing, is_backbmp_defined, is_files_warning_ignored, lr2_warning_flags, lr2_resource_max_relative_cp932_bytes, lr2_resource_has_parent_traversal FROM maintenance;";


    private readonly FileScanParseCommitOwner fileScanParseCommitOwner;

    /// <summary>
    /// LR2連携モードの実効LR2ルートを返します。単独動作モードと実効ルートが決まらない環境では空を返します。
    /// 実際に補正するかは、読み込む song.db の場所と合わせて <see cref="Lr2EffectiveRoot.ResolveSongTableCorrectionRoot"/> が決めます。
    /// </summary>
    internal static string GetLr2TableNormalizationRoot(BmsLibraryOptionsSnapshot options)
        => GetLr2TableNormalizationRoot(options?.OperationModeLR2DB == true, options?.LR2RootPath);

    /// <summary>モードと実効LR2ルートから、同じ基準のLR2連携モードの実効LR2ルートを返します。</summary>
    internal static string GetLr2TableNormalizationRoot(bool operationModeLR2DB, string effectiveLr2RootPath)
        => operationModeLR2DB && !string.IsNullOrWhiteSpace(effectiveLr2RootPath) ? effectiveLr2RootPath : string.Empty;

    /// <summary>受付前に完全修飾pathのfolder候補だけを読取専用接続で捕捉します。DB・schemaを作らず通常カタログを読み込みません。</summary>
    /// <param name="lr2TableNormalizationRoot">
    /// <see cref="GetLr2TableNormalizationRoot(BmsLibraryOptionsSnapshot)"/> と同じ基準のルート。読込み側と同じく、対象の song.db が
    /// このルートの標準配置にあるときだけ候補を作ります。
    /// </param>
    internal IReadOnlyList<LeapYearFolderRepairCandidate> CaptureLeapYearFolderRepairCandidates(BmsLibraryDbGateway dbGateway,
        string lr2TableNormalizationRoot, out IReadOnlyList<LeapYearFolderRepairCandidate> unreadableFolders)
    {
        unreadableFolders = [];
        lr2TableNormalizationRoot = Lr2EffectiveRoot.ResolveSongTableCorrectionRoot(true, lr2TableNormalizationRoot, dbGateway.SongDbPath);
        if (string.IsNullOrWhiteSpace(lr2TableNormalizationRoot) || !File.Exists(dbGateway.SongDbPath)) { return []; }
        using LR2SongDBExtended songDb = dbGateway.OpenSongDbReadOnly();
        if (!TableExists(songDb, "folder")) { return []; }
        int futureLimit = (DateTime.Now + new TimeSpan(30, 0, 0, 0)).ToUnixtime();
        List<LeapYearFolderRepairCandidate> candidates = [];
        List<LeapYearFolderRepairCandidate> unreadable = [];
        foreach (LR2SongDB.folder folder in songDb.Query<LR2SongDB.folder>(
            "SELECT * FROM folder WHERE type = 1 AND (date IS NULL OR date < 0) AND (adddate IS NULL OR (adddate >= 0 AND adddate <= ?));", futureLimit))
        {
            // 完全修飾でないpathと異常adddateは従来の通常補正へ残し、その回の物理日時確認を行わない。
            if (string.IsNullOrWhiteSpace(folder.path) || !Path.IsPathFullyQualified(folder.path)) { continue; }
            string directoryPath = LongPathFileSystem.TrimTrailingDirectorySeparators(folder.path);
            try
            {
                if (!LongPathFileSystem.DirectoryExists(directoryPath)) { continue; }
                DateTime lastWriteTime = LongPathFileSystem.GetLastWriteTime(directoryPath, isDirectory: true);
                if (IsLeapYearTimestamp(lastWriteTime)) { candidates.Add(new(folder.path, directoryPath, lastWriteTime, folder)); }
            }
            catch (EncoderFallbackException)
            {
                // 従来の通常ロードでも表現不能パスは削除しない。
            }
            catch
            {
                unreadable.Add(new(folder.path, directoryPath, default, folder));
            }
        }
        unreadableFolders = Array.AsReadOnly(unreadable.ToArray());
        return Array.AsReadOnly(candidates.ToArray());
    }

    public BmsLibraryInitializationService()
        : this(null, null, null, null)
    {
    }

    internal BmsLibraryInitializationService(int? fileDiffParserDegreeOverride, ChartInfoBuildService chartInfoBuildService = null, int? inlineChartInfoBatchSizeOverride = null, int? fileDiffCommitChunkSizeOverride = null)
    {
        fileScanParseCommitOwner = new FileScanParseCommitOwner(
            fileDiffParserDegreeOverride,
            chartInfoBuildService,
            inlineChartInfoBatchSizeOverride,
            fileDiffCommitChunkSizeOverride);
    }

    /// <summary>
    /// 承認された保存行をraw exact keyごとに再検証し、同じ物理フォルダの日時確認・変更だけを共有します。
    /// 適合する承認行をすべて保存し、未承認行へ修復を広げません。呼出元が変更権を保持し、警告・失敗は解放後に通知します。
    /// </summary>
    internal LeapYearFolderRepairResult RepairLeapYearFolderTimestamps(
        BmsLibraryDbGateway dbGateway,
        IEnumerable<LeapYearFolderRepairCandidate> approvedCandidates,
        IFileMutationService fileMutationService,
        FileMutationOptions targetOnlyFileMutationOptions,
        Func<Exception, string> getDisplayedExceptionMessage = null)
    {
        var result = new LeapYearFolderRepairResult();
        List<LeapYearFolderRepairCandidate> approved = [.. (approvedCandidates ?? [])
            .Where(candidate => candidate != null)];
        if (dbGateway == null || approved.Count == 0)
        {
            return result;
        }

        using LR2SongDBExtended songDb = dbGateway.OpenSongDb();
        if (!TableExists(songDb, SQLiteTable<LR2SongDB.folder>.GetTableName()))
        {
            return result;
        }

        // 承認された保存行だけをexact照会します。物理同所の別raw keyも、個別の承認・保存列を照合します。
        IReadOnlyList<LR2SongDB.folder> existingRows =
            Lr2FolderExistingRowLookup.QueryExactPaths(
                songDb,
                approved.Select(candidate => candidate.OriginalFolderPath));
        var rowsByExactPath = existingRows
            .Where(folder => folder != null && !string.IsNullOrWhiteSpace(folder.path))
            .ToDictionary(folder => folder.path, StringComparer.Ordinal);
        var repairedRows = new List<LR2SongDB.folder>();

        foreach (IGrouping<string, LeapYearFolderRepairCandidate> group in approved.GroupBy(candidate => candidate.Path, StringComparer.OrdinalIgnoreCase))
        {
            List<LeapYearFolderRepairCandidate> current = [.. group.Where(candidate =>
                rowsByExactPath.TryGetValue(candidate.OriginalFolderPath, out LR2SongDB.folder folder)
                && candidate.MatchesCatalogRow(folder)
                && folder.type == 1
                && (folder.date < 0 || !folder.date.HasValue))];
            if (current.Count == 0)
            {
                continue;
            }

            string directoryPath = LongPathFileSystem.TrimTrailingDirectorySeparators(current[0].Path);
            if (!LongPathFileSystem.DirectoryExists(directoryPath))
            {
                continue;
            }

            DateTime lastWriteTime = LongPathFileSystem.GetLastWriteTime(directoryPath, isDirectory: true);
            current.RemoveAll(candidate => candidate.LastWriteTime != lastWriteTime);
            if (current.Count == 0 || !IsLeapYearTimestamp(lastWriteTime))
            {
                continue;
            }

            if (fileMutationService == null)
            {
                result.Failures.Add((
                    directoryPath,
                    new InvalidOperationException(
                        "A file mutation service is required to repair the LR2 leap-year folder timestamp.")));
                continue;
            }

            try
            {
                fileMutationService.SetTimestamps(
                    directoryPath,
                    isDirectory: true,
                    creationTime: null,
                    lastWriteTime: DateTime.Now,
                    targetOnlyFileMutationOptions);
                foreach (LeapYearFolderRepairCandidate candidate in current)
                {
                    LR2SongDB.folder folder = rowsByExactPath[candidate.OriginalFolderPath];
                    folder.adddate = null;
                    folder.date = null;
                    repairedRows.Add(folder);
                }
                result.RepairedPaths.Add(directoryPath);
                result.RepairedCount++;
            }
            catch (Exception exception)
            {
                result.Failures.Add((
                    directoryPath,
                    new IOException(
                        getDisplayedExceptionMessage?.Invoke(exception) ?? exception.Message,
                        exception)));
            }
        }

        if (result.RepairedCount == 0)
        {
            return result;
        }

        songDb.BeginTransaction();
        foreach (LR2SongDB.folder repairedRow in repairedRows)
        {
            songDb.InsertOrReplace(repairedRow, typeof(LR2SongDB.folder));
        }
        songDb.Commit();
        return result;
    }

    /// <summary>通常の目録・日時補正を一回読み込みます。閏年の物理候補確認は受付前の限定読取で完了しています。</summary>
    /// <param name="leapYearRepairApproval">限定読取の観測結果。読取不能の同一保存行は従来の削除判定へ渡し、mtimeを再走査しません。</param>
    /// <param name="generatedAtUtc">同じ初期化でfolderの新規キーに使うUTC時刻。省略時は呼出時刻です。</param>
    public SongTableLoadResult LoadSongTable(
        BmsLibraryDbGateway dbGateway,
        BmsLibraryOptionsSnapshot options,
        IFileMutationService fileMutationService,
        FileMutationOptions targetOnlyFileMutationOptions,
        Func<Exception, string> getDisplayedExceptionMessage,
        Action<string> logInstallPerformance = null,
        Action<string> logDebugTrace = null,
        LeapYearFolderRepairApproval leapYearRepairApproval = null,
        DateTime? generatedAtUtc = null)
    {
        var result = new SongTableLoadResult();
        if (dbGateway == null)
        {
            return result;
        }
        using LR2SongDBExtended songDb = dbGateway.OpenSongDb();
        result.Pragmas.AddRange(songDb.TryApplyReadOptimizedPragmas(options?.EnableReadOptimizedPragmas ?? false));
        if (result.Pragmas.Count > 0)
        {
            logInstallPerformance?.Invoke("db_read_pragmas scope=song_tbl_load " + string.Join(" ", result.Pragmas));
        }

        var stopwatchSongTableLoad = Stopwatch.StartNew();
        var stopwatchSongCount = Stopwatch.StartNew();
        try
        {
            result.SongTableCount = Math.Max(0L, songDb.ExecuteScalar<long>("SELECT COUNT(1) FROM song;"));
        }
        catch
        {
        }
        stopwatchSongCount.Stop();
        result.SongCountMs = stopwatchSongCount.ElapsedMilliseconds;

        var stopwatchSongMaterialize = Stopwatch.StartNew();
        List<LR2SongDB.song> loadedSongs;
        if (dbGateway.LoadOptions.UseRawSongCatalog)
        {
            loadedSongs = LoadSongCatalogRaw(songDb, result);
        }
        else
        {
            result.SongMaterializeMode = "sqlite_net";
            loadedSongs = (result.SongTableCount > 0L && result.SongTableCount <= int.MaxValue)
                ? new List<LR2SongDB.song>((int)result.SongTableCount)
                : [];

            {
                foreach (LR2SongDB.song item in songDb.Table<LR2SongDB.song>())
                {
                    loadedSongs.Add(item);
                }
            }
        }
        stopwatchSongMaterialize.Stop();
        result.SongMaterializeMs = stopwatchSongMaterialize.ElapsedMilliseconds;
        stopwatchSongTableLoad.Stop();
        result.SongTableLoadMs = stopwatchSongTableLoad.ElapsedMilliseconds;

        List<LR2SongDB.folder> folders = [];
        Dictionary<string, LR2SongDB.folder> effectiveFolders = null;
        // 補正は、LR2連携モードで song.db が実効LR2ルートの標準配置にあるときだけ行います。
        string lr2TableNormalizationRoot = Lr2EffectiveRoot.ResolveSongTableCorrectionRoot(
            options?.OperationModeLR2DB == true, options?.LR2RootPath, dbGateway.SongDbPath);
        if (options?.OperationModeLR2DB == true)
        {
            var folderRead = Stopwatch.StartNew();
            folders = [.. songDb.Table<LR2SongDB.folder>()];
            folderRead.Stop();
            result.FolderTableLoadMs = folderRead.ElapsedMilliseconds;
            if (options?.OperationModeLR2DB == true)
            {
                // 補正前のraw exactキーを保持し、DBと同じ削除→upsert順で有効集合を確定します。
                effectiveFolders = new Dictionary<string, LR2SongDB.folder>(StringComparer.Ordinal);
                foreach (LR2SongDB.folder folder in folders)
                { if (folder.path != null) { effectiveFolders[folder.path] = folder; } }
            }
        }
        List<LR2SongDB.song> deletedFiles = [];
        logDebugTrace?.Invoke("relative path and invalid md5 check");
        if (!string.IsNullOrWhiteSpace(lr2TableNormalizationRoot))
        {
            NormalizeSongTable(
                songDb,
                lr2TableNormalizationRoot,
                loadedSongs,
                deletedFiles,
                folders,
                result,
                logInstallPerformance, leapYearRepairApproval, generatedAtUtc ?? DateTime.UtcNow);
        }
        else
        {
            NormalizeStandaloneSongPathCompatibility(songDb, loadedSongs, result);
        }
        logDebugTrace?.Invoke("relative path check end");
        if (options?.OperationModeLR2DB == true)
        {
            foreach (string path in result.DeletedFolderPaths) { if (path != null) { effectiveFolders.Remove(path); } }
            foreach (LR2SongDB.folder folder in result.UpdatedFolders) { effectiveFolders[folder.path] = folder; }
            result.FolderTableSnapshot = new Lr2FolderTableSnapshot(
                effectiveFolders, songDb.IsReadOnlyConnection,
                songDb.ProcessLockWaitMs, result.FolderTableLoadMs);
        }


        var stopwatchChartDigestMapLoad = Stopwatch.StartNew();
        Dictionary<string, string> chartDigestMap = dbGateway.LoadChartDigestMap(songDb);
        stopwatchChartDigestMapLoad.Stop();
        result.ChartDigestMapLoadMs = stopwatchChartDigestMapLoad.ElapsedMilliseconds;
        foreach (KeyValuePair<string, string> item in chartDigestMap)
        {
            result.ChartDigestMap[item.Key] = item.Value;
        }

        var stopwatchBmsonTableLoad = Stopwatch.StartNew();
        if (TableExists(songDb, SQLiteTable<LR2SongDBExtended.bmson_song>.GetTableName()))
        {
            foreach (LR2SongDBExtended.bmson_song item in songDb.Table<LR2SongDBExtended.bmson_song>())
            {
                if (item != null && !string.IsNullOrWhiteSpace(item.path))
                {
                    result.LoadedBmsonSongs.Add(ChartSongStorageMapping.FromBmsonRow(item));
                }
            }
        }
        stopwatchBmsonTableLoad.Stop();
        result.BmsonTableLoadMs = stopwatchBmsonTableLoad.ElapsedMilliseconds;

        HashSet<LR2SongDB.song> deletedFileSet = deletedFiles.Count > 0 ? [.. deletedFiles] : null;
        var stopwatchChartDigestApply = Stopwatch.StartNew();

        {
            foreach (LR2SongDB.song item in loadedSongs)
            {
                if (deletedFileSet != null && deletedFileSet.Contains(item))
                {
                    continue;
                }
                string sha256 = item.hash == null ? null : result.ChartDigestMap.GetValueOrDefault(item.hash);
                result.LoadedFiles.Add(ChartSongStorageMapping.FromBmsRow(item, sha256));
            }
        }
        stopwatchChartDigestApply.Stop();
        result.ChartDigestApplyMs = stopwatchChartDigestApply.ElapsedMilliseconds;

        // chart_info is display/search metadata. Loading and applying every row can dominate startup
        // on large libraries, so the application hydrates it after the core install workflow is operable.
        logInstallPerformance?.Invoke(
            "song_tbl_load_projection projection=catalog mode=" + result.SongMaterializeMode
            + " readMs=" + result.SongTableLoadMs
            + " materializeMs=" + result.SongMaterializeMs
            + " rawReadMs=" + result.SongRawReadMs
            + " rawObjectMs=" + result.SongRawObjectMs
            + " rawRows=" + result.SongRawRows
            + " rows=" + result.SongTableCount
            + " chartDigestReadMs=" + result.ChartDigestMapLoadMs
            + " chartDigestApplyMs=" + result.ChartDigestApplyMs
            + " bmsonReadMs=" + result.BmsonTableLoadMs
            + " bmsonRows=" + result.LoadedBmsonSongs.Count
            + " chartDigestRows=" + result.ChartDigestMap.Count);
        logInstallPerformance?.Invoke(
            "song_tbl_load_io song_read_ms=" + result.SongTableLoadMs
            + " song_count_ms=" + result.SongCountMs
            + " song_materialize_ms=" + result.SongMaterializeMs
            + " song_count=" + result.SongTableCount
            + " folder_read_ms=" + result.FolderTableLoadMs
            + " db_write_required=" + result.DbWriteRequired.ToString().ToLowerInvariant()
            + " db_write_ms=" + result.DbWriteMs);
        return result;
    }

    private static List<LR2SongDB.song> LoadSongCatalogRaw(LR2SongDBExtended songDb, SongTableLoadResult result)
    {
        List<LR2SongDB.song> loadedSongs = (result.SongTableCount > 0L && result.SongTableCount <= int.MaxValue)
            ? new List<LR2SongDB.song>((int)result.SongTableCount)
            : [];
        result.SongMaterializeMode = "raw_string";
        SQLiteCommand command = songDb.CreateCommand(SongCatalogRawSelectSql);
        long objectTicks = 0L;
        long stopwatchFrequency = Stopwatch.Frequency;
        var totalStopwatch = Stopwatch.StartNew();
        int rawRows = ((LR2SongDBExtended.SQLiteCommandExtended)command).ForEachRawValueAsString(delegate (string[] values)
        {
            long objectStart = Stopwatch.GetTimestamp();
            loadedSongs.Add(ChartSongStorageMapping.FromRawSongValues(values));
            objectTicks += Stopwatch.GetTimestamp() - objectStart;
        });
        totalStopwatch.Stop();
        long totalMs = totalStopwatch.ElapsedMilliseconds;
        result.SongRawRows = rawRows;
        result.SongRawObjectMs = stopwatchFrequency > 0L ? objectTicks * 1000L / stopwatchFrequency : 0L;
        result.SongRawReadMs = Math.Max(0L, totalMs - result.SongRawObjectMs);
        return loadedSongs;
    }

    public MaintenanceTableHydrationResult LoadMaintenanceTable(
        BmsLibraryDbGateway dbGateway,
        BmsLibraryOptionsSnapshot options,
        Action<string> logInstallPerformance = null)
    {
        var result = new MaintenanceTableHydrationResult();
        if (dbGateway == null)
        {
            return result;
        }

        var totalStopwatch = Stopwatch.StartNew();
        using LR2SongDBExtended songDb = dbGateway.OpenSongDbReadOnly();
        result.ReadOnly = songDb.IsReadOnlyConnection;
        result.DbLockWaitMs = songDb.ProcessLockWaitMs;
        result.Pragmas.AddRange(songDb.TryApplyReadOptimizedPragmas(options?.EnableReadOptimizedPragmas ?? false));
        if (result.Pragmas.Count > 0)
        {
            logInstallPerformance?.Invoke("db_read_pragmas scope=maintenance_hydration " + string.Join(" ", result.Pragmas));
        }

        var stopwatchMaintenanceTableLoad = Stopwatch.StartNew();
        var stopwatchMaintenanceCount = Stopwatch.StartNew();
        try
        {
            result.MaintenanceTableCount = TableExists(songDb, SQLiteTable<LR2SongDBExtended.maintenance>.GetTableName())
                ? Math.Max(0L, songDb.ExecuteScalar<long>("SELECT COUNT(1) FROM maintenance;"))
                : 0L;
        }
        catch
        {
        }
        stopwatchMaintenanceCount.Stop();
        result.MaintenanceCountMs = stopwatchMaintenanceCount.ElapsedMilliseconds;

        List<LR2SongDBExtended.maintenance> maintenanceInfos = (result.MaintenanceTableCount > 0L && result.MaintenanceTableCount <= int.MaxValue)
            ? new List<LR2SongDBExtended.maintenance>((int)result.MaintenanceTableCount)
            : [];
        var stopwatchMaintenanceMaterialize = Stopwatch.StartNew();
        if (result.MaintenanceTableCount > 0L)
        {
            if (dbGateway.LoadOptions.UseRawMaintenanceTable)
            {
                LoadMaintenanceTableRaw(songDb, maintenanceInfos, result);
            }
            else
            {
                result.MaintenanceMaterializeMode = "sqlite_net";
                foreach (LR2SongDBExtended.maintenance item in songDb.Table<LR2SongDBExtended.maintenance>())
                {
                    maintenanceInfos.Add(item);
                }
            }
        }
        stopwatchMaintenanceMaterialize.Stop();
        result.MaintenanceMaterializeMs = stopwatchMaintenanceMaterialize.ElapsedMilliseconds;
        stopwatchMaintenanceTableLoad.Stop();
        result.MaintenanceTableLoadMs = stopwatchMaintenanceTableLoad.ElapsedMilliseconds;

        var stopwatchMaintenanceMapBuild = Stopwatch.StartNew();
        foreach (LR2SongDBExtended.maintenance maintenanceInfo in maintenanceInfos)
        {
            if (!string.IsNullOrWhiteSpace(maintenanceInfo.path) && !result.MaintenanceMap.ContainsKey(maintenanceInfo.path))
            {
                result.MaintenanceMap[maintenanceInfo.path] = MaintenanceStorageMapping.ToCommon(maintenanceInfo, MaintenanceInfoOrigin.DbHydrated);
            }
        }
        stopwatchMaintenanceMapBuild.Stop();
        result.MaintenanceMapBuildMs = stopwatchMaintenanceMapBuild.ElapsedMilliseconds;
        totalStopwatch.Stop();
        result.TotalMs = totalStopwatch.ElapsedMilliseconds;
        return result;
    }

    private static void LoadMaintenanceTableRaw(
        LR2SongDBExtended songDb,
        List<LR2SongDBExtended.maintenance> maintenanceInfos,
        MaintenanceTableHydrationResult result)
    {
        result.MaintenanceMaterializeMode = "raw_string";
        SQLiteCommand command = songDb.CreateCommand(MaintenanceRawSelectSql);
        long objectTicks = 0L;
        long stopwatchFrequency = Stopwatch.Frequency;
        var totalStopwatch = Stopwatch.StartNew();
        int rawRows = ((LR2SongDBExtended.SQLiteCommandExtended)command).ForEachRawValueAsString(delegate (string[] values)
        {
            long objectStart = Stopwatch.GetTimestamp();
            maintenanceInfos.Add(CreateMaintenanceInfoFromRawValues(values));
            objectTicks += Stopwatch.GetTimestamp() - objectStart;
        });
        result.MaintenanceRawRows = rawRows;
        totalStopwatch.Stop();
        long totalMs = totalStopwatch.ElapsedMilliseconds;
        result.MaintenanceRawObjectMs = stopwatchFrequency > 0L ? objectTicks * 1000L / stopwatchFrequency : 0L;
        result.MaintenanceRawReadMs = Math.Max(0L, totalMs - result.MaintenanceRawObjectMs);
    }

    private static LR2SongDBExtended.maintenance CreateMaintenanceInfoFromRawValues(string[] values)
    {
        return new LR2SongDBExtended.maintenance
        {
            hash = GetRawValue(values, 0),
            path = GetRawValue(values, 1),
            encoding = GetRawValue(values, 2),
            is_encoding_fixed = ParseBoolean(GetRawValue(values, 3)),
            wav_files_existing = ParseNullableInt(GetRawValue(values, 4)),
            wav_files_defined = ParseNullableInt(GetRawValue(values, 5)),
            bga_files_existing = ParseNullableInt(GetRawValue(values, 6)),
            bga_files_defined = ParseNullableInt(GetRawValue(values, 7)),
            movie_files_existing = ParseNullableInt(GetRawValue(values, 8)),
            movie_files_defined = ParseNullableInt(GetRawValue(values, 9)),
            is_stagefile_existing = ParseNullableBoolean(GetRawValue(values, 10)),
            is_stagefile_defined = ParseNullableBoolean(GetRawValue(values, 11)),
            is_banner_existing = ParseNullableBoolean(GetRawValue(values, 12)),
            is_banner_defined = ParseNullableBoolean(GetRawValue(values, 13)),
            is_backbmp_existing = ParseNullableBoolean(GetRawValue(values, 14)),
            is_backbmp_defined = ParseNullableBoolean(GetRawValue(values, 15)),
            is_files_warning_ignored = ParseBoolean(GetRawValue(values, 16)),
            lr2_warning_flags = ParseNullableInt(GetRawValue(values, 17)),
            lr2_resource_max_relative_cp932_bytes = ParseNullableInt(GetRawValue(values, 18)),
            lr2_resource_has_parent_traversal = ParseNullableBoolean(GetRawValue(values, 19))
        };
    }

    private static string GetRawValue(string[] values, int index)
    {
        return index >= 0 && index < values.Length ? values[index] : null;
    }

    private static int? ParseNullableInt(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) ? parsed : null;
    }

    private static bool ParseBoolean(string value)
    {
        return !string.IsNullOrWhiteSpace(value)
            && (string.Equals(value, "1", StringComparison.Ordinal)
                || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase));
    }

    private static bool? ParseNullableBoolean(string value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : ParseBoolean(value);
    }

    /// <summary>ReloadFileDiff用に全folderの全列を一括取得します。同じ面をnormal生成・custom依存・差分計画まで使い、旧行を再照会しません。</summary>
    public Lr2FolderTableSnapshot LoadFolderTableSnapshot(
        BmsLibraryDbGateway dbGateway, BmsLibraryOptionsSnapshot options)
    {
        if (dbGateway == null || options?.OperationModeLR2DB != true) { return null; }
        var stopwatch = Stopwatch.StartNew();
        using LR2SongDBExtended songDb = dbGateway.OpenSongDb();
        var rowsByPath = songDb.Table<LR2SongDB.folder>()
            .Where(row => row.path != null).ToDictionary(row => row.path, StringComparer.Ordinal);
        stopwatch.Stop();
        return new Lr2FolderTableSnapshot(rowsByPath, songDb.IsReadOnlyConnection,
            songDb.ProcessLockWaitMs, stopwatch.ElapsedMilliseconds);
    }

    /// <summary>取得済み走査を一括確定し、同じ列挙窓口で取得したLR2面を直接結果へ含めます。</summary>
    /// <param name="rootFileEnumerator">要求に接続した列挙窓口。nullでは通常の実列挙を使います。</param>
    /// <param name="folderTableSnapshot">LR2全登録走査では必須の同操作の全folder面。比較・生成・保存計画で共有し、旧行を再取得しません。</param>
    /// <param name="generatedAtUtc">同じ初期化から渡す新folderキーのUTC生成時刻。省略時は呼出時刻です。</param>
    /// <param name="effectiveSearchRoots">存在確認で欠落させない最終実検索範囲。0件時も範囲外の保存行だけは解除します。</param>
    /// <param name="captureLr2SongDbSyncInput">起動時の全体同期へ、ファイルの再読取りを省略できるDB確定済みBMSパスを集めます。</param>
    public SongTableFileCheckResult ApplyFileScanDiff(
        BmsLibraryDbGateway dbGateway,
        EverythingNative everythingNative,
        BmsLibraryOptionsSnapshot options,
        IEnumerable<ChartFile> currentFiles,
        ChartScanExecutionResult prefetchedScanResult,
        long prefetchedScanElapsedMs,
        Func<ChartScanExecutionResult> executeScan,
        Action<string> logInstallPerformance = null,
        Action<string> logEverythingScan = null,
        IEnumerable<ChartFile> currentBmsonSongs = null,
        Func<ChartScanExecutionResult> executeBmsonScan = null,
        Action scanCompleted = null,
        Action fileDiffStarted = null,
        Action<int, int, string> reportParseProgress = null,
        Action<string> logInstallPerformanceWarn = null,
        Action<IReadOnlyList<BeMusicSeeker.Models.ChartDetails>> inlineChartInfoRowsCommitted = null,
        IEnumerable<string> lr2NormalFolderSyncRootDirectories = null,
        IEnumerable<string> lr2FolderDiscoveryRootDirectories = null,
        Lr2BuiltinCustomFolderSettings lr2BuiltinCustomFolderSettings = null,
        Lr2FolderTableSnapshot folderTableSnapshot = null,
        Action<SongTableFileCheckResult> fileScanReadyToCommit = null,
        bool protectExistingBmsRowsFromLr2SongDbSyncMigration = false,
        IEnumerable<string> lr2FolderExcludedDirectories = null,
        Action<SongTableFileCheckResult> catalogProjectionApplied = null,
        Func<Lr2NormalFolderSyncScope, IReadOnlyCollection<string>, IDisposable> enterNormalFolderMutation = null,
        IRootFileEnumerator rootFileEnumerator = null,
        DateTime? generatedAtUtc = null,
        IReadOnlyList<string> effectiveSearchRoots = null,
        bool captureLr2SongDbSyncInput = false)
    {
        var result = new SongTableFileCheckResult();
        var stopwatchScan = Stopwatch.StartNew();
        ChartScanExecutionResult scanResult = prefetchedScanResult;
        if (scanResult != null && scanResult.Result != null)
        {
            result.PrefetchedScanUsed = true;
        }
        else
        {
            scanResult = executeScan?.Invoke();
        }
        if (scanResult?.Result == null || !scanResult.Success || !scanResult.IsComplete)
        {
            stopwatchScan.Stop();
            result.ScanFallbackUsed = scanResult?.FallbackUsed ?? false;
            result.ScanFallbackReason = GetChartScanFailureReason(scanResult);
            scanCompleted?.Invoke();
            return result;
        }
        bool bmsFileScanSucceeded = scanResult.Success;
        result.ScanFallbackUsed = scanResult.FallbackUsed;
        result.ScanFallbackReason = scanResult.FallbackReason ?? string.Empty;
        // 解除は今回の最終範囲と保存行から再導出します。同値再保存・再起動でも履歴は不要です。LR2のfolder探索より前に判定します。
        if (ShouldSkipEmptyScanWithExistingDb(scanResult, currentFiles, currentBmsonSongs, out int existingBmsCount, out int existingBmsonCount))
        {
            bool IsProtected(ChartFile chart) => chart != null && !string.IsNullOrWhiteSpace(chart.Path)
                && (effectiveSearchRoots == null || effectiveSearchRoots.Any(root =>
                    LongPathFileSystem.IsSameOrDescendantDirectoryPath(chart.Path, root)));
            ChartFile[] existingRows = [.. (currentFiles ?? []).Concat(currentBmsonSongs ?? [])
                .Where(chart => chart != null && !string.IsNullOrWhiteSpace(chart.Path))];
            if (!existingRows.Any(chart => !IsProtected(chart)))
            {
                stopwatchScan.Stop();
                result.ScanElapsedMs = stopwatchScan.ElapsedMilliseconds + (result.PrefetchedScanUsed ? prefetchedScanElapsedMs : 0L);
                result.EmptyScanWithExistingDbSkipped = true;
                result.EmptyScanWithExistingDbSkipReason = CreateEmptyScanSkipReason(scanResult, existingBmsCount, existingBmsonCount);
                scanCompleted?.Invoke();
                logInstallPerformance?.Invoke("song_tbl_file_check skipped"
                    + " reason=empty_scan_with_existing_db"
                    + " existing_bms=" + existingBmsCount
                    + " existing_bmson=" + existingBmsonCount
                    + " fallback_used=" + result.ScanFallbackUsed.ToString().ToLowerInvariant()
                    + " fallback_reason=" + (string.IsNullOrWhiteSpace(result.ScanFallbackReason) ? string.Empty : result.ScanFallbackReason)
                    + " native_bridge_reason=" + (string.IsNullOrWhiteSpace(scanResult.NativeBridgeReason) ? string.Empty : scanResult.NativeBridgeReason));
                return result;
            }
            if (existingRows.Any(IsProtected))
            {
                result.EmptyScanWithExistingDbSkipReason = CreateEmptyScanSkipReason(scanResult, existingBmsCount, existingBmsonCount);
                logInstallPerformance?.Invoke("song_tbl_file_check protected reason=empty_scan_with_existing_db " + result.EmptyScanWithExistingDbSkipReason);
                result.ApplicationOutcome = FileScanApplicationOutcome.AppliedWithProtectedRows;
                result.ProtectedSearchRoots = effectiveSearchRoots;
            }
        }
        if (bmsFileScanSucceeded && result.ApplicationOutcome != FileScanApplicationOutcome.AppliedWithProtectedRows)
        {
            result.Lr2ScanSurfaceAvailable = true;
            ApplyLr2FolderScanSurface(
                result,
                options,
                lr2FolderDiscoveryRootDirectories,
                lr2BuiltinCustomFolderSettings,
                lr2FolderExcludedDirectories,
                logEverythingScan,
                everythingNative,
                rootFileEnumerator);
        }
        stopwatchScan.Stop();
        scanCompleted?.Invoke();
        ChartScanResult mergedScanResult = scanResult.Result;
        long bmsonScanElapsedMs = 0L;
        if (executeBmsonScan != null)
        {
            var stopwatchBmsonScan = Stopwatch.StartNew();
            ChartScanExecutionResult bmsonScanResult = executeBmsonScan();
            stopwatchBmsonScan.Stop();
            bmsonScanElapsedMs = stopwatchBmsonScan.ElapsedMilliseconds;
            if (!IsAuthoritativeChartScan(bmsonScanResult))
            {
                result.ScanFallbackUsed = result.ScanFallbackUsed || (bmsonScanResult?.FallbackUsed ?? false);
                result.ScanFallbackReason = GetChartScanFailureReason(bmsonScanResult);
                return result;
            }
            mergedScanResult = MergeScanResults(scanResult.Result, bmsonScanResult.Result);
            result.ScanFallbackUsed = result.ScanFallbackUsed || bmsonScanResult.FallbackUsed;
            if (string.IsNullOrWhiteSpace(result.ScanFallbackReason))
            {
                result.ScanFallbackReason = bmsonScanResult.FallbackReason ?? string.Empty;
            }
        }
        fileDiffStarted?.Invoke();
        result.ScanElapsedMs = stopwatchScan.ElapsedMilliseconds + bmsonScanElapsedMs + (result.PrefetchedScanUsed ? prefetchedScanElapsedMs : 0L);
        result.NativeBridgeMs = scanResult.NativeBridgeMs;
        result.NativeBridgeReason = scanResult.NativeBridgeReason ?? string.Empty;
        result.ManagedDecodeMs = scanResult.ManagedDecodeMs;
        result.ManagedMaterializeMs = scanResult.ManagedMaterializeMs;
        result.BridgeRawBufferBytes = scanResult.BridgeRawBufferBytes;
        bool canUseNativeResourceIndex = executeBmsonScan == null && scanResult.ResourceIndex != null && ReferenceEquals(mergedScanResult, scanResult.Result);
        result.NextResourceIndex = canUseNativeResourceIndex
            ? scanResult.ResourceIndex
            : LibraryResourceIndex.CreateFromScanResult(mergedScanResult);
        result.NextDirectoryResourceLookupCache = result.NextResourceIndex.DirectoryLookupCache;
        result.ResourceIndexBuildMs = result.NextResourceIndex.BuildMs;
        result.DirhashBuildMs = result.NextResourceIndex.BuildMs;
        result.ResourceLookupCacheMs = result.NextResourceIndex.ResourceLookupMs;
        ulong audioResourceKeyEntryCount = canUseNativeResourceIndex ? scanResult.AudioResourceKeyHashCount : CountHashEntries(mergedScanResult.AudioRelativePathHashesByChartDirectory);
        ulong imageResourceKeyEntryCount = canUseNativeResourceIndex ? scanResult.ImageResourceKeyHashCount : CountHashEntries(mergedScanResult.ImageRelativePathHashesByChartDirectory);
        ulong movieResourceKeyEntryCount = canUseNativeResourceIndex ? scanResult.MovieResourceKeyHashCount : CountHashEntries(mergedScanResult.MovieRelativePathHashesByChartDirectory);
        ulong chartRelativeKeyCount = audioResourceKeyEntryCount + imageResourceKeyEntryCount + movieResourceKeyEntryCount;
        logInstallPerformance?.Invoke("resource_index_build source=" + (result.NextResourceIndex.Source ?? "managed")
            + " directories=" + result.NextResourceIndex.DirectoryCount
            + " chartRelativeKeys=" + chartRelativeKeyCount
            + " reverseLookupKeys=" + (result.NextDirectoryResourceLookupCache?.CategoryReverseLookupEntryCount ?? 0)
            + " reverseLookupSource=" + (string.Equals(result.NextResourceIndex.Source, "native_canonical", StringComparison.OrdinalIgnoreCase) ? "native" : "managed")
            + " buildMs=" + result.ResourceIndexBuildMs
            + " lookupMs=" + result.ResourceLookupCacheMs
            + " nativePackMs=" + scanResult.PackMs
            + " managedMaterializeMs=" + result.ManagedMaterializeMs
            + " payloadBytes=" + result.BridgeRawBufferBytes);
        result.AudioResourceKeyHashEntryCount = audioResourceKeyEntryCount;
        result.ImageResourceKeyHashEntryCount = imageResourceKeyEntryCount;
        result.MovieResourceKeyHashEntryCount = movieResourceKeyEntryCount;

        if (bmsFileScanSucceeded && result.ApplicationOutcome != FileScanApplicationOutcome.AppliedWithProtectedRows)
        {
            result.Lr2ScanNormalFolderDirectoryPaths = Lr2NormalFolderDbSyncService.CreateDirectoryMetadataTargetsFromNormalizedDirectories(
                lr2NormalFolderSyncRootDirectories,
                mergedScanResult.ChartDirectories ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            result.Lr2ScanDirectoryEntries = new Dictionary<string, RootFileEnumerationEntry>(
                mergedScanResult.DirectoryEntriesByPath ?? new Dictionary<string, RootFileEnumerationEntry>(StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase);
            result.Lr2ScanNormalFolderDirectoryEntries = Lr2FolderDirectoryEnumerationService.CreateEntriesFromSurface(
                result.Lr2ScanDirectoryEntries,
                result.Lr2ScanNormalFolderDirectoryPaths);
            result.Lr2ScanFolderInfoFilePaths = [.. (mergedScanResult.FolderInfoFilePaths ?? [])
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)];
            result.Lr2ScanFolderInfoFileEntries = new Dictionary<string, RootFileEnumerationEntry>(
                mergedScanResult.FolderInfoFileEntriesByPath ?? new Dictionary<string, RootFileEnumerationEntry>(StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase);
            result.Lr2ScanTextFileDirectories = [.. (mergedScanResult.ChartDirectoriesWithTextFiles ?? [])
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)];
        }
        // 保護付き部分解除でもルート表記はDB確定前に保存します。完全LR2投影の準備は呼出し側が開始しません。
        if (bmsFileScanSucceeded)
        {
            fileScanReadyToCommit?.Invoke(result);
        }
        result.DirectoryCount = result.NextDirectoryResourceLookupCache?.Count ?? 0;

        fileScanParseCommitOwner.ApplyFileDiff(
            dbGateway,
            options,
            currentFiles,
            currentBmsonSongs,
            mergedScanResult,
            bmsFileScanSucceeded,
            result,
            logEverythingScan,
            reportParseProgress,
            logInstallPerformance,
            logInstallPerformanceWarn,
            inlineChartInfoRowsCommitted,
            protectExistingBmsRowsFromLr2SongDbSyncMigration,
            catalogProjectionApplied, result.ProtectedSearchRoots,
            captureLr2SongDbSyncInput: captureLr2SongDbSyncInput && options?.OperationModeLR2DB == true && result.Lr2ScanSurfaceAvailable);

        Lr2NormalFolderSyncScope normalScope = Lr2NormalFolderSyncScopeBuilder.CreateForFileDiff(
            lr2NormalFolderSyncRootDirectories, result.Lr2ScanNormalFolderDirectoryPaths);
        SyncLr2NormalFoldersIfEnabled(
            dbGateway,
            options,
            lr2NormalFolderSyncRootDirectories,
            normalScope,
            result.Lr2ScanDirectoryEntries,
            mergedScanResult.FolderInfoFilePaths,
            mergedScanResult.FolderInfoFileEntriesByPath,
            result,
            logInstallPerformance,
            logInstallPerformanceWarn,
            bmsFileScanSucceeded && result.ApplicationOutcome != FileScanApplicationOutcome.AppliedWithProtectedRows, enterNormalFolderMutation, result.Lr2ScanLr2FolderFilePaths,
            folderTableSnapshot, generatedAtUtc ?? DateTime.UtcNow, lr2FolderExcludedDirectories);

        if (result.ApplicationOutcome != FileScanApplicationOutcome.AppliedWithProtectedRows)
        {
            result.ApplicationOutcome = FileScanApplicationOutcome.Applied;
        }
        logInstallPerformance?.Invoke("song_tbl_file_check_result result=applied"
            + " checkedCharts=" + (result.BmsPathCount + result.BmsonPathCount)
            + " checkedBms=" + result.BmsPathCount
            + " checkedBmson=" + result.BmsonPathCount
            + " parseTargets=" + (result.BmsAddedTargetCount + result.BmsonUpsertTargetCount)
            + " bmsUpserted=" + result.DbCommitBmsChangedCount
            + " bmsDeleted=" + result.DeletedPaths.Count
            + " bmsDateUpdated=" + result.BmsDateOnlyUpdateCount
            + " bmsTextUpdated=" + result.BmsTextOnlyUpdateCount
            + " bmsonUpserted=" + result.AddedBmsonSongs.Count
            + " bmsonDeleted=" + result.DeletedBmsonPaths.Count
            + " fileFailures=" + result.FileScanFailures.Count
            + " dbCommitChunks=" + result.DbCommitChunks
            + " dbCommitMs=" + (result.DbCommitChunks > 0 ? result.DbCommitMs.ToString() : "not_applied"));
        string nativeBridgeTime = scanResult.NativeBridgeUsed ? result.NativeBridgeMs.ToString() : "not_used";
        logInstallPerformance?.Invoke(
            "song_tbl_file_check_breakdown scan_ms=" + result.ScanElapsedMs
            + " native_bridge_used=" + scanResult.NativeBridgeUsed.ToString().ToLowerInvariant()
            + " native_bridge_ms=" + nativeBridgeTime
            + " native_bridge_reason=" + (string.IsNullOrWhiteSpace(result.NativeBridgeReason) ? string.Empty : result.NativeBridgeReason)
            + " fallback_used=" + result.ScanFallbackUsed.ToString().ToLowerInvariant()
            + " fallback_reason=" + (string.IsNullOrWhiteSpace(result.ScanFallbackReason) ? string.Empty : result.ScanFallbackReason)
            + " managed_decode_ms=" + result.ManagedDecodeMs
            + " managed_materialize_ms=" + result.ManagedMaterializeMs
            + " bridge_raw_buffer_bytes=" + result.BridgeRawBufferBytes
            + " resource_index_build_ms=" + result.ResourceIndexBuildMs
            + " resource_index_lookup_ms=" + result.ResourceLookupCacheMs
            + " lazy_hash_cache_entries=" + (result.NextDirectoryResourceLookupCache?.LazyHashCacheEntryCount ?? 0)
            + " lazy_hash_build_ms=" + (result.NextDirectoryResourceLookupCache?.LazyHashBuildMs ?? 0L)
            + " lazy_hash_lookup_count=" + (result.NextDirectoryResourceLookupCache?.LazyHashLookupCount ?? 0L)
            + " diff_ms=" + result.DiffMs
            + " diff_current_index_ms=" + result.DiffCurrentIndexMs
            + " diff_scanned_split_ms=" + result.DiffScannedSplitMs
            + " diff_deleted_ms=" + result.DiffDeletedMs
            + " diff_bms_target_ms=" + result.DiffBmsTargetMs
            + " diff_bmson_target_ms=" + result.DiffBmsonTargetMs
            + " deleted_count=" + result.DeletedPaths.Count
            + " added_count=" + result.AddedFiles.Count
            + " bms_date_only_update_count=" + result.BmsDateOnlyUpdateCount
            + " bms_text_only_update_count=" + result.BmsTextOnlyUpdateCount
            + " bms_moved_hash_relink_count=" + result.BmsMovedHashRelinkCount
            + " bms_moved_hash_relink_ambiguous_count=" + result.BmsMovedHashRelinkAmbiguousCount
            + " bms_added_target_count=" + result.BmsAddedTargetCount
            + " bms_new_insert_path_count=" + result.NewlyInsertedBmsPaths.Count
            + " bms_legacy_existing_protected_count=" + result.BmsLegacyExistingProtectedCount
            + " bmson_deleted_count=" + result.DeletedBmsonPaths.Count
            + " bmson_upsert_count=" + result.AddedBmsonSongs.Count
            + " bmson_upsert_target_count=" + result.BmsonUpsertTargetCount
            + " bms_mtime_fallback_count=" + result.BmsMtimeFallbackCount
            + " bmson_mtime_fallback_count=" + result.BmsonMtimeFallbackCount
            + " file_diff_reader_degree=" + result.FileDiffReaderDegree
            + " file_diff_parser_degree=" + result.FileDiffParserDegree
            + " file_diff_post_parse_worker_degree=" + result.FileDiffPostParseWorkerDegree
            + " read_queue_capacity=" + result.ReadQueueCapacity
            + " parsed_queue_capacity=" + result.ParsedQueueCapacity
            + " post_parse_queue_capacity=" + result.PostParseQueueCapacity
            + " post_parse_result_queue_capacity=" + result.PostParseResultQueueCapacity
            + " commit_queue_capacity=" + result.CommitQueueCapacity
            + " commit_writer_queue_capacity=" + result.CommitWriterQueueCapacity
            + " commit_writer_queue_high_watermark=" + result.CommitWriterQueueHighWatermark
            + " commit_streaming_enabled=" + result.CommitStreamingEnabled.ToString().ToLowerInvariant()
            + " commit_streaming_barrier=" + (result.CommitStreamingBarrierReason ?? string.Empty)
            + " reader_output_wait_ms=" + result.ReaderOutputWaitMs
            + " parser_output_wait_ms=" + result.ParserOutputWaitMs
            + " post_parse_queue_wait_ms=" + result.PostParseQueueWaitMs
            + " post_parse_output_wait_ms=" + result.PostParseOutputWaitMs
            + " commit_queue_wait_ms=" + result.CommitQueueWaitMs
            + " commit_writer_queue_wait_ms=" + result.CommitWriterQueueWaitMs
            + " db_commit_first_chunk_start_ms=" + result.DbCommitFirstChunkStartMs
            + " post_parse_work_item_count=" + result.PostParseWorkItemCount
            + " post_parse_wall_ms=" + result.PostParseWallMs
            + " post_parse_max_item_ms=" + result.PostParseMaxItemMs
            + " newfile_parse_ms=" + result.NewFileParseMs
            + " bms_parse_ms=" + result.BmsParseMs
            + " bmson_parse_ms=" + result.BmsonParseMs
            + " file_diff_read_ms=" + result.FileDiffReadMs
            + " file_diff_digest_ms=" + result.FileDiffDigestMs
            + " file_diff_parse_ms=" + result.FileDiffParseMs
            + " snapshot_queue_high_watermark=" + result.SnapshotQueueHighWatermark
            + " inline_chart_info_target_count=" + result.InlineChartInfoTargetCount
            + " inline_chart_info_success_count=" + result.InlineChartInfoSuccessCount
            + " inline_chart_info_current_skipped_count=" + result.InlineChartInfoCurrentSkippedCount
            + " inline_chart_info_failure_skipped_count=" + result.InlineChartInfoFailureSkippedCount
            + " inline_chart_info_parse_failed_count=" + result.InlineChartInfoParseFailedCount
            + " inline_chart_info_failure_persisted_count=" + result.InlineChartInfoFailurePersistedCount
            + " inline_chart_info_failure_cleared_count=" + result.InlineChartInfoFailureClearedCount
            + " inline_chart_info_index_published_count=" + result.InlineChartInfoIndexPublishedCount
            + " inline_chart_info_parse_ms=" + result.InlineChartInfoParseMs
            + " inline_chart_info_wall_ms=" + result.InlineChartInfoWallMs
            + " inline_chart_info_batch_size=" + result.InlineChartInfoBatchSize
            + " inline_maintenance_degree=" + result.InlineMaintenanceDegree
            + " inline_maintenance_target_count=" + result.InlineMaintenanceTargetCount
            + " inline_maintenance_success_count=" + result.InlineMaintenanceSuccessCount
            + " inline_maintenance_failed_count=" + result.InlineMaintenanceFailedCount
            + " inline_maintenance_bms_count=" + result.InlineMaintenanceBmsCount
            + " inline_maintenance_bmson_count=" + result.InlineMaintenanceBmsonCount
            + " inline_maintenance_ms=" + result.InlineMaintenanceMs
            + " inline_maintenance_wall_ms=" + result.InlineMaintenanceWallMs
            + " inline_health_wall_ms=" + result.InlineHealthWallMs
            + " inline_encoding_wall_ms=" + result.InlineEncodingWallMs
            + " inline_encoding_reload_wall_ms=" + result.InlineEncodingReloadWallMs
            + " inline_encoding_reload_count=" + result.InlineEncodingReloadCount
            + " inline_encoding_detect_count=" + result.InlineEncodingDetectCount
            + " inline_encoding_fast_ascii_count=" + result.InlineEncodingFastAsciiCount
            + " inline_encoding_shift_jis_count=" + result.InlineEncodingShiftJisCount
            + " inline_encoding_shift_jis_question_count=" + result.InlineEncodingShiftJisQuestionCount
            + " inline_encoding_ks_c_5601_count=" + result.InlineEncodingKoreanCount
            + " inline_encoding_ks_c_5601_question_count=" + result.InlineEncodingKoreanQuestionCount
            + " inline_encoding_utf8_count=" + result.InlineEncodingUtf8Count
            + " inline_encoding_unknown_count=" + result.InlineEncodingUnknownCount
            + " inline_encoding_other_count=" + result.InlineEncodingOtherCount
            + " inline_encoding_max_item_ms=" + result.InlineEncodingMaxItemMs
            + " inline_bms_maintenance_wall_ms=" + result.InlineBmsMaintenanceWallMs
            + " inline_bmson_maintenance_wall_ms=" + result.InlineBmsonMaintenanceWallMs
            + " inline_maintenance_cache_hit=" + result.InlineMaintenanceCacheHitCount
            + " inline_maintenance_resource_index_hit=" + result.InlineMaintenanceResourceIndexHitCount
            + " inline_maintenance_resource_set_cache_hit=" + result.InlineMaintenanceResourceSetCacheHitCount
            + " inline_maintenance_file_exists_fallback=" + result.InlineMaintenanceFileExistsFallbackCount
            + " inline_maintenance_shared_resource_cache_entries=" + result.InlineMaintenanceSharedResourceCacheEntries
            + " inline_maintenance_resource_set_cache_entries=" + result.InlineMaintenanceResourceSetCacheEntries
            + " parse_read_bytes_estimate=" + result.ParseReadBytesEstimate
            + " apply_ms=" + result.ApplyMs
            + " db_commit_ms=" + result.DbCommitMs
            + " db_commit_apply_ms=" + result.DbCommitApplyMs
            + " db_commit_schema_ms=" + result.DbCommitSchemaMs
            + " db_commit_bms_delete_ms=" + result.DbCommitBmsDeleteMs
            + " db_commit_bms_date_update_ms=" + result.DbCommitBmsDateUpdateMs
            + " db_commit_bms_upsert_ms=" + result.DbCommitBmsUpsertMs
            + " db_commit_bms_changed=" + result.DbCommitBmsChangedCount
            + " db_commit_bmson_delete_ms=" + result.DbCommitBmsonDeleteMs
            + " db_commit_bmson_upsert_ms=" + result.DbCommitBmsonUpsertMs
            + " db_commit_maintenance_upsert_ms=" + result.DbCommitMaintenanceUpsertMs
            + " db_commit_chart_info_ms=" + result.DbCommitChartInfoMs
            + " db_commit_sqlite_commit_ms=" + result.DbCommitSqliteCommitMs
            + " db_commit_chunks=" + result.DbCommitChunks
            + " db_commit_chunk_size=" + result.DbCommitChunkSize
            + " db_commit_max_chunk_ms=" + result.DbCommitMaxChunkMs
            + " instl_dst_cleanup_ms=" + result.InstlDstCleanupMs
            + " lr2_normal_folder_sync_executed=" + result.Lr2NormalFolderSyncExecuted.ToString().ToLowerInvariant()
            + " lr2_normal_folder_sync_failed=" + result.Lr2NormalFolderSyncFailed.ToString().ToLowerInvariant()
            + " lr2_normal_folder_generated=" + result.Lr2NormalFolderGeneratedCount
            + " lr2_normal_folder_upserted=" + result.Lr2NormalFolderUpsertedCount
            + " lr2_normal_folder_deleted=" + result.Lr2NormalFolderDeletedCount
            + " lr2_normal_folder_skipped_unsupported=" + result.Lr2NormalFolderSkippedUnsupportedPathCount
            + " lr2_normal_folder_skipped_missing_metadata=" + result.Lr2NormalFolderSkippedMissingMetadataCount
            + " lr2_normal_folder_skipped_incompatible_chart=" + result.Lr2NormalFolderSkippedIncompatibleChartPathCount
            + " lr2_normal_folder_metadata_requested=" + result.Lr2NormalFolderMetadataRequestedDirectoryCount
            + " lr2_normal_folder_metadata_resolved=" + result.Lr2NormalFolderMetadataResolvedDirectoryCount
            + " lr2_normal_folderinfo_candidates=" + result.Lr2NormalFolderInfoCandidateCount
            + " lr2_normal_folderinfo_applied=" + result.Lr2NormalFolderInfoAppliedCount
            + " lr2_normal_folderinfo_read_failures=" + result.Lr2NormalFolderInfoReadFailureCount
            + " lr2_normal_folder_sync_ms=" + result.Lr2NormalFolderSyncMs);
        logInstallPerformance?.Invoke(
            "song_tbl_file_check_cache_counts chartDirs=" + result.DirectoryCount
            + " audioResourceKeyEntries=" + result.AudioResourceKeyHashEntryCount
            + " imageResourceKeyEntries=" + result.ImageResourceKeyHashEntryCount
            + " movieResourceKeyEntries=" + result.MovieResourceKeyHashEntryCount);
        logEverythingScan?.Invoke("bms_scan totalMs=" + result.ScanElapsedMs
            + " nativeBridgeUsed=" + scanResult.NativeBridgeUsed.ToString().ToLowerInvariant()
            + " nativeBridgeMs=" + nativeBridgeTime
            + " managedDecodeMs=" + result.ManagedDecodeMs
            + " managedMaterializeMs=" + result.ManagedMaterializeMs
            + " resourceIndexBuildMs=" + result.ResourceIndexBuildMs
            + " resourceIndexLookupMs=" + result.ResourceLookupCacheMs
            + " bridgeReason=" + (string.IsNullOrWhiteSpace(result.NativeBridgeReason) ? string.Empty : result.NativeBridgeReason)
            + " fallback=" + result.ScanFallbackUsed.ToString().ToLowerInvariant()
            + " fallbackReason=" + (string.IsNullOrWhiteSpace(result.ScanFallbackReason) ? string.Empty : result.ScanFallbackReason)
            + " bmsPaths=" + result.BmsPathCount
            + " dirs=" + result.DirectoryCount
            + " prefetched=" + result.PrefetchedScanUsed.ToString().ToLowerInvariant());
        return result;
    }

    private static void ApplyLr2FolderScanSurface(
        SongTableFileCheckResult result,
        BmsLibraryOptionsSnapshot options,
        IEnumerable<string> rootDirectories,
        Lr2BuiltinCustomFolderSettings builtinCustomFolderSettings,
        IEnumerable<string> excludedDirectories,
        Action<string> logEverythingScan,
        EverythingNative everythingNative,
        IRootFileEnumerator rootFileEnumerator)
    {
        if (result == null
            || options?.OperationModeLR2DB != true)
        {
            return;
        }

        List<string> lr2FolderDiscoveryDirectories = Lr2FolderFileDiscoveryService.CreateDiscoveryDirectories(
            rootDirectories,
            new[] { options.LR2CustomFolderOutputBaseDir }.Concat(options.LR2CustomFolderAdditionalOutputBaseDirs ?? []),
            options.LR2CustomFolderOutputBaseDirRootType,
            Lr2FolderFileDiscoveryService.CreateBuiltinFolderSourceDirectories(options.LR2RootPath));
        Lr2FolderFileCandidateSnapshot candidates = Lr2FolderFileDiscoveryService.CreateFileCandidates(
            lr2FolderDiscoveryDirectories,
            options.LR2RootPath,
            builtinCustomFolderSettings ?? new Lr2BuiltinCustomFolderSettings(0, 24, false),
            logEverythingScan,
            everythingNative,
            excludedDirectories,
            rootFileEnumerator);

        result.Lr2ScanLr2FolderDiscoveryDirectories = lr2FolderDiscoveryDirectories;
        result.Lr2ScanLr2FolderFilePaths = candidates.Paths;
        result.Lr2ScanLr2FolderFileEntries = candidates.EntriesByPath;
        result.Lr2ScanLr2FolderFileDiscoveryComplete = candidates.DiscoveryComplete;
        IReadOnlyList<string> excludedDirectoryList = [.. (excludedDirectories ?? [])
            .Where(directory => !string.IsNullOrWhiteSpace(directory))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(directory => directory, StringComparer.OrdinalIgnoreCase)];
        int excludedDirectoryCount = excludedDirectoryList.Count;
        result.Lr2ScanLr2FolderCandidatesAlreadyFiltered = excludedDirectoryCount > 0;
        result.Lr2ScanLr2FolderAppManagedScopeDirectoryCount = excludedDirectoryCount;
        result.Lr2ScanLr2FolderAppManagedScopeDirectories = excludedDirectoryList;
    }

    private static void SyncLr2NormalFoldersIfEnabled(
        BmsLibraryDbGateway dbGateway,
        BmsLibraryOptionsSnapshot options,
        IEnumerable<string> rootDirectories,
        Lr2NormalFolderSyncScope syncInput,
        IReadOnlyDictionary<string, RootFileEnumerationEntry> directoryEntrySurface,
        IEnumerable<string> folderInfoFilePaths,
        IReadOnlyDictionary<string, RootFileEnumerationEntry> folderInfoFileEntries,
        SongTableFileCheckResult result,
        Action<string> logInstallPerformance,
        Action<string> logInstallPerformanceWarn,
        bool scanCompletedSuccessfully,
        Func<Lr2NormalFolderSyncScope, IReadOnlyCollection<string>, IDisposable> enterNormalFolderMutation,
        IEnumerable<string> scannedCustomPaths,
        Lr2FolderTableSnapshot folderTableSnapshot,
        DateTime generatedAtUtc,
        IEnumerable<string> managedOutputDirectories)
    {
        if (dbGateway == null
            || result == null
            || options?.OperationModeLR2DB != true)
        {
            return;
        }

        List<string> roots = [.. (rootDirectories ?? [])
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        if (roots.Count == 0)
        {
            return;
        }
        if (!scanCompletedSuccessfully)
        {
            logInstallPerformance?.Invoke("lr2_normal_folder_sync skipped reason=incomplete_scan");
            return;
        }
        result.Lr2NormalFolderSyncExecuted = true;
        try
        {
            ArgumentNullException.ThrowIfNull(folderTableSnapshot);
            IReadOnlyList<string> candidateCustomPaths = Lr2NormalFolderDbSyncService.CaptureCustomDependencyCandidates(
                folderTableSnapshot, roots);
            if (candidateCustomPaths.Count > 0 && !result.Lr2ScanLr2FolderFileDiscoveryComplete)
            { throw new Lr2FolderTableProjectionIncompleteException("LR2 folder file discovery did not produce a complete surface."); }
            var scannedCustomSet = new HashSet<string>(scannedCustomPaths ?? [], StringComparer.OrdinalIgnoreCase);
            IReadOnlyCollection<string> remainingCustomParents = [.. candidateCustomPaths
                .Select(path => scannedCustomSet.TryGetValue(path, out string scannedPath) ? scannedPath : null)
                .Where(path => path != null)
                .Select(Lr2FolderPath.SafeGetDirectoryName).Distinct(StringComparer.Ordinal)];
            // 譜面由来のroot・祖先は走査面から確定済みです。全譜面や同じdirectoryから再展開しません。
            IReadOnlyCollection<string> directoryMetadataTargets = [.. syncInput.DirectoryPaths
                .Concat(Lr2NormalFolderDbSyncService.CreateDirectoryMetadataTargetsFromDirectories(roots, remainingCustomParents))
                .Concat(Lr2NormalFolderDbSyncService.CreateDirectoryMetadataTargetsFromDirectories(roots,
                    (folderInfoFilePaths ?? []).Select(Lr2FolderPath.SafeGetDirectoryName)))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)];
            using IDisposable mutation = enterNormalFolderMutation?.Invoke(syncInput, directoryMetadataTargets);
            using LR2SongDBExtended songDb = dbGateway.OpenSongDb();
            IReadOnlyDictionary<string, RootFileEnumerationEntry> directoryEntries = Lr2FolderDirectoryEnumerationService.CreateEntriesFromSurface(
                directoryEntrySurface,
                directoryMetadataTargets);
            Lr2NormalFolderDbSyncResult syncResult = Lr2NormalFolderDbSyncService.Sync(songDb, new Lr2NormalFolderDbSyncRequest
            {
                RootDirectories = roots,
                DirectoryPaths = directoryMetadataTargets,
                FolderInfoFilePaths = [.. (folderInfoFilePaths ?? [])],
                FolderInfoFileEntries = folderInfoFileEntries ?? new Dictionary<string, RootFileEnumerationEntry>(StringComparer.OrdinalIgnoreCase),
                DirectoryLastWriteTimeUtcResolver = CreateLastWriteTimeResolver(directoryEntries),
                PruneScopeDirectories = syncInput.PruneScopeDirectories,
                PruneExactDirectories = syncInput.PruneExactDirectories,
                PruneExcludedDirectories = [.. managedOutputDirectories ?? []],
                AllowPrune = syncInput.PruneScopeDirectories.Count > 0 || syncInput.PruneExactDirectories.Count > 0,
                FolderTableSnapshot = folderTableSnapshot,
                GeneratedAtUtc = generatedAtUtc
            });
            ApplyLr2NormalFolderSyncResult(result, syncResult);
            logInstallPerformance?.Invoke("lr2_normal_folder_sync done generated=" + syncResult.GeneratedCount
                + " upserted=" + syncResult.UpsertedCount
                + " deleted=" + syncResult.DeletedCount
                + " directoryPaths=" + syncInput.DirectoryPaths.Count
                + " pruneScopes=" + syncInput.PruneScopeDirectories.Count
                + " exactPrunes=" + syncInput.PruneExactDirectories.Count
                + " skippedUnsupported=" + syncResult.SkippedUnsupportedPathCount
                + " skippedMissingMetadata=" + syncResult.SkippedMissingMetadataCount
                + " skippedIncompatibleChart=" + syncResult.SkippedIncompatibleChartPathCount
                + " metadataRequested=" + syncResult.MetadataRequestedDirectoryCount
                + " metadataResolved=" + syncResult.MetadataResolvedDirectoryCount
                + " folderInfoCandidates=" + syncResult.FolderInfoCandidateCount
                + " folderInfoApplied=" + syncResult.FolderInfoAppliedCount
                + " folderInfoReadFailures=" + syncResult.FolderInfoReadFailureCount
                + " targetBuildMs=" + syncResult.TargetBuildMs
                + " metadataBuildMs=" + syncResult.MetadataBuildMs
                + " existingReadMs=" + syncResult.ExistingReadMs
                + " rowGenerateMs=" + syncResult.RowGenerateMs
                + " planMs=" + syncResult.PlanMs
                + " writeMs=" + syncResult.WriteMs
                + " elapsedMs=" + syncResult.ElapsedMs);
        }
        catch (Exception ex)
        {
            result.Lr2NormalFolderSyncFailed = true;
            result.Lr2NormalFolderSyncFailureReason = ex.Message ?? ex.GetType().Name;
            logInstallPerformanceWarn?.Invoke("lr2_normal_folder_sync failed reason=" + QuoteLogValue(result.Lr2NormalFolderSyncFailureReason));
        }
    }

    private static Func<string, DateTime?> CreateLastWriteTimeResolver(
        IReadOnlyDictionary<string, RootFileEnumerationEntry> entriesByPath)
    {
        if (entriesByPath == null || entriesByPath.Count == 0)
        {
            return null;
        }

        return path =>
        {
            string key = Lr2FolderPath.NormalizeDirectoryPath(path);
            return !string.IsNullOrWhiteSpace(key)
                && entriesByPath.TryGetValue(key, out RootFileEnumerationEntry entry)
                    ? entry.LastWriteTimeUtc
                    : null;
        };
    }

    private static void ApplyLr2NormalFolderSyncResult(SongTableFileCheckResult result, Lr2NormalFolderDbSyncResult syncResult)
    {
        result.Lr2NormalFolderGeneratedCount = syncResult.GeneratedCount;
        result.Lr2NormalFolderUpsertedCount = syncResult.UpsertedCount;
        result.Lr2NormalFolderDeletedCount = syncResult.DeletedCount;
        result.Lr2NormalFolderSkippedUnsupportedPathCount = syncResult.SkippedUnsupportedPathCount;
        result.Lr2NormalFolderSkippedMissingMetadataCount = syncResult.SkippedMissingMetadataCount;
        result.Lr2NormalFolderSkippedIncompatibleChartPathCount = syncResult.SkippedIncompatibleChartPathCount;
        result.Lr2NormalFolderMetadataRequestedDirectoryCount = syncResult.MetadataRequestedDirectoryCount;
        result.Lr2NormalFolderMetadataResolvedDirectoryCount = syncResult.MetadataResolvedDirectoryCount;
        result.Lr2NormalFolderInfoCandidateCount = syncResult.FolderInfoCandidateCount;
        result.Lr2NormalFolderInfoAppliedCount = syncResult.FolderInfoAppliedCount;
        result.Lr2NormalFolderInfoReadFailureCount = syncResult.FolderInfoReadFailureCount;
        result.Lr2NormalFolderSyncMs = syncResult.ElapsedMs;
    }


    private static bool ShouldSkipEmptyScanWithExistingDb(
        ChartScanExecutionResult scanResult,
        IEnumerable<ChartFile> currentFiles,
        IEnumerable<ChartFile> currentBmsonSongs,
        out int existingBmsCount,
        out int existingBmsonCount)
    {
        existingBmsCount = 0;
        existingBmsonCount = 0;
        if (scanResult?.Success != true
            || !scanResult.IsComplete
            || scanResult.Result == null
            || !IsEverythingOrFallbackScanSource(scanResult.ScanSource)
            || (scanResult.Result.ChartFilePaths?.Count ?? 0) > 0)
        {
            return false;
        }

        existingBmsCount = CountExistingBmsPaths(currentFiles);
        existingBmsonCount = CountExistingBmsonPaths(currentBmsonSongs);
        return existingBmsCount > 0 || existingBmsonCount > 0;
    }

    private static int CountExistingBmsPaths(IEnumerable<ChartFile> currentFiles)
    {
        int count = 0;
        foreach (ChartFile file in currentFiles ?? [])
        {
            if (file != null && !string.IsNullOrWhiteSpace(file.Path))
            {
                count++;
            }
        }
        return count;
    }

    private static int CountExistingBmsonPaths(IEnumerable<ChartFile> currentBmsonSongs)
    {
        int count = 0;
        foreach (ChartFile song in currentBmsonSongs ?? [])
        {
            if (song != null && !string.IsNullOrWhiteSpace(song.Path))
            {
                count++;
            }
        }
        return count;
    }

    private static bool IsEverythingOrFallbackScanSource(ChartScanSource? scanSource)
    {
        return scanSource == ChartScanSource.Everything
            || scanSource == ChartScanSource.Fallback;
    }

    private static string CreateEmptyScanSkipReason(
        ChartScanExecutionResult scanResult,
        int existingBmsCount,
        int existingBmsonCount)
    {
        string scanSource = scanResult?.ScanSource?.ToString().ToLowerInvariant() ?? "unknown";
        string nativeBridgeReason = string.IsNullOrWhiteSpace(scanResult?.NativeBridgeReason)
            ? string.Empty
            : scanResult.NativeBridgeReason;
        string reason = "empty_scan_with_existing_db"
            + ":existingBms=" + existingBmsCount
            + ":existingBmson=" + existingBmsonCount
            + ":scanSource=" + scanSource
            + (scanResult?.ScanSource == ChartScanSource.Fallback
                ? ":fallbackReason=" + (string.IsNullOrWhiteSpace(scanResult.FallbackReason) ? "unknown" : scanResult.FallbackReason)
                : string.Empty)
            + (string.IsNullOrWhiteSpace(nativeBridgeReason) ? string.Empty : ":nativeBridgeReason=" + nativeBridgeReason);
        return reason;
    }

    private static long TicksToMilliseconds(long ticks)
    {
        return (long)(ticks * 1000.0 / Stopwatch.Frequency);
    }

    private static string QuoteLogValue(string value)
    {
        if (value == null)
        {
            return "\"\"";
        }
        return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ") + "\"";
    }

    private static long SaturatingAdd(long left, long right)
    {
        if (left >= long.MaxValue || right >= long.MaxValue || long.MaxValue - left < right)
        {
            return long.MaxValue;
        }
        return left + right;
    }

    private static ChartScanResult MergeScanResults(params ChartScanResult[] scanResults)
    {
        var merged = new ChartScanResult();
        foreach (ChartScanResult scanResult in scanResults.Where(scanResult => scanResult != null))
        {
            merged.ChartFilePaths.UnionWith(scanResult.ChartFilePaths ?? new HashSet<string>(StringComparer.Ordinal));
            MergeFileEntryDictionary(merged.ChartFileEntriesByPath, scanResult.ChartFileEntriesByPath);
            merged.ChartDirectories.UnionWith(scanResult.ChartDirectories ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            merged.ChartDirectoriesWithTextFiles.UnionWith(scanResult.ChartDirectoriesWithTextFiles ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            merged.FolderInfoFilePaths.UnionWith(scanResult.FolderInfoFilePaths ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            MergeFileEntryDictionary(merged.DirectoryEntriesByPath, scanResult.DirectoryEntriesByPath);
            MergeFileEntryDictionary(merged.TextFileEntriesByPath, scanResult.TextFileEntriesByPath);
            MergeFileEntryDictionary(merged.FolderInfoFileEntriesByPath, scanResult.FolderInfoFileEntriesByPath);
            MergeHashDictionary(merged.AudioRelativePathHashesByChartDirectory, scanResult.AudioRelativePathHashesByChartDirectory);
            MergeHashDictionary(merged.ImageRelativePathHashesByChartDirectory, scanResult.ImageRelativePathHashesByChartDirectory);
            MergeHashDictionary(merged.MovieRelativePathHashesByChartDirectory, scanResult.MovieRelativePathHashesByChartDirectory);
            MergeHashDictionary(merged.SelfOwnedAudioRelativePathHashesByChartDirectory, scanResult.SelfOwnedAudioRelativePathHashesByChartDirectory);
            MergeHashDictionary(merged.SelfOwnedImageRelativePathHashesByChartDirectory, scanResult.SelfOwnedImageRelativePathHashesByChartDirectory);
            MergeHashDictionary(merged.SelfOwnedMovieRelativePathHashesByChartDirectory, scanResult.SelfOwnedMovieRelativePathHashesByChartDirectory);
        }
        merged.ResourceHashArraysAreSortedDistinct = true;
        return merged;
    }

    private static bool IsAuthoritativeChartScan(ChartScanExecutionResult scanResult)
    {
        return scanResult != null
            && scanResult.Success
            && scanResult.IsComplete
            && scanResult.Result != null;
    }

    private static string GetChartScanFailureReason(ChartScanExecutionResult scanResult)
    {
        if (scanResult == null)
        {
            return "scan_result_missing";
        }
        if (!string.IsNullOrWhiteSpace(scanResult.IncompleteReason))
        {
            return scanResult.IncompleteReason;
        }
        if (!string.IsNullOrWhiteSpace(scanResult.ErrorReason))
        {
            return scanResult.ErrorReason;
        }
        return scanResult.Success ? "scan_incomplete" : "scan_failed";
    }

    private static void MergeFileEntryDictionary(
        Dictionary<string, RootFileEnumerationEntry> destination,
        Dictionary<string, RootFileEnumerationEntry> source)
    {
        if (destination == null || source == null)
        {
            return;
        }

        foreach (KeyValuePair<string, RootFileEnumerationEntry> item in source)
        {
            if (string.IsNullOrWhiteSpace(item.Key) || item.Value == null)
            {
                continue;
            }

            destination[item.Key] = item.Value;
        }
    }

    private static void MergeHashDictionary(Dictionary<string, uint[]> destination, Dictionary<string, uint[]> source)
    {
        foreach (KeyValuePair<string, uint[]> item in source ?? new Dictionary<string, uint[]>(StringComparer.OrdinalIgnoreCase))
        {
            if (!destination.TryGetValue(item.Key, out uint[] existing) || existing == null || existing.Length == 0)
            {
                destination[item.Key] = [.. (item.Value ?? []).Distinct().OrderBy(hash => hash)];
                continue;
            }
            if (item.Value == null || item.Value.Length == 0)
            {
                continue;
            }
            destination[item.Key] = [.. existing.Concat(item.Value).Distinct().OrderBy(hash => hash)];
        }
    }

    private static ulong CountHashEntries(Dictionary<string, uint[]> hashesByDirectory)
    {
        ulong count = 0UL;
        foreach (uint[] hashes in hashesByDirectory?.Values ?? Enumerable.Empty<uint[]>())
        {
            count += (ulong)(hashes?.Length ?? 0);
        }
        return count;
    }

    public ChartDigestBackfillResult BackfillChartDigests(
        BmsLibraryDbGateway dbGateway,
        IEnumerable<ChartFile> currentFiles,
        Action<int, int, string> reportProgress = null,
        Action<string> logInstallPerformance = null)
    {
        var result = new ChartDigestBackfillResult();
        if (dbGateway == null)
        {
            return result;
        }
        var stopwatchTotal = Stopwatch.StartNew();
        List<ChartFile> targetFiles = [.. (currentFiles ?? []).Where(file => file != null && !string.IsNullOrWhiteSpace(file.Md5) && string.IsNullOrWhiteSpace(file.Sha256) && !string.IsNullOrWhiteSpace(file.Path) && LongPathFileSystem.FileExists(file.Path))];
        result.TargetCount = targetFiles.Count;
        reportProgress?.Invoke(result.TargetCount, 0, string.Empty);
        if (targetFiles.Count == 0)
        {
            stopwatchTotal.Stop();
            result.TotalMs = stopwatchTotal.ElapsedMilliseconds;
            return result;
        }
        var stopwatchCompute = Stopwatch.StartNew();
        var completedFiles = new List<ChartFile>(targetFiles.Count);
        foreach (ChartFile file in targetFiles)
        {
            try
            {
                reportProgress?.Invoke(result.TargetCount, result.ProcessedCount, file.Path);
                completedFiles.Add(file with { Sha256 = ChartFileContentReader.ReadSnapshot(file.Path).Sha256 });
                result.BackfilledCount++;
            }
            catch
            {
                result.FailedCount++;
                result.FailedPaths.Add(file.Path);
            }
            finally
            {
                result.ProcessedCount++;
                reportProgress?.Invoke(result.TargetCount, result.ProcessedCount, file.Path);
            }
        }
        stopwatchCompute.Stop();
        result.ComputeMs = stopwatchCompute.ElapsedMilliseconds;
        var stopwatchDbCommit = Stopwatch.StartNew();
        if (completedFiles.Count > 0)
        {
            dbGateway.UpsertChartDigests(completedFiles);
            result.ChangedCharts.AddRange(completedFiles);
        }
        stopwatchDbCommit.Stop();
        result.DbCommitMs = stopwatchDbCommit.ElapsedMilliseconds;
        stopwatchTotal.Stop();
        result.TotalMs = stopwatchTotal.ElapsedMilliseconds;
        logInstallPerformance?.Invoke("chart_digest_backfill total=" + result.TargetCount + " success=" + result.BackfilledCount + " failed=" + result.FailedCount + " computeMs=" + result.ComputeMs + " dbCommitMs=" + result.DbCommitMs + " totalMs=" + result.TotalMs);
        return result;
    }

    /// <summary>
    /// 選択した情報源の通常成績・全履歴・期間実績と、過去日ランプに使う記録を同じ取得操作で用意します。
    /// 通常成績と履歴は別々に成否を判定し、正常0件・利用不可・失敗も今回の一組へ保持します。
    /// 複数DBをまたぐ原子的なsnapshotは保証せず、全接続を解放してから呼出元へ返します。
    /// </summary>
    /// <param name="dbGateway">LR2スコアDBの読取り窓口。</param>
    /// <param name="options">取得開始時に固定した取得元とその設定。未指定ならLR2を使います。</param>
    /// <returns>通常成績の状態と、独立した履歴・playerの結果を持つ取得組。一方の失敗で他方を破棄せず、別情報源へ代替しません。</returns>
    public ScoreTableLoadResult LoadScoreTable(BmsLibraryDbGateway dbGateway, BmsLibraryOptionsSnapshot options = null)
    {
        ScoreTableLoadResult result = LoadCurrentScoreTable(dbGateway, options);
        if (dbGateway == null)
        {
            return result;
        }
        if (result.ActiveScoreSource == ActiveScoreSource.Bmz)
        {
            result.Lr2PlayHistorySchemaCheckResult = CheckLr2PlayHistorySchemaForScoreLoad(dbGateway, options);
            BmzPlayHistoryReadResult history = new BmzPlayHistoryReader(dbGateway.DatabaseScope)
                .Read(result.BmzContext, result.ScoreDbPath);
            result.PlayHistorySnapshot = new(result.ActiveScoreSource, result.ScoreDbPath, bmz: history);
        }
        else if (result.ActiveScoreSource == ActiveScoreSource.Beatoraja)
        {
            result.Lr2PlayHistorySchemaCheckResult = CheckLr2PlayHistorySchemaForScoreLoad(dbGateway, options);
            BeatorajaPlayHistoryReadResult history = new BeatorajaPlayHistoryReader(dbGateway.DatabaseScope).Read(new BeatorajaPlayHistoryReadRequest
            {
                ScoreDbPath = result.ScoreDbPath,
                ScoresBySha256 = result.ScoresBySha256,
                FinalizationFilter = Lr2PlayHistoryFinalizationFilter.All
            });
            result.PlayHistorySnapshot = new(result.ActiveScoreSource, result.ScoreDbPath, beatoraja: history);
        }
        else
        {
            Lr2PlayHistoryReadResult history = new Lr2PlayHistoryReader(dbGateway.DatabaseScope).Read(new Lr2PlayHistoryReadRequest
            {
                ScoreDbPath = result.ScoreDbPath,
                IsLr2LinkedProfile = options?.OperationModeLR2DB ?? true,
                FinalizationFilter = Lr2PlayHistoryFinalizationFilter.All,
                AllowRepairableIndexRead = true,
                RequireCompleteHistoryTriggers = false
            });
            result.PlayHistorySnapshot = new(result.ActiveScoreSource, result.ScoreDbPath, lr2: history);
            result.Lr2PlayHistorySchemaCheckResult = history.SchemaCheckResult;
        }
        return result;
    }

    /// <summary>
    /// 推薦の明示更新専用に通常成績だけを読みます。通常表示用の一括取得は <see cref="LoadScoreTable"/> を使います。
    /// raw履歴・player時系列とPlayHistorySnapshotは生成せず、表示正本の取得組・履歴取得世代も更新しません。
    /// </summary>
    /// <param name="dbGateway">推薦が選んだLR2成績の読取り窓口。</param>
    /// <param name="options">推薦更新の開始時に捕捉した成績取得元設定。</param>
    /// <returns>通常成績だけの取得結果。未設定・正常0件・失敗を区別します。</returns>
    internal static ScoreTableLoadResult LoadCurrentScoreTable(BmsLibraryDbGateway dbGateway, BmsLibraryOptionsSnapshot options)
    {
        if (dbGateway == null)
        {
            return new ScoreTableLoadResult
            {
                Status = ScoreTableLoadStatus.Failed,
                FailureMessage = "score database gateway is unavailable."
            };
        }

        var result = new ScoreTableLoadResult();
        try
        {
            if (options?.ScoreSource == ActiveScoreSource.Bmz)
            {
                result.ActiveScoreSource = ActiveScoreSource.Bmz;
                BmzScoreReadContext context = BmzConfigService.CreateReadContext(options.BmzDataDirectory, options.BmzProfileId);
                result.BmzContext = context;
                result.ScoreDbPath = context.ScoreDbPath;
                if (context.FailureMessage.Length > 0)
                {
                    result.Status = ScoreTableLoadStatus.Failed;
                    result.FailureMessage = context.FailureMessage;
                    return result;
                }
                if (context.ScoreDbPath.Length == 0) { return result; }
                result.ScoresBySha256 = new BmzScoreDbLoader(dbGateway.DatabaseScope).Load(context);
            }
            else if (options?.ScoreSource == ActiveScoreSource.Beatoraja)
            {
                result.ActiveScoreSource = ActiveScoreSource.Beatoraja;
                result.ScoreDbPath = options.BeatorajaScoreDbPath ?? string.Empty;
                if (string.IsNullOrWhiteSpace(result.ScoreDbPath)) { return result; }
                if (!IsBeatorajaScoreDbEnabled(options))
                {
                    result.Status = ScoreTableLoadStatus.Failed;
                    result.FailureMessage = "configured beatoraja score.db is unavailable.";
                    return result;
                }
                result.ScoresBySha256 = new BeatorajaScoreDbLoader(dbGateway.DatabaseScope).LoadModeZeroScores(result.ScoreDbPath);
            }
            else if ((options == null || options.ScoreSource == ActiveScoreSource.Lr2) && !string.IsNullOrWhiteSpace(dbGateway.ScoreDbPath))
            {
                result.ActiveScoreSource = ActiveScoreSource.Lr2;
                result.ScoreDbPath = dbGateway.ScoreDbPath;
                ScoreTableLoadResult lr2Result = dbGateway.LoadScoresAndPlayerId();
                result.Scores.AddRange(lr2Result.Scores);
                result.LR2Id = lr2Result.LR2Id;
                result.ReadOnly = lr2Result.ReadOnly;
                result.DbLockWaitMs = lr2Result.DbLockWaitMs;
            }
            else
            {
                return result;
            }
            result.Status = ScoreTableLoadStatus.Loaded;
        }
        catch (Exception ex)
        {
            result.Status = ScoreTableLoadStatus.Failed;
            result.FailureMessage = DescribeScoreLoadFailure(ex);
        }
        return result;
    }

    private static string DescribeScoreLoadFailure(Exception exception)
    {
        if (exception == null)
        {
            return "score table load failed.";
        }
        string message = exception.Message?.Trim();
        return string.IsNullOrWhiteSpace(message)
            ? exception.GetType().Name
            : exception.GetType().Name + ": " + message;
    }

    private static Lr2PlayHistorySchemaCheckResult CheckLr2PlayHistorySchemaForScoreLoad(
        BmsLibraryDbGateway dbGateway,
        BmsLibraryOptionsSnapshot options)
    {
        if (options?.OperationModeLR2DB != true || string.IsNullOrWhiteSpace(dbGateway?.ScoreDbPath))
        {
            return null;
        }
        var stopwatch = Stopwatch.StartNew();
        try
        {
            Lr2PlayHistorySchemaCheckResult result = dbGateway.CheckLr2PlayHistorySchema(isLr2LinkedProfile: true);
            LogScoreLoadSchemaCheckPerformance(
                "settings_schema_status_score_load_check elapsedMs=" + stopwatch.ElapsedMilliseconds
                + " status=" + result.Status
                + " path=" + (result.ScoreDbPath ?? string.Empty));
            return result;
        }
        catch (Exception ex)
        {
            LogScoreLoadSchemaCheckWarning(ex, "lr2_play_history_schema_check_failed_at_score_load elapsedMs=" + stopwatch.ElapsedMilliseconds + " path=" + dbGateway.ScoreDbPath);
            return null;
        }
    }

    private static void LogScoreLoadSchemaCheckPerformance(string message)
    {
        try
        {
            Ribbit.Logging.NLogWrapper.FileLogger?.Info(message);
        }
        catch
        {
        }
    }

    private static void LogScoreLoadSchemaCheckWarning(Exception ex, string message)
    {
        try
        {
            Ribbit.Logging.NLogWrapper.FileLogger?.Warn(ex, message);
        }
        catch
        {
        }
    }

    private static bool IsBeatorajaScoreDbEnabled(BmsLibraryOptionsSnapshot options)
    {
        if (options?.ScoreSource != ActiveScoreSource.Beatoraja || string.IsNullOrWhiteSpace(options.BeatorajaScoreDbPath))
        {
            return false;
        }
        try
        {
            return string.Equals(Path.GetFileName(options.BeatorajaScoreDbPath), "score.db", StringComparison.OrdinalIgnoreCase)
                && File.Exists(options.BeatorajaScoreDbPath);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 登録ルート外の保留を復元し、getterより先に親子重複を一度の探索へまとめます。
    /// 全保留の読取り・分類・警告を完成させた場合だけexact登録差分を返し、一件でも復元不能なら原因を伝えます。
    /// 登録ルート内の行の整理でも、入力ファイルやcatalog行は削除しません。
    /// </summary>
    public InstallTableLoadResult LoadInstallTable(
        BmsLibraryDbGateway dbGateway,
        IEnumerable<string> registeredBmsRoots,
        Func<ChartFile, bool> isInstalledChart = null)
    {
        ArgumentNullException.ThrowIfNull(dbGateway);
        var result = new InstallTableLoadResult();
        var totalStopwatch = Stopwatch.StartNew();
        var loadStopwatch = Stopwatch.StartNew();
        // 初期DB行のpathは変更しません。正常確定時のexact差分だけに使い、試行失敗では全て破棄します。
        List<ChartPackage> rows = dbGateway.LoadInstallPackages();
        List<string> libraryDirectories = [.. (registeredBmsRoots ?? []).Where(path => !string.IsNullOrWhiteSpace(path))];
        var units = new Dictionary<string, ChartPackage>(StringComparer.OrdinalIgnoreCase);
        var sourceScopes = new Dictionary<string, PendingPackageScopeObservation>(StringComparer.OrdinalIgnoreCase);
        foreach (ChartPackage row in rows)
        {
            // 不正保存pathの実失敗も復元不能です。不存在と確認できない行を黙って整理しません。
            string path = LongPathFileSystem.NormalizePhysicalScopePath(row.path);
            if (libraryDirectories.Any(root => LongPathFileSystem.IsSameOrDescendantDirectoryPath(path, root))
                || units.ContainsKey(path)) { continue; }
            var scope = PendingPackageScopeObservation.Capture(path);
            if (scope.Failure != null) { throw scope.Failure; }
            if (scope.IsDirectory == false && !ChartFileKindResolver.IsSupportedChartFilePath(path)) { continue; }
            units.Add(path, row);
            sourceScopes.Add(path, scope);
        }
        var packageService = new BmsLibraryPackageInstallService();
        List<PendingPackageNormalizationGroup> groups = PendingPackageNormalizationGroup.Build(units.Values, sourceScopes);
        var grouped = new HashSet<ChartPackage>(groups.SelectMany(group => group.Sources));
        foreach (PendingPackageNormalizationGroup group in groups)
        {
            if (group.RootScope.IsMissing) { continue; }
            group.Discovery = packageService.SearchChartPackagesRecursivelyWithMetadata(group.RootPath, sourceScopes: sourceScopes);
            if (!group.Discovery.IsComplete)
            {
                throw group.Discovery.Failures.FirstOrDefault()
                    ?? new IOException(string.Format(Resources.Error_PendingDiscoveryIncompleteFormat, group.RootPath));
            }
            group.Packages.AddRange(group.Discovery.Packages);
            BmsLibraryPackageInstallService.InheritPendingNormalizationState(group);
            result.PendingPackages.AddRange(group.Packages);
        }
        foreach ((string path, ChartPackage row) in units)
        {
            if (grouped.Contains(row) || sourceScopes[path].IsMissing) { continue; }
            PackageChartDiscoverySnapshot snapshot = PackageInstallEstimationSnapshotBuilder.BuildPackageChartDiscoverySnapshot(path, out Exception failure, sourceScopes[path].IsDirectory);
            if (!snapshot.IsComplete) { throw failure ?? new IOException(string.Format(Resources.Error_PendingDiscoveryIncompleteFormat, path)); }
            List<PackageChartEntry> entries = snapshot.ChartEntries;
            if (entries.Count == 0) { continue; }
            var package = ChartPackage.FromChartEntries(entries);
            package.path = path;
            package.delete_parent = row.delete_parent;
            result.PendingPackages.Add(package);
        }
        // 先頭有効rowのboolとcanonical表記を採用し、各旧生キーは一度だけexact差分へ渡します。
        var expected = result.PendingPackages.ToDictionary(package => package.path, StringComparer.Ordinal);
        var unchanged = new HashSet<string>(StringComparer.Ordinal);
        foreach (ChartPackage row in rows)
        {
            if (row.path != null && expected.TryGetValue(row.path, out ChartPackage package) && row.delete_parent == package.delete_parent)
            { unchanged.Add(row.path); }
            else if (!string.IsNullOrWhiteSpace(row.path)) { result.InstallPathsToDelete.Add(row.path); }
        }
        result.InstallRowsToUpsert.AddRange(result.PendingPackages.Where(package => !unchanged.Contains(package.path)));
        loadStopwatch.Stop();
        result.LoadMs = loadStopwatch.ElapsedMilliseconds;
        var warningStopwatch = Stopwatch.StartNew();
        foreach (ChartPackage package in result.PendingPackages)
        {
            BmsLibraryPackageInstallService.CaptureResourceBearingNestedCharts(package);
            string path = package.path;
            bool isSingleFilePackage = sourceScopes.TryGetValue(path, out PendingPackageScopeObservation scope) && scope.IsDirectory.HasValue
                ? scope.IsDirectory == false : !PendingPackageScopeObservation.IsDirectoryPackage(package);
            foreach (PackageChartEntry entry in package.ChartEntries)
            {
                ChartFile chart = entry.Chart;
                bool isBmson = chart.Kind == ChartFileKind.Bmson;
                if (isInstalledChart != null && isInstalledChart(chart))
                {
                    entry.ClearWarningsByCategory(ChartWarningCategory.InstalledState);
                    entry.SetWarning(ChartWarningKind.AlreadyInstalled);
                    result.InstalledWarningCount++;
                }
                else if (isSingleFilePackage)
                {
                    entry.ClearWarningsByCategory(ChartWarningCategory.PackageLayout);
                    entry.SetWarning(isBmson ? ChartWarningKind.SingleBmsonFile : ChartWarningKind.SingleBmsFile);
                    result.SingleFileWarningCount++;
                }
            }
            result.StrictWarningCount += BmsLibraryPackageInstallService.ApplyPendingResourceHealthProjectionToEntries(package.ChartEntries, initializeOriginal: true);
            BmsLibraryPackageInstallService.ApplyNestedChartFileWarnings(package);
        }
        warningStopwatch.Stop();
        result.WarningInitMs = warningStopwatch.ElapsedMilliseconds;
        totalStopwatch.Stop();
        result.TotalMs = totalStopwatch.ElapsedMilliseconds;
        return result;
    }

    /// <summary>保存済み準備と必要な差分・投影を実行し、開始した公開継続を失敗時も全て回収します。</summary>
    public InitializationExecutionResult RunInitialization(List<Action> tasksContinuation, SemaphoreSlim semaphore,
        Action loadSavedData, Action applyFilesAndProjection)
    {
        var result = new InitializationExecutionResult();
        var total = Stopwatch.StartNew();
        List<Task> continuations = [];
        Exception primaryFailure = null;
        try
        {
            var savedData = Stopwatch.StartNew();
            loadSavedData?.Invoke();
            result.SavedDataMs = savedData.ElapsedMilliseconds;
            var startWait = Stopwatch.StartNew();
            semaphore?.Wait();
            result.WaitBeforeContinuationStartMs = startWait.ElapsedMilliseconds;
            foreach (Action continuation in tasksContinuation ?? [])
            {
                continuations.Add(Task.Run(continuation).LoggingAndPropagate("Initialize"));
            }
            var files = Stopwatch.StartNew();
            applyFilesAndProjection?.Invoke();
            result.FilesAndProjectionMs = files.ElapsedMilliseconds;
            if (semaphore != null && continuations.Count > 0)
            {
                var signalWait = Stopwatch.StartNew();
                semaphore.Wait();
                result.WaitForContinuationSignalMs = signalWait.ElapsedMilliseconds;
            }
        }
        catch (Exception failure) { primaryFailure = failure; }
        finally
        {
            var join = Stopwatch.StartNew();
            try { Task.WaitAll([.. continuations]); }
            catch (Exception failure)
            {
                if (primaryFailure == null) { primaryFailure = failure; }
                else { NLogWrapper.FileLogger?.Warn(failure, "initialization_continuation_cleanup_failed"); }
            }
            result.WaitForContinuationTasksMs = join.ElapsedMilliseconds;
            result.WaitContinuationMs = result.WaitBeforeContinuationStartMs + result.WaitForContinuationSignalMs + result.WaitForContinuationTasksMs;
            result.TotalMs = total.ElapsedMilliseconds;
        }
        if (primaryFailure != null) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(primaryFailure).Throw(); }
        return result;
    }

    private static void NormalizeStandaloneSongPathCompatibility(LR2SongDBExtended songDb, IEnumerable<LR2SongDB.song> loadedSongs, SongTableLoadResult result)
    {
        List<LR2SongDB.song> updatedSongs = [];
        var stopwatchSongNormalizeLoop = Stopwatch.StartNew();
        foreach (LR2SongDB.song song in loadedSongs ?? [])
        {
            if (song == null || string.IsNullOrWhiteSpace(song.hash))
            {
                continue;
            }
            if (Lr2SongFolderParentNormalizer.ApplyIfMissingOrInvalid(song))
            {
                updatedSongs.Add(song);
                result.CrcRecalculatedCount++;
            }
        }
        stopwatchSongNormalizeLoop.Stop();
        result.SongNormalizeLoopMs = stopwatchSongNormalizeLoop.ElapsedMilliseconds;
        result.DbWriteRequired = updatedSongs.Count > 0;
        if (!result.DbWriteRequired)
        {
            return;
        }

        var stopwatchDbWrite = Stopwatch.StartNew();
        songDb.BeginTransaction();
        foreach (LR2SongDB.song updatedSong in updatedSongs)
        {
            UpdateSongFolderAndParent(songDb, updatedSong);
        }
        var stopwatchCommit = Stopwatch.StartNew();
        songDb.Commit();
        stopwatchCommit.Stop();
        result.CommitMs = stopwatchCommit.ElapsedMilliseconds;
        stopwatchDbWrite.Stop();
        result.DbWriteMs = stopwatchDbWrite.ElapsedMilliseconds;
    }

    private static void UpdateSongFolderAndParent(LR2SongDBExtended songDb, LR2SongDB.song song)
    {
        songDb.Execute("UPDATE song SET folder = ?, parent = ? WHERE path COLLATE BINARY = ?;",
            song.folder, song.parent, song.path);
    }

    private static void NormalizeSongTable(
        LR2SongDBExtended songDb,
        string lr2RootPath,
        List<LR2SongDB.song> loadedSongs,
        List<LR2SongDB.song> deletedFiles,
        List<LR2SongDB.folder> folders,
        SongTableLoadResult result,
        Action<string> logInstallPerformance, LeapYearFolderRepairApproval leapYearRepairApproval,
        DateTime generatedAtUtc)
    {
        int unixtime = (DateTime.Now + new TimeSpan(30, 0, 0, 0)).ToUnixtime();
        List<(LR2SongDB.song Song, bool CrcOnly)> updatedSongs = [];
        var stopwatchSongNormalizeLoop = Stopwatch.StartNew();
        foreach (LR2SongDB.song song in loadedSongs)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(song.hash))
                {
                    result.DeletedSongPaths.Add(song.path);
                    deletedFiles.Add(song);
                    continue;
                }
                bool wasRelativePath = !Path.IsPathRooted(song.path);
                string originalPath = song.path;
                if (wasRelativePath)
                {
                    if (Lr2SongFolderParentNormalizer.ApplyExpected(song, lr2RootPath, fixRelativePath: true))
                    {
                        bool pathChanged = !string.Equals(song.path, originalPath, StringComparison.Ordinal);
                        if (pathChanged)
                        {
                            result.DeletedSongPaths.Add(originalPath);
                            result.RelativePathFixedCount++;
                        }
                        updatedSongs.Add((song, CrcOnly: !pathChanged));
                        result.CrcRecalculatedCount++;
                    }
                    continue;
                }
                if (song.adddate < 0 || song.adddate > unixtime)
                {
                    song.adddate = null;
                    song.date = null;
                    result.LeapYearDetected = true;
                    updatedSongs.Add((song, CrcOnly: false));
                    continue;
                }
                if (Lr2SongFolderParentNormalizer.IsLikelyCrcHex(song.folder) && Lr2SongFolderParentNormalizer.IsLikelyCrcHex(song.parent))
                {
                    if (Lr2SongFolderParentNormalizer.ApplyIfMissingOrInvalid(song))
                    {
                        updatedSongs.Add((song, CrcOnly: true));
                    }
                    result.CrcSkippedCount++;
                    continue;
                }
                if (Lr2SongFolderParentNormalizer.ApplyExpected(song, lr2RootPath, fixRelativePath: false))
                {
                    updatedSongs.Add((song, CrcOnly: true));
                }
                result.CrcRecalculatedCount++;
            }
            catch
            {
                result.DeletedSongPaths.Add(song.path);
                deletedFiles.Add(song);
            }
        }
        stopwatchSongNormalizeLoop.Stop();
        result.SongNormalizeLoopMs = stopwatchSongNormalizeLoop.ElapsedMilliseconds;

        var stopwatchFolderNormalizeLoop = Stopwatch.StartNew();
        var originalFolderPaths = new HashSet<string>(folders.Select(folder => folder.path), StringComparer.Ordinal);
        result.UpdatedFolders.AddRange(folders.Where(delegate (LR2SongDB.folder folder)
        {
            try
            {
                if (!Path.IsPathRooted(folder.path))
                {
                    if (!folder.path.StartsWith("LR2files" + Path.DirectorySeparatorChar + "CustomFolder" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        && !folder.path.StartsWith("LR2files" + Path.DirectorySeparatorChar + "Rival" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        string targetPath = Path.Combine(lr2RootPath, folder.path);
                        result.DeletedFolderPaths.Add(folder.path);
                        // 元集合にtargetがあれば、その行自身の日時補正・削除結果だけを採用します。
                        if (originalFolderPaths.Contains(targetPath)) { return false; }
                        folder.path = targetPath;
                        folder.adddate = generatedAtUtc.ToUnixtime();
                        string directoryName = Path.GetDirectoryName(folder.path);
                        if (folder.path.EndsWith("\\", StringComparison.Ordinal))
                        {
                            directoryName = Path.GetDirectoryName(directoryName);
                        }
                        if (folder.parent != Lr2SongFolderParentNormalizer.RootParentHash)
                        {
                            folder.parent = Lr2SongFolderParentNormalizer.ComputeDirectoryHash(directoryName);
                        }
                        return true;
                    }
                }
                else
                {
                    if (folder.adddate < 0 || folder.adddate > unixtime)
                    {
                        folder.adddate = null;
                        folder.date = null;
                        result.LeapYearDetected = true;
                        return true;
                    }
                    if ((folder.date < 0 || !folder.date.HasValue) && folder.type == 1 && !string.IsNullOrWhiteSpace(folder.path))
                    {
                        if (leapYearRepairApproval != null)
                        {
                            if (leapYearRepairApproval.IsUnchangedUnreadableFolder(folder))
                            {
                                result.DeletedFolderPaths.Add(folder.path);
                            }
                            return false;
                        }
                    }
                }
            }
            catch (EncoderFallbackException)
            {
                return false;
            }
            catch
            {
                result.DeletedFolderPaths.Add(folder.path);
            }
            return false;
        }));
        stopwatchFolderNormalizeLoop.Stop();
        result.FolderNormalizeLoopMs = stopwatchFolderNormalizeLoop.ElapsedMilliseconds;

        var stopwatchFixApply = Stopwatch.StartNew();
        result.DbWriteRequired = result.DeletedSongPaths.Count > 0 || updatedSongs.Count > 0 || result.DeletedFolderPaths.Count > 0 || result.UpdatedFolders.Count > 0;
        if (result.DbWriteRequired)
        {
            var stopwatchDbWrite = Stopwatch.StartNew();
            songDb.BeginTransaction();
            List<string> deletedHashes = [];
            foreach (string deletedSongPath in result.DeletedSongPaths)
            {
                deletedHashes.Add(songDb.ExecuteScalar<string>("SELECT hash FROM song WHERE path = ? LIMIT 1;", deletedSongPath));
                songDb.Delete<LR2SongDB.song>(deletedSongPath);
            }
            foreach ((LR2SongDB.song song, bool crcOnly) in updatedSongs)
            {
                if (crcOnly)
                {
                    UpdateSongFolderAndParent(songDb, song);
                }
                else
                {
                    Lr2SongDbWriter.UpsertGeneratedSong(songDb, song);
                }
            }
            // 元の相対パスを退役させた譜面も、絶対パスの保存後にMD5の所有行を判定します。
            BmsLibraryDbGateway.DeleteChartDigestsIfOrphaned(songDb, deletedHashes);
            foreach (string deletedFolderPath in result.DeletedFolderPaths)
            {
                songDb.Delete<LR2SongDB.folder>(deletedFolderPath);
            }
            foreach (LR2SongDB.folder updatedFolder in result.UpdatedFolders)
            {
                songDb.InsertOrReplace(updatedFolder, typeof(LR2SongDB.folder));
            }
            var stopwatchCommit = Stopwatch.StartNew();
            songDb.Commit();
            stopwatchCommit.Stop();
            result.CommitMs = stopwatchCommit.ElapsedMilliseconds;
            stopwatchDbWrite.Stop();
            result.DbWriteMs = stopwatchDbWrite.ElapsedMilliseconds;
        }
        stopwatchFixApply.Stop();
        result.FixApplyMs = stopwatchFixApply.ElapsedMilliseconds;
        logInstallPerformance?.Invoke(
            "song_tbl_load_detail totalSongs=" + loadedSongs.Count
            + " deletedSongs=" + deletedFiles.Count
            + " updatedSongs=" + updatedSongs.Count
            + " relativePathFixed=" + result.RelativePathFixedCount
            + " crcRecalculated=" + result.CrcRecalculatedCount
            + " crcSkipped=" + result.CrcSkippedCount
            + " updatedFolders=" + result.UpdatedFolders.Count
            + " deletedFolders=" + result.DeletedFolderPaths.Count);
    }

    private static bool IsLeapYearTimestamp(DateTime lastWriteTime)
    {
        if (!DateTime.IsLeapYear(lastWriteTime.Year))
        {
            return false;
        }
        return new DateTime(lastWriteTime.Year, 2, 29) <= lastWriteTime
            && lastWriteTime < new DateTime(lastWriteTime.Year, 3, 2);
    }


    private static bool TableExists(LR2SongDBExtended songDb, string tableName)
    {
        if (songDb == null || string.IsNullOrWhiteSpace(tableName))
        {
            return false;
        }
        return songDb.ExecuteScalar<long>("SELECT COUNT(1) FROM sqlite_master WHERE type = 'table' AND name = " + BmsLibraryDbGateway.SqlQuote(tableName) + ";") > 0;
    }

    private static DateTime SafeGetLastWriteTimeUtc(string path)
    {
        try
        {
            return LongPathFileSystem.GetLastWriteTimeUtc(path);
        }
        catch
        {
            return DateTime.MinValue;
        }
    }

}
