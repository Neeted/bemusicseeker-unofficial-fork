using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Properties;
using Ribbit.Util.Extensions;

namespace BeMusicSeeker.ViewModels;

public partial class SettingsDialogViewModel
{
    private string environmentLR2RootPath;
    private string environmentLR2SongDBPath;
    private string environmentLR2ConfigXmlPath;
    private string environmentBeatorajaRootPath;
    private ActiveScoreSource scoreSource;
    private string scoreBeatorajaPlayerId;
    private string scoreBeatorajaScoreDbPath;
    private string beatorajaBmtTablePath;
    private bool bmtEnableBeatorajaBmtOutput;
    private bool bmtKeepBeatorajaBmtFilesWhenOutputDisabled;
    private string bmtBeatorajaBmtHashOutputMode;
    private bool bmtRegisterBeatorajaBmtUrls;
    private string externalPlayeruBMplayPath;
    private string externalPlayerBMIIDXViewPath;
    private bool externalPlayerUsePlayeruBMplay;
    private bool externalPlayerUsePlayerLR2body;
    private bool externalPlayerUsePlayerBMIIDXView;
    private bool imageUseExternalPanelImage;
    private string imageStagefilePath;
    private string outputLR2CustomFolderOutputBaseDir;
    private string outputLR2CustomFolderOutputBaseDirRootType;
    private string outputLR2CustomFolderAdditionalOutputBaseDirs;

    private void RefreshSectionCandidates()
    {
        environmentLR2RootPath = ApplicationSettings.LR2RootPath;
        environmentLR2SongDBPath = ApplicationSettings.LR2SongDBPath;
        environmentLR2ConfigXmlPath = ApplicationSettings.LR2ConfigXmlPath;
        environmentBeatorajaRootPath = ApplicationSettings.BeatorajaRootPath;
        scoreSource = ApplicationSettings.ScoreSource;
        scoreBeatorajaPlayerId = ApplicationSettings.BeatorajaPlayerId;
        scoreBeatorajaScoreDbPath = ApplicationSettings.BeatorajaScoreDbPath;
        bmtEnableBeatorajaBmtOutput = ApplicationSettings.EnableBeatorajaBmtOutput;
        bmtKeepBeatorajaBmtFilesWhenOutputDisabled = ApplicationSettings.KeepBeatorajaBmtFilesWhenOutputDisabled;
        bmtBeatorajaBmtHashOutputMode = ApplicationSettings.BeatorajaBmtHashOutputMode;
        bmtRegisterBeatorajaBmtUrls = ApplicationSettings.RegisterBeatorajaBmtUrls;
        externalPlayeruBMplayPath = ApplicationSettings.uBMplayPath;
        externalPlayerBMIIDXViewPath = ApplicationSettings.BMIIDXViewPath;
        externalPlayerUsePlayeruBMplay = ApplicationSettings.UsePlayeruBMplay;
        externalPlayerUsePlayerLR2body = ApplicationSettings.UsePlayerLR2body;
        externalPlayerUsePlayerBMIIDXView = ApplicationSettings.UsePlayerBMIIDXView;
        imageUseExternalPanelImage = ApplicationSettings.UseExternalPanelImage;
        imageStagefilePath = ApplicationSettings.StagefilePath;
        lr2BackupEnabledCandidate = ApplicationSettings.IsLR2BackupEnabled;
        outputLR2CustomFolderOutputBaseDir = ApplicationSettings.LR2CustomFolderOutputBaseDir;
        outputLR2CustomFolderOutputBaseDirRootType = ApplicationSettings.LR2CustomFolderOutputBaseDirRootType;
        outputLR2CustomFolderAdditionalOutputBaseDirs = ApplicationSettings.LR2CustomFolderAdditionalOutputBaseDirs;
        beatorajaBmtTablePath = ApplicationSettings.BeatorajaBmtTablePath;
    }

    private bool TryCommitSetting(string propertyName, params (string Name, object Value)[] changes)
    {
        try
        {
            bool changed = changes.Any(item => !Equals(ApplicationSettings[item.Name], item.Value));
            if (!changed) { return true; }
            ApplicationSettings.Commit(changes);
            if (changed && changes.Any(item => item.Name is nameof(Settings.EnablePlaylistUrlCompletion) or nameof(Settings.OverwritePlaylistUrlsWithCompletion)
                or nameof(Settings.EnableStellaFullPlaylistUrlCompletion) or nameof(Settings.PlaylistMd5UrlMappingTsvUri)))
            { workspacePort.SchedulePlaylistUrlCompletionRefresh("settings item confirmation"); }
        }
        catch (Exception exception)
        {
            RaisePropertyChanged(propertyName);
            reportApplyFailure(exception);
            return false;
        }
        // 項目保存の終端で確定値から不備の一覧を作り直します。保存は成功済みのため、作り直しの失敗は保存結果に混ぜず、
        // 設定操作の失敗経路で別に通知します。
        try { RefreshDeficiencies(); }
        catch (Exception exception) { reportApplyFailure(exception); }
        return true;
    }

    private bool refreshingSectionEditors;

    private void RaiseBmsListPropertyChanged(string propertyName)
    {
        if (refreshingSectionEditors) { return; }
        AdoptNewInstallSelection();
        RaisePropertyChanged(propertyName);
        RaisePropertyChanged(nameof(ReplacementBmsInstallDir));
        RaiseEnvironmentAvailabilityChanged();
        RaiseFieldReasonsChanged();
    }

    /// <summary>
    /// 導入先の選択を、BMS候補に合わせて整えます。選択がBMS候補から外れた場合と、確定導入先がBMS候補に戻って選び直しが不要になった場合は、
    /// 置換・新規のどちらでも選択なしに戻し、古い値を取消の可否や候補の破棄確認へ残さず、後で再び選び直しが必要になっても再表示しません。
    /// 新規の状態でBMS候補がちょうど1件で選択がその候補に含まれない場合は、その1件を表示上の選択にします（保存は確定ボタンまで行いません）。
    /// BMS候補が確定BMS一覧に戻った場合は、役目を終えた選択を捨てます。利用者が選んだ値がBMS候補に残り選び直しが必要な間は上書きしません。
    /// 置換の状態では事前選択しません。
    /// </summary>
    private void AdoptNewInstallSelection()
    {
        if (!RequiresReplacementBmsInstallDir
            || replacementBmsInstallDir != null && !AvailableBMSDirectories.Contains(replacementBmsInstallDir, StringComparer.OrdinalIgnoreCase))
        { replacementBmsInstallDir = null; }
        if (!RequiresReplacementBmsInstallDir || !string.IsNullOrEmpty(RemovedBmsInstallDir)) { return; }
        if (!HasBmsRootCandidateChanges) { replacementBmsInstallDir = null; return; }
        List<string> candidates = AvailableBMSDirectories;
        if (candidates.Count == 1 && !candidates.Contains(replacementBmsInstallDir, StringComparer.OrdinalIgnoreCase))
        { replacementBmsInstallDir = candidates[0]; }
    }

    /// <summary>確定候補の差し替えで選択が解除されても、同じ導入設定ページへ確定導入先を再適用します。</summary>
    private void RaiseConfirmedBmsSelectionChanged()
    {
        RaisePropertyChanged(nameof(ConfirmedBMSDirectories));
        RaisePropertyChanged(nameof(BMSInstallDir));
    }

    private void InitializeSectionEditors()
    {
        refreshingSectionEditors = true;
        try { InitializeSectionEditorsCore(); }
        finally { refreshingSectionEditors = false; }
        RaiseSectionCandidatesChanged();
    }

    private void InitializeSectionEditorsCore()
    {
        operationModeLR2DB = ApplicationSettings.OperationModeLR2DB;
        RefreshSectionCandidates();
        RefreshBmzCandidatesFromSettings();
        RefreshParsedLr2ConfigState(showSelectionError: false, useLr2Mode: ApplicationSettings.OperationModeLR2DB);
        RefreshBmsRootCandidatesFromSettings();
        CancelBmsRoots();
        RefreshCustomFolderAdditionalOutputBaseDirsFromSettings();
        RefreshPlayHistoryFolderDisplayPresetsFromSettings();
        audioDeviceTestWorkflow.OutputSelection = audioSettingsGateway.CaptureOutputSelection();
        audioDeviceTestWorkflow.ResetOutputCandidatesToConfirmedSettings();
        audioDeviceTestWorkflow.RestoreSelection();
        rightClickActionSettingsEditor.AcceptSavedSnapshot(ApplicationSettings.RightClickActionsJson);
        rightClickActionSettingsEditor.DiscardChanges();
        RaiseValidationStateChanged();
        RaiseEnvironmentAvailabilityChanged();
    }

    /// <summary>全候補を復元した後、選択肢・選択値・派生表示の順に再通知します。入力・保存・再読込みは開始しません。</summary>
    private void RaiseSectionCandidatesChanged()
    {
        RaisePropertyChanged(nameof(LR2ConfigBMSDirectories));
        RaisePropertyChanged(nameof(AvailableBMSDirectories));
        RaisePropertyChanged(nameof(ConfirmedBMSDirectories));
        RaisePropertyChanged(nameof(AvailableBeatorajaPlayers));
        RaisePropertyChanged(nameof(OperationModeLR2DB));
        RaisePropertyChanged(nameof(IsStandaloneOperationMode));
        RaisePropertyChanged(nameof(LR2RootPath));
        RaisePropertyChanged(nameof(LR2SongDBPath));
        RaisePropertyChanged(nameof(LR2ConfigXmlPath));
        RaisePropertyChanged(nameof(BeatorajaRootPath));
        RaiseScoreSourceChanged();
        RaisePropertyChanged(nameof(BeatorajaPlayerId));
        RaisePropertyChanged(nameof(BeatorajaScoreDbPath));
        RaisePropertyChanged(nameof(BeatorajaBmtTablePath));
        RaisePropertyChanged(nameof(EnvironmentBeatorajaPlayerId));
        RaisePropertyChanged(nameof(EnvironmentBeatorajaScoreDbPath));
        RaisePropertyChanged(nameof(EnvironmentBeatorajaBmtTablePath));
        RaisePropertyChanged(nameof(uBMplayPath));
        RaisePropertyChanged(nameof(BMIIDXViewPath));
        RaisePropertyChanged(nameof(UsePlayeruBMplay));
        RaisePropertyChanged(nameof(UsePlayerLR2body));
        RaisePropertyChanged(nameof(UsePlayerBMIIDXView));
        RaisePropertyChanged(nameof(UseInternalPlayer));
        RaisePropertyChanged(nameof(UseExternalPanelImage));
        RaisePropertyChanged(nameof(StagefilePath));
        RaisePropertyChanged(nameof(IsLR2BackupEnabled));
        RaisePropertyChanged(nameof(LR2CustomFolderOutputDir));
        RaisePropertyChanged(nameof(LR2CustomFolderAsRootOutputDir));
        RaisePropertyChanged(nameof(BMSInstallDir));
        RaiseBmtSettingsChanged();
        RaiseLr2PathPresentationChanged();
        RaiseValidationStateChanged();
        RaiseEnvironmentAvailabilityChanged();
    }

    /// <summary>実入力でスコア候補が変わったことを画面へ渡し、画面が非同期確定のTaskを所有します。</summary>
    internal event EventHandler ScoreSelectionChanged;

    /// <summary>取得元または選択中の取得元に必要な候補に未保存差分があるかを示します。</summary>
    public bool HasScoreSelectionChanges => scoreSource != ApplicationSettings.ScoreSource
        || IsBeatorajaScoreSourceSelected && HasBeatorajaPlayerChanges
        || IsBmzScoreSourceSelected && HasBmzScoreSettingsChanges;

    private bool HasBeatorajaPlayerChanges => scoreBeatorajaPlayerId != ApplicationSettings.BeatorajaPlayerId
        || scoreBeatorajaScoreDbPath != ApplicationSettings.BeatorajaScoreDbPath;

    /// <summary>選択した取得元に必要なスコア候補が成立しているかを示します。</summary>
    public bool IsScoreSelectionValid => IsBmzScoreSourceSelected
        ? IsBmzCandidateValid : GetScoreCandidateUnmetReason(out _) == null;

    /// <summary>現在の実操作と競合しないときにroot変更を受け付けます。</summary>
    public bool IsBeatorajaSelectionEnabled => IsSettingsOperationAvailable && IsBeatorajaSelectionCoreEnabled;

