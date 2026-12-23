using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;
using BeMusicSeeker.Views.Settings;
using BeMusicSeeker.Views.Settings.Pages;

namespace BeMusicSeeker.Views;

/// <summary>
/// 設定画面の処理が完了した後、shellが所有する終了経路を実行します。
/// </summary>
/// <param name="settingsWindow">所有者の終了より先に閉じる設定画面。</param>
internal delegate void SettingsWindowApplicationExitTerminal(SettingsWindow settingsWindow);

/// <summary>
/// 設定編集セッションを MainWindow owner の modal Window として表示します。
/// </summary>
public partial class SettingsWindow : ThemedWindow, IComponentConnector
{
    public static readonly DependencyProperty PlaybackPanelProperty = DependencyProperty.Register(
        nameof(PlaybackPanel),
        typeof(PlaybackPanelViewModel),
        typeof(SettingsWindow),
        new PropertyMetadata(null, playbackPanelChanged));

    public static readonly DependencyProperty PlaylistWorkspaceProperty = DependencyProperty.Register(
        nameof(PlaylistWorkspace),
        typeof(PlaylistWorkspaceViewModel),
        typeof(SettingsWindow),
        new PropertyMetadata(null));

    private SettingsWindowCloseReason closeReason;

    private bool presentationActivated;

    private bool presentationCloseObserved;

    private bool userCancellationQueued;
    private bool presentationClosed;

    private readonly IUiDialogService dialogService;

    private readonly SettingsWindowApplicationExitTerminal applicationExitTerminal;

    private readonly UserControl[] categoryPages;

    private long? presentationRequestedTimestamp;

    /// <summary>
    /// Gets the reason selected for the current window close operation.
    /// </summary>
    internal SettingsWindowCloseReason CloseReason => closeReason;

    /// <summary>実際の閉鎖で要求した保存の結果を表します。閉鎖自体は保存を待ちません。</summary>
    internal Task<bool> ClosingSettingsSave { get; private set; } = Task.FromResult(true);

    public PlaybackPanelViewModel PlaybackPanel
    {
        get => (PlaybackPanelViewModel)GetValue(PlaybackPanelProperty);
        set => SetValue(PlaybackPanelProperty, value);
    }

    public PlaylistWorkspaceViewModel PlaylistWorkspace
    {
        get => (PlaylistWorkspaceViewModel)GetValue(PlaylistWorkspaceProperty);
        set => SetValue(PlaylistWorkspaceProperty, value);
    }

    private static void ThrowIfPickerFailed(UiDialogStatus status, Exception exception, string routeName)
    {
        if (status is UiDialogStatus.Accepted or UiDialogStatus.CancelledByUser or UiDialogStatus.ClosedByUser)
        {
            return;
        }

        throw new InvalidOperationException(routeName + " failed: " + status, exception);
    }

    private static void ThrowIfWindowDialogFailed(UiDialogStatus status, Exception exception, string routeName)
    {
        if (status is UiDialogStatus.Accepted or UiDialogStatus.CancelledByUser or UiDialogStatus.ClosedByUser)
        {
            return;
        }

        throw new InvalidOperationException(routeName + " failed: " + status, exception);
    }

    private static void ThrowIfDialogFailed(UiDialogResult result, string routeName)
    {
        if (result == null)
        {
            throw new InvalidOperationException(routeName + " failed: no result");
        }
        if (result.Status is UiDialogStatus.Accepted
            or UiDialogStatus.Rejected
            or UiDialogStatus.CancelledByUser
            or UiDialogStatus.ClosedByUser)
        {
            return;
        }

        throw new InvalidOperationException(routeName + " failed: " + result.Status, result.Exception);
    }

    /// <summary>簡易な構成で、注入されたdialogと復元・アプリデータ削除後のshell終了端末を使って設定画面を初期化します。</summary>
    /// <param name="dialogService">設定操作のpicker・確認・結果通知を実行する境界。null は許されません。</param>
    /// <param name="applicationExitTerminal">プレイリスト復元が完了した後のshell終了経路。省略時は、終了経路を使う操作が例外になります。</param>
    internal SettingsWindow(
        IUiDialogService dialogService,
        SettingsWindowApplicationExitTerminal applicationExitTerminal = null)
        : this(
            new DwmNativeWindowTitleBarGateway(),
            new AppNativeWindowTitleBarThemeSource(),
            dialogService,
            applicationExitTerminal ?? ThrowApplicationExitTerminalUnavailable)
    {
    }

    /// <summary>構成から渡された表示・dialog・終了境界で設定画面を初期化します。</summary>
    /// <param name="titleBarGateway">標準タイトルバー属性を適用する境界。</param>
    /// <param name="titleBarThemeSource">標準タイトルバーのsemantic paletteを供給する境界。</param>
    /// <param name="dialogService">設定操作のpicker・確認・結果通知を実行する境界。</param>
    /// <param name="applicationExitTerminal">プレイリスト復元が完了した後のshell終了経路。</param>
    internal SettingsWindow(
        INativeWindowTitleBarGateway titleBarGateway,
        INativeWindowTitleBarThemeSource titleBarThemeSource,
        IUiDialogService dialogService,
        SettingsWindowApplicationExitTerminal applicationExitTerminal)
        : base(titleBarGateway, titleBarThemeSource)
    {
        this.dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        this.applicationExitTerminal = applicationExitTerminal
            ?? throw new ArgumentNullException(nameof(applicationExitTerminal));
        var construction = Stopwatch.StartNew();
        InitializeComponent();
        DataContextChanged += SettingsDataContextChanged;
        AddHandler(System.Windows.Controls.Primitives.Thumb.DragCompletedEvent,
            new System.Windows.Controls.Primitives.DragCompletedEventHandler(settingsSliderDragCompleted));
        SliderWheelBehavior.AddStepCompletedHandler(this, settingsSliderWheelStepCompleted);
        categoryPages = new UserControl[Enum.GetValues<SettingsCategory>().Length];
        GetOrCreateCategoryPage(SettingsCategory.General);
        LogSettingsDialogPerformance("settings_window_construct", construction);
    }

    /// <summary>表示portが受け取った今回の表示要求時刻を、最初の描画の計測へ接続します。</summary>
    /// <param name="timestamp">Stopwatch.GetTimestampで捕捉した表示要求時刻。</param>
    internal void SetPresentationRequestedTimestamp(long timestamp)
        => presentationRequestedTimestamp = timestamp;

    private UserControl GetOrCreateCategoryPage(SettingsCategory category)
    {
        int index = (int)category;
        if (categoryPages[index] is UserControl existing)
        {
            return existing;
        }

        var construction = Stopwatch.StartNew();
        LogSettingsDialogPerformance("settings_page_construct_start", null, "category=" + index);
        try
        {
            UserControl page = category switch
            {
                SettingsCategory.General => new GeneralSettingsPage(),
                SettingsCategory.PlayerIntegration => new PlayerIntegrationSettingsPage(),
                SettingsCategory.Appearance => new AppearanceSettingsPage(),
                SettingsCategory.Playback => new PlaybackSettingsPage(),
                SettingsCategory.Audio => new AudioSettingsPage { PlaybackPanel = PlaybackPanel },
                SettingsCategory.Recording => new RecordingSettingsPage(),
                SettingsCategory.Playlist => new PlaylistSettingsPage(),
                SettingsCategory.Install => new InstallSettingsPage(),
                SettingsCategory.Backup => new BackupSettingsPage(),
                SettingsCategory.Advanced => new AdvancedSettingsPage(),
                SettingsCategory.RightClick => new RightClickSettingsPage(),
                SettingsCategory.About => new AboutSettingsPage(),
                _ => throw new ArgumentOutOfRangeException(nameof(category))
            };
            // 非表示の間も同じ編集元を保ち、再接続による未確定入力の上書きを防ぎます。
            page.SetBinding(DataContextProperty, new Binding(nameof(DataContext))
            {
                Source = this,
                Mode = BindingMode.OneWay
            });
            // UI Automation では、選択中のタブ項目の子として本文のページを公開する。
            System.Windows.Automation.AutomationProperties.SetAutomationId(page, "SettingsSelectedPageContent");
            categoryPages[index] = page;
            ((TabItem)settingsNavigation.Items[index]).Content = page;
            return page;
        }
        finally
        {
            LogSettingsDialogPerformance("settings_page_construct_end", construction, "category=" + index);
        }
    }

