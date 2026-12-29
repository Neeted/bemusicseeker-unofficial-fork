using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;

namespace BeMusicSeeker.ViewModels;

public partial class SettingsDialogViewModel
{
    private string selectedSoundSetDirectory;

    /// <summary>関連性がなくても導入先候補に残す登録フォルダの保存値です。操作ごとに保存するため、未確定の候補を持ちません。</summary>
    public IReadOnlyList<string> SoundSetDirectories => bmsRootRegistrations.CaptureSoundSetDirectories();

    /// <summary>解除とフォルダ選択の開始位置に使う、一覧の選択です。</summary>
    public string SelectedSoundSetDirectory
    {
        get => selectedSoundSetDirectory;
        set
        {
            if (string.Equals(selectedSoundSetDirectory, value, StringComparison.Ordinal)) { return; }
            selectedSoundSetDirectory = value;
            RaisePropertyChanged(nameof(SelectedSoundSetDirectory));
        }
    }

    /// <summary>
    /// 受理済み設定操作として、選んだフォルダを登録して保存します。確定済みのBMSディレクトリ自身か、その配下に存在するフォルダだけを受け付け、
    /// 一つでも外れた場合は全体を保存せずに該当するフォルダを示します。
    /// </summary>
    internal async Task AddSoundSetDirectoriesCoreAsync(IEnumerable<string> paths)
    {
        IReadOnlyList<string> requested = StandaloneBmsRootPathSettings.NormalizeConfigured(paths);
        if (requested.Count == 0) { return; }
        IReadOnlyList<string> roots = GetConfirmedBmsRoots();
        string[] rejected = [.. requested.Where(path => !LongPathFileSystem.DirectoryExists(path)
            || !roots.Any(root => LongPathFileSystem.IsSameOrDescendantDirectoryPath(path, root)))];
        if (rejected.Length > 0)
        {
            await ShowUiMessageAsync(Resources.Error_SoundSetDirectoryNotInBmsDirectories + Environment.NewLine
                + string.Join(Environment.NewLine, rejected), Resources.Error, UiDialogIcon.Hand, "sound set directory addition");
            return;
        }
        try { bmsRootRegistrations.AddSoundSetDirectories(requested); }
        catch (Exception exception) { reportApplyFailure(exception); return; }
        SelectedSoundSetDirectory = SoundSetDirectories.FirstOrDefault(path => string.Equals(path, requested[0], StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>受理済み設定操作として、指定したフォルダの登録を解除して保存します。</summary>
    internal Task RemoveSoundSetDirectoryCoreAsync(string path)
    {
        if (!string.IsNullOrEmpty(path))
        {
            try { bmsRootRegistrations.RemoveSoundSetDirectory(path); }
            catch (Exception exception) { reportApplyFailure(exception); }
        }
        return Task.CompletedTask;
    }

    private void SoundSetDirectoriesPublished(object sender, EventArgs args) => RaisePropertyChanged(nameof(SoundSetDirectories));
}
