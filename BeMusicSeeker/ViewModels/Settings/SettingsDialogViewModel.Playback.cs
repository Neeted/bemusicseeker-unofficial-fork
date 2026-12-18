using System;
using System.IO;
using System.Linq;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BmsPlaybackTimingMode = Ribbit.BMS.BmsPlaybackTimingMode;

namespace BeMusicSeeker.ViewModels;

public partial class SettingsDialogViewModel
{
    /// <summary>パネル拡大時の表示として、プレイヤー面（BMSプレイヤー）を選びます。再生パネルの表示切替ボタンと同じ保存値です。</summary>
    public bool UseBmsPlayerExpandedView
    {
        get => ApplicationSettings.PlayerPanelExpandedView == PlayerPanelExpandedView.BMS_PLAYER;
        set { if (value) { CommitPlayerPanelExpandedView(PlayerPanelExpandedView.BMS_PLAYER); } }
    }

    /// <summary>パネル拡大時の表示として、画像と曲名だけの「音声のみ」を選びます。</summary>
    public bool UseSoundOnlyExpandedView
    {
        get => ApplicationSettings.PlayerPanelExpandedView == PlayerPanelExpandedView.SOUND_ONLY;
        set { if (value) { CommitPlayerPanelExpandedView(PlayerPanelExpandedView.SOUND_ONLY); } }
    }

    /// <summary>内蔵プレイヤーの再生の一続きに合わせてパネルを自動で開閉するかを選び、変更を即時に保存します。</summary>
    public bool AutoTogglePlayerPanel
    {
        get => ApplicationSettings.AutoTogglePlayerPanel;
        set
        {
            if (!IsIndependentSectionEnabled || ApplicationSettings.AutoTogglePlayerPanel == value) { return; }
            TryCommitSetting(nameof(AutoTogglePlayerPanel), (nameof(Settings.AutoTogglePlayerPanel), value));
            RaisePropertyChanged(nameof(AutoTogglePlayerPanel));
        }
    }

    private void CommitPlayerPanelExpandedView(PlayerPanelExpandedView view)
    {
        if (!IsIndependentSectionEnabled) { return; }
        bool changed = ApplicationSettings.PlayerPanelExpandedView != view;
        bool committed = !changed || TryCommitSetting(nameof(UseBmsPlayerExpandedView), (nameof(Settings.PlayerPanelExpandedView), view));
        // 保存に失敗した場合も、ラジオボタンを確定値へ戻します。
        RaisePlayerPanelExpandedViewChanged();
        if (changed && committed) { playbackRuntimePort.NotifySettingsChanged(); }
    }

    private void RaisePlayerPanelExpandedViewChanged()
    {
        RaisePropertyChanged(nameof(UseBmsPlayerExpandedView));
        RaisePropertyChanged(nameof(UseSoundOnlyExpandedView));
    }

    /// <summary>一覧試聴で内蔵プレイヤーを選択します。</summary>
    public bool UseInternalPlayer { get => playbackPlayerCandidate == PlaybackPlayerKind.Internal; set => SelectPlaybackPlayer(value, PlaybackPlayerKind.Internal); }

    /// <summary>内蔵プレイヤーで次のBMS系譜面から使う再生タイミングを選択し、当該項目だけを保存します。</summary>
    public int InternalBmsPlaybackTimingIndex
    {
        get => ApplicationSettings.InternalBmsPlaybackTimingMode == BmsPlaybackTimingMode.Lr2 ? 1 : 0;
        set
        {
            if (value is not (0 or 1) || !IsIndependentSectionEnabled) { return; }
            BmsPlaybackTimingMode mode = value == 1 ? BmsPlaybackTimingMode.Lr2 : BmsPlaybackTimingMode.Standard;
            if (ApplicationSettings.InternalBmsPlaybackTimingMode != mode
                && TryCommitSetting(nameof(InternalBmsPlaybackTimingIndex), (nameof(Settings.InternalBmsPlaybackTimingMode), mode)))
            {
                RaisePropertyChanged(nameof(InternalBmsPlaybackTimingIndex));
            }
        }
    }