    private bool IsBeatorajaSelectionCoreEnabled => IsEnvironmentSelectionCoreEnabled;

    /// <summary>スコア入力はBMTと過去の読込み失敗から独立し、現在の実操作中だけ制限します。</summary>
    public bool IsScoreSelectionEnabled => IsEnvironmentSelectionEnabled;

    private void OnScoreSelectionChanged(bool bmzSettingsChanged = false)
    {
        ScoreSelectionChanged?.Invoke(this, bmzSettingsChanged ? BmzScoreSettingsChangedEventArgs.Instance : EventArgs.Empty);
    }

    /// <summary>音声出力の候補だけを確定し、現在の再生と譜面を維持します。</summary>
    internal void CommitAudioSettings()
    {
        if (!IsIndependentSectionEnabled || !audioDeviceTestWorkflow.CanCommitOutputSettings) { return; }
        try { audioDeviceTestWorkflow.CommitOutputSettings(); }
        catch (Exception exception) { if (!operationAdmission.IsAdmissionClosed) { reportApplyFailure(exception); } }
        finally { RaisePropertyChanged(nameof(CanRetryAudioSettings)); }
    }



    /// <summary>成立した音声候補の保存が未完了であることを示します。</summary>
    public bool CanRetryAudioSettings => audioDeviceTestWorkflow.CanCommitOutputSettings && audioDeviceTestWorkflow.IsOutputSettingsSaveRetryRequired;

    /// <summary>成立した画像候補の保存が未完了であることを示します。</summary>
    public bool CanRetryImageSettings => (!imageUseExternalPanelImage || IsStagefilePathValid(imageStagefilePath))
        && (imageUseExternalPanelImage != ApplicationSettings.UseExternalPanelImage || imageStagefilePath != ApplicationSettings.StagefilePath);

    /// <summary>外部画像の使用方針とパスを一組で保存し現在表示へ反映します。</summary>
    internal void CommitImageSettings()
    {
        if (!IsIndependentSectionEnabled) { return; }
        if (!CanRetryImageSettings) { return; }
        if (TryCommitSetting(nameof(UseExternalPanelImage),
            (nameof(Settings.UseExternalPanelImage), imageUseExternalPanelImage),
            (nameof(Settings.StagefilePath), imageStagefilePath))) { playbackRuntimePort.NotifySettingsChanged(); }
        RaisePropertyChanged(nameof(CanRetryImageSettings));
    }



    /// <summary>
    /// 保存済みの環境で一回初期化します。初期化を始めると決まった時点（読取り専用の準備と確認が終わり、最初の書込みの直前）で設定画面を閉じ、
    /// 以後はメイン画面で必須出力・UI公開の終端まで続けます。閉じた後に成功以外（終了の要求を除く）で終わり、有効なライブラリがなく受付も閉じていなければ、
    /// 受理した操作と受付がすべて終わった後に、失敗の案内に続けて設定画面を開き直します。
    /// </summary>
    /// <remarks>画面の閉鎖後はWindowのDataContextが外れるため、画面側は呼出し時点で捕捉したこの ViewModel の入口を呼びます。</remarks>
    internal async Task StartConfirmedEnvironmentAsync()
    {
        bool reopen = false;
        await RunSettingsOperationAsync(async () => reopen = await StartConfirmedEnvironmentCoreAsync(), requiresPresentation: true);
        if (!reopen || statePort.HasActiveLibraryProfile || operationAdmission.IsAdmissionClosed) { return; }
        // 呼出元を、開き直した画面の閉鎖まで待たせません。
        try { RequestOpen(deferPresentation: true); }
        catch (Exception exception) { reportApplyFailure(exception); }
    }

    /// <summary>受理済み設定操作として実行し、設定の単一受付を再取得しません。</summary>
    /// <returns>この操作で設定画面を閉じ、結果が終了の要求でなく、開き直しの条件を呼出元が確かめる必要がある場合だけ true。</returns>
    private async Task<bool> StartConfirmedEnvironmentCoreAsync()
    {
        if (statePort.HasActiveLibraryProfile || !IsEnvironmentSelectionCoreEnabled) { return false; }
        if (!operationAdmission.CanEnter || !customFolderOutputPort.CanBeginOutputOperation)
        {
            await ShowUiMessageAsync(Resources.Warn_LibraryOperationBusy, Resources.Warning, UiDialogIcon.Exclamation, "initial settings admission");
            return false;
        }
        IsEditCompletionInProgress = true;
        SetEnvironmentTransitionInProgress(true);
        bool closed = false;
        StartupInitializationResult initialization = null;
        try
        {
            LeapYearFolderRepairApproval approval = await statePort.PrepareLibraryInitializationAsync();
            await RunLibrarySettingsOperationAsync(async capability =>
                    initialization = await statePort.InitializeLibraryAsync(capability, approval, forceBeatorajaBmtProjection: true,
                        initializationCommitted: () => { ClosePresentation(); closed = true; }),
                // 閉じた後は通常起動と同じ失敗通知だけを出し、設定操作の失敗通知を重ねません。
                failureReporter: failure =>
                {
                    if (closed) { return statePort.PresentInitializationFailureAsync(failure); }
                    reportApplyFailure(failure);
                    return Task.CompletedTask;
                });
            // 終了の要求は初期化の生の結果で判定します。成功のまま必須公開の途中で終了へ変わるなど結果に現れない終了は、
            // 呼出元（StartConfirmedEnvironmentAsync）の受付の閉鎖の確認で打ち切るため、ここでは扱いません。
            return closed && initialization?.Outcome is not (StartupInitializationOutcome.ExitRequested or StartupInitializationOutcome.ShutdownRequested);
        }
        catch (OperationCanceledException) when (operationAdmission.IsAdmissionClosed) { }
        catch (Exception exception) { if (!operationAdmission.IsAdmissionClosed) { reportApplyFailure(exception); } }
        finally { SetEnvironmentTransitionInProgress(false); IsEditCompletionInProgress = false; }
        return false;
    }

    /// <summary>局所操作のライブラリ受付・処理・cleanup・受付外通知を同じTaskで追跡し、処理の成否にかかわらず親L/P解放後にモデル通知を実行します。</summary>
    /// <param name="failureReporter">受付外の失敗通知。省略時は設定操作の失敗通知（<c>reportApplyFailure</c>）です。</param>
    private async Task<bool> RunLibrarySettingsOperationAsync(Func<LibraryFileMutationCapability, Task<StartupInitializationResult>> operation, Func<Exception> primaryFailure = null, Action postAdmission = null,
        Func<Exception, Task> failureReporter = null)
    {
        if (!TryBeginBothSettingsAdmissions(out IDisposable lease, out LibraryFileMutationLease playlistLease))
        {
            await ShowUiMessageAsync(Resources.Warn_LibraryOperationBusy, Resources.Warning, UiDialogIcon.Exclamation, "settings section admission");
            return false;
        }
        StartupInitializationResult result = null;
        using LibraryFileMutationCapability playlistCapability = playlistLease.CreateMutationCapability();
        try
        {
            Task CompleteSection() => CompleteAcceptedSettingsOperationAsync(lease, async capability => result = await operation(capability),
                playlistCapability, playlistLease, () => result, primaryFailure, postAdmission);
            if (workspacePort.HasPlaylistTables)
            { await workspacePort.RunWithPlaylistOperationNotificationsAsync(CompleteSection, "settings library section terminal"); }
            else { await CompleteSection(); }
            return true;
        }
        catch (LibraryDirectoryPreflightException) { return false; }
        catch (Exception exception)
        {
            if (!operationAdmission.IsAdmissionClosed)
            {
                if (failureReporter != null) { await failureReporter(exception); } else { reportApplyFailure(exception); }
            }
            return false;
        }
    }

    /// <summary>取得元の切替またはBMZ設定の入力を受理し、必要なスコア読込みと必須表示の終端を待ちます。</summary>
    /// <param name="bmzSettingsChanged">取得元の選択ではなくBMZ欄から確定する場合はtrueです。</param>
    internal Task CommitScoreSettingsAsync(bool bmzSettingsChanged = false)
        => RunSettingsOperationAsync(() => CommitScoreSettingsCoreAsync(bmzSettingsChanged));

    /// <summary>今回の入力に必要な項目を受理済みの設定操作で確定し、取得元に影響する変更を再読込みします。</summary>
    /// <param name="bmzSettingsChanged">BMZ欄からの入力の場合は、別取得元の選択候補をそのまま保ちます。</param>
    internal async Task CommitScoreSettingsCoreAsync(bool bmzSettingsChanged = false)
    {
        if (!IsSectionCompletionEnabled || statePort.IsLibraryOperationInProgress) { return; }

        bool saveBmz = bmzSettingsChanged || IsBmzScoreSourceSelected;
        if (saveBmz && !CanCommitBmzScoreSettings) { return; }
        if (!saveBmz && GetScoreCandidateUnmetReason(out _) is string unmetReason) { ShowSettingValidationError(unmetReason); return; }
        if (!saveBmz && !HasScoreSelectionChanges) { return; }

        ActiveScoreSource source = bmzSettingsChanged && !IsBmzScoreSourceSelected ? ApplicationSettings.ScoreSource : scoreSource;
        bool requiresReload = statePort.HasActiveLibraryProfile && (!saveBmz || source == ActiveScoreSource.Bmz);
        (string Name, object Value)[] changes = (saveBmz, source) switch
        {
            (true, ActiveScoreSource.Bmz) => [(nameof(Settings.ScoreSource), source),
                (nameof(Settings.BmzDataDirectory), bmzDataDirectory), (nameof(Settings.BmzProfileId), bmzProfileId)],
            (true, _) => [(nameof(Settings.BmzDataDirectory), bmzDataDirectory), (nameof(Settings.BmzProfileId), bmzProfileId)],
            (false, ActiveScoreSource.Beatoraja) => [(nameof(Settings.ScoreSource), source),
                (nameof(Settings.BeatorajaPlayerId), scoreBeatorajaPlayerId), (nameof(Settings.BeatorajaScoreDbPath), scoreBeatorajaScoreDbPath)],
            _ => [(nameof(Settings.ScoreSource), source)]
        };

        IsEditCompletionInProgress = true;
        try
        {
            async Task<StartupInitializationResult> SaveAndReload(LibraryFileMutationCapability capability)
            {
                ApplicationSettings.Commit(changes);
                if (!saveBmz && source == ActiveScoreSource.Beatoraja)
                { DiscardConflictingCandidates(ConflictingCandidates.BeatorajaScore); }
                else if (!bmzSettingsChanged) { RaiseScoreSourceChanged(); }
                return requiresReload ? await statePort.ReloadScoresOnlyAsync(capability) : null;
            }
            if (requiresReload) { await RunLibrarySettingsOperationAsync(SaveAndReload); }
            else if (operationAdmission.CanEnter && customFolderOutputPort.CanBeginOutputOperation) { await SaveAndReload(null); }
        }
        catch (Exception exception) { if (!operationAdmission.IsAdmissionClosed) { reportApplyFailure(exception); } }
        finally { IsEditCompletionInProgress = false; RefreshDeficiencies(); RaiseEnvironmentAvailabilityChanged(); }
    }

    /// <summary>新rootを独立確定し、確定済みスコア使用方針とBMT方針で両取得先を反映します。旧root前提の候補は採用点でだけ破棄します。</summary>
    internal Task CommitBeatorajaRootSettingsAsync(string root = null) => RunSettingsOperationAsync(() => CommitBeatorajaRootSettingsCoreAsync(root));

