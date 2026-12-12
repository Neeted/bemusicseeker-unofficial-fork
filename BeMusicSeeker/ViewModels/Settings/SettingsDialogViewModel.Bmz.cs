using System;
using System.Collections.Generic;
using System.Linq;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;

namespace BeMusicSeeker.ViewModels;

public partial class SettingsDialogViewModel
{
    private string bmzDataDirectory = string.Empty;
    private string bmzProfileId = string.Empty;
    private (string ScoreDbPath, SettingsDeficiencyField? InvalidField) bmzCandidate = (string.Empty, SettingsDeficiencyField.BmzDataDirectory);

    /// <summary>利用者が編集中のBMZ Playerデータフォルダを表示します。</summary>
    public string BmzDataDirectory => bmzDataDirectory;

    /// <summary>編集中のデータフォルダから選べるプロファイルIDです。</summary>
    public IReadOnlyList<string> AvailableBmzProfileIds { get; private set; } = [];

    /// <summary>利用者が編集中のプロファイルIDです。フォルダが変わって選択が解除された通知は無視します。</summary>
    public string BmzProfileId
    {
        get => bmzProfileId;
        set
        {
            if (refreshingSectionEditors || !IsScoreSelectionEnabled || value == bmzProfileId || string.IsNullOrEmpty(value)
                || !AvailableBmzProfileIds.Contains(value, StringComparer.Ordinal)) { return; }
            bmzProfileId = value;
            RefreshBmzCandidate();
            RaisePropertyChanged(nameof(BmzProfileId));
            OnScoreSelectionChanged(bmzSettingsChanged: true);
        }
    }

    /// <summary>編集中の組から解決したスコアDBを詳細欄に表示します。</summary>
    public string BmzScoreDbPath => bmzCandidate.ScoreDbPath;

    /// <summary>フォルダ選択の初期位置は編集中の場所、未選択ならインストーラー版の標準位置です。</summary>
    internal string BmzFolderPickerInitialDirectory => string.IsNullOrEmpty(bmzDataDirectory)
        ? BmzConfigService.GetDefaultDataDirectory() : bmzDataDirectory;

    /// <summary>取得元候補がBMZ Playerかを示します。</summary>
    public bool IsBmzScoreSourceSelected => scoreSource == ActiveScoreSource.Bmz;

    /// <summary>成立したBMZの組に差分があるか、BMZへの切替を同時に確定するかを示します。</summary>
    internal bool CanCommitBmzScoreSettings => IsBmzCandidateValid
        && (HasBmzScoreSettingsChanges || IsBmzScoreSourceSelected && scoreSource != ApplicationSettings.ScoreSource);

    /// <summary>BMZ欄の入力からの確定を識別し、編集中の別取得元候補を巻き込まないようにします。</summary>
    internal sealed class BmzScoreSettingsChangedEventArgs : EventArgs
    {
        /// <summary>入力内容は設定VMが保持するため、識別用の通知を共有します。</summary>
        internal static BmzScoreSettingsChangedEventArgs Instance { get; } = new();

        private BmzScoreSettingsChangedEventArgs() { }
    }

    private bool HasBmzScoreSettingsChanges => bmzDataDirectory != ApplicationSettings.BmzDataDirectory
        || bmzProfileId != ApplicationSettings.BmzProfileId;

    private bool IsBmzCandidateValid => bmzCandidate.InvalidField == null;

    /// <summary>選んだフォルダで候補を作ります。確定済みのフォルダへ戻る場合は利用者が確定したIDを復元します。</summary>
    internal void SelectBmzDataDirectory(string directory)
    {
        IReadOnlyList<string> profileIds = BmzConfigService.GetProfileIds(directory);
        string profileId;
        if (string.Equals(directory, bmzDataDirectory, StringComparison.OrdinalIgnoreCase))
        { profileId = bmzProfileId; }
        else if (string.Equals(directory, ApplicationSettings.BmzDataDirectory, StringComparison.OrdinalIgnoreCase))
        { profileId = ApplicationSettings.BmzProfileId; }
        else
        {
            string activeProfileId = BmzConfigService.GetActiveProfileId(directory);
            profileId = profileIds.Contains(activeProfileId, StringComparer.Ordinal) ? activeProfileId : string.Empty;
        }
        ApplyBmzCandidates(directory, profileId, profileIds);
    }

    private void RefreshBmzCandidatesFromSettings()
    {
        string directory = ApplicationSettings.BmzDataDirectory;
        ApplyBmzCandidates(directory, ApplicationSettings.BmzProfileId, BmzConfigService.GetProfileIds(directory));
    }

    private void ApplyBmzCandidates(string directory, string profileId, IReadOnlyList<string> profileIds)
    {
        bmzDataDirectory = directory;
        bmzProfileId = profileId;
        AvailableBmzProfileIds = profileIds;
        RefreshBmzCandidate();
        RaisePropertyChanged(nameof(BmzDataDirectory));
        RaisePropertyChanged(nameof(AvailableBmzProfileIds));
        RaisePropertyChanged(nameof(BmzProfileId));
    }

    private void RefreshBmzCandidate()
    {
        bmzCandidate = EvaluateBmzSettings(bmzDataDirectory, bmzProfileId);
        RaisePropertyChanged(nameof(BmzScoreDbPath));
        RaiseFieldReasonsChanged();
    }

    private static (string ScoreDbPath, SettingsDeficiencyField? InvalidField) EvaluateBmzSettings(string directory, string profileId)
    {
        BmzScoreReadContext context = BmzConfigService.CreateReadContext(directory, profileId);
        if (context.ScoreDbPath.Length != 0 && context.FailureMessage.Length == 0)
        { return (context.ScoreDbPath, null); }
        SettingsDeficiencyField field = LongPathFileSystem.FileExists(BmzConfigService.GetLibraryDbPath(directory))
            ? SettingsDeficiencyField.BmzProfileId : SettingsDeficiencyField.BmzDataDirectory;
        return (context.ScoreDbPath, field);
    }

    private static string GetBmzUnmetReason(SettingsDeficiencyField field) => field == SettingsDeficiencyField.BmzDataDirectory
        ? Resources.Error_InvalidBmzDataDirectory : Resources.Error_InvalidBmzProfile;
}
