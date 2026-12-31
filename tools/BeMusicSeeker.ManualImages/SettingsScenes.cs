using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Localization;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Update;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using BeMusicSeeker.Views.Settings;
using Ribbit.Media.Audio;
using static BeMusicSeeker.ManualImages.ManualCapture;

namespace BeMusicSeeker.ManualImages;

/// <summary>マニュアルの設定画面と起動時のダイアログを見本の設定値で表示します。</summary>
internal static partial class SettingsScenes
{
    private const string AudioDeviceId = "manual-speakers";
    private const string AudioDeviceName = "Speakers (USB Audio Device)";
    private const string TableListUrl = "https://example.org/bms/tables.json";

    /// <summary>初回、通常、不備、更新の画面をそれぞれ本番の表示要素から撮影します。</summary>
    internal static void Run(ManualCapture capture)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var cultures = new TestCultureCatalog(JsonLanguageCatalog.GetLanguagesSnapshot());
        Settings CreateSettings(string file)
        {
            Settings values = TestSettingsFactory.OpenSettings(workspace.GetPath(file));
            values.Lang = capture.Culture.Name;
            values.LangDisplayName = cultures.Cultures.First(entry => entry.Value == values.Lang).Key;
            values.OperationModeLR2DB = false;
            values.ScoreSource = ActiveScoreSource.Lr2;
            values.EnableBeatorajaBmtOutput = false;
            values.UseExternalPanelImage = false;
            values.TableListURL = new Uri(TableListUrl);
            return values;
        }

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            string songs = SharedDirectory(Environment.SpecialFolder.CommonMusic);
            Settings first = CreateSettings("initial.config");
            WithSettingsModel(first, cultures, workspace, (model, _) => CaptureInitial(capture, scope, model), initial: true);

            Settings normal = CreateSettings("normal.config");
            normal.StandaloneBmsRootPaths = songs;
            normal.BMSInstallDir = songs;
            normal.PlayerDriver = BassAudioMapping.ToBassDriver(AudioDriver.WasapiShared);
            normal.PlayerDevice = AudioDeviceId;
            normal.PlayerDeviceName = AudioDeviceName;
            normal.Encoder = EncoderType.WAVE;
            WithSettingsModel(normal, cultures, workspace, (model, shell) =>
                WithSettingsWindow(scope, model, shell, window => CaptureNormal(capture, window, model, songs)));

            Settings lr2 = CreateSettings("lr2.config");
            ConfigureLr2Settings(lr2, workspace, songs);
            WithSettingsModel(lr2, cultures, workspace, (model, shell) =>
                WithSettingsWindow(scope, model, shell, window => CaptureLr2(capture, window, model, lr2)));

            Settings incomplete = CreateSettings("guidance.config");
            incomplete.StandaloneBmsRootPaths = songs;
            incomplete.BMSInstallDir = string.Empty;
            incomplete.UseExternalPanelImage = true;
            incomplete.StagefilePath = string.Empty;
            WithSettingsModel(incomplete, cultures, workspace, (model, shell) =>
                WithSettingsWindow(scope, model, shell, window => CaptureGuidance(capture, window, model)));

