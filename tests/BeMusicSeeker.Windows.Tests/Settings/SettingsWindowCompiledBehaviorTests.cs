using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Localization;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using BeMusicSeeker.Views.Dialogs;
using BeMusicSeeker.Views.Settings;
using BeMusicSeeker.Views.Settings.Pages;
using NLog;
using NLog.Config;
using NLog.Targets;
using Ribbit.Media.Audio;
using BmsPlaybackTimingMode = Ribbit.BMS.BmsPlaybackTimingMode;

namespace BeMusicSeeker.Tests;

/// <summary>
/// compiled 設定ページの draft・入力判断・表示と操作先への接続を確認します。
/// </summary>
/// <remarks>条件網羅は設定・音声 owner が担当し、この系列は実 BAML の Binding とイベント配送を担当します。共有辞書・文化・テーマを変更するため非並列です。</remarks>
[TestClass]
[TestCategory("Windows.Settings")]
[DoNotParallelize]
public sealed class SettingsWindowCompiledBehaviorTests
{
    private TestWorkspace? ownedWorkspace;

    /// <summary>初期化済みのケース専有媒体だけを返し、constructorでは領域を作りません。</summary>
    private TestWorkspace CaseWorkspace => ownedWorkspace
        ?? throw new InvalidOperationException("ケースの可変媒体はTestInitialize後に利用します。");

    /// <summary>ケースのconstructorと既存field準備が成功した後に可変媒体を所有します。</summary>
    [TestInitialize]
    public void InitializeWorkspace() => ownedWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

    /// <summary>ケース固有の処理と既存finallyが終わった後に、開始済みの所有媒体だけを回収します。</summary>
    [TestCleanup]
    public void CleanupWorkspace() => ownedWorkspace?.Dispose();