    /// <summary>受理済み設定操作として実行し、設定の単一受付を再取得しません。</summary>
    internal async Task CommitBeatorajaRootSettingsCoreAsync(string root = null)
    {
        if (!IsSectionCompletionEnabled || statePort.IsLibraryOperationInProgress) { return; }
        if (!IsBeatorajaSelectionCoreEnabled) { return; }
        root ??= environmentBeatorajaRootPath;
        if (string.Equals(root, ApplicationSettings.BeatorajaRootPath, StringComparison.OrdinalIgnoreCase)) { return; }
        string player = ResolveRootPlayer(root);
        string scorePath = BeatorajaConfigService.GetScoreDbPath(root, player);
        string tablePath = BeatorajaConfigService.GetTablePath(root);
        var previous = BeatorajaBmtOptionsSnapshot.CreateCurrent(ApplicationSettings);
        var target = new BeatorajaBmtOptionsSnapshot
        {
            BeatorajaRootPath = root,
            BeatorajaBmtTablePath = tablePath,
            EnableBeatorajaBmtOutput = previous.EnableBeatorajaBmtOutput,
            KeepBeatorajaBmtFilesWhenOutputDisabled = previous.KeepBeatorajaBmtFilesWhenOutputDisabled,
            RegisterBeatorajaBmtUrls = previous.RegisterBeatorajaBmtUrls,
            BeatorajaBmtHashOutputMode = previous.BeatorajaBmtHashOutputMode
        };
        bool useScore = ApplicationSettings.ScoreSource == ActiveScoreSource.Beatoraja;
        if (!BeatorajaConfigService.IsBeatorajaRootPathValid(root)
            || target.EnableBeatorajaBmtOutput && string.IsNullOrWhiteSpace(tablePath))
        { ShowSettingValidationError(Resources.Error_InvalidBeatorajaRootPath); return; }
        if (useScore && !IsBeatorajaScoreDbPathValid(scorePath))
        { ShowSettingValidationError(Resources.Error_InvalidBeatorajaScoreDbPath); return; }
        if (!await ConfirmCandidateSwitchAsync(ConflictingCandidates.BeatorajaScore | ConflictingCandidates.Bmt)) { return; }
        if (!IsBeatorajaSelectionCoreEnabled) { return; }
        IsEditCompletionInProgress = true;
        Exception bmtFailure = null;
        try
        {
            async Task<StartupInitializationResult> SaveAndReflect(LibraryFileMutationCapability capability)
            {
                if (!BeatorajaConfigService.IsBeatorajaRootPathValid(root)
                    || target.EnableBeatorajaBmtOutput && string.IsNullOrWhiteSpace(tablePath))
                { throw new InvalidOperationException(Resources.Error_InvalidBeatorajaRootPath); }
                if (useScore && !IsBeatorajaScoreDbPathValid(scorePath))
                { throw new InvalidOperationException(Resources.Error_InvalidBeatorajaScoreDbPath); }
                BeatorajaBmtPreparation preparation = statePort.HasActiveLibraryProfile
                    ? await workspacePort.PrepareBeatorajaBmtSettingsAsync(previous, target, capability.PlaylistCapability) : null;
                ApplicationSettings.Commit((nameof(Settings.BeatorajaRootPath), root),
                    (nameof(Settings.BeatorajaPlayerId), player), (nameof(Settings.BeatorajaScoreDbPath), scorePath),
                    (nameof(Settings.BeatorajaBmtTablePath), tablePath));
                DiscardConflictingCandidates(ConflictingCandidates.BeatorajaScore | ConflictingCandidates.Bmt);
                environmentBeatorajaRootPath = root;
                RefreshEnvironmentBeatorajaCandidate();
                RaisePropertyChanged(nameof(BeatorajaRootPath));
                if (preparation != null)
                {
                    try { await workspacePort.CompleteBeatorajaBmtSettingsAsync(preparation, capability.PlaylistCapability); }
                    catch (Exception failure) { bmtFailure = failure; }
                }
                return statePort.HasActiveLibraryProfile && useScore ? await statePort.ReloadScoresOnlyAsync(capability) : null;
            }
            if (statePort.HasActiveLibraryProfile) { await RunLibrarySettingsOperationAsync(SaveAndReflect, () => bmtFailure); }
            else if (operationAdmission.CanEnter && customFolderOutputPort.CanBeginOutputOperation) { await SaveAndReflect(null); }
        }
        catch (Exception exception) { if (!operationAdmission.IsAdmissionClosed) { reportApplyFailure(exception); } }
        finally { IsEditCompletionInProgress = false; RefreshDeficiencies(); RaiseEnvironmentAvailabilityChanged(); }
    }

    private static string ResolveRootPlayer(string root)
    {
        List<string> players = BeatorajaConfigService.GetPlayerIds(root);
        string configured = BeatorajaConfigService.GetConfiguredPlayerId(root);
        return players.Contains(configured, StringComparer.OrdinalIgnoreCase) ? configured : players.FirstOrDefault() ?? string.Empty;
    }

    /// <summary>BMT自身の候補と確定rootから新先を準備し、設定採用後にURLを切り替えて旧先を整理します。同値でも全表を再生成します。</summary>
    internal Task CommitBmtSettingsAsync() => RunSettingsOperationAsync(() => CommitBmtSettingsCoreAsync());

    /// <summary>受理済み設定操作として実行し、設定の単一受付を再取得しません。</summary>
    internal async Task CommitBmtSettingsCoreAsync()
    {
        if (IsEditCompletionInProgress || IsAudioDeviceTestInProgress || statePort.IsLibraryOperationInProgress) { return; }
        string root = ApplicationSettings.BeatorajaRootPath;
        string tablePath = BeatorajaConfigService.GetTablePath(root);
        if (BmtCandidateUnmetReason is string unmetReason) { ShowSettingValidationError(unmetReason); return; }
        if (bmtEnableBeatorajaBmtOutput && !ApplicationSettings.EnableBeatorajaBmtOutput
            && workspacePort.HasUnimportedBeatorajaTableUrlsForBmtOutputGuide(root)
            && !ShowUiConfirmation(Resources.Confirm_enable_beatoraja_bmt_output_before_table_url_import,
                Resources.Confirm, UiDialogIcon.Exclamation, UiDialogButton.OKCancel, "BMT enable confirmation")) { return; }
        var target = new BeatorajaBmtOptionsSnapshot
        {
            BeatorajaRootPath = root,
            BeatorajaBmtTablePath = tablePath,
            EnableBeatorajaBmtOutput = bmtEnableBeatorajaBmtOutput,
            KeepBeatorajaBmtFilesWhenOutputDisabled = bmtKeepBeatorajaBmtFilesWhenOutputDisabled,
            RegisterBeatorajaBmtUrls = bmtRegisterBeatorajaBmtUrls,
            BeatorajaBmtHashOutputMode = bmtBeatorajaBmtHashOutputMode
        };
        var previous = BeatorajaBmtOptionsSnapshot.CreateCurrent(ApplicationSettings);
        IsEditCompletionInProgress = true;
        LibraryFileMutationLease lease = null;
        try
        {
            if (statePort.HasActiveLibraryProfile && !TryBeginRequiredPlaylistOutput(out lease))
            {
                await ShowUiMessageAsync(Resources.Warn_LibraryOperationBusy, Resources.Warning, UiDialogIcon.Exclamation, "BMT section admission");
                return;
            }
            async Task CompleteAcceptedSection()
            {
                using (lease)
                using (LibraryFileMutationCapability capability = lease?.CreateMutationCapability())
                {
                    BeatorajaBmtPreparation preparation = statePort.HasActiveLibraryProfile
                        ? await workspacePort.PrepareBeatorajaBmtSettingsAsync(previous, target, capability) : null;
                    ApplicationSettings.Commit((nameof(Settings.EnableBeatorajaBmtOutput), target.EnableBeatorajaBmtOutput),
                        (nameof(Settings.KeepBeatorajaBmtFilesWhenOutputDisabled), target.KeepBeatorajaBmtFilesWhenOutputDisabled),
                        (nameof(Settings.RegisterBeatorajaBmtUrls), target.RegisterBeatorajaBmtUrls),
                        (nameof(Settings.BeatorajaBmtHashOutputMode), target.BeatorajaBmtHashOutputMode),
                        (nameof(Settings.BeatorajaBmtTablePath), target.BeatorajaBmtTablePath));
                    CancelBmtSettings();
                    if (string.Equals(environmentBeatorajaRootPath, target.BeatorajaRootPath, StringComparison.OrdinalIgnoreCase))
                    { beatorajaBmtTablePath = target.BeatorajaBmtTablePath; }
                    RaisePropertyChanged(nameof(BeatorajaBmtTablePath));
                    RaisePropertyChanged(nameof(EnvironmentBeatorajaBmtTablePath));
                    if (preparation != null) { await workspacePort.CompleteBeatorajaBmtSettingsAsync(preparation, capability); }
                }
            }
            if (statePort.HasActiveLibraryProfile)
            { await workspacePort.RunWithPlaylistOperationNotificationsAsync(CompleteAcceptedSection, "settings section terminal"); }
            else { await CompleteAcceptedSection(); }
        }
        catch (Exception exception) { if (!operationAdmission.IsAdmissionClosed) { reportApplyFailure(exception); } }
        finally { IsEditCompletionInProgress = false; RefreshDeficiencies(); RaiseEnvironmentAvailabilityChanged(); }
    }

    /// <summary>BMTの未確定入力だけを取消します。</summary>
    internal void CancelBmtSettings()
    {
        bmtEnableBeatorajaBmtOutput = ApplicationSettings.EnableBeatorajaBmtOutput;
        bmtKeepBeatorajaBmtFilesWhenOutputDisabled = ApplicationSettings.KeepBeatorajaBmtFilesWhenOutputDisabled;
        bmtRegisterBeatorajaBmtUrls = ApplicationSettings.RegisterBeatorajaBmtUrls;
        bmtBeatorajaBmtHashOutputMode = ApplicationSettings.BeatorajaBmtHashOutputMode;
        RaiseBmtSettingsChanged();
    }

    /// <summary>BMT候補の値と操作可否だけを通知し、出力や確定を開始しません。</summary>
    private void RaiseBmtSettingsChanged()
    {
        RaisePropertyChanged(nameof(EnableBeatorajaBmtOutput));
        RaisePropertyChanged(nameof(KeepBeatorajaBmtFilesWhenOutputDisabled));
        RaisePropertyChanged(nameof(RegisterBeatorajaBmtUrls));
        RaisePropertyChanged(nameof(BeatorajaBmtHashOutputMode));
        RaiseEnvironmentAvailabilityChanged();
    }
    private string replacementBmsInstallDir;

    /// <summary>他の操作が採用されたときだけ破棄する、未確定の設定範囲です。受理済みの処理入力は含めません。</summary>
    [Flags]
    internal enum ConflictingCandidates { None = 0, Bms = 1, Lr2Details = 2, BeatorajaScore = 4, Bmt = 8, Lr2Mode = 16, BeatorajaRoot = 32 }

    private ConflictingCandidates GetConflictingCandidates(ConflictingCandidates sections)
    {
        ConflictingCandidates result = ConflictingCandidates.None;
        if (sections.HasFlag(ConflictingCandidates.Bms) && HasBmsRootOrInstallSelectionChanges) { result |= ConflictingCandidates.Bms; }
        if (sections.HasFlag(ConflictingCandidates.Lr2Details) && (CaptureEnvironmentCandidate() with { OperationModeLR2DB = ApplicationSettings.OperationModeLR2DB }) != EnvironmentSettingsChange.Capture(ApplicationSettings)) { result |= ConflictingCandidates.Lr2Details; }
        if (sections.HasFlag(ConflictingCandidates.BeatorajaScore)
            && (HasBeatorajaPlayerChanges || !IsBmzScoreSourceSelected && scoreSource != ApplicationSettings.ScoreSource))
        { result |= ConflictingCandidates.BeatorajaScore; }
        if (sections.HasFlag(ConflictingCandidates.Bmt) && HasBmtSelectionChanges) { result |= ConflictingCandidates.Bmt; }
        if (sections.HasFlag(ConflictingCandidates.Lr2Mode) && operationModeLR2DB != ApplicationSettings.OperationModeLR2DB) { result |= ConflictingCandidates.Lr2Mode; }
        if (sections.HasFlag(ConflictingCandidates.BeatorajaRoot) && !string.Equals(environmentBeatorajaRootPath, ApplicationSettings.BeatorajaRootPath, StringComparison.OrdinalIgnoreCase)) { result |= ConflictingCandidates.BeatorajaRoot; }
        return result;
    }

    /// <summary>独立導入先の変更に、設定担当が所有するBMS候補破棄確認が必要かを示します。実処理のBusyは含めません。</summary>
    internal bool RequiresBmsInstallDirectoryConfirmation => GetConflictingCandidates(ConflictingCandidates.Bms) != ConflictingCandidates.None;