            CaptureUpdate(capture, scope);
        });
    }

    private static void CaptureInitial(ManualCapture capture, TestWindowPresentationScope scope, SettingsDialogViewModel model)
    {
        var dialog = new InitialSetupLanguageDialog { DataContext = model };
        var host = new Window
        {
            Content = dialog,
            SizeToContent = SizeToContent.WidthAndHeight,
            ShowInTaskbar = false
        };
        scope.ShowAndWaitForContentRendered(host);
        try
        {
            Border surface = ((Grid)dialog.Content).Children.OfType<Border>().Single();
            Require(model.IsInitialEnvironment && model.Languages.Count > 1
                && Equals(VisualChildren<ComboBox>(surface).Single().SelectedItem, model.Language), "初回設定の言語欄");
            RequireText(surface, Resources.InitialSetupLanguageDialogTitle);
            RequireText(surface, Resources.Msg_init_settings);
            capture.Save("initial-setup", host);
        }
        finally
        {
            host.Close();
        }
    }

    private static void CaptureNormal(ManualCapture capture, SettingsWindow window, SettingsDialogViewModel model, string songs)
    {
        Require(!model.HasDeficiencies, SettingsDeficiency.FormatDiagnostic(model.Deficiencies));
        UserControl general = SelectPage(window, "General", Resources.General);
        Require(VisualChildren<ListBox>(general).Any(list => list.Items.Contains(songs)), "確定済みの見本 BMS ディレクトリ");
        SavePage(capture, window, general, "settings-general", Resources.Settings_environment, Resources.Standalone_BMSDirectories);

        UserControl integration = SelectPage(window, "PlayerIntegration", Resources.Player_integration);
        Require(Find<RadioButton>(integration, "lr2ScoreSourceRadioButton").IsChecked == true, "取得元に選択された LR2");
        SavePage(capture, window, integration, "settings-player-integration", Resources.Score_and_play_history_source,
            Resources.PlayerNameBmz, Resources.PlayerNameLr2, Resources.Lr2_song_db_sync_data_resync);
        double pageHeight = window.Height;
        window.Height = window.MinHeight;
        TestUiDispatcherHost.ProcessQueuedPresentation();
        ScrollPage(window, integration, Resources.PlayerNameBmz);
        TextBox dataFolder = VisualChildren<TextBox>(integration).Single(box => AutomationProperties.GetName(box) == Resources.Settings_bmz_data_directory);
        ComboBox profile = Find<ComboBox>(integration, "bmzProfileComboBox");
        Require(dataFolder.IsVisible && dataFolder.Text.Length == 0 && profile.IsVisible && profile.SelectedItem is null
            && Find<Button>(integration, "bmzBrowseDataDirectoryButton").IsEnabled, "BMZ Player の初回設定欄");
        SavePage(capture, window, integration, "settings-bmz-player", Resources.Settings_bmz_data_directory, Resources.Settings_bmz_profile);
        window.Height = pageHeight;

        UserControl appearance = SelectPage(window, "Appearance", Resources.Appearance);
        Require(Find<ComboBox>(appearance, "appearanceFontComboBox").SelectedItem is not null, "アプリのフォント選択値");
        SavePage(capture, window, appearance, "settings-appearance", Resources.Appearance_theme, Resources.Appearance_table);

        UserControl playback = SelectPage(window, "Playback", Resources.Playback);
        Require(Find<RadioButton>(playback, "radioButtonInternalPlayer").IsChecked == true, "内蔵プレイヤーの選択");
        SavePage(capture, window, playback, "settings-playback", Resources.Player);

        UserControl audio = SelectPage(window, "Audio", Resources.Audio);
        TestUiDispatcherHost.AwaitTaskOnDispatcher(model.AudioSettingsCompletionTask, "settings-audio");
        TestUiDispatcherHost.ProcessQueuedPresentation();
        TestUiDispatcherHost.AwaitTaskOnDispatcher(model.AudioSettingsCompletionTask, "settings-audio-capability");
        Require(VisualChildren<ComboBox>(audio).Any(box => box.SelectedItem is AudioDeviceInfo device && device.Name == AudioDeviceName)
            && Find<TextBlock>(audio, "textPlayerCapabilityRate").Text.Contains("48", StringComparison.Ordinal), "見本機器と共有ミックスのサンプルレート");
        SavePage(capture, window, audio, "settings-audio", Resources.Device_setting, Resources.Device_setting_test);

        UserControl recording = SelectPage(window, "Recording", Resources.Recording);
        Require(Find<ComboBox>(recording, "comboBoxEncoder").SelectedIndex == (int)EncoderType.WAVE, "WAVE の選択");
        SavePage(capture, window, recording, "settings-recording", Resources.Record_setting, Resources.Record_setting_filename);

        UserControl install = SelectPage(window, "Install", Resources.Install);
        Require(VisualChildren<ComboBox>(install).Any(box => box.IsEnabled && Equals(box.SelectedItem, songs)), "選択済みの見本の導入先");
        SavePage(capture, window, install, "settings-install", Resources.Settings_install_destination_section, Resources.Install_foldername);
        window.Height = 630;
        TestUiDispatcherHost.ProcessQueuedPresentation();
        ScrollPage(window, install, Resources.Settings_install_import_section);
        SavePage(capture, window, install, "settings-install-intake", Resources.Settings_install_import_section);
        ScrollPage(window, install, Resources.Settings_install_estimation_section);
        SavePage(capture, window, install, "settings-install-estimation", Resources.Settings_install_estimation_section);
        // 英語の除外・元削除の説明と、末尾の確認項目を同じ図に収めます。
        window.Height = capture.Culture.Name == "ja-JP" ? 674 : 712;
        TestUiDispatcherHost.ProcessQueuedPresentation();
        ScrollPage(window, install, Resources.Settings_install_file_handling_section);
        SavePage(capture, window, install, "settings-install-files", Resources.Settings_install_file_handling_section, Resources.Settings_install_confirmation_section);
        window.Height = pageHeight;

        UserControl advanced = SelectPage(window, "Advanced", Resources.Advanced_settings);
        SavePage(capture, window, advanced, "settings-advanced", Resources.Network_settings_section);

        UserControl context = SelectPage(window, "RightClick", Resources.RightClick_actions);
        Require(VisualChildren<ListBox>(context).Any(list => list.Items.Count > 0), "登録済みの右クリック項目");
        SavePage(capture, window, context, "settings-context", Resources.RightClick_web_actions);
    }

    private static void ConfigureLr2Settings(Settings values, TestWorkspace workspace, string songs)
    {
        string lr2Root = workspace.GetPath("LR2");
        (string songDb, string configPath) = SettingsMediaTestFixture.CreateValidLr2Layout(lr2Root);
        var config = new LR2Config(configPath, lr2Root);
        config.AddBMSSearchDirectories([songs]);
        config.Save(config.ConfigFilePath);
        values.OperationModeLR2DB = true;
        values.LR2RootPath = lr2Root;
        values.LR2SongDBPath = songDb;
        values.LR2ConfigXmlPath = configPath;
        values.BMSInstallDir = songs;
        values.LR2CustomFolderOutputBaseDir = SharedDirectory(Environment.SpecialFolder.CommonVideos);
        values.LR2CustomFolderOutputBaseDirRootType = SharedDirectory(Environment.SpecialFolder.CommonPictures);
        values.LR2BackupPath = SharedDirectory(Environment.SpecialFolder.CommonDocuments);
        values.IsLR2BackupEnabled = true;
    }

    private static string SharedDirectory(Environment.SpecialFolder folder)
    {
        // 存在確認のための参照先です。撮影では共用ディレクトリを走査・変更しません。
        string path = Environment.GetFolderPath(folder);
        Require(Directory.Exists(path), $"Windows の共用ディレクトリ {folder}");
        return path;
    }

    private static void CaptureLr2(ManualCapture capture, SettingsWindow window, SettingsDialogViewModel model, Settings values)
    {
        Require(!model.HasDeficiencies, SettingsDeficiency.FormatDiagnostic(model.Deficiencies));
        UserControl playlist = SelectPage(window, "Playlist", Resources.Playlist);
        string[] outputPaths = VisualChildren<SettingsPathPicker>(playlist).Where(picker => picker.IsVisible && picker.IsEnabled).Select(picker => picker.Path).ToArray();
        Require(outputPaths.Contains(values.LR2CustomFolderOutputBaseDir)
            && outputPaths.Contains(values.LR2CustomFolderOutputBaseDirRootType)
            && Find<TextBox>(playlist, "tableListUrlTextBox").Text == TableListUrl, "LR2 出力先と難易度表の一覧 URL");
        SavePage(capture, window, playlist, "settings-playlist", Resources.CustomFolder, Resources.Playlist_output_default_folder_types);

        UserControl backup = SelectPage(window, "Backup", Resources.Backup);
        SettingsPathPicker picker = Find<SettingsPathPicker>(backup, "lr2BackupPathPicker");
        Require(picker.IsEnabled && picker.Path == values.LR2BackupPath
            && Find<CheckBox>(backup, "lr2BackupEnabledCheckBox").IsChecked == true, "設定済みの LR2 自動バックアップ");
        SavePage(capture, window, backup, "settings-backup", Resources.Backup_and_restore, Resources.Backup_lr2backup_optimize);
    }

    private static void CaptureGuidance(ManualCapture capture, SettingsWindow window, SettingsDialogViewModel model)
    {
        Require(!model.IsInitialEnvironment && model.Deficiencies.Select(entry => entry.Field).SequenceEqual(
            [SettingsDeficiencyField.ExternalImage, SettingsDeficiencyField.InstallDirectory]), "稼働中の外部画像と導入先の不備");
        SettingsDeficiency install = model.Deficiencies.Single(entry => entry.Field == SettingsDeficiencyField.InstallDirectory);
        window.ShowDeficiencyField(install);
        TestUiDispatcherHost.ProcessQueuedPresentation();
        FrameworkElement guidance = Find<FrameworkElement>(window, "settingsDeficiencyGuidance");
        Require(guidance.IsVisible, "ウィンドウ下部の不備一覧");
        RequireText(guidance, Resources.Settings_deficiency_guidance_title);
        foreach (SettingsDeficiency deficiency in model.Deficiencies)
        {
            RequireText(guidance, deficiency.DisplayText);
        }
        RequireText(window, install.Reason);
        capture.Save("settings-guidance", window);
    }

    private static void CaptureUpdate(ManualCapture capture, TestWindowPresentationScope scope)
    {
        var app = new UpdateAssetInfo { FileName = "BeMusicSeeker-3.0.0-app.zip" };
        var full = new UpdateAssetInfo { FileName = "BeMusicSeeker-3.0.0-full.zip", IncludesChartInfoMetadata = true };
        const string currentVersion = "2.9.0";
        const string latestVersion = "3.0.0";
        var result = UpdateCheckResult.Available(new Version(latestVersion), currentVersion, latestVersion, [app, full],
            "https://example.org/bms/releases/3.0.0");
        var window = new UpdateAvailableDialog(result, ExternalShellGatewayPolicy.Current, UndeclaredDialogs.Create())
        {
            Width = 760
        };
        scope.ShowAndWaitForContentRendered(window);
        try
        {
            Require(window.Title == Resources.UpdateDialog_Title && ReferenceEquals(window.SelectedAsset, app)
                && VisualChildren<Button>(window).Single(button => AutomationProperties.GetAutomationId(button) == "UpdateApply").IsEnabled,
                "更新候補と更新操作");
            RequireText(window, currentVersion);
            RequireText(window, latestVersion);
            RequireText(window, Resources.UpdateDialog_PackageAppOnly);
            RequireText(window, Resources.UpdateDialog_PackageWithMetadata);
            // 余白を含むクライアント領域を撮影し、最下部の操作ボタンを含めます。
            ContentPresenter client = VisualChildren<ContentPresenter>(window).Single(
                presenter => ReferenceEquals(presenter.Content, window.Content));
            capture.Save("update-dialog", client);
        }
        finally
        {
            window.Close();
        }
    }

    private static UserControl SelectPage(SettingsWindow window, string navigation, string heading)
    {
        SettingsTabControl tabs = Find<SettingsTabControl>(window, "settingsNavigation");
        TabItem tab = Find<TabItem>(window, "navigation" + navigation);
        tabs.SelectedItem = tab;
        TestUiDispatcherHost.ProcessQueuedPresentation();
        Require(VisualChildren<SettingsPageHeaderText>(window).Single().Text == heading, $"選択中の設定ページ {heading}");
        return (UserControl)tab.Content;
    }

    private static void ScrollPage(SettingsWindow window, UserControl page, string heading)
    {
        ScrollViewer viewer = PageScrollViewer(window);
        ScrollContentPresenter viewport = ScrollViewport(viewer);
        SettingsSection section = VisualChildren<SettingsSection>(page).Single(item => Equals(item.Header, heading));
        double top = section.TranslatePoint(new Point(), viewport).Y;
        viewer.ScrollToVerticalOffset(viewer.VerticalOffset + top);
        TestUiDispatcherHost.ProcessQueuedPresentation();
    }

    private static void SavePage(ManualCapture capture, SettingsWindow window, UserControl page, string id, params string[] headings)
    {
        ScrollContentPresenter viewport = ScrollViewport(PageScrollViewer(window));
        foreach (string heading in headings)
        {
            TextBlock label = VisualChildren<TextBlock>(page).First(text => text.Text == heading && text.IsVisible);
            double y = label.TranslatePoint(new Point(), viewport).Y;
            Require(y >= -0.5 && y + label.ActualHeight <= viewport.ActualHeight + 0.5, $"{id}: {heading} の表示範囲");
        }
        capture.Save(id, window);
    }

    private static ScrollViewer PageScrollViewer(SettingsWindow window)
    {
        SettingsTabControl tabs = Find<SettingsTabControl>(window, "settingsNavigation");
        return (ScrollViewer)tabs.Template.FindName("PART_PageScrollViewer", tabs);
    }

    private static ScrollContentPresenter ScrollViewport(ScrollViewer viewer)
        => (ScrollContentPresenter)viewer.Template.FindName("PART_ScrollContentPresenter", viewer);

    private static void RequireText(DependencyObject root, string expected)
        => Require(VisualChildren<TextBlock>(root).Any(block => block.IsVisible && block.Text == expected), $"表示文言 {expected}");
}
