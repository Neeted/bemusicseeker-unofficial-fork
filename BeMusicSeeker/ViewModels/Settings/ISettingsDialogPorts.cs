using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Views.Dialogs;

namespace BeMusicSeeker.ViewModels;

/// <summary>初期化の成功、設定修復、処理・必須公開の失敗、要求済み終了と親解放後の終了選択を区別します。</summary>
internal enum StartupInitializationOutcome
{
    /// <summary>必須ローカル準備の成功経路です。親解放後のUIと完了公開はCompletionPublishedで区別し、解禁後の通知失敗は結果へ併記します。</summary>
    Succeeded,
    /// <summary>初期化を継続できず、設定の再編集が必要です。</summary>
    SettingsRequired,
    /// <summary>処理または必須公開が失敗しました。設定修復の必要性や次操作の安全性はこの分類だけで判断しません。</summary>
    OperationFailed,
    /// <summary>終了を要求済みです。設定画面へは戻りません。</summary>
    ShutdownRequested,
    /// <summary>保留復元の選択で終了を明示しました。親受付解放後の共通終端から通常終了へ引き渡します。</summary>
    ExitRequested
}

/// <summary>必須処理の実終端と、親受付解放後の完了公開を同じ局所結果で受け渡します。共有の保留状態は持ちません。</summary>
/// <param name="Outcome">設定不備・処理失敗・終了・必須処理成功の分類。</param>
/// <param name="Settings">この初期化で捕捉した設定。実完了へ進む本番の成功結果は必ず保持します。</param>
/// <param name="OperationToken">既存の操作識別。警告等から新操作へ移った旧結果はその操作を完了しません。</param>
/// <param name="Deficiencies">起動時検査が不備で止めた場合の不備の一覧。設定画面へ公開した同じ一覧を、親解放後の警告の行と診断に使います。不備で止めていなければnull。</param>
/// <param name="Failure">元の実失敗。初回案内だけの失敗では、成立済みの必須成功と完了公開を保持して併記します。</param>
/// <param name="CompletionPublished">親受付解放後の必須UIとhost接続を終え、この結果の完了を公開した場合だけ真。</param>
/// <param name="RequiredResult">今回のファイル・必要LR2・必須譜面情報の実終端結果。限定操作では対象範囲だけ保持します。</param>
/// <param name="RepairNotification">親受付外へ持ち出す閏年修復の通知結果。</param>
/// <param name="OperationKind">今回必要な実UIと後続を選ぶ、既存の操作種別。</param>
/// <param name="ShowRootWarning">通常起動でLR2ルート未設定の既存警告を成功公開後に提示するか。</param>
/// <param name="BackupNotifications">バックアップ・走査で得た既存案内。新しい通知は開始前と成功後に寿命を確認します。</param>
/// <param name="ScoreNotification">本体で採用済みのスコアの公開と取得失敗の案内。実親L/P解放後の共通終端で取り出し、実行後の結果へ再保存しません。</param>
internal sealed record StartupInitializationResult(StartupInitializationOutcome Outcome,
    StartupSettingsSnapshot Settings = null, long OperationToken = 0L, bool CompletionPublished = false, Exception Failure = null, IReadOnlyList<SettingsDeficiency> Deficiencies = null,
    StartupRequiredInitializationResult RequiredResult = null, LeapYearFolderRepairNotification RepairNotification = null,
    StartupProgressOperationKind OperationKind = StartupProgressOperationKind.Startup, bool ShowRootWarning = false, IReadOnlyList<UiMessageRequest> BackupNotifications = null, ScoreAdoptionNotification ScoreNotification = null)
{
    /// <summary>
    /// 必須処理とUIの適用に成功し、この結果の完了を公開済みで、元の失敗も伴わないかを取得します。
    /// 通常起動の成否の判定と、起動完了を待つ更新処理の合流条件が同じ式を共用します。任意の案内の表示成否は含みません。
    /// </summary>
    internal bool IsCompletedSuccessfully => Outcome == StartupInitializationOutcome.Succeeded && CompletionPublished && Failure == null;
}

internal interface ISettingsDialogStatePort
{
    bool HasActiveLibraryProfile { get; }

    bool IsLibraryOperationInProgress { get; }

    /// <summary>
    /// 保存済み設定の必須Taskとcleanupの実終端を待ちます。借用時は元の失敗も局所結果へ載せ、外側親解放後の共通終端へ渡します。
    /// 設定画面の再表示は呼出元が担当します。
    /// </summary>
    /// <returns>初期化の結果。処理失敗と終了要求を設定修復が必要な失敗へ読み替えません。</returns>
    /// <param name="forceBeatorajaBmtProjection">今回の初期化の必要BMT出力で、署名一致による生成省略を迂回するか。</param>
    /// <param name="initializationCommitted">
    /// 読取り専用の準備（ディレクトリと設定の検査、利用者の確認を含むスキーマの確認）がすべて終わり、最初の書込みへ入る直前に、一度だけ呼ぶ通知です。
    /// ここより前に決まる結果（設定不備、検査の失敗、確認の取消・終了）では呼びません。呼出元は画面を閉じるなど、初期化を続ける前提の処理に使います。
    /// 通知が例外になった場合は書込みを始めず、その例外を処理の失敗として返します。
    /// </param>
    Task<StartupInitializationResult> InitializeLibraryAsync(LibraryFileMutationCapability capability,
        LeapYearFolderRepairApproval leapYearRepairApproval = null, Action<LeapYearFolderRepairNotification> repairNotificationObserver = null, bool forceBeatorajaBmtProjection = false,
        Action initializationCommitted = null);