    /// <summary>競合する未確定範囲の名称を含む確認を作ります。受理済みの処理入力は案内の対象に含めません。</summary>
    private string BuildCandidateDiscardConfirmation(ConflictingCandidates sections)
    {
        ConflictingCandidates conflicts = GetConflictingCandidates(sections);
        if (conflicts == ConflictingCandidates.None) { return null; }
        var names = new List<string>();
        if (conflicts.HasFlag(ConflictingCandidates.Bms)) { names.Add(Resources.Standalone_BMSDirectories.Trim().TrimEnd(':', '：')); }
        if (conflicts.HasFlag(ConflictingCandidates.Lr2Details)) { names.Add(Resources.Settings_lr2_detailed_paths); }
        if (conflicts.HasFlag(ConflictingCandidates.BeatorajaScore)) { names.Add(Resources.Score_and_play_history_source); }
        if (conflicts.HasFlag(ConflictingCandidates.Bmt)) { names.Add(Resources.Use_beatoraja_bmt_output); }
        if (conflicts.HasFlag(ConflictingCandidates.Lr2Mode)) { names.Add(Resources.Operation_Mode_LR2); }
        if (conflicts.HasFlag(ConflictingCandidates.BeatorajaRoot)) { names.Add(Resources.FilePath_beatoraja_root); }
        return FormatResource(Resources.Settings_confirm_discard_conflicting_candidates, string.Join(" / ", names));
    }

    /// <summary>非同期操作の確認をUIを塞がずに待ちます。実際に破棄する範囲名を示し、候補破棄は採用点へ残します。</summary>
    internal async Task<bool> ConfirmCandidateSwitchAsync(ConflictingCandidates sections)
    {
        string message = BuildCandidateDiscardConfirmation(sections);
        return message == null || await ShowUiConfirmationAsync(message, "Settings candidate switch");
    }

    private async Task<bool> ShowUiConfirmationAsync(string message, string routeName)
        => ToUiConfirmationDecision(await schemaDialogs.ConfirmAsync(new BeMusicSeeker.Views.Dialogs.UiConfirmationRequest(
            message, Resources.Confirm, UiDialogButton.OKCancel, UiDialogIcon.Question)), routeName);

    /// <summary>実受付・最終検証後の採用点で、関係する未確定範囲だけを最新確定値へ戻します。</summary>
    internal void DiscardConflictingCandidates(ConflictingCandidates sections)
    {
        ConflictingCandidates conflicts = GetConflictingCandidates(sections);
        if (conflicts.HasFlag(ConflictingCandidates.Bms)) { CancelBmsRoots(); }
        if ((conflicts & (ConflictingCandidates.Lr2Details | ConflictingCandidates.Lr2Mode)) != 0) { CancelEnvironment(); }
        if (conflicts.HasFlag(ConflictingCandidates.BeatorajaRoot))
        {
            environmentBeatorajaRootPath = ApplicationSettings.BeatorajaRootPath;
            RefreshEnvironmentBeatorajaCandidate();
            RaisePropertyChanged(nameof(BeatorajaRootPath));
        }
        if (sections.HasFlag(ConflictingCandidates.BeatorajaScore))
        {
            if (!IsBmzScoreSourceSelected) { scoreSource = ApplicationSettings.ScoreSource; }
            scoreBeatorajaPlayerId = ApplicationSettings.BeatorajaPlayerId;
            scoreBeatorajaScoreDbPath = ApplicationSettings.BeatorajaScoreDbPath;
            RaiseScoreSourceChanged();
            RaiseEnvironmentBeatorajaCandidateChanged();
        }
        if (conflicts.HasFlag(ConflictingCandidates.Bmt)) { CancelBmtSettings(); }
    }

    /// <summary>補助操作の既存確認へ、実行対象を変える未確定入力の破棄案内だけを併記します。</summary>
    internal string BuildAuxiliaryOperationConfirmation(string message, ConflictingCandidates sections)
    {
        string discard = BuildCandidateDiscardConfirmation(sections);
        return discard == null ? message : message + Environment.NewLine + Environment.NewLine + discard;
    }

    /// <summary>終了を伴う確認へ、未確定候補を次回へ引き継がない案内を統合します。</summary>
    internal string BuildExitOperationConfirmation(string message)
        => message + Environment.NewLine + Environment.NewLine + Resources.Settings_candidates_discarded_on_exit;

    private async Task<bool> PrepareBmsCandidateEditAsync()
    {
        if (!IsBmsSearchRootEditorCoreEnabled) { return false; }
        if (!await ConfirmCandidateSwitchAsync(ConflictingCandidates.Lr2Details) || !IsBmsSearchRootEditorCoreEnabled) { return false; }
        return true;
    }

    private async Task<bool> PrepareLr2CandidateEditAsync()
    {
        if (!IsEnvironmentSelectionCoreEnabled) { return false; }
        if (!await ConfirmCandidateSwitchAsync(ConflictingCandidates.Bms) || !IsEnvironmentSelectionCoreEnabled) { return false; }
        return true;
    }

    /// <summary>
    /// 確定導入先がBMS候補に含まれず選び直しが必要な間の、導入先の選択です。置換（確定BMS一覧にある導入先を外した）では変更後のインストール先、
    /// 新規（導入先が未設定または確定BMS一覧にない）では新規インストール先として、BMS一覧の確定で保存します。選択だけでは保存しません。
    /// null の書込みは、選択がある間は無視して現在値を再通知します。ComboBoxの一覧の差し替えによる選択解除で利用者の選択を失わないためで、
    /// 選択を捨てるのはBMS候補の変更に合わせた整理（<see cref="AdoptNewInstallSelection"/>）、取消、確定です。
    /// </summary>
    public string ReplacementBmsInstallDir
    {
        get => replacementBmsInstallDir;
        set
        {
            // 一覧の差し替えで選択欄が選択を解除しても、利用者が選んだ値を失いません。
            if (value == null && replacementBmsInstallDir != null) { RaisePropertyChanged(); return; }
            replacementBmsInstallDir = value; RaisePropertyChanged(); RaiseEnvironmentAvailabilityChanged();
        }
    }

    /// <summary>BMS一覧または代替導入先に取消可能な局所編集があるかを示します。</summary>
    public bool CanCancelBmsRoots => IsEditCompletionEnabled && HasBmsRootOrInstallSelectionChanges;

    /// <summary>
    /// BMS候補が確定BMS一覧と異なるか、確定に使われる導入先の選択があるかを示します。取消の可否と候補の破棄確認が共有します。
    /// 導入先の選択は、確定導入先がBMS候補から外れていて選び直しが必要な間に、BMS候補に含まれる値だけを未確定の変更として数えます。
    /// </summary>
    private bool HasBmsRootOrInstallSelectionChanges => HasBmsRootCandidateChanges
        || RequiresReplacementBmsInstallDir && AvailableBMSDirectories.Contains(replacementBmsInstallDir, StringComparer.OrdinalIgnoreCase);

    /// <summary>有効な今回入力を、公開値と同値でも関連媒体へ明示保存できます。</summary>
    public bool CanConfirmBmsRoots => IsEditCompletionEnabled && !statePort.IsLibraryOperationInProgress
        && CheckBmsRootsBeforeConfirmation(out _)
        && (!RequiresReplacementBmsInstallDir || AvailableBMSDirectories.Contains(replacementBmsInstallDir, StringComparer.OrdinalIgnoreCase));

    /// <summary>確定rootと表の出力先で成立する今回BMT候補の確定・全表再更新を受け付けます。未成立の理由は欄の直下に示します。</summary>
    public bool CanConfirmBmtSettings => IsEnvironmentSelectionEnabled && BmtCandidateUnmetReason == null;

    /// <summary>BMTの未確定オプションだけに取消可能な差分があるかを示します。</summary>
    public bool CanCancelBmtSettings => IsSectionCompletionEnabled && HasBmtSelectionChanges;

    private bool HasBmtSelectionChanges => (bmtEnableBeatorajaBmtOutput != ApplicationSettings.EnableBeatorajaBmtOutput
        || bmtKeepBeatorajaBmtFilesWhenOutputDisabled != ApplicationSettings.KeepBeatorajaBmtFilesWhenOutputDisabled
        || bmtRegisterBeatorajaBmtUrls != ApplicationSettings.RegisterBeatorajaBmtUrls
        || bmtBeatorajaBmtHashOutputMode != ApplicationSettings.BeatorajaBmtHashOutputMode);


    /// <summary>確定導入先が確定BMS一覧にある有効な値で、BMS候補から外れる（置換）状態かを示します。</summary>
    public bool IsBmsInstallDirReplacement => RequiresReplacementBmsInstallDir && !string.IsNullOrEmpty(RemovedBmsInstallDir);

    /// <summary>確定導入先が未設定または確定BMS一覧にない無効な値で、BMS候補が未確定の間だけ新規インストール先の選択を示します。</summary>
    public bool IsNewBmsInstallDir => RequiresReplacementBmsInstallDir && string.IsNullOrEmpty(RemovedBmsInstallDir) && HasBmsRootCandidateChanges;

    /// <summary>一般ページに導入先の選択欄を出すかを示します。置換と新規のどちらかです。</summary>
    public bool IsBmsInstallDirFieldVisible => IsBmsInstallDirReplacement || IsNewBmsInstallDir;

    /// <summary>確定導入先がBMS候補に含まれない、つまり導入先を選び直す必要があるかを示します。</summary>
    public bool RequiresReplacementBmsInstallDir => !AvailableBMSDirectories.Contains(ApplicationSettings.BMSInstallDir, StringComparer.OrdinalIgnoreCase);

    /// <summary>一覧から除く確定済み導入先です。変更先の選択だけでは保存値を置換しません。</summary>
    public string RemovedBmsInstallDir => GetConfirmedBmsRoots().Contains(ApplicationSettings.BMSInstallDir, StringComparer.OrdinalIgnoreCase)
        ? ApplicationSettings.BMSInstallDir : string.Empty;

    /// <summary>残存候補への包含で変更先を検証し、削除対象の再選択と元から無効な設定を区別します。</summary>
    public string ReplacementBmsInstallDirValidationMessage => !RequiresReplacementBmsInstallDir
        || AvailableBMSDirectories.Contains(replacementBmsInstallDir, StringComparer.OrdinalIgnoreCase) ? string.Empty
        : AvailableBMSDirectories.Count == 0 ? Resources.Settings_replacement_install_empty
        : IsBmsInstallDirReplacement ? Resources.Settings_replacement_install_required
        : Resources.Error_InstallDirNotSelected;

    /// <summary>選択が有効な候補になるまで必須入力表示を維持します。置換は<c>Error</c>、新規の選択待ちは確定前の案内として<c>Warning</c>です。</summary>
    public string ReplacementBmsInstallDirValidationStatus => string.IsNullOrEmpty(ReplacementBmsInstallDirValidationMessage) ? string.Empty
        : IsBmsInstallDirReplacement ? "Error" : "Warning";

    /// <summary>実操作は編集中の環境候補ではなく保存済みのrootを使います。</summary>
    internal string ConfirmedBeatorajaRootPath => ApplicationSettings.BeatorajaRootPath;

    private IReadOnlyList<string> GetConfirmedBmsRoots()
    {
        // 初回設定画面だけは未設定XMLを許容し、実ライブラリの読取り契約と区別します。
        if (ApplicationSettings.OperationModeLR2DB && GetConfirmedLr2Owner() == null) { return []; }
        return bmsRootRegistrations.CaptureUserRoots();
    }

    /// <summary>今回のBMS一覧と明示代替導入先を捕捉し、同値でも関連媒体を再保存して公開後に必要な差分再読込みを実行します。</summary>
    internal Task CommitBmsRootsAsync() => RunSettingsOperationAsync(() => CommitBmsRootsCoreAsync());

