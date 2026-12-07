using System.Threading.Tasks;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;

namespace BeMusicSeeker.Views;

public partial class SettingsWindow
{
    /// <summary>フォルダ選択と成立したBMZ設定の確定を、一つの設定操作として待ちます。</summary>
    internal async Task HandleBrowseBmzDataDirectoryAsync(bool reportFailure = false)
    {
        SettingsDialogViewModel settings = GetSettingDialogViewModel();
        if (!settings.IsScoreSelectionEnabled) { return; }
        await RunViewOperationAsync(async () =>
        {
            UiFolderPickerResult result = await dialogService.PickFolderAsync(
                new UiFolderPickerRequest(null, settings.BmzFolderPickerInitialDirectory, false, this));
            ThrowIfPickerFailed(result.Status, result.Error, "BMZ data directory picker");
            if (result.Status != UiDialogStatus.Accepted) { return; }
            settings.SelectBmzDataDirectory(result.FolderPath);
            if (settings.CanCommitBmzScoreSettings)
            {
                await settings.CommitScoreSettingsCoreAsync(bmzSettingsChanged: true);
            }
        }, reportFailure);
    }
}
