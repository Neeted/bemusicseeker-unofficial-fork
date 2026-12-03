using System;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.ViewModels;

/// <summary>設定の手動再同期の受付結果です。L/Pの使用中による拒否を、終了・モード外などの不成立と区別します。</summary>
internal enum Lr2SongDbSyncManualResyncResult
{
    /// <summary>実受付後に準備・保存・cleanupの実終端まで進んだ要求。</summary>
    Accepted,

    /// <summary>LまたはPの使用中で、準備前に副作用なく拒否した要求。予約や自動再実行を行いません。</summary>
    RejectedBusy,

    /// <summary>終了要求・受付閉鎖・ライブラリ未接続・モード外などで成立しなかった要求。使用中の警告対象ではありません。</summary>
    NotAccepted
}

internal interface ILr2SongDbSyncWorkflowRuntime
{
    bool IsLr2ModeEnabled { get; }

    bool IsLibraryAvailable { get; }


    /// <summary>全体同期はLとPを準備前に非待機取得し、実worker・状態保存・cleanupの終端まで保持します。</summary>
    /// <param name="capability">受理済み必須継続の生存権限。nullは新しい要求です。</param>
    /// <param name="acceptedBackground">外側起動登録の識別。新しい全体同期は背景登録でも競合時に待ちません。</param>
    /// <param name="admissionResult">実L/P取得と最終検査後の受付結果を準備前に通知する窓口。保存済みCompletedの正常省略もtrueです。</param>
    /// <returns>受付後の実終端がCompleted（保存済みCompletedによる正常省略を含む）ならtrueです。元失敗と取消を伝播します。</returns>
    Task<bool> QueueAsync(
        string reason,
        bool force,
        bool prepareGeneratedData = false,
        LibraryFileInitializationResult initializationResult = null, LibraryFileMutationCapability capability = null,
        bool acceptedBackground = false, bool includeBuiltinGeneratedData = false, LibraryFileMutationCapability playlistCapability = null, Lr2SongDbSyncPreparedDataSurface preparedSurface = null, OperationProgressRequest originatingRequest = null, BmsLibraryOptionsSnapshot optionsSnapshot = null, Action<bool> admissionResult = null);

    /// <summary>受理済み設定後更新の実処理とcleanupを非同期で追跡します。</summary>
    Task SyncExternalFolderRowsForCustomFolderOutputBaseChangeAsync(string reason, LibraryFileMutationCapability capability = null, LibraryFileMutationCapability playlistCapability = null);

    /// <summary>
    /// 設定の手動再同期を強制要求として実終端まで待ち、L/Pの使用中による拒否を区別して返します。
    /// 既定の実装は <see cref="QueueAsync"/> の受付結果だけを使い、使用中を区別しない窓口では不成立として返します。
    /// </summary>
    /// <param name="reason">診断用の要求理由。</param>
    /// <param name="admissionResult">実L/P取得と最終検査後の受付結果を準備前に通知する窓口。</param>
    async Task<Lr2SongDbSyncManualResyncResult> QueueManualResyncAsync(string reason, Action<bool> admissionResult)
    {
        bool admitted = false;
        await QueueAsync(reason, force: true, prepareGeneratedData: true,
            admissionResult: value => { admitted = value; admissionResult?.Invoke(value); }).ConfigureAwait(false);
        return admitted ? Lr2SongDbSyncManualResyncResult.Accepted : Lr2SongDbSyncManualResyncResult.NotAccepted;
    }

}

internal sealed class BmsLr2SongDbSyncWorkflowRuntime : ILr2SongDbSyncWorkflowRuntime
{
    private readonly Func<BMSLibrary> libraryProvider;

    private readonly Func<BMSPlaylist> playlistProvider;

    private readonly Func<bool> lr2ModeProvider;

    internal BmsLr2SongDbSyncWorkflowRuntime(
        Func<BMSLibrary> libraryProvider,
        Func<BMSPlaylist> playlistProvider,
        Func<bool> lr2ModeProvider)
    {
        this.libraryProvider = libraryProvider ?? throw new ArgumentNullException(nameof(libraryProvider));
        this.playlistProvider = playlistProvider ?? throw new ArgumentNullException(nameof(playlistProvider));
        this.lr2ModeProvider = lr2ModeProvider ?? throw new ArgumentNullException(nameof(lr2ModeProvider));
    }

    public bool IsLr2ModeEnabled => lr2ModeProvider();

    public bool IsLibraryAvailable => libraryProvider() != null;