    /// <summary>受理済み設定操作として実行し、設定の単一受付を再取得しません。</summary>
    internal async Task CommitBmsRootsCoreAsync()
    {
        if (IsEditCompletionInProgress || IsAudioDeviceTestInProgress || statePort.IsLibraryOperationInProgress) { return; }
        IReadOnlyList<string> roots = AvailableBMSDirectories.ToArray();
        string replacementInstall = replacementBmsInstallDir;
        if (!CheckBmsRootsBeforeConfirmation(out string rootError, roots))
        {
            ShowSettingValidationError(rootError);
            return;
        }
        string install = ApplicationSettings.BMSInstallDir;
        if (!roots.Contains(install, StringComparer.OrdinalIgnoreCase))
        {
            if (!roots.Contains(replacementInstall, StringComparer.OrdinalIgnoreCase))
            {
                ShowSettingValidationError(Resources.Error_InvalidBmsInstallDir);
                return;
            }
            install = replacementInstall;
        }
        if (!await ConfirmCandidateSwitchAsync(ConflictingCandidates.Lr2Details) || !IsSectionCompletionEnabled || statePort.IsLibraryOperationInProgress) { return; }
        IsEditCompletionInProgress = true;
        Action pendingPublication = null;
        try
        {
            async Task<StartupInitializationResult> SaveAndReload(LibraryFileMutationCapability capability)
            {
                if (!CheckBmsRootsBeforeConfirmation(out string latestError, roots)) { ShowSettingValidationError(latestError); return null; }
                if (!roots.Contains(install, StringComparer.OrdinalIgnoreCase))
                {
                    ShowSettingValidationError(Resources.Error_InvalidBmsInstallDir); return null;
                }
                DiscardConflictingCandidates(ConflictingCandidates.Lr2Details);
                bmsRootRegistrations.SaveUserRoots(roots, install);
                RefreshBmsRootCandidatesFromSettings();
                replacementBmsInstallDir = null;
                RaisePropertyChanged(nameof(ReplacementBmsInstallDir));
                if (statePort.HasActiveLibraryProfile)
                {
                    statePort.ReevaluatePendingPackagesForSearchRoots(capability, out pendingPublication);
                    return await ReloadFileDiffAsync(capability, CaptureConfirmedSearchRoots());
                }
                return null;
            }
            if (statePort.HasActiveLibraryProfile) { await RunLibrarySettingsOperationAsync(SaveAndReload, postAdmission: () => pendingPublication?.Invoke()); }
            else { await SaveAndReload(null); }
        }
        catch (Exception exception) { if (!operationAdmission.IsAdmissionClosed) { reportApplyFailure(exception); } }
        finally { IsEditCompletionInProgress = false; RefreshDeficiencies(); RaiseEnvironmentAvailabilityChanged(); }
    }

    /// <summary>利用者候補ではなく確定済み登録と配置から、存在確認前の実検索範囲を捕捉します。</summary>
    private Lr2SearchRootSnapshot CaptureConfirmedSearchRoots()
    {
        BmsLibraryOptionsSnapshot options = BmsLibraryOptionsSnapshot.CreateCurrent(ApplicationSettings,
            customFolderOutputPort.CustomFolderOutputSettings) with
        { StandaloneBmsRootPaths = bmsRootRegistrations.CaptureStandaloneRoots() };
        return new Lr2SearchRootSnapshotOwner(GetConfirmedLr2Owner(), () => options).CaptureForUpdate(options);
    }

    /// <summary>BMS候補と局所代替導入先を最新公開値へ戻します。媒体の読取り・保存は行いません。</summary>
    internal void CancelBmsRoots()
    {
        replacementBmsInstallDir = null;
        IReadOnlyList<string> roots = GetConfirmedBmsRoots();
        BmsRootPathList.Clear();
        foreach (string root in roots) { BmsRootPathList.Add(root); }
        RaiseBmsListPropertyChanged(nameof(AvailableBMSDirectories));
        RaisePropertyChanged(nameof(ReplacementBmsInstallDir));
    }

    /// <summary>有効なライブラリ環境がない場合は保存後の明示開始を表示します。</summary>
    public bool IsInitialEnvironment => !statePort.HasActiveLibraryProfile;

    /// <summary>
    /// 開始ボタンと案内文を表示するかを示します。有効なライブラリがなく、通常起動の準備・必須UI待ち・設定からの明示開始の処理中でない間だけ表示します。
    /// 起動が設定不備で止まって案内を出している間は処理中ではないため、元の起動のTaskが未完了でも表示します。
    /// </summary>
    public bool IsStartGuidanceVisible => IsInitialEnvironment && !environmentTransitionInProgress && !statePort.IsLibraryOperationInProgress;

    private EnvironmentSettingsChange CaptureEnvironmentCandidate() => new(operationModeLR2DB, environmentLR2RootPath,
        environmentLR2SongDBPath, environmentLR2ConfigXmlPath);

    /// <summary>LR2詳細の候補に、最新確定値からの変更があるかを示します。</summary>
    public bool HasEnvironmentChanges => CaptureEnvironmentCandidate() != EnvironmentSettingsChange.Capture(ApplicationSettings);

    /// <summary>起動の準備・必須UI公開が終わり、LR2環境を編集できるかを示します。</summary>
    public bool IsEnvironmentSelectionEnabled => IsSettingsOperationAvailable && IsEnvironmentSelectionCoreEnabled;

    private bool IsEnvironmentSelectionCoreEnabled => IsSectionCompletionEnabled && !environmentTransitionInProgress
        && !statePort.IsLibraryOperationInProgress;

    /// <summary>初回で受付可能かつ公開中の不備の一覧が空のときだけ、確定済みの設定から初回開始を受け付けます。無効の理由は案内欄で示します。</summary>
    public bool CanStartEnvironment => IsInitialEnvironment && IsEnvironmentSelectionEnabled
        && operationAdmission.CanEnter && customFolderOutputPort.CanBeginOutputOperation
        && Deficiencies.Count == 0;

    /// <summary>LR2詳細の適用可能差分だけを確定できます。rootが空でも有効な個別パスを受理します。</summary>
    public bool CanConfirmEnvironment => HasEnvironmentChanges && IsEnvironmentSelectionEnabled
        && operationAdmission.CanEnter && customFolderOutputPort.CanBeginOutputOperation
        && (!operationModeLR2DB || IsLR2SongDBPathValid(environmentLR2SongDBPath) && lr2ConfigSession.TryResolve(environmentLR2ConfigXmlPath, GetCandidateEffectiveLr2RootPath(environmentLR2ConfigXmlPath), out _, adoptInitial: false));

    /// <summary>無効な候補も含め、LR2詳細だけを最新確定値へ戻せます。</summary>
    public bool CanCancelEnvironment => HasEnvironmentChanges && IsEditCompletionEnabled && !environmentTransitionInProgress;

    private void RaiseEnvironmentAvailabilityChanged()
    {
        RaiseConfirmedBmsSelectionChanged();
        RaisePropertyChanged(nameof(RequiresReplacementBmsInstallDir));
        RaisePropertyChanged(nameof(IsBmsInstallDirReplacement));
        RaisePropertyChanged(nameof(IsNewBmsInstallDir));
        RaisePropertyChanged(nameof(IsBmsInstallDirFieldVisible));
        RaisePropertyChanged(nameof(IsStartGuidanceVisible));
        RaisePropertyChanged(nameof(AreOutputBasesEditable));
        RaisePropertyChanged(nameof(ShowLr2OutputPrerequisiteGuidance));
        RaisePropertyChanged(nameof(RemovedBmsInstallDir));
        RaisePropertyChanged(nameof(ReplacementBmsInstallDirValidationMessage));
        RaisePropertyChanged(nameof(ReplacementBmsInstallDirValidationStatus));
        RaisePropertyChanged(nameof(HasEnvironmentChanges));
        RaisePropertyChanged(nameof(CanConfirmEnvironment));
        RaisePropertyChanged(nameof(CanCancelEnvironment));
        RaisePropertyChanged(nameof(IsEnvironmentSelectionEnabled));
        RaisePropertyChanged(nameof(IsBeatorajaSelectionEnabled));
        RaisePropertyChanged(nameof(IsScoreSelectionEnabled));
        RaisePropertyChanged(nameof(CanStartEnvironment));
        RaisePropertyChanged(nameof(IsInitialEnvironment));
        RaisePropertyChanged(nameof(CanConfirmBmsRoots));
        RaisePropertyChanged(nameof(CanCancelBmsRoots));
        RaisePropertyChanged(nameof(IsBmsInstallDirectorySelectionEnabled));
        RaisePropertyChanged(nameof(CanCancelBmtSettings));
        RaisePropertyChanged(nameof(CanConfirmBmtSettings));
    }

    private void SettingsOperationAvailabilityChanged(object sender, EventArgs args) => RaiseEnvironmentAvailabilityChanged();

    /// <summary>モードの実選択は未設定を含む保存済みLR2パスと保存します。パス確定・利用開始の必須検証とは分け、保存前の拒否は確定表示へ戻し、実保存失敗では今回入力を残します。</summary>
    internal Task SelectOperationModeAsync(bool value)
    {
        if (!IsEnvironmentSelectionEnabled) { RestoreOperationModeSelection(); return Task.CompletedTask; }
        return RunSettingsOperationAsync(() => SelectOperationModeCoreAsync(value), requiresPresentation: true);
    }

    /// <summary>受理済み設定操作として実行し、設定の単一受付を再取得しません。</summary>
    internal async Task SelectOperationModeCoreAsync(bool value)
    {
        if (!IsEnvironmentSelectionCoreEnabled) { return; }
        SetOperationModeSelection(value);
        bool saveStarted = false;
        try
        {
            await CommitEnvironmentChangeAsync(EnvironmentSettingsChange.Capture(ApplicationSettings) with { OperationModeLR2DB = value },
                replaceDetails: true, modeOnly: true, onSaveStarted: () => saveStarted = true);
        }
        finally
        {
            if (!environmentTransitionInProgress) { SetOperationModeSelection(saveStarted ? value : ApplicationSettings.OperationModeLR2DB); }
        }
    }

    /// <summary>標準パスを解決できた今回のrootだけを反映します。不正入力から前の候補を確定しません。</summary>
    internal Task SelectLr2RootAsync(string root) => RunSettingsOperationAsync(() => SelectLr2RootCoreAsync(root), requiresPresentation: true);

    /// <summary>受理済み設定操作として実行し、設定の単一受付を再取得しません。</summary>
    internal Task SelectLr2RootCoreAsync(string root)
    {
        if (!IsEnvironmentSelectionCoreEnabled || root == null) { return Task.CompletedTask; }
        if (!root.IsSjisSchemeString()) { ShowSettingValidationError(Resources.Error_LR2UnicodePathUnsupported); return Task.CompletedTask; }
        if (!TryBuildStandardLr2PathTuple(root, out string song, out string config, out _))
        {
            SetLr2PathSelectionError(Lr2PathSelectionFailure.Root);
            return Task.CompletedTask;
        }
        return CommitEnvironmentChangeAsync(new(ApplicationSettings.OperationModeLR2DB, root, song, config), replaceDetails: true);
    }

    /// <summary>個別song.db/XMLの候補を一回の選択保存・再起動で確定します。</summary>
    internal Task CommitEnvironmentAsync() => RunSettingsOperationAsync(() => CommitEnvironmentCoreAsync(), requiresPresentation: true);

    /// <summary>受理済み設定操作として実行し、設定の単一受付を再取得しません。</summary>
    internal Task CommitEnvironmentCoreAsync() => CommitEnvironmentChangeAsync(CaptureEnvironmentCandidate());