    private static readonly PlaybackChartViewerDrawStyle[] ViewerDrawStyles =
        [PlaybackChartViewerDrawStyle.Standard, PlaybackChartViewerDrawStyle.OpenLr2, PlaybackChartViewerDrawStyle.Bmz];

    /// <summary>内蔵プレイヤーの譜面表示で使う描画方式を選択します。再生パネルの「プレイヤー設定」と同じ確定値を保存し、現在の再生へ即時に適用します。</summary>
    public int InternalViewerDrawStyleIndex
    {
        get => Array.IndexOf(ViewerDrawStyles, playbackRuntimePort.ViewerDrawStyle);
        set
        {
            if (value < 0 || value >= ViewerDrawStyles.Length || !IsIndependentSectionEnabled) { return; }
            playbackRuntimePort.CommitViewerDrawStyle(ViewerDrawStyles[value]);
            // 保存に失敗した場合も、選択欄を確定値へ戻します。
            RaisePropertyChanged(nameof(InternalViewerDrawStyleIndex));
        }
    }

    /// <summary>一覧試聴でmBMplayを選択します。</summary>
    public bool UsePlayerMbmplay { get => playbackPlayerCandidate == PlaybackPlayerKind.Mbmplay; set => SelectPlaybackPlayer(value, PlaybackPlayerKind.Mbmplay); }

    /// <summary>一覧試聴で任意の外部プレイヤーを選択します。</summary>
    public bool UseCustomPlaybackPlayer { get => playbackPlayerCandidate == PlaybackPlayerKind.Custom; set => SelectPlaybackPlayer(value, PlaybackPlayerKind.Custom); }

    /// <summary>一覧試聴でレガシーのuBMplayを選択します。</summary>
    public bool UsePlayeruBMplay { get => playbackPlayerCandidate == PlaybackPlayerKind.Ubmplay; set => SelectPlaybackPlayer(value, PlaybackPlayerKind.Ubmplay); }

    /// <summary>一覧試聴でレガシーのBMIIDXView2015を選択します。</summary>
    public bool UsePlayerBMIIDXView { get => playbackPlayerCandidate == PlaybackPlayerKind.BmiIdxView; set => SelectPlaybackPlayer(value, PlaybackPlayerKind.BmiIdxView); }

    /// <summary>一覧試聴でレガシーのLR2を選択します。</summary>
    public bool UsePlayerLR2body { get => playbackPlayerCandidate == PlaybackPlayerKind.Lr2; set => SelectPlaybackPlayer(value, PlaybackPlayerKind.Lr2); }

    /// <summary>mBMplayの実行ファイル候補です。</summary>
    public string MbmplayExecutablePath { get => mbmplayExecutablePath; set => EditPlaybackProgramValue(ref mbmplayExecutablePath, value, nameof(MbmplayExecutablePath)); }

    /// <summary>mBMplayの再生引数候補です。</summary>
    public string MbmplayArguments { get => mbmplayArguments; set => EditPlaybackProgramValue(ref mbmplayArguments, value, nameof(MbmplayArguments)); }

    /// <summary>mBMplayへbmson譜面を渡すかを選ぶ設定候補です。</summary>
    public bool MbmplayPlaysBmson { get => mbmplayPlaysBmson; set => EditPlaybackProgramValue(ref mbmplayPlaysBmson, value, nameof(MbmplayPlaysBmson)); }

    /// <summary>任意の外部プレイヤーの実行ファイル候補です。</summary>
    public string CustomPlaybackExecutablePath { get => customPlaybackExecutablePath; set => EditPlaybackProgramValue(ref customPlaybackExecutablePath, value, nameof(CustomPlaybackExecutablePath)); }