    /// <inheritdoc/>
    public async Task<bool> QueueAsync(
        string reason,
        bool force,
        bool prepareGeneratedData = false,
        LibraryFileInitializationResult initializationResult = null, LibraryFileMutationCapability capability = null,
        bool acceptedBackground = false, bool includeBuiltinGeneratedData = false, LibraryFileMutationCapability playlistCapability = null, Lr2SongDbSyncPreparedDataSurface preparedSurface = null, OperationProgressRequest originatingRequest = null, BmsLibraryOptionsSnapshot optionsSnapshot = null, Action<bool> admissionResult = null)
    {
        BMSLibrary library = libraryProvider();
        if (library == null)
        {
            admissionResult?.Invoke(false);
            return false;
        }

        Func<LibraryFileMutationLease, BmsLibraryOptionsSnapshot, Lr2SongDbSyncPreparedDataSurface> prepareWithLease = null;
        CustomFolderOutputSettingsSnapshot outputSettings = null;
        Action<LibraryFileMutationCapability> capturePreparationInputs = null;
        LibraryFileMutationCapability playlistAuthority = null;
        if (prepareGeneratedData)
        {
            capturePreparationInputs = authority =>
            {
                playlistAuthority = authority;
                outputSettings = playlistProvider()?.GetCustomFolderOutputSettings();
            };
            prepareWithLease = (preparationLease, options) =>
                PrepareGeneratedDataUnderLease(
                    library,
                    reason,
                    preparationLease,
                    includeBuiltinGeneratedData, options, outputSettings, playlistAuthority);
        }
        bool admitted = false;
        Lr2SongDbSyncStatusSnapshot terminal = await library.QueueLr2SongDbSyncAsync(
            reason,
            force,
            prepareWithLease,
            initializationResult, capability, acceptedBackground, capturePreparationInputs: capturePreparationInputs, playlistCapability: playlistCapability, optionsSnapshot: optionsSnapshot, admissionResult: result => { admitted = result; admissionResult?.Invoke(result); }, preparedSurface: preparedSurface, originatingRequest: originatingRequest).ConfigureAwait(false);
        // 終了でworkerの開始を見送る場合も受付の後片付けでCompletedの通知を出します。
        return admitted && terminal.Status == Lr2SongDbSyncStatusKind.Completed && terminal.Stage != "shutdown_skipped";
    }

    /// <summary>呼出元の生存中の共通権限で生成面を準備し、保存前の入力結果を返します。</summary>
    internal Lr2SongDbSyncPreparedDataSurface PrepareGeneratedDataUnderLease(
        BMSLibrary library,
        string reason,
        LibraryFileMutationLease preparationLease,
        bool includeBuiltinGeneratedData, BmsLibraryOptionsSnapshot options = null,
        CustomFolderOutputSettingsSnapshot outputSettings = null, LibraryFileMutationCapability playlistCapability = null)
    {
        ArgumentNullException.ThrowIfNull(preparationLease);
        using LibraryFileMutationCapability mutationCapability = preparationLease.CreateMutationCapability();
        mutationCapability.Validate(library.OperationAdmission);

        BMSPlaylist playlists = playlistProvider()
            ?? throw new InvalidOperationException("LR2 playlist preparation is unavailable.");

        var progress = new Lr2SongDbSyncStageProgressReporter((stage, processed, total) =>
            library.PublishLr2SongDbSyncExternalStageProgress(stage, processed, total));
        progress.Begin("playlist_preparation");
        Lr2SongDbSyncPreparedDataSurface playlistSurface =
            playlists.ReOutputAllCustomFoldersForLr2SongDbSyncUnderExistingReservation(
            reason,
            playlistCapability ?? throw new InvalidOperationException("Playlist preparation requires its accepted authority."),
            stageProgressReporter: (stage, processed, total) => library.PublishLr2SongDbSyncExternalStageProgress(stage, processed, total),
            settings: outputSettings);

        if (!includeBuiltinGeneratedData)
        {
            return playlistSurface;
        }

        progress.Begin("builtin_folder_preparation");
        return Lr2SongDbSyncPreparedDataSurface.Merge(
            playlistSurface,
            library.Lr2Synchronization.SyncLr2BuiltinCustomFolderRows(
                reason,
                mutationCapability, options));
    }