    /// <summary>環境の今回入力を確認・最終検証し、実受付後に保存します。関係候補は採用点で破棄します。</summary>
    /// <param name="modeOnly">モードだけの選択では、確認後の最新確定パスを未設定・不正でもそのまま保存し、パス組の成立を要求しません。</param>
    /// <param name="onSaveStarted">保存前の拒否と実保存の失敗を区別するため、保存を開始する採用点だけで呼びます。</param>
    private async Task CommitEnvironmentChangeAsync(EnvironmentSettingsChange change, bool replaceDetails = false, bool modeOnly = false, Action onSaveStarted = null)
    {
        if (!IsEnvironmentSelectionCoreEnabled || !operationAdmission.CanEnter || !customFolderOutputPort.CanBeginOutputOperation) { return; }
        Lr2ConfigOwner candidateOwner = null;
        if (!modeOnly)
        {
            bool validConfig = lr2ConfigSession.TryResolve(change.LR2ConfigXmlPath, Lr2EffectiveRoot.Resolve(change), out candidateOwner, adoptInitial: false);
            if (change.OperationModeLR2DB && (!IsLR2SongDBPathValid(change.LR2SongDBPath) || !validConfig))
            {
                ShowSettingValidationError(Resources.Error_InvalidLR2SongDbOrConfigPath);
                return;
            }
        }
        if (change == EnvironmentSettingsChange.Capture(ApplicationSettings)) { return; }
        ConflictingCandidates conflicts = ConflictingCandidates.Bms | (replaceDetails ? ConflictingCandidates.Lr2Details : ConflictingCandidates.None);
        string confirmation = statePort.HasActiveLibraryProfile ? Resources.Confirm_RestartForOperationModeChange : null;
        string discardConfirmation = BuildCandidateDiscardConfirmation(conflicts);
        if (discardConfirmation != null)
        { confirmation = string.Join(Environment.NewLine + Environment.NewLine, new[] { confirmation, discardConfirmation }.Where(text => text != null)); }
        if (confirmation != null && !await ShowUiConfirmationAsync(confirmation, "Environment confirmation"))
        {
            SetOperationModeSelection(ApplicationSettings.OperationModeLR2DB);
            return;
        }
        if (!IsEnvironmentSelectionCoreEnabled || !operationAdmission.CanEnter || !customFolderOutputPort.CanBeginOutputOperation) { return; }
        change = modeOnly ? EnvironmentSettingsChange.Capture(ApplicationSettings) with { OperationModeLR2DB = change.OperationModeLR2DB }
            : change with { OperationModeLR2DB = ApplicationSettings.OperationModeLR2DB };
        if (change == EnvironmentSettingsChange.Capture(ApplicationSettings)) { SetOperationModeSelection(ApplicationSettings.OperationModeLR2DB); return; }
        if (!modeOnly && change.OperationModeLR2DB && (!IsLR2SongDBPathValid(change.LR2SongDBPath)
            || !lr2ConfigSession.TryResolve(change.LR2ConfigXmlPath, Lr2EffectiveRoot.Resolve(change), out candidateOwner, adoptInitial: false))) { return; }
        if (!modeOnly)
        {
            try
            {
                // 予約領域は確定後の環境の実効LR2ルートで検査し、登録も同じルートで解釈します。
                string candidateLr2RootPath = Lr2EffectiveRoot.Resolve(change);
                IEnumerable<string> roots = change.OperationModeLR2DB
                    ? (candidateOwner ?? GetConfirmedLr2Owner())?.CaptureRegisteredRootsFor(candidateLr2RootPath) ?? []
                    : BmsRootRegistrationStore.CaptureStandaloneRoots(ApplicationSettings);
                foreach (string path in roots)
                {
                    CustomFolderOutputBaseSearchRootSyncService.ValidateOutsideBuiltinCustomFolder(path, candidateLr2RootPath, Resources.LibraryDirectoryPreflightBmsRootRole);
                }
                if (change.OperationModeLR2DB)
                {
                    foreach (string path in new[] { ApplicationSettings.LR2CustomFolderOutputBaseDir, ApplicationSettings.LR2CustomFolderOutputBaseDirRootType }
                        .Concat(CustomFolderOutputBaseRegistry.DeserializeBaseDirectories(ApplicationSettings.LR2CustomFolderAdditionalOutputBaseDirs)))
                    {
                        CustomFolderOutputBaseSearchRootSyncService.ValidateOutsideBuiltinCustomFolder(path, candidateLr2RootPath, Resources.Label_CustomFolderOutputBase, isOutputBase: true);
                    }
                }
            }
            catch (ArgumentException failure) { ShowSettingValidationError(failure.Message); return; }
        }

        if (!statePort.HasActiveLibraryProfile)
        {
            try
            {
                DiscardConflictingCandidates(conflicts);
                onSaveStarted?.Invoke();
                change.Commit(ApplicationSettings);
                // 同じ設定XMLのまま実効LR2ルートが変わる確定（song.db だけの変更、モードだけの確定）も、採用済みの所有者へ反映します。
                string confirmedLr2RootPath = ConfirmedEffectiveLr2RootPath;
                if (candidateOwner != null) { lr2ConfigSession.Adopt(candidateOwner, confirmedLr2RootPath); }
                else { lr2ConfigSession.BindCurrent(confirmedLr2RootPath); }
                // 初回のモード・LR2 root保存も、次の初期化が捕捉する既存の確定配置へ同じ組を公開します。
                publishOutputPlacement(CustomFolderOutputSettingsSnapshot.CreateCurrent(ApplicationSettings));

                CancelEnvironment();
                RefreshParsedLr2ConfigState(showSelectionError: false, useLr2Mode: ApplicationSettings.OperationModeLR2DB);
                ResetLr2PlayHistorySchemaStatus();
                CancelBmsRoots();
                RaisePropertyChanged(nameof(CanUseLr2Features));
                RaisePropertyChanged(nameof(ShowLr2ScoreSourceGuidance));
                RaisePropertyChanged(nameof(LR2bodyPath));
                RaiseValidationStateChanged();
            }
            catch (Exception exception) { if (!operationAdmission.IsAdmissionClosed) { reportApplyFailure(exception); } }
            finally { RefreshDeficiencies(); }
            return;
        }
        if (operationAdmission.IsAdmissionClosed || statePort.IsLibraryOperationInProgress) { return; }
        IsEditCompletionInProgress = true;
        SetEnvironmentTransitionInProgress(true);
        bool accepted = false;
        try
        {
            if (!TryBeginBothSettingsAdmissions(out IDisposable lease, out LibraryFileMutationLease playlistLease))
            {
                await ShowUiMessageAsync(Resources.Warn_LibraryOperationBusy, Resources.Warning, UiDialogIcon.Exclamation, "Environment restart admission");
                return;
            }
            using (lease)
            using (playlistLease)
            {
                // 確認中に先着したL/Pを再検査し、保存の先着判断だけをshellへ渡します。
                // 再起動の終端は待たず、受理Taskが戻った時点で解放して終了joinの自己待機を避けます。
                accepted = await requestOperationModeRestart(new OperationModeRestartRequest(change,
                    playHistoryDisplaySettingsStore.SelectedDisplayTargetIdentity, () =>
                    {
                        DiscardConflictingCandidates(conflicts);
                        onSaveStarted?.Invoke();
                    }));
            }
        }
        catch (Exception exception) { if (!operationAdmission.IsAdmissionClosed) { reportApplyFailure(exception); } }
        finally { if (!accepted) { SetEnvironmentTransitionInProgress(false); IsEditCompletionInProgress = false; } }
    }

    /// <summary>モード・LR2詳細の候補だけを最新確定値へ戻します。</summary>
    internal void CancelEnvironment()
    {
        operationModeLR2DB = ApplicationSettings.OperationModeLR2DB;
        environmentLR2RootPath = ApplicationSettings.LR2RootPath;
        environmentLR2SongDBPath = ApplicationSettings.LR2SongDBPath;
        environmentLR2ConfigXmlPath = ApplicationSettings.LR2ConfigXmlPath;
        isLr2ConfigPathParsed = lr2ConfigSession.TryResolve(environmentLR2ConfigXmlPath, ConfirmedEffectiveLr2RootPath, out _);
        SetLr2PathSelectionErrorWithoutNotification(Lr2PathSelectionFailure.None);
        RaisePropertyChanged(nameof(OperationModeLR2DB));
        RaisePropertyChanged(nameof(IsStandaloneOperationMode));
        RaisePropertyChanged(nameof(LR2RootPath));
        RaisePropertyChanged(nameof(LR2SongDBPath));
        RaisePropertyChanged(nameof(LR2ConfigXmlPath));
        RaiseLr2PathPresentationChanged();
        // LR2ディレクトリ欄の警告は song.db・設定XMLの候補にも依存するため、確定値へ戻した結果を欄の理由にも反映します。
        RaisePropertyChanged(nameof(Lr2RootPathValidationMessage));
        RaisePropertyChanged(nameof(Lr2RootPathValidationStatus));
        RaiseFieldReasonsChanged();
        RaiseEnvironmentAvailabilityChanged();
    }

    /// <summary>root候補を採用した場合のplayerを表示し、独立したスコア候補を変更しません。</summary>
    public string EnvironmentBeatorajaPlayerId => string.Equals(environmentBeatorajaRootPath, ApplicationSettings.BeatorajaRootPath, StringComparison.OrdinalIgnoreCase)
        ? ApplicationSettings.BeatorajaPlayerId : ResolveRootPlayer(environmentBeatorajaRootPath);

    /// <summary>root候補から解決したscore.dbを詳細欄へ表示します。</summary>
    public string EnvironmentBeatorajaScoreDbPath => BeatorajaConfigService.GetScoreDbPath(environmentBeatorajaRootPath, EnvironmentBeatorajaPlayerId);

    /// <summary>root候補を選択した時点のBMT出力先を表示します。</summary>
    public string EnvironmentBeatorajaBmtTablePath => beatorajaBmtTablePath;

    private void RefreshEnvironmentBeatorajaCandidate()
    {
        beatorajaBmtTablePath = string.Equals(environmentBeatorajaRootPath, ApplicationSettings.BeatorajaRootPath, StringComparison.OrdinalIgnoreCase)
            ? ApplicationSettings.BeatorajaBmtTablePath : BeatorajaConfigService.GetTablePath(environmentBeatorajaRootPath);
        RaiseEnvironmentBeatorajaCandidateChanged();
    }

    private void RaiseEnvironmentBeatorajaCandidateChanged()
    {
        RaisePropertyChanged(nameof(AvailableBeatorajaPlayers));
        RaisePropertyChanged(nameof(BeatorajaPlayerId));
        RaisePropertyChanged(nameof(BeatorajaScoreDbPath));
        RaisePropertyChanged(nameof(BeatorajaBmtTablePath));
        RaisePropertyChanged(nameof(EnvironmentBeatorajaPlayerId));
        RaisePropertyChanged(nameof(EnvironmentBeatorajaScoreDbPath));
        RaisePropertyChanged(nameof(EnvironmentBeatorajaBmtTablePath));
        RaiseEnvironmentAvailabilityChanged();
    }

    /// <summary>再生方式と必要な実行ファイルだけを確定し、次の再生開始へ渡します。</summary>
    internal void CommitExternalPlayerSettings()
    {
        if (!IsIndependentSectionEnabled) { return; }
        if (ExternalPlayerValidationError != null) { return; }
        bool changed = ApplicationSettings.UsePlayeruBMplay != externalPlayerUsePlayeruBMplay
            || ApplicationSettings.UsePlayerLR2body != externalPlayerUsePlayerLR2body
            || ApplicationSettings.UsePlayerBMIIDXView != externalPlayerUsePlayerBMIIDXView
            || ApplicationSettings.uBMplayPath != externalPlayeruBMplayPath || ApplicationSettings.BMIIDXViewPath != externalPlayerBMIIDXViewPath;
        if (!changed) { return; }
        if (!TryCommitSetting(nameof(UseInternalPlayer),
            (nameof(Settings.UsePlayeruBMplay), externalPlayerUsePlayeruBMplay),
            (nameof(Settings.UsePlayerLR2body), externalPlayerUsePlayerLR2body),
            (nameof(Settings.UsePlayerBMIIDXView), externalPlayerUsePlayerBMIIDXView),
            (nameof(Settings.uBMplayPath), externalPlayeruBMplayPath), (nameof(Settings.BMIIDXViewPath), externalPlayerBMIIDXViewPath))) { return; }
        var settings = StartupSettingsSnapshot.CreateCurrent(ApplicationSettings);
        if (changed && statePort.HasActiveLibraryProfile)
        {
            playbackRuntimePort.UsePlayerForNextPlayback(() => playerFactoryPort.CreateBmsPlayerForSettings(settings),
                supportsBmson: !settings.UsePlayeruBMplay && !settings.UsePlayerLR2body && !settings.UsePlayerBMIIDXView);
        }
        RaisePropertyChanged(nameof(CanRetryExternalPlayerSettings));
    }

    private string ExternalPlayerValidationError => externalPlayerUsePlayeruBMplay && !IsuBMplayPathValid(externalPlayeruBMplayPath) ? Resources.Error_InvalidUBMPlayExecutablePath
            : externalPlayerUsePlayerBMIIDXView && !IsBMIIDXViewPathValid(externalPlayerBMIIDXViewPath) ? Resources.Error_InvalidBMIIDXViewPath
            : externalPlayerUsePlayerLR2body && (!IsLR2PlayerRootPathValid(ConfirmedEffectiveLr2RootPath)
                || !lr2ConfigSession.TryResolve(ApplicationSettings.LR2ConfigXmlPath, ConfirmedEffectiveLr2RootPath, out _)
                || !System.IO.File.Exists(StartupSettingsSnapshot.CreateCurrent(ApplicationSettings).LR2bodyPath)) ? Resources.Error_InvalidLR2RootPath : null;
    /// <summary>成立した再生方式の保存が未完了であることを示します。</summary>
    public bool CanRetryExternalPlayerSettings => ExternalPlayerValidationError == null
        && (ApplicationSettings.UsePlayeruBMplay != externalPlayerUsePlayeruBMplay
            || ApplicationSettings.UsePlayerLR2body != externalPlayerUsePlayerLR2body
            || ApplicationSettings.UsePlayerBMIIDXView != externalPlayerUsePlayerBMIIDXView
            || ApplicationSettings.uBMplayPath != externalPlayeruBMplayPath || ApplicationSettings.BMIIDXViewPath != externalPlayerBMIIDXViewPath);