    /// <summary>
    /// 呼出元が設定画面を閉じた後に、処理・必須公開の失敗を通常起動の失敗通知と同じ文面で非同期に通知します。
    /// 呼出元のL/P解放後に呼び、利用者が通知を閉じるまで待ちます。表示の失敗は診断へ残し、呼出元へ伝えません。
    /// </summary>
    /// <param name="failure">初期化の元の失敗。</param>
    Task PresentInitializationFailureAsync(Exception failure);

    /// <summary>初期化が必要な検証済み編集値から、保存・受付前に限定候補とYesNo判断を捕捉します。不正設定では候補DBを読みません。</summary>
    Task<LeapYearFolderRepairApproval> PrepareLibraryInitializationAsync();

    /// <summary>設定の外側L/P解放後に、捕捉済み実修復結果を既存の通知経路へ渡します。</summary>
    Task PresentLeapYearFolderRepairAsync(LeapYearFolderRepairNotification notification);

    /// <summary>実親受付解放後に採用済みスコア純通知を結果から取り出し、必須UI・hostの実Taskと同じ結果の初回完了・解禁・後続登録を終えます。後段失敗の結果でも採用済み純通知を実行します。</summary>
    Task<StartupInitializationResult> CompleteRequiredInitializationAfterAdmissionAsync(StartupInitializationResult result);

    /// <summary>外側の同owner生存権限でスコアだけを更新し、処理と後片付けの実終端を待ちます。処理失敗は元原因を伴うOperationFailed、終了による取消はShutdownRequestedで返します。</summary>
    Task<StartupInitializationResult> ReloadScoresOnlyAsync(LibraryFileMutationCapability capability);

    /// <summary>呼出元の共通受付内で差分再読込みと後片付けを終え、処理失敗は通知せず元原因を伴うOperationFailedで返します。専用警告も親解放後に呼出元が通知します。</summary>
    Task<StartupInitializationResult> ReloadFileDiffAsync(LibraryFileMutationCapability capability, Lr2SearchRootSnapshot searchRoots = null);

    /// <summary>検索rootの確定後に保留参照だけを実走査rootへ揃え、受付解放後に呼ぶ通知を返します。物理削除や全走査はしません。</summary>
    void ReevaluatePendingPackagesForSearchRoots(LibraryFileMutationCapability capability, out Action publication);

    /// <summary>呼出元の後片付けと共通受付解放後に、再試行可能なディレクトリ失敗を一度通知します。</summary>
    /// <param name="failure">差分再読込みから伝播した元のディレクトリ検査失敗。</param>
    /// <returns>通知が終端するTask。通知から新しい明示操作を受け付けられます。</returns>
    Task PresentLibraryDirectoryWarningAsync(LibraryDirectoryPreflightException failure);

    /// <summary>保留が使っていない一時ファイルの手動削除を、確認から結果の案内まで行います。</summary>
    Task CleanUpTemporaryFilesAsync();

    event EventHandler LibraryOperationAvailabilityChanged;

    event Action<Lr2PlayHistorySchemaStatusSnapshot> Lr2PlayHistorySchemaStatusChanged;
}

internal interface ISettingsDialogWorkspacePort
{
    bool HasPlaylistTables { get; }

    long PlaylistCatalogVersion { get; }

    IReadOnlyList<PlaylistTablePresentationSnapshot> CapturePlaylistPresentationSnapshots();

    bool HasUnimportedBeatorajaTableUrlsForBmtOutputGuide(string beatorajaRootPath);

    void SchedulePlaylistUrlCompletionRefresh(string reason);

    /// <summary>同じPで新先の全表と管理情報を準備します。設定・管理URLと異物理先の旧出力は維持し、同物理先は現在の正本から再生成します。</summary>
    Task<BeatorajaBmtPreparation> PrepareBeatorajaBmtSettingsAsync(BeatorajaBmtOptionsSnapshot previous, BeatorajaBmtOptionsSnapshot target, LibraryFileMutationCapability capability);

    /// <summary>設定採用後の管理URL切替と、成功時だけの旧先整理を同じPで終端します。</summary>
    Task CompleteBeatorajaBmtSettingsAsync(BeatorajaBmtPreparation preparation, LibraryFileMutationCapability capability);

    Task RunWithPlaylistOperationNotificationsAsync(Func<Task> operation, string operationName);

    /// <summary>確定settingsと保存headerを共通配送し、失敗時も現在の確定値の実表示終端を待ちます。</summary>
    Task PublishOutputSettingsHeadersAsync(CustomFolderOutputSettingsSnapshot previous);