    /// <summary>任意の外部プレイヤーの再生引数候補です。</summary>
    public string CustomPlaybackArguments { get => customPlaybackArguments; set => EditPlaybackProgramValue(ref customPlaybackArguments, value, nameof(CustomPlaybackArguments)); }

    private void SelectPlaybackPlayer(bool selected, PlaybackPlayerKind kind)
    {
        if (selected)
        {
            if (playbackPlayerCandidate == kind) { return; }
            playbackPlayerCandidate = kind;
            CommitExternalPlayerSettings();
        }
        else
        {
            if (kind == PlaybackPlayerKind.Internal || playbackPlayerCandidate != kind) { return; }
            // 明示的に選び直すまで、解除による内蔵候補を保存しません。
            playbackPlayerCandidate = PlaybackPlayerKind.Internal;
        }
        RaisePlaybackPlayerSelectionChanged();
        RaiseValidationStateChanged();
    }

    private void RaisePlaybackPlayerSelectionChanged()
    {
        RaisePropertyChanged(nameof(UseInternalPlayer));
        RaisePropertyChanged(nameof(UsePlayerMbmplay));
        RaisePropertyChanged(nameof(UseCustomPlaybackPlayer));
        RaisePropertyChanged(nameof(UsePlayeruBMplay));
        RaisePropertyChanged(nameof(UsePlayerBMIIDXView));
        RaisePropertyChanged(nameof(UsePlayerLR2body));
        RaisePropertyChanged(nameof(CanRetryExternalPlayerSettings));
    }

    private void EditPlaybackProgramValue<T>(ref T storage, T value, string propertyName)
    {
        if (Equals(storage, value)) { return; }
        storage = value;
        CommitExternalPlayerSettings();
        RaisePropertyChanged(propertyName);
        RaiseValidationStateChanged();
        RaisePropertyChanged(nameof(CanRetryExternalPlayerSettings));
    }

    /// <summary>成立した一覧試聴の組を自動保存し、次の新規開始で使う方式として公開します。</summary>
    internal void CommitExternalPlayerSettings()
    {
        if (!IsIndependentSectionEnabled || !TryGetPlaybackPlayerChanges(out (string Name, object Value)[] changes, out ExternalPlaybackProgram program)) { return; }
        bool selectionChanged = changes.Any(item => !Equals(ApplicationSettings[item.Name], item.Value));
        bool legacyPathsChanged = ApplicationSettings.uBMplayPath != externalPlayeruBMplayPath
            || ApplicationSettings.BMIIDXViewPath != externalPlayerBMIIDXViewPath;
        if (!selectionChanged && !legacyPathsChanged) { return; }

        if (!TryCommitSetting(nameof(UseInternalPlayer),
            [.. changes, (nameof(Settings.uBMplayPath), externalPlayeruBMplayPath), (nameof(Settings.BMIIDXViewPath), externalPlayerBMIIDXViewPath)]))
        {
            RaisePropertyChanged(nameof(CanRetryExternalPlayerSettings));
            return;
        }

        if (statePort.HasActiveLibraryProfile)
        {
            if (program != null) { playbackRuntimePort.UseExternalProgramForNextPlayback(program); }
            else
            {
                var settings = StartupSettingsSnapshot.CreateCurrent(ApplicationSettings);
                bool usesInternalPlayer = settings.PlaybackPlayer == PlaybackPlayerKind.Internal;
                playbackRuntimePort.UsePlayerForNextPlayback(settings.PlaybackPlayer, () => playerFactoryPort.CreateBmsPlayerForSettings(settings),
                    supportsBmson: usesInternalPlayer, allowsTemporaryInstall: usesInternalPlayer);
            }
        }
        RaisePropertyChanged(nameof(CanRetryExternalPlayerSettings));
    }