    /// <summary>初期設定の段階訂正では未設定・旧予約領域だけを他区分の衝突根拠から外し、有効な既存基点の一般検査を維持します。</summary>
    private CustomFolderOutputSettingsSnapshot CaptureOutputValidationPlacement(CustomFolderOutputSettingsSnapshot target, string section)
    {
        if (statePort.HasActiveLibraryProfile || section == null) { return target; }
        IReadOnlyList<string> previousAdditional = CustomFolderOutputBaseRegistry.DeserializeBaseDirectories(ApplicationSettings.LR2CustomFolderAdditionalOutputBaseDirs);
        IEnumerable<string> additional = GetOutputAdditionalPaths(target).Where(path => section == "additional"
            ? !previousAdditional.Any(old => CustomFolderOutputBaseSearchRootSyncService.IsSameDirectory(old, path)
                && IsUncorrectedOutputBase(old, target.LR2RootPath))
            : !IsUncorrectedOutputBase(path, target.LR2RootPath));
        return CopyOutputPlacement(target,
            normal: section == "normal" || !IsUncorrectedOutputBase(target.LR2CustomFolderOutputBaseDir, target.LR2RootPath)
                ? target.LR2CustomFolderOutputBaseDir : string.Empty,
            root: section == "root" || !IsUncorrectedOutputBase(target.LR2CustomFolderOutputBaseDirRootType, target.LR2RootPath)
                ? target.LR2CustomFolderOutputBaseDirRootType : string.Empty,
            additional: CustomFolderOutputBaseRegistry.SerializeBaseDirectories(additional));
    }

    // profile未構築時だけ、未設定または旧予約領域の訂正を他の一般配置制約より先に進めます。
    private bool IsUncorrectedOutputBase(string path, string lr2Root)
        => !statePort.HasActiveLibraryProfile && (string.IsNullOrWhiteSpace(path)
            || CustomFolderOutputBaseSearchRootSyncService.IsReservedBuiltinCustomFolderPath(path, lr2Root, true));

    private IEnumerable<string> GetOutputAdditionalPaths(CustomFolderOutputSettingsSnapshot target)
        => target == null ? CustomFolderAdditionalOutputBaseDirList
            : CustomFolderOutputBaseRegistry.DeserializeBaseDirectoriesStrict(target.LR2CustomFolderAdditionalOutputBaseDirs);

    /// <summary>今回区分だけを保存し、他区分の確定値を含む受理targetを全必要保存後に公開します。未構築時は当該区分の訂正だけを行い、物理移行を開始しません。</summary>
    /// <param name="section">normal・root・additionalは当該区分だけを扱い、他区分は最新確定値を使います。</param>
    internal Task CommitOutputSettingsAsync(string section = null) => RunSettingsOperationAsync(() => CommitOutputSettingsCoreAsync(section));

    /// <summary>受理済み設定操作として実行し、設定の単一受付を再取得しません。</summary>
    internal async Task CommitOutputSettingsCoreAsync(string section = null)
    {
        if (section is not (null or "normal" or "root" or "additional")) { throw new ArgumentOutOfRangeException(nameof(section)); }
        bool accepted = false;
        try
        {
            if (IsEditCompletionInProgress || IsAudioDeviceTestInProgress || statePort.IsLibraryOperationInProgress) { return; }
            // 確定済みのLR2設定を解決できない間は、どの媒体も保存せず、候補を確定配置へ戻して拒否します（保存前に拒否し部分保存を作りません）。
            if (IsLr2OutputPrerequisiteMissing) { ShowSettingValidationError(Resources.Settings_output_requires_lr2_root); return; }
            var previous = CustomFolderOutputSettingsSnapshot.CreateCurrent(ApplicationSettings);
            CustomFolderOutputSettingsSnapshot baseline = previous;
            var target = new CustomFolderOutputSettingsSnapshot
            {
                OperationModeLR2DB = ApplicationSettings.OperationModeLR2DB,
                LR2RootPath = ConfirmedEffectiveLr2RootPath,
                LR2CustomFolderOutputBaseDir = section is null or "normal" ? outputLR2CustomFolderOutputBaseDir : baseline.LR2CustomFolderOutputBaseDir,
                LR2CustomFolderOutputBaseDirRootType = section is null or "root" ? outputLR2CustomFolderOutputBaseDirRootType : baseline.LR2CustomFolderOutputBaseDirRootType,
                LR2CustomFolderAdditionalOutputBaseDirs = section is null or "additional" ? outputLR2CustomFolderAdditionalOutputBaseDirs : baseline.LR2CustomFolderAdditionalOutputBaseDirs,
                PlaylistDefaultIgnoreFolderOutput = ApplicationSettings.PlaylistDefaultIgnoreFolderOutput,
                ShowRecommUpdatedMsg = ApplicationSettings.ShowRecommUpdatedMsg
            };
            var requestedRenames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (customFolderAdditionalOutputBaseRename is { } rename) { requestedRenames.Add(rename.Key, rename.Value); }
            CustomFolderOutputSettingsSnapshot validationTarget = CaptureOutputValidationPlacement(target, section);
            bool ValidateTarget()
            {
                string error;
                bool normal = statePort.HasActiveLibraryProfile || section is null or "normal";
                bool root = statePort.HasActiveLibraryProfile || section is null or "root";
                bool additional = statePort.HasActiveLibraryProfile || section is null or "additional";
                if ((normal && !ValidateCustomFolderOutputBaseDir(validationTarget.LR2CustomFolderOutputBaseDir, out error, target: validationTarget))
                    || (root && !ValidateCustomFolderAsRootOutputBaseDir(validationTarget.LR2CustomFolderOutputBaseDirRootType, out error, target: validationTarget))
                    || (additional && !ValidateCustomFolderAdditionalOutputBaseDirs(out error, validationTarget))) { ShowSettingValidationError(error); return false; }
                return true;
            }
            if (!ValidateTarget()) { return; }
            if (section == "additional" && SameOutputPlacement(previous, target) && requestedRenames.Count == 0) { return; }
            if (!await ConfirmCustomFolderOutputChangesBeforeSaveAsync(target)) { return; }
            IsEditCompletionInProgress = true;
            try
            {
                if (!TryBeginBothSettingsAdmissions(out IDisposable lease, out LibraryFileMutationLease playlistLease))
                {
                    await ShowUiMessageAsync(Resources.Warn_LibraryOperationBusy, Resources.Warning, UiDialogIcon.Exclamation, "output settings admission");
                    return;
                }
                async Task CompleteAcceptedSection()
                {
                    Action pendingPublication = null;
                    try
                    {
                        using (lease)
                        using (playlistLease)
                        using (LibraryFileMutationCapability capability = playlistLease.CreateMutationCapability())
                        {
                            Exception savedFailure = null;
                            try
                            {
                                if (!ValidateTarget()) { return; }
                                try
                                {
                                    if (target.OperationModeLR2DB)
                                    {
                                        foreach ((string path, string label) in new[]
                                        {
                                    (validationTarget.LR2CustomFolderOutputBaseDir, Resources.Label_NormalOutputBase),
                                    (validationTarget.LR2CustomFolderOutputBaseDirRootType, Resources.Label_RootOutputBase)
                                }.Concat(GetOutputAdditionalPaths(validationTarget).Select(path => (path, Resources.Label_AdditionalOutputBaseFolder))))
                                        { CustomFolderOutputBaseSearchRootSyncService.ValidateOutsideBuiltinCustomFolder(path, target.LR2RootPath, label, isOutputBase: true); }
                                    }
                                }
                                catch (ArgumentException failure) { ShowSettingValidationError(failure.Message); return; }
                                IReadOnlyDictionary<string, string> renames = section is null or "additional"
                                    ? requestedRenames : new Dictionary<string, string>();
                                if (statePort.HasActiveLibraryProfile) { customFolderOutputPort.ValidateCustomFolderOutputRegistration(target, renames); }
                                DiscardConflictingCandidates(ConflictingCandidates.Bms | ConflictingCandidates.Lr2Details);
                                accepted = true;
                                var selectedValues = new List<(string Name, object Value)>();
                                if (section is null or "normal") { selectedValues.Add((nameof(Settings.LR2CustomFolderOutputBaseDir), target.LR2CustomFolderOutputBaseDir)); }
                                if (section is null or "root") { selectedValues.Add((nameof(Settings.LR2CustomFolderOutputBaseDirRootType), target.LR2CustomFolderOutputBaseDirRootType)); }
                                if (section is null or "additional") { selectedValues.Add((nameof(Settings.LR2CustomFolderAdditionalOutputBaseDirs), target.LR2CustomFolderAdditionalOutputBaseDirs)); }
                                (string Name, object Value)[] values = selectedValues.ToArray();
                                ApplicationSettings.Persist(values);
                                Lr2RootChange rootChange = null;
                                if (ApplicationSettings.OperationModeLR2DB)
                                {
                                    try
                                    {
                                        Lr2ConfigOwner owner = GetConfirmedLr2Owner() ?? throw new InvalidOperationException(Resources.Error_InvalidLR2SongDbOrConfigPath);
                                        if (!statePort.HasActiveLibraryProfile)
                                        {
                                            rootChange = owner.SaveRoots(PrepareCorrectedOutputRootChange(owner, previous, target, section), publish: false, forceSave: true);
                                        }
                                        else
                                        {
                                            IReadOnlyList<string> before = owner.Capture().RegisteredRoots;
                                            var latest = LR2Config.CreateRootPlanningDocument(owner.ConfigFilePath, owner.Lr2RootPath, before);
                                            CustomFolderOutputBaseSearchRootSyncPlan plan = CustomFolderOutputBaseSearchRootSyncService.PrepareNormalOutputBaseRoots(latest,
                                                previous.LR2CustomFolderOutputBaseDir, target.LR2CustomFolderOutputBaseDir,
                                                previous.LR2CustomFolderAdditionalOutputBaseDirs, target.LR2CustomFolderAdditionalOutputBaseDirs, []);
                                            CustomFolderOutputBaseSearchRootSyncService.CompleteAdditionalOutputBaseRootSync(latest, plan);
                                            latest.SetBMSSearchDirectories(customFolderOutputPort.PrepareCustomFolderOutputSearchRoots(
                                                previous.LR2CustomFolderOutputBaseDirRootType, target, latest.GetBMSSearchDirectoriesForChangeTracking(), renames));
                                            rootChange = owner.SaveRoots(new Lr2RootChange(before, latest.GetBMSSearchDirectoriesForChangeTracking()), publish: false, forceSave: true);
                                        }
                                    }
                                    catch (Exception failure) { throw new PartialSettingsSaveException(ApplicationSettings.LR2ConfigXmlPath, failure); }
                                }
                                IReadOnlyList<PlaylistCustomFolderOutputMaintenanceOwner.PreviousOutputLocation> previousLocations = [];
                                if (statePort.HasActiveLibraryProfile)
                                {
                                    previousLocations = await Task.Run(() => customFolderOutputPort.CommitCustomFolderOutputSettings(previous, target, renames, capability));
                                }
                                ApplicationSettings.Publish(values);
                                // 公開が成立したので、戻す先の選択ではなく操作後の選択を維持します。
                                additionalOutputSelectionFallback = null;
                                AdoptPublishedOutputCandidates(section, target);
                                if (rootChange != null) { GetConfirmedLr2Owner().Publish(rootChange, target); }
                                publishOutputPlacement(target);
                                CancelBmsRoots();
                                RaiseConfirmedBmsSelectionChanged();
                                if (statePort.HasActiveLibraryProfile)
                                {
                                    using LibraryFileMutationCapability primary = operationAdmission.CreateMutationCapability(lease);
                                    statePort.ReevaluatePendingPackagesForSearchRoots(primary, out pendingPublication);
                                    await Task.Run(() => customFolderOutputPort.RegenerateCustomFolderOutputs(previousLocations, target, capability));
                                    await lr2SongDbSyncWorkflow.SyncExternalFolderRowsAfterCustomFolderOutputBaseSettingsChangeAsync(
                                        "output settings confirmation", primary, capability);
                                }
                            }
                            catch (Exception failure) { savedFailure = failure; throw; }
                            finally
                            {
                                if (statePort.HasActiveLibraryProfile)
                                {
                                    try { await workspacePort.PublishOutputSettingsHeadersAsync(previous); }
                                    catch (Exception presentationFailure) when (savedFailure != null)
                                    {
                                        try { Ribbit.Logging.NLogWrapper.FileLogger?.Warn(presentationFailure, "settings_output_header_presentation_failed"); }
                                        catch (Exception) { }
                                    }
                                }
                            }
                        }
                    }
                    finally { pendingPublication?.Invoke(); }
                }
                if (statePort.HasActiveLibraryProfile)
                { await workspacePort.RunWithPlaylistOperationNotificationsAsync(CompleteAcceptedSection, "settings section terminal"); }
                else { await CompleteAcceptedSection(); }
            }
            catch (Exception exception) { if (!operationAdmission.IsAdmissionClosed) { reportApplyFailure(exception); } }
            finally { IsEditCompletionInProgress = false; RefreshDeficiencies(); RaiseEnvironmentAvailabilityChanged(); }
        }
        finally
        {
            if (!accepted) { RestoreUnacceptedOutputCandidates(); }
            else if (section is null or "additional")
            {
                // 即時確定した追加操作の対応は終端で捨て、保存失敗後も次の操作を公開済みの名前から始めます。
                AdoptPublishedOutputCandidates("additional", CustomFolderOutputSettingsSnapshot.CreateCurrent(ApplicationSettings));
            }
        }
    }