    event EventHandler<PlaylistCatalogChangedEventArgs> PlaylistCatalogChanged;
}

internal sealed class PlaylistCatalogChangedEventArgs : EventArgs
{
    internal PlaylistCatalogChangedEventArgs(long version)
    {
        Version = version;
    }

    internal long Version { get; }
}

internal interface ISettingsDialogCustomFolderOutputPort
{
    /// <summary>予約せず限定前段の可否を読み取ります。実受付は確認後に再判定します。</summary>
    bool CanBeginOutputOperation { get; }
    /// <summary>共有Pの受付状態が変わったことを表示条件へ通知します。</summary>
    event EventHandler OutputOperationAvailabilityChanged;
    /// <summary>設定の出力配置変更・全体同期が既存Pを非待機取得します。Busyはnull、呼出元が通知・cleanup終端まで保持します。</summary>
    LibraryFileMutationLease TryBeginOutputOperation();

    CustomFolderOutputSettingsSnapshot CustomFolderOutputSettings { get; }

    /// <summary>表の変更後配置を設定・DB・XML保存前に検査し、同一・親子の管理出力先を拒否します。</summary>
    void ValidateCustomFolderOutputRegistration(CustomFolderOutputSettingsSnapshot settings, IReadOnlyDictionary<string, string> renames);

    /// <summary>捕捉済み登録からROOT型の最終一覧を準備し、設定担当が通常出力と一回のXML保存へまとめます。</summary>
    IReadOnlyList<string> PrepareCustomFolderOutputSearchRoots(string previousRootOutputBaseDirectory,
        CustomFolderOutputSettingsSnapshot settings, IReadOnlyList<string> currentDirectories,
        IReadOnlyDictionary<string, string> renames = null);

    /// <summary>今回の旧配置を捕捉し、不変な追加名更新を一括DB保存後に公開します。生成物へはまだ作用しません。</summary>
    IReadOnlyList<PlaylistCustomFolderOutputMaintenanceOwner.PreviousOutputLocation> CommitCustomFolderOutputSettings(
        CustomFolderOutputSettingsSnapshot previous, CustomFolderOutputSettingsSnapshot target,
        IReadOnlyDictionary<string, string> renames, LibraryFileMutationCapability capability);

    /// <summary>採用済み設定と現在正本から生成し、今回だけの旧配置を整理します。未了要求は保持しません。</summary>
    void RegenerateCustomFolderOutputs(IReadOnlyList<PlaylistCustomFolderOutputMaintenanceOwner.PreviousOutputLocation> previousLocations,
        CustomFolderOutputSettingsSnapshot settings, LibraryFileMutationCapability capability);

}

internal interface ISettingsDialogPlayHistoryPort
{
    /// <summary>保存したプリセットと成功した旧名・新名だけを履歴選択主体へ渡します。</summary>
    void RefreshDisplayTargetSetsFromSettings(
        string serializedDisplayTargetSets,
        bool queueRefreshWhenSelectionChanges,
        string previousName = null,
        string confirmedName = null);
}

internal interface ISettingsDialogSearchRootRuntimePort
{
    bool HasOwnedChartUnderRealPath(string directoryPath);

}

internal interface ISettingsDialogPlayerFactoryPort
{
    IBMSPlayer CreateDefaultBmsPlayer();

    IBMSPlayer CreateBmsPlayerForSettings(StartupSettingsSnapshot settings);
}

internal interface ISettingsDialogPlaybackRuntimePort : IAudioDeviceTestPlaybackPort
{

    /// <summary>現再生を維持し、次の明示再生またはNext開始で捕捉済みの方式へ切り替えます。</summary>
    /// <param name="kind">停止中の操作欄に表示する、ファクトリが生成する方式。</param>
    /// <param name="createPlayer">次回の新規開始時にだけ実行する、確定済み設定を捕捉したfactory。</param>
    /// <param name="supportsBmson">factoryと同じ方式の形式能力。実置換前の明示行の受付に使います。</param>
    /// <param name="allowsTemporaryInstall">内蔵の一時配置を利用できるかを示します。</param>
    void UsePlayerForNextPlayback(PlaybackPlayerKind kind, Func<IBMSPlayer> createPlayer, bool supportsBmson, bool allowsTemporaryInstall = true);

    /// <summary>現在の再生を維持し、以降の明示開始に別窓の起動方式を使います。</summary>
    void UseExternalProgramForNextPlayback(ExternalPlaybackProgram program);

    /// <summary>操作中の音量を確定し、再起動前の通常項目の保存に含めます。</summary>
    void CompleteVolumeAdjustment();

    void NotifySettingsChanged();

    /// <summary>内蔵プレイヤーの譜面表示で使う、確定済みの描画方式です。</summary>
    PlaybackChartViewerDrawStyle ViewerDrawStyle { get; }

    /// <summary>描画方式を現在の再生へ適用し、遅延保存します。</summary>
    void CommitViewerDrawStyle(PlaybackChartViewerDrawStyle value);
}