    /// <summary>
    /// 手動再同期のLとPを準備前に非待機で取得し、取得できた権限を全体同期へ渡して実終端まで保持します。
    /// 全体同期の受付結果は終了・モード外・使用中を区別しないため、使用中の拒否は取得失敗の時点で判定します。
    /// 受付が閉鎖済みなら使用中ではなく不成立として返します。
    /// </summary>
    public async Task<Lr2SongDbSyncManualResyncResult> QueueManualResyncAsync(string reason, Action<bool> admissionResult)
    {
        BMSLibrary library = libraryProvider();
        if (library == null)
        {
            admissionResult?.Invoke(false);
            return Lr2SongDbSyncManualResyncResult.NotAccepted;
        }
        ChartFileOperationSynchronizer operationAdmission = library.OperationAdmission;
        ChartFileOperationSynchronizer playlistAdmission = library.Lr2Synchronization.PlaylistOperationAdmission;
        if (!operationAdmission.TryEnter(out IDisposable lease))
        {
            admissionResult?.Invoke(false);
            return RejectedOrNotAccepted(operationAdmission);
        }
        using (lease)
        {
            if (!playlistAdmission.TryEnter(out IDisposable playlistLease))
            {
                admissionResult?.Invoke(false);
                return RejectedOrNotAccepted(playlistAdmission);
            }
            using (playlistLease)
            using (LibraryFileMutationCapability playlistCapability = playlistAdmission.CreateMutationCapability(playlistLease))
            using (LibraryFileMutationCapability capability = operationAdmission.CreateMutationCapability(lease))
            {
                bool admitted = false;
                await QueueAsync(reason, force: true, prepareGeneratedData: true, capability: capability,
                    playlistCapability: playlistCapability,
                    admissionResult: value => { admitted = value; admissionResult?.Invoke(value); }).ConfigureAwait(false);
                return admitted ? Lr2SongDbSyncManualResyncResult.Accepted : Lr2SongDbSyncManualResyncResult.NotAccepted;
            }
        }

        static Lr2SongDbSyncManualResyncResult RejectedOrNotAccepted(ChartFileOperationSynchronizer admission)
            => admission.IsAdmissionClosed ? Lr2SongDbSyncManualResyncResult.NotAccepted : Lr2SongDbSyncManualResyncResult.RejectedBusy;
    }

    /// <summary>接続済みライブラリへ受理済みの設定後更新を渡し、実終端を待ちます。</summary>
    public Task SyncExternalFolderRowsForCustomFolderOutputBaseChangeAsync(string reason, LibraryFileMutationCapability capability = null, LibraryFileMutationCapability playlistCapability = null)
        => libraryProvider()?.Lr2Synchronization.SyncExternalLr2FolderRowsForCustomFolderOutputBaseChangeAsync(reason, capability, playlistCapability) ?? Task.CompletedTask;

}

internal sealed class Lr2SongDbSyncWorkflowOwner
{
    private readonly ILr2SongDbSyncWorkflowRuntime runtime;

    internal Lr2SongDbSyncWorkflowOwner(ILr2SongDbSyncWorkflowRuntime runtime)
    {
        this.runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    }

    /// <summary>
    /// 新しい明示同期の実受付結果を準備前に通知し、準備・保存・cleanupの実終端後に受付結果を返します。
    /// L/Pの使用中は <see cref="Lr2SongDbSyncManualResyncResult.RejectedBusy"/>、モード外・未接続・終了は <see cref="Lr2SongDbSyncManualResyncResult.NotAccepted"/> です。
    /// </summary>
    internal async Task<Lr2SongDbSyncManualResyncResult> RequestManualResyncAsync(Action<bool> admissionResult = null)
    {
        if (!CanRun()) { admissionResult?.Invoke(false); return Lr2SongDbSyncManualResyncResult.NotAccepted; }
        return await runtime.QueueManualResyncAsync("setting_dialog_manual_resync", admissionResult).ConfigureAwait(false);
    }

    /// <summary>起動のローカル確定後、同じL/Pで全体同期の実完了を待ちます。準備済みの生成面を再出力しません。</summary>
    internal Task<bool> SynchronizeAtStartupAsync(string reason, LibraryFileInitializationResult initializationResult,
        Lr2SongDbSyncPreparedDataSurface preparedSurface, LibraryFileMutationCapability capability, OperationProgressRequest originatingRequest = null, BmsLibraryOptionsSnapshot optionsSnapshot = null)
        => CanRun() ? runtime.QueueAsync(reason, false, initializationResult: initializationResult,
            capability: capability, preparedSurface: preparedSurface, originatingRequest: originatingRequest, optionsSnapshot: optionsSnapshot) : Task.FromResult(false);


    /// <summary>受理済み設定の権限で外部folder更新の実終端まで待ちます。</summary>
    internal Task SyncExternalFolderRowsAfterCustomFolderOutputBaseSettingsChangeAsync(string reason, LibraryFileMutationCapability capability, LibraryFileMutationCapability playlistCapability = null)
    {
        if (!CanRun()) { return Task.CompletedTask; }
        return runtime.SyncExternalFolderRowsForCustomFolderOutputBaseChangeAsync(reason, capability, playlistCapability);
    }

    private bool CanRun()
    {
        return runtime.IsLr2ModeEnabled && runtime.IsLibraryAvailable;
    }

}