    // 保存前に再表示した欄も採用済み配置へ揃えます。別区分の未確定候補は触りません。
    private void AdoptPublishedOutputCandidates(string section, CustomFolderOutputSettingsSnapshot target)
    {
        if (section is null or "normal")
        {
            outputLR2CustomFolderOutputBaseDir = target.LR2CustomFolderOutputBaseDir;
            RaisePropertyChanged(nameof(LR2CustomFolderOutputDir));
        }
        if (section is null or "root")
        {
            outputLR2CustomFolderOutputBaseDirRootType = target.LR2CustomFolderOutputBaseDirRootType;
            RaisePropertyChanged(nameof(LR2CustomFolderAsRootOutputDir));
        }
        if (section is null or "additional")
        {
            outputLR2CustomFolderAdditionalOutputBaseDirs = target.LR2CustomFolderAdditionalOutputBaseDirs;
            RefreshCustomFolderAdditionalOutputBaseDirsFromSettings();
        }
        RaiseValidationStateChanged();
    }

    /// <summary>未受理の出力候補だけを現在の公開済み配置へ戻します。</summary>
    internal void RestoreUnacceptedOutputCandidates()
    {
        var target = CustomFolderOutputSettingsSnapshot.CreateCurrent(ApplicationSettings);
        outputLR2CustomFolderOutputBaseDir = target.LR2CustomFolderOutputBaseDir;
        outputLR2CustomFolderOutputBaseDirRootType = target.LR2CustomFolderOutputBaseDirRootType;
        outputLR2CustomFolderAdditionalOutputBaseDirs = target.LR2CustomFolderAdditionalOutputBaseDirs;
        RefreshCustomFolderAdditionalOutputBaseDirsFromSettings();
        RaisePropertyChanged(nameof(LR2CustomFolderOutputDir));
        RaisePropertyChanged(nameof(LR2CustomFolderAsRootOutputDir));
        RaiseValidationStateChanged();
        RaiseEnvironmentAvailabilityChanged();
    }

    private static CustomFolderOutputSettingsSnapshot CopyOutputPlacement(CustomFolderOutputSettingsSnapshot source,
        string normal = null, string root = null, string additional = null) => new()
        {
            OperationModeLR2DB = source.OperationModeLR2DB,
            LR2RootPath = source.LR2RootPath,
            LR2CustomFolderOutputBaseDir = normal ?? source.LR2CustomFolderOutputBaseDir,
            LR2CustomFolderOutputBaseDirRootType = root ?? source.LR2CustomFolderOutputBaseDirRootType,
            LR2CustomFolderAdditionalOutputBaseDirs = additional ?? source.LR2CustomFolderAdditionalOutputBaseDirs,
            PlaylistDefaultIgnoreFolderOutput = source.PlaylistDefaultIgnoreFolderOutput,
            ShowRecommUpdatedMsg = source.ShowRecommUpdatedMsg
        };

    /// <summary>初期設定の当該区分だけを訂正し、旧物理配置や未読込み表を移行へ渡さず、既知exact登録の差分だけを返します。</summary>
    private Lr2RootChange PrepareCorrectedOutputRootChange(Lr2ConfigOwner owner,
        CustomFolderOutputSettingsSnapshot previous, CustomFolderOutputSettingsSnapshot target, string section)
    {
        IReadOnlyList<string> published = owner.Capture().RegisteredRoots;
        IReadOnlyList<string> saved = owner.CaptureSaved().RegisteredRoots;
        IReadOnlyList<string> oldAdditional = CustomFolderOutputBaseRegistry.DeserializeBaseDirectories(previous.LR2CustomFolderAdditionalOutputBaseDirs);
        IReadOnlyList<string> nextAdditional = CustomFolderOutputBaseRegistry.DeserializeBaseDirectories(target.LR2CustomFolderAdditionalOutputBaseDirs);
        IEnumerable<string> oldSelected = (section is null or "normal" ? new[] { previous.LR2CustomFolderOutputBaseDir } : [])
            .Concat(section is null or "additional" ? oldAdditional : []);
        IEnumerable<string> nextSelected = (section is null or "normal" ? new[] { target.LR2CustomFolderOutputBaseDir } : [])
            .Concat(section is null or "additional" ? nextAdditional : []);
        string[] removable = published.Concat(saved).Distinct(StringComparer.OrdinalIgnoreCase).Where(path =>
            (oldSelected.Any(old => CustomFolderOutputBaseSearchRootSyncService.IsSameDirectory(old, path))
                && !nextSelected.Any(next => CustomFolderOutputBaseSearchRootSyncService.IsSameDirectory(next, path)))
            || ((section is null or "root") && CustomFolderOutputBaseSearchRootSyncService.IsReservedBuiltinCustomFolderPath(path, target.LR2RootPath, false))).ToArray();
        string[] added = (section is null or "normal" ? new[] { target.LR2CustomFolderOutputBaseDir } : [])
            .Concat(section is null or "additional" ? nextAdditional.Where(path => !oldAdditional.Any(old =>
                CustomFolderOutputBaseSearchRootSyncService.IsSameDirectory(old, path))) : [])
            .Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();
        // 未修正の既知旧管理exactは設定訂正の衝突根拠にせず、実XMLからは今回のremovableだけを除きます。
        string[] previousManaged = new[] { previous.LR2CustomFolderOutputBaseDir, previous.LR2CustomFolderOutputBaseDirRootType }.Concat(oldAdditional).ToArray();
        var draft = LR2Config.CreateRootPlanningDocument(owner.ConfigFilePath, owner.Lr2RootPath, published.Where(path =>
            !previousManaged.Any(old => CustomFolderOutputBaseSearchRootSyncService.IsSameDirectory(old, path))
            && !removable.Contains(path, StringComparer.OrdinalIgnoreCase)).ToArray());
        CustomFolderOutputBaseSearchRootSyncService.AddMissingSearchRoots(draft, added);
        return new Lr2RootChange(removable, added);
    }

    private static bool SameOutputPlacement(CustomFolderOutputSettingsSnapshot left, CustomFolderOutputSettingsSnapshot right)
        => string.Equals(left.LR2CustomFolderOutputBaseDir, right.LR2CustomFolderOutputBaseDir, StringComparison.OrdinalIgnoreCase)
        && string.Equals(left.LR2CustomFolderOutputBaseDirRootType, right.LR2CustomFolderOutputBaseDirRootType, StringComparison.OrdinalIgnoreCase)
        && string.Equals(left.LR2CustomFolderAdditionalOutputBaseDirs, right.LR2CustomFolderAdditionalOutputBaseDirs, StringComparison.Ordinal);

    /// <summary>右クリックの選択recordまたは明示的な削除・並替・既定値復帰だけを保存します。</summary>
    internal void CommitRightClickRecord(bool web, string operation = "save")
    {
        if (!IsIndependentSectionEnabled) { return; }
        if (!ConfirmRightClickRecordChange(web, operation)) { return; }
        if (!rightClickActionSettingsEditor.TryPrepareRecordChange(ApplicationSettings.RightClickActionsJson, web, operation,
            out string json, out string error)) { ShowSettingValidationError(error); return; }
        if (!TryCommitSetting(nameof(RightClickActionSettingsEditor), (nameof(Settings.RightClickActionsJson), json))) { return; }
        rightClickActionSettingsEditor.AcceptSavedSnapshot(json);
        switch ((web, operation))
        {
            case (true, "delete"): rightClickActionSettingsEditor.DeleteSelectedWebAction(); break;
            case (false, "delete"): rightClickActionSettingsEditor.DeleteSelectedProgramAction(); break;
            case (true, "up"): rightClickActionSettingsEditor.MoveSelectedWebActionUp(); break;
            case (true, "down"): rightClickActionSettingsEditor.MoveSelectedWebActionDown(); break;
            case (false, "up"): rightClickActionSettingsEditor.MoveSelectedProgramActionUp(); break;
            case (false, "down"): rightClickActionSettingsEditor.MoveSelectedProgramActionDown(); break;
            case (_, "defaults"): rightClickActionSettingsEditor.DiscardChanges(); break;
        }
    }

    /// <summary>
    /// 即時に保存する削除と既定値への復帰だけ、保存の前に確認します。並べ替えと項目の確定には確認を加えません。
    /// 削除の確認は、行の現在の入力名（未確定の編集中の名前を含む）を示します。
    /// </summary>
    private bool ConfirmRightClickRecordChange(bool web, string operation)
    {
        string message;
        if (operation == "defaults") { message = Resources.Confirm_RightClickRestoreDefaults; }
        else if (operation == "delete")
        {
            string name;
            if (web)
            {
                if (rightClickActionSettingsEditor.SelectedWebAction is not { } webRow) { return true; }
                name = webRow.Name;
            }
            else
            {
                if (rightClickActionSettingsEditor.SelectedProgramAction is not { } programRow) { return true; }
                name = programRow.Name;
            }
            message = string.IsNullOrWhiteSpace(name) ? Resources.Confirm_RightClickDeleteActionUnnamed
                : FormatResource(Resources.Confirm_RightClickDeleteActionFormat, name);
        }
        else { return true; }
        // 確認の表示に失敗した場合は取消へ置き換えず、保存を始めないまま失敗を呼出し元へ伝えます。
        return ShowUiConfirmation(message, Resources.Confirm, UiDialogIcon.Exclamation, UiDialogButton.OKCancel, "Right-click settings confirmation");
    }

    /// <summary>右クリックの選択recordの入力だけを取消します。</summary>
    internal void CancelRightClickRecord(bool web) => rightClickActionSettingsEditor.DiscardSelectedRecord(ApplicationSettings.RightClickActionsJson, web);

    /// <summary>BMS局所確定の一覧だけを検証します。他セクションの候補は参照しません。最終一覧に親子の登録があれば、動作モードによらず拒否します。同一の登録は追加時の検査が拒否します。</summary>
    /// <param name="error">既存のBMS入力検証で見つかった理由。</param>
    /// <param name="roots">操作が捕捉した一覧。省略時は表示候補を使い、採用時は他の候補へ読み替えません。</param>
    internal bool CheckBmsRootsBeforeConfirmation(out string error, IReadOnlyList<string> roots = null)
    {
        roots ??= AvailableBMSDirectories;
        if (NormalizeStandaloneBmsRootPaths(roots).Count == 0) { error = Resources.Error_InvalidStandaloneBmsRootPaths; return false; }
        IReadOnlyList<NestedBmsSearchRootConflict> nestedConflicts = CollectNestedBmsSearchRootConflicts(roots);
        if (nestedConflicts.Count > 0)
        { error = BuildNestedBmsSearchRootConflictMessage(nestedConflicts, standalone: !ApplicationSettings.OperationModeLR2DB); return false; }
        error = string.Empty;
        return true;
    }

    /// <summary>出力配置の局所確定に必要な関連組だけを検証します。</summary>
    internal bool CheckOutputBeforeConfirmation(out string error) => ValidateCustomFolderOutputBaseDir(out error)
        && ValidateCustomFolderAsRootOutputBaseDir(out error) && ValidateCustomFolderAdditionalOutputBaseDirs(out error);

}