    private static void ThrowApplicationExitTerminalUnavailable(SettingsWindow settingsWindow)
    {
        throw new InvalidOperationException(
            "The settings window application-exit terminal is unavailable for this presentation.");
    }

    private static void playbackPanelChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs e)
    {
        if (dependencyObject is SettingsWindow window
            && window.categoryPages?.ElementAtOrDefault((int)SettingsCategory.Audio) is AudioSettingsPage audioPage)
        {
            audioPage.PlaybackPanel = (PlaybackPanelViewModel)e.NewValue;
        }
    }

    /// <summary>
    /// coordinator による modal 表示が content rendering まで到達した時点で、表示中だけ必要な presentation を有効化します。
    /// </summary>
    /// <param name="e">content rendering event data。</param>
    protected override void OnContentRendered(EventArgs e)
    {
        long firstRenderTimestamp = Stopwatch.GetTimestamp();
        base.OnContentRendered(e);
        if (presentationActivated || !IsVisible)
        {
            return;
        }

        SettingsDialogViewModel settingDialogViewModel = GetSettingDialogViewModel();
        presentationActivated = true;
        settingDialogViewModel.SetPresentationActive(true);
        if (presentationRequestedTimestamp is long requestedTimestamp)
        {
            LogSettingsDialogPerformance(
                "settings_dialog_first_render",
                null,
                "requestToFirstRenderMs=" + Stopwatch.GetElapsedTime(requestedTimestamp, firstRenderTimestamp).TotalMilliseconds);
        }
        var stopwatch = Stopwatch.StartNew();
        settingDialogViewModel.RefreshLr2PlayHistorySchemaStatusPresentation();
        LogSettingsDialogPerformance("settings_dialog_schema_presentation", stopwatch);
    }

    /// <summary>
    /// user close と programmatic close を分離し、Cancel 不可の編集状態を title bar や Alt+F4 で迂回させません。
    /// </summary>
    /// <param name="e">cancelable close event data。</param>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (closeReason != SettingsWindowCloseReason.None)
        {
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;
        QueueUserCancellation();
        base.OnClosing(e);
    }

    /// <summary>
    /// 表示を解除し、通常閉鎖では確定済み設定の保存を促します。所有者の終了では終了処理が保存と破棄を管理します。
    /// </summary>
    /// <param name="e">closed event data。</param>
    protected override void OnClosed(EventArgs e)
    {
        presentationClosed = true;
        try
        {
            CompleteNumericSelections(discard: closeReason == SettingsWindowCloseReason.OwnerShutdown);
            PlaybackPanel?.CompleteVolumeAdjustment();
            if (presentationActivated && base.DataContext is SettingsDialogViewModel settingDialogViewModel)
            {
                presentationActivated = false;
                settingDialogViewModel.SetPresentationActive(false);
            }
        }
        finally
        {
            try
            {
                if (closeReason != SettingsWindowCloseReason.OwnerShutdown
                    && DataContext is SettingsDialogViewModel settings)
                {
                    ClosingSettingsSave = settings.DeferredSettings.FlushAsync();
                }
                base.OnClosed(e);
            }
            finally
            {
                // 非表示のページも含めて、共有編集セッションとWindowへの接続を閉鎖時に解放します。
                DataContext = null;
                foreach (UserControl page in categoryPages.OfType<UserControl>())
                {
                    BindingOperations.ClearBinding(page, DataContextProperty);
                    page.DataContext = null;
                }
            }
        }
    }

    /// <summary>
    /// 表示担当（初回開始で初期化を始める時点の閉鎖を含む）の終了要求で画面を閉じます。保存済み項目は復元しません。
    /// </summary>
    internal void CloseFromPresentation()
    {
        presentationCloseObserved = true;
        if (closeReason == SettingsWindowCloseReason.None) { closeReason = SettingsWindowCloseReason.Presentation; }
        Close();
    }

    /// <summary>
    /// shell終了では表示を失効させ、通常閉鎖のguardを通さず閉じます。受理Taskは既存の終了担当が別に待ちます。
    /// </summary>
    internal void CloseForOwnerShutdown()
    {
        closeReason = SettingsWindowCloseReason.OwnerShutdown;
        CompleteNumericSelections(discard: true);
        Close();
    }

    private void CompleteNumericSelections(bool discard)
    {
        (categoryPages[(int)SettingsCategory.Install] as InstallSettingsPage)?.CompleteNumericSelections(discard);
        (categoryPages[(int)SettingsCategory.Backup] as BackupSettingsPage)?.CompleteNumericSelections(discard);
    }

    private void CloseForManualResync()
    {
        if (presentationClosed) { return; }
        closeReason = SettingsWindowCloseReason.ManualResync;
        Close();
    }

    private void QueueUserCancellation()
    {
        SettingsDialogViewModel settingDialogViewModel = GetSettingDialogViewModel();
        if (!settingDialogViewModel.IsEditCancellationEnabled || userCancellationQueued)
        {
            return;
        }

        userCancellationQueued = true;
        closeReason = SettingsWindowCloseReason.UserClose;
        Dispatcher.InvokeAsync((Func<Task>)(() =>
        {
            userCancellationQueued = false;
            return CompleteUserCancellationAsync(settingDialogViewModel);
        }), DispatcherPriority.Normal).Task.Unwrap().ObserveFault("settings user cancellation");
    }

    private async Task CompleteUserCancellationAsync(SettingsDialogViewModel settingDialogViewModel)
    {
        presentationCloseObserved = false;
        try
        {
            settingDialogViewModel.CloseCommand.Execute();
        }
        catch (Exception exception)
        {
            // 失敗でCloseの許可を残さず、開始済みの取消処理が終わった後で一回だけ通知します。
            closeReason = SettingsWindowCloseReason.None;
            await HandleSettingsRouteFailureAsync(exception, "settings cancellation");
        }
        finally
        {
            if (!presentationCloseObserved)
            {
                closeReason = SettingsWindowCloseReason.None;
            }
        }
    }

    private void SettingsWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Escape)
        {
            return;
        }

        e.Handled = true;
        QueueUserCancellation();
    }

    /// <summary>画面のpicker・確認から実処理・後片付けまでを設定担当の単一受付へ渡します。</summary>
    /// <param name="operation">受理後だけ実行する画面処理と設定core。</param>
    /// <param name="reportFailure">実入力イベントが担当する失敗通知も同じTask内で回収する場合はtrue。直接呼出しは元例外を受け取ります。</param>
    /// <param name="routeName">失敗診断へ渡す入力経路。省略時は呼出元メソッド名です。</param>
    /// <param name="requiresPresentation">再起動・復元・撤去の必須終端まで通常閉鎖を保留する場合はtrue。</param>
    internal async Task RunViewOperationAsync(Func<Task> operation, bool reportFailure = false, [System.Runtime.CompilerServices.CallerMemberName] string routeName = null, bool requiresPresentation = false)
    {
        SettingsDialogViewModel settings = GetSettingDialogViewModel();
        Window notificationOwner = Owner ?? this;
        IUiDialogService dialogs = dialogService;
        try
        {
            await settings.RunSettingsOperationAsync(operation,
                reportFailure ? failure => HandleSettingsRouteFailureAsync(failure, routeName, dialogs, notificationOwner) : null,
                requiresPresentation);
        }
        catch when (reportFailure) { }
    }

    /// <summary>
    /// 作成済み外観ページの既存Bindingを更新し、未訪問ページは生成しません。
    /// </summary>
    /// <param name="settingDialogViewModel">接続されたページが共有する設定編集セッション。</param>
    internal void RefreshAppearanceThemeSelection(SettingsDialogViewModel settingDialogViewModel)
    {
        if (categoryPages[(int)SettingsCategory.Appearance] is AppearanceSettingsPage appearancePage
            && appearancePage.IsLoaded && ReferenceEquals(appearancePage.DataContext, settingDialogViewModel))
        {
            appearancePage.RefreshThemeSelection();
        }
    }

    private SettingsDialogViewModel GetSettingDialogViewModel()
    {
        return base.DataContext as SettingsDialogViewModel
            ?? throw new InvalidOperationException("Setting dialog view model is unavailable.");
    }

    private void settingsNavigationSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // ページ内の一覧や選択欄の SelectionChanged も上がってくるため、タブ自身の切替だけを扱う。
        if (!ReferenceEquals(e.OriginalSource, settingsNavigation)
            || categoryPages == null
            || settingsNavigation.SelectedIndex < 0
            || settingsNavigation.SelectedIndex >= categoryPages.Length)
        {
            return;
        }

        // 各ページは初回の選択時に一度だけ作り、タブ項目の内容へ接続する。本文を先頭へ戻す処理はタブ自身が行う。
        GetOrCreateCategoryPage((SettingsCategory)settingsNavigation.SelectedIndex);
    }

    private async void buttonOKClick(object sender, RoutedEventArgs e)
    {
        // 初期化を始める時点で画面が閉じてDataContextとOwnerが外れるため、入口のViewModelと、失敗の通知窓口・所有者は押下時点で固定します。
        SettingsDialogViewModel settings = GetSettingDialogViewModel();
        if (!settings.IsSettingsOperationAvailable || !settings.CanStartEnvironment) { return; }
        Window notificationOwner = Owner ?? this;
        IUiDialogService dialogs = dialogService;
        try
        {
            await settings.StartConfirmedEnvironmentAsync();
        }
        catch (Exception exception)
        {
            await HandleSettingsRouteFailureAsync(exception, "settings apply", dialogs, notificationOwner);
        }
    }

    private async void buttonCancelClick(object sender, RoutedEventArgs e)
    {
        closeReason = SettingsWindowCloseReason.UserClose;
        await CompleteUserCancellationAsync(GetSettingDialogViewModel());
    }

    private void PickDirectoryForSetting(string propertyName, string selectedPath, string title = null)
    {
        SettingsDialogViewModel settingDialogViewModel = GetSettingDialogViewModel();
        UiFolderPickerResult result = dialogService
            .PickFolderAsync(new UiFolderPickerRequest(
                title,
                selectedPath,
                multiselect: false,
                owner: Window.GetWindow(this)))
            .GetAwaiter()
            .GetResult();
        ThrowIfPickerFailed(result.Status, result.Error, propertyName + " directory picker");
        if (result.Status == UiDialogStatus.Accepted)
        {
            settingDialogViewModel.SetDirectoryPathFromPicker(propertyName, result.FolderPath);
        }
    }

    private void PickFileForSetting(string propertyName, string title, string fileName, string filter, string initialDirectory)
    {
        SettingsDialogViewModel settingDialogViewModel = GetSettingDialogViewModel();
        UiFilePickerResult result = dialogService
            .PickFileAsync(new UiFilePickerRequest(
                title,
                fileName,
                initialDirectory,
                filter,
                defaultExtension: null,
                multiselect: false,
                ensureFileExists: true,
                ensurePathExists: true,
                owner: Window.GetWindow(this)))
            .GetAwaiter()
            .GetResult();
        ThrowIfPickerFailed(result.Status, result.Error, propertyName + " file picker");
        if (result.Status == UiDialogStatus.Accepted)
        {
            settingDialogViewModel.SetFilePathFromPicker(propertyName, result.FileName);
        }
    }

    /// <summary>Owns the executable picker route for the right-click program-action page.</summary>
    internal void HandleBrowseRightClickProgramExecutable()
    {
        SettingsDialogViewModel settingDialogViewModel = GetSettingDialogViewModel();
        RightClickProgramActionEditorRow selectedAction = settingDialogViewModel
            .RightClickActionSettingsEditor
            .SelectedProgramAction;
        if (selectedAction == null)
        {
            return;
        }

        UiFilePickerResult result = dialogService
            .PickFileAsync(new UiFilePickerRequest(
                BeMusicSeeker.Properties.Resources.RightClick_executable_picker_title,
                string.IsNullOrWhiteSpace(selectedAction.ExecutablePath)
                    ? string.Empty
                    : Path.GetFileName(selectedAction.ExecutablePath),
                PathToDirectoryOrSelf(selectedAction.ExecutablePath),
                BeMusicSeeker.Properties.Resources.RightClick_executable_filter,
                defaultExtension: null,
                multiselect: false,
                ensureFileExists: true,
                ensurePathExists: true,
                owner: Window.GetWindow(this)))
            .GetAwaiter()
            .GetResult();
        ThrowIfPickerFailed(result.Status, result.Error, "right-click program executable picker");
        if (result.Status == UiDialogStatus.Accepted)
        {
            selectedAction.SetExecutablePathFromPicker(result.FileName);
        }
    }

    private static string PathToDirectoryOrSelf(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return path;
        }

        string directory = Path.GetDirectoryName(path);
        return string.IsNullOrWhiteSpace(directory) ? path : directory;
    }

    private static string FirstNonEmpty(params string[] values)
    {
        return values?.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;
    }

    private static string FirstNonEmptyOrDirectoryOfSecond(string first, string second)
    {
        if (!string.IsNullOrWhiteSpace(first))
        {
            return first;
        }
        return string.IsNullOrWhiteSpace(second) ? string.Empty : Path.GetDirectoryName(second) ?? string.Empty;
    }

    /// <summary>実radio入力のモード反映を設定担当の単一操作として追跡します。</summary>
    internal Task HandleOperationModeSelectionAsync(bool value, bool reportFailure = false)
    {
        SettingsDialogViewModel settings = GetSettingDialogViewModel();
        if (!settings.IsEnvironmentSelectionEnabled) { settings.RestoreOperationModeSelection(); return Task.CompletedTask; }
        return RunViewOperationAsync(() => settings.SelectOperationModeCoreAsync(value), reportFailure, requiresPresentation: true);
    }

    /// <summary>LR2 root選択の標準組を解決し、その明示入力だけを自動反映します。</summary>
    internal async Task HandleBrowseLr2RootPathAsync(bool reportFailure = false)
    {
        SettingsDialogViewModel settings = GetSettingDialogViewModel();
        if (!GetSettingDialogViewModel().IsSettingsOperationAvailable || !settings.IsEnvironmentSelectionEnabled) { return; }
        await RunViewOperationAsync(async () =>
        {
            UiFolderPickerResult result = await dialogService.PickFolderAsync(new UiFolderPickerRequest(null, settings.LR2RootPath, false, this));
            ThrowIfPickerFailed(result.Status, result.Error, "LR2 root folder picker");
            if (result.Status != UiDialogStatus.Accepted) { return; }
            await settings.SelectLr2RootCoreAsync(result.FolderPath);
        }, reportFailure, requiresPresentation: true);
    }

    /// <summary>LR2 の song.db を個別指定する前に注意を確認し、受理された場合だけファイル選択を開きます。</summary>
    internal Task HandleBrowseLr2SongDbPathAsync(bool reportFailure = false)
    {
        SettingsDialogViewModel settingDialogViewModel = GetSettingDialogViewModel();
        return HandleBrowseLr2IndividualFilePathAsync(
            settingDialogViewModel,
            nameof(settingDialogViewModel.LR2SongDBPath),
            string.Format(BeMusicSeeker.Properties.Resources.Open_file_title_format, "song.db"),
            "song.db",
            "song.db (*.db)|*.db|" + BeMusicSeeker.Properties.Resources.All_file_exts,
            settingDialogViewModel.LR2SongDBPath,
            "LR2 song database picker", reportFailure);
    }

    /// <summary>LR2 の config.xml / config.xmh を個別指定する前に注意を確認し、受理された場合だけファイル選択を開きます。</summary>
    internal Task HandleBrowseLr2ConfigPathAsync(bool reportFailure = false)
    {
        SettingsDialogViewModel settingDialogViewModel = GetSettingDialogViewModel();
        return HandleBrowseLr2IndividualFilePathAsync(
            settingDialogViewModel,
            nameof(settingDialogViewModel.LR2ConfigXmlPath),
            string.Format(BeMusicSeeker.Properties.Resources.Open_file_title_format, "config.xml"),
            "config.xml",
            "|config.xm?|" + BeMusicSeeker.Properties.Resources.All_file_exts,
            settingDialogViewModel.LR2ConfigXmlPath,
            "LR2 configuration picker", reportFailure);
    }

    private async Task HandleBrowseLr2IndividualFilePathAsync(
        SettingsDialogViewModel settingDialogViewModel,
        string propertyName,
        string title,
        string fileName,
        string filter,
        string currentPath,
        string routeName, bool reportFailure)
    {
        if (!GetSettingDialogViewModel().IsSettingsOperationAvailable || !settingDialogViewModel.IsEnvironmentSelectionEnabled) { return; }
        await RunViewOperationAsync(async () =>
        {
            UiDialogResult confirmation = await dialogService.ConfirmAsync(new UiConfirmationRequest(
                BeMusicSeeker.Properties.Resources.Settings_lr2_individual_path_warning,
                BeMusicSeeker.Properties.Resources.Warning,
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning,
                MessageBoxResult.Cancel,
                owner: this));
            ThrowIfDialogFailed(confirmation, routeName + " confirmation");
            if (!confirmation.IsAccepted)
            {
                return;
            }

            UiFilePickerResult result = await dialogService.PickFileAsync(new UiFilePickerRequest(
                title,
                fileName,
                PathToDirectoryOrSelf(currentPath),
                filter,
                defaultExtension: null,
                multiselect: false,
                ensureFileExists: true,
                ensurePathExists: true,
                owner: this));
            ThrowIfPickerFailed(result.Status, result.Error, routeName);
            if (result.Status == UiDialogStatus.Accepted)
            {
                await settingDialogViewModel.SelectLr2DetailPathCoreAsync(propertyName, result.FileName);
            }
        }, reportFailure, routeName);

    }

    /// <summary>未処理の設定操作失敗を元原因・経路付きで診断し、所有画面への結果通知を一回だけ試みます。通知・診断先の失敗は局所で終えます。</summary>
    internal async Task HandleSettingsRouteFailureAsync(Exception exception, string routeName)
        => await HandleSettingsRouteFailureAsync(exception, routeName, dialogService, Owner ?? this);

    private static async Task HandleSettingsRouteFailureAsync(Exception exception, string routeName, IUiDialogService dialogs, Window owner)
    {
        ArgumentNullException.ThrowIfNull(exception);
        string effectiveRouteName = string.IsNullOrWhiteSpace(routeName) ? "settings dialog route" : routeName;
        TryLogSettingsRouteFailure(exception, effectiveRouteName);
        await ShowSettingsMessageBestEffortAsync(dialogs, new UiMessageRequest(
            BeMusicSeeker.Properties.Resources.Msg_error_unexpected,
            BeMusicSeeker.Properties.Resources.Error,
            MessageBoxButton.OK,
            MessageBoxImage.Hand,
            MessageBoxResult.OK,
            owner: owner), effectiveRouteName + " failure notification");
    }

    private async Task ShowSettingsMessageBestEffortAsync(UiMessageRequest request, string routeName)
        => await ShowSettingsMessageBestEffortAsync(dialogService, request, routeName);

    private static async Task ShowSettingsMessageBestEffortAsync(IUiDialogService dialogs, UiMessageRequest request, string routeName)
    {
        try
        {
            UiDialogResult notification = await dialogs.ShowMessageAsync(request);
            if (notification == null || notification.Status is not (UiDialogStatus.Accepted
                or UiDialogStatus.CancelledByUser or UiDialogStatus.ClosedByUser))
            {
                TryLogSettingsRouteFailure(notification?.Exception,
                    routeName + " was not shown: " + (notification?.Status.ToString() ?? "no result"));
            }
        }
        catch (Exception exception)
        {
            TryLogSettingsRouteFailure(exception, routeName);
        }
    }

    private static void TryLogSettingsRouteFailure(Exception exception, string routeName)
    {
        try
        {
            Ribbit.Logging.NLogWrapper.GetLogger(typeof(SettingsWindow)).Error(exception, routeName + " failed");
        }
        catch
        {
            // 診断の失敗を再通知せず、元の操作結果と画面の終端を保ちます。
        }
    }

    /// <summary>Shows release notes through the injected modal dialog boundary without changing the settings draft.</summary>
    /// <returns>A task that completes when the owned release-notes window closes.</returns>
    internal async Task HandleShowReleaseNotesAsync()
    {
        SettingsDialogViewModel settingDialogViewModel = GetSettingDialogViewModel();
        UiWindowDialogResult<object> result = await dialogService.ShowWindowAsync(
            new UiWindowDialogRequest<ReleaseNotesWindow, object>(
                () => new ReleaseNotesWindow(dialogService) { DataContext = settingDialogViewModel },
                _ => null,
                this));
        ThrowIfWindowDialogFailed(result.Status, result.Error, "Release notes dialog");
    }

    /// <summary>beatorajaのroot選択と成立した局所組の必要処理を設定担当の単一操作として待ちます。</summary>
    internal async Task HandleBrowseBeatorajaRootPathAsync(bool reportFailure = false)
    {
        SettingsDialogViewModel settings = GetSettingDialogViewModel();
        if (!GetSettingDialogViewModel().IsSettingsOperationAvailable || !settings.IsBeatorajaSelectionEnabled) { return; }
        await RunViewOperationAsync(async () =>
        {
            UiFolderPickerResult result = await dialogService.PickFolderAsync(new UiFolderPickerRequest(null, settings.BeatorajaRootPath, false, this));
            ThrowIfPickerFailed(result.Status, result.Error, "beatoraja root folder picker");
            if (result.Status != UiDialogStatus.Accepted) { return; }
            await settings.CommitBeatorajaRootSettingsCoreAsync(result.FolderPath);
        }, reportFailure);
    }

    /// <summary>確定rootの実取込みを追跡し、実受付後だけroot候補を戻します。通常Close後も同じ設定操作として終端を待ちます。</summary>
    internal async Task HandleImportBeatorajaTableUrls(bool reportFailure = false)
    {
        if (!GetSettingDialogViewModel().IsSettingsOperationAvailable) { return; }
        SettingsDialogViewModel settings = GetSettingDialogViewModel();
        PlaylistWorkspaceViewModel workspace = PlaylistWorkspace
            ?? throw new InvalidOperationException("Playlist workspace is unavailable.");
        await RunViewOperationAsync(() => workspace.StartBeatorajaTableUrlImport(settings.ConfirmedBeatorajaRootPath,
            () => settings.DiscardConflictingCandidates(SettingsDialogViewModel.ConflictingCandidates.BeatorajaRoot),
            settings.BuildAuxiliaryOperationConfirmation(BeMusicSeeker.Properties.Resources.Confirm_import_beatoraja_table_urls,
                SettingsDialogViewModel.ConflictingCandidates.BeatorajaRoot)), reportFailure);
    }

    /// <summary>Owns the stage image picker route for the Appearance page.</summary>
    internal void HandleBrowseStagefilePath()
    {
        SettingsDialogViewModel settingDialogViewModel = GetSettingDialogViewModel();
        PickFileForSetting(
            nameof(settingDialogViewModel.StagefilePath),
            BeMusicSeeker.Properties.Resources.Open_image,
            null,
            "Image file|*.bmp;*.gif;*.jpg;*.jpeg;*.png;*.tif;*.tiff|BMP file (*.bmp)|*.bmp|GIF file (*.gif)|*.gif|JPEG file (*.jpg;*.jpeg)|*.jpg;*.jpeg|PNG file (*.png)|*.png|TIFF file (*.tif;*.tiff)|*.tif;*.tiff",
            PathToDirectoryOrSelf(settingDialogViewModel.StagefilePath));
    }

    /// <summary>再生ページで別窓プレイヤーの実行ファイルを選び、直接入力と同じ候補へ反映します。</summary>
    internal void HandleBrowseExternalPlaybackExecutable(string propertyName)
    {
        SettingsDialogViewModel settings = GetSettingDialogViewModel();
        string path = propertyName switch
        {
            nameof(SettingsDialogViewModel.MbmplayExecutablePath) => settings.MbmplayExecutablePath,
            nameof(SettingsDialogViewModel.CustomPlaybackExecutablePath) => settings.CustomPlaybackExecutablePath,
            _ => throw new ArgumentOutOfRangeException(nameof(propertyName))
        };
        PickFileForSetting(propertyName, BeMusicSeeker.Properties.Resources.RightClick_executable_picker_title, null,
            BeMusicSeeker.Properties.Resources.RightClick_executable_filter, PathToDirectoryOrSelf(path));
    }

    /// <summary>Owns the uBMplay executable picker route for the Playback page.</summary>
    internal void HandleBrowseUbmplayPath()
    {
        SettingsDialogViewModel settingDialogViewModel = GetSettingDialogViewModel();
        PickFileForSetting(
            nameof(settingDialogViewModel.uBMplayPath),
            string.Format(BeMusicSeeker.Properties.Resources.Open_file_title_format, "uBMplay.exe"),
            "uBMplay.exe",
            "|uBMplay.exe|" + BeMusicSeeker.Properties.Resources.All_file_exts,
            PathToDirectoryOrSelf(settingDialogViewModel.uBMplayPath));
    }

    /// <summary>Owns the BMIIDXView executable picker route for the Playback page.</summary>
    internal void HandleBrowseBmIdxViewPath()
    {
        SettingsDialogViewModel settingDialogViewModel = GetSettingDialogViewModel();
        PickFileForSetting(
            nameof(settingDialogViewModel.BMIIDXViewPath),
            string.Format(BeMusicSeeker.Properties.Resources.Open_file_title_format, "BMIIDXView2015.exe"),
            "BMIIDXView2015.exe",
            "|BMIIDXView2015*.exe|" + BeMusicSeeker.Properties.Resources.All_file_exts,
            PathToDirectoryOrSelf(settingDialogViewModel.BMIIDXViewPath));
    }

    /// <summary>Owns the encoder directory picker route for the Recording page.</summary>
    internal void HandleBrowseEncoderExecutableDirectory()
    {
        PickDirectoryForSetting(nameof(SettingsDialogViewModel.EncoderExeDir), null, BeMusicSeeker.Properties.Resources.Record_setting_encoder_dir_dialog);
    }

    /// <summary>詳細設定ページの一時フォルダ選択を所有します。承認でだけ入力と同じ検査を経て保存し、取消では変えません。</summary>
    internal void HandleBrowseTempDirectory()
    {
        PickDirectoryForSetting(nameof(SettingsDialogViewModel.TempDirectoryPath),
            GetSettingDialogViewModel().TempDirectoryPath, BeMusicSeeker.Properties.Resources.TempDirectory_path_dialog);
    }

    /// <summary>通常出力先の実選択と既存確認・保存・移行の終端を所有します。</summary>
    internal Task HandleBrowseLr2CustomFolderOutputDirectory(bool reportFailure = false)
        => SelectOutputDirectoryAsync(nameof(SettingsDialogViewModel.LR2CustomFolderOutputDir), "normal", reportFailure);

    /// <summary>ROOT出力先の実選択と既存確認・保存・移行の終端を所有します。</summary>
    internal Task HandleBrowseLr2CustomFolderAsRootOutputDirectory(bool reportFailure = false)
        => SelectOutputDirectoryAsync(nameof(SettingsDialogViewModel.LR2CustomFolderAsRootOutputDir), "root", reportFailure);

    private async Task SelectOutputDirectoryAsync(string property, string section, bool reportFailure)
    {
        SettingsDialogViewModel settings = GetSettingDialogViewModel();
        // 確定済みのLR2設定を解決できない間は、フォルダ選択を開く前に止めます。確定処理側の拒否は保存直前の最終判定として残ります。
        if (!GetSettingDialogViewModel().IsSettingsOperationAvailable || !settings.AreOutputBasesEditable) { return; }
        string previous = section == "normal" ? settings.LR2CustomFolderOutputDir : settings.LR2CustomFolderAsRootOutputDir;
        string initial = section == "normal" ? FirstNonEmpty(previous, settings.LR2RootPath)
            : FirstNonEmptyOrDirectoryOfSecond(previous, settings.LR2CustomFolderOutputDir);
        await RunViewOperationAsync(async () =>
        {
            UiFolderPickerResult result = await dialogService.PickFolderAsync(new UiFolderPickerRequest(null, initial, false, this));
            ThrowIfPickerFailed(result.Status, result.Error, property + " folder picker");
            if (result.Status != UiDialogStatus.Accepted) { return; }
            settings.SetRootFolderPathFromPicker(property, result.FolderPath);
            string candidate = section == "normal" ? settings.LR2CustomFolderOutputDir : settings.LR2CustomFolderAsRootOutputDir;
            // 無効選択で保持した以前の候補から保存しません。同値の明示選択は再保存します。
            if (!string.Equals(candidate, result.FolderPath, StringComparison.Ordinal)) { return; }
            await settings.CommitOutputSettingsCoreAsync(section);
        }, reportFailure);
    }

    /// <summary>
    /// インストールページのボタンから、一般ページのBMSディレクトリ欄を表示範囲へ入れます。
    /// 欄が有効ならフォーカスも移し、無効でフォーカスできない場合は表示範囲へ入れるだけにします。
    /// </summary>
    internal void ShowBmsDirectoryEditor() => ShowDeficiencyField(SettingsCategory.General, SettingsDeficiencyField.BmsDirectories);

    /// <summary>プレイリストページの案内から、一般ページのLR2環境の欄を表示範囲へ入れてフォーカスを移します。</summary>
    internal void ShowLr2EnvironmentField() => ShowDeficiencyField(SettingsCategory.General, SettingsDeficiencyField.Lr2Environment);

    /// <summary>
    /// LR2バックアップの有効化チェックを出力先との組で保存します。外すと無効化だけを保存し、有効な出力先がなければ続けてフォルダ選択を開きます。
    /// 選択の取消・閉鎖・失敗では保存せず、チェックを外した表示へ戻します。
    /// </summary>
    /// <param name="enabled">チェック後の状態。現在の有効化候補と同じなら何もしません。</param>
    /// <param name="reportFailure">選択の失敗を設定操作の失敗経路で通知する場合はtrue。</param>
    internal Task HandleLr2BackupEnabledChangedAsync(bool enabled, bool reportFailure = false)
    {
        SettingsDialogViewModel settings = GetSettingDialogViewModel();
        // 候補と同じ状態の要求は、確定値・候補へ揃えた表示の更新なので何もしません。
        if (settings.IsLR2BackupEnabled == enabled) { return Task.CompletedTask; }
        if (!enabled || !settings.RequiresLr2BackupOutputSelection) { settings.IsLR2BackupEnabled = enabled; return Task.CompletedTask; }
        if (!settings.IsSettingsOperationAvailable) { settings.CancelLr2BackupCandidate(); return Task.CompletedTask; }
        return PickLr2BackupOutputAsync(settings, requestEnable: true, reportFailure);
    }

    /// <summary>チェックの前後によらずLR2バックアップの出力先を選び、保存済みの有効化と組で保存します。</summary>
    /// <param name="reportFailure">選択の失敗を設定操作の失敗経路で通知する場合はtrue。</param>
    internal Task HandleBrowseLr2BackupPathAsync(bool reportFailure = false)
    {
        SettingsDialogViewModel settings = GetSettingDialogViewModel();
        return !settings.IsSettingsOperationAvailable ? Task.CompletedTask : PickLr2BackupOutputAsync(settings, requestEnable: false, reportFailure);
    }

    private Task PickLr2BackupOutputAsync(SettingsDialogViewModel settings, bool requestEnable, bool reportFailure)
    {
        return RunViewOperationAsync(async () =>
        {
            bool saved = false;
            if (requestEnable) { settings.MarkLr2BackupEnabledCandidate(); }
            try
            {
                UiFolderPickerResult result = await dialogService.PickFolderAsync(new UiFolderPickerRequest(
                    null, settings.LR2BackupPath, multiselect: false, owner: this));
                if (result == null) { throw new InvalidOperationException("LR2 backup folder picker returned no result."); }
                ThrowIfPickerFailed(result.Status, result.Error, "LR2 backup folder picker");
                if (result.Status != UiDialogStatus.Accepted) { return; }
                saved = settings.SelectLr2BackupOutput(result.FolderPath, requestEnable);
            }
            finally
            {
                if (!saved) { settings.CancelLr2BackupCandidate(); }
            }
        }, reportFailure, "LR2 backup folder picker");
    }

    private void deficiencyGuidanceItemClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SettingsDeficiency deficiency) { ShowDeficiencyField(deficiency); }
    }

    /// <summary>
    /// 案内の行の対象ページへ移り、対象の欄を表示範囲へ入れて最初のフォーカス可能な要素へフォーカスを移します。
    /// 折り畳み欄の中なら展開し、対象が無効でフォーカスできない場合はスクロールだけを行います。
    /// </summary>
    /// <param name="deficiency">案内の行の不備。</param>
    internal void ShowDeficiencyField(SettingsDeficiency deficiency)
    {
        ArgumentNullException.ThrowIfNull(deficiency);
        ShowDeficiencyField(deficiency.Category, deficiency.Field);
    }

    private void ShowDeficiencyField(SettingsCategory category, SettingsDeficiencyField field)
    {
        settingsNavigation.SelectedIndex = (int)category;
        UserControl page = GetOrCreateCategoryPage(category);
        FrameworkElement target = FindDeficiencyTarget(page, field.ToString());
        if (target == null) { return; }
        for (DependencyObject current = target; current != null; current = LogicalTreeHelper.GetParent(current) ?? (current is Visual ? VisualTreeHelper.GetParent(current) : null))
        {
            if (current is Expander expander) { expander.IsExpanded = true; }
        }
        // 新しいページの生成・展開を同期で配置してから範囲とフォーカスを決め、遅延予約に依存しません。
        UpdateLayout();
        target.BringIntoView();
        UpdateLayout();
        if (FindFirstFocusable(target) is UIElement focusTarget)
        {
            FocusManager.SetFocusedElement(FocusManager.GetFocusScope(focusTarget), focusTarget);
            focusTarget.Focus();
        }
    }

    private static FrameworkElement FindDeficiencyTarget(DependencyObject root, string field)
    {
        var pending = new Stack<DependencyObject>();
        var visited = new HashSet<DependencyObject>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            DependencyObject current = pending.Pop();
            if (!visited.Add(current)) { continue; }
            if (current is FrameworkElement element && string.Equals(SettingsDeficiencyTarget.GetField(element), field, StringComparison.Ordinal)) { return element; }
            foreach (object child in LogicalTreeHelper.GetChildren(current))
            {
                if (child is DependencyObject dependencyObject) { pending.Push(dependencyObject); }
            }
        }
        return null;
    }

    private static UIElement FindFirstFocusable(DependencyObject root)
    {
        if (root is UIElement element && element.Focusable && element.IsEnabled && element.IsVisible && KeyboardNavigation.GetIsTabStop(element)
            && root is not ScrollViewer)
        { return element; }
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            if (FindFirstFocusable(VisualTreeHelper.GetChild(root, index)) is UIElement found) { return found; }
        }
        return null;
    }

    private static void LogSettingsDialogPerformance(string action, Stopwatch stopwatch, string detail = null)
    {
        try
        {
            stopwatch?.Stop();
            Ribbit.Logging.NLogWrapper.FileLogger?.Info(
                (action ?? "settings_dialog")
                + " elapsedMs=" + (stopwatch?.ElapsedMilliseconds ?? 0L)
                + (string.IsNullOrWhiteSpace(detail) ? string.Empty : " " + detail));
        }
        catch
        {
        }
    }

    /// <summary>手動同期の実受付後にだけ閉鎖し、設定担当と既存ownerで実処理の終端まで追跡します。</summary>
    /// <returns>受理済み同期の実処理・後片付け・担当通知の終端を表すTask。</returns>
    internal async Task HandleLr2SongDbSyncDataResyncAsync(bool reportFailure = false)
    {
        SettingsDialogViewModel settingDialogViewModel = GetSettingDialogViewModel();
        if (!settingDialogViewModel.IsSettingsOperationAvailable) { return; }
        if (!settingDialogViewModel.CanRequestLr2SongDbSyncDataResync)
        {
            if (settingDialogViewModel.IsLr2SongDbSyncDataResyncBlockedByLibraryOperation)
            {
                // 適用が拒否された理由を利用者へ伝える通知なので、表示できなかった場合は呼び出し元へ失敗として返します。
                string warningCaption = BeMusicSeeker.Properties.Resources.Warning;
                UiDialogResult notification = await dialogService.ShowMessageAsync(new UiMessageRequest(
                    BeMusicSeeker.Properties.Resources.Msg_settings_apply_blocked_during_initialization,
                    warningCaption, MessageBoxButton.OK, MessageBoxImage.Exclamation,
                    owner: Window.GetWindow(this)));
                UiDialogRoute.ThrowIfNotShown(notification, warningCaption);
            }
            return;
        }
        Window owner = Owner ?? throw new InvalidOperationException("Settings window owner is unavailable.");
        await RunViewOperationAsync(async () =>
        {
            UiDialogResult confirmation = await dialogService.ConfirmAsync(new UiConfirmationRequest(
                settingDialogViewModel.BuildAuxiliaryOperationConfirmation(
                    BeMusicSeeker.Properties.Resources.Msg_confirm_lr2_song_db_sync_data_resync,
                    SettingsDialogViewModel.ConflictingCandidates.Lr2Details | SettingsDialogViewModel.ConflictingCandidates.Lr2Mode),
                BeMusicSeeker.Properties.Resources.Confirm, MessageBoxButton.OKCancel, MessageBoxImage.Question,
                MessageBoxResult.Cancel, owner: this));
            ThrowIfDialogFailed(confirmation, "LR2 manual resync confirmation");
            if (!confirmation.IsAccepted) { return; }
            try
            {
                await settingDialogViewModel.RequestLr2SongDbSyncCoreAsync(CloseForManualResync);
            }
            catch (Exception ex)
            {
                TryLogSettingsRouteFailure(ex, "LR2 manual resync");
                await ShowSettingsMessageBestEffortAsync(new UiMessageRequest(
                    BeMusicSeeker.Properties.Resources.Msg_error_unexpected,
                    BeMusicSeeker.Properties.Resources.Error,
                    MessageBoxButton.OK, MessageBoxImage.Hand, MessageBoxResult.OK,
                    owner: owner), "LR2 manual resync failure notification");
            }
        }, reportFailure);
    }

    /// <summary>画面の操作gate内で実バックアップと一回の結果通知を待ちます。処理済みの失敗を表示のために再送出しません。</summary>
    /// <returns>書込み・後片付け・通知、またはpicker取消の終端を表すTask。</returns>
    internal async Task HandlePlaylistBackupAsync(bool reportFailure = false)
    {
        PlaylistWorkspaceViewModel playlistWorkspace = PlaylistWorkspace
            ?? throw new InvalidOperationException("Playlist workspace is unavailable.");
        if (playlistWorkspace.PlaylistTreeTables == null)
        {
            return;
        }
        await RunViewOperationAsync(async () =>
        {
            UiSaveFilePickerResult result = await dialogService.PickSaveFileAsync(new UiSaveFilePickerRequest(
                BeMusicSeeker.Properties.Resources.Save_PlaylistBackup,
                "BeMusicSeeker_backup.sql",
                ".sql",
                BeMusicSeeker.Properties.Resources.Sql_file_exts,
                addExtension: true,
                Window.GetWindow(this)));
            ThrowIfPickerFailed(result.Status, result.Error, "Playlist backup save picker");
            if (result.Status == UiDialogStatus.Accepted)
            {
                await playlistWorkspace.BackupPlaylistAsync(result.FileName);
            }
        }, reportFailure);
    }

    /// <summary>履歴schemaの導入・修復を設定担当の単一受付へ渡します。</summary>
    /// <returns>履歴schemaの実処理・必要公開・担当通知の終端を表すTask。</returns>
    internal async Task HandleInstallOrRepairLr2PlayHistorySchemaAsync(bool reportFailure = false)
    {
        if (base.DataContext is not SettingsDialogViewModel settingDialogViewModel)
        {
            return;
        }
        await RunViewOperationAsync(settingDialogViewModel.InstallOrRepairLr2PlayHistorySchemaCoreAsync, reportFailure);
    }

    /// <summary>履歴schemaの撤去を設定担当の単一受付へ渡します。</summary>
    /// <returns>履歴schemaの実処理・必要公開・担当通知の終端を表すTask。</returns>
    internal async Task HandleUninstallLr2PlayHistorySchemaAsync(bool reportFailure = false)
    {
        if (base.DataContext is not SettingsDialogViewModel settingDialogViewModel)
        {
            return;
        }
        await RunViewOperationAsync(settingDialogViewModel.UninstallLr2PlayHistorySchemaCoreAsync, reportFailure);
    }

    /// <summary>一時ファイルの手動削除を設定担当の単一受付へ渡します。</summary>
    /// <returns>確認・削除・結果の案内の終端を表すTask。</returns>
    internal async Task HandleCleanUpTemporaryFilesAsync(bool reportFailure = false)
    {
        if (base.DataContext is not SettingsDialogViewModel settingDialogViewModel)
        {
            return;
        }
        await RunViewOperationAsync(settingDialogViewModel.CleanUpTemporaryFilesCoreAsync, reportFailure);
    }

    /// <summary>実復元と必要公開・出力が完了した場合だけshellの終了へ渡します。拒否・失敗では閉じず、任意通知の失敗は終了を妨げません。</summary>
    /// <returns>操作gate、復元、通知、必要な閉鎖の終端までを追跡するTask。</returns>
    internal async Task HandlePlaylistRestoreAsync(bool reportFailure = false)
    {
        PlaylistWorkspaceViewModel playlistWorkspace = PlaylistWorkspace
            ?? throw new InvalidOperationException("Playlist workspace is unavailable.");
        if (playlistWorkspace.PlaylistTreeTables == null)
        {
            return;
        }
        SettingsDialogViewModel settings = GetSettingDialogViewModel();
        await RunViewOperationAsync(async () =>
        {
            UiDialogResult confirmation = await dialogService.ConfirmAsync(new UiConfirmationRequest(
                settings.BuildExitOperationConfirmation(BeMusicSeeker.Properties.Resources.Confirm_RestorePlaylistBackup),
                BeMusicSeeker.Properties.Resources.Confirm,
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question,
                MessageBoxResult.Cancel,
                owner: Window.GetWindow(this)));
            ThrowIfDialogFailed(confirmation, "Playlist backup restore confirmation");
            if (!confirmation.IsAccepted)
            {
                return;
            }
            UiFilePickerResult result = await dialogService.PickFileAsync(new UiFilePickerRequest(
                BeMusicSeeker.Properties.Resources.Open_PlaylistBackup,
                "BeMusicSeeker_backup.sql",
                filter: BeMusicSeeker.Properties.Resources.Sql_file_exts,
                defaultExtension: ".sql",
                owner: Window.GetWindow(this)));
            ThrowIfPickerFailed(result.Status, result.Error, "Playlist backup restore picker");
            if (result.Status == UiDialogStatus.Accepted)
            {
                if (!await playlistWorkspace.RestorePlaylistBackupAsync(result.FileName))
                {
                    return;
                }
                await ShowSettingsMessageBestEffortAsync(new UiMessageRequest(
                    BeMusicSeeker.Properties.Resources.Msg_ApplicationWillExit,
                    BeMusicSeeker.Properties.Resources.Confirm,
                    MessageBoxButton.OK,
                    MessageBoxImage.Question,
                    MessageBoxResult.OK,
                    owner: Owner ?? this), "playlist restore shutdown notification");
                // 必要公開・出力が成功した場合だけshellへ渡します。任意の案内失敗では終了を止めません。
                applicationExitTerminal(this);
            }
        }, reportFailure, requiresPresentation: true);
    }

    /// <summary>確認済み撤去をShellの通常終了へ渡す窓口。終了全体は待たず、要求受理までを返します。</summary>
    internal Func<ApplicationDataUninstallWorkflowOwner, string, Task<bool>> RequestApplicationDataUninstall { get; set; }

    /// <summary>設定操作の実Taskを保ったまま撤去終了の要求受理まで進めます。</summary>
    internal async Task HandleApplicationDataUninstallAsync(bool reportFailure = false)
    {
        if (base.DataContext is not SettingsDialogViewModel settingDialogViewModel)
        {
            return;
        }
        await RunViewOperationAsync(() => settingDialogViewModel.UninstallApplicationDataCoreAsync(
            RequestApplicationDataUninstall ?? throw new InvalidOperationException("Application data uninstall shutdown route is unavailable.")), reportFailure, requiresPresentation: true);
    }

    /// <summary>全般ページの複数BMS選択を、pickerより前から設定担当の単一操作として追跡します。</summary>
    /// <returns>選択・候補採用と担当通知の終端を表すTask。</returns>
    internal async Task HandleAddBmsSearchRootPathsAsync(bool reportFailure = false)
    {
        if (base.DataContext is not SettingsDialogViewModel settingDialogViewModel)
        {
            return;
        }
        if (!GetSettingDialogViewModel().IsSettingsOperationAvailable || !settingDialogViewModel.IsBmsSearchRootEditorEnabled) { return; }
        await RunViewOperationAsync(async () =>
        {
            UiFolderPickerResult result = await dialogService.PickFolderAsync(new UiFolderPickerRequest(
                BeMusicSeeker.Properties.Resources.Add_BMSDirectory,
                settingDialogViewModel.SelectedBmsSearchRootPath,
                multiselect: true,
                Window.GetWindow(this)));
            if (result == null)
            {
                throw new InvalidOperationException("BMS search root folder picker returned no result.");
            }
            ThrowIfPickerFailed(result.Status, result.Error, "BMS search root folder picker");
            if (result.Status == UiDialogStatus.Accepted)
            {
                await settingDialogViewModel.AddBmsSearchRootPathsCoreAsync(result.FolderPaths);
            }
        }, reportFailure);

    }

    /// <summary>D&amp;DのBMS候補編集を確認から採用まで設定担当の同じTaskとして所有します。</summary>
    internal Task HandleDroppedBmsSearchRootPathsAsync(IEnumerable<string> paths, bool reportFailure = false)
    {
        SettingsDialogViewModel settings = GetSettingDialogViewModel();
        string[] requested = paths.ToArray();
        return !settings.IsSettingsOperationAvailable ? Task.CompletedTask : RunViewOperationAsync(() => settings.AddBmsSearchRootPathsCoreAsync(requested), reportFailure);
    }

    /// <summary>選択中のBMS候補を、競合候補確認と採用時再検査後に削除します。</summary>
    internal Task HandleRemoveBmsSearchRootPathAsync(bool reportFailure = false)
    {
        SettingsDialogViewModel settings = GetSettingDialogViewModel();
        string selected = settings.SelectedBmsSearchRootPath;
        return !settings.IsSettingsOperationAvailable ? Task.CompletedTask : RunViewOperationAsync(() => settings.RemoveBmsSearchRootPathCoreAsync(selected), reportFailure);
    }

    /// <summary>サウンドセットディレクトリの複数選択と保存を、pickerより前から設定担当の単一操作として追跡します。</summary>
    internal Task HandleAddSoundSetDirectoriesAsync(bool reportFailure = false)
    {
        SettingsDialogViewModel settings = GetSettingDialogViewModel();
        if (!settings.IsSettingsOperationAvailable) { return Task.CompletedTask; }
        return RunViewOperationAsync(async () =>
        {
            UiFolderPickerResult result = await dialogService.PickFolderAsync(new UiFolderPickerRequest(
                BeMusicSeeker.Properties.Resources.Settings_sound_set_directories,
                settings.SelectedSoundSetDirectory ?? settings.BMSInstallDir,
                multiselect: true,
                Window.GetWindow(this)));
            ThrowIfPickerFailed(result.Status, result.Error, "Sound set directory picker");
            if (result.Status == UiDialogStatus.Accepted) { await settings.AddSoundSetDirectoriesCoreAsync(result.FolderPaths); }
        }, reportFailure);
    }

    /// <summary>ドロップしたフォルダを、選択と同じ検査と保存でサウンドセットディレクトリへ登録します。</summary>
    internal Task HandleDroppedSoundSetDirectoriesAsync(IEnumerable<string> paths, bool reportFailure = false)
    {
        SettingsDialogViewModel settings = GetSettingDialogViewModel();
        string[] requested = paths.ToArray();
        return !settings.IsSettingsOperationAvailable ? Task.CompletedTask : RunViewOperationAsync(() => settings.AddSoundSetDirectoriesCoreAsync(requested), reportFailure);
    }

    /// <summary>選択中のサウンドセットディレクトリの登録を解除して保存します。</summary>
    internal Task HandleRemoveSoundSetDirectoryAsync(bool reportFailure = false)
    {
        SettingsDialogViewModel settings = GetSettingDialogViewModel();
        string selected = settings.SelectedSoundSetDirectory;
        return !settings.IsSettingsOperationAvailable ? Task.CompletedTask : RunViewOperationAsync(() => settings.RemoveSoundSetDirectoryCoreAsync(selected), reportFailure);
    }

    /// <summary>独立導入先の実選択を確認から項目保存まで設定担当で追跡します。</summary>
    internal Task HandleSelectBmsInstallDirectoryAsync(string path, bool reportFailure = false)
    {
        SettingsDialogViewModel settings = GetSettingDialogViewModel();
        if (settings.RequiresBmsInstallDirectoryConfirmation && settings.IsSettingsOperationAvailable)
        { return RunViewOperationAsync(() => settings.SelectBmsInstallDirectoryCoreAsync(path), reportFailure); }
        return settings.SelectBmsInstallDirectoryAsync(path);
    }

    /// <summary>追加出力先の実選択と必要な登録変更だけを確定し、終端を所有します。</summary>
    internal async Task HandleAddCustomFolderAdditionalOutputBase(bool reportFailure = false)
    {
        SettingsDialogViewModel settings = GetSettingDialogViewModel();
        if (!GetSettingDialogViewModel().IsSettingsOperationAvailable || !settings.AreOutputBasesEditable) { return; }
        await RunViewOperationAsync(async () =>
        {
            UiFolderPickerResult result = await dialogService.PickFolderAsync(new UiFolderPickerRequest(
                BeMusicSeeker.Properties.Resources.Playlist_output_additional,
                settings.SelectedCustomFolderAdditionalOutputBaseDir ?? settings.LR2CustomFolderOutputDir, true, this));
            ThrowIfPickerFailed(result.Status, result.Error, "Custom folder additional output base picker");
            if (result.Status != UiDialogStatus.Accepted) { return; }
            if (!settings.AddCustomFolderAdditionalOutputBaseDirs(result.FolderPaths)) { return; }
            await settings.CommitOutputSettingsCoreAsync("additional");
        }, reportFailure);
    }

    /// <summary>追加先の削除・改名操作とその登録変更の実Taskを追跡します。</summary>
    internal async Task ConfirmAdditionalOutputOperationAsync(bool rename, bool reportFailure = false)
    {
        SettingsDialogViewModel settings = GetSettingDialogViewModel();
        if (!GetSettingDialogViewModel().IsSettingsOperationAvailable || !settings.AreOutputBasesEditable) { return; }
        await RunViewOperationAsync(async () =>
        {
            string[] previous = settings.CustomFolderAdditionalOutputBaseDirList.ToArray();
            if (rename) { settings.RenameSelectedCustomFolderAdditionalOutputBaseDir(); }
            else { settings.RemoveSelectedCustomFolderAdditionalOutputBaseDir(); }
            if (previous.SequenceEqual(settings.CustomFolderAdditionalOutputBaseDirList, StringComparer.OrdinalIgnoreCase)) { return; }
            await settings.CommitOutputSettingsCoreAsync("additional");
        }, reportFailure);
    }

    /// <summary>Opens a new play-history display preset editor owned by this Window.</summary>
    internal void HandleAddPlayHistoryFolderDisplayPreset()
    {
        if (base.DataContext is SettingsDialogViewModel settingDialogViewModel)
        {
            ShowPlayHistoryFolderDisplayPresetEditDialog(settingDialogViewModel, null);
        }
    }

    /// <summary>Opens the selected play-history display preset editor owned by this Window.</summary>
    internal void HandleEditPlayHistoryFolderDisplayPreset()
    {
        if (base.DataContext is SettingsDialogViewModel settingDialogViewModel)
        {
            ShowPlayHistoryFolderDisplayPresetEditDialog(settingDialogViewModel, settingDialogViewModel.SelectedPlayHistoryFolderDisplayPreset);
        }
    }

    private void ShowPlayHistoryFolderDisplayPresetEditDialog(
        SettingsDialogViewModel settingDialogViewModel,
        PlayHistoryFolderDisplayPresetEditor preset)
    {
        if (settingDialogViewModel == null)
        {
            return;
        }
        UiWindowDialogResult<object> dialogResult = dialogService
            .ShowWindowAsync(new UiWindowDialogRequest<PlayHistoryFolderDisplayPresetEditDialog, object>(
                () => new PlayHistoryFolderDisplayPresetEditDialog(
                    settingDialogViewModel,
                    settingDialogViewModel.CreatePlayHistoryFolderDisplayPresetEditSession(preset),
                    dialogService),
                _ => null,
                Window.GetWindow(this)))
            .GetAwaiter()
            .GetResult();
        ThrowIfWindowDialogFailed(dialogResult.Status, dialogResult.Error, "Play history folder display preset edit dialog");
    }

}

/// <summary>
/// SettingsWindow の close が user cancellation、編集完了、別 workflow、shell shutdown のどこから要求されたかを表します。
/// </summary>
internal enum SettingsWindowCloseReason
{
    /// <summary>No close has been requested.</summary>
    None,

    /// <summary>利用者が確定済み値を保って閉じました。</summary>
    UserClose,

    /// <summary>The ViewModel requested a close outside a view-originated completion handler.</summary>
    Presentation,

    /// <summary>The window closed before starting manual LR2 resynchronization.</summary>
    ManualResync,

    /// <summary>The owner shell is performing terminal shutdown.</summary>
    OwnerShutdown
}