    /// <summary>実navigationの初回選択でだけページを構築し、再訪問で未確定入力を保持し、実閉鎖で全ページの編集元を解放します。</summary>
    /// <remarks>構築診断と実BAMLのBinding・navigation・Closeを観測します。音声一覧と能力は固定結果とし、native処理の寿命は音声workflowのケースが分担します。</remarks>
    [TestMethod]
    public void EverySettingsNavigationPageMaterializesWithoutCreatingPendingChanges()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Settings settingsValues = TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = false;
                values.BMSRootPath = Path.GetTempPath();
                values.StandaloneBmsRootPaths = Path.GetTempPath();
                values.BMSInstallDir = Path.GetTempPath();
                values.ScanBmsFilesOnStartup = false;
                values.SkipInitPlaylistLoad = true;
                values.ScoreSource = ActiveScoreSource.Lr2;
                values.EnableBeatorajaBmtOutput = false;
            });
            settingsValues.Save();
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(settingsValues);
            owner.SettingDialog.Dispose();
            IUiDialogService schemaDialogs = UndeclaredDialogs.Create();
            using var dialog = new SettingsDialogViewModel(MainWindowViewModelTestFactory.GetComposition(owner).DatabaseScope,
                owner, owner.PlaylistWorkspace, owner.PlaylistWorkspace, owner.PlayHistory, owner.LibraryFolderTree,
                new TestSettingsDialogPlayerFactoryPort(), new TestSettingsDialogPlaybackRuntimePort(),
                owner.Lr2SongDbSyncWorkflow, new SettingsEditSession(settingsValues), new ApplicationDataUninstallWorkflowOwner(schemaDialogs, new Lr2ApplicationDataUninstallStore(MainWindowViewModelTestFactory.GetComposition(owner).DatabaseScope)), schemaDialogs: schemaDialogs,
                applicationLifetime: TestApplicationContext.CreateLifetime(),
                cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                audioDeviceTestWorkflow: new AudioDeviceTestWorkflowOwner(
                    new NoOpAudioDeviceTestPlaybackPort(), new SuccessfulAudioDeviceTestRuntime(),
                    new DelegateAudioDeviceCapabilityRuntime(request => new AudioDeviceCapabilityResult(
                        request.Backend, request.DeviceIdentity, request.DeviceName,
                        AudioDeviceCapabilityStatus.Unsupported, [])),
                        requestAdmission: new TestAudioDeviceTestRequestAdmission()),
                externalShellGateway: ExternalShellGatewayPolicy.Current,
                audioDeviceCatalog: new TestAudioDeviceCatalog(),
                audioSettingsGateway: new SettingsAudioGateway(() => settingsValues), uiScheduler: BeMusicSeeker.TestSupport.Components.TestUiScheduler.CreateDefault());
            var persistedRequests = new CountingSettingsProvider(settingsValues.Properties[nameof(Settings.PlayerDriver)].Provider);
            foreach (System.Configuration.SettingsProperty property in settingsValues.Properties) { property.Provider = persistedRequests; }
            Logger logger = Ribbit.Logging.NLogWrapper.GetLogger(typeof(SettingsWindowCompiledBehaviorTests));
            FieldInfo fileLoggerProvider = typeof(Ribbit.Logging.NLogWrapper)
                .GetField("_FileLogger", BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new AssertFailedException("File logger provider is unavailable.");
            object? previousFileLogger = fileLoggerProvider.GetValue(null);
            LoggingConfiguration? previousLogging = LogManager.Configuration;
            using var logs = new MemoryTarget { Layout = "${message}" };
            SettingsWindow? window = null;
            try
            {
                var configuration = new LoggingConfiguration();
                configuration.AddRule(LogLevel.Info, LogLevel.Fatal, logs, logger.Name);
                LogManager.Configuration = configuration;
                fileLoggerProvider.SetValue(null, (Func<Logger>)(() => logger));
                window = new SettingsWindow(UndeclaredDialogs.Create())
                {
                    DataContext = dialog,
                    PlaybackPanel = owner.PlaybackPanel
                };
                scope.ShowAndWaitForContentRendered(window);
                Assert.AreEqual(1, logs.Logs.Count(message => message.Contains("settings_page_construct_start")));
                Assert.AreEqual(1, logs.Logs.Count(message => message.Contains("settings_page_construct_end")));

                var navigation = (TabControl)window.FindName("settingsNavigation");
                SettingsPageHost content = SettingsTabs.PageHost(window);
                int visitedCount = 0;
                var pages = new List<FrameworkElement>();
                foreach (object item in navigation.Items.Cast<object>().ToArray())
                {
                    navigation.SelectedItem = item;
                    Materialize(window);
                    visitedCount++;
                    Assert.AreEqual(visitedCount, logs.Logs.Count(message => message.Contains("settings_page_construct_start")));
                    Assert.AreEqual(visitedCount, logs.Logs.Count(message => message.Contains("settings_page_construct_end")));
                    Assert.IsNotNull(content.Content);
                    var page = (FrameworkElement)content.Content;
                    pages.Add(page);
                    Assert.AreSame(dialog, page.DataContext);
                }
                Assert.AreEqual(0, persistedRequests.SetRequests, "開く・全lazy page接続は実providerへの保存要求0です。");
                Assert.IsFalse(settingsValues.Deferred.HasPending, "初期表示は遅延保存も要求しません。");
                navigation.SelectedItem = window.FindName("navigationPlaylist");
                Materialize(window);
                var playlistPage = (PlaylistSettingsPage)content.Content;
                var urlEditor = (TextBox)playlistPage.FindName("tableListUrlTextBox");
                Uri originalUrl = dialog.TableListURL;
                urlEditor.Text = "uncommitted URL input";
                Assert.AreEqual(originalUrl, dialog.TableListURL, "LostFocus前の入力はsourceへ未確定です。");
                navigation.SelectedItem = window.FindName("navigationGeneral");
                Materialize(window);
                navigation.SelectedItem = window.FindName("navigationPlaylist");
                Materialize(window);
                Assert.AreSame(playlistPage, content.Content);
                Assert.AreEqual(originalUrl, dialog.TableListURL);
                Assert.AreEqual("uncommitted URL input",
                    ((TextBox)((PlaylistSettingsPage)content.Content).FindName("tableListUrlTextBox")).Text);
                Assert.AreEqual(navigation.Items.Count, logs.Logs.Count(message => message.Contains("settings_page_construct_start")));
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                window.Closed += (_, _) => closed.TrySetResult();
                window.CloseForOwnerShutdown();
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(closed.Task, "settings-navigation-closed");
                Materialize(window);
                Assert.IsNull(window.DataContext);
                foreach (FrameworkElement page in pages)
                {
                    Assert.IsNull(page.DataContext, "表示中・非表示の作成済みページをすべて解放します。");
                }
            }
            finally
            {
                try
                {
                    if (window?.IsVisible == true) { window.CloseForOwnerShutdown(); }
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(dialog.AudioSettingsCompletionTask, "settings-navigation-audio-cleanup");
                }
                finally
                {
                    fileLoggerProvider.SetValue(null, previousFileLogger);
                    LogManager.Configuration = previousLogging;
                }
            }
        });
    }

    /// <summary>内蔵・mBMplay・任意の外部の三選択が、それぞれの意味を持つ設定 Binding と同じ draft に接続されることを確認し誤配線を検出します。</summary>
    [TestMethod]
    public void PlaybackPageCompiledTreeBindsPlayerChoicesToSettingsDraft()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = false;
                values.BMSRootPath = Path.GetTempPath();
                values.StandaloneBmsRootPaths = Path.GetTempPath();
                values.BMSInstallDir = Path.GetTempPath();
                values.ScanBmsFilesOnStartup = false;
                values.SkipInitPlaylistLoad = true;
            }));
            var window = new SettingsWindow(UndeclaredDialogs.Create())
            {
                DataContext = owner.SettingDialog,
                PlaybackPanel = owner.PlaybackPanel
            };
            try
            {
                Materialize(window);
                var navigation = (TabControl)window.FindName("settingsNavigation");
                SettingsPageHost content = SettingsTabs.PageHost(window);
                navigation.SelectedItem = window.FindName("navigationPlayback");
                Materialize(window);

                var page = (PlaybackSettingsPage)content.Content;
                var internalPlayer = (RadioButton)page.FindName("radioButtonInternalPlayer");
                var mbmplayPlayer = (RadioButton)page.FindName("radioButtonMbmplay");
                var customPlayer = (RadioButton)page.FindName("radioButtonCustomPlayback");

                Assert.AreSame(owner.SettingDialog, page.DataContext);
                Assert.AreSame(owner.SettingDialog, internalPlayer.DataContext);
                Assert.AreSame(owner.SettingDialog, mbmplayPlayer.DataContext);
                Assert.AreSame(owner.SettingDialog, customPlayer.DataContext);
                Assert.AreEqual(nameof(SettingsDialogViewModel.UseInternalPlayer), GetBindingPath(internalPlayer, ToggleButton.IsCheckedProperty));
                Assert.AreEqual(nameof(SettingsDialogViewModel.UsePlayerMbmplay), GetBindingPath(mbmplayPlayer, ToggleButton.IsCheckedProperty));
                Assert.AreEqual(nameof(SettingsDialogViewModel.UseCustomPlaybackPlayer), GetBindingPath(customPlayer, ToggleButton.IsCheckedProperty));
            }
            finally
            {
                try
                {
                    window.CloseForOwnerShutdown();
                }
                finally
                {
                    owner.SettingDialog.Dispose();
                }
            }
        });
    }

    /// <summary>実ComboBoxの4値選択をVMへ渡し、取消の復元・言語変更後の値保持と表示更新、不正値の無選択・警告を確認します。</summary>
    /// <remarks>BAMLのBindingとResourceService通知を実Windowで観測し、保存拒否の条件網羅は編集sessionの系列へ分担します。</remarks>
    [TestMethod]
    public void AdvancedPageStartupSortCachePriorityBindsRestoresAndLocalizesSelection()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            string previousCulture = Resources.Culture?.Name ?? "ja-JP";
            MainWindowViewModel? owner = null;
            SettingsWindow? window = null;
            try
            {
                ResourceService.Current.ChangeCulture("en-US");
                Settings values = TestSettingsFactory.CreateIsolatedSettings(settings => settings.StartupSortCachePrewarmPriority = 4);
                owner = MainWindowViewModelTestFactory.Create(values);
                window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = owner.SettingDialog, PlaybackPanel = owner.PlaybackPanel };
                scope.ShowAndWaitForContentRendered(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationAdvanced");
                Materialize(window);
                var page = (AdvancedSettingsPage)SettingsTabs.SelectedPage(window);
                ComboBox selector = FindLogicalDescendants<ComboBox>(page).Single(control => GetBindingPath(control, Selector.SelectedValueProperty) == nameof(SettingsDialogViewModel.StartupSortCachePrewarmPriority));
                SettingsStatusBanner warning = FindLogicalDescendants<SettingsStatusBanner>(page).Single(control => GetBindingPath(control, ContentControl.ContentProperty) == nameof(SettingsDialogViewModel.StartupSortCachePrewarmWarning));
                Assert.AreEqual(-1, selector.SelectedIndex);
                Assert.IsNull(selector.SelectedValue);
                Assert.AreEqual(string.Format(Resources.Startup_sort_cache_invalid, 4), warning.Content);
                Assert.IsTrue(warning.IsVisible);
                foreach (int priority in new[] { 0, 1, 2, 3 })
                {
                    selector.SetCurrentValue(Selector.SelectedValueProperty, priority);
                    Materialize(window);
                    Assert.AreEqual(priority, values.StartupSortCachePrewarmPriority);
                    Assert.AreEqual(priority, owner.SettingDialog.StartupSortCachePrewarmPriority);
                }
                string english = ((KeyValuePair<int, string>)selector.SelectedItem).Value;
                ResourceService.Current.ChangeCulture("ja-JP");
                Materialize(window);
                Assert.AreEqual(3, selector.SelectedValue);
                Assert.AreEqual(Resources.Startup_sort_cache_all, ((KeyValuePair<int, string>)selector.SelectedItem).Value);
                Assert.AreNotEqual(english, ((KeyValuePair<int, string>)selector.SelectedItem).Value);
                Assert.AreEqual(3, values.StartupSortCachePrewarmPriority);
                Assert.AreEqual(3, selector.SelectedValue);
                Assert.IsFalse(warning.IsVisible);
            }
            finally
            {
                window?.CloseForOwnerShutdown();
                owner?.SettingDialog.Dispose();
                ResourceService.Current.ChangeCulture(previousCulture);
            }
        });
    }

    /// <summary>
    /// 実再生ページで譜面解釈の選択が再表示でも復元されます。
    /// 描画方式は内蔵プレイヤーを選んでいるときだけ選択欄を表示し、選ぶと再生パネルの確定値へ渡り、開き直すとその確定値を表示します。
    /// </summary>
    /// <remarks>
    /// compiledページで時刻方式の保存、描画方式の選択欄と再生パネルの窓口との接続、見出し・説明のアクセシビリティを通します。
    /// 説明の取り違え、描画方式の選択を確定値へ渡さない誤り、開き直したときに確定値を表示しない誤り、外部プレイヤーでも表示する誤りを検出します。
    /// </remarks>
    [TestMethod]
    public void PlaybackPage_TimingAndDrawStyleSelectionsPersistAcrossReopen()
    {
        string root = CaseWorkspace.RootDirectory;
        string path = CaseWorkspace.GetPath("user.config");
        Settings values = SettingsMediaTestFixture.CreateValidStandaloneSettings(root, TestSettingsFactory.OpenSettings(path));
        values.Save();
        var runtime = new TestSettingsDialogPlaybackRuntimePort();
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            void ShowPlaybackSettings(Action<PlaybackSettingsPage, ComboBox> verify)
            {
                IUiDialogService dialogs = UndeclaredDialogs.Create();
                using var harness = SettingsDialogHarness.Create(TestSettingsFactory.OpenSettings(path), dialogs: dialogs, playbackRuntime: runtime);
                var window = new SettingsWindow(dialogs) { DataContext = harness.Dialog };
                try
                {
                    scope.ShowAndWaitForContentRendered(window);
                    ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationPlayback");
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    var page = (PlaybackSettingsPage)SettingsTabs.SelectedPage(window);
                    verify(page, (ComboBox)page.FindName("InternalBmsPlaybackTimingComboBox"));
                    window.CloseFromPresentation();
                    Assert.IsTrue(WaitForSettingsSave(window.ClosingSettingsSave));
                }
                finally { if (window.IsVisible) { window.CloseForOwnerShutdown(); } }
            }

            ShowPlaybackSettings((page, combo) =>
            {
                var drawStyleField = (SettingsField)page.FindName("InternalViewerDrawStyleField");
                var drawStyle = (ComboBox)page.FindName("InternalViewerDrawStyleComboBox");
                Assert.IsTrue(drawStyleField.IsVisible && drawStyle.IsVisible);
                Assert.AreEqual(0, drawStyle.SelectedIndex);
                Assert.AreEqual(Resources.Playback_viewer_draw_style, AutomationProperties.GetName(drawStyle));
                Assert.AreEqual(Resources.Settings_playback_draw_style_description, AutomationProperties.GetHelpText(drawStyle));
                var description = (TextBlock)drawStyleField.Template.FindName("FieldDescription", drawStyleField);
                Assert.IsTrue(description.IsVisible);
                Assert.AreEqual(Resources.Settings_playback_draw_style_description, description.Text);
                CollectionAssert.AreEqual(
                    new object[] { Resources.Playback_viewer_standard, Resources.Playback_viewer_draw_style_open_lr2, Resources.Playback_viewer_draw_style_bmz },
                    drawStyle.Items.OfType<ComboBoxItem>().Select(item => item.Content).ToArray());
                drawStyle.SetCurrentValue(Selector.SelectedIndexProperty, 2);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(PlaybackChartViewerDrawStyle.Bmz, runtime.ViewerDrawStyle);

                Assert.AreEqual(Resources.Settings_playback_bms_timing_description, AutomationProperties.GetHelpText(combo));
                ComboBoxItem lr2 = combo.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Content, Resources.Settings_playback_bms_timing_lr2));
                combo.SetCurrentValue(Selector.SelectedItemProperty, lr2);
                TestUiDispatcherHost.ProcessQueuedPresentation();
            });

            Assert.AreEqual(BmsPlaybackTimingMode.Lr2, TestSettingsFactory.OpenSettings(path).InternalBmsPlaybackTimingMode);
            ShowPlaybackSettings((page, combo) =>
            {
                Assert.AreEqual(Resources.Settings_playback_bms_timing_lr2, ((ComboBoxItem)combo.SelectedItem).Content);
                var drawStyle = (ComboBox)page.FindName("InternalViewerDrawStyleComboBox");
                Assert.AreEqual(2, drawStyle.SelectedIndex);
                // 外部プレイヤーを選ぶと、描画方式の項目を表示しない。
                ((RadioButton)page.FindName("radioButtonMbmplay")).SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(Visibility.Collapsed, ((SettingsField)page.FindName("InternalViewerDrawStyleField")).Visibility);
            });
        });
    }

    /// <summary>再生設定で選んだパネル拡大時の表示と自動開閉を即時に確定し、設定画面を閉じて保存が完了すると新しい画面に復元します。</summary>
    /// <remarks>実ページのラジオボタンとチェックボックスのBindingを操作し、保存漏れと再読込み後の表示の取り違えを検出します。</remarks>
    [TestMethod]
    public void PlaybackPage_ExpandedViewAndAutoToggleSelectionPersistsAcrossReopen()
    {
        string root = CaseWorkspace.RootDirectory;
        string path = CaseWorkspace.GetPath("user.config");
        Settings values = SettingsMediaTestFixture.CreateValidStandaloneSettings(root, TestSettingsFactory.OpenSettings(path));
        values.Save();
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            void ShowPlaybackSettings(Action<PlaybackSettingsPage, Settings> verify)
            {
                IUiDialogService dialogs = UndeclaredDialogs.Create();
                Settings current = TestSettingsFactory.OpenSettings(path);
                using var harness = SettingsDialogHarness.Create(current, dialogs: dialogs);
                var window = new SettingsWindow(dialogs) { DataContext = harness.Dialog };
                try
                {
                    scope.ShowAndWaitForContentRendered(window);
                    ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationPlayback");
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    verify((PlaybackSettingsPage)SettingsTabs.SelectedPage(window), current);
                    window.CloseFromPresentation();
                    Assert.IsTrue(WaitForSettingsSave(window.ClosingSettingsSave));
                }
                finally { if (window.IsVisible) { window.CloseForOwnerShutdown(); } }
            }

            ShowPlaybackSettings((page, current) =>
            {
                var bms = (RadioButton)page.FindName("radioButtonExpandedViewBmsPlayer");
                var soundOnly = (RadioButton)page.FindName("radioButtonExpandedViewSoundOnly");
                var auto = (CheckBox)page.FindName("AutoTogglePlayerPanelCheckBox");
                Assert.IsTrue(bms.IsChecked == true && soundOnly.IsChecked != true && auto.IsChecked == true, "既定は BMSプレイヤーと自動開閉オンです。");
                Assert.AreEqual(Resources.Playback_expanded_view_bms_player, bms.Content);
                Assert.AreEqual(Resources.Playback_expanded_view_sound_only, soundOnly.Content);
                soundOnly.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                auto.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(PlayerPanelExpandedView.SOUND_ONLY, current.PlayerPanelExpandedView);
                Assert.IsFalse(current.AutoTogglePlayerPanel);
            });

            ShowPlaybackSettings((page, _) =>
            {
                Assert.IsTrue(((RadioButton)page.FindName("radioButtonExpandedViewSoundOnly")).IsChecked == true);
                Assert.IsTrue(((RadioButton)page.FindName("radioButtonExpandedViewBmsPlayer")).IsChecked != true);
                Assert.IsTrue(((CheckBox)page.FindName("AutoTogglePlayerPanelCheckBox")).IsChecked == false);
            });
        });
    }

    /// <summary>
    /// 初回のスタンドアロンで確定BMS一覧が空の状態から、BMS候補を1件追加するとBMSディレクトリ欄に確定前の案内が <c>Warning</c> で出て、
    /// 新規インストール先の欄に見出し・説明が出て事前選択の値が表示され（削除対象の欄は隠れる）、2件になっても選択が残ること、
    /// 取消の後に2件同時に追加すると選択がなく <c>Warning</c> と無効の確定ボタンになり、選ぶと確定でき、確定で保存して欄が消えることを実BAMLで確認します。
    /// </summary>
    /// <remarks>BAMLの接続の誤り（見出し・説明の切替漏れ、案内の状態の取り違え、候補の差し替えで選択を失う誤り、確定ボタンの可否の不一致、確定後に欄を残す誤り）を検出します。</remarks>
    [TestMethod]
    public void GeneralPageNewInstallDestination_ShowsGuidanceHeaderAndPreselectionAndSavesOnConfirmation()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            string root = SettingsMediaTestFixture.CreateTemporaryRoot(CaseWorkspace);
            string settingsPath = Path.Combine(root, "user.config");
            Settings values = SettingsMediaTestFixture.CreateValidStandaloneSettings(root, TestSettingsFactory.OpenSettings(settingsPath));
            values.StandaloneBmsRootPaths = string.Empty;
            values.BMSRootPath = string.Empty;
            values.BMSInstallDir = string.Empty;
            values.Save();
            string a = Directory.CreateDirectory(Path.Combine(root, "A")).FullName;
            string b = Directory.CreateDirectory(Path.Combine(root, "B")).FullName;
            var dialogs = new RecordingRootDialogService();
            var harness = SettingsDialogHarness.Create(values, dialogs: dialogs);
            SettingsWindow? window = null;
            try
            {
                SettingsDialogViewModel dialog = harness.Dialog;
                window = new SettingsWindow(dialogs) { DataContext = dialog };
                scope.ShowAndWaitForContentRendered(window);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var page = (FrameworkElement)SettingsTabs.SelectedPage(window);
                SettingsListEditor bms = FindLogicalDescendants<SettingsListEditor>(page).Single(item => SettingsDeficiencyTarget.GetField(item) == nameof(SettingsDeficiencyField.BmsDirectories));
                var installField = (SettingsField)page.FindName("replacementInstallField");
                var removedField = (SettingsField)page.FindName("removedInstallField");
                var installCombo = (ComboBox)page.FindName("replacementInstallComboBox");
                Button confirm = FindLogicalDescendants<Button>(page).Single(button => Equals(button.Tag, "confirm:bms"));
                void Settle() { TestUiDispatcherHost.ProcessQueuedPresentation(); window.UpdateLayout(); }

                Assert.AreEqual(Resources.Error_BmsDirectoryAndInstallRequired, bms.ValidationMessage);
                Assert.AreEqual("Error", bms.ValidationStatus);
                Assert.IsFalse(installField.IsVisible, "候補が確定BMS一覧と同じ間は導入先の欄を出しません。");

                TestUiDispatcherHost.AwaitTaskOnDispatcher(dialog.AddBmsSearchRootPathsAsync([a]), "compiled-new-install-add-first");
                Settle();
                Assert.AreEqual(Resources.Settings_bms_candidate_unconfirmed, bms.ValidationMessage);
                Assert.AreEqual("Warning", bms.ValidationStatus);
                Assert.IsTrue(installField.IsVisible);
                Assert.IsFalse(removedField.IsVisible, "新規では削除対象の欄を出しません。");
                Assert.AreEqual(Resources.Settings_new_install_section, installField.Header);
                Assert.AreEqual(Resources.Settings_new_install_description, installField.Description);
                Assert.AreEqual(a, installCombo.SelectedItem, "候補が1件なら事前選択の値を表示します。");
                Assert.AreEqual(Resources.Settings_new_install_section, AutomationProperties.GetName(installCombo));
                Assert.AreEqual(string.Empty, TestSettingsFactory.OpenSettings(settingsPath).BMSInstallDir, "事前選択は確定まで保存しません。");

                TestUiDispatcherHost.AwaitTaskOnDispatcher(dialog.AddBmsSearchRootPathsAsync([b]), "compiled-new-install-add-second");
                Settle();
                Assert.AreEqual(a, installCombo.SelectedItem, "選択が候補に残る間は、候補の差し替えで失いません。");

                dialog.CancelBmsRoots();
                Settle();
                Assert.IsFalse(installField.IsVisible);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(dialog.AddBmsSearchRootPathsAsync([a, b]), "compiled-new-install-add-both");
                Settle();
                Assert.IsTrue(installField.IsVisible);
                Assert.IsNull(installCombo.SelectedItem, "2件同時の追加では事前選択しません。");
                Assert.AreEqual(Resources.Error_InstallDirNotSelected, installField.ValidationMessage);
                Assert.AreEqual("Warning", installField.ValidationStatus);
                Assert.IsFalse(confirm.IsEnabled);

                installCombo.SelectedItem = b;
                Settle();
                Assert.AreEqual(b, dialog.ReplacementBmsInstallDir);
                Assert.IsTrue(confirm.IsEnabled);
                confirm.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, confirm));
                TestUiDispatcherHost.AwaitTaskOnDispatcher(dialog.SettingsOperationCompletionTask, "compiled-new-install-confirm");
                Settle();
                Assert.AreEqual(b, TestSettingsFactory.OpenSettings(settingsPath).BMSInstallDir);
                Assert.IsFalse(installField.IsVisible);
            }
            finally
            {
                window?.CloseForOwnerShutdown();
                harness.Dispose();
                Directory.Delete(root, recursive: true);
            }
        });
    }

    /// <summary>新規導入の確認欄を実操作して値を変え Reset で戻し、別の導入確認値を巻き込む誤りや復元が control に届かない不備を検出します。</summary>
    [TestMethod]
    public void InstallPageNewPackageConfirmationBindsDefaultAndRestoresIndependently()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            string previousCulture = Resources.Culture?.Name ?? "ja-JP";
            MainWindowViewModel? owner = null;
            SettingsWindow? window = null;
            try
            {
                ResourceService.Current.ChangeCulture("en-US");
                Settings settings = TestSettingsFactory.CreateIsolatedSettings();
                settings.OperationModeLR2DB = false;
                settings.BMSRootPath = Path.GetTempPath();
                settings.StandaloneBmsRootPaths = Path.GetTempPath();
                settings.BMSInstallDir = Path.GetTempPath();
                settings.ScanBmsFilesOnStartup = false;
                settings.SkipInitPlaylistLoad = true;
                settings.ShowDiffBMSInstallConfirmMsg = false;
                Assert.IsTrue(settings.ShowNewPackageInstallConfirmMsg);
                owner = MainWindowViewModelTestFactory.Create(settings);
                window = new SettingsWindow(UndeclaredDialogs.Create())
                {
                    DataContext = owner.SettingDialog,
                    PlaybackPanel = owner.PlaybackPanel
                };
                scope.ShowAndWaitForContentRendered(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationInstall");
                Materialize(window);

                var page = (InstallSettingsPage)SettingsTabs.SelectedPage(window);
                CheckBox confirmation = FindLogicalDescendants<CheckBox>(page).Single(checkBox =>
                    GetBindingPath(checkBox, ToggleButton.IsCheckedProperty)
                        == nameof(SettingsDialogViewModel.ShowNewPackageInstallConfirmMsg));
                CheckBox diffConfirmation = FindLogicalDescendants<CheckBox>(page).Single(checkBox =>
                    GetBindingPath(checkBox, ToggleButton.IsCheckedProperty)
                        == nameof(SettingsDialogViewModel.ShowDiffBMSInstallConfirmMsg));
                Assert.AreSame(owner.SettingDialog, confirmation.DataContext);
                Assert.IsTrue(confirmation.IsVisible);
                Assert.IsTrue(confirmation.ActualWidth > 0 && confirmation.ActualHeight > 0);
                Assert.AreEqual(Resources.Details_show_diag_new_install, confirmation.Content);
                Assert.IsTrue(confirmation.IsChecked == true);
                Assert.IsTrue(owner.SettingDialog.ShowNewPackageInstallConfirmMsg);

                confirmation.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
                Materialize(window);
                Assert.IsFalse(owner.SettingDialog.ShowNewPackageInstallConfirmMsg);
                Assert.IsFalse(settings.ShowNewPackageInstallConfirmMsg);
                Assert.IsFalse(owner.SettingDialog.ShowDiffBMSInstallConfirmMsg);
                Assert.IsFalse(settings.ShowDiffBMSInstallConfirmMsg);
                Assert.IsTrue(diffConfirmation.IsChecked == false);

                Assert.IsTrue(confirmation.IsChecked == false);
                Assert.IsFalse(owner.SettingDialog.ShowNewPackageInstallConfirmMsg);
                Assert.IsFalse(settings.ShowNewPackageInstallConfirmMsg);
                Assert.IsTrue(diffConfirmation.IsChecked == false);
                Assert.IsFalse(settings.ShowDiffBMSInstallConfirmMsg);
            }
            finally
            {
                window?.CloseForOwnerShutdown();
                owner?.SettingDialog.Dispose();
                ResourceService.Current.ChangeCulture(previousCulture);
            }
        });
    }

    /// <summary>実インストールページに除外の表示名・説明と既定ONが表示され、OFFへの変更が元削除設定と独立して保存されることを確認します。表示資源や保存先の取り違えを検出します。</summary>
    [TestMethod]
    public void InstallPageFileExclusionBindsAndSavesIndependentlyOfSourceCleanup()
    {
        string path = CaseWorkspace.GetPath("user.config");
        Settings values = SettingsMediaTestFixture.CreateValidStandaloneSettings(CaseWorkspace.RootDirectory, TestSettingsFactory.OpenSettings(path));
        values.DeletePendingPackageSourceAfterInstall = true;
        values.Save();
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            IUiDialogService dialogs = UndeclaredDialogs.Create();
            using var harness = SettingsDialogHarness.Create(values, dialogs: dialogs);
            var window = new SettingsWindow(dialogs) { DataContext = harness.Dialog };
            try
            {
                scope.ShowAndWaitForContentRendered(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationInstall");
                Materialize(window);
                var page = (InstallSettingsPage)SettingsTabs.SelectedPage(window);
                SettingsCheckBoxOption option = FindLogicalDescendants<SettingsCheckBoxOption>(page).Single(row =>
                    row.Content is CheckBox checkBox
                        && GetBindingPath(checkBox, ToggleButton.IsCheckedProperty) == nameof(SettingsDialogViewModel.ExcludeUnnecessaryInstallFiles));
                var check = (CheckBox)option.Content;
                Assert.AreSame(harness.Dialog, check.DataContext);
                Assert.IsTrue(check.IsVisible && check.IsEnabled);
                Assert.AreEqual(Resources.Details_exclude_unnecessary_install_files, check.Content);
                Assert.AreEqual(Resources.Details_exclude_unnecessary_install_files_description, option.Description);
                Assert.IsTrue(check.IsChecked == true);
                Assert.IsTrue(values.DeletePendingPackageSourceAfterInstall);
                Assert.IsTrue(TestSettingsFactory.OpenSettings(path).DeletePendingPackageSourceAfterInstall);

                check.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
                Materialize(window);

                Assert.IsTrue(check.IsChecked == false);
                Assert.IsFalse(harness.Dialog.ExcludeUnnecessaryInstallFiles);
                Settings saved = TestSettingsFactory.OpenSettings(path);
                Assert.IsFalse(saved.ExcludeUnnecessaryInstallFiles);
                Assert.IsTrue(saved.DeletePendingPackageSourceAfterInstall);
            }
            finally { window.CloseForOwnerShutdown(); }
        });
    }

    /// <summary>実 audio control で backend・rate・format と mixer draft を変更し、能力に従う表示・AUTO への再評価・一時 null の非適用と保存前値の保持を確認します。</summary>
    [TestMethod]
    public void AudioPagesBindPlayerCapabilitiesAndIndependentEncodingOptions()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            Settings settings = TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = false;
                values.BMSRootPath = Path.GetTempPath();
                values.StandaloneBmsRootPaths = Path.GetTempPath();
                values.BMSInstallDir = Path.GetTempPath();
                values.PlayerSampleRate = SampleRate.SAMPLE_RATE_44100Hz;
                values.PlayerFormat = SampleFormat.SAMPLE_INT_16BIT;
                values.PlayerResamplingQuality = 4;
                values.PlayerMixerThreadCount = 2;
                values.ScanBmsFilesOnStartup = false;
                values.SkipInitPlaylistLoad = true;
            });
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(settings);
            using BeMusicSeeker.ViewModels.SettingsDialogViewModel ownerSettingsLifetime = owner.SettingDialog;
            var window = new SettingsWindow(UndeclaredDialogs.Create())
            {
                DataContext = owner.SettingDialog,
                PlaybackPanel = owner.PlaybackPanel
            };
            System.Globalization.CultureInfo? previousLanguage = Resources.Culture;
            try
            {
                Materialize(window);
                owner.SettingDialog.SetPresentationActive(active: false);
                var navigation = (TabControl)window.FindName("settingsNavigation");
                SettingsPageHost content = SettingsTabs.PageHost(window);
                navigation.SelectedItem = window.FindName("navigationAudio");
                Materialize(window);

                var audioPage = (AudioSettingsPage)content.Content;
                var testButton = (Button)audioPage.FindName("buttonPlayerTest");
                var eventCheck = (CheckBox)audioPage.FindName("checkBoxWasapiLowLatency");
                var eventDescription = (TextBlock)audioPage.FindName("textWasapiLowLatencyDescription");
                var playerSampleRate = (ComboBox)audioPage.FindName("comboBoxPlayerSampleRate");
                var playerFormat = (ComboBox)audioPage.FindName("comboBoxPlayerFormat");
                var playerResamplingQuality = (ComboBox)audioPage.FindName("comboBoxPlayerResamplingQuality");
                var playerMixerThreadCount = (ComboBox)audioPage.FindName("comboBoxPlayerMixerThreadCount");
                var qualityDescription = (TextBlock)audioPage.FindName("textPlayerResamplingQualityDescription");
                var mixerThreadDescription = (TextBlock)audioPage.FindName("textPlayerMixerThreadCountDescription");
                var endpointFormat = (TextBlock)audioPage.FindName("textPlayerCapabilityFormat");
                var sharedRate = (TextBlock)audioPage.FindName("textPlayerCapabilityRate");

                Assert.AreEqual(nameof(SettingsDialogViewModel.PlayerSampleRateNames),
                    playerSampleRate.GetBindingExpression(ItemsControl.ItemsSourceProperty)?.ParentBinding.Path.Path);
                Assert.AreEqual(nameof(SettingsDialogViewModel.PlayerFormatNames),
                    playerFormat.GetBindingExpression(ItemsControl.ItemsSourceProperty)?.ParentBinding.Path.Path);
                Assert.AreEqual(nameof(SettingsDialogViewModel.AudioDeviceCapabilityFormatDescription),
                    endpointFormat.GetBindingExpression(TextBlock.TextProperty)?.ParentBinding.Path.Path);
                Assert.AreEqual(nameof(SettingsDialogViewModel.AudioDeviceCapabilityRateDescription),
                    sharedRate.GetBindingExpression(TextBlock.TextProperty)?.ParentBinding.Path.Path);
                Assert.AreEqual(nameof(SettingsDialogViewModel.SelectedPlayerSampleRate),
                    playerSampleRate.GetBindingExpression(Selector.SelectedValueProperty)?.ParentBinding.Path.Path);
                Assert.AreEqual(nameof(SettingsDialogViewModel.PlayerResamplingQualityNames),
                    playerResamplingQuality.GetBindingExpression(ItemsControl.ItemsSourceProperty)?.ParentBinding.Path.Path);
                Assert.AreEqual(nameof(SettingsDialogViewModel.PlayerResamplingQuality),
                    playerResamplingQuality.GetBindingExpression(Selector.SelectedValueProperty)?.ParentBinding.Path.Path);
                Assert.AreEqual(nameof(SettingsDialogViewModel.PlayerMixerThreadCountNames),
                    playerMixerThreadCount.GetBindingExpression(ItemsControl.ItemsSourceProperty)?.ParentBinding.Path.Path);
                Assert.AreEqual(nameof(SettingsDialogViewModel.PlayerMixerThreadCount),
                    playerMixerThreadCount.GetBindingExpression(Selector.SelectedValueProperty)?.ParentBinding.Path.Path);
                Assert.AreEqual(nameof(SettingsDialogViewModel.PlayerWASAPIParam),
                    eventCheck.GetBindingExpression(ToggleButton.IsCheckedProperty)?.ParentBinding.Path.Path);
                Assert.AreEqual("Resources.Device_setting_lowlatency_desc",
                    eventDescription.GetBindingExpression(TextBlock.TextProperty)?.ParentBinding.Path.Path);
                Assert.AreEqual("Resources.Device_setting_resampling_quality_desc",
                    qualityDescription.GetBindingExpression(TextBlock.TextProperty)?.ParentBinding.Path.Path);
                Assert.AreEqual("Resources.Device_setting_resampling_parallelism_desc",
                    mixerThreadDescription.GetBindingExpression(TextBlock.TextProperty)?.ParentBinding.Path.Path);
                Assert.AreEqual(Resources.Device_setting_lowlatency_desc, eventDescription.Text);
                Assert.AreEqual(Resources.Device_setting_resampling_quality_desc, qualityDescription.Text);
                Assert.AreEqual(Resources.Device_setting_resampling_parallelism_desc, mixerThreadDescription.Text);
                Assert.AreEqual(Visibility.Visible, eventCheck.Visibility);
                Assert.AreEqual(Visibility.Visible, eventDescription.Visibility);
                Assert.AreEqual(4, playerResamplingQuality.SelectedValue);
                Assert.AreEqual(2, playerMixerThreadCount.SelectedValue);
                playerMixerThreadCount.SelectedValue = 3;
                Materialize(window);
                Assert.AreEqual(3, owner.SettingDialog.PlayerMixerThreadCount);
                Assert.AreEqual(3, settings.PlayerMixerThreadCount, "独立した並列度は項目確定で現在値に反映します。");
                Assert.AreEqual(Resources.AudioDeviceTestStartButton, testButton.Content);
                Assert.AreEqual(nameof(SettingsDialogViewModel.AudioDeviceTestButtonContent),
                    testButton.GetBindingExpression(ContentControl.ContentProperty)?.ParentBinding.Path.Path);

                int savedDriverIndex = owner.SettingDialog.PlayerDriverIndex;
                var driverSelector = (ComboBox)audioPage.FindName("comboBoxPlayerDriver");
                ComboBox deviceSelector = FindLogicalDescendants<ComboBox>(audioPage).Single(comboBox =>
                    GetBindingPath(comboBox, Selector.SelectedItemProperty)
                        == nameof(SettingsDialogViewModel.SelectedPlayerDevice));
                Assert.AreEqual(SampleRate.SAMPLE_RATE_44100Hz, playerSampleRate.SelectedValue);
                Assert.AreEqual(SampleFormat.SAMPLE_INT_16BIT, playerFormat.SelectedValue);

                driverSelector.SelectedIndex = AudioDriverPolicy.IndexOf(AudioDriver.WasapiExclusive);
                Materialize(window);
                Assert.AreEqual(Visibility.Visible, eventCheck.Visibility);
                Assert.AreEqual(Visibility.Visible, eventDescription.Visibility);
                Assert.AreEqual(SampleRate.AUTO, owner.SettingDialog.PlayerSampleRate);
                Assert.AreEqual(SampleFormat.AUTO, owner.SettingDialog.PlayerFormat);
                foreach (string language in new[] { "en-US", "ja-JP", "en-US" })
                {
                    ResourceService.Current.ChangeCulture(language);
                    Materialize(window);
                    Assert.AreEqual(Resources.AudioOutputSelectionResetMessage, owner.SettingDialog.AudioOutputSelectionResetMessage);
                    SettingsStatusBanner reset = FindLogicalDescendants<SettingsStatusBanner>(audioPage).Single(control => GetBindingPath(control, ContentControl.ContentProperty) == nameof(SettingsDialogViewModel.AudioOutputSelectionResetMessage));
                    Assert.AreEqual(Resources.AudioOutputSelectionResetMessage, reset.Content);
                    Assert.AreEqual(SampleRate.AUTO, playerSampleRate.SelectedValue);
                    Assert.AreEqual(SampleFormat.AUTO, playerFormat.SelectedValue);
                }

                Assert.AreEqual(Visibility.Visible, playerSampleRate.Visibility);
                Assert.AreEqual(Visibility.Visible, playerFormat.Visibility);

                playerSampleRate.SelectedValue = SampleRate.SAMPLE_RATE_44100Hz;
                ResourceService.Current.ChangeCulture("ja-JP");
                Materialize(window);
                Assert.AreEqual(Resources.AudioSampleRateSelectionResetMessage, owner.SettingDialog.AudioOutputSelectionResetMessage);
                Assert.AreEqual(SampleRate.SAMPLE_RATE_44100Hz, playerSampleRate.SelectedValue);
                playerFormat.SelectedValue = SampleFormat.SAMPLE_INT_16BIT;
                Assert.AreEqual(SampleRate.SAMPLE_RATE_44100Hz, owner.SettingDialog.PlayerSampleRate);
                Assert.AreEqual(SampleFormat.SAMPLE_INT_16BIT, owner.SettingDialog.PlayerFormat);

                playerSampleRate.SelectedValue = null;
                playerFormat.SelectedValue = null;
                deviceSelector.SelectedItem = null;
                Materialize(window);
                Assert.AreEqual(SampleRate.SAMPLE_RATE_44100Hz, owner.SettingDialog.PlayerSampleRate);
                Assert.AreEqual(SampleFormat.SAMPLE_INT_16BIT, owner.SettingDialog.PlayerFormat);
                playerSampleRate.GetBindingExpression(Selector.SelectedValueProperty)?.UpdateTarget();
                playerFormat.GetBindingExpression(Selector.SelectedValueProperty)?.UpdateTarget();
                deviceSelector.GetBindingExpression(Selector.SelectedItemProperty)?.UpdateTarget();

                var formatItems = new Dictionary<SampleFormat, string>(owner.SettingDialog.PlayerFormatNames);
                playerFormat.SetCurrentValue(ItemsControl.ItemsSourceProperty, formatItems);
                playerFormat.GetBindingExpression(ItemsControl.ItemsSourceProperty)?.UpdateTarget();
                playerSampleRate.SelectedValue = SampleRate.SAMPLE_RATE_44100Hz;
                playerFormat.SelectedValue = SampleFormat.SAMPLE_INT_16BIT;
                driverSelector.GetBindingExpression(Selector.SelectedIndexProperty)?.UpdateTarget();
                deviceSelector.GetBindingExpression(Selector.SelectedItemProperty)?.UpdateTarget();
                Assert.AreEqual(SampleRate.SAMPLE_RATE_44100Hz, owner.SettingDialog.PlayerSampleRate);
                Assert.AreEqual(SampleFormat.SAMPLE_INT_16BIT, owner.SettingDialog.PlayerFormat);

                driverSelector.SelectedIndex = AudioDriverPolicy.IndexOf(AudioDriver.Asio);
                Materialize(window);
                Assert.AreEqual(SampleRate.AUTO, owner.SettingDialog.PlayerSampleRate);
                Assert.AreEqual(SampleFormat.AUTO, owner.SettingDialog.PlayerFormat);
                Assert.AreEqual(Visibility.Visible, playerSampleRate.Visibility);
                Assert.AreEqual(Visibility.Collapsed, playerFormat.Visibility);
                Assert.AreEqual(Visibility.Visible, endpointFormat.Visibility);
                Assert.AreEqual(Visibility.Collapsed, eventCheck.Visibility);
                Assert.AreEqual(Visibility.Collapsed, eventDescription.Visibility);
                Assert.AreEqual(Resources.AudioDeviceCapabilityNotQueried, endpointFormat.Text);
                owner.SettingDialog.PlayerDriverIndex = savedDriverIndex;
                Materialize(window);

                navigation.SelectedItem = window.FindName("navigationRecording");
                Materialize(window);
                var recordingPage = (RecordingSettingsPage)content.Content;
                var encoderSampleRate = (ComboBox)recordingPage.FindName("comboBoxEncoderSampleRate");
                var encoderFormat = (ComboBox)recordingPage.FindName("comboBoxEncoderFormat");
                Assert.AreEqual(nameof(SettingsDialogViewModel.EncoderSampleRateNames),
                    encoderSampleRate.GetBindingExpression(ItemsControl.ItemsSourceProperty)?.ParentBinding.Path.Path);
                Assert.AreEqual(nameof(SettingsDialogViewModel.EncoderFormatNames),
                    encoderFormat.GetBindingExpression(ItemsControl.ItemsSourceProperty)?.ParentBinding.Path.Path);
                Assert.IsFalse(((SettingsDialogViewModel)owner.SettingDialog).EncoderSampleRateNames
                    .ContainsKey(SampleRate.SAMPLE_RATE_384000Hz));
            }
            finally
            {
                window.CloseForOwnerShutdown();
                owner.SettingDialog.Dispose();
                if (previousLanguage == null) { Resources.Culture = null; }
                else { ResourceService.Current.ChangeCulture(previousLanguage.Name); }
            }
        });
    }

    /// <summary>encoder欠損時も実録音ページに保存済みMP3を表示し、明示WAVEの保存・再表示と、利用不能形式の拒否後の表示を確定値へ揃えます。</summary>
    /// <remarks>実BAMLのSelectedIndex双方向Binding、閉鎖時の遅延保存、変換前snapshotを接続して検査します。拒否条件の組合せは非Windowケースが担当し、実encoder検索・起動・変換は対象外です。</remarks>
    [TestMethod]
    public void RecordingPage_PreservesUnavailableSavedEncoderAndPersistsExplicitWaveAcrossReopen()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            string configPath = Path.Combine(TestSettingsFactory.CreateIsolatedSettingsDirectory(), "user.config");
            Settings settings = TestSettingsFactory.OpenSettings(configPath);
            settings.OperationModeLR2DB = false;
            settings.BMSRootPath = Path.GetTempPath();
            settings.StandaloneBmsRootPaths = Path.GetTempPath();
            settings.BMSInstallDir = Path.GetTempPath();
            settings.ScanBmsFilesOnStartup = false;
            settings.SkipInitPlaylistLoad = true;
            settings.ScoreSource = ActiveScoreSource.Lr2;
            settings.EnableBeatorajaBmtOutput = false;
            settings.Encoder = EncoderType.MP3_LAME;
            settings.EncoderSampleRate = SampleRate.AUTO;
            settings.EncoderFormat = SampleFormat.AUTO;
            settings.Save();
            byte[] savedMp3 = File.ReadAllBytes(configPath);
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(settings);
            owner.SettingDialog.Dispose();
            var dialogs = new SettingsDialogHarness.RecordingDialogService
            {
                MessageResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK)
            };
            var gateway = new SettingsAudioGateway(() => settings);
            using var dialog = new SettingsDialogViewModel(MainWindowViewModelTestFactory.GetComposition(owner).DatabaseScope,
                owner, owner.PlaylistWorkspace, owner.PlaylistWorkspace, owner.PlayHistory, owner.LibraryFolderTree,
                new TestSettingsDialogPlayerFactoryPort(), new TestSettingsDialogPlaybackRuntimePort(),
                owner.Lr2SongDbSyncWorkflow, new SettingsEditSession(settings), new ApplicationDataUninstallWorkflowOwner(dialogs, new Lr2ApplicationDataUninstallStore(MainWindowViewModelTestFactory.GetComposition(owner).DatabaseScope)),
                applicationLifetime: TestApplicationContext.CreateLifetime(),
                cultureCatalog: TestApplicationContext.CreateCultureCatalog(), schemaDialogs: dialogs,
                audioDeviceTestWorkflow: AudioDeviceTestWorkflowTestFactory.Create(),
                externalShellGateway: ExternalShellGatewayPolicy.Current,
                audioDeviceCatalog: new SettingsDialogHarness.WaveOnlyAudioDeviceCatalog(),
                audioSettingsGateway: gateway, uiScheduler: BeMusicSeeker.TestSupport.Components.TestUiScheduler.CreateDefault());
            SettingsWindow? window = null;
            System.Globalization.CultureInfo? previousLanguage = Resources.Culture;
            string languagePath = Path.Combine(ApplicationPathPolicy.Current.LanguageDirectory, "de-DE.json");
            byte[]? languageBackup = File.Exists(languagePath) ? File.ReadAllBytes(languagePath) : null;
            try
            {
                window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = dialog, PlaybackPanel = owner.PlaybackPanel };
                scope.ShowAndWaitForContentRendered(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationRecording");
                Materialize(window);
                var page = (RecordingSettingsPage)SettingsTabs.SelectedPage(window);
                var encoder = (ComboBox)page.FindName("comboBoxEncoder");
                Assert.IsTrue(BindingOperations.IsDataBound(encoder, Selector.SelectedIndexProperty));
                Assert.AreEqual((int)EncoderType.MP3_LAME, encoder.SelectedIndex, "実行ファイル欠損で保存済みMP3をWAVE表示へ変えません。");
                Assert.AreEqual(EncoderType.MP3_LAME, SelectedChartAudioConversionSettingsSnapshot.CreateCurrent(gateway.CaptureEncodingSettings()).Encoder);
                Assert.IsFalse(settings.Deferred.HasPending, "初期表示とsnapshot取得は遅延保存を要求しません。");
                CollectionAssert.AreEqual(savedMp3, File.ReadAllBytes(configPath));
                Assert.AreEqual(0, dialogs.MessageCount);
                Directory.CreateDirectory(Path.GetDirectoryName(languagePath) ?? throw new AssertFailedException("翻訳の親ディレクトリがありません。"));
                File.WriteAllText(languagePath, """{"_language_name":"Recording regression", "Auto":"Automatisch regression"}""");
                JsonLanguageCatalog.Invalidate("de-DE");
                JsonLanguageCatalog.InvalidateLanguages();
                var rate = (ComboBox)page.FindName("comboBoxEncoderSampleRate");
                var format = (ComboBox)page.FindName("comboBoxEncoderFormat");
                foreach (string language in new[] { "en-US", "de-DE", "ja-JP", "en-US" })
                {
                    ResourceService.Current.ChangeCulture(language);
                    Materialize(window);
                    string expectedAuto = language == "de-DE" ? "Automatisch regression" : Resources.Auto;
                    Assert.AreEqual(expectedAuto, rate.Items.Cast<KeyValuePair<SampleRate, string>>().Single(item => item.Key == SampleRate.AUTO).Value);
                    Assert.AreEqual(expectedAuto, format.Items.Cast<KeyValuePair<SampleFormat, string>>().Single(item => item.Key == SampleFormat.AUTO).Value);
                    Assert.AreEqual(SampleRate.AUTO, rate.SelectedValue);
                    Assert.AreEqual(SampleFormat.AUTO, format.SelectedValue);
                    var snapshot = SelectedChartAudioConversionSettingsSnapshot.CreateCurrent(gateway.CaptureEncodingSettings());
                    Assert.AreEqual(SampleRate.AUTO, snapshot.EncoderSampleRate);
                    Assert.AreEqual(SampleFormat.AUTO, snapshot.EncoderFormat);
                    Assert.AreEqual(expectedAuto, snapshot.SampleRateDisplayName);
                    Assert.AreEqual(expectedAuto, snapshot.SampleFormatDisplayName);
                    Assert.IsFalse(settings.Deferred.HasPending, "言語変更で録音条件の遅延保存を要求しません。");
                    CollectionAssert.AreEqual(savedMp3, File.ReadAllBytes(configPath));
                }

                encoder.SetCurrentValue(Selector.SelectedIndexProperty, (int)EncoderType.WAVE);
                Materialize(window);
                Assert.IsTrue(settings.Deferred.HasPending, "明示WAVE選択は遅延保存を要求します。");
                Assert.AreEqual(EncoderType.WAVE, settings.Encoder);
                Assert.AreEqual((int)EncoderType.WAVE, encoder.SelectedIndex);
                Assert.AreEqual(EncoderType.WAVE, SelectedChartAudioConversionSettingsSnapshot.CreateCurrent(gateway.CaptureEncodingSettings()).Encoder);
                CollectionAssert.AreEqual(savedMp3, File.ReadAllBytes(configPath));
                window.CloseFromPresentation();
                Assert.IsTrue(WaitForSettingsSave(window.ClosingSettingsSave));
                Settings saved = TestSettingsFactory.OpenSettings(configPath);
                Assert.AreEqual(EncoderType.WAVE, saved.Encoder);
                Assert.AreEqual(SampleRate.AUTO, saved.EncoderSampleRate);
                Assert.AreEqual(SampleFormat.AUTO, saved.EncoderFormat);

                window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = dialog, PlaybackPanel = owner.PlaybackPanel };
                scope.ShowAndWaitForContentRendered(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationRecording");
                Materialize(window);
                page = (RecordingSettingsPage)SettingsTabs.SelectedPage(window);
                encoder = (ComboBox)page.FindName("comboBoxEncoder");
                Assert.AreEqual((int)EncoderType.WAVE, encoder.SelectedIndex);
                Assert.IsFalse(settings.Deferred.HasPending, "再表示で保存を要求しません。");
                byte[] savedWave = File.ReadAllBytes(configPath);

                encoder.SetCurrentValue(Selector.SelectedIndexProperty, (int)EncoderType.AAC_NERO);
                Materialize(window);
                Assert.AreEqual(1, dialogs.MessageCount);
                Assert.AreEqual(string.Format(CultureInfo.CurrentCulture, Resources.Warn_EncoderExecutableNotFoundFormat, EncoderType.AAC_NERO.GetEncoderFileName()), dialogs.LastMessageText);
                Assert.IsTrue(BindingOperations.IsDataBound(encoder, Selector.SelectedIndexProperty));
                Assert.AreEqual((int)EncoderType.WAVE, encoder.SelectedIndex, "拒否candidateをcontrolに残しません。");
                Assert.AreEqual((int)EncoderType.WAVE, dialog.EncoderIndex);
                Assert.AreEqual(EncoderType.WAVE, settings.Encoder);
                Assert.AreEqual(EncoderType.WAVE, TestSettingsFactory.OpenSettings(configPath).Encoder);
                Assert.AreEqual(EncoderType.WAVE, SelectedChartAudioConversionSettingsSnapshot.CreateCurrent(gateway.CaptureEncodingSettings()).Encoder);
                Assert.IsFalse(settings.Deferred.HasPending, "利用不能な別形式の拒否は保存を要求しません。");
                CollectionAssert.AreEqual(savedWave, File.ReadAllBytes(configPath));
            }
            finally
            {
                try
                {
                    if (window?.IsVisible == true) { window.CloseForOwnerShutdown(); }
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(dialog.AudioSettingsCompletionTask, "recording-page-audio-cleanup");
                }
                finally
                {
                    try { TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.ShellShutdownWorkflow.RequestWindowCloseAsync(), "recording-page-owner-cleanup"); }
                    finally
                    {
                        if (languageBackup == null) { File.Delete(languagePath); }
                        else { File.WriteAllBytes(languagePath, languageBackup); }
                        JsonLanguageCatalog.Invalidate("de-DE");
                        JsonLanguageCatalog.InvalidateLanguages();
                        if (previousLanguage == null) { Resources.Culture = null; }
                        else { ResourceService.Current.ChangeCulture(previousLanguage.Name); }
                    }
                }
            }
        });
    }

    /// <summary>注入した排他機器の能力を実 Window に反映し、format で rate を狭めず、rate 選択時には不適合 format を AUTO へ戻す接続を確認します。</summary>
    [TestMethod]
    public void ExclusiveRateChoicesRemainIndependentFromFormatAndRealBindingResetsFormatToAuto()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Settings settings = TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = false;
                values.BMSRootPath = Path.GetTempPath();
                values.StandaloneBmsRootPaths = Path.GetTempPath();
                values.BMSInstallDir = Path.GetTempPath();
                values.PlayerSampleRate = SampleRate.AUTO;
                values.PlayerFormat = SampleFormat.AUTO;
                values.ScanBmsFilesOnStartup = false;
                values.SkipInitPlaylistLoad = true;
            });
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(settings);
            using BeMusicSeeker.ViewModels.SettingsDialogViewModel ownerSettingsLifetime = owner.SettingDialog;
            var queryApplied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var capabilityRuntime = new DelegateAudioDeviceCapabilityRuntime(request =>
                new AudioDeviceCapabilityResult(
                    request.Backend,
                    request.DeviceIdentity,
                    request.DeviceName,
                    AudioDeviceCapabilityStatus.Available,
                    [SampleRate.SAMPLE_RATE_44100Hz, SampleRate.SAMPLE_RATE_48000Hz],
                    [
                        new(SampleRate.SAMPLE_RATE_44100Hz, SampleFormat.SAMPLE_INT_16BIT, true),
                        new(SampleRate.SAMPLE_RATE_48000Hz, SampleFormat.SAMPLE_INT_24BIT, true)
                    ]));
            var workflow = new AudioDeviceTestWorkflowOwner(
                new NoOpAudioDeviceTestPlaybackPort(),
                new SuccessfulAudioDeviceTestRuntime(),
                capabilityRuntime,
                requestAdmission: new TestAudioDeviceTestRequestAdmission());
            var audioSettingsGateway = new TestAudioSettingsGateway
            {
                OutputSelection = new AudioOutputSelection(AudioDriver.WasapiExclusive, null, null)
            };
            IUiDialogService schemaDialogs = UndeclaredDialogs.Create();
            var dialog = new SettingsDialogViewModel(MainWindowViewModelTestFactory.GetComposition(owner).DatabaseScope,
                owner,
                owner.PlaylistWorkspace,
                owner.PlaylistWorkspace,
                owner.PlayHistory,
                owner.LibraryFolderTree,
                new TestSettingsDialogPlayerFactoryPort(),
                new TestSettingsDialogPlaybackRuntimePort(),
                owner.Lr2SongDbSyncWorkflow,
                new NoOpSettingsEditSession(settings), new ApplicationDataUninstallWorkflowOwner(schemaDialogs, new Lr2ApplicationDataUninstallStore(MainWindowViewModelTestFactory.GetComposition(owner).DatabaseScope)),
                schemaDialogs: schemaDialogs,
                applicationLifetime: TestApplicationContext.CreateLifetime(),
                cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                audioDeviceTestWorkflow: workflow,
                externalShellGateway: ExternalShellGatewayPolicy.Current,
                audioDeviceCatalog: new TestAudioDeviceCatalog(),
                audioSettingsGateway: audioSettingsGateway, uiScheduler: BeMusicSeeker.TestSupport.Components.TestUiScheduler.CreateDefault());
            dialog.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(SettingsDialogViewModel.PlayerSampleRateNames)
                    && dialog.PlayerSampleRateNames.ContainsKey(SampleRate.SAMPLE_RATE_48000Hz))
                {
                    queryApplied.TrySetResult();
                }
            };
            var window = new SettingsWindow(UndeclaredDialogs.Create())
            {
                DataContext = dialog,
                PlaybackPanel = owner.PlaybackPanel
            };
            try
            {
                scope.ShowAndWaitForContentRendered(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationAudio");
                Materialize(window);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(queryApplied.Task, "exclusive-audio-capability-query");

                var page = (AudioSettingsPage)SettingsTabs.SelectedPage(window);
                var rates = (ComboBox)page.FindName("comboBoxPlayerSampleRate");
                var formats = (ComboBox)page.FindName("comboBoxPlayerFormat");
                Assert.AreEqual(nameof(SettingsDialogViewModel.PlayerSampleRateNames),
                    rates.GetBindingExpression(ItemsControl.ItemsSourceProperty)?.ParentBinding.Path.Path);
                Assert.AreEqual(nameof(SettingsDialogViewModel.PlayerFormatNames),
                    formats.GetBindingExpression(ItemsControl.ItemsSourceProperty)?.ParentBinding.Path.Path);
                CollectionAssert.AreEquivalent(
                    new[] { SampleRate.AUTO, SampleRate.SAMPLE_RATE_44100Hz, SampleRate.SAMPLE_RATE_48000Hz },
                    rates.Items.OfType<KeyValuePair<SampleRate, string>>().Select(item => item.Key).ToArray());
                CollectionAssert.AreEquivalent(
                    new[] { SampleFormat.AUTO, SampleFormat.SAMPLE_INT_16BIT, SampleFormat.SAMPLE_INT_24BIT },
                    formats.Items.OfType<KeyValuePair<SampleFormat, string>>().Select(item => item.Key).ToArray());

                formats.SelectedValue = SampleFormat.SAMPLE_INT_24BIT;
                Materialize(window);
                Assert.AreEqual(SampleFormat.SAMPLE_INT_24BIT, dialog.PlayerFormat);
                Assert.AreEqual(SampleRate.AUTO, dialog.PlayerSampleRate);

                rates.SelectedValue = SampleRate.SAMPLE_RATE_44100Hz;
                Materialize(window);
                Assert.AreEqual(SampleRate.SAMPLE_RATE_44100Hz, dialog.PlayerSampleRate);
                Assert.AreEqual(SampleFormat.AUTO, dialog.PlayerFormat);
                Assert.AreEqual(SampleFormat.AUTO, formats.SelectedValue);
                CollectionAssert.AreEquivalent(
                    new[] { SampleFormat.AUTO, SampleFormat.SAMPLE_INT_16BIT },
                    formats.Items.OfType<KeyValuePair<SampleFormat, string>>().Select(item => item.Key).ToArray());
            }
            finally
            {
                if (window.IsVisible)
                {
                    window.CloseForOwnerShutdown();
                }
                dialog.Dispose();
                owner.SettingDialog.Dispose();
            }
        });
    }

    /// <summary>実 audio ページを表示して選択出力の照会が一回始まり、成功した能力結果を反映することを確認します。</summary>
    [TestMethod]
    public void VisibleAudioSettingsPageAutomaticallyQueriesTheSelectedOutput()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Settings settings = TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = false;
                values.BMSRootPath = Path.GetTempPath();
                values.StandaloneBmsRootPaths = Path.GetTempPath();
                values.BMSInstallDir = Path.GetTempPath();
                values.ScanBmsFilesOnStartup = false;
                values.SkipInitPlaylistLoad = true;
            });
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(settings);
            using BeMusicSeeker.ViewModels.SettingsDialogViewModel ownerSettingsLifetime = owner.SettingDialog;
            var queryApplied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int queryCount = 0;
            AudioDeviceCapabilityRequest? capturedRequest = null;
            var capabilityRuntime = new DelegateAudioDeviceCapabilityRuntime(request =>
            {
                capturedRequest = request;
                queryCount++;
                return new AudioDeviceCapabilityResult(
                    request.Backend,
                    request.DeviceIdentity,
                    request.DeviceName,
                    AudioDeviceCapabilityStatus.Available,
                    [SampleRate.SAMPLE_RATE_44100Hz]);
            });
            var workflow = new AudioDeviceTestWorkflowOwner(
                new NoOpAudioDeviceTestPlaybackPort(),
                new SuccessfulAudioDeviceTestRuntime(),
                capabilityRuntime,
                requestAdmission: new TestAudioDeviceTestRequestAdmission());
            IUiDialogService schemaDialogs = UndeclaredDialogs.Create();
            var dialog = new SettingsDialogViewModel(MainWindowViewModelTestFactory.GetComposition(owner).DatabaseScope,
                owner,
                owner.PlaylistWorkspace,
                owner.PlaylistWorkspace,
                owner.PlayHistory,
                owner.LibraryFolderTree,
                new TestSettingsDialogPlayerFactoryPort(),
                new TestSettingsDialogPlaybackRuntimePort(),
                owner.Lr2SongDbSyncWorkflow,
                new NoOpSettingsEditSession(settings), new ApplicationDataUninstallWorkflowOwner(schemaDialogs, new Lr2ApplicationDataUninstallStore(MainWindowViewModelTestFactory.GetComposition(owner).DatabaseScope)),
                schemaDialogs: schemaDialogs,
                applicationLifetime: TestApplicationContext.CreateLifetime(),
                cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                audioDeviceTestWorkflow: workflow,
                externalShellGateway: ExternalShellGatewayPolicy.Current,
                audioDeviceCatalog: new TestAudioDeviceCatalog(),
                audioSettingsGateway: new TestAudioSettingsGateway(), uiScheduler: BeMusicSeeker.TestSupport.Components.TestUiScheduler.CreateDefault());
            dialog.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(SettingsDialogViewModel.PlayerSampleRateNames)
                    && dialog.PlayerSampleRateNames.Count > 1)
                {
                    queryApplied.TrySetResult();
                }
            };
            var window = new SettingsWindow(UndeclaredDialogs.Create())
            {
                DataContext = dialog,
                PlaybackPanel = owner.PlaybackPanel
            };
            try
            {
                scope.ShowAndWaitForContentRendered(window);
                var navigation = (TabControl)window.FindName("settingsNavigation");
                navigation.SelectedItem = window.FindName("navigationAudio");
                Materialize(window);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(queryApplied.Task, "visible-audio-page-capability-query");

                Assert.AreEqual(1, queryCount);
                AudioDeviceCapabilityRequest request = capturedRequest
                    ?? throw new AssertFailedException("Visible audio page did not query the selected output.");
                Assert.AreEqual(AudioDriver.WasapiShared, request.Backend);
                Assert.IsNull(request.DeviceIdentity);
                Assert.IsNull(dialog.AudioDeviceCapabilityStatusMessage);
            }
            finally
            {
                if (window.IsVisible)
                {
                    window.CloseForOwnerShutdown();
                }
                dialog.Dispose();
                owner.SettingDialog.Dispose();
            }
        });
    }

    /// <summary>空の利用者 action 設定を実ページへ表示し、二種類の一覧を同じ子 editor へ接続して draft を変更しないことを確認します。</summary>
    [TestMethod]
    public void RightClickPageBindsTheChildEditorWithoutMutatingSettingsOnOpen()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = false;
                values.BMSRootPath = Path.GetTempPath();
                values.StandaloneBmsRootPaths = Path.GetTempPath();
                values.BMSInstallDir = Path.GetTempPath();
                values.ScanBmsFilesOnStartup = false;
                values.SkipInitPlaylistLoad = true;
                values.RightClickActionsJson = "{\"webActions\":[],\"programActions\":[]}";
            }));
            var window = new SettingsWindow(UndeclaredDialogs.Create())
            {
                DataContext = owner.SettingDialog,
                PlaybackPanel = owner.PlaybackPanel
            };
            try
            {
                Materialize(window);
                var navigation = (TabControl)window.FindName("settingsNavigation");
                SettingsPageHost content = SettingsTabs.PageHost(window);
                navigation.SelectedItem = window.FindName("navigationRightClick");
                Materialize(window);

                Assert.IsInstanceOfType<RightClickSettingsPage>(content.Content);
                Assert.AreSame(owner.SettingDialog, ((FrameworkElement)content.Content).DataContext);
                var page = (RightClickSettingsPage)content.Content;
                var webActions = (ListBox)page.FindName("webActionsListBox");
                var programActions = (ListBox)page.FindName("programActionsListBox");
                Assert.AreEqual(0, webActions.Items.Count);
                Assert.AreEqual(0, programActions.Items.Count);
                Assert.IsNotNull(owner.SettingDialog.RightClickActionSettingsEditor);
            }
            finally
            {
                try
                {
                    window.CloseForOwnerShutdown();
                }
                finally
                {
                    owner.SettingDialog.Dispose();
                }
            }
        });
    }

    /// <summary>新規 Web action の空の名前・URL に対して実 editor の Error と対応するリソースの案内が届くことを確認します。</summary>
    [TestMethod]
    public void RightClickPageMarksNewWebActionRequiredFieldsAsErrors()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = false;
                values.BMSRootPath = Path.GetTempPath();
                values.StandaloneBmsRootPaths = Path.GetTempPath();
                values.BMSInstallDir = Path.GetTempPath();
                values.ScanBmsFilesOnStartup = false;
                values.SkipInitPlaylistLoad = true;
                values.RightClickActionsJson = RightClickActionSettingsDefaults.SerializedJson;
            }));
            var window = new SettingsWindow(UndeclaredDialogs.Create())
            {
                DataContext = owner.SettingDialog,
                PlaybackPanel = owner.PlaybackPanel
            };
            try
            {
                Materialize(window);
                var navigation = (TabControl)window.FindName("settingsNavigation");
                SettingsPageHost content = SettingsTabs.PageHost(window);
                navigation.SelectedItem = window.FindName("navigationRightClick");
                Materialize(window);

                owner.SettingDialog.RightClickActionSettingsEditor.AddWebAction();
                Materialize(window);

                var page = (RightClickSettingsPage)content.Content;
                TextBox nameEditor = FindLogicalDescendants<TextBox>(page).Single(textBox =>
                    AutomationProperties.GetAutomationId(textBox) == "RightClickWebName");
                TextBox urlEditor = FindLogicalDescendants<TextBox>(page).Single(textBox =>
                    AutomationProperties.GetAutomationId(textBox) == "RightClickWebUrl");

                Assert.AreEqual(string.Empty, nameEditor.Text);
                Assert.AreEqual("Error", AutomationProperties.GetItemStatus(nameEditor));
                Assert.AreEqual(Resources.RightClick_name_required, AutomationProperties.GetHelpText(nameEditor));
                Assert.AreEqual(string.Empty, urlEditor.Text);
                Assert.AreEqual("Error", AutomationProperties.GetItemStatus(urlEditor));
                Assert.AreEqual(Resources.RightClick_url_required, AutomationProperties.GetHelpText(urlEditor));
            }
            finally
            {
                try
                {
                    window.CloseForOwnerShutdown();
                }
                finally
                {
                    owner.SettingDialog.Dispose();
                }
            }
        });
    }

    /// <summary>実追加・編集で名前と実行先のエラーを解消し、必須 placeholder 不足の案内を言語変更とページ再表示でも更新・保持し、有効入力で解除することを確認します。</summary>
    [TestMethod]
    public void RightClickPageShowsProgramValidationForAllFieldsAndRefreshesItAfterLanguageChange()
    {
        string previousCulture = Resources.Culture?.Name ?? "ja-JP";
        try
        {
            ResourceService.Current.ChangeCulture("en-US");
            TestUiDispatcherHost.Invoke(() =>
            {
                MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = false;
                values.BMSRootPath = Path.GetTempPath();
                values.StandaloneBmsRootPaths = Path.GetTempPath();
                values.BMSInstallDir = Path.GetTempPath();
                values.ScanBmsFilesOnStartup = false;
                values.SkipInitPlaylistLoad = true;
                values.RightClickActionsJson = "{\"webActions\":[],\"programActions\":[]}";
            }));
                var window = new SettingsWindow(UndeclaredDialogs.Create())
                {
                    DataContext = owner.SettingDialog,
                    PlaybackPanel = owner.PlaybackPanel
                };
                try
                {
                    Materialize(window);
                    var navigation = (TabControl)window.FindName("settingsNavigation");
                    SettingsPageHost content = SettingsTabs.PageHost(window);
                    navigation.SelectedItem = window.FindName("navigationRightClick");
                    Materialize(window);

                    var page = (RightClickSettingsPage)content.Content;
                    Button programAddButton = FindLogicalDescendants<Button>(page).Single(button =>
                        AutomationProperties.GetAutomationId(button) == "RightClickProgramAdd");
                    programAddButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, programAddButton));
                    Materialize(window);
                    page = (RightClickSettingsPage)content.Content;
                    TextBox nameEditor = FindLogicalDescendants<TextBox>(page).Single(textBox =>
                        AutomationProperties.GetAutomationId(textBox) == "RightClickProgramName");
                    TextBox executableEditor = FindLogicalDescendants<TextBox>(page).Single(textBox =>
                        AutomationProperties.GetAutomationId(textBox) == "RightClickProgramExecutable");
                    TextBox argumentsEditor = FindLogicalDescendants<TextBox>(page).Single(textBox =>
                        AutomationProperties.GetAutomationId(textBox) == "RightClickProgramArguments");

                    Assert.AreEqual(Resources.RightClick_name_required, AutomationProperties.GetHelpText(nameEditor));
                    Assert.AreEqual(Resources.RightClick_executable_required, AutomationProperties.GetHelpText(executableEditor));
                    Assert.AreEqual(string.Empty, AutomationProperties.GetHelpText(argumentsEditor));
                    Assert.AreEqual("Error", AutomationProperties.GetItemStatus(nameEditor));
                    Assert.AreEqual("Error", AutomationProperties.GetItemStatus(executableEditor));
                    Assert.IsTrue(executableEditor.IsReadOnly);

                    nameEditor.Text = "Viewer";
                    owner.SettingDialog.RightClickActionSettingsEditor.SelectedProgramAction
                        .SetExecutablePathFromPicker(@"C:\Tools\viewer.exe");
                    argumentsEditor.Text = "--fixed";
                    Materialize(window);
                    Assert.AreEqual(string.Empty, AutomationProperties.GetHelpText(nameEditor));
                    Assert.AreEqual(string.Empty, AutomationProperties.GetHelpText(executableEditor));
                    string expectedMissingPlaceholderMessage = string.Format(
                        CultureInfo.CurrentCulture,
                        Resources.RightClick_arguments_file_path_required,
                        "{filePath}");
                    Assert.AreEqual(expectedMissingPlaceholderMessage, AutomationProperties.GetHelpText(argumentsEditor));
                    string englishArgumentMessage = AutomationProperties.GetHelpText(argumentsEditor);

                    ResourceService.Current.ChangeCulture("ja-JP");
                    Materialize(window);
                    Assert.AreEqual(
                        string.Format(
                            CultureInfo.CurrentCulture,
                            Resources.RightClick_arguments_file_path_required,
                            "{filePath}"),
                        AutomationProperties.GetHelpText(argumentsEditor));
                    Assert.AreNotEqual(englishArgumentMessage, AutomationProperties.GetHelpText(argumentsEditor));

                    navigation.SelectedItem = window.FindName("navigationGeneral");
                    Materialize(window);
                    navigation.SelectedItem = window.FindName("navigationRightClick");
                    Materialize(window);
                    page = (RightClickSettingsPage)content.Content;
                    nameEditor = FindLogicalDescendants<TextBox>(page).Single(textBox =>
                        AutomationProperties.GetAutomationId(textBox) == "RightClickProgramName");
                    executableEditor = FindLogicalDescendants<TextBox>(page).Single(textBox =>
                        AutomationProperties.GetAutomationId(textBox) == "RightClickProgramExecutable");
                    argumentsEditor = FindLogicalDescendants<TextBox>(page).Single(textBox =>
                        AutomationProperties.GetAutomationId(textBox) == "RightClickProgramArguments");

                    Assert.AreEqual("Viewer", nameEditor.Text);
                    Assert.AreEqual(@"C:\Tools\viewer.exe", executableEditor.Text);
                    Assert.AreEqual("--fixed", argumentsEditor.Text);
                    Assert.AreEqual(
                        string.Format(
                            CultureInfo.CurrentCulture,
                            Resources.RightClick_arguments_file_path_required,
                            "{filePath}"),
                        AutomationProperties.GetHelpText(argumentsEditor));
                    Assert.AreEqual("Error", AutomationProperties.GetItemStatus(argumentsEditor));

                    argumentsEditor.Text = "{filePath}";
                    Materialize(window);
                    Assert.AreEqual("{filePath}", argumentsEditor.Text);
                    Assert.AreEqual(string.Empty, AutomationProperties.GetHelpText(argumentsEditor));
                    Assert.AreEqual(string.Empty, AutomationProperties.GetItemStatus(argumentsEditor));
                }
                finally
                {
                    window.CloseForOwnerShutdown();
                    owner.SettingDialog.Dispose();
                }
            });
        }
        finally
        {
            ResourceService.Current.ChangeCulture(previousCulture);
        }
    }

    /// <summary>支援技術で取得元を選び、不成立の候補をページ移動で保持します。取得元と連携ページの翻訳、およびBMTの既存選択肢を再作成せずに翻訳することも確認します。</summary>
    [TestMethod]
    public void ScoreSourceControlsKeepInvalidCandidateAcrossNavigationAndLocalizePlayerIntegration()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            string previousCulture = Resources.Culture?.Name ?? "ja-JP";
            MainWindowViewModel? owner = null;
            SettingsWindow? window = null;
            try
            {
                ResourceService.Current.ChangeCulture("en-US");
                owner = MainWindowViewModelTestFactory.Create(TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = false;
                values.BMSRootPath = Path.GetTempPath();
                values.StandaloneBmsRootPaths = Path.GetTempPath();
                values.BMSInstallDir = Path.GetTempPath();
                values.ScanBmsFilesOnStartup = false;
                values.SkipInitPlaylistLoad = true;
                values.ScoreSource = ActiveScoreSource.Lr2;
                values.EnableBeatorajaBmtOutput = false;
                values.RightClickActionsJson = RightClickActionSettingsDefaults.SerializedJson;
            }));
                window = new SettingsWindow(UndeclaredDialogs.Create())
                {
                    DataContext = owner.SettingDialog,
                    PlaybackPanel = owner.PlaybackPanel
                };
                Materialize(window);

                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationPlayerIntegration");
                Materialize(window);
                var playerPage = (FrameworkElement)SettingsTabs.SelectedPage(window);
                var navigation = (TabControl)window.FindName("settingsNavigation");
                var playerTab = (TabItem)window.FindName("navigationPlayerIntegration");
                Assert.AreEqual((int)SettingsCategory.PlayerIntegration, navigation.Items.IndexOf(playerTab));
                Assert.AreEqual(Resources.Player_integration, playerTab.Header);
                var lr2 = (RadioButton)playerPage.FindName("lr2ScoreSourceRadioButton");
                var beatoraja = (RadioButton)playerPage.FindName("beatorajaScoreSourceRadioButton");
                var player = (ComboBox)playerPage.FindName("beatorajaPlayerComboBox");
                SettingsSection source = FindLogicalDescendants<SettingsSection>(playerPage).First();
                TextBlock guidance = FindLogicalDescendants<TextBlock>(source).Single(element =>
                    element.GetBindingExpression(TextBlock.VisibilityProperty)?.ParentBinding.Path.Path == nameof(SettingsDialogViewModel.ShowLr2ScoreSourceGuidance));
                var hashMode = (ComboBox)playerPage.FindName("beatorajaHashOutputModeComboBox");
                var hashModeField = (SettingsField)playerPage.FindName("beatorajaHashOutputModeField");

                source.GetBindingExpression(HeaderedContentControl.HeaderProperty)?.UpdateTarget();
                hashMode.GetBindingExpression(ItemsControl.ItemsSourceProperty)?.UpdateTarget();
                hashModeField.GetBindingExpression(HeaderedContentControl.HeaderProperty)?.UpdateTarget();

                Assert.AreEqual(Resources.Score_and_play_history_source, source.Header);
                Assert.AreEqual(Resources.Beatoraja_bmt_hash_output_mode, hashModeField.Header);
                Assert.AreEqual(nameof(SettingsDialogViewModel.BeatorajaBmtHashOutputModeOption.DisplayName), hashMode.DisplayMemberPath);
                Assert.AreEqual(nameof(SettingsDialogViewModel.BeatorajaBmtHashOutputModeOption.Key), hashMode.SelectedValuePath);
                CollectionAssert.AreEquivalent(
                    owner.SettingDialog.BeatorajaBmtHashOutputModeOptions.ToArray(),
                    hashMode.Items.Cast<SettingsDialogViewModel.BeatorajaBmtHashOutputModeOption>().ToArray());
                SettingsDialogViewModel.BeatorajaBmtHashOutputModeOption[] englishOptions =
                    hashMode.Items.Cast<SettingsDialogViewModel.BeatorajaBmtHashOutputModeOption>().ToArray();
                AssertHashOptionDisplayNames(englishOptions);
                var displayNameNotifications = new HashSet<SettingsDialogViewModel.BeatorajaBmtHashOutputModeOption>();
                foreach (SettingsDialogViewModel.BeatorajaBmtHashOutputModeOption option in englishOptions)
                {
                    option.PropertyChanged += (_, args) =>
                    {
                        if (args.PropertyName == nameof(SettingsDialogViewModel.BeatorajaBmtHashOutputModeOption.DisplayName))
                        {
                            displayNameNotifications.Add(option);
                        }
                    };
                }

                Assert.AreEqual(true, lr2.IsChecked);
                Assert.AreEqual(false, beatoraja.IsChecked);
                Assert.AreEqual(Visibility.Visible, guidance.Visibility);
                Assert.AreEqual(Resources.Settings_lr2_score_source_requires_linked_mode, guidance.Text);
                Assert.IsFalse(player.IsEnabled);
                ((ISelectionItemProvider)new RadioButtonAutomationPeer(beatoraja)).Select();
                Materialize(window);
                Assert.AreEqual(ActiveScoreSource.Beatoraja, owner.SettingDialog.ScoreSource);
                Assert.AreEqual(true, beatoraja.IsChecked);
                Assert.AreEqual(false, lr2.IsChecked);
                Assert.AreEqual(Visibility.Collapsed, guidance.Visibility);
                Assert.IsTrue(player.IsEnabled);
                Assert.AreEqual(Resources.Error_InvalidBeatorajaRootPath, owner.SettingDialog.FieldReasons[SettingsDeficiencyField.BeatorajaRoot.ToString()]);
                navigation.SelectedItem = window.FindName("navigationGeneral");
                Materialize(window);
                Assert.IsInstanceOfType<GeneralSettingsPage>(SettingsTabs.SelectedPage(window));
                navigation.SelectedItem = playerTab;
                Materialize(window);
                Assert.AreSame(playerPage, SettingsTabs.SelectedPage(window));
                Assert.AreEqual(true, beatoraja.IsChecked);
                Assert.AreEqual(ActiveScoreSource.Lr2, MainWindowViewModelTestFactory.GetComposition(owner).StartupSettingsProvider().ScoreSource, "スコア候補を選ぶだけでは確定値を変更しません。");

                ResourceService.Current.ChangeCulture("ja-JP");
                Materialize(window);
                source.GetBindingExpression(HeaderedContentControl.HeaderProperty)?.UpdateTarget();
                hashModeField.GetBindingExpression(HeaderedContentControl.HeaderProperty)?.UpdateTarget();
                Assert.AreEqual(Resources.Player_integration, playerTab.Header);
                CollectionAssert.AreEquivalent(englishOptions, displayNameNotifications.ToArray());
                Assert.AreEqual(Resources.Score_and_play_history_source, source.Header);
                Assert.AreEqual(Resources.Beatoraja_bmt_hash_output_mode, hashModeField.Header);
                SettingsDialogViewModel.BeatorajaBmtHashOutputModeOption[] japaneseOptions =
                    hashMode.Items.Cast<SettingsDialogViewModel.BeatorajaBmtHashOutputModeOption>().ToArray();
                Assert.AreEqual(englishOptions.Length, japaneseOptions.Length);
                for (int index = 0; index < englishOptions.Length; index++)
                {
                    Assert.AreSame(englishOptions[index], japaneseOptions[index]);
                }
                AssertHashOptionDisplayNames(japaneseOptions);

                Materialize(window);
                Assert.AreEqual(ActiveScoreSource.Lr2, MainWindowViewModelTestFactory.GetComposition(owner).StartupSettingsProvider().ScoreSource, "スコア候補を選ぶだけでは確定値を変更しません。");
            }
            finally
            {
                window?.CloseForOwnerShutdown();
                owner?.SettingDialog.Dispose();
                ResourceService.Current.ChangeCulture(previousCulture);
            }
        });
    }

    /// <summary>一般の言語とプレイリストの URL・補完欄が正しい設定へ Binding され、URL は編集確定時に更新する接続を確認します。</summary>
    [TestMethod]
    public void GeneralAndPlaylistPagesExposeDistinctCompiledBindings()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = false;
                values.BMSRootPath = Path.GetTempPath();
                values.StandaloneBmsRootPaths = Path.GetTempPath();
                values.BMSInstallDir = Path.GetTempPath();
                values.ScanBmsFilesOnStartup = false;
                values.SkipInitPlaylistLoad = true;
            }));
            var window = new SettingsWindow(UndeclaredDialogs.Create())
            {
                DataContext = owner.SettingDialog,
                PlaybackPanel = owner.PlaybackPanel
            };
            try
            {
                Materialize(window);
                var navigation = (TabControl)window.FindName("settingsNavigation");
                SettingsPageHost content = SettingsTabs.PageHost(window);
                navigation.SelectedItem = window.FindName("navigationGeneral");
                Materialize(window);
                Assert.IsInstanceOfType<GeneralSettingsPage>(content.Content);
                Assert.AreSame(owner.SettingDialog, ((FrameworkElement)content.Content).DataContext);
                var language = (ComboBox)((FrameworkElement)content.Content).FindName("languageComboBox");
                Assert.AreEqual(nameof(SettingsDialogViewModel.Languages),
                    GetBindingPath(language, ItemsControl.ItemsSourceProperty));

                navigation.SelectedItem = window.FindName("navigationPlaylist");
                Materialize(window);
                Assert.IsInstanceOfType<PlaylistSettingsPage>(content.Content);
                Assert.AreSame(owner.SettingDialog, ((FrameworkElement)content.Content).DataContext);
                var tableListUrl = (TextBox)((FrameworkElement)content.Content).FindName("tableListUrlTextBox");
                var urlCompletion = (CheckBox)((FrameworkElement)content.Content).FindName("enablePlaylistUrlCompletionCheckBox");
                Binding? tableListUrlBinding = BindingOperations.GetBinding(tableListUrl, TextBox.TextProperty);
                Binding? urlCompletionBinding = BindingOperations.GetBinding(urlCompletion, ToggleButton.IsCheckedProperty);
                Assert.AreEqual(nameof(SettingsDialogViewModel.TableListURL), tableListUrlBinding?.Path?.Path);
                Assert.AreEqual(UpdateSourceTrigger.LostFocus, tableListUrlBinding?.UpdateSourceTrigger);
                Assert.AreEqual(nameof(SettingsDialogViewModel.EnablePlaylistUrlCompletion), urlCompletionBinding?.Path?.Path);
            }
            finally
            {
                try
                {
                    window.CloseForOwnerShutdown();
                }
                finally
                {
                    owner.SettingDialog.Dispose();
                }
            }
        });
    }

    /// <summary>各プレイヤーの見出しとセクション間隔が揃い、LR2の再同期とプレイログをそれぞれの項目から操作できることを確認します。</summary>
    [TestMethod]
    public void PlayerIntegrationGroupsMaintenanceActionsUnderPlayerHeadings()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create();
            var window = new SettingsWindow(UndeclaredDialogs.Create())
            {
                DataContext = owner.SettingDialog,
                PlaybackPanel = owner.PlaybackPanel
            };
            try
            {
                Materialize(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationGeneral");
                Materialize(window);
                var general = (GeneralSettingsPage)SettingsTabs.SelectedPage(window);
                Assert.IsFalse(FindLogicalDescendants<Button>(general).Any(button =>
                    GetBindingPath(button, ContentControl.ContentProperty) == "Resources.Lr2_song_db_sync_data_resync"));
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationPlayerIntegration");
                Materialize(window);
                var page = (PlayerIntegrationSettingsPage)SettingsTabs.SelectedPage(window);
                Button resyncButton = FindLogicalDescendants<Button>(page).Single(button =>
                    GetBindingPath(button, ContentControl.ContentProperty) == "Resources.Lr2_song_db_sync_data_resync");
                SettingsStatusBanner schemaBanner = FindLogicalDescendants<SettingsStatusBanner>(page).Single(banner =>
                    GetBindingPath(banner, ContentControl.ContentProperty) == nameof(SettingsDialogViewModel.Lr2PlayHistorySchemaStatusText));
                Button schemaButton = FindLogicalDescendants<Button>(page).Single(button =>
                    GetBindingPath(button, ContentControl.ContentProperty) == nameof(SettingsDialogViewModel.Lr2PlayHistorySchemaInstallOrRepairButtonText));

                SettingsSection[] sections = ((StackPanel)page.Content).Children.OfType<SettingsSection>().ToArray();
                CollectionAssert.AreEqual(
                    new[] { Resources.Score_and_play_history_source, Resources.PlayerNameLr2, Resources.PlaylistLampViewer_source_beatoraja, Resources.PlayerNameBmz },
                    sections.Select(section => section.Header?.ToString()).ToArray());
                var sectionMargin = (Thickness)page.FindResource("App.Layout.SectionMargin");
                foreach (SettingsSection section in sections)
                {
                    Assert.AreEqual(sectionMargin, section.Margin, section.Header?.ToString());
                }

                SettingsField resyncField = FindNearestSettingsField(resyncButton);
                SettingsField schemaField = FindNearestSettingsField(schemaBanner);
                Assert.AreSame(sections[1], FindNearestSettingsSection(resyncButton));
                Assert.AreSame(sections[1], FindNearestSettingsSection(schemaBanner));
                Assert.AreSame(schemaField, FindNearestSettingsField(schemaButton));
                Assert.AreEqual(Resources.Lr2_song_db_sync_data_resync, resyncField.Header);
                Assert.AreEqual(Resources.Lr2_play_history_schema_label, schemaField.Header);
            }
            finally
            {
                try
                {
                    window.CloseForOwnerShutdown();
                }
                finally
                {
                    owner.SettingDialog.Dispose();
                }
            }
        });
    }

    /// <summary>実履歴 preset editor が MD5 対応表と別の見出しに属し、二重見出しや説明の重複を表示しないことを確認します。</summary>
    [TestMethod]
    public void PlayHistoryPresetEditorUsesItsOwnLocalizedSectionOutsideMd5Mapping()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create();
            var window = new SettingsWindow(UndeclaredDialogs.Create())
            {
                DataContext = owner.SettingDialog,
                PlaybackPanel = owner.PlaybackPanel
            };
            try
            {
                Materialize(window);
                var navigation = (TabControl)window.FindName("settingsNavigation");
                SettingsPageHost content = SettingsTabs.PageHost(window);
                navigation.SelectedItem = window.FindName("navigationPlaylist");
                Materialize(window);
                var page = (PlaylistSettingsPage)content.Content;
                var presetList = (ListBox)page.FindName("playHistoryPresetList");
                SettingsListEditor presetEditor = FindLogicalDescendants<SettingsListEditor>(page).Single(editor =>
                    FindLogicalDescendants<ListBox>(editor).Any(list => ReferenceEquals(list, presetList)));
                SettingsSection? presetSection = FindNearestSettingsSection(presetEditor);
                SettingsSection md5Section = FindLogicalDescendants<SettingsSection>(page).Single(section =>
                    GetBindingPath(section, HeaderedContentControl.HeaderProperty) == "Resources.Playlist_md5_url_mapping_tsv_uri");

                Assert.IsNotNull(presetSection);
                Assert.AreNotSame(md5Section, presetSection);
                Assert.IsFalse(string.IsNullOrWhiteSpace(presetSection!.Header?.ToString()));
                Assert.AreEqual("Resources.Play_history_folder_display_preset",
                    GetBindingPath(presetSection!, HeaderedContentControl.HeaderProperty));
                Assert.IsTrue(string.IsNullOrWhiteSpace(presetEditor.Header?.ToString()),
                    "The preset section owns the heading; the nested list editor must not duplicate it.");
                Assert.IsTrue(string.IsNullOrWhiteSpace(presetEditor.Description?.ToString()),
                    "The preset section owns the description; the nested list editor must not duplicate it.");
            }
            finally
            {
                try
                {
                    window.CloseForOwnerShutdown();
                }
                finally
                {
                    owner.SettingDialog.Dispose();
                }
            }
        });
    }

    /// <summary>保存済みルートを実一覧へ表示して追加・選択解除を配送し、言語変更で操作文言を更新しながら対象を保持することを確認します。</summary>
    [TestMethod]
    [DataRow("en-US")]
    [DataRow("fr-FR")]
    [DataRow("ja-JP")]
    [DataRow("ko-KR")]
    [DataRow("zh-CN")]
    [DataRow("zh-TW")]
    public void StandaloneBmsRootsUseLocalizedListAddAndRemoveBindings(string culture)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            string previousCulture = Resources.Culture?.Name ?? "ja-JP";
            string scope = Path.Combine(CaseWorkspace.RootDirectory, "bemusicseeker-settings-roots-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scope);
            string firstRoot = Path.Combine(scope, "first");
            string secondRoot = Path.Combine(scope, "second");
            string addedRoot = Path.Combine(scope, "added");
            Directory.CreateDirectory(firstRoot);
            Directory.CreateDirectory(secondRoot);
            Directory.CreateDirectory(addedRoot);
            MainWindowViewModel? owner = null;
            SettingsWindow? window = null;
            try
            {
                ResourceService.Current.ChangeCulture(culture);
                owner = MainWindowViewModelTestFactory.Create(TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = false;
                values.BMSRootPath = firstRoot;
                values.StandaloneBmsRootPaths = string.Join(Environment.NewLine, firstRoot, secondRoot);
                values.BMSInstallDir = firstRoot;
                values.ScanBmsFilesOnStartup = false;
                values.SkipInitPlaylistLoad = true;
            }));
                window = new SettingsWindow(UndeclaredDialogs.Create())
                {
                    DataContext = owner.SettingDialog,
                    PlaybackPanel = owner.PlaybackPanel
                };
                Materialize(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationGeneral");
                Materialize(window);
                var page = (FrameworkElement)SettingsTabs.SelectedPage(window);
                var roots = (ListBox)page.FindName("bmsSearchRootPathListBox");
                Assert.AreEqual(2, roots.Items.Count);
                Assert.AreEqual(nameof(SettingsDialogViewModel.AvailableBMSDirectories),
                    roots.GetBindingExpression(ItemsControl.ItemsSourceProperty)?.ParentBinding.Path?.Path);
                var add = (Button)page.FindName("addBmsSearchRootButton");
                var remove = (Button)page.FindName("removeBmsSearchRootButton");
                Assert.AreEqual(Resources.Add_BMSDirectory, add.Content);
                Assert.AreEqual(Resources.Remove_BMSDirectory, remove.Content);

                owner.SettingDialog.AddBmsSearchRootPathsAsync([addedRoot]).GetAwaiter().GetResult();
                Materialize(window);
                Assert.AreEqual(3, roots.Items.Count);
                Assert.IsTrue(roots.Items.Cast<string>().Any(path => string.Equals(path, addedRoot, StringComparison.OrdinalIgnoreCase)));

                roots.SelectedItem = secondRoot;
                Materialize(window);
                remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, remove));
                TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.SettingDialog.SettingsOperationCompletionTask, "compiled-bms-removal-terminal");
                Materialize(window);
                Assert.IsFalse(roots.Items.Cast<string>().Any(path => string.Equals(path, secondRoot, StringComparison.OrdinalIgnoreCase)));

                var field = (SettingsField)page.FindName("replacementInstallField");
                var replacement = (ComboBox)page.FindName("replacementInstallComboBox");
                Assert.IsFalse(owner.SettingDialog.RequiresReplacementBmsInstallDir);
                roots.SelectedItem = firstRoot;
                remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, remove));
                TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.SettingDialog.SettingsOperationCompletionTask, "compiled-install-root-removal");
                Materialize(window);
                Assert.AreEqual(Visibility.Visible, ((FrameworkElement)field.Parent).Visibility);
                Assert.AreEqual(Resources.Settings_replacement_install, field.Header);
                Assert.AreEqual(firstRoot, owner.SettingDialog.RemovedBmsInstallDir);
                Assert.AreEqual(Resources.Settings_replacement_install_required, field.ValidationMessage);
                Assert.AreEqual("Error", field.ValidationStatus);
                Assert.AreEqual("Error", AutomationProperties.GetItemStatus(replacement));
                Assert.AreEqual(replacement.FindResource("App.ErrorTextBrush"), replacement.BorderBrush);
                field.ApplyTemplate();
                var validationText = (TextBlock)field.Template.FindName("ValidationText", field);
                Assert.AreEqual(field.FindResource("App.ErrorTextBrush"), validationText.Foreground);
                Assert.AreSame(replacement.FindResource("SettingsValidatedComboBoxStyle"), replacement.Style);
                replacement.SelectedItem = addedRoot;
                Materialize(window);
                Assert.AreEqual(string.Empty, field.ValidationMessage);
                Assert.AreEqual(firstRoot, owner.SettingDialog.BMSInstallDir);
                Assert.AreEqual(firstRoot, owner.SettingDialog.RemovedBmsInstallDir);
                roots.SelectedItem = addedRoot;
                remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, remove));
                TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.SettingDialog.SettingsOperationCompletionTask, "compiled-last-root-removal");
                Materialize(window);
                Assert.AreEqual(Resources.Settings_replacement_install_empty, field.ValidationMessage);
                Assert.IsFalse(owner.SettingDialog.CanConfirmBmsRoots);
                owner.SettingDialog.CancelBmsRoots();
                Materialize(window);
                Assert.IsFalse(owner.SettingDialog.RequiresReplacementBmsInstallDir);
                Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)field.Parent).Visibility);
                CollectionAssert.AreEquivalent(new[] { firstRoot, secondRoot }, roots.Items.Cast<string>().ToArray());
                Assert.AreEqual(firstRoot, owner.SettingDialog.BMSInstallDir);
                ResourceService.Current.ChangeCulture("ja-JP");
                Materialize(window);
                Assert.AreEqual(Resources.Add_BMSDirectory, add.Content);
                Assert.AreEqual(Resources.Remove_BMSDirectory, remove.Content);
            }
            finally
            {
                try
                {
                    window?.CloseForOwnerShutdown();
                }
                finally
                {
                    owner?.SettingDialog.Dispose();
                }
                ResourceService.Current.ChangeCulture(previousCulture);
                Directory.Delete(scope, recursive: true);
            }
        });
    }

    /// <summary>実backup/restoreとschema・撤去・明示音声テストは単一操作中に無効表示と入口拒否でpicker・確認・通知を始めません。録音の独立保存とページ移動を維持し、終端後のbackup/restoreだけ既存の所有pickerへ一回配送します。</summary>
    [TestMethod]
    public void BackupPageCompiledActionsUseSettingsOwnerForSaveAndRestore()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            MainWindowViewModel? owner = null;
            SettingsWindow? window = null;
            var dialogs = new PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService
            {
                ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.No)
            };
            dialogs.SaveFilePickerResults.Enqueue(new UiSaveFilePickerResult(UiDialogStatus.CancelledByUser));

            try
            {
                owner = MainWindowViewModelTestFactory.Create();
                window = new SettingsWindow(dialogs)
                {
                    DataContext = owner.SettingDialog,
                    PlaybackPanel = owner.PlaybackPanel,
                    PlaylistWorkspace = owner.PlaylistWorkspace
                };
                Materialize(window);

                var navigation = (TabControl)window.FindName("settingsNavigation");
                SettingsPageHost content = SettingsTabs.PageHost(window);

                navigation.SelectedItem = window.FindName("navigationBackup");
                Materialize(window);
                var backupPage = (BackupSettingsPage)content.Content;
                var backupButtons = FindLogicalDescendants<Button>(backupPage).ToList();
                Button backupButton = backupButtons.Single(button =>
                    GetBindingPath(button, ContentControl.ContentProperty) == "Resources.Backup_playlist");
                Button restoreButton = backupButtons.Single(button =>
                    GetBindingPath(button, ContentControl.ContentProperty) == "Resources.Backup_restore_playlist");
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Task operation = owner.SettingDialog.RunSettingsOperationAsync(() => release.Task);
                Task terminal = owner.SettingDialog.SettingsOperationCompletionTask;
                try
                {
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.IsFalse(backupButton.IsEnabled);
                    Assert.IsFalse(restoreButton.IsEnabled);
                    backupButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, backupButton));
                    restoreButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, restoreButton));
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(window.HandleInstallOrRepairLr2PlayHistorySchemaAsync(), "busy-schema-install");
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(window.HandleUninstallLr2PlayHistorySchemaAsync(), "busy-schema-remove");
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(window.HandleApplicationDataUninstallAsync(), "busy-application-uninstall");
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.SettingDialog.RunAudioDeviceTestAsync(), "busy-audio-test");
                    Assert.IsFalse(owner.SettingDialog.IsAudioDeviceTestInProgress);
                    Assert.IsFalse(owner.SettingDialog.IsAudioDeviceTestAvailable);
                    navigation.SelectedItem = window.FindName("navigationAdvanced");
                    Materialize(window);
                    var advanced = (AdvancedSettingsPage)content.Content;
                    Button[] dangerButtons = FindLogicalDescendants<Button>(advanced).Where(button =>
                        GetBindingPath(button, ContentControl.ContentProperty) is "Resources.Settings_uninstall_application_data" or "Resources.Lr2_play_history_schema_uninstall")
                        .ToArray();
                    Assert.AreEqual(2, dangerButtons.Length);
                    Assert.IsTrue(dangerButtons.All(button => !button.IsEnabled));
                    float quality = owner.SettingDialog.EncoderQuality == 0.5f ? 0.6f : 0.5f;
                    owner.SettingDialog.EncoderQuality = quality;
                    Assert.AreEqual(quality, owner.SettingDialog.EncoderQuality);
                    Assert.AreSame(terminal, owner.SettingDialog.SettingsOperationCompletionTask);
                    Assert.IsFalse(terminal.IsCompleted);
                    Assert.AreEqual(0, dialogs.SaveFilePickerRequests.Count);
                    Assert.IsNull(dialogs.LastConfirmationRequest);
                    navigation.SelectedItem = window.FindName("navigationBackup");
                    Materialize(window);
                }
                finally
                {
                    release.TrySetResult();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(operation, "compiled-busy-operation-terminal");
                }
                Assert.IsTrue(backupButton.IsEnabled);
                Assert.IsTrue(restoreButton.IsEnabled);
                backupButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, backupButton));
                restoreButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, restoreButton));
                TestUiDispatcherHost.ProcessQueuedPresentation();

                Assert.AreEqual(1, dialogs.SaveFilePickerRequests.Count);
                UiSaveFilePickerRequest saveRequest = dialogs.SaveFilePickerRequests.Single();
                Assert.AreSame(window, saveRequest.Owner);
                Assert.AreEqual("BeMusicSeeker_backup.sql", saveRequest.FileName);
                Assert.AreEqual(".sql", saveRequest.DefaultExtension);
                Assert.AreEqual(BeMusicSeeker.Properties.Resources.Sql_file_exts, saveRequest.Filter);
                Assert.IsTrue(saveRequest.AddExtension);
                Assert.AreSame(window, dialogs.LastConfirmationRequest.Owner);

            }
            finally
            {
                try
                {
                    window?.CloseForOwnerShutdown();
                }
                finally
                {
                    owner?.SettingDialog.Dispose();
                }
            }
        });
    }

    /// <summary>
    /// 実BAMLの詳細設定ページで、通信の各テキスト欄を欄ごとに異なる値でEnterとフォーカス移動に分けて確定し、
    /// 各値の保存と無効な入力での検証表示を確認します。配布ページ上限の見出し・説明・入力名が、表示中の言語切替で更新されることも確認します。
    /// </summary>
    /// <remarks>
    /// 欄の特定は既存の自動化識別子で行い、Enterは <c>PreviewKeyDown</c>、フォーカス移動は <c>LostFocus</c> の実イベントをそのTextBoxへ送ります。
    /// 欄の取り違え（別の設定への配線）、Enterとフォーカス移動の接続漏れ、検証結果の接続漏れを検出します。条件の網羅はVMの系列が分担します。
    /// </remarks>
    [TestMethod]
    public void AdvancedPageNetworkFieldsCommitWithEnterAndFocusLossAndShowRangeError()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            using var files = new SettingsFiles();
            CultureInfo? previousCulture = Resources.Culture;
            MainWindowViewModel? owner = null;
            SettingsWindow? window = null;
            try
            {
                ResourceService.Current.ChangeCulture("en-US");
                Settings values = TestSettingsFactory.OpenSettings(files.Path);
                owner = MainWindowViewModelTestFactory.Create(values);
                window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = owner.SettingDialog, PlaybackPanel = owner.PlaybackPanel };
                scope.ShowAndWaitForContentRendered(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationAdvanced");
                Materialize(window);
                var page = (AdvancedSettingsPage)SettingsTabs.SelectedPage(window);
                string[] ids =
                [
                    "NetworkExternalTableSyncMaxConcurrency",
                    "NetworkUrlDownloadMaxFileSize",
                    "NetworkUrlDownloadIdleTimeout",
                    "NetworkExternalTableRequestTimeout",
                    "NetworkExternalTableHtmlLimit",
                    "NetworkExternalTableJsonLimit",
                    "NetworkBmsCollectionConcurrency",
                    "NetworkPlaylistUrlImportConcurrency",
                    "NetworkUrlDownloadPageLimit",
                    "NetworkUrlDownloadHostConcurrency",
                    "NetworkBmsSearchRequestInterval"
                ];
                TextBox[] boxes = [.. ids.Select(id => FindNetworkEditor(page, id))];
                int[] inputs = [5, 2048, 45, 900, 3, 200, 6, 8, 23, 4, 599];
                for (int index = 0; index < boxes.Length; index++)
                {
                    boxes[index].Text = inputs[index].ToString(CultureInfo.InvariantCulture);
                    if (index % 2 == 0) { CommitWithEnter(boxes[index]); } else { CommitWithFocusLoss(boxes[index]); }
                    Materialize(window);
                }
                Assert.AreEqual(5, values.ExternalTableSyncMaxConcurrency);
                Assert.AreEqual(2048, values.UrlDownloadMaxFileSizeMiB);
                Assert.AreEqual(45, values.UrlDownloadIdleTimeoutSeconds);
                Assert.AreEqual(900, values.ExternalTableRequestTimeoutSeconds);
                Assert.AreEqual(3, values.ExternalTableHtmlLimitMiB);
                Assert.AreEqual(200, values.ExternalTableJsonLimitMiB);
                Assert.AreEqual(6, values.BmsCollectionConcurrency);
                Assert.AreEqual(8, values.PlaylistUrlImportConcurrency);
                Assert.AreEqual(23, values.UrlDownloadPageLimitMiB);
                Assert.AreEqual(4, values.UrlDownloadHostConcurrency);
                Assert.AreEqual(599, values.BmsSearchRequestIntervalMilliseconds);
                Assert.IsTrue(WaitForSettingsSave(values.Deferred.FlushAsync()));
                Settings reread = TestSettingsFactory.OpenSettings(files.Path);
                Assert.AreEqual(23, reread.UrlDownloadPageLimitMiB);
                Assert.AreEqual(4, reread.UrlDownloadHostConcurrency);
                Assert.AreEqual(599, reread.BmsSearchRequestIntervalMilliseconds);

                TextBox intervalBox = boxes[10];
                SettingsField intervalField = FindNearestSettingsField(intervalBox);
                Assert.AreEqual("Warning", intervalField.ValidationStatus);
                Assert.AreEqual(Resources.Network_bmssearch_interval_warning, intervalField.ValidationMessage);
                Assert.AreEqual("Warning", AutomationProperties.GetItemStatus(intervalBox));
                Assert.AreEqual(Resources.Network_bmssearch_interval_warning, AutomationProperties.GetHelpText(intervalBox));
                Assert.AreEqual(Resources.Network_bmssearch_interval_label, AutomationProperties.GetName(intervalBox));
                Assert.AreEqual(Resources.Network_bmssearch_interval_unit, ((StackPanel)intervalField.Content).Children.OfType<TextBlock>().Single().Text);
                TextBox hostBox = boxes[9];
                SettingsField hostField = FindNearestSettingsField(hostBox);
                Assert.AreEqual(string.Empty, hostField.ValidationStatus);
                Assert.AreEqual(Resources.Network_url_download_host_concurrency_label, AutomationProperties.GetName(hostBox));
                Assert.AreEqual(Resources.Network_collection_concurrency_unit, ((StackPanel)hostField.Content).Children.OfType<TextBlock>().Single().Text);

                TextBox manual = boxes[7];
                Assert.AreEqual(Resources.Network_playlist_url_import_concurrency_label, AutomationProperties.GetName(manual));
                Assert.AreEqual(string.Empty, FindNearestSettingsField(manual).ValidationStatus);
                manual.Text = "17";
                CommitWithEnter(manual);
                Materialize(window);
                Assert.AreEqual("Error", FindNearestSettingsField(manual).ValidationStatus);
                Assert.AreEqual(string.Format(Resources.Network_setting_range_error_format, 1, 16), FindNearestSettingsField(manual).ValidationMessage);
                Assert.AreEqual(8, values.PlaylistUrlImportConcurrency);

                boxes[2].Text = "4";
                CommitWithEnter(boxes[2]);
                Materialize(window);
                SettingsField field = FindNearestSettingsField(boxes[2]);
                Assert.AreEqual("Error", field.ValidationStatus);
                Assert.AreEqual(string.Format(Resources.Network_setting_range_error_format, 5, 600), field.ValidationMessage);
                Assert.AreEqual("4", boxes[2].Text, "入力文字列を保持します。");
                Assert.AreEqual(45, values.UrlDownloadIdleTimeoutSeconds, "無効な入力は保存しません。");

                TextBox collection = boxes[6];
                SettingsField collectionField = FindNearestSettingsField(collection);
                Assert.AreEqual("Warning", collectionField.ValidationStatus);
                Assert.AreEqual(Resources.Network_collection_concurrency_warning, collectionField.ValidationMessage);
                Assert.AreEqual("Warning", AutomationProperties.GetItemStatus(collection));
                Assert.AreEqual(Resources.Network_collection_concurrency_warning, AutomationProperties.GetHelpText(collection));
                Assert.AreEqual(Resources.Network_collection_concurrency_label, AutomationProperties.GetName(collection));
                Assert.AreEqual(Resources.Network_collection_concurrency_unit, ((StackPanel)collectionField.Content).Children.OfType<TextBlock>().Single().Text);
                Assert.AreEqual("Error", field.ValidationStatus, "収集の警告は他の欄の入力エラーから独立します。");

                TextBox pageLimit = boxes[8];
                SettingsField pageLimitField = FindNearestSettingsField(pageLimit);
                Assert.AreEqual(Resources.Network_url_download_page_limit_label, pageLimitField.Header);
                Assert.AreEqual(Resources.Network_url_download_page_limit_label, AutomationProperties.GetName(pageLimit));
                Assert.AreEqual(Resources.Network_url_download_page_limit_description, pageLimitField.Description);
                Assert.AreEqual(Resources.Network_unit_mib, ((StackPanel)pageLimitField.Content).Children.OfType<TextBlock>().Single().Text);
                string englishLabel = AutomationProperties.GetName(pageLimit);
                string englishDescription = pageLimitField.Description;
                string englishIntervalWarning = intervalField.ValidationMessage;
                pageLimit.Text = "513";
                CommitWithFocusLoss(pageLimit);
                Materialize(window);
                Assert.AreEqual("Error", pageLimitField.ValidationStatus);
                Assert.AreEqual(string.Format(Resources.Network_setting_range_error_format, 1, 512), pageLimitField.ValidationMessage);
                Assert.AreEqual("513", pageLimit.Text);
                Assert.AreEqual(23, values.UrlDownloadPageLimitMiB);
                Assert.IsFalse(values.Deferred.HasPending, "範囲外の入力は保存を要求しません。");

                ResourceService.Current.ChangeCulture("ja-JP");
                Materialize(window);
                Assert.AreEqual(Resources.Network_url_download_page_limit_label, pageLimitField.Header);
                Assert.AreEqual(Resources.Network_url_download_page_limit_label, AutomationProperties.GetName(pageLimit));
                Assert.AreEqual(Resources.Network_url_download_page_limit_description, pageLimitField.Description);
                Assert.AreNotEqual(englishLabel, AutomationProperties.GetName(pageLimit));
                Assert.AreNotEqual(englishDescription, pageLimitField.Description);
                Assert.AreEqual(string.Format(Resources.Network_setting_range_error_format, 1, 512), pageLimitField.ValidationMessage);
                Assert.AreEqual(Resources.Network_bmssearch_interval_warning, intervalField.ValidationMessage, "言語を切り替えると警告文も切り替わります。");
                Assert.AreEqual(Resources.Network_bmssearch_interval_warning, AutomationProperties.GetHelpText(intervalBox));
                Assert.AreNotEqual(englishIntervalWarning, intervalField.ValidationMessage);
            }
            finally
            {
                try
                {
                    window?.CloseForOwnerShutdown();
                }
                finally
                {
                    try
                    {
                        owner?.SettingDialog.Dispose();
                    }
                    finally
                    {
                        if (previousCulture == null) { Resources.Culture = null; }
                        else { ResourceService.Current.ChangeCulture(previousCulture.Name); }
                    }
                }
            }
        });
    }

    /// <summary>
    /// 実BAMLの一時フォルダ欄が、Enter・フォーカス移動・フォルダ選択で保存へ接続し、無効入力で欄をErrorにして保存値を保ち、
    /// 確定後にだけ現在使用中の場所を示し、退避中だけ警告を示すこと、自動整理のチェックボックスと手動削除のボタンが設定と操作へ接続することを確認します。
    /// </summary>
    /// <remarks>
    /// 欄の取り違え、確定イベントの接続漏れ、検証表示の接続漏れ、表示の条件の取り違えを検出します。検査条件の網羅はVMの系列が分担します。
    /// </remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AdvancedPageTempDirectoryCommitsWithEnterFocusLossAndPickerAndShowsLocation(bool fallback)
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            using var files = new SettingsFiles();
            string root = SettingsMediaTestFixture.CreateTemporaryRoot(CaseWorkspace);
            string enterDirectory = Directory.CreateDirectory(Path.Combine(root, "enter")).FullName;
            string focusDirectory = Directory.CreateDirectory(Path.Combine(root, "focus")).FullName;
            string pickedDirectory = Directory.CreateDirectory(Path.Combine(root, "picked")).FullName;
            string effectiveRoot = Path.Combine(root, "effective");
            CultureInfo? previousCulture = Resources.Culture;
            MainWindowViewModel? owner = null;
            SettingsWindow? window = null;
            try
            {
                ResourceService.Current.ChangeCulture("en-US");
                Settings values = TestSettingsFactory.OpenSettings(files.Path);
                var resolution = new BeMusicSeeker.Runtime.TemporaryDirectoryResolution(
                    fallback ? Path.Combine(root, "unusable") : null, effectiveRoot, fallback ? new IOException("denied") : null);
                var dialogs = new RecordingRootDialogService();
                owner = MainWindowViewModelTestFactory.Create(values,
                    applicationLifetime: TestApplicationContext.CreateLifetime(firstStartup: false, Task.FromResult(resolution)), dialogs: dialogs);
                window = new SettingsWindow(dialogs) { DataContext = owner.SettingDialog, PlaybackPanel = owner.PlaybackPanel };
                scope.ShowAndWaitForContentRendered(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationAdvanced");
                Materialize(window);
                var page = (AdvancedSettingsPage)SettingsTabs.SelectedPage(window);
                var picker = (SettingsPathPicker)page.FindName("tempDirectoryPathPicker");
                TextBox editor = SettingsWindowTestFixture.FindDescendants<TextBox>(picker).First();
                Button browse = SettingsWindowTestFixture.FindDescendants<Button>(picker).Single();

                Assert.AreEqual(string.Empty, values.TempDirectoryPath);
                var location = (SettingsStatusBanner)page.FindName("tempDirectoryCurrentLocationBanner");
                var warning = (SettingsStatusBanner)page.FindName("tempDirectoryFallbackWarningBanner");
                Assert.IsTrue(((string)location.Content).Contains(effectiveRoot, StringComparison.Ordinal), "現在使用中の場所は確定結果のルートを示します。");
                Assert.AreEqual(fallback, !string.IsNullOrEmpty((string)warning.Content), "警告は退避中だけ示します。");

                editor.Text = enterDirectory;
                CommitWithEnter(editor);
                Materialize(window);
                Assert.AreEqual(enterDirectory, values.TempDirectoryPath);
                Assert.AreEqual(string.Empty, picker.ValidationStatus);

                editor.Text = focusDirectory;
                CommitWithFocusLoss(editor);
                Materialize(window);
                Assert.AreEqual(focusDirectory, values.TempDirectoryPath);
                Assert.IsTrue(((string)location.Content).Contains(effectiveRoot, StringComparison.Ordinal), "保存しても現在使用中の場所は変わりません。");

                editor.Text = Path.Combine(root, "missing");
                CommitWithEnter(editor);
                Materialize(window);
                Assert.AreEqual("Error", picker.ValidationStatus);
                Assert.AreEqual(Resources.TempDirectory_error_not_found, picker.ValidationMessage);
                Assert.AreEqual(focusDirectory, values.TempDirectoryPath, "拒否した入力は保存しません。");

                editor.Text = "relative";
                CommitWithEnter(editor);
                Materialize(window);
                Assert.AreEqual(Resources.TempDirectory_error_not_absolute, picker.ValidationMessage);
                Assert.AreEqual(focusDirectory, values.TempDirectoryPath);

                dialogs.FolderResults.Enqueue(new UiFolderPickerResult(UiDialogStatus.CancelledByUser, []));
                ClickButton(browse);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.SettingDialog.SettingsOperationCompletionTask, "tempdir-picker-cancel");
                Materialize(window);
                Assert.AreEqual(focusDirectory, values.TempDirectoryPath, "取消では値を変えません。");

                dialogs.FolderResults.Enqueue(new UiFolderPickerResult(UiDialogStatus.Accepted, [pickedDirectory]));
                ClickButton(browse);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.SettingDialog.SettingsOperationCompletionTask, "tempdir-picker-accept");
                Materialize(window);
                Assert.AreEqual(pickedDirectory, values.TempDirectoryPath);
                Assert.AreEqual(string.Empty, picker.ValidationStatus, "有効な確定でエラーが消えます。");
                Assert.IsTrue(dialogs.FolderRequests.All(request => ReferenceEquals(window, request.Owner)));

                var autoClean = (CheckBox)page.FindName("autoCleanTempDirectoryCheckBox");
                var cleanUp = (Button)page.FindName("cleanUpTemporaryFilesButton");
                Assert.IsTrue(autoClean.IsChecked);
                Assert.IsFalse(cleanUp.IsEnabled);
                autoClean.IsChecked = false;
                Materialize(window);
                Assert.IsFalse(values.AutoCleanTempDirectory);
                Assert.IsTrue(cleanUp.IsEnabled);
                ClickButton(cleanUp);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.SettingDialog.SettingsOperationCompletionTask, "tempdir-cleanup");
                Assert.AreEqual(Resources.TempDirectory_cleanup_not_ready, dialogs.MessageRequests.Single().MessageBoxText,
                    "ボタンは標準構成の目録へ一回だけ届き、ライブラリがない間は理由を案内します。");
            }
            finally
            {
                try { window?.CloseForOwnerShutdown(); }
                finally
                {
                    try { owner?.SettingDialog.Dispose(); }
                    finally
                    {
                        if (previousCulture == null) { Resources.Culture = null; }
                        else { ResourceService.Current.ChangeCulture(previousCulture.Name); }
                        Directory.Delete(root, recursive: true);
                    }
                }
            }
        });
    }

    /// <summary>
    /// 実BAMLの通信欄で上下操作が入力値を1だけ変え、確定値と遅延保存へ接続します。
    /// 並列数の保存に失敗しても有効な最新値と警告を表示し、保存の再試行後に最新値を再読込みできます。
    /// 範囲端・無効文字列での増減、無効入力と警告の混同、フォーカス外のホイールの横取りを検出します。
    /// 通信欄はいずれも通常のテキスト欄と同じ高さで、増減ボタンが欄の枠の内側に上下に収まり、文字の表示領域がボタンの左で終わることも確認します。
    /// ボタンで欄が高くなる誤り、ボタンが欄の外へ出る誤り、テキスト欄に覆われて押せない誤り、数字がボタンに隠れる誤りを検出します。
    /// </summary>
    /// <remarks>フォーカス外は実際のWPF入力経路、フォーカス中は同じ入力アダプターのフォーカス入力を使います。共通ホストではOSフォーカスを取得しません。</remarks>
    [TestMethod]
    public void AdvancedPageNetworkSpinnersUseDraftAndWheelRespectsKeyboardFocus()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            using var files = new SettingsFiles();
            Settings values = TestSettingsFactory.OpenSettings(files.Path);
            using var harness = SettingsDialogHarness.Create(values);
            var window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = harness.Dialog };
            try
            {
                scope.ShowAndWaitForContentRendered(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationAdvanced");
                Materialize(window);
                var page = (AdvancedSettingsPage)SettingsTabs.SelectedPage(window);
                SettingsIntegerInput[] inputs = FindLogicalDescendants<SettingsIntegerInput>(page).ToArray();
                foreach (SettingsIntegerInput input in inputs)
                {
                    AssertSpinnerButtonsFitInsideEditor(input);
                }
                foreach (SettingsIntegerInput input in inputs)
                {
                    TextBox editor = GetSpinnerEditor(input);
                    editor.SetCurrentValue(TextBox.TextProperty, "  11  ");
                    ClickButton((Button)input.FindName("IncreaseButton"));
                    Assert.AreEqual("12", editor.Text, input.EditorAutomationId);
                    ClickButton((Button)input.FindName("DecreaseButton"));
                    Assert.AreEqual("11", editor.Text, input.EditorAutomationId);
                }
                Assert.IsTrue(WaitForSettingsSave(values.Deferred.FlushAsync()));
                Settings saved = TestSettingsFactory.OpenSettings(files.Path);
                Assert.AreEqual(11, saved.ExternalTableSyncMaxConcurrency);
                Assert.AreEqual(11, saved.UrlDownloadMaxFileSizeMiB);
                Assert.AreEqual(11, saved.UrlDownloadPageLimitMiB);
                Assert.AreEqual(11, saved.UrlDownloadIdleTimeoutSeconds);
                Assert.AreEqual(11, saved.ExternalTableRequestTimeoutSeconds);
                Assert.AreEqual(11, saved.ExternalTableHtmlLimitMiB);
                Assert.AreEqual(11, saved.ExternalTableJsonLimitMiB);
                Assert.AreEqual(11, saved.BmsCollectionConcurrency);
                Assert.AreEqual(11, saved.PlaylistUrlImportConcurrency);
                Assert.AreEqual(11, saved.UrlDownloadHostConcurrency);
                Assert.AreEqual(11, saved.BmsSearchRequestIntervalMilliseconds);

                SettingsIntegerInput spinner = inputs.Single(input => input.EditorAutomationId == "NetworkBmsCollectionConcurrency");
                TextBox collection = GetSpinnerEditor(spinner);
                SettingsField field = FindNearestSettingsField(collection);
                var increase = (Button)spinner.FindName("IncreaseButton");
                collection.SetCurrentValue(TextBox.TextProperty, "15");
                ClickButton(increase);
                ClickButton(increase);
                Materialize(window);
                Assert.AreEqual("16", collection.Text);
                Assert.AreEqual(16, values.BmsCollectionConcurrency);
                Assert.AreEqual("Warning", field.ValidationStatus);
                Assert.AreEqual(Resources.Network_collection_concurrency_warning, field.ValidationMessage);

                collection.SetCurrentValue(TextBox.TextProperty, "invalid");
                ClickButton((Button)spinner.FindName("DecreaseButton"));
                Assert.AreEqual("invalid", collection.Text);
                Assert.AreEqual(16, values.BmsCollectionConcurrency);
                CommitWithEnter(collection);
                Materialize(window);
                Assert.AreEqual("Error", field.ValidationStatus);
                Assert.AreEqual(string.Format(Resources.Network_setting_range_error_format, 1, 16), field.ValidationMessage);
                Assert.AreEqual("invalid", collection.Text);

                collection.SetCurrentValue(TextBox.TextProperty, "2");
                ClickButton((Button)spinner.FindName("DecreaseButton"));
                ClickButton((Button)spinner.FindName("DecreaseButton"));
                Assert.AreEqual("1", collection.Text);
                Assert.AreEqual(1, values.BmsCollectionConcurrency);

                collection.SetCurrentValue(TextBox.TextProperty, "6");
                var unfocusedWheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120)
                {
                    RoutedEvent = Mouse.PreviewMouseWheelEvent,
                    Source = collection
                };
                Assert.IsFalse(collection.IsKeyboardFocused);
                collection.RaiseEvent(unfocusedWheel);
                Assert.IsFalse(unfocusedWheel.Handled, "フォーカス外のホイールをページに渡します。");
                ScrollViewer body = SettingsTabs.Body(window);
                body.ScrollToTop();
                Materialize(window);
                unfocusedWheel.RoutedEvent = Mouse.MouseWheelEvent;
                collection.RaiseEvent(unfocusedWheel);
                Materialize(window);
                Assert.IsTrue(body.VerticalOffset > 0, "フォーカス外では同じホイール入力で本文がスクロールします。");
                Assert.AreEqual("6", collection.Text);
                Assert.AreEqual(1, values.BmsCollectionConcurrency);

                Assert.IsTrue(spinner.ApplyWheel(editorHasFocus: true, delta: -120));
                Materialize(window);
                Assert.AreEqual("5", collection.Text);
                Assert.AreEqual(5, values.BmsCollectionConcurrency);
                Assert.IsTrue(WaitForSettingsSave(values.Deferred.FlushAsync()));
                Assert.AreEqual(5, TestSettingsFactory.OpenSettings(files.Path).BmsCollectionConcurrency);
                Assert.AreEqual(string.Empty, field.ValidationStatus);
                Assert.AreEqual(string.Empty, field.ValidationMessage);

                // 直前の保存値5に対し入力途中の7から8への増加を要求し、実ファイルの置換だけを妨げます。
                using (File.Open(files.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    collection.SetCurrentValue(TextBox.TextProperty, "7");
                    ClickButton(increase);
                    Materialize(window);
                    Assert.IsFalse(WaitForSettingsSave(values.Deferred.FlushAsync()));
                    Materialize(window);
                    Assert.AreEqual("8", collection.Text, "保存失敗後も有効な最新値を表示します。");
                    Assert.AreEqual(8, values.BmsCollectionConcurrency);
                    Assert.AreEqual("Warning", field.ValidationStatus);
                }
                Assert.IsTrue(values.Deferred.HasFailure);
                Assert.AreEqual(5, TestSettingsFactory.OpenSettings(files.Path).BmsCollectionConcurrency);

                Assert.IsTrue(WaitForSettingsSave(values.Deferred.FlushAsync()));
                Assert.IsFalse(values.Deferred.HasFailure);
                Assert.AreEqual(8, TestSettingsFactory.OpenSettings(files.Path).BmsCollectionConcurrency);
            }
            finally
            {
                window.CloseForOwnerShutdown();
            }
        });
    }

    /// <summary>
    /// 実BAMLの収集元一覧で、保存済みの順と有効性を表示し、選択した行を右の上下ボタンで一つずつ移して収集元の項目だけを保存することを確認します。
    /// 上下ボタンは未選択・先頭・末尾で無効になり、移動後も同じ行を選択します。端に達して押したボタンが無効になると、フォーカスは動かした行へ移ります。
    /// チェックのクリックと行でのSpaceは有効性を1回だけ切り替え、クリックした行を選択します。
    /// 保存失敗後も行の順序とチェック表示を保ち、保存の再試行後に最新の内容を再読込みできます。
    /// 無効行の移動を失う誤り、選択の喪失、別の行の移動、保存失敗時の巻き戻し、並列数への波及、切替えの重複を検出します。
    /// </summary>
    /// <remarks>
    /// 閉じて開き直した設定の全無効と操作スナップショットはCoreが担当し、ここでは編集中の実テンプレートと保存の接続を確認します。
    /// 共通ホストではOSフォーカスを取得しないため、フォーカスの移動は論理フォーカスで確認します。
    /// </remarks>
    [TestMethod]
    public void AdvancedPageCollectionSourceListMovesSelectedRowAndPersistsToggles()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            using var files = new SettingsFiles();
            Settings values = TestSettingsFactory.OpenSettings(files.Path);
            values.Commit((nameof(Settings.BmsCollectionSources), "Urls,-GingerRush,Konmai,-BmsSearch,Lr2Ir"));
            using var harness = SettingsDialogHarness.Create(values);
            var window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = harness.Dialog };
            try
            {
                scope.ShowAndWaitForContentRendered(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationAdvanced");
                Materialize(window);
                var page = (AdvancedSettingsPage)SettingsTabs.SelectedPage(window);
                ListBox sourceList = FindCollectionSourceList(page);
                Button moveUp = FindCollectionSourceMoveButton(page, "NetworkCollectionSourceMoveUp");
                Button moveDown = FindCollectionSourceMoveButton(page, "NetworkCollectionSourceMoveDown");

                CollectionAssert.AreEqual(new[] { "Urls", "GingerRush", "Konmai", "BmsSearch", "Lr2Ir" }, GetDisplayedSourceIds(sourceList));
                CollectionAssert.AreEqual(new bool?[] { true, false, true, false, true },
                    Enumerable.Range(0, 5).Select(index => GetSourceCheckBox(sourceList, index).IsChecked).ToArray());
                Assert.AreEqual(SelectionMode.Single, sourceList.SelectionMode);

                Assert.IsNull(sourceList.SelectedItem, "開いた直後は未選択です。");
                AssertMoveAvailability(moveUp, moveDown, up: false, down: false, "未選択");
                SelectSourceRow(window, sourceList, 0);
                AssertMoveAvailability(moveUp, moveDown, up: false, down: true, "先頭");
                SelectSourceRow(window, sourceList, 2);
                AssertMoveAvailability(moveUp, moveDown, up: true, down: true, "中間");
                SelectSourceRow(window, sourceList, 4);
                AssertMoveAvailability(moveUp, moveDown, up: true, down: false, "末尾");

                // 無効な行を先頭へ移します。押した「上へ」が無効になるため、フォーカスは動かした行へ移ります。
                object gingerRush = sourceList.Items[1];
                SelectSourceRow(window, sourceList, 1);
                SetLogicalFocus(moveUp);
                ClickButton(moveUp);
                Materialize(window);
                CollectionAssert.AreEqual(new[] { "GingerRush", "Urls", "Konmai", "BmsSearch", "Lr2Ir" }, GetDisplayedSourceIds(sourceList));
                Assert.AreSame(gingerRush, sourceList.SelectedItem, "移動後も同じ行を選択します。");
                Assert.AreEqual(false, GetSourceCheckBox(sourceList, 0).IsChecked);
                Assert.AreEqual("-GingerRush,Urls,Konmai,-BmsSearch,Lr2Ir", values.BmsCollectionSources);
                AssertMoveAvailability(moveUp, moveDown, up: false, down: true, "先頭へ移動後");
                AssertLogicalFocusWithin(GetSourceRow(sourceList, 0), "先頭に達した行");

                // 続けて「下へ」を2回押します。ボタンが有効な間は、フォーカスは押したボタンに残ります。
                SetLogicalFocus(moveDown);
                ClickButton(moveDown);
                ClickButton(moveDown);
                Materialize(window);
                CollectionAssert.AreEqual(new[] { "Urls", "Konmai", "GingerRush", "BmsSearch", "Lr2Ir" }, GetDisplayedSourceIds(sourceList));
                Assert.AreSame(gingerRush, sourceList.SelectedItem);
                Assert.AreSame(moveDown, FocusManager.GetFocusedElement(FocusManager.GetFocusScope(moveDown)), "有効なままのボタンにフォーカスを残します。");
                Assert.AreEqual("Urls,Konmai,-GingerRush,-BmsSearch,Lr2Ir", values.BmsCollectionSources);

                // 末尾の一つ前から「下へ」で末尾に達すると、フォーカスは動かした行へ移ります。
                object bmsSearch = sourceList.Items[3];
                SelectSourceRow(window, sourceList, 3);
                SetLogicalFocus(moveDown);
                ClickButton(moveDown);
                Materialize(window);
                CollectionAssert.AreEqual(new[] { "Urls", "Konmai", "GingerRush", "Lr2Ir", "BmsSearch" }, GetDisplayedSourceIds(sourceList));
                Assert.AreSame(bmsSearch, sourceList.SelectedItem);
                AssertMoveAvailability(moveUp, moveDown, up: true, down: false, "末尾へ移動後");
                AssertLogicalFocusWithin(GetSourceRow(sourceList, 4), "末尾に達した行");

                // 選択していない行のチェックをクリックすると、有効性を切り替えてその行を選択します。
                object konmai = sourceList.Items[1];
                ClickSourceCheckBox(GetSourceCheckBox(sourceList, 1));
                Materialize(window);
                Assert.AreEqual(false, GetSourceCheckBox(sourceList, 1).IsChecked);
                Assert.AreSame(konmai, sourceList.SelectedItem, "チェックした行を選択します。");
                Assert.AreEqual("Urls,-Konmai,-GingerRush,Lr2Ir,-BmsSearch", values.BmsCollectionSources);

                // 行へのSpaceは有効性を1回だけ切り替えます。
                PressSpaceOnSourceRow(GetSourceRow(sourceList, 2));
                Materialize(window);
                Assert.AreEqual(true, GetSourceCheckBox(sourceList, 2).IsChecked);
                Assert.IsTrue(WaitForSettingsSave(values.Deferred.FlushAsync()));
                Settings saved = TestSettingsFactory.OpenSettings(files.Path);
                Assert.AreEqual("Urls,-Konmai,GingerRush,Lr2Ir,-BmsSearch", saved.BmsCollectionSources);
                Assert.AreEqual(5, saved.BmsCollectionConcurrency, "収集元の操作は並列数を保存しません。");

                using (File.Open(files.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    ClickSourceCheckBox(GetSourceCheckBox(sourceList, 0));
                    SelectSourceRow(window, sourceList, 1);
                    ClickButton(moveUp);
                    Assert.IsFalse(WaitForSettingsSave(values.Deferred.FlushAsync()));
                    Materialize(window);
                    CollectionAssert.AreEqual(new[] { "Konmai", "Urls", "GingerRush", "Lr2Ir", "BmsSearch" }, GetDisplayedSourceIds(sourceList));
                    Assert.AreEqual(false, GetSourceCheckBox(sourceList, 1).IsChecked, "保存失敗後も最新のチェック状態を表示します。");
                }
                Assert.IsTrue(values.Deferred.HasFailure);
                Assert.AreEqual(saved.BmsCollectionSources, TestSettingsFactory.OpenSettings(files.Path).BmsCollectionSources);
                Assert.IsTrue(WaitForSettingsSave(values.Deferred.FlushAsync()));
                Assert.IsFalse(values.Deferred.HasFailure);
                Assert.AreEqual("-Konmai,-Urls,GingerRush,Lr2Ir,-BmsSearch", TestSettingsFactory.OpenSettings(files.Path).BmsCollectionSources);
            }
            finally
            {
                window.CloseForOwnerShutdown();
            }
        });
    }

    /// <summary>
    /// 実BAMLの音源ファイルの照合順で、保存済みの順を表示し、選択した行を上下ボタンで一つずつ移して保存すること、「既定に戻す」で既定の順へ戻すことを確認します。
    /// 上下ボタンは未選択・先頭・末尾で、「既定に戻す」は既定の順のときに無効です。移動と復帰の後も同じ行を選択し、無効になったボタンのフォーカスは選択した行（なければ一覧）へ移ります。
    /// 別の行の移動、行の選択の喪失、並びと保存値の不一致、無効なボタンへのフォーカスの残留を検出します。
    /// </summary>
    [TestMethod]
    public void AdvancedPageAudioCandidateOrderMovesSelectedRowResetsAndPersists()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            using var files = new SettingsFiles();
            Settings values = TestSettingsFactory.OpenSettings(files.Path);
            values.Commit((nameof(Settings.AudioCandidateOrder), "Mp3,Wav,Written,Ogg,Flac"));
            using var harness = SettingsDialogHarness.Create(values);
            var window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = harness.Dialog };
            try
            {
                scope.ShowAndWaitForContentRendered(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationAdvanced");
                Materialize(window);
                var page = (AdvancedSettingsPage)SettingsTabs.SelectedPage(window);
                ListBox list = FindLogicalDescendants<ListBox>(page).Single(item => AutomationProperties.GetAutomationId(item) == "AudioCandidateOrder");
                Button moveUp = FindCollectionSourceMoveButton(page, "AudioCandidateMoveUp");
                Button moveDown = FindCollectionSourceMoveButton(page, "AudioCandidateMoveDown");
                Button reset = FindCollectionSourceMoveButton(page, "AudioCandidateReset");
                string written = Resources.AudioCandidateOrder_written;

                CollectionAssert.AreEqual(new[] { ".mp3", ".wav", written, ".ogg", ".flac" }, DisplayedNames());
                Assert.IsNull(list.SelectedItem, "開いた直後は未選択です。");
                AssertMoveAvailability(moveUp, moveDown, up: false, down: false, "未選択");
                Assert.IsTrue(reset.IsEnabled);

                // 書かれた名前の行を先頭まで移します。
                object row = list.Items[2];
                SelectSourceRow(window, list, 2);
                AssertMoveAvailability(moveUp, moveDown, up: true, down: true, "中間");
                SetLogicalFocus(moveUp);
                ClickButton(moveUp);
                Assert.AreSame(moveUp, FocusManager.GetFocusedElement(FocusManager.GetFocusScope(moveUp)), "有効なままのボタンにフォーカスを残します。");
                ClickButton(moveUp);
                Materialize(window);
                CollectionAssert.AreEqual(new[] { written, ".mp3", ".wav", ".ogg", ".flac" }, DisplayedNames());
                Assert.AreSame(row, list.SelectedItem, "移動後も同じ行を選択します。");
                Assert.AreEqual("Written,Mp3,Wav,Ogg,Flac", values.AudioCandidateOrder);
                AssertMoveAvailability(moveUp, moveDown, up: false, down: true, "先頭へ移動後");
                AssertLogicalFocusWithin(GetSourceRow(list, 0), "先頭に達した行");

                // 末尾の一つ前から「下へ」で末尾に達します。
                SelectSourceRow(window, list, 3);
                SetLogicalFocus(moveDown);
                ClickButton(moveDown);
                Materialize(window);
                Assert.AreEqual("Written,Mp3,Wav,Flac,Ogg", values.AudioCandidateOrder);
                AssertMoveAvailability(moveUp, moveDown, up: true, down: false, "末尾へ移動後");
                AssertLogicalFocusWithin(GetSourceRow(list, 4), "末尾に達した行");
                Assert.IsTrue(WaitForSettingsSave(values.Deferred.FlushAsync()));
                Assert.AreEqual("Written,Mp3,Wav,Flac,Ogg", TestSettingsFactory.OpenSettings(files.Path).AudioCandidateOrder);

                object ogg = list.SelectedItem;
                SetLogicalFocus(reset);
                ClickButton(reset);
                Materialize(window);
                CollectionAssert.AreEqual(new[] { written, ".ogg", ".wav", ".flac", ".mp3" }, DisplayedNames());
                Assert.AreSame(ogg, list.SelectedItem, "既定に戻した後も同じ行を選択します。");
                Assert.IsFalse(reset.IsEnabled);
                AssertMoveAvailability(moveUp, moveDown, up: true, down: true, "既定に戻した後");
                AssertLogicalFocusWithin(GetSourceRow(list, 1), "選択中の行");
                Assert.IsTrue(WaitForSettingsSave(values.Deferred.FlushAsync()));
                Assert.AreEqual("Written,Ogg,Wav,Flac,Mp3", TestSettingsFactory.OpenSettings(files.Path).AudioCandidateOrder);

                // 未選択で戻すと、フォーカスは一覧へ移ります。
                ClickButton(moveDown);
                list.SelectedItem = null;
                SetLogicalFocus(reset);
                ClickButton(reset);
                Materialize(window);
                Assert.IsFalse(reset.IsEnabled);
                AssertLogicalFocusWithin(list, "一覧");

                string[] DisplayedNames() => Enumerable.Range(0, list.Items.Count)
                    .Select(index => SettingsWindowTestFixture.FindDescendants<TextBlock>(GetSourceRow(list, index)).Single().Text).ToArray();
            }
            finally
            {
                window.CloseForOwnerShutdown();
            }
        });
    }

    /// <summary>
    /// 実BAMLの収集元一覧で、5行すべてが一覧の枠内に見え、一覧の上のホイールがページ本文のスクロールへ渡ることを確認します。
    /// 収集元名の位置はチェックボックスの外で行の中に届き、一覧・チェックボックス・上下ボタンは契約の自動化識別子と自動化名を持ちます。
    /// 一覧の内部スクロールによるホイールの横取り、名前のクリックで有効性が変わる構成、識別子と自動化名の取り違えを検出します。
    /// </summary>
    /// <remarks>名前のクリックによる行の選択はWPFの標準の挙動に任せ、ここでは入力の到達先だけを確認します。</remarks>
    [TestMethod]
    public void AdvancedPageCollectionSourceListShowsAllRowsAndPassesWheelToPage()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            using var files = new SettingsFiles();
            Settings values = TestSettingsFactory.OpenSettings(files.Path);
            using var harness = SettingsDialogHarness.Create(values);
            var window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = harness.Dialog };
            try
            {
                scope.ShowAndWaitForContentRendered(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationAdvanced");
                Materialize(window);
                var page = (AdvancedSettingsPage)SettingsTabs.SelectedPage(window);
                ListBox sourceList = FindCollectionSourceList(page);
                Assert.AreEqual(Resources.RightClick_move_up,
                    AutomationProperties.GetName(FindCollectionSourceMoveButton(page, "NetworkCollectionSourceMoveUp")));
                Assert.AreEqual(Resources.RightClick_move_down,
                    AutomationProperties.GetName(FindCollectionSourceMoveButton(page, "NetworkCollectionSourceMoveDown")));

                var listBounds = new Rect(sourceList.RenderSize);
                for (int index = 0; index < 5; index++)
                {
                    var row = (SettingsDialogViewModel.CollectionSourceRow)sourceList.Items[index];
                    ListBoxItem container = GetSourceRow(sourceList, index);
                    CheckBox check = GetSourceCheckBox(sourceList, index);
                    // チェックボックスは内容が空でも既定の表示要素を持つため、収集元名は行テンプレートの名前で特定します。
                    TextBlock name = SettingsWindowTestFixture.FindDescendants<TextBlock>(container).Single(text => text.Name == "SourceName");
                    Assert.IsTrue(listBounds.Contains(BoundsIn(container, sourceList)), $"{row.Id}: 行が一覧の枠内に見えます。");
                    Assert.AreEqual("CollectionSource" + row.Id, AutomationProperties.GetAutomationId(check));
                    Assert.AreEqual(row.DisplayName, AutomationProperties.GetName(check));
                    Assert.AreEqual(row.DisplayName, name.Text);

                    Rect nameBounds = BoundsIn(name, container);
                    var hit = container.InputHitTest(new Point(nameBounds.Left + nameBounds.Width / 2d, nameBounds.Top + nameBounds.Height / 2d)) as DependencyObject;
                    Assert.IsTrue(IsSelfOrVisualDescendantOf(hit, container), $"{row.Id}: 名前の位置は行に届きます。");
                    Assert.IsFalse(IsSelfOrVisualDescendantOf(hit, check), $"{row.Id}: 名前の位置はチェックボックスに届きません。");
                }

                ScrollViewer body = SettingsTabs.Body(window);
                body.ScrollToTop();
                Materialize(window);
                ListBoxItem wheelSource = GetSourceRow(sourceList, 2);
                var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120)
                {
                    RoutedEvent = Mouse.PreviewMouseWheelEvent,
                    Source = wheelSource
                };
                wheelSource.RaiseEvent(wheel);
                Assert.IsFalse(wheel.Handled, "一覧はホイールを先取りしません。");
                wheel.RoutedEvent = Mouse.MouseWheelEvent;
                wheelSource.RaiseEvent(wheel);
                Materialize(window);
                Assert.IsTrue(body.VerticalOffset > 0, "一覧の上のホイール入力で本文がスクロールします。");
            }
            finally
            {
                window.CloseForOwnerShutdown();
            }
        });
    }

    private static TextBox FindNetworkEditor(AdvancedSettingsPage page, string automationId)
        => FindLogicalDescendants<SettingsIntegerInput>(page).Select(GetSpinnerEditor)
            .Single(editor => AutomationProperties.GetAutomationId(editor) == automationId);

    /// <summary>保存の終端まで共通Dispatcherを進め、実際の保存結果を使います。</summary>
    private static bool WaitForSettingsSave(Task<bool> save)
    {
        TestUiDispatcherHost.AwaitTaskOnDispatcher(save, "settings-save");
        return save.GetAwaiter().GetResult();
    }

    private static TextBox GetSpinnerEditor(SettingsIntegerInput input) => (TextBox)input.FindName("Editor");

    private static string[] GetDisplayedSourceIds(ItemsControl list)
        => list.Items.Cast<SettingsDialogViewModel.CollectionSourceRow>().Select(row => row.Id).ToArray();

    private static ListBox FindCollectionSourceList(AdvancedSettingsPage page)
        => FindLogicalDescendants<ListBox>(page).Single(list => AutomationProperties.GetAutomationId(list) == "NetworkCollectionSources");

    private static Button FindCollectionSourceMoveButton(AdvancedSettingsPage page, string automationId)
        => FindLogicalDescendants<Button>(page).Single(button => AutomationProperties.GetAutomationId(button) == automationId);

    private static ListBoxItem GetSourceRow(ListBox list, int index)
        => (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(index);

    private static CheckBox GetSourceCheckBox(ListBox list, int index)
        => SettingsWindowTestFixture.FindDescendants<CheckBox>(GetSourceRow(list, index)).Single();

    private static void SelectSourceRow(SettingsWindow window, ListBox list, int index)
    {
        list.SelectedItem = list.Items[index];
        Materialize(window);
    }

    private static void AssertMoveAvailability(Button moveUp, Button moveDown, bool up, bool down, string condition)
    {
        Assert.AreEqual(up, moveUp.IsEnabled, condition + ": 上へ");
        Assert.AreEqual(down, moveDown.IsEnabled, condition + ": 下へ");
    }

    /// <summary>実クリックと同じく、チェック状態の反転とClickをそれぞれ1回発生させます。UIAのToggleはClickを発生させません。</summary>
    private static void ClickSourceCheckBox(CheckBox check)
    {
        ((IToggleProvider)new CheckBoxAutomationPeer(check).GetPattern(PatternInterface.Toggle)).Toggle();
        check.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, check));
    }

    /// <summary>行の要素へ修飾キーなしのSpaceを送ります。先行イベントで処理されなければ通常のKeyDownも送ります。</summary>
    private static void PressSpaceOnSourceRow(ListBoxItem row)
    {
        var space = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(row)!, 0, Key.Space)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent,
            Source = row
        };
        row.RaiseEvent(space);
        if (!space.Handled)
        {
            space.RoutedEvent = Keyboard.KeyDownEvent;
            row.RaiseEvent(space);
        }
    }

    private static void SetLogicalFocus(UIElement element)
        => FocusManager.SetFocusedElement(FocusManager.GetFocusScope(element), element);

    private static void AssertLogicalFocusWithin(FrameworkElement expected, string condition)
    {
        var focused = FocusManager.GetFocusedElement(FocusManager.GetFocusScope(expected)) as DependencyObject;
        Assert.IsTrue(IsSelfOrVisualDescendantOf(focused, expected), condition + "へ論理フォーカスが移ります。");
    }

    /// <summary>整数入力欄が通常のテキスト欄と同じ高さで、増減ボタンを欄の枠の内側に収めていることを表明します。</summary>
    private static void AssertSpinnerButtonsFitInsideEditor(SettingsIntegerInput input)
    {
        string id = input.EditorAutomationId;
        TextBox editor = GetSpinnerEditor(input);
        var increase = (Button)input.FindName("IncreaseButton");
        var decrease = (Button)input.FindName("DecreaseButton");
        Assert.AreEqual(32d, input.ActualHeight, 0.5, id + ": 通常のテキスト欄と同じ高さです。");
        Assert.AreEqual(input.ActualHeight, editor.ActualHeight, 0.5, id);
        Assert.AreEqual(input.ActualWidth, editor.ActualWidth, 0.5, id + ": 欄の外に列を作りません。");

        var editorBounds = new Rect(editor.RenderSize);
        Rect increaseBounds = BoundsIn(increase, editor);
        Rect decreaseBounds = BoundsIn(decrease, editor);
        Assert.IsTrue(editorBounds.Contains(increaseBounds) && editorBounds.Contains(decreaseBounds), id + ": 増減ボタンは欄の内側に収まります。");
        Assert.IsTrue(increaseBounds.Bottom <= decreaseBounds.Top + 0.5, id + ": 増加が上、減少が下に並びます。");
        foreach (Button button in new[] { increase, decrease })
        {
            Rect bounds = BoundsIn(button, input);
            var hit = input.InputHitTest(new Point(bounds.Left + bounds.Width / 2d, bounds.Top + bounds.Height / 2d)) as DependencyObject;
            Assert.IsTrue(IsSelfOrVisualDescendantOf(hit, button), id + ": ボタンの中心の入力はそのボタンに届きます。");
            Assert.IsFalse(button.Focusable, id + ": ボタンはテキスト欄のフォーカスを奪いません。");
        }

        ScrollContentPresenter textArea = SettingsWindowTestFixture.FindDescendants<ScrollContentPresenter>(editor).Single();
        Assert.IsTrue(BoundsIn(textArea, editor).Right <= Math.Min(increaseBounds.Left, decreaseBounds.Left) + 0.5,
            id + ": 文字の表示領域はボタンの左で終わります。");
    }

    private static Rect BoundsIn(FrameworkElement element, Visual relativeTo)
        => element.TransformToVisual(relativeTo).TransformBounds(new Rect(element.RenderSize));

    private static bool IsSelfOrVisualDescendantOf(DependencyObject? element, DependencyObject ancestor)
    {
        for (DependencyObject? current = element; current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor)) { return true; }
        }
        return false;
    }

    private static void ClickButton(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));

    private static void CommitWithEnter(TextBox box)
    {
        var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box)!, 0, Key.Enter)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent,
            Source = box
        };
        box.RaiseEvent(enter);
    }

    private static void CommitWithFocusLoss(TextBox box) => box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, box));

    private static SettingsField FindNearestSettingsField(DependencyObject element)
    {
        for (DependencyObject? current = element; current != null; current = LogicalTreeHelper.GetParent(current))
        {
            if (current is SettingsField field) { return field; }
        }
        throw new AssertFailedException("入力欄を囲むSettingsFieldが見つかりません。");
    }

    private static void Materialize(SettingsWindow window)
    {
        window.Measure(new Size(820, 760));
        window.Arrange(new Rect(0, 0, 820, 760));
        window.UpdateLayout();
        TestUiDispatcherHost.ProcessQueuedPresentation();
    }

    private static string? GetBindingPath(DependencyObject target, DependencyProperty property)
    {
        return BindingOperations.GetBinding(target, property)?.Path?.Path
            ?? BindingOperations.GetBindingExpression(target, property)?.ParentBinding.Path?.Path;
    }

    private static SettingsSection? FindNearestSettingsSection(DependencyObject element)
    {
        for (DependencyObject current = element; current != null;)
        {
            if (current is SettingsSection section)
            {
                return section;
            }

            DependencyObject? parent = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : null;
            current = parent ?? LogicalTreeHelper.GetParent(current);
        }

        return null;
    }

    private static void AssertHashOptionDisplayNames(
        IReadOnlyList<SettingsDialogViewModel.BeatorajaBmtHashOutputModeOption> options)
    {
        CollectionAssert.AreEqual(
            new[]
            {
                Resources.Beatoraja_bmt_hash_output_original,
                Resources.Beatoraja_bmt_hash_output_fill_missing,
                Resources.Beatoraja_bmt_hash_output_prefer_sha256_only
            },
            options.Select(option => option.DisplayName).ToArray());
    }

    private static IEnumerable<T> FindLogicalDescendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        if (root is T match)
        {
            yield return match;
        }

        foreach (object? child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject dependencyObject)
            {
                continue;
            }

            foreach (T descendant in FindLogicalDescendants<T>(dependencyObject))
            {
                yield return descendant;
            }
        }
    }

    /// <summary>保存判断と媒体処理を実providerへ通したまま、UI初期接続による保存要求だけを数えます。</summary>
    private sealed class CountingSettingsProvider : System.Configuration.SettingsProvider
    {
        private readonly System.Configuration.SettingsProvider inner;
        internal CountingSettingsProvider(System.Configuration.SettingsProvider inner)
        {
            this.inner = inner;
            Initialize(nameof(CountingSettingsProvider), new System.Collections.Specialized.NameValueCollection());
        }
        internal int SetRequests { get; private set; }
        public override string ApplicationName { get => inner.ApplicationName; set => inner.ApplicationName = value; }
        public override System.Configuration.SettingsPropertyValueCollection GetPropertyValues(System.Configuration.SettingsContext context, System.Configuration.SettingsPropertyCollection properties)
            => inner.GetPropertyValues(context, properties);
        public override void SetPropertyValues(System.Configuration.SettingsContext context, System.Configuration.SettingsPropertyValueCollection values)
        {
            SetRequests++;
            inner.SetPropertyValues(context, values);
        }
    }
}
