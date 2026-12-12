using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using BeMusicSeeker.Views.Dialogs;
using BeMusicSeeker.Views.Settings.Pages;
using SQLite;
using static BeMusicSeeker.TestSupport.Components.SettingsMediaTestFixture;

namespace BeMusicSeeker.Tests;

/// <summary>BMZの準備・切替の局所保存と、実設定ページからの接続を確認します。</summary>
[TestClass]
[TestCategory("Windows.Settings")]
[DoNotParallelize]
public sealed class BmzScoreSettingsTests
{
    /// <summary>保存済みBMZでの通常起動、別プロファイルの設定確定、明示再取得のたびに、同じ所持譜面の一覧に実DBのEXが届きます。</summary>
    /// <remarks>ファイル発見だけを専有譜面に固定し、設定の読戻し、初期化、再取得、一覧への配送は標準構成を使います。</remarks>
    [TestMethod]
    public void SavedBmzStartupAndProfileConfirmationUpdateTheOwnedChartScore()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string music = Directory.CreateDirectory(workspace.GetPath("Songs")).FullName;
        string chartPath = Path.Combine(music, "owned.bms");
        File.WriteAllText(chartPath, "#PLAYER 1\n#TITLE BMZ\n#BPM 120\n#00111:01\n");
        string sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(chartPath)));
        var data = new BmzScoreTestData(workspace);
        using (var library = new SQLiteConnection(data.LibraryDbPath))
        {
            library.Execute("INSERT INTO charts (sha256, total_notes) VALUES (?, 1)", sha256);
        }
        using (var scores = new SQLiteConnection(data.ScoreDbPath))
        {
            scores.Execute("""
                INSERT INTO score_best (chart_sha256, ln_policy, double_option, rule_mode, clear_type,
                                        ex_score, bp, cb, max_combo, play_count, clear_count)
                VALUES (?, 'ForceLn', 'Off', 'Beatoraja', 'Normal', 1, 0, 0, 1, 1, 1)
                """, sha256);
        }
        const string nextProfile = "second";
        string nextDirectory = Directory.CreateDirectory(Path.Combine(data.DataDirectory, "profiles", nextProfile)).FullName;
        File.WriteAllText(Path.Combine(nextDirectory, "profile.toml"), "[play]\nrule_mode = \"Beatoraja\"\nln_mode_policy = \"auto_ln\"\n");
        string nextScoreDb = Path.Combine(nextDirectory, "score.db");
        File.Copy(data.ScoreDbPath, nextScoreDb);
        using (var scores = new SQLiteConnection(nextScoreDb))
        {
            scores.Execute("UPDATE score_best SET ex_score = 2 WHERE chart_sha256 = ?", sha256);
        }

        var paths = ApplicationPathSnapshot.FromExecutablePath(workspace.GetPath("BeMusicSeeker.exe"));
        Settings saved = CreateValidStandaloneSettings(music, TestSettingsFactory.OpenSettings(paths.UserConfigPath));
        saved.ScoreSource = ActiveScoreSource.Bmz;
        saved.BmzDataDirectory = data.DataDirectory;
        saved.BmzProfileId = BmzScoreTestData.ProfileId;
        saved.Save();

        TestUiDispatcherHost.Invoke(() =>
        {
            var composition = new ApplicationComposition(
                settingsEditSession: new SettingsEditSession(TestSettingsFactory.OpenSettings(paths.UserConfigPath)),
                runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(paths),
                applicationLifetime: TestApplicationContext.CreateLifetime(firstStartup: false),
                cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                uiScheduler: new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                chartFileScanner: CapturedChartFileScanner.FromFixture([chartPath], new Dictionary<string, IEnumerable<string>>(), [music]),
                rootFileEnumerator: new FastRootFileEnumerator(), dialogService: UndeclaredDialogs.Create());
            MainWindowViewModel owner = composition.CreateMainWindowViewModel();
            try
            {
                Task<bool> startup = owner.InitializeAsync();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(startup, "BMZ通常起動");
                Assert.IsTrue(startup.GetAwaiter().GetResult());
                SettingsStartupTestFixture.AwaitStartupBackgroundCompletionOnDispatcher(owner, "BMZ起動後の保守");
                TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.RegularChartList.NavigateMaintenanceAsync(
                    MainViewUpdateMode.FullScanAllChartsFilterSelected), "所持譜面の一覧表示");
                LibraryChartRow OwnedRow() => owner.MainChartList.Rows.Cast<LibraryChartRow>().Single(row => row.path == chartPath);
                Assert.AreEqual(1, OwnedRow().score);

                owner.SettingDialog.BmzProfileId = nextProfile;
                TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.SettingDialog.CommitScoreSettingsAsync(bmzSettingsChanged: true), "BMZプロファイル確定");
                Assert.AreEqual(nextProfile, TestSettingsFactory.OpenSettings(paths.UserConfigPath).BmzProfileId);
                Assert.AreEqual(2, OwnedRow().score);

                using (var scores = new SQLiteConnection(nextScoreDb))
                {
                    scores.Execute("UPDATE score_best SET ex_score = 0 WHERE chart_sha256 = ?", sha256);
                }
                TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.ReloadScoresOnlyAsync(), "BMZスコアの明示再取得");
                Assert.AreEqual(0, OwnedRow().score);
            }
            finally
            {
                try { TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.ShellShutdownWorkflow.RequestWindowCloseAsync(), "BMZ起動ケースの終了"); }
                finally { owner.SettingDialog.Dispose(); }
            }
        });
    }

    /// <summary>他の取得元の編集中の値を保持したまま、BMZの準備だけを保存します。選択時に保存済みのプロファイルを使い、一回だけ再取得します。</summary>
    [TestMethod]
    public void PreparingBmzDoesNotChangeSourceOrSaveOtherCandidates()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string configPath = workspace.GetPath("user.config");
        Settings values = CreateValidStandaloneSettings(workspace.RootDirectory, TestSettingsFactory.OpenSettings(configPath));
        values.ScoreSource = ActiveScoreSource.Lr2;
        values.Save();
        var data = new BmzScoreTestData(workspace);
        using var harness = SettingsDialogHarness.Create(values, activeLibraryProfile: true);
        SettingsDialogViewModel dialog = harness.Dialog;
        dialog.BeatorajaRootPath = workspace.GetPath("beatoraja-draft");
        dialog.EnableBeatorajaBmtOutput = true;
        dialog.ScoreSource = ActiveScoreSource.Beatoraja;

        dialog.SelectBmzDataDirectory(data.DataDirectory);
        Assert.AreEqual(BmzScoreTestData.ProfileId, dialog.BmzProfileId);
        Assert.AreEqual(data.ScoreDbPath, dialog.BmzScoreDbPath);
        dialog.CommitScoreSettingsAsync(bmzSettingsChanged: true).GetAwaiter().GetResult();

        Settings prepared = TestSettingsFactory.OpenSettings(configPath);
        Assert.AreEqual(ActiveScoreSource.Lr2, prepared.ScoreSource);
        Assert.AreEqual(data.DataDirectory, prepared.BmzDataDirectory);
        Assert.AreEqual(BmzScoreTestData.ProfileId, prepared.BmzProfileId);
        Assert.AreEqual(string.Empty, prepared.BeatorajaRootPath);
        Assert.IsFalse(prepared.EnableBeatorajaBmtOutput);
        Assert.AreEqual(workspace.GetPath("beatoraja-draft"), dialog.BeatorajaRootPath);
        Assert.IsTrue(dialog.EnableBeatorajaBmtOutput);
        Assert.AreEqual(ActiveScoreSource.Beatoraja, dialog.ScoreSource);
        Assert.AreEqual(0, harness.State.ScoreReloadCount);

        string otherProfile = Path.Combine(data.DataDirectory, "profiles", "other");
        Directory.CreateDirectory(otherProfile);
        File.WriteAllText(Path.Combine(otherProfile, "profile.toml"), "[play]\n");
        File.Copy(data.ScoreDbPath, Path.Combine(otherProfile, "score.db"));
        File.WriteAllText(Path.Combine(data.DataDirectory, "config.toml"), "active_profile = \"other\"\n");
        dialog.SetPresentationActive(true);
        Assert.AreEqual(BmzScoreTestData.ProfileId, dialog.BmzProfileId);
        dialog.ScoreSource = ActiveScoreSource.Bmz;
        Settings? settingsAtReload = null;
        harness.State.ScoreReloadHandler = () =>
        {
            settingsAtReload = TestSettingsFactory.OpenSettings(configPath);
            return Task.CompletedTask;
        };
        dialog.CommitScoreSettingsAsync().GetAwaiter().GetResult();
        Assert.AreEqual(1, harness.State.ScoreReloadCount);
        Assert.IsNotNull(settingsAtReload);
        Assert.AreEqual(ActiveScoreSource.Bmz, settingsAtReload.ScoreSource);
        Assert.AreEqual(data.DataDirectory, settingsAtReload.BmzDataDirectory);
        Assert.AreEqual(BmzScoreTestData.ProfileId, settingsAtReload.BmzProfileId);
    }

    /// <summary>BMZを希望したまま不成立の組を編集でき、失敗前に保存または再取得しません。保存失敗から同じ候補で再実行すると、取得元と組を一回の保存で確定します。</summary>
    [TestMethod]
    public void InvalidBmzCandidateAndSaveFailurePreserveConfirmedSettings()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string configPath = workspace.GetPath("user.config");
        Settings values = CreateValidStandaloneSettings(workspace.RootDirectory, TestSettingsFactory.OpenSettings(configPath));
        values.ScoreSource = ActiveScoreSource.Lr2;
        values.Save();
        var data = new BmzScoreTestData(workspace);
        string invalidProfileDirectory = Path.Combine(data.DataDirectory, "profiles", "invalid");
        Directory.CreateDirectory(invalidProfileDirectory);
        File.WriteAllText(Path.Combine(invalidProfileDirectory, "profile.toml"), "[play]\n");
        string[] bmzSettings = [nameof(Settings.ScoreSource), nameof(Settings.BmzDataDirectory), nameof(Settings.BmzProfileId)];
        var provider = new InstallAdmissionObservingSettingsProvider(values.Properties[nameof(Settings.ScoreSource)].Provider, () => { });
        foreach (string name in bmzSettings) { values.Properties[name].Provider = provider; }
        var failures = new List<Exception>();
        var dialogs = new SettingsDialogHarness.RecordingDialogService
        {
            MessageResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK)
        };
        using var harness = SettingsDialogHarness.Create(values, activeLibraryProfile: true,
            reportApplyFailure: failures.Add, dialogs: dialogs);
        SettingsDialogViewModel dialog = harness.Dialog;

        dialog.ScoreSource = ActiveScoreSource.Bmz;
        Assert.AreEqual(Resources.Error_InvalidBmzDataDirectory, dialog.FieldReasons[nameof(SettingsDeficiencyField.BmzDataDirectory)]);
        dialog.SelectBmzDataDirectory(data.DataDirectory);
        dialog.BmzProfileId = "invalid";
        Assert.AreEqual(Resources.Error_InvalidBmzProfile, dialog.FieldReasons[nameof(SettingsDeficiencyField.BmzProfileId)]);
        dialog.CommitScoreSettingsAsync(bmzSettingsChanged: true).GetAwaiter().GetResult();
        Assert.AreEqual(0, provider.SaveCount);
        Assert.AreEqual(0, harness.State.ScoreReloadCount);
        Assert.IsFalse(dialog.Deficiencies.Any(item => item.Category == SettingsCategory.PlayerIntegration));

        dialog.BmzProfileId = BmzScoreTestData.ProfileId;
        byte[] originalSettings = File.ReadAllBytes(configPath);
        File.SetAttributes(configPath, FileAttributes.ReadOnly);
        try { dialog.CommitScoreSettingsAsync(bmzSettingsChanged: true).GetAwaiter().GetResult(); }
        finally { File.SetAttributes(configPath, FileAttributes.Normal); }
        CollectionAssert.AreEqual(originalSettings, File.ReadAllBytes(configPath));
        Assert.AreEqual(ActiveScoreSource.Lr2, values.ScoreSource);
        Assert.AreEqual(string.Empty, values.BmzProfileId);
        Assert.AreEqual(string.Empty, values.BmzDataDirectory);
        Assert.AreEqual(BmzScoreTestData.ProfileId, dialog.BmzProfileId);
        Assert.AreEqual(ActiveScoreSource.Bmz, dialog.ScoreSource);
        Assert.AreEqual(1, failures.Count);
        Assert.AreEqual(0, harness.State.ScoreReloadCount);

        dialog.CommitScoreSettingsAsync(bmzSettingsChanged: true).GetAwaiter().GetResult();
        Assert.AreEqual(2, provider.SaveCount);
        Assert.AreEqual(1, harness.State.ScoreReloadCount);
        Settings confirmed = TestSettingsFactory.OpenSettings(configPath);
        Assert.AreEqual(ActiveScoreSource.Bmz, confirmed.ScoreSource);
        Assert.AreEqual(data.DataDirectory, confirmed.BmzDataDirectory);
        Assert.AreEqual(BmzScoreTestData.ProfileId, confirmed.BmzProfileId);
    }

    /// <summary>保存済みBMZ設定の不備の案内から、欠けている欄を操作して修正し、解決DBと保存内容を更新できます。</summary>
    /// <remarks>実ページの不備案内でフォルダ選択ボタンまたはプロファイル欄にフォーカスし、操作から保存までつながることを確かめます。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SavedBmzDeficiencyFocusesEditorAndCommitsCorrection(bool missingDirectory)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var data = new BmzScoreTestData(workspace);
        string configPath = workspace.GetPath("user.config");
        Settings values = CreateValidStandaloneSettings(workspace.RootDirectory, TestSettingsFactory.OpenSettings(configPath));
        values.ScoreSource = ActiveScoreSource.Bmz;
        values.BmzDataDirectory = missingDirectory ? string.Empty : data.DataDirectory;
        values.BmzProfileId = "unavailable";
        values.Save();

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            var dialogs = new RecordingRootDialogService();
            using var harness = SettingsDialogHarness.Create(values, dialogs: dialogs);
            var window = new SettingsWindow(dialogs) { DataContext = harness.Dialog };
            try
            {
                scope.ShowAndWaitForContentRendered(window);
                SettingsDialogViewModel dialog = harness.Dialog;
                Assert.IsFalse(dialog.CanStartEnvironment);
                SettingsDeficiencyField field = missingDirectory ? SettingsDeficiencyField.BmzDataDirectory : SettingsDeficiencyField.BmzProfileId;
                CollectionAssert.AreEqual(new[] { field }, dialog.Deficiencies.Select(item => item.Field).ToArray());
                var guidance = (FrameworkElement)window.FindName("settingsDeficiencyGuidance");
                Button row = SettingsWindowTestFixture.FindDescendants<Button>(guidance)
                    .Single(button => AutomationProperties.GetAutomationId(button) == "SettingsDeficiencyGuidanceItem");
                row.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                TestUiDispatcherHost.ProcessQueuedPresentation();

                Assert.IsInstanceOfType<PlayerIntegrationSettingsPage>(SettingsTabs.SelectedPage(window));
                var page = (PlayerIntegrationSettingsPage)SettingsTabs.SelectedPage(window);
                var profile = (ComboBox)page.FindName("bmzProfileComboBox");
                if (missingDirectory)
                {
                    var browse = (Button)page.FindName("bmzBrowseDataDirectoryButton");
                    Assert.AreSame(browse, FocusManager.GetFocusedElement(FocusManager.GetFocusScope(browse)));
                    dialogs.FolderResults.Enqueue(new UiFolderPickerResult(UiDialogStatus.Accepted, [data.DataDirectory]));
                    browse.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.AreEqual(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BMZ Player"),
                        dialogs.FolderRequests.Single().SelectedPath);
                }
                else
                {
                    Assert.AreSame(profile, FocusManager.GetFocusedElement(FocusManager.GetFocusScope(profile)));
                    Assert.IsTrue(profile.IsEnabled);
                    Assert.AreEqual(1, profile.Items.Count);
                    profile.SetCurrentValue(Selector.SelectedItemProperty, BmzScoreTestData.ProfileId);
                }
                TestUiDispatcherHost.ProcessQueuedPresentation();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(dialog.SettingsOperationCompletionTask, nameof(SavedBmzDeficiencyFocusesEditorAndCommitsCorrection));
                TestUiDispatcherHost.ProcessQueuedPresentation();

                Settings confirmed = TestSettingsFactory.OpenSettings(configPath);
                Assert.AreEqual(data.DataDirectory, confirmed.BmzDataDirectory);
                Assert.AreEqual(BmzScoreTestData.ProfileId, confirmed.BmzProfileId);
                Assert.IsTrue(dialog.CanStartEnvironment);
                var details = (Expander)page.FindName("bmzDetailsExpander");
                details.IsExpanded = true;
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(data.ScoreDbPath, ((TextBox)page.FindName("bmzScoreDbTextBox")).Text);
                var radio = (RadioButton)page.FindName("bmzScoreSourceRadioButton");
                Assert.IsTrue(radio.IsChecked);
                if (!missingDirectory)
                {
                    var lr2 = (RadioButton)page.FindName("lr2ScoreSourceRadioButton");
                    ((ISelectionItemProvider)new RadioButtonAutomationPeer(lr2)).Select();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(dialog.SettingsOperationCompletionTask, "LR2 source selection");
                    Assert.AreEqual(ActiveScoreSource.Lr2, TestSettingsFactory.OpenSettings(configPath).ScoreSource);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    ((ISelectionItemProvider)new RadioButtonAutomationPeer(radio)).Select();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(dialog.SettingsOperationCompletionTask, "BMZ source selection");
                    Assert.AreEqual(ActiveScoreSource.Bmz, TestSettingsFactory.OpenSettings(configPath).ScoreSource);
                }
            }
            finally
            {
                try { TestUiDispatcherHost.AwaitTaskOnDispatcher(harness.Dialog.SettingsOperationCompletionTask, "BMZ settings cleanup"); }
                finally { window.CloseForOwnerShutdown(); }
            }
        });
    }
}