    private (string Path, string Arguments) GetProgramCandidate(PlaybackPlayerKind kind) => kind switch
    {
        PlaybackPlayerKind.Mbmplay => (mbmplayExecutablePath, mbmplayArguments),
        PlaybackPlayerKind.Custom => (customPlaybackExecutablePath, customPlaybackArguments),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private bool TryGetPlaybackPlayerChanges(out (string Name, object Value)[] changes, out ExternalPlaybackProgram program)
    {
        program = null;
        changes = [];
        if (ExternalPlayerValidationError != null) { return false; }
        changes = PlaybackPlayerSelection.GetChanges(playbackPlayerCandidate);
        if (PlaybackPlayerSelection.IsLaunchOnly(playbackPlayerCandidate))
        {
            (string path, string arguments) = GetProgramCandidate(playbackPlayerCandidate);
            if (GetPlaybackExecutableError(path) != null ||
                RightClickProgramActionValidator.ParseArgumentTemplate(arguments, out ExternalProgramArgumentTemplate parsed)
                    != RightClickProgramActionValidationErrorKind.None) { return false; }

            changes = [.. changes, .. PlaybackPlayerSelection.GetProgramChanges(playbackPlayerCandidate, path, arguments, mbmplayPlaysBmson)];
            program = new(playbackPlayerCandidate, path, parsed, mbmplayPlaysBmson);
        }
        return true;
    }

    /// <summary>有効になった再生方式の保存が未完了で、再試行できることを示します。</summary>
    public bool CanRetryExternalPlayerSettings => TryGetPlaybackPlayerChanges(out (string Name, object Value)[] changes, out _)
        && (changes.Any(item => !Equals(ApplicationSettings[item.Name], item.Value))
            || ApplicationSettings.uBMplayPath != externalPlayeruBMplayPath
            || ApplicationSettings.BMIIDXViewPath != externalPlayerBMIIDXViewPath);

    private string ExternalPlayerValidationError => playbackPlayerCandidate switch
    {
        PlaybackPlayerKind.Ubmplay when !IsuBMplayPathValid(externalPlayeruBMplayPath) => Resources.Error_InvalidUBMPlayExecutablePath,
        PlaybackPlayerKind.BmiIdxView when !IsBMIIDXViewPathValid(externalPlayerBMIIDXViewPath) => Resources.Error_InvalidBMIIDXViewPath,
        PlaybackPlayerKind.Lr2 when !IsLR2PlayerRootPathValid(ConfirmedEffectiveLr2RootPath)
            || !lr2ConfigSession.TryResolve(ApplicationSettings.LR2ConfigXmlPath, ConfirmedEffectiveLr2RootPath, out _)
            || !File.Exists(StartupSettingsSnapshot.CreateCurrent(ApplicationSettings).LR2bodyPath) => Resources.Error_InvalidLR2RootPath,
        _ => null
    };

    private static string GetPlaybackExecutableError(string path)
    {
        RightClickProgramActionValidationErrorKind error = RightClickProgramActionValidator.ValidateExecutablePath(path);
        if (error != RightClickProgramActionValidationErrorKind.None)
        {
            return RightClickProgramActionEditorRow.GetValidationMessage(error);
        }
        return string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase)
            && LongPathFileSystem.FileExists(path) ? null : Resources.Settings_playback_executable_invalid;
    }

    private static string GetPlaybackArgumentsError(string arguments)
    {
        RightClickProgramActionValidationErrorKind error = RightClickProgramActionValidator.ParseArgumentTemplate(arguments, out _);
        return error == RightClickProgramActionValidationErrorKind.None
            ? null : RightClickProgramActionEditorRow.GetValidationMessage(error);
    }

    private static (SettingsDeficiencyField Path, SettingsDeficiencyField Arguments) GetPlaybackProgramFields(PlaybackPlayerKind kind) =>
        kind == PlaybackPlayerKind.Mbmplay
            ? (SettingsDeficiencyField.MbmplayExecutable, SettingsDeficiencyField.MbmplayArguments)
            : (SettingsDeficiencyField.CustomPlaybackExecutable, SettingsDeficiencyField.CustomPlaybackArguments);
}
