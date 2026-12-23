using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.Runtime;

namespace BeMusicSeeker.ViewModels;

public partial class SettingsDialogViewModel
{
    private enum TempDirectoryRejection
    {
        None,
        NotAbsolute,
        NotFound,
        NotUsable,
        InBmsRoot
    }

    private TempDirectoryRejection tempDirectoryRejection;
    private TemporaryDirectoryResolution tempDirectoryResolution;

    /// <summary>
    /// 一時フォルダの保存値です。空は既定の場所を意味します。完全修飾の絶対パスで、存在し、セッションを確立でき、
    /// 登録BMSルートの中でないものだけを項目ごとに保存します。拒否した入力は保存せず、保存済みの値を保ちます。
    /// </summary>
    /// <remarks>保存しても実行中のプロセスの管理ルートは変わらず、次回起動から反映されます。</remarks>
    public string TempDirectoryPath
    {
        get => ApplicationSettings.TempDirectoryPath ?? string.Empty;
        set
        {
            string input = (value ?? string.Empty).Trim();
            TempDirectoryRejection rejection = ValidateTempDirectory(input);
            tempDirectoryRejection = rejection;
            if (rejection == TempDirectoryRejection.None
                && !TryCommitSetting(nameof(TempDirectoryPath), (nameof(Settings.TempDirectoryPath), input)))
            {
                RaiseTempDirectoryValidationChanged();
                return;
            }
            RaisePropertyChanged(nameof(TempDirectoryPath));
            RaiseTempDirectoryValidationChanged();
        }
    }

    /// <summary>一時フォルダを自動で整理するかを編集し、この項目を保存します。保存後の終了・保留の解除・次回起動から効きます。</summary>
    public bool AutoCleanTempDirectory
    {
        get => ApplicationSettings.AutoCleanTempDirectory;
        set
        {
            if (!TryCommitSetting(nameof(AutoCleanTempDirectory), (nameof(Settings.AutoCleanTempDirectory), value))) { return; }
            RaisePropertyChanged(nameof(AutoCleanTempDirectory));
            RaisePropertyChanged(nameof(CanCleanUpTemporaryFiles));
        }
    }

    /// <summary>一時ファイルの手動削除を始められるかです。自動整理がOFFで、ほかの設定操作が進行していない間だけ真です。</summary>
    public bool CanCleanUpTemporaryFiles => !AutoCleanTempDirectory && IsEditCompletionEnabled;

    /// <summary>自動整理がOFFの場合だけ、一時ファイルの手動削除を始めます。判定は受け付けた時点で一回だけ行います。</summary>
    internal Task CleanUpTemporaryFilesCoreAsync() => AutoCleanTempDirectory ? Task.CompletedTask : statePort.CleanUpTemporaryFilesAsync();

    /// <summary>一時フォルダ欄の拒否理由です。現在の表示言語で作り、拒否がなければ空です。</summary>
    public string TempDirectoryValidationMessage => tempDirectoryRejection switch
    {
        TempDirectoryRejection.NotAbsolute => Resources.TempDirectory_error_not_absolute,
        TempDirectoryRejection.NotFound => Resources.TempDirectory_error_not_found,
        TempDirectoryRejection.NotUsable => Resources.TempDirectory_error_not_usable,
        TempDirectoryRejection.InBmsRoot => Resources.TempDirectory_error_in_bms_root,
        _ => string.Empty
    };

    /// <summary>一時フォルダ欄の検証表示種別です。拒否があれば <c>Error</c> です。</summary>
    public string TempDirectoryValidationStatus => tempDirectoryRejection == TempDirectoryRejection.None ? string.Empty : "Error";

    /// <summary>このプロセスが実際に使っている一時フォルダの場所の表示です。確定までは空です。保存しても変わりません。</summary>
    public string TempDirectoryCurrentLocationText => tempDirectoryResolution == null
        ? string.Empty
        : string.Format(Resources.TempDirectory_current_location_format, tempDirectoryResolution.EffectiveRoot);

    /// <summary>指定した一時フォルダを使えず既定の場所を使っている間の警告です。それ以外は空です。</summary>
    public string TempDirectoryFallbackWarningText => tempDirectoryResolution is { IsFallback: true } resolution
        ? string.Format(Resources.TempDirectory_fallback_warning, resolution.ConfiguredFolder, DisplayedExceptionMessage.Format(resolution.Failure))
        : string.Empty;

    /// <summary>
    /// 確定結果の完了後に、現在使用中の場所と警告をUIスケジューラーで更新します。確定が未完了の間は何も表示せず、
    /// 完了済みの場合は同期的に反映します。確定結果は不変のため、一度だけ観測します。
    /// </summary>
    private void ObserveTempDirectoryResolution(IUiScheduler uiScheduler)
    {
        Task<TemporaryDirectoryResolution> resolutionTask = applicationLifetime.GetTemporaryDirectoryResolutionAsync();
        void Apply(TemporaryDirectoryResolution resolution)
        {
            tempDirectoryResolution = resolution;
            RaiseTempDirectoryResolutionChanged();
        }
        if (resolutionTask.IsCompletedSuccessfully)
        {
            Apply(resolutionTask.Result);
            return;
        }
        _ = resolutionTask.ContinueWith(task =>
        {
            // 確定自体の失敗は診断ログが持つ。表示は未確定のまま空にする。
            if (!task.IsCompletedSuccessfully) { return; }
            TemporaryDirectoryResolution resolution = task.Result;
            uiScheduler.Schedule(() => Apply(resolution));
        }, TaskScheduler.Default);
    }

    private TempDirectoryRejection ValidateTempDirectory(string input)
    {
        if (input.Length == 0) { return TempDirectoryRejection.None; }
        if (!Path.IsPathFullyQualified(input)) { return TempDirectoryRejection.NotAbsolute; }
        string managedRoot;
        try
        {
            if (!Directory.Exists(input)) { return TempDirectoryRejection.NotFound; }
            managedRoot = Path.GetFullPath(Path.Combine(input, "BeMusicSeeker"));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return TempDirectoryRejection.NotUsable;
        }
        // 登録BMSルートの内側には管理一時領域を置かない。ルートが管理ルートの内側にある場合は拒否しない。
        if (GetConfirmedBmsRoots().Any(root => LongPathFileSystem.IsSameOrDescendantDirectoryPath(managedRoot, root)))
        {
            return TempDirectoryRejection.InBmsRoot;
        }
        try { TemporaryDirectorySession.ProbeEstablishment(input); }
        catch (Exception) { return TempDirectoryRejection.NotUsable; }
        return TempDirectoryRejection.None;
    }

    /// <summary>設定画面を開き直したとき、一時フォルダ欄の拒否を消して保存値を表示します。</summary>
    private void ClearTempDirectoryInputState()
    {
        tempDirectoryRejection = TempDirectoryRejection.None;
        RaisePropertyChanged(nameof(TempDirectoryPath));
        RaiseTempDirectoryValidationChanged();
    }

    /// <summary>表示言語の変更や状態の変更で、拒否理由と表示種別を再通知します。</summary>
    private void RaiseTempDirectoryValidationChanged()
    {
        RaisePropertyChanged(nameof(TempDirectoryValidationMessage));
        RaisePropertyChanged(nameof(TempDirectoryValidationStatus));
        RaiseTempDirectoryResolutionChanged();
    }

    private void RaiseTempDirectoryResolutionChanged()
    {
        RaisePropertyChanged(nameof(TempDirectoryCurrentLocationText));
        RaisePropertyChanged(nameof(TempDirectoryFallbackWarningText));
    }
}
