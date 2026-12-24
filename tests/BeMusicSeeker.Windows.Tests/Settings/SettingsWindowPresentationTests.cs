using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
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
using SQLite;

namespace BeMusicSeeker.Tests;

/// <summary>compiled 設定画面の操作・通知・保存 owner・終了への実接続を検証します。</summary>
/// <remarks>実 WPF は BAML のクリック配送、native Close、modal 復帰、表示寸法、Automation、live binding の観測に必要です。保存形式・判断条件は Settings の下位ケースが分担し、Application 辞書・culture・native 音声受付・ログを共有するため非並列にします。</remarks>
[TestClass]
[TestCategory("Windows.Settings")]
[DoNotParallelize]
public sealed class SettingsWindowPresentationTests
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

    private static void AssertSettingsSaved(Task<bool> save, string operationName)
    {
        TestUiDispatcherHost.AwaitTaskOnDispatcher(save, operationName);
        Assert.IsTrue(save.GetAwaiter().GetResult(), operationName);
    }

    /// <summary>このケースの準備とモデルで共有するDBの所有者です。</summary>
    private readonly ApplicationDatabaseScope databaseScope = new();

    /// <summary>実の設定画面を表示するケースだけが使う、準備済みの <see cref="UiDialogCoordinator"/> を作ります。</summary>
    /// <remarks>
    /// 構成の `dialogService` は必須のため、実表示が前提のケースは未宣言の窓口ではなく実の調停処理を明示して渡します。
    /// 表示直前に表示範囲の準備を接続し、表示中のモーダルを所有者の解決へ登録して、未準備のモーダルが共有ホストへ残らないようにします。
    /// </remarks>
    private static IUiDialogService CreatePreparedSettingsCoordinator(TestWindowPresentationScope scope)
        => new UiDialogCoordinator(new UiDialogOwnerResolver(), window =>
        {
            if (!TestWindowPresentationScope.IsPrepared(window)) { scope.PrepareForOwnedPresentation(window); }
            return UiDialogOwnerResolver.PushActiveModal(window);
        });

    private static void AssertPlaylistUriValidationClearedOnReopen(PlaylistUriCompletionRoute completionRoute)
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            // 無効なURLの通知は記録用の窓口で受け、既定のUiDialogCoordinatorによる実モーダルの表示と待機を避けます。
            var notifications = new SettingsDialogHarness.RecordingDialogService
            {
                MessageResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK)
            };
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(settingsDialogs: notifications);
            using SettingsDialogViewModel settings = owner.SettingDialog;
            var presentationPort = new RecordingPresentationPort();
            settings.AttachPresentationPort(presentationPort);
            Uri tableListUriBefore = settings.TableListURL;
            string mappingUriBefore = settings.PlaylistMd5UrlMappingTsvUri;
            SettingsWindow? firstPresentation = null;
            SettingsWindow? reopenedPresentation = null;
            try
            {
                firstPresentation = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = settings };
                presentationPort.CloseAction = firstPresentation!.CloseFromPresentation;
                windowTest.ShowAndWaitForContentRendered(firstPresentation!);

                var navigation = (TabControl)firstPresentation!.FindName("settingsNavigation");
                navigation.SelectedItem = navigation.Items.OfType<TabItem>().Single(item => item.Name == "navigationPlaylist");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var playlistPage = (FrameworkElement)SettingsTabs.SelectedPage(firstPresentation);
                TextBox tableInput = FindDescendants<TextBox>(playlistPage).Single(control => control.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path.Path == nameof(settings.TableListURL));
                TextBox mappingInput = FindDescendants<TextBox>(playlistPage).Single(control => control.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path.Path == nameof(settings.PlaylistMd5UrlMappingTsvUri));
                // N0: 二つの文言が同じだと取り違えを検出できないため、比較の前提として異なることを確かめます。
                Assert.AreNotEqual(Resources.Error_InvalidTableListUri, Resources.Error_InvalidPlaylistMd5UrlMappingTsvUri,
                    "表URLとTSV URLの拒否の文言が同じでは、文言の取り違えを検出できません。");
                tableInput.Text = string.Empty;
                (tableInput.GetBindingExpression(TextBox.TextProperty) ?? throw new AssertFailedException("表URLのBindingがありません。")).UpdateSource();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                // N1: 表URLの拒否は、確定時点の言語の表用の文言でちょうど1件通知します。
                Assert.AreEqual(1, notifications.MessageCount, "表URLの拒否の通知は1件です。");
                Assert.AreEqual(Resources.Error_InvalidTableListUri, notifications.LastMessageText);
                mappingInput.Text = "ftp://example.com/mapping.tsv";
                (mappingInput.GetBindingExpression(TextBox.TextProperty) ?? throw new AssertFailedException("TSV URLのBindingがありません。")).UpdateSource();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                // N2: TSV URLの拒否は、TSV用の文言で1件だけ加わります。
                Assert.AreEqual(2, notifications.MessageCount, "TSV URLの拒否の通知は1件だけ加わります。");
                Assert.AreEqual(Resources.Error_InvalidPlaylistMd5UrlMappingTsvUri, notifications.LastMessageText);
                System.Globalization.CultureInfo? previousLanguage = Resources.Culture;
                try
                {
                    foreach (string language in new[] { "en-US", "ja-JP", "en-US" })
                    {
                        ResourceService.Current.ChangeCulture(language);
                        TestUiDispatcherHost.ProcessQueuedPresentation();
                        Assert.AreEqual(Resources.Error_InvalidTableListUri, settings.TableListUriValidationMessage);
                        Assert.AreEqual(Resources.Error_InvalidPlaylistMd5UrlMappingTsvUri, settings.PlaylistMd5UrlMappingTsvUriValidationMessage);
                        Assert.AreEqual(tableListUriBefore, settings.TableListURL);
                        Assert.AreEqual(mappingUriBefore, settings.PlaylistMd5UrlMappingTsvUri);
                    }
                }
                finally
                {
                    if (previousLanguage == null) { Resources.Culture = null; }
                    else { ResourceService.Current.ChangeCulture(previousLanguage.Name); }
                }
                navigation.SelectedItem = navigation.Items.OfType<TabItem>().Single(item => item.Name == "navigationGeneral");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                navigation.SelectedItem = navigation.Items.OfType<TabItem>().Single(item => item.Name == "navigationPlaylist");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(string.IsNullOrWhiteSpace(settings.TableListUriValidationMessage));
                Assert.IsFalse(string.IsNullOrWhiteSpace(settings.PlaylistMd5UrlMappingTsvUriValidationMessage));

                // N3: 言語の切替とページの往復は、拒否を再検査・再通知しません。
                Assert.AreEqual(2, notifications.MessageCount, "言語の切替とページ移動で再通知しません。");

                var firstClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                EventHandler firstClosedHandler = (_, _) => firstClosed.TrySetResult();
                firstPresentation!.Closed += firstClosedHandler;
                try
                {
                    switch (completionRoute)
                    {
                        case PlaylistUriCompletionRoute.CancelButton:
                            ((Button)firstPresentation!.FindName("buttonCancel"))
                                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            break;
                        case PlaylistUriCompletionRoute.NativeClose:
                            firstPresentation!.Close();
                            break;
                        default:
                            Assert.Fail("Unsupported URI completion route: " + completionRoute);
                            break;
                    }
                    TestUiDispatcherHost.AwaitPresentationOnDispatcher(firstClosed.Task, "settings-first-presentation-closed");
                }
                finally { firstPresentation.Closed -= firstClosedHandler; }
                Assert.IsFalse(settings.IsEditCompletionInProgress);
                Assert.AreEqual(1, presentationPort.CloseRequestCount);
                Assert.AreEqual(
                    SettingsWindowCloseReason.UserClose,
                    firstPresentation!.CloseReason);
                Assert.IsNull(firstPresentation!.DataContext);
                Assert.IsFalse(string.IsNullOrWhiteSpace(settings.TableListUriValidationMessage),
                    "Closing a presentation must not hide the transient message before the next activation.");
                firstPresentation = null;

                var changedProperties = new List<string>();
                PropertyChangedEventHandler propertyChanged = (_, e) => changedProperties.Add(e.PropertyName ?? string.Empty);
                settings.PropertyChanged += propertyChanged;
                try
                {
                    reopenedPresentation = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = settings };
                    presentationPort.CloseAction = reopenedPresentation!.CloseFromPresentation;
                    windowTest.ShowAndWaitForContentRendered(reopenedPresentation!);
                }
                finally
                {
                    settings.PropertyChanged -= propertyChanged;
                }

                Assert.AreEqual(string.Empty, settings.TableListUriValidationMessage);
                Assert.AreEqual(string.Empty, settings.PlaylistMd5UrlMappingTsvUriValidationMessage);
                CollectionAssert.Contains(changedProperties, nameof(settings.TableListUriValidationMessage));
                CollectionAssert.Contains(changedProperties, nameof(settings.PlaylistMd5UrlMappingTsvUriValidationMessage));
                Assert.AreEqual(tableListUriBefore, settings.TableListURL);
                Assert.AreEqual(mappingUriBefore, settings.PlaylistMd5UrlMappingTsvUri);
                var reopenedClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                EventHandler reopenedClosedHandler = (_, _) => reopenedClosed.TrySetResult();
                reopenedPresentation!.Closed += reopenedClosedHandler;
                try
                {
                    ((Button)reopenedPresentation!.FindName("buttonCancel"))
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    TestUiDispatcherHost.AwaitPresentationOnDispatcher(reopenedClosed.Task, "settings-reopened-presentation-closed");
                }
                finally { reopenedPresentation.Closed -= reopenedClosedHandler; }
                Assert.AreEqual(2, presentationPort.CloseRequestCount);
                Assert.AreEqual(SettingsWindowCloseReason.UserClose, reopenedPresentation!.CloseReason);
                Assert.IsNull(reopenedPresentation!.DataContext);
                reopenedPresentation = null;
                // N4: 閉鎖と再表示でも再通知せず、拒否を確認ダイアログで出しません。
                Assert.AreEqual(2, notifications.MessageCount, "閉鎖・再表示で再通知しません。");
                Assert.AreEqual(0, notifications.ConfirmationCount, "URLの拒否は確認を出しません。");
            }
            finally
            {
                if (firstPresentation?.IsVisible == true)
                {
                    firstPresentation.CloseFromPresentation();
                }

                if (reopenedPresentation?.IsVisible == true)
                {
                    reopenedPresentation.CloseFromPresentation();
                }
            }
        });
    }

    /// <summary>一覧取得をworkerで保留しても実ページの切替・編集・通常Closeを処理し、取得完了を待たずにDataContextを解除します。</summary>
    /// <remarks>実DispatcherとBAMLの操作可否・Cancel/Close接続を確認し、保存値の条件網羅は音声一覧ownerテストに分担します。</remarks>
    [TestMethod]
    public void AudioListRefresh_KeepsNavigationEditingAndOrdinaryCloseResponsive()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string previousTheme = Settings.Default.AppearanceTheme;
            System.Globalization.CultureInfo? previousCulture = Resources.Culture;
            using var release = new ManualResetEventSlim();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var catalog = new TestAudioDeviceCatalog
            {
                RefreshAction = () => { started.TrySetResult(); release.Wait(); }
            };
            Settings values = TestSettingsFactory.CreateIsolatedSettings(settings =>
            {
                settings.OperationModeLR2DB = false;
                settings.BMSRootPath = string.Empty;
                settings.StandaloneBmsRootPaths = string.Empty;
                settings.BMSInstallDir = string.Empty;
            });
            using SettingsDialogViewModel dialog = AudioDeviceListRefreshTests.CreateDialog(values, catalog,
                new AudioOutputSelection(AudioDriver.WasapiExclusive, "missing", "Missing device"));
            Logger logger = Ribbit.Logging.NLogWrapper.GetLogger(typeof(SettingsWindowPresentationTests));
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
                long requested = Stopwatch.GetTimestamp();
                window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = dialog };
                window.SetPresentationRequestedTimestamp(requested);
                dialog.AttachPresentationPort(new RecordingSettingsDialogPresentationPort(request =>
                {
                    if (request == "close") { window.CloseFromPresentation(); }
                }));
                window.Closed += (_, _) => closed.TrySetResult();
                windowTest.ShowAndWaitForContentRendered(window);
                Assert.AreEqual(0, catalog.RefreshCount);
                var navigation = (TabControl)window.FindName("settingsNavigation");
                navigation.SelectedItem = window.FindName("navigationAudio");
                window.UpdateLayout();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(started.Task, "audio-list-window-started");
                var page = (AudioSettingsPage)SettingsTabs.SelectedPage(window);
                Assert.IsFalse(((Button)page.FindName("buttonPlayerTest")).IsEnabled);
                Assert.IsTrue(((ComboBox)page.FindName("comboBoxPlayerDriver")).IsEnabled);
                Assert.IsFalse(((Button)window.FindName("buttonOK")).IsEnabled, "初期設定の必須一覧が未設定なら開始は無効です。音声一覧取得は通常Closeを妨げません。");
                Assert.IsTrue(((Button)window.FindName("buttonCancel")).IsEnabled);
                navigation.SelectedItem = window.FindName("navigationGeneral");
                window.UpdateLayout();
                Assert.IsInstanceOfType<GeneralSettingsPage>(SettingsTabs.SelectedPage(window));
                dialog.ShowRecommUpdatedMsg = !dialog.ShowRecommUpdatedMsg;
                window.Close();
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(closed.Task, "audio-list-ordinary-close");
                Assert.IsNull(window.DataContext);
                Assert.IsFalse(dialog.AudioSettingsCompletionTask.IsCompleted);
                release.Set();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(dialog.AudioSettingsCompletionTask, "audio-list-closed-consumer");
                Assert.IsNull(window.DataContext);
                Assert.AreEqual(1, catalog.RefreshCount);
                Assert.IsTrue(logs.Logs.Any(message => message.Contains("settings_dialog_first_render")
                    && message.Contains("requestToFirstRenderMs=")));
                Assert.IsTrue(logs.Logs.Any(message => message.Contains("settings_audio_device_list_worker")));
                Assert.IsTrue(logs.Logs.Any(message => message.Contains("settings_window_construct")));
                Assert.IsTrue(logs.Logs.Any(message => message.Contains("settings_page_construct_start")));
                Assert.IsTrue(logs.Logs.Any(message => message.Contains("settings_page_construct_end")));
            }
            finally
            {
                release.Set();
                try
                {
                    if (window?.IsVisible == true) { window.CloseForOwnerShutdown(); }
                    dialog.SetPresentationActive(false);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(dialog.AudioSettingsCompletionTask, "audio-list-window-cleanup");
                }
                finally
                {
                    fileLoggerProvider.SetValue(null, previousFileLogger);
                    LogManager.Configuration = previousLogging;
                    Settings.Default.AppearanceTheme = previousTheme;
                    AppThemeService.ApplyTheme(previousTheme);
                    if (previousCulture is null) { Resources.Culture = null; }
                    else { ResourceService.Current.ChangeCulture(previousCulture.Name); }
                }
            }
        });
    }

    /// <summary>実アプリ由来データ削除の確認中は Close を拒否し、取消では Window と draft を保って schema 操作へ誤配送しないことを確認します。</summary>
    [TestMethod]
    public void AdvancedDangerZone_ApplicationDataActualButtonPreservesCancelContract()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            Settings values = TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = true;
                values.LR2SongDBPath = "song.db";
            });
            var dialogs = new DangerDialogService { HoldConfirmation = true };
            var schemaDialog = new DangerSchemaDialogPort();
            var store = new DangerApplicationDataStore
            {
                Failure = null
            };
            DangerDialogContext context = CreateDangerDialog(values, dialogs, schemaDialog, store);
            bool draftValue = !context.Settings.ShowRecommUpdatedMsg;
            context.Settings.ShowRecommUpdatedMsg = draftValue;
            var presentation = new RecordingPresentationPort();
            context.Settings.AttachPresentationPort(presentation);
            var window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = context.Settings, RequestApplicationDataUninstall = (_, _) => throw new AssertFailedException("取消後の終了要求は不要です。") };
            try
            {
                windowTest.ShowAndWaitForContentRendered(window);
                ClickAdvancedDangerButton(window, Resources.Settings_uninstall_application_data);
                Assert.AreEqual(0, schemaDialog.CallCount);

                Assert.IsTrue(dialogs.ConfirmationStarted.Task.IsCompletedSuccessfully);
                Assert.AreEqual(1, dialogs.ConfirmationCount);
                StringAssert.Contains(dialogs.LastConfirmationRequest.MessageBoxText, Resources.Settings_candidates_discarded_on_exit);
                Assert.IsTrue(((Grid)window.FindName("settingDialogOperationGrid")).IsEnabled, "無関係な通常項目は操作可能です。");
                window.Close();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(0, presentation.CloseRequestCount);
                dialogs.CompleteConfirmation(MessageBoxResult.Cancel);

                AwaitViewOperationTerminal(context.Settings);

                Assert.IsTrue(window.IsVisible);
                Assert.AreEqual(draftValue, context.Settings.ShowRecommUpdatedMsg);
                Assert.AreEqual(0, store.CallCount);
                Assert.AreEqual(0, dialogs.Messages.Count);

            }
            finally
            {
                dialogs.CompleteConfirmation(MessageBoxResult.Cancel);
                AwaitViewOperationTerminal(context.Settings);
                if (window.IsVisible)
                {
                    window.CloseForOwnerShutdown();
                }
                context.Settings.Dispose();
            }
        });
    }

    /// <summary>実 schema 削除ボタンは成功時だけ DB 削除・履歴無効化・再読込みへ進み、不正な結果は失敗通知にして DB と draft を保つことを確認します。</summary>
    [TestMethod]
    // 不正な削除結果と、TablesAndTriggers の成功を比較する。
    [DataRow(false)]
    [DataRow(true)]
    public void AdvancedDangerZone_SchemaUninstallActualButtonPreservesFailureAndSuccessOwnerContracts(bool success)
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string scope = CreateDangerSchemaScope(out Settings values, out string scoreDbPath);
            SettingsWindow? window = null;
            DangerDialogContext? context = null;
            try
            {
                var dialogs = new DangerDialogService();
                var schemaDialog = new DangerSchemaDialogPort
                {
                    ImmediateResult = success
                        ? Lr2PlayHistorySchemaUninstallMode.TablesAndTriggers
                        : (Lr2PlayHistorySchemaUninstallMode)(-1)
                };
                var store = new DangerApplicationDataStore();
                context = CreateDangerDialog(values, dialogs, schemaDialog, store);
                bool draftValue = !context.Settings.ShowRecommUpdatedMsg;
                context.Settings.ShowRecommUpdatedMsg = draftValue;
                window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = context.Settings };
                windowTest.ShowAndWaitForContentRendered(window);
                ClickAdvancedDangerButton(window, Resources.Lr2_play_history_schema_uninstall);
                AwaitViewOperationTerminal(context.Settings);

                Assert.AreEqual(1, schemaDialog.CallCount);
                Assert.AreEqual(0, store.CallCount);
                Assert.IsTrue(window.IsVisible);
                Assert.AreEqual(draftValue, context.Settings.ShowRecommUpdatedMsg);
                if (success)
                {
                    Assert.AreEqual(1, context.ReloadCount());
                    AssertInstalledSchema(scoreDbPath, expectedInstalled: false);
                    Assert.AreEqual(Resources.Msg_success_lr2_play_history_schema_uninstall, dialogs.Messages.Single().MessageBoxText);
                }
                else
                {
                    Assert.AreEqual(0, context.ReloadCount());
                    AssertInstalledSchema(scoreDbPath, expectedInstalled: true);
                    StringAssert.Contains(dialogs.Messages.Single().MessageBoxText, Resources.Msg_error_unexpected);
                }
            }
            finally
            {
                if (window?.IsVisible == true)
                {
                    window.CloseForOwnerShutdown();
                }
                context?.Settings.Dispose();
                Directory.Delete(scope, recursive: true);
            }
        });
    }

    /// <summary>有効なLR2環境のschema確認待ちでは再操作・撤去の無効表示と入口拒否を揃えます。通常Close要求と実Taskの終端を分け、取消後は同じDBで操作を再開します。</summary>
    [TestMethod]
    public void AdvancedDangerZone_SchemaUninstallActualButtonKeepsTaskUntilCancel()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string scope = CreateDangerSchemaScope(out Settings values, out string scoreDbPath);
            SettingsWindow? window = null;
            DangerDialogContext? context = null;
            var schemaDialog = new DangerSchemaDialogPort { HoldResult = true };
            try
            {
                var dialogs = new DangerDialogService();
                var store = new DangerApplicationDataStore();
                context = CreateDangerDialog(values, dialogs, schemaDialog, store);
                bool draftValue = !context.Settings.ShowRecommUpdatedMsg;
                context.Settings.ShowRecommUpdatedMsg = draftValue;
                var presentation = new RecordingPresentationPort();
                context.Settings.AttachPresentationPort(presentation);
                window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = context.Settings };
                windowTest.ShowAndWaitForContentRendered(window);
                ClickAdvancedDangerButton(window, Resources.Lr2_play_history_schema_uninstall);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(schemaDialog.Started.Task, "settings-schema-dialog-started");
                Assert.IsTrue(((Grid)window.FindName("settingDialogOperationGrid")).IsEnabled, "無関係な通常項目は操作可能です。");
                Button schemaButton = FindDescendants<Button>(window).Single(button => Equals(button.Content, Resources.Lr2_play_history_schema_uninstall));
                Button uninstallButton = FindDescendants<Button>(window).Single(button => Equals(button.Content, Resources.Settings_uninstall_application_data));
                Assert.IsFalse(schemaButton.IsEnabled);
                Assert.IsFalse(uninstallButton.IsEnabled);
                Task original = context.Settings.SettingsOperationCompletionTask;
                schemaButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                uninstallButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual(1, schemaDialog.CallCount);
                Assert.AreEqual(0, dialogs.Messages.Count);
                Assert.AreSame(original, context.Settings.SettingsOperationCompletionTask);
                Assert.IsFalse(original.IsCompleted);
                window.Close();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(1, presentation.CloseRequestCount, "通常Closeは実処理の取消や完了とは別に受け付けます。");
                Assert.AreEqual(0, store.CallCount);

                schemaDialog.Complete(UiInteractionStatus.CancelledByUser);
                AwaitViewOperationTerminal(context.Settings);

                Assert.IsTrue(window.IsVisible);
                Assert.IsTrue(schemaButton.IsEnabled);
                Assert.IsTrue(uninstallButton.IsEnabled);
                Assert.AreEqual(draftValue, context.Settings.ShowRecommUpdatedMsg);
                Assert.AreEqual(0, context.ReloadCount());
                AssertInstalledSchema(scoreDbPath, expectedInstalled: true);
            }
            finally
            {
                schemaDialog.Complete(UiInteractionStatus.CancelledByUser);
                if (context != null) { AwaitViewOperationTerminal(context.Settings); }
                if (window?.IsVisible == true)
                {
                    window.CloseForOwnerShutdown();
                }
                context?.Settings.Dispose();
                Directory.Delete(scope, recursive: true);
            }
        });
    }

    /// <summary>実 schema 操作の確認取消では DB を変えず、承認では実 DB を導入して表示・再読込み・成功通知を更新し、未保存draftを保ちます。成功通知のFailed/Task faultでも成功済みDBと必要再読込みを保ち、重複通知しません。</summary>
    [TestMethod]
    // 確認取消と、承認後の実 schema 導入を比較する。
    [DataRow(false, "accepted")]
    [DataRow(true, "accepted")]
    [DataRow(true, "failed-result")]
    [DataRow(true, "task-fault")]
    public void PlayerIntegrationSchema_InstallOrRepairActualButtonPreservesCancelAndSuccessOwnerContracts(bool accept, string noticeOutcome)
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string scope = CreateDangerSchemaScope(out Settings values, out string scoreDbPath);
            SettingsWindow? window = null;
            DangerDialogContext? context = null;
            try
            {
                Lr2PlayHistorySchemaCheckResult resetResult = new Lr2PlayHistorySchemaService(databaseScope).Uninstall(
                    scoreDbPath,
                    isLr2LinkedProfile: true,
                    Lr2PlayHistorySchemaUninstallMode.TablesAndTriggers);
                Assert.AreEqual(Lr2PlayHistorySchemaStatus.NotInstalled, resetResult.Status);

                var dialogs = new DangerDialogService
                {
                    ImmediateConfirmationResult = accept ? MessageBoxResult.OK : MessageBoxResult.Cancel,
                    MessageResult = noticeOutcome == "failed-result"
                        ? UiDialogResult.Failed(new IOException("schema success notice failed"))
                        : UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK),
                    MessageTaskFailure = noticeOutcome == "task-fault"
                        ? new IOException("schema success notice Task failed") : null
                };
                context = CreateDangerDialog(
                    values,
                    dialogs,
                    new DangerSchemaDialogPort(),
                    new DangerApplicationDataStore());
                bool draftValue = !context.Settings.ShowRecommUpdatedMsg;
                context.Settings.ShowRecommUpdatedMsg = draftValue;
                window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = context.Settings };
                windowTest.ShowAndWaitForContentRendered(window);

                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationPlayerIntegration");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var playerPage = (PlayerIntegrationSettingsPage)SettingsTabs.SelectedPage(window);
                SettingsField schemaField = FindDescendants<SettingsField>(playerPage)
                    .Single(field => Equals(field.Header, Resources.Lr2_play_history_schema_label));
                SettingsStatusBanner schemaBanner = FindDescendants<SettingsStatusBanner>(schemaField)
                    .Single(candidate => candidate.GetBindingExpression(ContentControl.ContentProperty)?.ParentBinding.Path?.Path
                        == nameof(SettingsDialogViewModel.Lr2PlayHistorySchemaStatusText));
                Button installOrRepairButton = FindDescendants<Button>(schemaField)
                    .Single(candidate => candidate.GetBindingExpression(ContentControl.ContentProperty)?.ParentBinding.Path?.Path
                        == nameof(SettingsDialogViewModel.Lr2PlayHistorySchemaInstallOrRepairButtonText));

                Assert.IsTrue(installOrRepairButton.IsEnabled,
                    "The compiled Player integration page install/repair button must be enabled for a NotInstalled schema.");
                installOrRepairButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, installOrRepairButton));

                TestUiDispatcherHost.AwaitTaskOnDispatcher(dialogs.ConfirmationStarted.Task, "settings-schema-confirmation");
                Assert.IsNotNull(dialogs.LastConfirmationRequest);
                StringAssert.Contains(dialogs.LastConfirmationRequest.MessageBoxText, scoreDbPath);
                AwaitViewOperationTerminal(context.Settings);
                TestUiDispatcherHost.ProcessQueuedPresentation();

                Assert.AreEqual(1, dialogs.ConfirmationCount);
                Assert.IsTrue(window.IsVisible);
                Assert.AreEqual(draftValue, context.Settings.ShowRecommUpdatedMsg);
                Assert.AreEqual(0, context.SettingsSession.SaveCount);

                if (accept)
                {
                    AssertInstalledSchema(scoreDbPath, expectedInstalled: true);
                    Assert.AreEqual(Lr2PlayHistorySchemaStatus.Installed, context.Settings.Lr2PlayHistorySchemaStatusSnapshot.Status);
                    Assert.IsFalse(context.Settings.CanInstallOrRepairLr2PlayHistorySchema);
                    Assert.IsFalse(installOrRepairButton.IsEnabled);
                    AssertSchemaBannerState(schemaBanner, "i", "Information");
                    Assert.AreEqual(1, context.ReloadCount());
                    Assert.AreEqual(1, dialogs.Messages.Count);
                    Assert.AreEqual(Resources.Msg_success_lr2_play_history_schema_install_or_repair, dialogs.Messages.Single().MessageBoxText);
                }
                else
                {
                    AssertInstalledSchema(scoreDbPath, expectedInstalled: false);
                    Assert.AreEqual(Lr2PlayHistorySchemaStatus.NotInstalled, context.Settings.Lr2PlayHistorySchemaStatusSnapshot.Status);
                    Assert.IsTrue(context.Settings.CanInstallOrRepairLr2PlayHistorySchema);
                    Assert.IsTrue(installOrRepairButton.IsEnabled);
                    AssertSchemaBannerState(schemaBanner, "!", "Warning");
                    Assert.AreEqual(0, context.ReloadCount());
                    Assert.AreEqual(0, dialogs.Messages.Count);
                }
            }
            finally
            {
                if (window?.IsVisible == true)
                {
                    if (context != null) { AwaitViewOperationTerminal(context.Settings); }
                    window.CloseForOwnerShutdown();
                }
                context?.Settings.Dispose();
                Directory.Delete(scope, recursive: true);
            }
        });
    }

    /// <summary>
    /// 実同期ボタンの確認取消・実受付拒否・受理成功を分け、実受付前の画面/環境候補保持と、受理後閉鎖・強制要求・実Task終端の所有を確認します。
    /// L/Pの使用中による拒否は、設定ウィンドウを閉じず候補を破棄せず、受付使用中の警告（本文・題名・Exclamation・OK）を設定ウィンドウの窓口で一度だけ表示します。
    /// 取消と受理では警告を表示せず、拒否の黙殺・警告の重複・取消での誤警告を検出します。
    /// </summary>
    /// <remarks>compiled buttonの接続をここで、実L/Pの競合と準備0をBmsLibraryLr2SongDbSyncTestsで分担します。</remarks>
    [TestMethod]
    [DataRow("cancel")]
    [DataRow("busy")]
    [DataRow("accepted")]
    public void SettingsWindow_ManualResyncClosesAndQueuesForcedWorkflow(string outcome)
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            string root = CreateDangerSchemaScope(out Settings values, out _);
            try
            {
                MainWindowViewModel owner = MainWindowViewModelTestFactory.Create();
                using SettingsDialogViewModel ownedDialogLifetime = owner.SettingDialog;
                var releaseAdmission = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseTerminal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var runtime = new RecordingManualResyncRuntime { Admitted = outcome == "accepted", AdmissionWait = releaseAdmission.Task, TerminalWait = releaseTerminal.Task };
                var dialogs = new DangerDialogService { HoldConfirmation = true };
                using SettingsDialogViewModel settings = CreateManualResyncSettingsDialog(owner, runtime, values, dialogs);
                string draft = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "candidate")).FullName, "song.db");
                StartupLibraryConstructionTestSupport.CreateSongDatabase(MainWindowViewModelTestFactory.GetComposition(owner).DatabaseScope, draft);
                var ownerWindow = new Window { Width = 320, Height = 200, ShowInTaskbar = false };
                var window = new SettingsWindow(dialogs) { DataContext = settings };
                Task? terminal = null;
                SettingsWindow? reopenedWindow = null;
                try
                {
                    scope.PrepareForOwnedPresentation(ownerWindow);
                    ownerWindow.Show(); ownerWindow.UpdateLayout();
                    window.Owner = ownerWindow;
                    scope.ShowAndWaitForContentRendered(window);
                    settings.SelectLr2DetailPathAsync(nameof(SettingsDialogViewModel.LR2SongDBPath), draft).GetAwaiter().GetResult();
                    ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationPlayerIntegration");
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    CheckBox BmtCheck(SettingsWindow current, string property) => FindDescendants<CheckBox>(current)
                        .Single(control => control.GetBindingExpression(ToggleButton.IsCheckedProperty)?.ParentBinding.Path.Path == property);
                    ComboBox BmtHash(SettingsWindow current) => FindDescendants<ComboBox>(current)
                        .Single(control => control.GetBindingExpression(Selector.SelectedValueProperty)?.ParentBinding.Path.Path == nameof(settings.BeatorajaBmtHashOutputMode));
                    BmtCheck(window, nameof(settings.EnableBeatorajaBmtOutput)).IsChecked = !values.EnableBeatorajaBmtOutput;
                    BmtCheck(window, nameof(settings.KeepBeatorajaBmtFilesWhenOutputDisabled)).IsChecked = !values.KeepBeatorajaBmtFilesWhenOutputDisabled;
                    BmtCheck(window, nameof(settings.RegisterBeatorajaBmtUrls)).IsChecked = !values.RegisterBeatorajaBmtUrls;
                    BmtHash(window).SelectedValue = values.BeatorajaBmtHashOutputMode == "Original" ? "PreferSha256Only" : "Original";
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.AreNotEqual(values.BeatorajaBmtHashOutputMode, settings.BeatorajaBmtHashOutputMode);
                    var navigation = (TabControl)window.FindName("settingsNavigation");
                    navigation.SelectedItem = window.FindName("navigationPlaylist");
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    navigation.SelectedItem = window.FindName("navigationPlayerIntegration");
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.AreEqual(!values.KeepBeatorajaBmtFilesWhenOutputDisabled, BmtCheck(window, nameof(settings.KeepBeatorajaBmtFilesWhenOutputDisabled)).IsChecked);
                    Button button = FindDescendants<Button>(window).Single(candidate => Equals(candidate.Content, Resources.Lr2_song_db_sync_data_resync));
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    terminal = settings.SettingsOperationCompletionTask;
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(dialogs.ConfirmationStarted.Task, "manual confirmation");
                    StringAssert.Contains(dialogs.LastConfirmationRequest.MessageBoxText, Resources.Settings_lr2_detailed_paths);
                    Assert.AreSame(window, dialogs.LastConfirmationRequest.Owner);
                    Assert.IsTrue(window.IsVisible);
                    Assert.AreEqual(draft, settings.LR2SongDBPath);
                    Assert.AreEqual(0, runtime.QueueCount);
                    dialogs.CompleteConfirmation(outcome == "cancel" ? MessageBoxResult.Cancel : MessageBoxResult.OK);
                    if (outcome != "cancel")
                    {
                        TestUiDispatcherHost.AwaitTaskOnDispatcher(runtime.QueueAccepted.Task, "manual runtime reached");
                        Assert.IsTrue(window.IsVisible, "runtimeへの委譲だけではまだ受理されていません。");
                        Assert.AreEqual(draft, settings.LR2SongDBPath);
                    }
                    releaseAdmission.TrySetResult();
                    if (outcome == "accepted")
                    {
                        TestUiDispatcherHost.AwaitTaskOnDispatcher(runtime.AdmissionReported.Task, "manual accepted");
                        Assert.IsFalse(window.IsVisible);
                        Assert.AreEqual(Path.Combine(root, "LR2files", "Database", "song.db"), settings.LR2SongDBPath);
                        Assert.AreNotEqual(values.EnableBeatorajaBmtOutput, settings.EnableBeatorajaBmtOutput, "手動閉鎖でも無関係な候補を実処理へ混ぜません。");
                        Assert.IsTrue(settings.CanCancelBmtSettings, "手動同期と無関係なBMT候補の同期取消可否は保持します。");
                        Assert.IsFalse(terminal.IsCompleted, "閉鎖後も実同期を追跡します。");
                    }
                    releaseTerminal.TrySetResult();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(terminal, "manual terminal");
                    Assert.AreEqual(outcome == "cancel" ? 0 : 1, runtime.QueueCount);
                    if (outcome != "accepted")
                    {
                        Assert.IsTrue(window.IsVisible);
                        Assert.AreEqual(draft, settings.LR2SongDBPath);
                        Assert.IsTrue(settings.CanCancelBmtSettings);
                    }
                    Assert.AreEqual(Path.Combine(root, "LR2files", "Database", "song.db"), values.LR2SongDBPath, "候補を確定環境へ便乗保存しません。");
                    Assert.AreEqual(1, dialogs.ConfirmationCount);
                    UiMessageRequest[] busyWarnings = dialogs.Messages
                        .Where(message => message.MessageBoxText == Resources.Warn_LibraryOperationBusy).ToArray();
                    Assert.AreEqual(outcome == "busy" ? 1 : 0, busyWarnings.Length, "L/Pの使用中による拒否だけを一度警告します。");
                    Assert.AreEqual(busyWarnings.Length, dialogs.Messages.Count, "使用中の警告以外の案内を表示しません。");
                    if (outcome == "busy")
                    {
                        Assert.AreEqual(Resources.Warning, busyWarnings[0].Caption);
                        Assert.AreEqual(MessageBoxImage.Exclamation, busyWarnings[0].Icon);
                        Assert.AreEqual(MessageBoxButton.OK, busyWarnings[0].Button);
                    }
                    if (outcome == "accepted")
                    {
                        reopenedWindow = new SettingsWindow(dialogs) { DataContext = settings, Owner = ownerWindow };
                        scope.ShowAndWaitForContentRendered(reopenedWindow);
                        ((TabControl)reopenedWindow.FindName("settingsNavigation")).SelectedItem = reopenedWindow.FindName("navigationPlayerIntegration");
                        TestUiDispatcherHost.ProcessQueuedPresentation();
                        Assert.AreEqual(values.EnableBeatorajaBmtOutput, settings.EnableBeatorajaBmtOutput);
                        Assert.AreEqual(values.KeepBeatorajaBmtFilesWhenOutputDisabled, settings.KeepBeatorajaBmtFilesWhenOutputDisabled);
                        Assert.AreEqual(values.RegisterBeatorajaBmtUrls, settings.RegisterBeatorajaBmtUrls);
                        Assert.AreEqual(values.BeatorajaBmtHashOutputMode, settings.BeatorajaBmtHashOutputMode);
                        Assert.AreEqual(values.EnableBeatorajaBmtOutput, BmtCheck(reopenedWindow, nameof(settings.EnableBeatorajaBmtOutput)).IsChecked);
                        Assert.AreEqual(values.KeepBeatorajaBmtFilesWhenOutputDisabled, BmtCheck(reopenedWindow, nameof(settings.KeepBeatorajaBmtFilesWhenOutputDisabled)).IsChecked);
                        Assert.AreEqual(values.RegisterBeatorajaBmtUrls, BmtCheck(reopenedWindow, nameof(settings.RegisterBeatorajaBmtUrls)).IsChecked);
                        Assert.AreEqual(values.BeatorajaBmtHashOutputMode, BmtHash(reopenedWindow).SelectedValue);
                        foreach (bool keep in new[] { true, false })
                        {
                            BmtCheck(reopenedWindow, nameof(settings.KeepBeatorajaBmtFilesWhenOutputDisabled)).IsChecked = keep;
                            FindDescendants<Button>(reopenedWindow).Single(control => Equals(control.Tag, "confirm:bmt")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            TestUiDispatcherHost.AwaitTaskOnDispatcher(settings.SettingsOperationCompletionTask, "reopened BMT confirmation");
                            Assert.AreEqual(keep, settings.KeepBeatorajaBmtFilesWhenOutputDisabled);
                            Assert.AreEqual(keep, values.KeepBeatorajaBmtFilesWhenOutputDisabled);
                        }
                    }
                }
                finally
                {
                    dialogs.CompleteConfirmation(MessageBoxResult.Cancel);
                    releaseAdmission.TrySetResult(); releaseTerminal.TrySetResult();
                    try { if (terminal != null) { TestUiDispatcherHost.AwaitTaskOnDispatcher(terminal, "manual cleanup"); } }
                    finally
                    {
                        try { reopenedWindow?.CloseForOwnerShutdown(); window.CloseForOwnerShutdown(); }
                        finally { ownerWindow.Close(); }
                    }
                }
            }
            finally { Directory.Delete(root, recursive: true); }
        });
    }

    /// <summary>実表示した分類と本文viewerはclient端へ届き、本文とheaderの16 DIPを一回だけ適用することを測定して二重insetを検出します。</summary>
    [TestMethod]
    public void SettingsWindow_SidebarReachesNativeClientEdgeWhilePageKeepsInnerSpacing()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create();
            var window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = owner.SettingDialog };
            try
            {
                windowTest.ShowAndWaitForContentRendered(window);
                window.UpdateLayout();

                var client = (FrameworkElement)window.Content;
                TabControl navigation = SettingsTabs.Navigation(window);
                TextBlock pageHeader = SettingsTabs.Header(window);
                ScrollViewer body = SettingsTabs.Body(window);
                var page = (FrameworkElement)SettingsTabs.SelectedPage(window);
                var presenter = (ScrollContentPresenter)body.Template.FindName("PART_ScrollContentPresenter", body);
                Rect navigationBounds = GetVisualBounds(client, navigation);
                Rect bodyBounds = GetVisualBounds(client, body);
                Rect headerBounds = GetVisualBounds(client, pageHeader);
                Rect pageBounds = GetVisualBounds(presenter, page);
                Assert.AreEqual(0d, navigationBounds.Left, 0.25d, "分類はclient左端へ届く。");
                Assert.AreEqual(0d, navigationBounds.Top, 0.25d, "分類はclient上端から始まる。");
                Assert.AreEqual(client.ActualHeight, navigationBounds.Bottom, 0.25d, "分類はclient下端へ届く。");
                Assert.AreEqual(client.ActualWidth, bodyBounds.Right, 0.25d, "本文viewerはclient右端へ届く。");
                Assert.AreEqual(16d, GetVisualBounds(body, presenter).Left, 0.25d, "本文左余白は一度だけ適用する。");
                Assert.AreEqual(0d, pageBounds.Left, 0.25d);
                Assert.AreEqual(presenter.ActualWidth, pageBounds.Right, 0.25d);
                Assert.AreEqual(headerBounds.Left, GetVisualBounds(client, page).Left, 0.25d);
                Assert.AreEqual(new Thickness(16), body.Padding);
            }
            finally
            {
                if (window.IsVisible)
                {
                    window.CloseForOwnerShutdown();
                }

                owner.SettingDialog.Dispose();
            }
        });
    }

    /// <summary>実Buttonの実行file選択を現在の右クリック行へ反映し、別のBrowseRequested入口の同期失敗・失敗通知の失敗でもdraftと選択を保持して再通知しません。</summary>
    [TestMethod]
    public void SettingsWindow_ExecutablePickerUpdatesSelectedRightClickDraft()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.RightClickActionsJson = "{\"webActions\":[],\"programActions\":[]}";
                values.OperationModeLR2DB = false;
                values.BMSRootPath = Path.GetTempPath();
                values.StandaloneBmsRootPaths = Path.GetTempPath();
                values.BMSInstallDir = Path.GetTempPath();
                values.ScanBmsFilesOnStartup = false;
                values.SkipInitPlaylistLoad = true;
            }));
            var dialogs = new RecordingSettingsRouteDialogService
            {
                FileResult = new UiFilePickerResult(
                    UiDialogStatus.Accepted,
                    fileNames: [@"C:\Tools\Chart Viewer.exe"])
            };
            var window = new SettingsWindow(dialogs) { DataContext = owner.SettingDialog };
            dialogs.ExpectedOwner = window;
            try
            {
                windowTest.ShowAndWaitForContentRendered(window);
                var navigation = (TabControl)window.FindName("settingsNavigation");

                owner.SettingDialog.RightClickActionSettingsEditor.AddProgramAction();
                navigation.SelectedItem = window.FindName("navigationRightClick");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                window.UpdateLayout();
                var rightClickPage = (RightClickSettingsPage)SettingsTabs.SelectedPage(window);
                FindDescendants<Button>(rightClickPage).Single(button =>
                    AutomationProperties.GetAutomationId(button) == "RightClickProgramExecutablePicker")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                TestUiDispatcherHost.ProcessQueuedPresentation();

                Assert.AreEqual(1, dialogs.FileRequests.Count);
                UiFilePickerRequest request = dialogs.FileRequests[0];
                Assert.AreSame(window, request.Owner);
                Assert.AreEqual(BeMusicSeeker.Properties.Resources.RightClick_executable_filter, request.Filter);
                Assert.AreEqual(string.Empty, request.FileName);
                RightClickProgramActionEditorRow selected = owner.SettingDialog
                    .RightClickActionSettingsEditor.SelectedProgramAction;
                Assert.AreEqual(@"C:\Tools\Chart Viewer.exe", selected.ExecutablePath);
                Assert.AreEqual("Chart Viewer", selected.Name);
                string previousUbmplay = owner.SettingDialog.uBMplayPath;
                dialogs.FileSynchronousFailure = new IOException("executable picker synchronous failure");
                dialogs.MessageResult = UiDialogResult.Failed(new IOException("executable notice failure"));
                navigation.SelectedItem = window.FindName("navigationPlayback");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var playbackPage = (PlaybackSettingsPage)SettingsTabs.SelectedPage(window);
                var ubmplay = (RadioButton)playbackPage.FindName("radioButtonPlayuBMplay");
                typeof(RadioButton).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(ubmplay, null);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                window.UpdateLayout();
                SettingsPathPicker picker = FindDescendants<SettingsPathPicker>(playbackPage).Single(candidate =>
                    candidate.GetBindingExpression(SettingsPathPicker.PathProperty)?.ParentBinding.Path?.Path
                        == nameof(SettingsDialogViewModel.uBMplayPath));
                Assert.IsTrue(picker.IsVisible, "選択した外部playerの可視pickerから実BrowseRequestedへ進みます。");
                FindDescendants<Button>(picker).Single(button => Equals(button.Content, picker.BrowseText))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(previousUbmplay, owner.SettingDialog.uBMplayPath);
                Assert.AreSame(selected, owner.SettingDialog.RightClickActionSettingsEditor.SelectedProgramAction);
                Assert.AreEqual(@"C:\Tools\Chart Viewer.exe", selected.ExecutablePath);
                Assert.AreEqual(1, dialogs.MessageRequests.Count, "失敗通知の失敗を再通知しない。");
            }
            finally
            {
                try
                {
                    if (window.IsVisible) { window.CloseForOwnerShutdown(); }
                }
                finally { owner.SettingDialog.Dispose(); }
            }
        });
    }

    /// <summary>Web・プログラムの各セクションの実復元ボタンが有効であり、それぞれ自分の側の確認を一回出して、自分の側の保存値だけを既定値へ戻すことを確認します。</summary>
    /// <remarks>取消・表示失敗、不正な保存値、他方の未確定入力の保持はVM側の RightClickRestoreDefaults_ReplacesOnlyRequestedSideAfterConfirmation が分担します。</remarks>
    [TestMethod]
    public void SettingsWindow_RightClickRestoreButtonsConfirmAndRestoreTheirOwnSection()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            const string originalJson = "{\"webActions\":[{\"id\":\"custom\",\"name\":\"Custom\",\"urlTemplate\":\"https://example.test/{md5}\",\"enabled\":true,\"chartKind\":\"All\"}],\"programActions\":[{\"id\":\"viewer\",\"name\":\"Viewer\",\"executablePath\":\"C:\\\\Tools\\\\viewer.exe\",\"argumentTemplate\":\"{filePath}\",\"enabled\":true}]}";
            Settings settings = TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.RightClickActionsJson = originalJson;
                values.OperationModeLR2DB = false;
                values.BMSRootPath = Path.GetTempPath();
                values.StandaloneBmsRootPaths = Path.GetTempPath();
                values.BMSInstallDir = Path.GetTempPath();
                values.ScanBmsFilesOnStartup = false;
                values.SkipInitPlaylistLoad = true;
            });
            var dialogs = new RecordingSettingsRouteDialogService { ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK) };
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(settings, settingsDialogs: dialogs);
            using BeMusicSeeker.ViewModels.SettingsDialogViewModel ownerSettingsLifetime = owner.SettingDialog;
            var window = new SettingsWindow(dialogs) { DataContext = owner.SettingDialog };
            dialogs.ExpectedOwner = window;
            try
            {
                window.Measure(new Size(820, 760));
                window.Arrange(new Rect(0, 0, 820, 760));
                window.UpdateLayout();
                var navigation = (TabControl)window.FindName("settingsNavigation");
                navigation.SelectedItem = window.FindName("navigationRightClick");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var page = (RightClickSettingsPage)SettingsTabs.SelectedPage(window);
                Button FindButton(string automationId) => FindDescendants<Button>(page).Single(button =>
                    AutomationProperties.GetAutomationId(button) == automationId);
                Button restoreWeb = FindButton("RightClickWebRestoreDefaults");
                Button restorePrograms = FindButton("RightClickProgramRestoreDefaults");
                Assert.IsTrue(restoreWeb.IsEnabled);
                Assert.IsTrue(restorePrograms.IsEnabled);
                Assert.AreEqual(0, dialogs.ConfirmationRequests.Count);

                restorePrograms.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, restorePrograms));
                TestUiDispatcherHost.ProcessQueuedPresentation();

                Assert.AreEqual(Resources.Confirm_RightClickRestoreProgramDefaults, dialogs.ConfirmationRequests.Single().MessageBoxText);
                RightClickActionSettings saved = RightClickActionSettingsSerializer.Parse(settings.RightClickActionsJson).Settings!;
                Assert.AreEqual(0, saved.ProgramActions.Count);
                Assert.AreEqual("custom", saved.WebActions.Single().Id);

                restoreWeb.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, restoreWeb));
                TestUiDispatcherHost.ProcessQueuedPresentation();

                Assert.AreEqual(2, dialogs.ConfirmationRequests.Count);
                Assert.AreEqual(Resources.Confirm_RightClickRestoreWebDefaults, dialogs.ConfirmationRequests[1].MessageBoxText);
                Assert.AreEqual(RightClickActionSettingsDefaults.SerializedJson, settings.RightClickActionsJson);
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


    /// <summary>URI の一時エラーを持つ未変更画面を取消ボタンで閉じ、再表示時だけ両エラーを通知付きで解除し保存 URI を保つことを確認します。</summary>
    /// <remarks>拒否ごとに役割ごとの文言で1件だけ通知し、言語の切替・ページ移動・閉鎖・再表示では再通知せず、確認を出さないことも確認します。</remarks>
    [TestMethod]
    public void PlaylistUriValidation_CancelWithoutDraftChangesStartsNextPresentationClean()
    {
        AssertPlaylistUriValidationClearedOnReopen(PlaylistUriCompletionRoute.CancelButton);
    }

    /// <summary>URI の一時エラーを持つ未変更画面を native Close で閉じ、次の表示で両エラーを解除して以前の表示状態を引き継がないことを確認します。</summary>
    /// <remarks>拒否ごとに役割ごとの文言で1件だけ通知し、言語の切替・ページ移動・閉鎖・再表示では再通知せず、確認を出さないことも確認します。</remarks>
    [TestMethod]
    public void PlaylistUriValidation_NativeCloseWithoutDraftChangesStartsNextPresentationClean()
    {
        AssertPlaylistUriValidationClearedOnReopen(PlaylistUriCompletionRoute.NativeClose);
    }

    /// <summary>
    /// 条件：保存先を所有する設定で、実のPlaylistページの表URL欄へ実BindingのUpdateSourceでFTPのURLを一度確定します。
    /// 期待結果：設定の公開値と、保存先を読み直した値がそのURLになり、拒否の理由は空で、通知と確認は0件です。
    /// 検出する誤り：TSVと同じHTTP(S)限定の検査で表URLを拒否する、公開だけ・保存だけで済ませる、読取り時に既定のURLへ戻す、受理したのに拒否の理由・通知・確認を出す。
    /// </summary>
    [TestMethod]
    public void PlaylistUriValidation_TableListFtpUriIsAcceptedPublishedAndSaved()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string directory = Path.Combine(CaseWorkspace.RootDirectory, "settings-table-ftp-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            string settingsPath = Path.Combine(directory, "user.config");
            var accepted = new Uri("ftp://example.com/table.html");
            var notifications = new SettingsDialogHarness.RecordingDialogService
            {
                MessageResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK)
            };
            MainWindowViewModel? owner = null;
            SettingsWindow? window = null;
            Exception? primaryFailure = null;
            try
            {
                Settings settings = TestSettingsFactory.OpenSettings(settingsPath);
                settings.OperationModeLR2DB = false;
                settings.Save();
                Assert.AreNotEqual(accepted, settings.TableListURL, "確定前の表URLは対象のURLと異なります。");
                var composition = new ApplicationComposition(
                    runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(),
                    settingsEditSession: new SettingsEditSession(settings), settingsDialogService: notifications,
                    uiScheduler: new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                    applicationLifetime: TestApplicationContext.CreateLifetime(), cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                    dialogService: UndeclaredDialogs.Create());
                owner = composition.CreateMainWindowViewModelForTest();
                SettingsDialogViewModel viewModel = owner.SettingDialog;
                window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = viewModel };
                windowTest.ShowAndWaitForContentRendered(window);
                var navigation = (TabControl)window.FindName("settingsNavigation");
                navigation.SelectedItem = navigation.Items.OfType<TabItem>().Single(item => item.Name == "navigationPlaylist");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var playlistPage = (FrameworkElement)SettingsTabs.SelectedPage(window);
                TextBox tableInput = FindDescendants<TextBox>(playlistPage).Single(control => control.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path.Path == nameof(viewModel.TableListURL));
                tableInput.Text = accepted.ToString();
                (tableInput.GetBindingExpression(TextBox.TextProperty) ?? throw new AssertFailedException("表URLのBindingがありません。")).UpdateSource();
                TestUiDispatcherHost.ProcessQueuedPresentation();

                Assert.AreEqual(accepted, settings.TableListURL, "公開した設定の値です。");
                Assert.AreEqual(accepted, viewModel.TableListURL, "VMの公開値です。読取りの再検査で既定へ戻しません。");
                AssertSettingsSaved(settings.Deferred.FlushAsync(), "表URLの保存");
                Assert.AreEqual(accepted, TestSettingsFactory.OpenSettings(settingsPath).TableListURL, "保存先を読み直した値です。");
                Assert.AreEqual(string.Empty, viewModel.TableListUriValidationMessage);
                Assert.AreEqual(0, notifications.MessageCount);
                Assert.AreEqual(0, notifications.ConfirmationCount);
            }
            catch (Exception failure) { primaryFailure = failure; throw; }
            finally
            {
                // 閉鎖が投げても VM の破棄を行います。本体が失敗している場合は、後片付けの失敗を出力して捨て、本体の失敗を置き換えません。
                var cleanupFailures = new List<Exception>();
                try { window?.CloseForOwnerShutdown(); }
                catch (Exception failure) { cleanupFailures.Add(failure); }
                try { owner?.SettingDialog.Dispose(); }
                catch (Exception failure) { cleanupFailures.Add(failure); }
                if (cleanupFailures.Count > 0)
                {
                    var cleanupFailure = new AggregateException("table list ftp cleanup", cleanupFailures);
                    if (primaryFailure == null) { throw cleanupFailure; }
                    Console.WriteLine(cleanupFailure);
                }
            }
        });
    }

    /// <summary>履歴表示要求に設定 Window を owner として渡し、生成した履歴画面へ同じ設定を渡して draft を変更しないことを確認します。</summary>
    [TestMethod]
    public void SettingsWindow_ReleaseNotesUsesInjectedOwnedWindowRouteWithoutChangingDraft()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create();
            using SettingsDialogViewModel ownedDialogLifetime = owner.SettingDialog;
            var dialogs = new RecordingReleaseNotesDialogService();
            var window = new SettingsWindow(dialogs) { DataContext = owner.SettingDialog };
            dialogs.ExpectedOwner = window;
            string folderNameFormatBefore = owner.SettingDialog.FolderNameFormat;

            try
            {
                window.HandleShowReleaseNotesAsync().GetAwaiter().GetResult();

                Assert.AreEqual(1, dialogs.WindowCount);
                Assert.AreSame(owner.SettingDialog, dialogs.CreatedWindow!.DataContext);
                Assert.AreEqual(WindowStartupLocation.CenterOwner, dialogs.CreatedWindow.WindowStartupLocation);
                Assert.IsFalse(dialogs.CreatedWindow.ShowInTaskbar);
                Assert.AreEqual(folderNameFormatBefore, owner.SettingDialog.FolderNameFormat);
            }
            finally
            {
                try
                {
                    dialogs.CreatedWindow?.Close();
                }
                finally
                {
                    window.CloseForOwnerShutdown();
                }
            }
        });
    }

    /// <summary>導入先・検索 root・追加出力先・backup・restore・履歴 preset の各要求に正しい owner と選択条件を渡し、候補破棄確認とrestoreの取消／picker失敗を同じ注入先へ配送することを確認します。</summary>
    [TestMethod]
    public void SettingsWindow_RemainingDialogRoutesUseInjectedServiceAndPreserveOutcomeContracts()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string scope = Path.Combine(CaseWorkspace.RootDirectory, "bemusicseeker-settings-dialog-routes-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scope);
            string installDirectory = Path.Combine(scope, "install");
            string searchRoot = Path.Combine(scope, "search-root");
            string additionalOutputBase = Path.Combine(scope, "additional-output");
            Directory.CreateDirectory(installDirectory);
            Directory.CreateDirectory(searchRoot);
            Directory.CreateDirectory(additionalOutputBase);

            SettingsWindow? window = null;
            try
            {
                Settings settings = TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = false;
            });
                var dialogs = new RecordingSettingsRouteDialogService(searchRoot, additionalOutputBase);
                MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(settings, settingsDialogs: dialogs);
                using BeMusicSeeker.ViewModels.SettingsDialogViewModel ownerSettingsLifetime = owner.SettingDialog;
                window = new SettingsWindow(dialogs)
                {
                    DataContext = owner.SettingDialog,
                    PlaylistWorkspace = owner.PlaylistWorkspace
                };
                windowTest.ShowAndWaitForContentRendered(window);
                dialogs.ExpectedOwner = window;

                Assert.IsNotNull(window.PlaylistWorkspace.PlaylistTreeTables);
                window.HandleAddBmsSearchRootPathsAsync().GetAwaiter().GetResult();
                dialogs.ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.Yes);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(window.HandleAddCustomFolderAdditionalOutputBase(), "additional-output-route-terminal");
                Assert.AreEqual(1, dialogs.ConfirmationRequests.Count, "BMS候補から出力への切替は同じ設定確認サービスへ一回配送します。");
                StringAssert.Contains(dialogs.ConfirmationRequests[0].MessageBoxText, Resources.Standalone_BMSDirectories.Trim().TrimEnd(':', '：'));
                window.HandlePlaylistBackupAsync().GetAwaiter().GetResult();

                dialogs.ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.No);
                window.HandlePlaylistRestoreAsync().GetAwaiter().GetResult();

                dialogs.ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.Yes);
                dialogs.FileResult = new UiFilePickerResult(
                    UiDialogStatus.Failed,
                    error: new InvalidOperationException("restore picker failed"));
                Assert.ThrowsExactly<InvalidOperationException>(
                    () => window.HandlePlaylistRestoreAsync().GetAwaiter().GetResult());

                window.HandleAddPlayHistoryFolderDisplayPreset();

                Assert.AreEqual(2, dialogs.FolderRequests.Count);
                Assert.IsTrue(dialogs.FolderRequests[0].Multiselect);
                Assert.IsTrue(dialogs.FolderRequests[1].Multiselect);
                Assert.IsTrue(dialogs.FolderRequests.All(request => ReferenceEquals(window, request.Owner)));
                Assert.AreEqual(1, dialogs.SaveFileRequests.Count);
                Assert.AreEqual("BeMusicSeeker_backup.sql", dialogs.SaveFileRequests[0].FileName);
                Assert.AreEqual(".sql", dialogs.SaveFileRequests[0].DefaultExtension);
                Assert.AreEqual(Resources.Sql_file_exts, dialogs.SaveFileRequests[0].Filter);
                Assert.IsTrue(dialogs.SaveFileRequests[0].AddExtension);
                Assert.AreSame(window, dialogs.SaveFileRequests[0].Owner);
                Assert.AreEqual(3, dialogs.ConfirmationRequests.Count);
                UiConfirmationRequest[] restoreConfirmations = dialogs.ConfirmationRequests
                    .Where(request => request.MessageBoxText.StartsWith(Resources.Confirm_RestorePlaylistBackup, StringComparison.Ordinal)).ToArray();
                Assert.AreEqual(2, restoreConfirmations.Length);
                Assert.IsTrue(restoreConfirmations.All(request => ReferenceEquals(window, request.Owner)));
                Assert.AreEqual(1, dialogs.FileRequests.Count);
                Assert.AreEqual(UiDialogStatus.Failed, dialogs.FileResult.Status);
                Assert.AreSame(window, dialogs.FileRequests[0].Owner);
                Assert.AreEqual(typeof(PlayHistoryFolderDisplayPresetEditDialog), dialogs.LastWindowType);
                Assert.AreSame(window, dialogs.LastWindowOwner);
                Assert.IsInstanceOfType<PlayHistoryFolderDisplayPresetEditDialog>(dialogs.LastCreatedWindow);
                CollectionAssert.DoesNotContain(owner.SettingDialog.AvailableBMSDirectories, searchRoot);
                CollectionAssert.AreEqual(owner.SettingDialog.ConfirmedBMSDirectories.ToArray(), owner.SettingDialog.AvailableBMSDirectories);
                CollectionAssert.Contains(owner.SettingDialog.CustomFolderAdditionalOutputBaseDirList, additionalOutputBase);
            }
            finally
            {
                if (window?.IsVisible == true)
                {
                    window.CloseForOwnerShutdown();
                }
                Directory.Delete(scope, recursive: true);
            }
        });
    }

    /// <summary>
    /// 条件：設定の初期化中（起動の操作ブロック中）に、LR2 の手動再同期を要求します。通知の表示は成功、失敗（Failed）、窓口の例外のいずれかです。
    /// 期待結果：適用拒否の通知（本文 Msg_settings_apply_blocked_during_initialization、見出し Warning、OK、Exclamation、Owner は SettingsWindow）が
    /// SettingsWindow の窓口へちょうど 1 件届き、確認は届きません。表示できた場合は成功で終わります。
    /// 失敗では route の Task が失敗し、Failed の例外または窓口の例外を辿れます（Failed は InvalidOperationException の InnerException）。
    /// どの場合も確認と再同期は開始せず、SettingsOperationCompletionTask は新しく開始されません。
    /// 検出する誤り：通知の宛先や Owner の取り違え、表示失敗の握りつぶし、通知の失敗後の確認や再同期の開始。
    /// </summary>
    [TestMethod]
    [DataRow("shown")]
    [DataRow("failed")]
    [DataRow("faulted")]
    public void SettingsWindow_ApplyBlockedNotification_UsesWindowDialogsAndPropagatesPresentationFailure(string scenario)
    {
        var failure = new InvalidOperationException("apply blocked notification presentation failure");
        var dialogs = new RecordingSettingsRouteDialogService();
        switch (scenario)
        {
            case "failed": dialogs.MessageResult = UiDialogResult.Failed(failure); break;
            case "faulted": dialogs.MessageFailure = failure; break;
        }

        TestUiDispatcherHost.Invoke(() =>
        {
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create();
            using SettingsDialogViewModel ownerSettingsLifetime = owner.SettingDialog;
            var window = new SettingsWindow(dialogs) { DataContext = owner.SettingDialog };
            owner.ProgressHub.StartupProgress.SetStartupUiInteractionBlocked(true);
            try
            {
                Assert.IsTrue(owner.SettingDialog.IsSettingsOperationAvailable);
                Assert.IsTrue(owner.SettingDialog.IsLr2SongDbSyncDataResyncBlockedByLibraryOperation);
                Task operationBefore = owner.SettingDialog.SettingsOperationCompletionTask;

                Task route = window.HandleLr2SongDbSyncDataResyncAsync();
                Exception? thrown = null;
                try { TestUiDispatcherHost.AwaitTaskOnDispatcher(route, "apply-blocked-notification-route"); }
                catch (Exception exception) { thrown = exception; }

                Assert.AreEqual(1, dialogs.MessageRequests.Count);
                Assert.AreEqual(0, dialogs.ConfirmationRequests.Count);
                UiMessageRequest request = dialogs.MessageRequests[0];
                Assert.AreEqual(Resources.Msg_settings_apply_blocked_during_initialization, request.MessageBoxText);
                Assert.AreEqual(Resources.Warning, request.Caption);
                Assert.AreEqual(MessageBoxButton.OK, request.Button);
                Assert.AreEqual(MessageBoxImage.Exclamation, request.Icon);
                Assert.AreSame(window, request.Owner);
                Assert.AreSame(operationBefore, owner.SettingDialog.SettingsOperationCompletionTask);
                switch (scenario)
                {
                    case "shown":
                        Assert.IsNull(thrown);
                        break;
                    case "failed":
                        Assert.IsNotNull(thrown);
                        Assert.IsInstanceOfType<InvalidOperationException>(thrown);
                        Assert.AreSame(failure, thrown.InnerException);
                        break;
                    default:
                        Assert.IsNotNull(thrown);
                        Assert.IsTrue(ReferenceEquals(failure, thrown) || ReferenceEquals(failure, thrown.InnerException));
                        break;
                }
            }
            finally
            {
                owner.ProgressHub.StartupProgress.SetStartupUiInteractionBlocked(false);
                window.CloseForOwnerShutdown();
                TestUiDispatcherHost.ProcessQueuedPresentation();
            }
        });
    }

    /// <summary>
    /// 条件：プレイ履歴の表示プリセットの編集ダイアログ（設定の窓口を ctor で受け取ったもの）で、名前を空白にして保存の Click を発生させます。
    /// 通知の表示は成功、失敗（Failed）、窓口の例外のいずれかです。
    /// 期待結果：ハンドラーの終端は失敗せず、設定の窓口へ検証エラー（Error_PlayHistoryFolderPresetNameEmpty、見出し Error、OK、Hand、Owner は編集ダイアログ）が
    /// ちょうど 1 件届き、確認は届きません。DialogResult は null のままで、プリセットの件数・選択・保存済みの JSON は変わりません。
    /// 表示の失敗は任意の通知としてログに残すだけで、保存の成功や閉じる動作に読み替えません。
    /// 検出する誤り：検証エラーの宛先や Owner の取り違え、表示失敗による保存・閉じる動作、例外の流出。
    /// </summary>
    [TestMethod]
    [DataRow("shown")]
    [DataRow("failed")]
    [DataRow("faulted")]
    public void PlayHistoryPresetDialog_ValidationError_UsesSettingsDialogsAndKeepsStateOnPresentationFailure(string scenario)
    {
        var failure = new InvalidOperationException("preset validation notification presentation failure");
        var dialogs = new RecordingSettingsRouteDialogService();
        switch (scenario)
        {
            case "failed": dialogs.MessageResult = UiDialogResult.Failed(failure); break;
            case "faulted": dialogs.MessageFailure = failure; break;
        }

        TestUiDispatcherHost.Invoke(() =>
        {
            Settings settings = TestSettingsFactory.CreateIsolatedSettings();
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(settings, settingsDialogs: dialogs);
            using SettingsDialogViewModel ownerSettingsLifetime = owner.SettingDialog;
            var window = new SettingsWindow(dialogs) { DataContext = owner.SettingDialog, PlaylistWorkspace = owner.PlaylistWorkspace };
            dialogs.ExpectedOwner = window;
            PlayHistoryFolderDisplayPresetEditDialog? dialog = null;
            try
            {
                window.HandleAddPlayHistoryFolderDisplayPreset();
                dialog = (PlayHistoryFolderDisplayPresetEditDialog)dialogs.LastCreatedWindow;
                var session = (PlayHistoryFolderDisplayPresetEditSession)dialog.DataContext;
                session.Name = "   ";
                int presetCount = owner.SettingDialog.PlayHistoryFolderDisplayPresets.Count;
                PlayHistoryFolderDisplayPresetEditor? selected = owner.SettingDialog.SelectedPlayHistoryFolderDisplayPreset;
                string savedJson = settings.PlayHistoryDisplayTargetSetsJson;
                Button save = FindLogicalButton(dialog, "PlayHistoryPresetSave")
                    ?? throw new AssertFailedException("保存ボタンがありません。");

                Task completion = MainWindowEventCompletion.CaptureAsyncEventCompletion(
                    () => save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, save)));
                TestUiDispatcherHost.AwaitTaskOnDispatcher(completion, "preset-validation-click");

                Assert.AreEqual(1, dialogs.MessageRequests.Count);
                Assert.AreEqual(0, dialogs.ConfirmationRequests.Count);
                UiMessageRequest request = dialogs.MessageRequests[0];
                Assert.AreEqual(Resources.Error_PlayHistoryFolderPresetNameEmpty, request.MessageBoxText);
                Assert.AreEqual(Resources.Error, request.Caption);
                Assert.AreEqual(MessageBoxButton.OK, request.Button);
                Assert.AreEqual(MessageBoxImage.Hand, request.Icon);
                Assert.AreSame(dialog, request.Owner);
                Assert.IsNull(dialog.DialogResult);
                Assert.AreEqual(presetCount, owner.SettingDialog.PlayHistoryFolderDisplayPresets.Count);
                Assert.AreSame(selected, owner.SettingDialog.SelectedPlayHistoryFolderDisplayPreset);
                Assert.AreEqual(savedJson, settings.PlayHistoryDisplayTargetSetsJson);
            }
            finally
            {
                dialog?.Close();
                window.CloseForOwnerShutdown();
                TestUiDispatcherHost.ProcessQueuedPresentation();
            }
        });
    }

    private static Button? FindLogicalButton(DependencyObject root, string automationId)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is Button button && AutomationProperties.GetAutomationId(button) == automationId)
            {
                return button;
            }
            if (child is DependencyObject element && FindLogicalButton(element, automationId) is { } found)
            {
                return found;
            }
        }
        return null;
    }

    /// <summary>出力への候補切替確認の表示不能をTaskの失敗として保ち、実Buttonでは一回通知して回収します。失敗では実設定・BMS候補・未受理出力を保持し、次の明示操作だけが保存します。</summary>
    /// <remarks>WindowとViewModelへ同じ確認サービスを構成し、OwnerUnavailableと元例外付きFailedを取消・承認から区別します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SettingsWindow_OutputCandidateConfirmationFailurePreservesCauseAndAllowsNextExplicitClick(bool failedWithException)
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string directory = Path.Combine(CaseWorkspace.RootDirectory, "settings-output-confirmation-failure-" + Guid.NewGuid().ToString("N"));
            MainWindowViewModel? owner = null;
            SettingsWindow? window = null;
            Exception? primaryFailure = null;
            try
            {
                string install = Directory.CreateDirectory(Path.Combine(directory, "Install")).FullName;
                string staged = Directory.CreateDirectory(Path.Combine(directory, "Staged")).FullName;
                string additional = Directory.CreateDirectory(Path.Combine(directory, "Additional")).FullName;
                string settingsPath = Path.Combine(directory, "user.config");
                Settings settings = TestSettingsFactory.OpenSettings(settingsPath);
                settings.OperationModeLR2DB = false;
                settings.BMSRootPath = install;
                settings.StandaloneBmsRootPaths = install;
                settings.BMSInstallDir = install;
                settings.LR2CustomFolderOutputBaseDir = string.Empty;
                settings.LR2CustomFolderOutputBaseDirRootType = string.Empty;
                settings.LR2CustomFolderAdditionalOutputBaseDirs = "[]";
                settings.Save();
                var original = new IOException("output confirmation presenter failed");
                var dialogs = new RecordingSettingsRouteDialogService
                {
                    ConfirmationResult = failedWithException ? UiDialogResult.Failed(original) : UiDialogResult.NotShown(UiDialogStatus.OwnerUnavailable)
                };
                var composition = new ApplicationComposition(
                    runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(),
                    settingsEditSession: new SettingsEditSession(settings), settingsDialogService: dialogs,
                    uiScheduler: new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                    applicationLifetime: TestApplicationContext.CreateLifetime(), cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                    dialogService: UndeclaredDialogs.Create());
                owner = composition.CreateMainWindowViewModelForTest();
                window = new SettingsWindow(dialogs) { DataContext = owner.SettingDialog, PlaylistWorkspace = owner.PlaylistWorkspace };
                windowTest.ShowAndWaitForContentRendered(window);
                dialogs.ExpectedOwner = window;
                TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.SettingDialog.AddBmsSearchRootPathsAsync([staged]), "output-confirmation-bms-input");
                byte[] before = File.ReadAllBytes(settingsPath);
                void AssertUnaccepted()
                {
                    CollectionAssert.AreEqual(before, File.ReadAllBytes(settingsPath));
                    CollectionAssert.Contains(owner.SettingDialog.AvailableBMSDirectories, staged);
                    Assert.AreEqual(0, owner.SettingDialog.CustomFolderAdditionalOutputBaseDirList.Count);
                    Assert.IsFalse(composition.OperationAdmission.IsActive);
                    Assert.IsFalse(composition.PlaylistOperationAdmission.IsActive);
                    Assert.AreEqual(0, Directory.EnumerateFileSystemEntries(additional).Count());
                }
                dialogs.FolderResults.Enqueue(new UiFolderPickerResult(UiDialogStatus.Accepted, [additional]));
                Exception? confirmationFailure = null;
                try { TestUiDispatcherHost.AwaitTaskOnDispatcher(window.HandleAddCustomFolderAdditionalOutputBase(), "output-confirmation-direct-failure"); }
                catch (Exception failure) { confirmationFailure = failure; }
                Assert.IsInstanceOfType<InvalidOperationException>(confirmationFailure);
                if (failedWithException) { Assert.AreSame(original, confirmationFailure.InnerException); }
                else { StringAssert.Contains(confirmationFailure.Message, nameof(UiDialogStatus.OwnerUnavailable)); }
                AssertUnaccepted();
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationPlaylist");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var page = (FrameworkElement)SettingsTabs.SelectedPage(window);
                ListBox list = FindDescendants<ListBox>(page).Single(item => item.Name == "additionalOutputList");
                Button add = FindDescendants<Button>((DependencyObject)list.Parent).Single(button => Equals(button.Content, Resources.Add));
                void ClickAndAwait()
                {
                    dialogs.FolderResults.Enqueue(new UiFolderPickerResult(UiDialogStatus.Accepted, [additional]));
                    Task click = MainWindowEventCompletion.CaptureAsyncEventCompletion(() => add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, add)));
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(click, "output-confirmation-button-event");
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.SettingDialog.SettingsOperationCompletionTask, "output-confirmation-button-terminal");
                }
                ClickAndAwait();
                AssertUnaccepted();
                Assert.AreEqual(1, dialogs.MessageRequests.Count, "実Buttonは表示失敗を取消に丸めず、一回だけ結果を通知します。");
                TestUiDispatcherHost.AssertNoUnhandledExceptions("共有Dispatcherの期間");
                Assert.IsTrue(window.IsVisible);
                dialogs.ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK);
                ClickAndAwait();
                Settings fresh = TestSettingsFactory.OpenSettings(settingsPath);
                CollectionAssert.AreEqual(new[] { additional }, CustomFolderOutputBaseRegistry.DeserializeBaseDirectories(fresh.LR2CustomFolderAdditionalOutputBaseDirs).ToArray());
                CollectionAssert.AreEqual(new[] { install }, owner.SettingDialog.AvailableBMSDirectories);
                Assert.AreEqual(install, fresh.StandaloneBmsRootPaths);
                Assert.AreEqual(3, dialogs.ConfirmationRequests.Count);
                Assert.AreEqual(1, dialogs.MessageRequests.Count);
                TestUiDispatcherHost.AssertNoUnhandledExceptions("共有Dispatcherの期間");
                Assert.IsTrue(dialogs.FolderRequests.All(request => ReferenceEquals(window, request.Owner)));
                Assert.IsTrue(window.IsVisible);
            }
            catch (Exception failure) { primaryFailure = failure; throw; }
            finally
            {
                var cleanupFailures = new List<Exception>();
                void Cleanup(Action action) { try { action(); } catch (Exception failure) { cleanupFailures.Add(failure); } }
                if (window != null)
                {
                    Cleanup(() => TestUiDispatcherHost.AwaitTaskOnDispatcher(owner?.SettingDialog.SettingsOperationCompletionTask ?? Task.CompletedTask, "output-confirmation-cleanup"));
                    Cleanup(window.CloseForOwnerShutdown);
                }
                if (owner != null)
                {
                    Cleanup(() => TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.ShellShutdownWorkflow.RequestWindowCloseAsync(), "output-confirmation-owner-cleanup"));
                    Cleanup(owner.SettingDialog.Dispose);
                }
                Cleanup(() => Directory.Delete(directory, recursive: true));
                if (cleanupFailures.Count > 0)
                {
                    var cleanupFailure = new AggregateException("output confirmation cleanup", cleanupFailures);
                    if (primaryFailure == null) { throw cleanupFailure; }
                    Console.WriteLine(cleanupFailure);
                }
            }
        });
    }

    /// <summary>実backupボタンからatomic writerの公開を失敗させ、旧bytes・一回の結果通知・grid再開と次の明示保存を保ちます。成功/失敗/取消でも別のBMT候補を保存・破棄しません。picker取消では通知・変更を始めません。</summary>
    /// <remarks>実BAMLのasyncイベントとWorkspace・ファイル公開を接続し、失敗ダイアログがさらに失敗してもdispatcherへ漏れないことを観測します。</remarks>
    [TestMethod]
    public void BackupPage_WriteFailureAndBrokenNoticeRetainBytesAndAcceptNextExplicitClick()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string directory = Path.Combine(CaseWorkspace.RootDirectory, "settings-backup-boundary-" + Guid.NewGuid().ToString("N"));
            Logger logger = Ribbit.Logging.NLogWrapper.GetLogger(typeof(SettingsWindowPresentationTests));
            FieldInfo? fileLoggerProvider = typeof(Ribbit.Logging.NLogWrapper).GetField("_FileLogger", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.IsNotNull(fileLoggerProvider);
            var previousFileLogger = (Func<Logger>?)fileLoggerProvider.GetValue(null);
            LoggingConfiguration? previousLogging = LogManager.Configuration;
            using var logs = new MemoryTarget { Layout = "${message}|${exception:format=tostring}" };
            SettingsWindow? window = null;
            MainWindowViewModel? owner = null;
            var secondaryFailures = new List<(Exception Exception, string Route)>();
            var noticeFailure = new IOException("backup notice failed");
            try
            {
                Directory.CreateDirectory(directory);
                var configuration = new LoggingConfiguration();
                configuration.AddRule(LogLevel.Error, LogLevel.Fatal, logs, logger.Name);
                LogManager.Configuration = configuration;
                fileLoggerProvider.SetValue(null, (Func<Logger>)(() => logger));
                string dbPath = Path.Combine(directory, "song.db");
                StartupLibraryConstructionTestSupport.CreateSongDatabase(databaseScope, dbPath);
                owner = MainWindowViewModelTestFactory.Create();
                PlaylistWorkspaceViewModel workspace = SharedPlaylistWorkspaceFixture.CreateBackupWorkspace(MainWindowViewModelTestFactory.GetComposition(owner ?? throw new AssertFailedException()).DatabaseScope,
                    dbPath,
                    [new BMSTable { playlist_id = 1, name = "Saved backup", symbol = "B" }],
                    out BMSPlaylist playlist, out PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService notifications,
                    reloadFailureLog: (exception, route) => secondaryFailures.Add((exception, route)));
                playlist.CommitBMSTableHeaderToDB(playlist.BMSTables.Single());
                string destination = Path.Combine(directory, "backup.sql");
                byte[] oldBytes = System.Text.Encoding.UTF8.GetBytes("old backup bytes");
                File.WriteAllBytes(destination, oldBytes);
                var dialogs = new RecordingSettingsRouteDialogService
                {
                    SaveFileResult = new UiSaveFilePickerResult(UiDialogStatus.Accepted, destination),
                    MessageResult = UiDialogResult.Failed(noticeFailure)
                };
                window = new SettingsWindow(dialogs) { DataContext = owner.SettingDialog, PlaylistWorkspace = workspace };
                dialogs.ExpectedOwner = window;
                // 作業領域の通知窓口の表示は、設定画面の窓口（表示失敗を返す）へ渡します。
                notifications.MessageTaskFactory = request => dialogs.ShowMessageAsync(request);
                windowTest.ShowAndWaitForContentRendered(window);
                bool candidate = !owner.SettingDialog.EnableBeatorajaBmtOutput;
                owner.SettingDialog.EnableBeatorajaBmtOutput = candidate;
                var grid = (Grid)window.FindName("settingDialogOperationGrid");
                using (var locked = new FileStream(destination, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    ClickBackupPageButton(window, Resources.Backup_playlist);
                    AwaitViewOperationTerminal(owner.SettingDialog);
                }
                TestUiDispatcherHost.ProcessQueuedPresentation();
                CollectionAssert.AreEqual(oldBytes, File.ReadAllBytes(destination));
                Assert.AreEqual(candidate, owner.SettingDialog.EnableBeatorajaBmtOutput);
                Assert.AreEqual(1, dialogs.MessageRequests.Count);
                Assert.AreEqual(1, notifications.MessageRequests.Count);
                Assert.AreEqual(System.Windows.MessageBoxImage.Hand, notifications.MessageRequests.Single().Icon);
                Assert.IsTrue(grid.IsEnabled);
                LogManager.Flush();
                Assert.IsTrue(logs.Logs.Any(log => log.Contains("playlist backup path=" + destination, StringComparison.Ordinal)
                    && log.Contains(nameof(IOException), StringComparison.Ordinal)));
                Assert.AreEqual(0, secondaryFailures.Count, "通知の表示の失敗は、バックアップの結果にも必須の診断先にも加えません。");

                dialogs.MessageResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK);
                ClickBackupPageButton(window, Resources.Backup_playlist);
                AwaitViewOperationTerminal(owner.SettingDialog);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                StringAssert.Contains(File.ReadAllText(destination), "Saved backup");
                Assert.AreEqual(candidate, owner.SettingDialog.EnableBeatorajaBmtOutput);
                Assert.AreEqual(2, dialogs.SaveFileRequests.Count);
                Assert.AreEqual(2, dialogs.MessageRequests.Count);
                byte[] savedBytes = File.ReadAllBytes(destination);
                dialogs.SaveFileResult = new UiSaveFilePickerResult(UiDialogStatus.CancelledByUser);
                ClickBackupPageButton(window, Resources.Backup_playlist);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                CollectionAssert.AreEqual(savedBytes, File.ReadAllBytes(destination));
                Assert.AreEqual(candidate, owner.SettingDialog.EnableBeatorajaBmtOutput);
                Assert.AreEqual(3, dialogs.SaveFileRequests.Count);
                Assert.AreEqual(2, dialogs.MessageRequests.Count);
                Assert.AreEqual(0, secondaryFailures.Count, "次の成功と取消では通知失敗の診断を重ねません。");
                TestUiDispatcherHost.AssertNoUnhandledExceptions("共有Dispatcherの期間");
            }
            finally
            {
                try
                {
                    if (owner != null) { AwaitViewOperationTerminal(owner.SettingDialog); }
                }
                finally
                {
                    try
                    {
                        if (window?.IsVisible == true) { window.CloseForOwnerShutdown(); }
                    }
                    finally
                    {
                        try { owner?.SettingDialog.Dispose(); }
                        finally
                        {
                            try { LogManager.Flush(); }
                            finally
                            {
                                try { fileLoggerProvider.SetValue(null, previousFileLogger); }
                                finally
                                {
                                    try { LogManager.Configuration = previousLogging; }
                                    finally
                                    {
                                        if (Directory.Exists(directory)) { Directory.Delete(directory, recursive: true); }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        });
    }

    /// <summary>実restoreボタンのL/P Busyと受付閉鎖ではdumpを読まず、必須UI完了失敗では確定DBを保持します。いずれも終了端末を呼ばず、次要求を自動再生しません。</summary>
    /// <remarks>Busyの入力を存在しないdumpにして副作用前の拒否を区別し、実DBとcompiledイベント・設定gridの実終端を観測します。</remarks>
    [TestMethod]
    [DataRow("picker-cancel")]
    [DataRow("library-busy")]
    [DataRow("playlist-busy")]
    [DataRow("admission-closed")]
    [DataRow("required-ui-failure")]
    [DataRow("required-publication-failure")]
    public void BackupPage_RestoreRefusalOrRequiredFailureNeverRequestsExit(string condition)
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string directory = Path.Combine(CaseWorkspace.RootDirectory, "settings-restore-refusal-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            SettingsWindow? window = null;
            MainWindowViewModel? owner = null;
            IDisposable? heldLease = null;
            bool committedFailure = condition is "required-ui-failure" or "required-publication-failure";
            try
            {
                string dbPath = Path.Combine(directory, "song.db");
                owner = MainWindowViewModelTestFactory.Create();
                ApplicationDatabaseScope ownerDatabaseScope = MainWindowViewModelTestFactory.GetComposition(owner).DatabaseScope;
                StartupLibraryConstructionTestSupport.CreateSongDatabase(ownerDatabaseScope, dbPath);
                TestBmsLibrary library = MainWindowViewModelTestFactory.CreateLibrary(ownerDatabaseScope, dbPath,
                    TestSettingsFactory.CreateIsolatedSettings(values => values.OperationModeLR2DB = false));
                PlaylistWorkspaceViewModel workspace = SharedPlaylistWorkspaceFixture.CreateBackupWorkspace(library.DatabaseScope,
                    dbPath, [new BMSTable { playlist_id = 1, name = "Old live", symbol = "O" }],
                    out BMSPlaylist playlist, out PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService notifications,
                    restoreUiApplyScheduler: condition == "required-ui-failure"
                        ? _ => Task.FromException(new InvalidOperationException("required restore UI failed")) : null,
                    libraryOverride: library);
                playlist.CommitBMSTableHeaderToDB(playlist.BMSTables.Single());
                if (condition == "required-publication-failure")
                {
                    workspace.PlaylistEntriesHydrationRequested += (_, _) =>
                        throw new IOException("required restore publication failed");
                }
                BMSTable oldTable = playlist.BMSTables.Single();
                if (condition == "library-busy")
                {
                    Assert.IsTrue(library.OperationAdmission.TryEnter(out heldLease));
                }
                else if (condition == "playlist-busy")
                {
                    Assert.IsTrue(playlist.TryEnterPlaylistMutation(out heldLease));
                }
                else if (condition == "admission-closed")
                {
                    library.OperationAdmission.CloseAdmission();
                }
                string dump = Path.Combine(directory, "restore.sql");
                if (committedFailure)
                {
                    File.WriteAllText(dump, PlaylistWorkspaceFixtureData.CreatePlaylistRestoreDump(2, "Committed", "C"));
                }
                var dialogs = new RecordingSettingsRouteDialogService
                {
                    ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK),
                    FileResult = condition == "picker-cancel" ? new UiFilePickerResult(UiDialogStatus.CancelledByUser) : new UiFilePickerResult(UiDialogStatus.Accepted, [dump])
                };
                int exitRequests = 0;
                window = new SettingsWindow(dialogs, _ => exitRequests++)
                { DataContext = owner.SettingDialog, PlaylistWorkspace = workspace };
                dialogs.ExpectedOwner = window;
                windowTest.ShowAndWaitForContentRendered(window);
                bool bmtDraft = !owner.SettingDialog.EnableBeatorajaBmtOutput;
                owner.SettingDialog.EnableBeatorajaBmtOutput = bmtDraft;
                var grid = (Grid)window.FindName("settingDialogOperationGrid");
                ClickBackupPageButton(window, Resources.Backup_restore_playlist);
                AwaitViewOperationTerminal(owner.SettingDialog);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(0, exitRequests);
                Assert.AreEqual(bmtDraft, owner.SettingDialog.EnableBeatorajaBmtOutput);
                Assert.AreEqual(1, dialogs.ConfirmationRequests.Count);
                StringAssert.Contains(dialogs.ConfirmationRequests.Single().MessageBoxText, Resources.Settings_candidates_discarded_on_exit);
                Assert.AreEqual(0, dialogs.MessageRequests.Count);
                Assert.IsTrue(window.IsVisible);
                Assert.IsTrue(grid.IsEnabled);
                Assert.AreEqual(SettingsWindowCloseReason.None, window.CloseReason);
                if (condition == "required-publication-failure")
                {
                    Assert.AreEqual(2, playlist.BMSTables.Single().playlist_id, "必要公開の後段失敗で採用済み集合を巻き戻さない。");
                }
                else { Assert.AreSame(oldTable, playlist.BMSTables.Single()); }
                // 受付の競合（L・Pの使用中）だけを、警告として一回案内します。受付の閉鎖・取消・確定後の失敗では競合を案内しません。
                Assert.AreEqual(condition is "library-busy" or "playlist-busy" ? 1 : 0,
                    notifications.MessageRequests.Count(request => request.MessageBoxText == Resources.Warn_LibraryOperationBusy));
                Assert.IsTrue(notifications.MessageRequests.Where(request => request.MessageBoxText == Resources.Warn_LibraryOperationBusy)
                    .All(request => request.Icon == MessageBoxImage.Exclamation));
                Assert.AreEqual(committedFailure ? 1 : 0,
                    notifications.MessageRequests.Count(request => request.MessageBoxText != Resources.Warn_LibraryOperationBusy));
                using (LR2SongDBExtended db = new BmsLibraryDbGateway(library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), dbPath).OpenSongDbReadOnly())
                {
                    Assert.AreEqual(committedFailure ? 2 : 1, db.Table<BMSTable>().Single().playlist_id);
                }
                heldLease?.Dispose();
                heldLease = null;
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(1, dialogs.FileRequests.Count, "解放後に要求を自動再生しない。");
                Assert.AreEqual(0, exitRequests);
            }
            finally
            {
                heldLease?.Dispose();
                try
                {
                    if (owner != null) { AwaitViewOperationTerminal(owner.SettingDialog); }
                }
                finally
                {
                    try
                    {
                        if (window?.IsVisible == true) { window.CloseForOwnerShutdown(); }
                    }
                    finally
                    {
                        try { owner?.SettingDialog.Dispose(); }
                        finally { Directory.Delete(directory, recursive: true); }
                    }
                }
            }
        });
    }

    /// <summary>実restoreの必要UI待ち中はClose・Escを保留し、DB・必要UI公開が成功すれば、完了receiptと終了案内が失敗してもshell端末を一回呼び実Closeします。最終通知へL/Pを持ち越しません。</summary>
    [TestMethod]
    public void BackupPage_RestoreSuccessClosesOnceDespiteCompletionAndExitNoticeFailures()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string directory = Path.Combine(CaseWorkspace.RootDirectory, "settings-restore-success-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            SettingsWindow? window = null;
            MainWindowViewModel? owner = null;
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var execute = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var executed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var scheduledApplies = new List<Task>();
            bool clicked = false;
            async Task ApplyAsync(Action action)
            {
                await execute.Task;
                action();
                executed.TrySetResult();
                await complete.Task;
            }
            try
            {
                string dbPath = Path.Combine(directory, "song.db");
                owner = MainWindowViewModelTestFactory.Create();
                ApplicationDatabaseScope ownerDatabaseScope = MainWindowViewModelTestFactory.GetComposition(owner).DatabaseScope;
                StartupLibraryConstructionTestSupport.CreateSongDatabase(ownerDatabaseScope, dbPath);
                TestBmsLibrary library = MainWindowViewModelTestFactory.CreateLibrary(ownerDatabaseScope, dbPath,
                    TestSettingsFactory.CreateIsolatedSettings(values => values.OperationModeLR2DB = false));
                PlaylistWorkspaceViewModel workspace = SharedPlaylistWorkspaceFixture.CreateBackupWorkspace(library.DatabaseScope,
                    dbPath, [new BMSTable { playlist_id = 1, name = "Old live", symbol = "O" }],
                    out BMSPlaylist playlist, out PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService notifications,
                    restoreUiApplyScheduler: action =>
                    {
                        Task operation = ApplyAsync(action);
                        lock (scheduledApplies) { scheduledApplies.Add(operation); }
                        accepted.TrySetResult();
                        return operation;
                    },
                    libraryOverride: library);
                string dump = Path.Combine(directory, "restore.sql");
                File.WriteAllText(dump, PlaylistWorkspaceFixtureData.CreatePlaylistRestoreDump(2, "Restored", "R"));
                bool notificationAfterAdmissionRelease = false;
                notifications.MessageRequestedHook = _ =>
                {
                    bool libraryAvailable = library.OperationAdmission.TryEnter(out IDisposable l);
                    bool playlistAvailable = playlist.TryEnterPlaylistMutation(out IDisposable p);
                    p?.Dispose();
                    l?.Dispose();
                    notificationAfterAdmissionRelease = libraryAvailable && playlistAvailable;
                    throw new IOException("completion notice failed");
                };
                var dialogs = new RecordingSettingsRouteDialogService
                {
                    ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK),
                    FileResult = new UiFilePickerResult(UiDialogStatus.Accepted, [dump]),
                    MessageResult = UiDialogResult.Failed(new IOException("exit notice failed"))
                };
                int exits = 0;
                window = new SettingsWindow(dialogs, source =>
                {
                    exits++;
                    source.CloseForOwnerShutdown();
                })
                { DataContext = owner.SettingDialog, PlaylistWorkspace = workspace };
                dialogs.ExpectedOwner = window;
                window.Closed += (_, _) => closed.TrySetResult();
                windowTest.ShowAndWaitForContentRendered(window);
                clicked = true;
                ClickBackupPageButton(window, Resources.Backup_restore_playlist);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(
                    TestUiDispatcherHost.AwaitNotificationAsync(accepted.Task, closed.Task, "compiled restore UI accepted"),
                    "compiled restore UI accepted");
                Assert.IsTrue(window.IsVisible);
                Assert.AreEqual(0, exits);
                Assert.AreEqual(0, notifications.MessageRequests.Count);
                execute.TrySetResult();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(
                    TestUiDispatcherHost.AwaitNotificationAsync(executed.Task, closed.Task, "compiled restore UI execute"),
                    "compiled restore UI execute");
                Assert.AreEqual(2, playlist.BMSTables.Single().playlist_id);
                Assert.IsTrue(window.IsVisible);
                Assert.AreEqual(0, exits, "必要UIの実完了前に終了を許可しない。");
                window.Close();
                window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent });
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(window.IsVisible, "復元の必要UI終端は通常CloseとEscで捨てません。");
                Assert.IsFalse(closed.Task.IsCompleted);
                Assert.IsFalse(owner.SettingDialog.SettingsOperationCompletionTask.IsCompleted);

                Assert.AreEqual(0, dialogs.MessageRequests.Count);
                complete.TrySetResult();
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(closed.Task, "compiled restore success Close");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(1, exits);
                Assert.IsTrue(notificationAfterAdmissionRelease);
                Assert.AreEqual(1, notifications.MessageRequests.Count);
                Assert.AreEqual(System.Windows.MessageBoxImage.Asterisk, notifications.MessageRequests.Single().Icon);
                Assert.AreEqual(1, dialogs.MessageRequests.Count);
                Assert.AreEqual(Resources.Msg_ApplicationWillExit, dialogs.MessageRequests.Single().MessageBoxText);
                Assert.IsFalse(window.IsVisible);
                Assert.IsNull(window.DataContext);
                Assert.AreEqual(2, playlist.BMSTables.Single().playlist_id);
                using LR2SongDBExtended db = new BmsLibraryDbGateway(library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), dbPath).OpenSongDbReadOnly();
                Assert.AreEqual(2, db.Table<BMSTable>().Single().playlist_id);
            }
            finally
            {
                execute.TrySetResult();
                complete.TrySetResult();
                try
                {
                    Task[] applies;
                    lock (scheduledApplies) { applies = scheduledApplies.ToArray(); }
                    foreach (Task apply in applies)
                    {
                        TestUiDispatcherHost.AwaitTaskOnDispatcher(apply, "compiled restore finally UI terminal");
                    }
                    if (clicked && !closed.Task.IsCompleted)
                    {
                        TestUiDispatcherHost.AwaitPresentationOnDispatcher(closed.Task, "compiled restore finally Close");
                    }
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                }
                finally
                {
                    try
                    {
                        if (window?.IsVisible == true) { window.CloseForOwnerShutdown(); }
                    }
                    finally
                    {
                        try { owner?.SettingDialog.Dispose(); }
                        finally { Directory.Delete(directory, recursive: true); }
                    }
                }
            }
        });
    }

    private static void ClickBackupPageButton(SettingsWindow window, string text)
    {
        ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationBackup");
        window.Measure(new Size(820, 760));
        window.Arrange(new Rect(0, 0, 820, 760));
        window.UpdateLayout();
        var page = (BackupSettingsPage)SettingsTabs.SelectedPage(window);
        FindDescendants<Button>(page).Single(button => Equals(button.Content, text))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    /// <summary>実 DB の restore が保存後の UI 反映で失敗しても設定 Window を閉じず、保存済み DB と失敗を保持することを確認します。</summary>
    [TestMethod]
    public void SettingsWindow_RestoreFailureDoesNotAuthorizeCloseOrShutdown()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string scope = Path.Combine(
                CaseWorkspace.RootDirectory,
                "bemusicseeker-settings-restore-failure-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scope);
            string songDbPath = Path.Combine(scope, "song.db");
            string backupPath = Path.Combine(scope, "restore.sql");
            File.WriteAllText(backupPath,
                PlaylistWorkspaceFixtureData.CreatePlaylistRestoreDump(2, "Committed restore", "R"));
            using (LR2SongDBExtended _ = databaseScope.OpenSongWrite(songDbPath))
            {
            }

            SettingsWindow? window = null;
            MainWindowViewModel? owner = null;
            try
            {
                owner = MainWindowViewModelTestFactory.Create(TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = false;
                values.BMSRootPath = Path.GetTempPath();
                values.StandaloneBmsRootPaths = Path.GetTempPath();
                values.BMSInstallDir = Path.GetTempPath();
                values.ScanBmsFilesOnStartup = false;
                values.SkipInitPlaylistLoad = true;
            }));
                PlaylistWorkspaceViewModel workspace = SharedPlaylistWorkspaceFixture.CreateBackupWorkspace(MainWindowViewModelTestFactory.GetComposition(owner ?? throw new AssertFailedException()).DatabaseScope,
                    songDbPath,
                    [new BMSTable { playlist_id = 1, name = "Existing", symbol = "E" }],
                    out _,
                    out PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService restoreNotifications,
                    restoreUiApplyScheduler: _ => throw new InvalidOperationException("restore UI completion failure"));
                var dialogs = new RecordingSettingsRouteDialogService
                {
                    ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.Yes),
                    FileResult = new UiFilePickerResult(UiDialogStatus.Accepted, [backupPath])
                };
                window = new SettingsWindow(dialogs)
                {
                    DataContext = owner.SettingDialog,
                    PlaylistWorkspace = workspace
                };
                dialogs.ExpectedOwner = window;
                windowTest.ShowAndWaitForContentRendered(window);

                Task restoreTask = window.HandlePlaylistRestoreAsync();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(restoreTask, "settings restore failure");
                Assert.IsTrue(restoreTask.IsCompletedSuccessfully);
                Assert.AreEqual(1, restoreNotifications.MessageRequests.Count);
                StringAssert.Contains(restoreNotifications.MessageRequests.Single().MessageBoxText,
                    "restore UI completion failure");
                Assert.AreEqual(0, dialogs.MessageRequests.Count, "下位の失敗receiptを再通知せず、終了案内も出さない。");
                Assert.IsTrue(window.IsVisible);
                Assert.AreEqual(SettingsWindowCloseReason.None, window.CloseReason);
                using (LR2SongDBExtended verify = new BmsLibraryDbGateway(MainWindowViewModelTestFactory.GetComposition(owner ?? throw new AssertFailedException()).DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
                {
                    Assert.AreEqual(2, verify.Table<BMSTable>().Single().playlist_id);
                }
                Assert.AreEqual(1, dialogs.ConfirmationRequests.Count);
                Assert.AreEqual(1, dialogs.FileRequests.Count);
            }
            finally
            {
                if (window?.IsVisible == true)
                {
                    window.CloseForOwnerShutdown();
                }
                owner?.SettingDialog.Dispose();
                Directory.Delete(scope, recursive: true);
            }
        });
    }

    /// <summary>実root追加Buttonから受理順と先頭選択を保ち、取消・閉じるでは無通知、picker FailedとTask faultでは一回ずつ通知してdraftと選択を保持します。</summary>
    [TestMethod]
    public void SettingsWindow_BmsSearchRootPickerPreservesAcceptedOrderSelectionAndFailureContract()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string scope = Path.Combine(CaseWorkspace.RootDirectory, "bemusicseeker-settings-search-roots-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scope);
            string firstPath = Path.Combine(scope, "first");
            string secondPath = Path.Combine(scope, "second");
            Directory.CreateDirectory(firstPath);
            Directory.CreateDirectory(secondPath);

            SettingsWindow? window = null;
            try
            {
                Settings settings = TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = false;
                values.BMSRootPath = string.Empty;
                values.StandaloneBmsRootPaths = string.Empty;
            });
                MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(settings);
                using BeMusicSeeker.ViewModels.SettingsDialogViewModel ownerSettingsLifetime = owner.SettingDialog;
                var dialogs = new RecordingSettingsRouteDialogService();
                window = new SettingsWindow(dialogs)
                {
                    DataContext = owner.SettingDialog,
                    PlaylistWorkspace = owner.PlaylistWorkspace
                };
                windowTest.ShowAndWaitForContentRendered(window);
                dialogs.ExpectedOwner = window;

                var page = (GeneralSettingsPage)SettingsTabs.SelectedPage(window);
                void ClickAdd()
                {
                    ((Button)page.FindName("addBmsSearchRootButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                }
                string[] acceptedPaths = [firstPath, secondPath];
                dialogs.FolderResults.Enqueue(new UiFolderPickerResult(
                    UiDialogStatus.Accepted,
                    acceptedPaths));
                ClickAdd();

                Assert.AreEqual(1, dialogs.FolderRequests.Count);
                Assert.IsTrue(dialogs.FolderRequests[0].Multiselect);
                Assert.AreSame(window, dialogs.FolderRequests[0].Owner);
                CollectionAssert.AreEqual(acceptedPaths, owner.SettingDialog.AvailableBMSDirectories);
                Assert.AreEqual(firstPath, owner.SettingDialog.SelectedBmsSearchRootPath);

                string[] rootsAfterAccepted = [.. owner.SettingDialog.AvailableBMSDirectories];
                string selectedAfterAccepted = owner.SettingDialog.SelectedBmsSearchRootPath;
                dialogs.FolderResults.Enqueue(new UiFolderPickerResult(UiDialogStatus.CancelledByUser));
                ClickAdd();
                CollectionAssert.AreEqual(rootsAfterAccepted, owner.SettingDialog.AvailableBMSDirectories);
                Assert.AreEqual(selectedAfterAccepted, owner.SettingDialog.SelectedBmsSearchRootPath);

                dialogs.FolderResults.Enqueue(new UiFolderPickerResult(UiDialogStatus.ClosedByUser));
                ClickAdd();
                CollectionAssert.AreEqual(rootsAfterAccepted, owner.SettingDialog.AvailableBMSDirectories);
                Assert.AreEqual(selectedAfterAccepted, owner.SettingDialog.SelectedBmsSearchRootPath);

                var pickerFailure = new IOException("search root picker sentinel");
                dialogs.FolderResults.Enqueue(new UiFolderPickerResult(UiDialogStatus.Failed, error: pickerFailure));
                Assert.AreEqual(0, dialogs.MessageRequests.Count, "利用者の取消・閉鎖は通知しない。");
                ClickAdd();
                Assert.AreEqual(1, dialogs.MessageRequests.Count);
                dialogs.FolderTasks.Enqueue(Task.FromException<UiFolderPickerResult>(new IOException("root picker Task fault")));
                ClickAdd();
                Assert.AreEqual(2, dialogs.MessageRequests.Count);
                CollectionAssert.AreEqual(rootsAfterAccepted, owner.SettingDialog.AvailableBMSDirectories);
                Assert.AreEqual(selectedAfterAccepted, owner.SettingDialog.SelectedBmsSearchRootPath);
                Assert.IsTrue(dialogs.FolderRequests.All(request => request.Multiselect));
                Assert.IsTrue(dialogs.FolderRequests.All(request => ReferenceEquals(window, request.Owner)));
            }
            finally
            {
                if (window?.IsVisible == true)
                {
                    window.CloseForOwnerShutdown();
                }
                Directory.Delete(scope, recursive: true);
            }
        });
    }

    /// <summary>条件：インストール画面の実ボタンでフォルダを選び、一覧で選択して解除する。複数選択の選択画面を設定画面の上に開き、追加と解除を確定ボタンなしで一覧と保存値へ反映します。</summary>
    [TestMethod]
    public void SettingsWindow_SoundSetDirectoryButtonsAddAndRemoveSelection()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string root = Directory.CreateDirectory(Path.Combine(CaseWorkspace.RootDirectory, "sound-set-buttons")).FullName;
            string first = Directory.CreateDirectory(Path.Combine(root, "first")).FullName;
            string second = Directory.CreateDirectory(Path.Combine(root, "second")).FullName;
            Settings settings = TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = false;
                values.BMSRootPath = root;
                values.StandaloneBmsRootPaths = root;
                values.BMSInstallDir = root;
            });
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(settings);
            using BeMusicSeeker.ViewModels.SettingsDialogViewModel ownerSettingsLifetime = owner.SettingDialog;
            var dialogs = new RecordingSettingsRouteDialogService();
            var window = new SettingsWindow(dialogs) { DataContext = owner.SettingDialog, PlaylistWorkspace = owner.PlaylistWorkspace };
            try
            {
                windowTest.ShowAndWaitForContentRendered(window);
                dialogs.ExpectedOwner = window;
                SettingsTabs.Navigation(window).SelectedItem = window.FindName("navigationInstall");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var page = (InstallSettingsPage)SettingsTabs.SelectedPage(window);
                var list = (ListBox)page.FindName("soundSetDirectoryListBox");
                void Click(string name)
                {
                    ((Button)page.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                }
                Assert.AreEqual(0, list.Items.Count);

                dialogs.FolderResults.Enqueue(new UiFolderPickerResult(UiDialogStatus.Accepted, [first, second]));
                Click("addSoundSetDirectoryButton");
                Assert.AreEqual(1, dialogs.FolderRequests.Count);
                Assert.IsTrue(dialogs.FolderRequests[0].Multiselect);
                Assert.AreSame(window, dialogs.FolderRequests[0].Owner);
                CollectionAssert.AreEqual(new[] { first, second }, list.Items.Cast<string>().ToArray());

                list.SelectedItem = second;
                Click("removeSoundSetDirectoryButton");
                CollectionAssert.AreEqual(new[] { first }, list.Items.Cast<string>().ToArray());
                Assert.AreEqual(first, settings.SoundSetDirectories);
                Assert.AreEqual(0, dialogs.MessageRequests.Count);
            }
            finally
            {
                if (window.IsVisible) { window.CloseForOwnerShutdown(); }
            }
        });
    }

    /// <summary>root picker の gate 中でも dispatcher の別処理が進み、結果到達後にだけ一覧と選択へ反映することを確認します。</summary>
    [TestMethod]
    public void SettingsWindow_BmsSearchRootPickerAwaitsWithoutBlockingDispatcher()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string scope = Path.Combine(CaseWorkspace.RootDirectory, "bemusicseeker-settings-search-roots-pending-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scope);
            string firstPath = Path.Combine(scope, "first");
            string secondPath = Path.Combine(scope, "second");
            Directory.CreateDirectory(firstPath);
            Directory.CreateDirectory(secondPath);

            SettingsWindow? window = null;
            SettingsDialogViewModel? ownedSettings = null;
            SynchronizationContext? previousContext = SynchronizationContext.Current;
            Task? route = null;
            TaskCompletionSource<UiFolderPickerResult>? completion = null;
            try
            {
                Settings settings = TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = false;
                values.BMSRootPath = string.Empty;
                values.StandaloneBmsRootPaths = string.Empty;
            });
                MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(settings);
                ownedSettings = owner.SettingDialog;
                var dialogs = new RecordingSettingsRouteDialogService();
                window = new SettingsWindow(dialogs)
                {
                    DataContext = owner.SettingDialog,
                    PlaylistWorkspace = owner.PlaylistWorkspace
                };
                windowTest.ShowAndWaitForContentRendered(window);
                dialogs.ExpectedOwner = window;

                completion = new TaskCompletionSource<UiFolderPickerResult>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                dialogs.FolderTasks.Enqueue(completion.Task);
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(window.Dispatcher));

                route = window.HandleAddBmsSearchRootPathsAsync();

                Assert.IsFalse(route.IsCompleted);
                bool dispatcherWorkCompleted = false;
                DispatcherOperation backgroundWork = window.Dispatcher.BeginInvoke(
                    DispatcherPriority.Background,
                    new Action(() => dispatcherWorkCompleted = true));
                TestUiDispatcherHost.AwaitTaskOnDispatcher(backgroundWork.Task, "settings-pending-background-work");
                Assert.IsTrue(dispatcherWorkCompleted);
                Assert.IsFalse(route.IsCompleted);

                completion.TrySetResult(new UiFolderPickerResult(
                    UiDialogStatus.Accepted,
                    [firstPath, secondPath]));
                TestUiDispatcherHost.AwaitTaskOnDispatcher(route, "settings-route-terminal");

                CollectionAssert.AreEqual(
                    new[] { firstPath, secondPath },
                    owner.SettingDialog.AvailableBMSDirectories);
                Assert.AreEqual(firstPath, owner.SettingDialog.SelectedBmsSearchRootPath);
                Assert.IsTrue(dialogs.FolderRequests.Single().Multiselect);
                Assert.AreSame(window, dialogs.FolderRequests.Single().Owner);
            }
            finally
            {
                try
                {
                    completion?.TrySetResult(new UiFolderPickerResult(UiDialogStatus.CancelledByUser));
                    if (route != null) { TestUiDispatcherHost.AwaitTaskOnDispatcher(route, "settings-picker-finally-route"); }
                    if (window?.IsVisible == true)
                    {
                        window.CloseForOwnerShutdown();
                    }
                }
                finally
                {
                    ownedSettings?.Dispose();
                    SynchronizationContext.SetSynchronizationContext(previousContext);
                    Directory.Delete(scope, recursive: true);
                }
            }
        });
    }

    /// <summary>表示中の言語変更で assembly の version／build 表示を新言語へ更新し、古い翻訳や別の識別値を表示しないことを確認します。</summary>
    [TestMethod]
    public void SettingsWindow_AboutIdentityUpdatesVersionAndBuildWhenLanguageChanges()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string previousCulture = BeMusicSeeker.Properties.Resources.Culture?.Name ?? "ja-JP";
            SettingsWindow? window = null;
            try
            {
                ResourceService.Current.ChangeCulture("en-US");
                MainWindowViewModel owner = MainWindowViewModelTestFactory.Create();
                using SettingsDialogViewModel ownedDialogLifetime = owner.SettingDialog;
                window = new SettingsWindow(UndeclaredDialogs.Create())
                {
                    DataContext = owner.SettingDialog,
                    Width = 820,
                    Height = 600
                };

                windowTest.ShowAndWaitForContentRendered(window);
                var navigation = (TabControl)window.FindName("settingsNavigation");
                navigation.SelectedItem = window.FindName("navigationAbout");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                // ページのLoadedで言語通知の購読が始まるため、言語変更の前にBackgroundまで消化して購読を確定する。
                TestUiDispatcherHost.ProcessQueuedBackground();
                var page = (AboutSettingsPage)SettingsTabs.SelectedPage(window);
                var version = (TextBlock)page.FindName("textBlockVerNum");
                var build = (TextBlock)page.FindName("textBlockBuildNum");
                string englishVersion = version.Text;
                string englishBuild = build.Text;

                ResourceService.Current.ChangeCulture("ja-JP");
                TestUiDispatcherHost.ProcessQueuedPresentation();

                Assert.AreNotEqual(englishVersion, version.Text);
                Assert.AreNotEqual(englishBuild, build.Text);
                var entryAssembly = Assembly.GetEntryAssembly();
                string assemblyVersion = entryAssembly?.GetName().Version?.ToString() ?? string.Empty;
                string displayedVersion = typeof(MainWindowViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                    ?? throw new AssertFailedException("製品版属性がありません。");
                Assert.AreEqual(string.Format(Resources.About_version_format, displayedVersion), version.Text);
                Assert.AreEqual(string.Format(Resources.About_build_format, assemblyVersion), build.Text);
                Assert.IsTrue(FindDescendants<Button>(page).Any(button =>
                    Equals(button.Content, Resources.About_release_notes_button)));
            }
            finally
            {
                if (window?.IsVisible == true)
                {
                    window.CloseForOwnerShutdown();
                }

                ResourceService.Current.ChangeCulture(previousCulture);
            }
        });
    }

    /// <summary>通常／初期設定の同じRadioButtonカードが全言語・最小幅で等幅二列・同高・単一名称となり、全表面の入力先と選択不可条件を保つことを確認します。</summary>
    /// <remarks>実Windowの測定・hit-test・動的テーマ反映を観測します。明示した選択とClickからの確認一回・取消復元はOperationModeRadio系列へ分担し、標準キー接続は静的確認、実OS入力は実機推奨へ分けます。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SettingsWindow_EnvironmentCardsFitAndKeepWholeSurfaceInputAcrossLanguages(bool initialEnvironment)
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            CultureInfo previousCulture = Resources.Culture;
            ResourceDictionary[] previousDictionaries = Application.Current.Resources.MergedDictionaries.ToArray();
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create();
            using SettingsDialogViewModel ownedDialogLifetime = owner.SettingDialog;
            var state = new DangerStatePort(() => Task.CompletedTask) { HasActiveLibraryProfile = !initialEnvironment };
            DangerDialogContext context = CreateDangerDialog(owner,
                new DangerSettingsEditSession(TestSettingsFactory.CreateIsolatedSettings(), []),
                MainWindowViewModelTestFactory.GetComposition(owner), new DangerDialogService(),
                new DangerSchemaDialogPort(), new DangerApplicationDataStore(), statePort: state);
            using SettingsDialogViewModel settings = context.Settings;
            var window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = settings };
            window.Width = window.MinWidth;
            try
            {
                windowTest.ShowAndWaitForContentRendered(window);
                Assert.AreEqual(initialEnvironment, settings.IsInitialEnvironment);
                var page = (GeneralSettingsPage)SettingsTabs.SelectedPage(window);
                var standalone = (RadioButton)page.FindName("radioButtonNotUseLR2");
                var linked = (RadioButton)page.FindName("radioButtonUseLR2");
                int themeIndex = 0;
                foreach (string language in new[] { "en-US", "fr-FR", "ja-JP", "ko-KR", "zh-CN", "zh-TW" })
                {
                    ResourceService.Current.ChangeCulture(language);
                    AppThemeService.ApplyTheme(themeIndex++ % 2 == 0 ? AppThemeService.Light : AppThemeService.Dark);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    window.UpdateLayout();
                    Rect left = GetVisualBounds(page, standalone);
                    Rect right = GetVisualBounds(page, linked);
                    Assert.AreEqual(left.Width, right.Width, 0.5, language);
                    Assert.AreEqual(left.Height, right.Height, 0.5, language);
                    Assert.AreEqual(left.Top, right.Top, 0.5, language);
                    Assert.IsTrue(left.Right < right.Left && right.Right <= page.ActualWidth + 0.5, language);
                    foreach (RadioButton radio in new[] { standalone, linked })
                    {
                        Assert.IsTrue(radio.Focusable && radio.IsTabStop && radio.IsEnabled);
                        Assert.AreEqual(1, FindDescendants<TextBlock>(page).Count(text => text.IsVisible && Equals(text.Text, radio.Content)), language);
                        Assert.AreEqual(radio.Content, new RadioButtonAutomationPeer(radio).GetName());
                        TextBlock description = FindDescendants<TextBlock>(radio).Single(text => text.Text == AutomationProperties.GetHelpText(radio));
                        Assert.IsTrue(description.IsVisible);
                        Assert.AreEqual(TextWrapping.Wrap, description.TextWrapping);
                        Border chrome = FindDescendants<Border>(radio).Single(border => border.Child is Grid);
                        AssertBrushColor(radio, radio.IsChecked == true ? "App.ControlSelectedBrush" : "App.SurfaceBrush", chrome.Background);
                        // 枠色はフォーカスと無関係に、選択中なら強調色、それ以外は通常の枠色。キーボード用の枠は共通のフォーカス枠が担う。
                        AssertBrushColor(radio, radio.IsChecked == true ? "App.AccentBrush" : "App.BorderBrush", chrome.BorderBrush);
                        FocusVisualAssert.AssertKeyboardFocusRing(radio);
                        FocusVisualAssert.AssertNoFocusConditionedTriggers(radio);
                        // 角丸の外側は入力面ではない。描画面の四辺・中央・説明も同じRadioButtonへ到達する。
                        foreach (Point point in new[] { new Point(radio.ActualWidth / 2, 2), new Point(2, radio.ActualHeight / 2),
                            new Point(radio.ActualWidth - 2, radio.ActualHeight / 2), new Point(radio.ActualWidth / 2, radio.ActualHeight - 2),
                            new Point(radio.ActualWidth / 2, radio.ActualHeight / 2), description.TranslatePoint(new Point(description.ActualWidth / 2, description.ActualHeight / 2), radio) })
                        {
                            var hit = radio.InputHitTest(point) as DependencyObject;
                            while (hit is Visual && !ReferenceEquals(hit, radio)) { hit = VisualTreeHelper.GetParent(hit); }
                            Assert.AreSame(radio, hit, language + " " + point);
                        }
                    }
                }
                state.SetLibraryOperationInProgress(true);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(settings.IsEnvironmentSelectionEnabled);
                Assert.IsFalse(standalone.IsEnabled);
                Assert.IsFalse(linked.IsEnabled);
                state.SetLibraryOperationInProgress(false);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(standalone.IsEnabled && linked.IsEnabled);
            }
            finally
            {
                if (window.IsVisible) { window.CloseForOwnerShutdown(); }
                if (previousCulture != null) { ResourceService.Current.ChangeCulture(previousCulture.Name); }
                else { Resources.Culture = null; }
                Application.Current.Resources.MergedDictionaries.Clear();
                foreach (ResourceDictionary dictionary in previousDictionaries) { Application.Current.Resources.MergedDictionaries.Add(dictionary); }
            }
        });
    }

    /// <summary>Generalのスタンドアローン選択、Playbackの各方式の説明とBackupの保存先注意が実ページの対象controlへ届くことを確認します。</summary>
    /// <remarks>実Windowのページ遷移とcontrolへのBinding反映を確認し、保存や削除範囲の判断はBackupTestsへ分担します。</remarks>
    [TestMethod]
    public void SettingsWindow_OperationAndPlayerDescriptionsAppearOnTheirOwningPages()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string previousCulture = BeMusicSeeker.Properties.Resources.Culture?.Name ?? "ja-JP";
            SettingsWindow? window = null;
            try
            {
                ResourceService.Current.ChangeCulture("ja-JP");
                MainWindowViewModel owner = MainWindowViewModelTestFactory.Create();
                using SettingsDialogViewModel ownedDialogLifetime = owner.SettingDialog;
                window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = owner.SettingDialog };
                windowTest.ShowAndWaitForContentRendered(window);
                var navigation = (TabControl)window.FindName("settingsNavigation");
                SettingsPageHost pageHost = SettingsTabs.PageHost(window);

                var generalPage = (GeneralSettingsPage)pageHost.Content;
                var standalone = (RadioButton)generalPage.FindName("radioButtonNotUseLR2");
                Assert.AreEqual(Resources.Operation_Mode_Standalone, standalone.Content);
                Assert.AreEqual(Resources.Operation_Mode_Standalone, new RadioButtonAutomationPeer(standalone).GetName());

                navigation.SelectedItem = navigation.Items.OfType<TabItem>().Single(item => item.Name == "navigationPlayback");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var playbackPage = (PlaybackSettingsPage)pageHost.Content;
                var internalPlayer = (RadioButton)playbackPage.FindName("radioButtonInternalPlayer");
                var lr2Player = (RadioButton)playbackPage.FindName("radioButtonPlayLR2body");
                Assert.AreEqual(Resources.Player_Internal_desc, AutomationProperties.GetHelpText(internalPlayer));
                Assert.AreEqual(Resources.Settings_player_lr2_description, AutomationProperties.GetHelpText(lr2Player));
                var mbmplay = (RadioButton)playbackPage.FindName("radioButtonMbmplay");
                var custom = (RadioButton)playbackPage.FindName("radioButtonCustomPlayback");
                Assert.AreEqual(Resources.Settings_playback_mbmplay_description, AutomationProperties.GetHelpText(mbmplay));
                Assert.AreEqual(Resources.Settings_playback_custom_description, AutomationProperties.GetHelpText(custom));
                // 再生方式の選択肢だけが、説明を同じページに表示します。パネル拡大時の表示は、見出しの説明で案内します。
                foreach (RadioButton player in FindDescendants<RadioButton>(playbackPage).Where(radio => radio.GroupName == "Player"))
                {
                    Assert.AreEqual(1, FindDescendants<TextBlock>(playbackPage).Count(text => text.IsVisible && Equals(text.Text, player.Content)));
                    Assert.IsTrue(FindDescendants<TextBlock>(playbackPage).Any(text => text.IsVisible && text.Text == AutomationProperties.GetHelpText(player)));
                }

                navigation.SelectedItem = navigation.Items.OfType<TabItem>().Single(item => item.Name == "navigationBackup");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var backupPage = (BackupSettingsPage)pageHost.Content;
                SettingsPathPicker destination = FindDescendants<SettingsPathPicker>(backupPage)
                    .Single(picker => Equals(picker.Label, Resources.Backup_lr2backup_saveto));
                Assert.AreEqual(Resources.Backup_destination_description, destination.Description);
            }
            finally
            {
                if (window?.IsVisible == true)
                {
                    window.CloseForOwnerShutdown();
                }
                ResourceService.Current.ChangeCulture(previousCulture);
            }
        });
    }





    /// <summary>実削除ボタンから成功・終了通知、設定 Window の Close、標準 shell の停止準備・保存・終了要求まで順に接続されることを確認します。</summary>
    [TestMethod]
    public void AdvancedDangerZone_ApplicationDataActualButtonCompletesProductionShellShutdownRoute()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            Settings values = TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = true;
                values.LR2SongDBPath = "song.db";
            });
            var events = new List<string>();
            var dialogs = new DangerDialogService(events);
            var schemaDialog = new DangerSchemaDialogPort();
            var store = new DangerApplicationDataStore(events);
            var lifetime = new DangerApplicationLifetime(events);
            var settingsSession = new DangerSettingsEditSession(values, events);
            var composition = new ApplicationComposition(
                runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(),
                settingsEditSession: settingsSession,
                uiScheduler: new WpfUiScheduler(() => Dispatcher.CurrentDispatcher),
                applicationLifetime: lifetime,
                cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                restartFailureDialogs: dialogs,
                dialogService: UndeclaredDialogs.Create());
            MainWindowViewModel shellViewModel = composition.CreateMainWindowViewModelForTest();
            DangerDialogContext context = CreateDangerDialog(
                shellViewModel,
                settingsSession,
                composition,
                dialogs,
                schemaDialog,
                store,
                applicationLifetime: lifetime);
            SettingsWindow? window = null;
            MainWindow? owner = null;
            MainWindowTestLifetime? ownership = null;
            Exception? bodyFailure = null;
            try
            {
                // 未表示 shell も本番 BAML と標準終了接続を使い、共有 resource と native cleanup を寿命所有者で回収する。
                ownership = new MainWindowTestLifetime(shellViewModel, lifetime.ShutdownRequested.Task);
                owner = ownership.CreateWindow(() => new MainWindow(
                    shellViewModel,
                        createdWindow =>
                        {
                            window = createdWindow;
                            createdWindow.DataContext = context.Settings;
                        }));
                window = owner.CreateSettingsWindowForPresentation();
                Assert.IsNotNull(window);
                Assert.IsFalse(owner.IsVisible);
                Assert.IsFalse(window.IsVisible);
                Assert.IsNull(window.Owner);
                Assert.AreSame(context.Settings, window.DataContext);
                window.Closing += (_, _) => events.Add("settings-closing");
                window.Closed += (_, _) => events.Add("settings-closed");
                ClickAdvancedDangerButton(window, Resources.Settings_uninstall_application_data);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(lifetime.ShutdownRequested.Task, "settings-application-uninstall-terminal");

                Assert.AreEqual(0, schemaDialog.CallCount);
                Assert.AreEqual(1, store.CallCount);
                Assert.IsFalse(window.IsVisible);
                Assert.AreEqual(SettingsWindowCloseReason.OwnerShutdown, window.CloseReason);
                Assert.IsNull(window.DataContext);
                Assert.AreSame(shellViewModel, owner.DataContext);
                Assert.IsTrue(shellViewModel.ShellShutdownWorkflow.IsShutdownPrepared);
                Assert.IsTrue(shellViewModel.ShellShutdownWorkflow.IsCloseAllowed);
                Assert.AreEqual(1, settingsSession.SaveCount);
                Assert.AreEqual(1, lifetime.CoordinatedShutdownCount);
                CollectionAssert.AreEqual(
                    new[]
                    {
                        "confirm", "settings-closing", "settings-closed", "shutdown-mark:window_close",
                        "settings-save", "store", "message-success", "message-exit", "shutdown-request"
                    },
                    events);
            }
            catch (Exception exception)
            {
                bodyFailure = exception;
                throw;
            }
            finally
            {
                try
                {
                    if (window?.IsVisible == true)
                    {
                        window.CloseForOwnerShutdown();
                    }
                    context.Settings.Dispose();
                }
                catch (Exception cleanupFailure) when (bodyFailure != null)
                {
                    bodyFailure.Data["SettingsContextCleanupFailure"] = cleanupFailure.ToString();
                }
                finally
                {
                    ownership?.DisposeAfterBodyFailure(bodyFailure);
                }
            }
        });
    }

    /// <summary>一般ページの言語選択でWindowと分類名を更新し、未訪問ページの初回生成にも反映します。取消では保存済み言語と同じBindingへ戻します。</summary>
    [TestMethod]
    public void SettingsWindow_LanguageChangeUpdatesTitleAndAdvancedCategoryAutomationText()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string previousCulture = BeMusicSeeker.Properties.Resources.Culture?.Name ?? "ja-JP";
            string previousTheme = Settings.Default.AppearanceTheme;
            SettingsWindow? window = null;
            try
            {
                ResourceService.Current.ChangeCulture("en-US");
                Settings values = TestSettingsFactory.CreateIsolatedSettings(settings =>
                {
                    settings.Lang = "en-US";
                    settings.LangDisplayName = "English";
                });
                MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(values);
                using SettingsDialogViewModel ownedDialogLifetime = owner.SettingDialog;
                window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = owner.SettingDialog };
                windowTest.ShowAndWaitForContentRendered(window);
                var navigation = (TabControl)window.FindName("settingsNavigation");
                var advanced = (TabItem)window.FindName("navigationAdvanced");

                Assert.AreEqual(Resources.Settings_window_title, window.Title);
                Assert.AreEqual(Resources.Advanced_settings, advanced.Header);
                Assert.AreEqual(Resources.Advanced_settings, AutomationProperties.GetName(advanced));
                string originalTitle = window.Title;
                object originalAdvancedLabel = advanced.Header;

                var generalPage = (GeneralSettingsPage)SettingsTabs.SelectedPage(window);
                ((ComboBox)generalPage.FindName("languageComboBox")).SelectedItem = "Default(日本語)";
                TestUiDispatcherHost.ProcessQueuedPresentation();

                Assert.AreEqual(Resources.Settings_window_title, window.Title);
                Assert.AreEqual(Resources.Advanced_settings, advanced.Header);
                Assert.AreEqual(Resources.Advanced_settings, AutomationProperties.GetName(advanced));
                Assert.AreNotEqual(originalTitle, window.Title);
                Assert.AreNotEqual(originalAdvancedLabel, advanced.Header);
                Assert.AreNotEqual(window.Title, advanced.Header,
                    "The settings window identity must not reuse the Advanced category label.");
                navigation.SelectedItem = window.FindName("navigationAbout");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var aboutPage = (AboutSettingsPage)SettingsTabs.SelectedPage(window);
                Button releaseNotes = FindDescendants<Button>(aboutPage).Single(button =>
                    Equals(button.Content, Resources.About_release_notes_button));
                string japaneseReleaseNotes = (string)releaseNotes.Content;
                ((Button)window.FindName("buttonCancel")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual("ja-JP", values.Lang);
                Assert.AreEqual("Default(日本語)", owner.SettingDialog.Language);
                Assert.AreEqual(Resources.Settings_window_title, window.Title);
                Assert.AreEqual(Resources.About_release_notes_button, releaseNotes.Content);
                Assert.AreEqual(japaneseReleaseNotes, releaseNotes.Content);
            }
            finally
            {
                if (window?.IsVisible == true)
                {
                    window.CloseForOwnerShutdown();
                }
                ResourceService.Current.ChangeCulture(previousCulture);
                Settings.Default.AppearanceTheme = previousTheme;
                AppThemeService.ApplyTheme(previousTheme);
            }
        });
    }

    /// <summary>null／空／空白 status は表示せず、非空への復帰で本文と Automation を更新します。呼出側の明示非表示と構造化 content を上書きしないことも確認します。</summary>
    [TestMethod]
    public void SettingsStatusBanner_CoercesBlankContentAndRecoversBindingsWithoutOverridingVisibility()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create();
            using SettingsDialogViewModel ownedDialogLifetime = owner.SettingDialog;
            var window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = owner.SettingDialog };
            var source = new StatusBannerBindingSource();
            var banner = new SettingsStatusBanner { Icon = "!", Status = "Warning" };
            banner.SetBinding(ContentControl.ContentProperty, new Binding(nameof(StatusBannerBindingSource.Message))
            {
                Source = source,
                Mode = BindingMode.OneWay
            });
            ((Grid)window.FindName("settingDialogRootGrid")).Children.Add(banner);
            try
            {
                windowTest.ShowAndWaitForContentRendered(window);
                Assert.AreEqual(Visibility.Collapsed, banner.Visibility);

                source.Message = string.Empty;
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(Visibility.Collapsed, banner.Visibility);
                source.Message = " \t ";
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(Visibility.Collapsed, banner.Visibility);

                source.Message = "Device ready";
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(Visibility.Visible, banner.Visibility);
                AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(banner);
                Assert.IsNotNull(peer);
                Assert.AreEqual("Device ready", peer.GetName());
                Assert.AreEqual("Warning", peer.GetItemStatus());
                Assert.AreEqual(AutomationLiveSetting.Polite, peer.GetLiveSetting());
                SettingsStatusIcon decorativeIcon = FindDescendants<SettingsStatusIcon>(banner).Single();
                Assert.IsNull(UIElementAutomationPeer.CreatePeerForElement(decorativeIcon),
                    "The redundant icon must not create a standalone automation element.");
                Assert.IsFalse(EnumerateAutomationDescendants(peer)
                    .OfType<UIElementAutomationPeer>()
                    .Any(child => ReferenceEquals(child.Owner, decorativeIcon)),
                    "The banner automation subtree must not contain the decorative icon element.");
                Assert.IsFalse(EnumerateAutomationDescendants(peer).Any(child => child.GetName() == "!"),
                    "The banner automation subtree must expose the message, not the redundant icon glyph.");

                source.Message = "   ";
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(Visibility.Collapsed, banner.Visibility);
                Assert.AreEqual(string.Empty, peer.GetName());
                Assert.AreEqual(string.Empty, peer.GetItemStatus());
                TextBlock icon = FindDescendants<TextBlock>(banner).Single(text => text.Text == "!");
                Assert.IsFalse(icon.IsVisible);

                source.Message = "Recovered";
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(Visibility.Visible, banner.Visibility);
                Assert.AreEqual("Recovered", peer.GetName());

                banner.Visibility = Visibility.Collapsed;
                source.Message = "Still explicitly collapsed";
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(Visibility.Collapsed, banner.Visibility);
                banner.Visibility = Visibility.Visible;
                Assert.AreEqual(Visibility.Visible, banner.Visibility);

                BindingOperations.ClearBinding(banner, ContentControl.ContentProperty);
                var structuredContent = new TextBlock { Text = "Structured status" };
                banner.Content = structuredContent;
                Assert.AreEqual(Visibility.Visible, banner.Visibility,
                    "Non-string content must remain available to the caller's presentation.");
                Assert.AreSame(structuredContent, banner.Content);
                Assert.IsTrue(FindDescendants<TextBlock>(banner).Contains(structuredContent));
                banner.Visibility = Visibility.Collapsed;
                banner.Content = new TextBlock { Text = "Updated structured status" };
                Assert.AreEqual(Visibility.Collapsed, banner.Visibility);
            }
            finally
            {
                if (window.IsVisible)
                {
                    window.CloseForOwnerShutdown();
                }
            }
        });
    }

    /// <summary>DB と config の両 path status は本文を Automation に渡し、装飾 glyph を独立した読み上げ要素として重複させないことを確認します。</summary>
    [TestMethod]
    public void GeneralPathStatusBanners_OwnOneVisualGlyphAndExposeMessageAutomation()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create();
            using SettingsDialogViewModel ownedDialogLifetime = owner.SettingDialog;
            var window = new SettingsWindow(UndeclaredDialogs.Create())
            {
                DataContext = owner.SettingDialog,
                Width = 820,
                Height = 600
            };
            try
            {
                windowTest.ShowAndWaitForContentRendered(window);
                var page = (GeneralSettingsPage)SettingsTabs.SelectedPage(window);
                foreach (Expander details in FindDescendants<Expander>(page).ToArray()) { details.IsExpanded = true; }
                TestUiDispatcherHost.ProcessQueuedPresentation();
                string[] statusProperties =
                [
                    nameof(SettingsDialogViewModel.Lr2SongDbPathStatusText),
                    nameof(SettingsDialogViewModel.Lr2ConfigPathStatusText)
                ];

                foreach (string statusProperty in statusProperties)
                {
                    SettingsStatusBanner banner = FindDescendants<SettingsStatusBanner>(page).Single(candidate =>
                        candidate.GetBindingExpression(ContentControl.ContentProperty)?.ParentBinding.Path?.Path == statusProperty);
                    string? message = banner.Content as string;
                    Assert.IsFalse(string.IsNullOrWhiteSpace(message), statusProperty);
                    Assert.IsFalse(message!.StartsWith("✓", StringComparison.Ordinal),
                        statusProperty + " must leave the visual success glyph to the banner icon.");
                    Assert.IsFalse(message!.StartsWith("!", StringComparison.Ordinal),
                        statusProperty + " must leave the visual warning glyph to the banner icon.");

                    SettingsStatusIcon icon = FindDescendants<SettingsStatusIcon>(banner).Single();
                    Assert.IsFalse(string.IsNullOrWhiteSpace(icon.Text), statusProperty);
                    Assert.AreEqual(banner.Icon, icon.Text, statusProperty);

                    AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(banner);
                    Assert.IsNotNull(peer, statusProperty);
                    Assert.AreEqual(message, peer.GetName(), statusProperty);
                    Assert.AreEqual(banner.Status, peer.GetItemStatus(), statusProperty);
                    Assert.IsNull(UIElementAutomationPeer.CreatePeerForElement(icon), statusProperty);
                    Assert.IsFalse(EnumerateAutomationDescendants(peer)
                        .OfType<UIElementAutomationPeer>()
                        .Any(child => ReferenceEquals(child.Owner, icon)), statusProperty);
                    Assert.IsFalse(EnumerateAutomationDescendants(peer).Any(child => child.GetName() == banner.Icon), statusProperty);
                }
            }
            finally
            {
                if (window.IsVisible)
                {
                    window.CloseForOwnerShutdown();
                }
            }
        });
    }

    /// <summary>General と Advanced の実 banner が Installed→Repairable→Installed に追従し、古い警告 glyph／Automation 状態を残さないことを確認します。</summary>
    [TestMethod]
    public void Lr2SchemaBanners_ActualPagesRevertSeverityAndAutomationStatusAfterRepairBecomesUnavailable()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            SchemaPresentationContext? context = null;
            Settings? values = null;
            string? scope = null;
            string? scoreDbPath = null;
            SettingsWindow? window = null;
            ExceptionDispatchInfo? bodyFailure = null;
            Exception? cleanupFailure = null;
            System.Globalization.CultureInfo? previousLanguage = Resources.Culture;
            try
            {
                // context 生成に失敗しても外側で実 DB 領域を回収する。
                scope = CreateDangerSchemaScope(out values, out scoreDbPath);
                context = CreateSchemaPresentationContext(scope, values, scoreDbPath);
                window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = context.Settings };
                windowTest.ShowAndWaitForContentRendered(window);
                var navigation = (TabControl)window.FindName("settingsNavigation");
                // 同じ schema 状態を表示する General と Advanced の両配送先を確認する。
                foreach (string categoryName in new[] { "navigationPlayerIntegration", "navigationAdvanced" })
                {
                    navigation.SelectedItem = window.FindName(categoryName);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    var page = (UserControl)SettingsTabs.SelectedPage(window);
                    SettingsStatusBanner banner = FindDescendants<SettingsStatusBanner>(page).Single(candidate =>
                        candidate.GetBindingExpression(ContentControl.ContentProperty)?.ParentBinding.Path?.Path
                        == nameof(SettingsDialogViewModel.Lr2PlayHistorySchemaStatusText));

                    SetSchemaPresentationStatus(context.StatePort, context.ScoreDbPath, Lr2PlayHistorySchemaStatus.Installed);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    AssertSchemaBannerState(banner, "i", "Information");

                    SetSchemaPresentationStatus(context.StatePort, context.ScoreDbPath, Lr2PlayHistorySchemaStatus.Repairable);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    AssertSchemaBannerState(banner, "!", "Warning");
                    Lr2PlayHistorySchemaStatusSnapshot retainedSnapshot = context.Settings.Lr2PlayHistorySchemaStatusSnapshot;
                    foreach (string language in new[] { "en-US", "ja-JP", "en-US" })
                    {
                        ResourceService.Current.ChangeCulture(language);
                        TestUiDispatcherHost.ProcessQueuedPresentation();
                        Assert.AreSame(retainedSnapshot, context.Settings.Lr2PlayHistorySchemaStatusSnapshot);
                        Assert.AreEqual(Resources.Lr2_play_history_schema_status_repairable, banner.Content);
                        string detail = Resources.Lr2_play_history_schema_message_install_or_repair_available + Environment.NewLine + context.ScoreDbPath;
                        if (categoryName == "navigationPlayerIntegration") { Assert.AreEqual(detail, banner.ToolTip); }
                        else
                        {
                            SettingsField field = FindDescendants<SettingsField>(page).Single(control => control.GetBindingExpression(SettingsField.DescriptionProperty)?.ParentBinding.Path.Path == nameof(SettingsDialogViewModel.Lr2PlayHistorySchemaDetailText));
                            Assert.AreEqual(detail, field.Description);
                        }
                        Assert.AreEqual(context.ScoreDbPath, context.Settings.Lr2PlayHistoryScoreDbPath);
                        Assert.IsTrue(context.Settings.CanRepairLr2PlayHistorySchema);
                    }

                    SetSchemaPresentationStatus(context.StatePort, context.ScoreDbPath, Lr2PlayHistorySchemaStatus.Installed);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    AssertSchemaBannerState(banner, "i", "Information");
                }
                Lr2PlayHistorySchemaStatusSnapshot retainedAfterClose = context.Settings.Lr2PlayHistorySchemaStatusSnapshot;
                window.CloseForOwnerShutdown();
                window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = context.Settings };
                windowTest.ShowAndWaitForContentRendered(window);
                Assert.AreSame(retainedAfterClose, context.Settings.Lr2PlayHistorySchemaStatusSnapshot);
                Assert.AreEqual(Resources.Lr2_play_history_schema_message_installed, context.Settings.Lr2PlayHistorySchemaMessage);
            }
            catch (Exception exception)
            {
                bodyFailure = ExceptionDispatchInfo.Capture(exception);
            }
            finally
            {
                if (previousLanguage == null) { Resources.Culture = null; }
                else { ResourceService.Current.ChangeCulture(previousLanguage.Name); }
                if (window?.IsVisible == true)
                {
                    try
                    {
                        window.CloseForOwnerShutdown();
                    }
                    catch (Exception exception)
                    {
                        cleanupFailure ??= exception;
                    }
                }

                try
                {
                    context?.Settings.Dispose();
                    context?.Owner.SettingDialog.Dispose();
                }
                catch (Exception exception) { cleanupFailure ??= exception; }

                if (scope != null)
                {
                    try
                    {
                        Directory.Delete(scope, recursive: true);
                    }
                    catch (Exception exception)
                    {
                        cleanupFailure ??= exception;
                    }
                }
            }

            if (bodyFailure != null)
            {
                if (cleanupFailure != null)
                {
                    bodyFailure.SourceException.Data["TestWindowPresentationCleanupFailure"] = cleanupFailure.ToString();
                }

                bodyFailure.Throw();
            }

            if (cleanupFailure != null)
            {
                windowTest.RegisterCleanupFailureForTesting(cleanupFailure);
            }
        });
    }

    /// <summary>未実行で音声テスト status が null の実 Audio ページに空 banner を表示しないことを確認します。</summary>
    [TestMethod]
    public void AudioSettingsPage_NullDeviceTestStatusDoesNotRenderAnEmptyBanner()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            MainWindowViewModel owner = CreateOwnerForPresentationWithoutNativeCapabilityQuery();
            using SettingsDialogViewModel ownedDialogLifetime = owner.SettingDialog;
            var window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = owner.SettingDialog };
            try
            {
                windowTest.ShowAndWaitForContentRendered(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationAudio");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var page = (AudioSettingsPage)SettingsTabs.SelectedPage(window);
                SettingsStatusBanner status = FindDescendants<SettingsStatusBanner>(page).Single(candidate =>
                    candidate.GetBindingExpression(ContentControl.ContentProperty)?.ParentBinding.Path?.Path
                    == nameof(SettingsDialogViewModel.AudioDeviceTestStatusMessage));

                Assert.IsNull(owner.SettingDialog.AudioDeviceTestStatusMessage);
                Assert.AreEqual(Visibility.Collapsed, status.Visibility);
                Assert.IsFalse(status.IsVisible);
            }
            finally
            {
                if (window.IsVisible)
                {
                    window.CloseForOwnerShutdown();
                }
            }
        });
    }



    /// <summary>実MainWindow Closeは受理済み音声テストまたは一覧取得の実終端まで保存とruntime停止を待ち、閉じた設定画面へ結果を戻しません。</summary>
    /// <remarks>実shellのClose接続を観測し、native列挙自体のlease保証は既存音声runtimeテストに委ねます。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MainWindow_OwnerShutdownWaitsForAcceptedAudioWorkBeforeRuntimeShutdown(bool enumerateDevices)
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            BassAudioRuntime.Initialize();
            Settings settings = TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = false;
                values.BMSRootPath = string.Empty;
                values.StandaloneBmsRootPaths = string.Empty;
                values.BMSInstallDir = string.Empty;
                values.ScanBmsFilesOnStartup = false;
                values.SkipInitPlaylistLoad = true;
                values.UsePlayeruBMplay = false;
                values.UsePlayerLR2body = false;
                values.UsePlayerBMIIDXView = false;
            });
            var events = new List<string>();
            var lifetime = new DangerApplicationLifetime(events, firstStartup: true);
            var settingsSession = new DangerSettingsEditSession(settings, events);
            var composition = new ApplicationComposition(
                runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(),
                settingsEditSession: settingsSession,
                uiScheduler: new WpfUiScheduler(() => Dispatcher.CurrentDispatcher),
                applicationLifetime: lifetime,
                cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                dialogService: CreatePreparedSettingsCoordinator(windowTest));
            MainWindowViewModel viewModel = composition.CreateMainWindowViewModelForTest();
            // 起動検証を設定入力待ちまで完了させる。終了検査中に別の起動通知モーダルを開かない。
            TestUiDispatcherHost.AwaitTaskOnDispatcher(
                viewModel.ShellActivationWorkflow.ActivateRenderedShell(() => { }, _ => { }, () => false),
                "owner-shutdown-settings-required");
            viewModel.SettingDialog.Dispose();
            var runtime = new GatedAudioDeviceTestRuntime();
            using var releaseList = new ManualResetEventSlim();
            var listStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var catalog = new TestAudioDeviceCatalog
            {
                RefreshAction = () => { listStarted.TrySetResult(); releaseList.Wait(); }
            };
            var testReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var workflow = new AudioDeviceTestWorkflowOwner(
                new NoOpAudioDeviceTestPlaybackPort(),
                runtime,
                requestAdmission: new TestAudioDeviceTestRequestAdmission());
            workflow.OperationReleased += () => testReleased.TrySetResult();
            IUiDialogService schemaDialogs = UndeclaredDialogs.Create();
            var dialog = new SettingsDialogViewModel(composition.DatabaseScope,
                viewModel,
                viewModel.PlaylistWorkspace,
                viewModel.PlaylistWorkspace,
                viewModel.PlayHistory,
                viewModel.LibraryFolderTree,
                new TestSettingsDialogPlayerFactoryPort(),
                new TestSettingsDialogPlaybackRuntimePort(),
                viewModel.Lr2SongDbSyncWorkflow,
                settingsSession, new ApplicationDataUninstallWorkflowOwner(schemaDialogs, new Lr2ApplicationDataUninstallStore(composition.DatabaseScope)),
                schemaDialogs: schemaDialogs,
                applicationLifetime: lifetime,
                cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                audioDeviceTestWorkflow: workflow,
                externalShellGateway: ExternalShellGatewayPolicy.Current,
                applicationPathSnapshot: ApplicationPathPolicy.Current,
                audioDeviceCatalog: catalog,
                audioSettingsGateway: new TestAudioSettingsGateway(), uiScheduler: BeMusicSeeker.TestSupport.Components.TestUiScheduler.CreateDefault());
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.SettingDialog))!
                .SetValue(viewModel, dialog);

            Window? previousMainWindow = Application.Current.MainWindow;
            var ownership = new MainWindowTestLifetime(viewModel, lifetime.ShutdownRequested.Task);
            SettingsWindow? settingsWindow = null;
            MainWindow? mainWindow = null;
            Task? audioTestTask = null;
            Task? interactionTask = null;
            var reopenedAudioPresentation = new TaskCompletionSource<SettingsWindow>(TaskCreationOptions.RunContinuationsAsynchronously);
            int audioPresentationCount = 0;
            ExceptionDispatchInfo? bodyFailure = null;
            Exception? cleanupFailure = null;
            try
            {
                mainWindow = ownership.CreateWindow(() => new MainWindow(viewModel, createdSettingsWindow =>
                {
                    settingsWindow = createdSettingsWindow;
                    int presentationNumber = ++audioPresentationCount;
                    windowTest.PrepareForOwnedPresentation(createdSettingsWindow);
                    createdSettingsWindow.ContentRendered += (_, _) =>
                    {
                        if (presentationNumber > 1)
                        {
                            reopenedAudioPresentation.TrySetResult(createdSettingsWindow);
                            return;
                        }
                        // OnContentRenderedがpresentationを有効化してから、本番と同じ表示中の要求を受理します。
                        createdSettingsWindow.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,
                            (Action)(() => interactionTask = ExerciseOwnerShutdownAsync()));
                    };
                }));
                windowTest.PrepareForOwnedPresentation(mainWindow);
                Application.Current.MainWindow = mainWindow;
                mainWindow.Show();
                mainWindow.UpdateLayout();

                dialog.OpenCommand.Execute();
                if (!enumerateDevices) { dialog.RequestOpen(deferPresentation: true); }
                Assert.IsNotNull(interactionTask);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(interactionTask, "owner-shutdown-audio-interaction");

                async Task ExerciseOwnerShutdownAsync()
                {
                    try
                    {
                        MainWindow shell = mainWindow ?? throw new AssertFailedException("The owner window was not created.");
                        SettingsWindow presentedSettings = settingsWindow ?? throw new AssertFailedException("The settings window was not created.");
                        if (enumerateDevices)
                        {
                            ((TabControl)presentedSettings.FindName("settingsNavigation")).SelectedItem = presentedSettings.FindName("navigationAudio");
                            presentedSettings.UpdateLayout();
                            audioTestTask = dialog.AudioSettingsCompletionTask;
                            await listStarted.Task;
                        }
                        else
                        {
                            audioTestTask = dialog.RunAudioDeviceTestAsync();
                            await Task.WhenAny(runtime.Started.Task, audioTestTask);
                            Assert.IsTrue(runtime.Started.Task.IsCompleted,
                                "The accepted test ended before the native runtime gate was reached.");
                            await runtime.Started.Task;
                            Task accepted = dialog.SettingsOperationCompletionTask;
                            var oldClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            presentedSettings.Closed += (_, _) => oldClosed.TrySetResult();
                            presentedSettings.Close();
                            await oldClosed.Task;
                            Assert.IsNull(presentedSettings.DataContext);
                            Assert.IsFalse(accepted.IsCompleted);
                            presentedSettings = await reopenedAudioPresentation.Task;
                            Assert.AreSame(accepted, dialog.SettingsOperationCompletionTask);
                            Assert.IsFalse(dialog.IsAudioOutputSelectionEnabled);
                            Assert.IsFalse(dialog.IsAudioDeviceTestAvailable);
                            await dialog.RunAudioDeviceTestAsync();
                            Assert.AreSame(accepted, dialog.SettingsOperationCompletionTask);
                        }
                        shell.Close();
                        Assert.AreEqual(SettingsWindowCloseReason.OwnerShutdown, presentedSettings.CloseReason);
                        Assert.IsFalse(presentedSettings.IsVisible);
                        Assert.IsNull(presentedSettings.DataContext);
                        await viewModel.ShellShutdownWorkflow.RequestWindowCloseAsync();
                        await viewModel.ShellShutdownWorkflow.RequestWindowCloseAsync();
                        Assert.IsFalse(audioTestTask.IsCompleted);
                        Assert.AreEqual(!enumerateDevices, dialog.IsAudioDeviceTestInProgress);
                        Assert.IsFalse(BassAudioRuntime.OperationGate.AdmissionClosed);
                        Assert.IsFalse(lifetime.ShutdownRequested.Task.IsCompleted);
                        Assert.AreEqual(0, settingsSession.SaveCount);

                        runtime.Release();
                        releaseList.Set();
                        if (!enumerateDevices) { await testReleased.Task; }
                        await audioTestTask;
                        await lifetime.ShutdownRequested.Task;
                        Assert.IsNull(dialog.AudioDeviceTestStatusMessage);
                        Assert.IsFalse(dialog.IsAudioDeviceTestInProgress);
                        Assert.IsTrue(lifetime.ShutdownRequestCount > 0);
                        Assert.IsTrue(settingsSession.SaveCount > 0);
                    }
                    finally
                    {
                        runtime.Release();
                        runtime.ReleaseSecond();
                        releaseList.Set();
                        if (settingsWindow?.IsVisible == true)
                        {
                            settingsWindow.CloseForOwnerShutdown();
                        }
                    }
                }
            }
            catch (Exception exception)
            {
                bodyFailure = ExceptionDispatchInfo.Capture(exception);
            }
            finally
            {
                runtime.Release();
                runtime.ReleaseSecond();
                releaseList.Set();
                try
                {
                    if (audioTestTask != null)
                    {
                        try
                        {
                            TestUiDispatcherHost.AwaitTaskOnDispatcher(audioTestTask, "shutdown-audio-test-cleanup");
                        }
                        catch (Exception exception)
                        {
                            cleanupFailure ??= exception;
                        }
                    }
                    if (settingsWindow?.IsVisible == true)
                    {
                        settingsWindow.CloseForOwnerShutdown();
                    }
                    if (interactionTask != null)
                    {
                        try
                        {
                            TestUiDispatcherHost.AwaitTaskOnDispatcher(interactionTask, "shutdown-interaction-cleanup");
                        }
                        catch (Exception exception)
                        {
                            cleanupFailure ??= exception;
                        }
                    }
                    ownership?.Dispose();
                }
                catch (Exception exception)
                {
                    cleanupFailure ??= exception;
                }
                finally
                {
                    ownership?.DisposeAfterBodyFailure(bodyFailure?.SourceException ?? cleanupFailure);
                    Application.Current.MainWindow = previousMainWindow;
                }
            }

            if (bodyFailure != null)
            {
                bodyFailure.Throw();
            }
            if (cleanupFailure != null)
            {
                windowTest.RegisterCleanupFailureForTesting(cleanupFailure);
            }
        });
    }

    /// <summary>狭い実 Audio ページでも長い status を複数行で表示し、Automation は省略せず全文と状態を保持することを確認します。</summary>
    [TestMethod]
    public void AudioSettingsPage_LongDeviceTestStatusWrapsAtMinimumWindowWidthAndKeepsFullAutomationName()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            const string longMessage = "The selected audio device could not be initialized because its current output format is unavailable. Choose another device or format, then run the audio test again.";
            MainWindowViewModel owner = CreateOwnerForPresentationWithoutNativeCapabilityQuery();
            using SettingsDialogViewModel ownedDialogLifetime = owner.SettingDialog;
            var window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = owner.SettingDialog };
            window.Width = window.MinWidth;
            try
            {
                windowTest.ShowAndWaitForContentRendered(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationAudio");
                TestUiDispatcherHost.ProcessQueuedPresentation();

                var page = (AudioSettingsPage)SettingsTabs.SelectedPage(window);
                SettingsStatusBanner banner = FindDescendants<SettingsStatusBanner>(page).Single(candidate =>
                    candidate.GetBindingExpression(ContentControl.ContentProperty)?.ParentBinding.Path?.Path
                    == nameof(SettingsDialogViewModel.AudioDeviceTestStatusMessage));
                banner.DataContext = new { AudioDeviceTestStatusMessage = longMessage };
                TestUiDispatcherHost.ProcessQueuedPresentation();
                TextBlock message = FindDescendants<TextBlock>(banner).Single(text => text.Text == longMessage);
                AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(banner);

                Assert.AreEqual(window.MinWidth, window.ActualWidth, 0.25d);
                Assert.IsTrue(message.ActualHeight > message.FontSize * 1.5d,
                    $"The long audio status remained one line at the minimum window width ({message.ActualWidth} x {message.ActualHeight}).");
                Assert.IsNotNull(peer);
                Assert.AreEqual(longMessage, peer.GetName());
                Assert.AreEqual("Information", peer.GetItemStatus());
                Assert.AreEqual(AutomationLiveSetting.Polite, peer.GetLiveSetting());
            }
            finally
            {
                if (window.IsVisible)
                {
                    window.CloseForOwnerShutdown();
                }
            }
        });
    }

    /// <summary>各意味のある navigation 項目を選ぶと対応ページを同じ draft で表示し、header が選択ラベルへ追従することを確認して誤配送を検出します。</summary>
    [TestMethod]
    public void SettingsWindow_SelectionControlsPageVisibilityAndHeader()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            MainWindowViewModel owner = CreateOwnerForPresentationWithoutNativeCapabilityQuery();
            using SettingsDialogViewModel ownedDialogLifetime = owner.SettingDialog;
            var window = new SettingsWindow(UndeclaredDialogs.Create());
            SettingsDialogViewModel sharedDataContext = owner.SettingDialog;
            window.DataContext = sharedDataContext;
            TabControl navigation = SettingsTabs.Navigation(window);
            SettingsPageHost content = SettingsTabs.PageHost(window);
            (string Navigation, Type Page)[] pageRoutes =
            [
                ("navigationGeneral", typeof(GeneralSettingsPage)),
                ("navigationPlayerIntegration", typeof(PlayerIntegrationSettingsPage)),
                ("navigationAppearance", typeof(AppearanceSettingsPage)),
                ("navigationPlayback", typeof(PlaybackSettingsPage)),
                ("navigationAudio", typeof(AudioSettingsPage)),
                ("navigationRecording", typeof(RecordingSettingsPage)),
                ("navigationPlaylist", typeof(PlaylistSettingsPage)),
                ("navigationInstall", typeof(InstallSettingsPage)),
                ("navigationBackup", typeof(BackupSettingsPage)),
                ("navigationAdvanced", typeof(AdvancedSettingsPage)),
                ("navigationRightClick", typeof(RightClickSettingsPage)),
                ("navigationAbout", typeof(AboutSettingsPage))
            ];

            try
            {
                windowTest.ShowAndWaitForContentRendered(window);
                TextBlock header = SettingsTabs.Header(window);
                // navigation の表示順ではなく、意味のある各項目の配送先を照合する。
                foreach ((string categoryName, Type pageType) in pageRoutes)
                {
                    navigation.SelectedItem = window.FindName(categoryName);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.AreEqual(pageType, content.Content.GetType());
                    Assert.AreSame(sharedDataContext, ((FrameworkElement)content.Content).DataContext);
                    Assert.AreEqual(((TabItem)navigation.SelectedItem).Header, header.Text);
                }
            }
            finally
            {
                if (window.IsVisible)
                {
                    window.CloseForOwnerShutdown();
                }
            }
        });
    }



    /// <summary>後から実Appearanceページで追加テーマを選び、未訪問ページの初期生成、即時適用と閉鎖後の保存、Binding維持を確認します。</summary>
    [TestMethod]
    public void SettingsWindow_AppearanceThemeBindingSurvivesDeferredPageConnectionAndClose()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string previousTheme = GetAppliedApplicationTheme();
            string settingsPath = Path.Combine(CaseWorkspace.RootDirectory, "user.config");
            Settings values = TestSettingsFactory.OpenSettings(settingsPath);
            SettingsWindow? window = null;
            try
            {
                values.AppearanceTheme = AppThemeService.Light;
                values.Save();
                AppThemeService.ApplyTheme(AppThemeService.Light);
                MainWindowViewModel mainViewModel = MainWindowViewModelTestFactory.Create(values);
                using BeMusicSeeker.ViewModels.SettingsDialogViewModel mainViewModelSettingsLifetime = mainViewModel.SettingDialog;
                SettingsDialogViewModel settings = mainViewModel.SettingDialog;
                window = new SettingsWindow(UndeclaredDialogs.Create())
                {
                    DataContext = settings,
                    Width = 820,
                    Height = 600
                };
                settings.AttachPresentationPort(new RecordingPresentationPort { CloseAction = window.CloseFromPresentation });

                windowTest.ShowAndWaitForContentRendered(window);
                var navigation = (TabControl)window.FindName("settingsNavigation");
                SettingsPageHost pageHost = SettingsTabs.PageHost(window);
                Assert.IsInstanceOfType<GeneralSettingsPage>(pageHost.Content);

                navigation.SelectedItem = navigation.Items.OfType<TabItem>().Single(item => item.Name == "navigationAppearance");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var appearancePage = (AppearanceSettingsPage)pageHost.Content;
                Assert.AreSame(settings, appearancePage.DataContext);
                var selector = (ComboBox)appearancePage.FindName("appearanceThemeComboBox");
                BindingExpression themeBinding = selector.GetBindingExpression(Selector.SelectedValueProperty);
                Assert.IsNotNull(themeBinding);
                Assert.AreEqual(BindingStatus.Active, themeBinding.Status);
                Assert.AreEqual(BindingMode.TwoWay, themeBinding.ParentBinding.Mode);
                Assert.AreEqual(AppThemeService.Light, selector.SelectedValue);
                Assert.AreEqual(AppThemeService.AvailableThemes.Count, selector.Items.Count);
                Assert.AreEqual(appearancePage.ActualWidth, selector.ActualWidth, 1d, "テーマ選択は言語選択と同様に本文幅まで広がります。");
                Color lightTextColor = GetApplicationBrushColor("App.TextBrush");

                selector.SelectedItem = selector.Items.Cast<SettingsDialogViewModel.AppearanceThemeOption>()
                    .Single(option => option.Key == AppThemeService.GreenTerminal);
                TestUiDispatcherHost.ProcessQueuedPresentation();

                Assert.AreEqual(AppThemeService.GreenTerminal, selector.SelectedValue);
                Assert.AreEqual(AppThemeService.GreenTerminal, settings.AppearanceTheme);
                Assert.AreEqual(AppThemeService.GreenTerminal, values.AppearanceTheme);
                Assert.AreEqual(AppThemeService.GreenTerminal, GetAppliedApplicationTheme());
                Assert.IsTrue(BindingOperations.IsDataBound(selector, Selector.SelectedValueProperty));

                settings.UsePlayeruBMplay = true;
                navigation.SelectedItem = window.FindName("navigationPlayback");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var playbackPage = (PlaybackSettingsPage)pageHost.Content;
                var playerSelector = (RadioButton)playbackPage.FindName("radioButtonPlayuBMplay");
                Assert.AreSame(settings, playbackPage.DataContext);
                Assert.AreEqual(true, playerSelector.IsChecked, "初回生成時に現在の編集値を表示します。");
                Assert.AreNotEqual(lightTextColor, GetApplicationBrushColor("App.TextBrush"));
                AssertBrushColor(playbackPage, "App.TextBrush", playerSelector.Foreground);
                navigation.SelectedItem = window.FindName("navigationAppearance");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreSame(appearancePage, pageHost.Content);
                Assert.AreEqual(AppThemeService.GreenTerminal, selector.SelectedValue);
                Assert.IsTrue(BindingOperations.IsDataBound(selector, Selector.SelectedValueProperty));
                Assert.AreEqual(BindingStatus.Active, selector.GetBindingExpression(Selector.SelectedValueProperty)?.Status);

                ((Button)window.FindName("buttonCancel")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                TestUiDispatcherHost.ProcessQueuedPresentation();

                Assert.AreEqual(AppThemeService.GreenTerminal, settings.AppearanceTheme);
                Assert.IsFalse(window.IsVisible);
                AssertSettingsSaved(window.ClosingSettingsSave, "設定閉鎖でテーマを保存");
                Assert.AreEqual(AppThemeService.GreenTerminal, TestSettingsFactory.OpenSettings(settingsPath).AppearanceTheme);
                Assert.AreEqual(AppThemeService.GreenTerminal, GetAppliedApplicationTheme());
            }
            finally
            {
                if (window?.IsVisible == true)
                {
                    window.CloseForOwnerShutdown();
                }

                AppThemeService.ApplyTheme(previousTheme);
            }
        });
    }

    /// <summary>実履歴 Window の初期 theme と live 変更を native titlebar と本文へ渡し、閉じた各 Window が後の変更を受信しないことを確認します。</summary>
    [TestMethod]
    public void ThemedWindows_ApplyInitialAndLiveThemeAndDetachNativeTitleBarOnClose()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string previousTheme = Settings.Default.AppearanceTheme;
            ReleaseNotesWindow? releaseNotes = null;
            ReleaseNotesWindow? darkReleaseNotes = null;
            try
            {
                Settings.Default.AppearanceTheme = AppThemeService.Light;
                AppThemeService.ApplyTheme(AppThemeService.Light);
                var gateway = new RecordingNativeWindowTitleBarGateway();
                releaseNotes = new ReleaseNotesWindow(gateway, new AppNativeWindowTitleBarThemeSource(), UndeclaredDialogs.Create());

                windowTest.ShowAndWaitForContentRendered(releaseNotes);

                Assert.AreEqual(1, gateway.ApplyCount);
                Assert.IsFalse(gateway.LastAppearance.UseDarkMode);
                Assert.AreEqual(GetApplicationBrushColor("App.DialogBackgroundBrush"), ((SolidColorBrush)releaseNotes.Background).Color);
                Assert.AreEqual(GetApplicationBrushColor("App.TextBrush"), ((SolidColorBrush)releaseNotes.Foreground).Color);

                Settings.Default.AppearanceTheme = AppThemeService.Dark;
                AppThemeService.ApplyTheme(AppThemeService.Dark);
                TestUiDispatcherHost.ProcessQueuedPresentation();

                Assert.AreEqual(2, gateway.ApplyCount);
                Assert.IsTrue(gateway.LastAppearance.UseDarkMode);
                Assert.AreEqual(GetApplicationBrushColor("App.DialogBackgroundBrush"), ((SolidColorBrush)releaseNotes.Background).Color);

                releaseNotes.Close();
                releaseNotes = null;
                var darkGateway = new RecordingNativeWindowTitleBarGateway();
                darkReleaseNotes = new ReleaseNotesWindow(darkGateway, new AppNativeWindowTitleBarThemeSource(), UndeclaredDialogs.Create());
                windowTest.ShowAndWaitForContentRendered(darkReleaseNotes);
                Assert.AreEqual(1, darkGateway.ApplyCount);
                Assert.IsTrue(darkGateway.LastAppearance.UseDarkMode, "A window opened under Dark must apply the dark title bar initially.");
                darkReleaseNotes.Close();
                darkReleaseNotes = null;

                Settings.Default.AppearanceTheme = AppThemeService.Light;
                AppThemeService.ApplyTheme(AppThemeService.Light);
                Assert.AreEqual(2, gateway.ApplyCount, "A closed themed window must detach its native theme subscription.");
                Assert.AreEqual(1, darkGateway.ApplyCount, "Every closed themed window must detach exactly once.");

            }
            finally
            {
                releaseNotes?.Close();
                darkReleaseNotes?.Close();
                Settings.Default.AppearanceTheme = previousTheme;
                AppThemeService.ApplyTheme(previousTheme);
            }
        });
    }

    /// <summary>titlebar の意味 resource が欠ける／brush でない場合は該当 key を含む失敗を返し、別色へフォールバックして不備を隠さないことを確認します。</summary>
    [TestMethod]
    public void NativeTitleBarThemeSource_MissingOrNonSolidSemanticResource_Propagates()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            string resourceKey = $"{nameof(NativeTitleBarThemeSource_MissingOrNonSolidSemanticResource_Propagates)}.{Guid.NewGuid():N}";
            ResourceDictionary resources = Application.Current.Resources;
            MethodInfo? resolverMethod = typeof(AppNativeWindowTitleBarThemeSource).GetMethod(
                "GetRequiredSolidColorBrush",
                BindingFlags.NonPublic | BindingFlags.Static,
                binder: null,
                [typeof(string)],
                modifiers: null);
            Assert.IsNotNull(resolverMethod);
            Func<string, SolidColorBrush> resolveRequiredBrush =
                resolverMethod!.CreateDelegate<Func<string, SolidColorBrush>>();
            Assert.IsFalse(resources.Contains(resourceKey));
            try
            {
                resources[resourceKey] = "not a brush";
                InvalidOperationException nonSolidError = Assert.ThrowsExactly<InvalidOperationException>(
                    () => _ = resolveRequiredBrush(resourceKey));
                StringAssert.Contains(nonSolidError.Message, "must be a SolidColorBrush");
                StringAssert.Contains(nonSolidError.Message, resourceKey);

                resources.Remove(resourceKey);
                InvalidOperationException missingError = Assert.ThrowsExactly<InvalidOperationException>(
                    () => _ = resolveRequiredBrush(resourceKey));
                StringAssert.Contains(missingError.Message, "is unavailable");
                StringAssert.Contains(missingError.Message, resourceKey);
            }
            finally
            {
                resources.Remove(resourceKey);
            }
        });
    }

    /// <summary>実スライダーの寸法と一覧フォントが主画面の三つの一覧に反映され、通常UIのフォントは主画面と設定画面に反映されます。一覧のリセットは一覧フォントと寸法を既定に戻し、設定画面を閉じても確定値を保ちます。</summary>
    /// <remarks>通常UIと一覧のフォントを共有する誤り、三つの一覧への接続漏れ、フォントの変更で寸法が変わる誤りを検出します。</remarks>
    [TestMethod]
    [DoNotParallelize]
    public void SettingsWindow_AppearanceControlsPersistThroughMainViewSettingsAndClose()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            var fontSnapshot = AppFontResourceSnapshot.Capture();
            double previousFontSize = Settings.Default.CustomTableFontSize;
            double previousRowHeight = Settings.Default.CustomTableRowHeight;
            double previousHeaderHeight = Settings.Default.CustomTableHeaderHeight;
            SettingsWindow? window = null;
            MainWindow? mainWindow = null;
            MainWindowViewModel? owner = null;
            MainWindowTestLifetime? ownership = null;
            ExceptionDispatchInfo? bodyFailure = null;
            Exception? cleanupFailure = null;
            DangerApplicationLifetime? startupLifetime = null;
            try
            {
                var startupEvents = new List<string>();
                startupLifetime = new DangerApplicationLifetime(startupEvents, firstStartup: true);
                string settingsPath = Path.Combine(CaseWorkspace.RootDirectory, "user.config");
                var startupSettingsSession = new DangerSettingsEditSession(TestSettingsFactory.OpenSettings(settingsPath), startupEvents);
                var composition = new ApplicationComposition(
                    runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(),
                    settingsEditSession: startupSettingsSession,
                    uiScheduler: new WpfUiScheduler(() => Dispatcher.CurrentDispatcher),
                    applicationLifetime: startupLifetime,
                    cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                    dialogService: UndeclaredDialogs.Create());
                owner = composition.CreateMainWindowViewModelForTest();
                ownership = new MainWindowTestLifetime(owner, startupLifetime.ShutdownRequested.Task);
                AppFontService.ApplyFontFamily(string.Empty, AppFontRole.Ui);
                AppFontService.ApplyFontFamily(string.Empty, AppFontRole.Table);
                mainWindow = ownership.CreateWindow(() => new MainWindow(owner));
                windowTest.PrepareForOwnedPresentation(mainWindow);
                mainWindow.Show();
                mainWindow.UpdateLayout();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                CustomTableView[] tables =
                [
                    (CustomTableView)mainWindow.FindName("customTableView"),
                    (CustomTableView)mainWindow.FindName("customTablePlaylistSummary"),
                    (CustomTableView)mainWindow.FindName("customTableDuplicateCandidates")
                ];
                System.Windows.Media.FontFamily scoreFont = tables[0].ScoreFontFamily;
                Assert.IsNotNull(scoreFont);

                SettingsDialogViewModel settings = owner.SettingDialog;
                double savedFontSize = settings.CustomTableFontSize;
                window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = settings };
                settings.AttachPresentationPort(new RecordingPresentationPort { CloseAction = window.CloseFromPresentation });
                windowTest.ShowAndWaitForContentRendered(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationAppearance");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var page = (AppearanceSettingsPage)SettingsTabs.SelectedPage(window);
                void AssertFonts(string uiFont, string tableFont)
                {
                    string expectedUiGlyph = GlyphFontProbe.FontUri(new System.Windows.Media.FontFamily(uiFont), "A");
                    string expectedTableGlyph = GlyphFontProbe.FontUri(new System.Windows.Media.FontFamily(tableFont), "A");
                    Assert.AreEqual(expectedUiGlyph, GlyphFontProbe.FontUri(mainWindow.FontFamily, "A"));
                    Assert.AreEqual(expectedUiGlyph, GlyphFontProbe.FontUri(window.FontFamily, "A"));
                    foreach (CustomTableView table in tables)
                    {
                        Assert.AreEqual(expectedTableGlyph, GlyphFontProbe.FontUri(table.TextFontFamily, "A"), table.Name);
                    }
                    Assert.AreSame(scoreFont, tables[0].ScoreFontFamily);
                }

                void AssertTableDimensions(double fontSize, double rowHeight, double headerHeight)
                {
                    Assert.AreEqual(fontSize, owner.ViewSettings.CustomTableFontSize);
                    Assert.AreEqual(rowHeight, owner.ViewSettings.CustomTableRowHeight);
                    Assert.AreEqual(headerHeight, owner.ViewSettings.CustomTableHeaderHeight);
                    foreach (CustomTableView table in tables)
                    {
                        Assert.AreEqual(fontSize, table.TextFontSize, table.Name);
                        Assert.AreEqual(rowHeight, table.RowHeight, table.Name);
                        Assert.AreEqual(headerHeight, table.HeaderHeight, table.Name);
                    }
                }

                var sliders = FindDescendants<Slider>(page)
                    .ToDictionary(
                        slider => slider.GetBindingExpression(RangeBase.ValueProperty)?.ParentBinding.Path?.Path
                            ?? throw new AssertFailedException("Appearance slider must bind to a settings property."),
                        StringComparer.Ordinal);
                CollectionAssert.AreEquivalent(
                    new[] { "CustomTableFontSize", "CustomTableRowHeight", "CustomTableHeaderHeight" },
                    sliders.Keys.ToArray());

                // 文字サイズは0.5刻みの値を丸めずに扱い、画面にはその値と px を表示する。
                sliders["CustomTableFontSize"].Value = 14.5d;
                sliders["CustomTableRowHeight"].Value = 31d;
                sliders["CustomTableHeaderHeight"].Value = 37d;
                Assert.AreEqual(savedFontSize, owner.ViewSettings.CustomTableFontSize);
                TextBlock fontSizeText = FindDescendants<TextBlock>(page)
                    .Single(text => BindingOperations.GetBinding(text, TextBlock.TextProperty)?.ElementName == sliders["CustomTableFontSize"].Name);
                Assert.IsTrue(fontSizeText.Text.EndsWith("px", StringComparison.Ordinal), fontSizeText.Text);
                Assert.AreEqual(14.5d, double.Parse(fontSizeText.Text[..^2], CultureInfo.GetCultureInfo(fontSizeText.Language.IetfLanguageTag)));
                foreach (Slider slider in sliders.Values)
                { slider.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(0, 0, false) { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragCompletedEvent, Source = slider }); }
                TestUiDispatcherHost.ProcessQueuedPresentation();

                Assert.AreEqual(14.5d, settings.CustomTableFontSize);
                AssertTableDimensions(14.5d, 31d, 37d);
                AssertFonts("Yu Gothic UI", "Meiryo UI");

                // ホイールの1段階も操作完了と同じで、その場で項目へ保存される（上回転で増え、下回転で元の値へ戻る）。
                Slider rowHeightSlider = sliders["CustomTableRowHeight"];
                Assert.IsTrue(SliderWheelBehavior.Step(rowHeightSlider, 120, hasKeyboardFocus: true));
                Assert.IsTrue(rowHeightSlider.Value > 31d);
                Assert.AreEqual(rowHeightSlider.Value, settings.CustomTableRowHeight);
                Assert.IsTrue(SliderWheelBehavior.Step(rowHeightSlider, -120, hasKeyboardFocus: true));
                Assert.AreEqual(31d, rowHeightSlider.Value);
                Assert.AreEqual(31d, settings.CustomTableRowHeight);

                var fontComboBox = (ComboBox)page.FindName("appearanceFontComboBox");
                var tableFontComboBox = (ComboBox)page.FindName("customTableFontComboBox");
                Assert.AreEqual(string.Empty, settings.AppearanceFontFamily);
                Assert.AreEqual(string.Empty, settings.CustomTableFontFamily);
                fontComboBox.SelectedItem = settings.AppearanceFontOptions.Single(option => option.Key == "Arial");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual("Arial", settings.AppearanceFontFamily);
                Assert.AreEqual(string.Empty, settings.CustomTableFontFamily);
                AssertFonts("Arial", "Meiryo UI");
                AssertTableDimensions(14.5d, 31d, 37d);

                tableFontComboBox.SelectedItem = settings.CustomTableFontOptions.Single(option => option.Key == "Times New Roman");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual("Arial", settings.AppearanceFontFamily);
                Assert.AreEqual("Times New Roman", settings.CustomTableFontFamily);
                AssertSettingsSaved(settings.DeferredSettings.FlushAsync(), "表のフォントを保存");
                Assert.AreEqual("Times New Roman", TestSettingsFactory.OpenSettings(settingsPath).CustomTableFontFamily);
                AssertFonts("Arial", "Times New Roman");
                AssertTableDimensions(14.5d, 31d, 37d);

                Button reset = FindDescendants<Button>(page)
                    .Single(button => Equals(button.Content, Resources.Appearance_table_reset_defaults));
                reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual("Arial", settings.AppearanceFontFamily);
                Assert.AreEqual(string.Empty, settings.CustomTableFontFamily);
                Assert.AreEqual("Arial", fontComboBox.SelectedValue);
                Assert.AreEqual(string.Empty, tableFontComboBox.SelectedValue);
                AssertFonts("Arial", "Meiryo UI");
                AssertTableDimensions(Settings.DefaultCustomTableFontSize, Settings.DefaultCustomTableRowHeight, Settings.DefaultCustomTableHeaderHeight);

                ((Button)window.FindName("buttonCancel")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(window.IsVisible);
                AssertSettingsSaved(window.ClosingSettingsSave, "設定閉鎖でフォントと寸法を保存");
                Settings saved = TestSettingsFactory.OpenSettings(settingsPath);
                Assert.AreEqual("Arial", saved.AppearanceFontFamily);
                Assert.AreEqual(string.Empty, saved.CustomTableFontFamily);
                Assert.AreEqual(Settings.DefaultCustomTableFontSize, saved.CustomTableFontSize);
                Assert.AreEqual(Settings.DefaultCustomTableRowHeight, saved.CustomTableRowHeight);
                Assert.AreEqual(Settings.DefaultCustomTableHeaderHeight, saved.CustomTableHeaderHeight);
                AssertFonts("Arial", "Meiryo UI");
                AssertTableDimensions(Settings.DefaultCustomTableFontSize, Settings.DefaultCustomTableRowHeight, Settings.DefaultCustomTableHeaderHeight);
            }
            catch (Exception exception)
            {
                bodyFailure = ExceptionDispatchInfo.Capture(exception);
            }
            finally
            {
                if (window?.IsVisible == true)
                {
                    try
                    {
                        window.CloseForOwnerShutdown();
                    }
                    catch (Exception exception)
                    {
                        cleanupFailure ??= exception;
                    }
                }
                try
                {
                    fontSnapshot.Dispose();
                }
                catch (Exception exception)
                {
                    cleanupFailure ??= exception;
                }
                try
                {
                    Settings.Default.CustomTableFontSize = previousFontSize;
                }
                catch (Exception exception)
                {
                    cleanupFailure ??= exception;
                }
                try
                {
                    Settings.Default.CustomTableRowHeight = previousRowHeight;
                }
                catch (Exception exception)
                {
                    cleanupFailure ??= exception;
                }
                try
                {
                    Settings.Default.CustomTableHeaderHeight = previousHeaderHeight;
                }
                catch (Exception exception)
                {
                    cleanupFailure ??= exception;
                }
                if (mainWindow != null && owner != null)
                {
                    try
                    {
                        ownership?.Dispose();
                    }
                    catch (Exception exception)
                    {
                        cleanupFailure ??= exception;
                    }
                }
                try
                {
                    ownership?.DisposeAfterBodyFailure(bodyFailure?.SourceException ?? cleanupFailure);
                }
                catch (Exception exception)
                {
                    cleanupFailure ??= exception;
                }
            }

            if (bodyFailure != null)
            {
                if (cleanupFailure != null)
                {
                    bodyFailure.SourceException.Data["TestWindowPresentationCleanupFailure"] = cleanupFailure.ToString();
                }

                bodyFailure.Throw();
            }

            if (cleanupFailure != null)
            {
                windowTest.RegisterCleanupFailureForTesting(cleanupFailure);
            }
        });
    }

    /// <summary>実 Playback ページを開くだけでは選択を変えず、radio click は対応 player と詳細だけを表示して非表示の方式の実行ファイル・再生引数の候補 を変更しないことを確認します。</summary>
    [TestMethod]
    public void SettingsWindow_PlaybackPageAttachAndRadioClickPresentOnlySelectedPlayerWithoutChangingHiddenDrafts()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            MainWindowViewModel mainViewModel = MainWindowViewModelTestFactory.Create();
            using SettingsDialogViewModel ownedDialogLifetime = mainViewModel.SettingDialog;
            SettingsDialogViewModel settings = mainViewModel.SettingDialog;
            bool[] ReadFlags() => [settings.UseInternalPlayer, settings.UsePlayerMbmplay, settings.UseCustomPlaybackPlayer,
                settings.UsePlayeruBMplay, settings.UsePlayerBMIIDXView, settings.UsePlayerLR2body];
            string[] ReadPaths() => [settings.MbmplayExecutablePath, settings.CustomPlaybackExecutablePath,
                settings.uBMplayPath, settings.BMIIDXViewPath, settings.LR2RootPath];
            bool[] beforeFlags = ReadFlags();
            string[] beforePaths = ReadPaths();
            string customArguments = settings.CustomPlaybackArguments;
            var window = new SettingsWindow(UndeclaredDialogs.Create())
            {
                DataContext = settings,
                Width = 820,
                Height = 600
            };
            try
            {
                windowTest.ShowAndWaitForContentRendered(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationPlayback");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var page = (PlaybackSettingsPage)SettingsTabs.SelectedPage(window);
                RadioButton[] radios =
                [
                    (RadioButton)page.FindName("radioButtonInternalPlayer"),
                    (RadioButton)page.FindName("radioButtonMbmplay"),
                    (RadioButton)page.FindName("radioButtonCustomPlayback"),
                    (RadioButton)page.FindName("radioButtonPlayuBMplay"),
                    (RadioButton)page.FindName("radioButtonPlayBMIIDXView"),
                    (RadioButton)page.FindName("radioButtonPlayLR2body")
                ];
                CollectionAssert.AreEqual(beforeFlags, ReadFlags());
                Assert.AreEqual(1, radios.Count(radio => radio.IsChecked == true));

                var mbmplayArguments = (TextBox)page.FindName("MbmplayArgumentsEditor");
                var customArgumentsEditor = (TextBox)page.FindName("CustomPlaybackArgumentsEditor");
                SettingsPathPicker[] details = FindDescendants<SettingsPathPicker>(page).ToArray();
                Assert.AreEqual(5, details.Length);
                Assert.AreEqual(beforeFlags[0] ? 0 : 1, details.Count(detail => detail.IsVisible));
                int legacyIndex = beforeFlags[3] ? 4 : 3;
                ClickAndCheck(legacyIndex, legacyIndex == 3 ? nameof(settings.uBMplayPath) : nameof(settings.BMIIDXViewPath));
                Assert.IsFalse(mbmplayArguments.IsVisible);
                Assert.IsFalse(customArgumentsEditor.IsVisible);

                ClickAndCheck(1, nameof(settings.MbmplayExecutablePath));
                Assert.IsTrue(mbmplayArguments.IsVisible);
                Assert.IsFalse(customArgumentsEditor.IsVisible);
                const string pendingArguments = "--pending {filePath}";
                settings.MbmplayArguments = pendingArguments;

                ClickAndCheck(2, nameof(settings.CustomPlaybackExecutablePath));
                Assert.IsFalse(mbmplayArguments.IsVisible);
                Assert.IsTrue(customArgumentsEditor.IsVisible);
                Assert.AreEqual(pendingArguments, settings.MbmplayArguments);
                Assert.AreEqual(customArguments, settings.CustomPlaybackArguments);
                CollectionAssert.AreEqual(beforePaths, ReadPaths());

                void ClickAndCheck(int targetIndex, string propertyName)
                {
                    typeof(RadioButton).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(radios[targetIndex], null);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    int[] checkedIndices = Enumerable.Range(0, radios.Length).Where(index => radios[index].IsChecked == true).ToArray();
                    CollectionAssert.AreEqual(new[] { targetIndex }, checkedIndices);
                    CollectionAssert.AreEqual(Enumerable.Range(0, radios.Length).Select(index => index == targetIndex).ToArray(), ReadFlags());
                    SettingsPathPicker visibleDetail = details.Single(detail => detail.IsVisible);
                    Assert.AreEqual(propertyName, visibleDetail.GetBindingExpression(SettingsPathPicker.PathProperty)?.ParentBinding.Path?.Path);
                }
            }
            finally
            {
                if (window.IsVisible)
                {
                    window.CloseForOwnerShutdown();
                }
                settings.Dispose();
            }
        });
    }

    /// <summary>初表示では未保存候補を確定値へ戻し、表示中に編集した個別 config を同じ LR2 root の picker 選択で標準 config に戻すと、通知と実 TextBox が更新されることを確認します。</summary>
    [TestMethod]
    public void SettingsWindow_GeneralConfigPathBindingUpdatesWhenSameRootRestoresStandardTuple()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string scope = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_SettingsRootReselect_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scope);
            SettingsDialogViewModel? settings = null;
            SettingsWindow? window = null;
            try
            {
                string root = Path.Combine(scope, "root");
                string standardSong = Path.Combine(root, "LR2files", "Database", "song.db");
                string standardConfig = Path.Combine(root, "LR2files", "Config", "config.xml");
                string customConfig = Path.Combine(scope, "custom", "config.xml");
                Directory.CreateDirectory(Path.GetDirectoryName(standardSong)!);
                Directory.CreateDirectory(Path.GetDirectoryName(standardConfig)!);
                Directory.CreateDirectory(Path.GetDirectoryName(customConfig)!);
                File.WriteAllBytes(standardSong, []);
                File.WriteAllText(standardConfig, "<config><system /><jukebox /></config>");
                File.WriteAllText(customConfig, "<config><system /><jukebox /></config>");
                File.WriteAllBytes(Path.Combine(root, "LR2body.exe"), []);
                MainWindowViewModel mainViewModel = MainWindowViewModelTestFactory.Create();
                using SettingsDialogViewModel ownedDialogLifetime = mainViewModel.SettingDialog;
                settings = mainViewModel.SettingDialog;
                string? confirmedConfig = settings.LR2ConfigXmlPath;
                settings.LR2RootPath = root;
                settings.SelectLr2DetailPathAsync(nameof(SettingsDialogViewModel.LR2ConfigXmlPath), customConfig).GetAwaiter().GetResult();
                Assert.AreEqual(customConfig, settings.LR2ConfigXmlPath);
                window = new SettingsWindow(UndeclaredDialogs.Create())
                {
                    DataContext = settings,
                    PlaybackPanel = mainViewModel.PlaybackPanel,
                    Width = 820,
                    Height = 600
                };
                windowTest.ShowAndWaitForContentRendered(window);
                var page = (GeneralSettingsPage)SettingsTabs.SelectedPage(window);
                foreach (Expander details in FindDescendants<Expander>(page).ToArray()) { details.IsExpanded = true; }
                TestUiDispatcherHost.ProcessQueuedPresentation();
                SettingsPathPicker configPathPicker = FindDescendants<SettingsPathPicker>(page).Single(picker =>
                    picker.GetBindingExpression(SettingsPathPicker.PathProperty)?.ParentBinding.Path?.Path == nameof(settings.LR2ConfigXmlPath));
                TextBox configPathTextBox = FindDescendants<TextBox>(configPathPicker).Single();
                Assert.AreEqual(confirmedConfig, settings.LR2ConfigXmlPath, "初表示では最新確定値へ候補を復元します。");
                Assert.AreEqual(confirmedConfig ?? string.Empty, configPathTextBox.Text);
                settings.LR2RootPath = root;
                settings.SelectLr2DetailPathAsync(nameof(SettingsDialogViewModel.LR2ConfigXmlPath), customConfig).GetAwaiter().GetResult();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(customConfig, settings.LR2ConfigXmlPath);
                Assert.AreEqual(customConfig, configPathTextBox.Text);
                bool configPathNotified = false;
                settings.PropertyChanged += (_, args) => configPathNotified |= args.PropertyName == nameof(settings.LR2ConfigXmlPath);

                settings.SetRootFolderPathFromPicker(nameof(settings.LR2RootPath), root);
                TestUiDispatcherHost.ProcessQueuedPresentation();

                Assert.IsTrue(configPathNotified);
                Assert.AreEqual(standardConfig, settings.LR2ConfigXmlPath);
                Assert.AreEqual(standardConfig, configPathTextBox.Text);
            }
            finally
            {
                if (window?.IsVisible == true)
                {
                    window.CloseForOwnerShutdown();
                }
                settings?.Dispose();
                Directory.Delete(scope, recursive: true);
            }
        });
    }

    /// <summary>整理対象の実ページでは見出しが一回となり、囲み削除・見出し非表示後も翻訳済み入力名を保持することを確認します。</summary>
    /// <remarks>既存の具体的な項目名の保証に、単純囲み・一覧・検証欄の移行先を加えます。保存・検証判断は既存の機能別ケースへ分担します。</remarks>
    [TestMethod]
    public void SettingsPages_HeadingsAppearOnceAndEditorsKeepLocalizedAutomationNames()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            MainWindowViewModel mainViewModel = CreateOwnerForPresentationWithoutNativeCapabilityQuery();
            using SettingsDialogViewModel ownedDialogLifetime = mainViewModel.SettingDialog;
            var window = new SettingsWindow(UndeclaredDialogs.Create())
            {
                DataContext = mainViewModel.SettingDialog,
                PlaybackPanel = mainViewModel.PlaybackPanel,
                Width = 820,
                Height = 600
            };
            try
            {
                windowTest.ShowAndWaitForContentRendered(window);
                var navigation = (TabControl)window.FindName("settingsNavigation");
                SettingsPageHost host = SettingsTabs.PageHost(window);
                var assertions = new List<(string Navigation, Func<FrameworkElement, Control> Find, string Name)>
                {
                    ("navigationGeneral", page => FindDescendants<ComboBox>(page).Single(control => control.GetBindingExpression(Selector.SelectedItemProperty)?.ParentBinding.Path?.Path == "Language"), Resources.Language),
                    ("navigationGeneral", page => (ListBox)page.FindName("bmsSearchRootPathListBox"), Resources.Standalone_BMSDirectories),
                    ("navigationAppearance", page => (ComboBox)page.FindName("appearanceThemeComboBox"), Resources.Appearance_theme),
                    ("navigationAppearance", page => (ComboBox)page.FindName("appearanceFontComboBox"), Resources.Appearance_font),
                    ("navigationAppearance", page => (ComboBox)page.FindName("customTableFontComboBox"), Resources.Appearance_table_font),
                    ("navigationAppearance", page => FindDescendants<Slider>(page).Single(control => control.GetBindingExpression(RangeBase.ValueProperty)?.ParentBinding.Path?.Path == "CustomTableFontSize"), Resources.Appearance_table_font_size),
                    ("navigationPlayback", page => FindDescendants<ComboBox>(page).Single(control => control.GetBindingExpression(Selector.SelectedValueProperty)?.ParentBinding.Path?.Path == "LR2bodyResolution"), Resources.Player_LR2_wsize),
                    ("navigationAudio", page => FindDescendants<ComboBox>(page).Single(control => control.GetBindingExpression(Selector.SelectedIndexProperty)?.ParentBinding.Path?.Path == "PlayerDriverIndex"), Resources.Device_setting_driver),
                    ("navigationAudio", page => (Slider)page.FindName("audioVolumeSlider"), Resources.Device_setting_volume),
                    ("navigationInstall", page => FindDescendants<ComboBox>(page).Single(control => control.GetBindingExpression(Selector.SelectedItemProperty)?.ParentBinding.Path?.Path == "BMSInstallDir"), Resources.Install_Dst),
                    ("navigationPlaylist", page => (TextBox)page.FindName("tableListUrlTextBox"), Resources.Playlist_table_uri),
                    ("navigationPlaylist", page => FindDescendants<TextBox>(page).Single(control => control.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path?.Path == "PlaylistMd5UrlMappingTsvUri"), Resources.Playlist_md5_url_mapping_tsv_uri),
                    ("navigationRecording", page => (ComboBox)page.FindName("comboBoxEncoder"), Resources.Record_setting_filetype),
                    ("navigationRecording", page => FindDescendants<TextBox>(page).Single(control => control.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path?.Path == "EncodeFileNameFormat"), Resources.Record_setting_filename),
                    ("navigationRightClick", page => (ListBox)page.FindName("webActionsListBox"), Resources.RightClick_web_actions),
                    ("navigationRightClick", page => (ListBox)page.FindName("programActionsListBox"), Resources.RightClick_program_actions)
                };
                foreach ((string categoryName, Func<FrameworkElement, Control> find, string expectedName) in assertions)
                {
                    navigation.SelectedItem = window.FindName(categoryName);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Control editor = find((FrameworkElement)host.Content);
                    // 新しいページのtemplateと入力名の接続を実体化してからAutomationを観測する。
                    window.UpdateLayout();
                    AutomationPeer peer = editor switch
                    {
                        ComboBox comboBox => new ComboBoxAutomationPeer(comboBox),
                        Slider slider => new SliderAutomationPeer(slider),
                        TextBox textBox => new TextBoxAutomationPeer(textBox),
                        ListBox listBox => new ListBoxAutomationPeer(listBox),
                        _ => throw new AssertFailedException("Unsupported representative editor: " + editor.GetType().Name)
                    };
                    Assert.AreEqual(expectedName, peer.GetName(), categoryName);
                }
                foreach ((string categoryName, string[] headings) in new[]
                {
                    ("navigationGeneral", new[] { Resources.Language, Resources.Standalone_BMSDirectories }),
                    ("navigationPlayerIntegration", new[] { Resources.Score_and_play_history_source, Resources.PlayerNameLr2, Resources.PlaylistLampViewer_source_beatoraja, Resources.PlayerNameBmz }),
                    ("navigationAppearance", new[] { Resources.Appearance_theme, Resources.Appearance_font }),
                    ("navigationAudio", new[] { Resources.Device_setting_volume }),
                    ("navigationInstall", new[] { Resources.Settings_install_destination_section }),
                    ("navigationPlaylist", new[] { Resources.Playlist_table_uri, Resources.Playlist_md5_url_mapping_tsv_uri }),
                    ("navigationRecording", new[] { Resources.Record_setting_filename }),
                    ("navigationRightClick", new[] { Resources.RightClick_web_actions, Resources.RightClick_program_actions })
                })
                {
                    navigation.SelectedItem = window.FindName(categoryName);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    // 再接続したページの配置を確定し、templateの見出しが実表示へ接続した後で可視性を観測する。
                    window.UpdateLayout();
                    foreach (string heading in headings)
                    {
                        SettingsSection section = FindDescendants<SettingsSection>((FrameworkElement)host.Content)
                            .Single(section => Equals(section.Header, heading));
                        Assert.AreEqual(1, FindDescendants<TextBlock>(section).Count(text => text.IsVisible && text.Text == heading), categoryName + ": " + heading);
                    }
                }
            }
            finally
            {
                if (window.IsVisible)
                {
                    window.CloseForOwnerShutdown();
                }
            }
        });
    }

    /// <summary>見出しの表示切替は入力名を保持し、非表示の占有領域だけを除き、説明と警告／エラーを残すことを確認します。</summary>
    /// <remarks>実テンプレートの測定が必要ですがWindowは不要です。Fieldと派生ListEditorを同じ条件で確認し、名前所有の詳細は既存の各ケースへ分担します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SettingsField_HiddenHeaderPreservesMeaningDescriptionAndValidationWithoutEmptySpace(bool listEditor)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            Grid host = CreateSettingsControlHost();
            SettingsField field = listEditor ? new SettingsListEditor() : new SettingsField();
            var editor = new TextBox { Text = "Existing value" };
            field.Header = "Localized input name";
            field.Content = editor;
            field.ValidationMessage = "Validation details";
            field.ValidationStatus = "Warning";
            host.Children.Add(field);
            Layout();
            double visibleHeight = field.DesiredSize.Height;
            Assert.IsTrue(field.IsHeaderVisible);
            Assert.AreEqual(1, FindDescendants<TextBlock>(field).Count(text => text.Visibility == Visibility.Visible && text.Text == field.Header.ToString()));

            field.IsHeaderVisible = false;
            Layout();
            Assert.IsTrue(field.DesiredSize.Height < visibleHeight);
            Assert.AreEqual(0d, editor.TransformToAncestor(field).Transform(new Point()).Y, 0.5);
            Assert.AreEqual("Localized input name", new TextBoxAutomationPeer(editor).GetName());
            Assert.IsFalse(FindDescendants<TextBlock>(field).Any(text => text.Visibility == Visibility.Visible && text.Text == field.Header.ToString()));
            foreach (string status in new[] { "Warning", "Error" })
            {
                field.Description = "Helpful explanation";
                field.ValidationStatus = status;
                Layout();
                Assert.IsTrue(FindDescendants<TextBlock>(field).Any(text => text.Visibility == Visibility.Visible && text.Text == field.Description));
                Assert.AreEqual(status, AutomationProperties.GetItemStatus(field));
                Assert.AreEqual(field.ValidationMessage, AutomationProperties.GetHelpText(field));
                TextBlock validation = FindDescendants<TextBlock>(field).Single(text => text.Text == field.ValidationMessage);
                Assert.AreEqual(Visibility.Visible, validation.Visibility);
                AssertBrushColor(field, status == "Warning" ? "App.WarningTextBrush" : "App.ErrorTextBrush", validation.Foreground);
            }
            field.IsHeaderVisible = true;
            Layout();
            Assert.AreEqual(1, FindDescendants<TextBlock>(field).Count(text => text.Visibility == Visibility.Visible && text.Text == field.Header.ToString()));

            void Layout()
            {
                host.Measure(new Size(500, double.PositiveInfinity));
                host.Arrange(new Rect(0, 0, 500, host.DesiredSize.Height));
                host.UpdateLayout();
                TestUiDispatcherHost.ProcessQueuedPresentation();
            }
        });
    }

    /// <summary>Automation 名を持たない editor は可視／非表示のfield headerを名前に使い、その変更にも追従して古い名前を残さないことを確認します。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void SettingsField_UnnamedEditorFallbackTracksHeaderChanges(bool isHeaderVisible)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            var editor = new ComboBox();
            var field = new SettingsField { IsHeaderVisible = isHeaderVisible, Header = "Initial localized label", Content = editor };
            var peer = new ComboBoxAutomationPeer(editor);

            Assert.AreEqual("Initial localized label", peer.GetName());

            field.Header = "Updated localized label";

            Assert.AreEqual("Updated localized label", peer.GetName());
        });
    }

    /// <summary>editor 側の明示名と binding 名がある場合は field header を変更しても上書きせず、binding も保つことを確認します。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void SettingsField_ExplicitAndBoundEditorNamesAreNotClobbered(bool isHeaderVisible)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            var explicitEditor = new ComboBox();
            AutomationProperties.SetName(explicitEditor, "Explicit localized name");
            var explicitField = new SettingsField { IsHeaderVisible = isHeaderVisible, Header = "Field fallback", Content = explicitEditor };
            var explicitPeer = new ComboBoxAutomationPeer(explicitEditor);

            var boundEditor = new ComboBox();
            BindingOperations.SetBinding(
                boundEditor,
                AutomationProperties.NameProperty,
                new Binding { Source = "Bound localized name" });
            var boundField = new SettingsField { IsHeaderVisible = isHeaderVisible, Header = "Field fallback", Content = boundEditor };
            var boundPeer = new ComboBoxAutomationPeer(boundEditor);

            explicitField.Header = "Changed fallback";
            boundField.Header = "Changed fallback";

            Assert.AreEqual("Explicit localized name", explicitPeer.GetName());
            Assert.AreEqual("Bound localized name", boundPeer.GetName());
            Assert.IsNotNull(BindingOperations.GetBindingExpression(boundEditor, AutomationProperties.NameProperty));
        });
    }

    /// <summary>呼出側が fallback と同じ値を明示名として引き取った後は、header 変更と detach でその明示値を消去しないことを確認します。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void SettingsField_CallerLocalTakeoverMatchingFallbackSurvivesHeaderChangeAndDetach(bool isHeaderVisible)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            var editor = new ComboBox();
            var field = new SettingsField { IsHeaderVisible = isHeaderVisible, Header = "A", Content = editor };
            BindingExpressionBase ownedExpression = BindingOperations.GetBindingExpressionBase(
                editor,
                AutomationProperties.NameProperty);
            Assert.IsNotNull(ownedExpression);
            Assert.AreEqual("A", new ComboBoxAutomationPeer(editor).GetName());

            AutomationProperties.SetName(editor, "A");
            field.Header = "B";
            field.Content = null;

            Assert.AreEqual("A", AutomationProperties.GetName(editor));
            Assert.AreEqual("A", editor.ReadLocalValue(AutomationProperties.NameProperty));
            Assert.IsNull(BindingOperations.GetBindingExpressionBase(editor, AutomationProperties.NameProperty));
        });
    }

    /// <summary>呼出側が同じ表示値の別 binding へ置き換えた後は、header 変更と detach でもその binding を保持することを確認します。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void SettingsField_CallerBindingTakeoverMatchingFallbackSurvivesHeaderChangeAndDetach(bool isHeaderVisible)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            var editor = new ComboBox();
            var field = new SettingsField { IsHeaderVisible = isHeaderVisible, Header = "A", Content = editor };
            BindingExpressionBase ownedExpression = BindingOperations.GetBindingExpressionBase(
                editor,
                AutomationProperties.NameProperty);
            Assert.IsNotNull(ownedExpression);
            Assert.AreEqual("A", new ComboBoxAutomationPeer(editor).GetName());

            BindingExpressionBase callerExpression = BindingOperations.SetBinding(
                editor,
                AutomationProperties.NameProperty,
                new Binding { Source = "A", Mode = BindingMode.OneWay });
            Assert.AreNotSame(ownedExpression, callerExpression);
            Assert.AreSame(
                callerExpression,
                BindingOperations.GetBindingExpressionBase(editor, AutomationProperties.NameProperty));

            field.Header = "B";
            field.Content = null;

            Assert.AreSame(
                callerExpression,
                BindingOperations.GetBindingExpressionBase(editor, AutomationProperties.NameProperty));
            Assert.AreEqual("A", AutomationProperties.GetName(editor));
        });
    }

    /// <summary>fallback と同値の明示名へ変更してすぐ detach しても、field が所有中と誤認して値を消去しないことを確認します。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void SettingsField_CallerLocalTakeoverMatchingFallbackSurvivesImmediateDetach(bool isHeaderVisible)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            var editor = new ComboBox();
            var field = new SettingsField { IsHeaderVisible = isHeaderVisible, Header = "A", Content = editor };
            Assert.IsNotNull(BindingOperations.GetBindingExpressionBase(editor, AutomationProperties.NameProperty));

            AutomationProperties.SetName(editor, "A");
            field.Content = null;

            Assert.AreEqual("A", editor.ReadLocalValue(AutomationProperties.NameProperty));
            Assert.AreEqual("A", AutomationProperties.GetName(editor));
        });
    }

    /// <summary>fallback と同値の呼出側 binding へ変更してすぐ detach しても、その binding と名前を消去しないことを確認します。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void SettingsField_CallerBindingTakeoverMatchingFallbackSurvivesImmediateDetach(bool isHeaderVisible)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            var editor = new ComboBox();
            var field = new SettingsField { IsHeaderVisible = isHeaderVisible, Header = "A", Content = editor };
            BindingExpressionBase ownedExpression = BindingOperations.GetBindingExpressionBase(
                editor,
                AutomationProperties.NameProperty);
            BindingExpressionBase callerExpression = BindingOperations.SetBinding(
                editor,
                AutomationProperties.NameProperty,
                new Binding { Source = "A", Mode = BindingMode.OneWay });
            Assert.AreNotSame(ownedExpression, callerExpression);

            field.Content = null;

            Assert.AreSame(
                callerExpression,
                BindingOperations.GetBindingExpressionBase(editor, AutomationProperties.NameProperty));
            Assert.AreEqual("A", AutomationProperties.GetName(editor));
        });
    }

    /// <summary>DB／config の実 browse は警告確認の承認後だけ picker へ進み、取消では標準 pair を保ち、選択受理では対象だけを個別 path へ更新することを確認します。</summary>
    [TestMethod]
    // 各対象で確認取消・picker 取消・選択成功を同じ実 button から分岐させる。
    [DataRow(nameof(SettingsDialogViewModel.LR2SongDBPath), false, false)]
    [DataRow(nameof(SettingsDialogViewModel.LR2SongDBPath), true, false)]
    [DataRow(nameof(SettingsDialogViewModel.LR2SongDBPath), true, true)]
    [DataRow(nameof(SettingsDialogViewModel.LR2ConfigXmlPath), false, false)]
    [DataRow(nameof(SettingsDialogViewModel.LR2ConfigXmlPath), true, false)]
    [DataRow(nameof(SettingsDialogViewModel.LR2ConfigXmlPath), true, true)]
    public void SettingsWindow_GeneralLr2IndividualPathPickersRequireConfirmationBeforeFileSelection(
        string propertyName,
        bool acceptConfirmation,
        bool acceptFileSelection)
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string scope = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_SettingsLr2IndividualRoute_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scope);
            SettingsWindow? window = null;
            SettingsDialogViewModel? settings = null;
            try
            {
                string root = Path.Combine(scope, "root");
                string standardSong = Path.Combine(root, "LR2files", "Database", "song.db");
                string standardConfig = Path.Combine(root, "LR2files", "Config", "config.xml");
                Directory.CreateDirectory(Path.GetDirectoryName(standardSong)!);
                Directory.CreateDirectory(Path.GetDirectoryName(standardConfig)!);
                File.WriteAllBytes(standardSong, []);
                File.WriteAllText(standardConfig, "<config><system /><jukebox /></config>");
                File.WriteAllBytes(Path.Combine(root, "LR2body.exe"), []);

                string individualPath = propertyName == nameof(SettingsDialogViewModel.LR2SongDBPath)
                    ? Path.Combine(scope, "individual", "songs.db")
                    : Path.Combine(scope, "individual", "config.xmh");
                Directory.CreateDirectory(Path.GetDirectoryName(individualPath)!);
                if (propertyName == nameof(SettingsDialogViewModel.LR2SongDBPath))
                {
                    File.WriteAllBytes(individualPath, []);
                }
                else
                {
                    File.WriteAllText(individualPath, "<config><system /><jukebox /></config>");
                }

                MainWindowViewModel mainViewModel = MainWindowViewModelTestFactory.Create();
                using SettingsDialogViewModel ownedDialogLifetime = mainViewModel.SettingDialog;
                settings = mainViewModel.SettingDialog;
                MainWindowViewModelTestFactory.GetComposition(mainViewModel).SettingsEditSession.Values.LR2RootPath = root;
                MainWindowViewModelTestFactory.GetComposition(mainViewModel).SettingsEditSession.Values.LR2SongDBPath = standardSong;
                MainWindowViewModelTestFactory.GetComposition(mainViewModel).SettingsEditSession.Values.LR2ConfigXmlPath = standardConfig;
                settings.LR2RootPath = root;
                settings.OperationModeLR2DB = true;
                Assert.AreEqual(standardSong, settings.LR2SongDBPath);
                Assert.AreEqual(standardConfig, settings.LR2ConfigXmlPath);

                var dialogs = new RecordingSettingsRouteDialogService
                {
                    ConfirmationResult = UiDialogResult.FromMessageBoxResult(
                        acceptConfirmation ? MessageBoxResult.OK : MessageBoxResult.Cancel),
                    FileResult = acceptFileSelection
                        ? new UiFilePickerResult(UiDialogStatus.Accepted, [individualPath])
                        : new UiFilePickerResult(UiDialogStatus.CancelledByUser)
                };
                window = new SettingsWindow(dialogs)
                {
                    DataContext = settings,
                    Width = 820,
                    Height = 600
                };
                dialogs.ExpectedOwner = window;
                windowTest.ShowAndWaitForContentRendered(window);

                var page = (GeneralSettingsPage)SettingsTabs.SelectedPage(window);
                Expander pathDetails = FindDescendants<Expander>(page).Single(details => details.Content is DependencyObject contents
                    && FindDescendants<SettingsPathPicker>(contents).Any(candidate =>
                        candidate.GetBindingExpression(SettingsPathPicker.PathProperty)?.ParentBinding.Path?.Path == nameof(SettingsDialogViewModel.LR2SongDBPath)));
                Assert.IsFalse(pathDetails.IsExpanded);
                pathDetails.IsExpanded = true;
                window.UpdateLayout();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                SettingsPathPicker[] lr2PathPickers = FindDescendants<SettingsPathPicker>(page)
                    .Where(picker => picker.GetBindingExpression(SettingsPathPicker.PathProperty)?.ParentBinding.Path?.Path
                        is nameof(SettingsDialogViewModel.LR2RootPath)
                            or nameof(SettingsDialogViewModel.LR2SongDBPath)
                            or nameof(SettingsDialogViewModel.LR2ConfigXmlPath))
                    .ToArray();
                Assert.AreEqual(3, lr2PathPickers.Length);

                SettingsPathPicker picker = lr2PathPickers.Single(candidate =>
                    candidate.GetBindingExpression(SettingsPathPicker.PathProperty)?.ParentBinding.Path?.Path == propertyName);
                picker.ApplyTemplate();
                picker.UpdateLayout();
                Assert.IsTrue(picker.IsPathReadOnly);
                Assert.IsTrue(FindDescendants<TextBox>(picker).Single().IsReadOnly);
                Button browseButton = FindDescendants<Button>(picker)
                    .Single(button => Equals(button.Content, picker.BrowseText));
                Assert.IsTrue(browseButton.IsEnabled);

                browseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                TestUiDispatcherHost.ProcessQueuedPresentation();

                Assert.AreEqual(1, dialogs.ConfirmationRequests.Count);
                UiConfirmationRequest confirmation = dialogs.ConfirmationRequests.Single();
                Assert.AreSame(window, confirmation.Owner);
                Assert.AreEqual(Resources.Settings_lr2_individual_path_warning, confirmation.MessageBoxText);
                Assert.AreEqual(Resources.Warning, confirmation.Caption);
                Assert.AreEqual(MessageBoxButton.OKCancel, confirmation.Button);
                Assert.AreEqual(MessageBoxImage.Warning, confirmation.Icon);
                Assert.AreEqual(MessageBoxResult.Cancel, confirmation.DefaultResult);

                if (!acceptConfirmation)
                {
                    Assert.AreEqual(0, dialogs.FileRequests.Count);
                    Assert.AreEqual(standardSong, settings.LR2SongDBPath);
                    Assert.AreEqual(standardConfig, settings.LR2ConfigXmlPath);
                    Assert.AreEqual(Resources.Settings_path_detected_from_lr2_root, settings.Lr2SongDbPathStatusText);
                    Assert.AreEqual(Resources.Settings_path_detected_from_lr2_root, settings.Lr2ConfigPathStatusText);
                    return;
                }

                Assert.AreEqual(1, dialogs.FileRequests.Count);
                UiFilePickerRequest fileRequest = dialogs.FileRequests.Single();
                Assert.AreSame(window, fileRequest.Owner);
                Assert.AreEqual(
                    Path.GetDirectoryName(propertyName == nameof(SettingsDialogViewModel.LR2SongDBPath) ? standardSong : standardConfig),
                    fileRequest.InitialDirectory);
                if (!acceptFileSelection)
                {
                    Assert.AreEqual(standardSong, settings.LR2SongDBPath);
                    Assert.AreEqual(standardConfig, settings.LR2ConfigXmlPath);
                    Assert.AreEqual(Resources.Settings_path_detected_from_lr2_root, settings.Lr2SongDbPathStatusText);
                    Assert.AreEqual(Resources.Settings_path_detected_from_lr2_root, settings.Lr2ConfigPathStatusText);
                    return;
                }

                if (propertyName == nameof(SettingsDialogViewModel.LR2SongDBPath))
                {
                    StringAssert.Contains(fileRequest.Filter, "*.db");
                    Assert.AreEqual(individualPath, settings.LR2SongDBPath);
                    Assert.AreEqual(standardConfig, settings.LR2ConfigXmlPath);
                    Assert.AreEqual(Resources.Settings_path_detected_from_individual_setting, settings.Lr2SongDbPathStatusText);
                    Assert.AreEqual(Resources.Settings_path_detected_from_lr2_root, settings.Lr2ConfigPathStatusText);
                }
                else
                {
                    StringAssert.Contains(fileRequest.Filter, "config.xm?");
                    Assert.AreEqual(standardSong, settings.LR2SongDBPath);
                    Assert.AreEqual(individualPath, settings.LR2ConfigXmlPath);
                    Assert.AreEqual(Resources.Settings_path_detected_from_lr2_root, settings.Lr2SongDbPathStatusText);
                    Assert.AreEqual(Resources.Settings_path_detected_from_individual_setting, settings.Lr2ConfigPathStatusText);
                }
            }
            finally
            {
                if (window?.IsVisible == true)
                {
                    window.CloseForOwnerShutdown();
                }
                settings?.Dispose();
                Directory.Delete(scope, recursive: true);
            }
        });
    }


    /// <summary>個別 path の警告確認を gate で保持しても dispatcher の別処理を進め、取消後は file picker を開始せず実 Task を完了することを確認します。</summary>
    [TestMethod]
    public void SettingsWindow_Lr2IndividualPathRouteAwaitsConfirmationWithoutBlockingDispatcher()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            MainWindowViewModel mainViewModel = MainWindowViewModelTestFactory.Create();
            using SettingsDialogViewModel ownedDialogLifetime = mainViewModel.SettingDialog;
            SettingsDialogViewModel settings = mainViewModel.SettingDialog;
            settings.OperationModeLR2DB = true;
            var confirmation = new TaskCompletionSource<UiDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var dialogs = new RecordingSettingsRouteDialogService();
            dialogs.ConfirmationTasks.Enqueue(confirmation.Task);
            var window = new SettingsWindow(dialogs)
            {
                DataContext = settings,
                Width = 820,
                Height = 600
            };
            dialogs.ExpectedOwner = window;
            SynchronizationContext? previousContext = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(window.Dispatcher));
            Task? route = null;
            try
            {
                windowTest.ShowAndWaitForContentRendered(window);

                route = window.HandleBrowseLr2SongDbPathAsync();

                Assert.IsFalse(route.IsCompleted);
                Assert.AreEqual(1, dialogs.ConfirmationRequests.Count);
                Assert.AreEqual(0, dialogs.FileRequests.Count);

                bool dispatcherWorkCompleted = false;
                DispatcherOperation backgroundWork = window.Dispatcher.BeginInvoke(
                    DispatcherPriority.Background,
                    new Action(() => dispatcherWorkCompleted = true));
                TestUiDispatcherHost.AwaitTaskOnDispatcher(backgroundWork.Task, "settings-pending-background-work");
                Assert.IsTrue(dispatcherWorkCompleted);
                Assert.IsFalse(route.IsCompleted);

                confirmation.SetResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel));
                TestUiDispatcherHost.AwaitTaskOnDispatcher(route, "settings-route-terminal");
                Assert.IsTrue(route.IsCompletedSuccessfully);
                Assert.AreEqual(0, dialogs.FileRequests.Count);
            }
            finally
            {
                confirmation.TrySetResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel));
                if (route != null) { TestUiDispatcherHost.AwaitTaskOnDispatcher(route, "settings-confirmation-finally-route"); }
                SynchronizationContext.SetSynchronizationContext(previousContext);
                if (window.IsVisible)
                {
                    window.CloseForOwnerShutdown();
                }
            }
        });
    }

    /// <summary>確認／picker の表示失敗を一回だけ通知し、通知自体の失敗もログへ分けて dispatcher に未処理例外や再帰通知を出さないことを確認します。</summary>
    [TestMethod]
    // 確認／picker 失敗の両段階で、失敗通知の成立／不成立を比較する。
    [DataRow(false, false, 1)]
    [DataRow(false, true, 2)]
    [DataRow(true, false, 1)]
    [DataRow(true, true, 2)]
    public void SettingsWindow_Lr2IndividualPathDialogFailureIsReportedOnceWithoutUnhandledException(
        bool failFilePicker,
        bool notificationFails,
        int expectedLogCount)
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            LoggingConfiguration? originalConfiguration = LogManager.Configuration;
            var logTarget = new MemoryTarget { Layout = "${message}|${exception:format=message}" };
            var configuration = new LoggingConfiguration();
            configuration.AddRule(LogLevel.Error, LogLevel.Fatal, logTarget);
            LogManager.Configuration = configuration;
            SettingsWindow? window = null;
            try
            {
                MainWindowViewModel mainViewModel = MainWindowViewModelTestFactory.Create();
                using SettingsDialogViewModel ownedDialogLifetime = mainViewModel.SettingDialog;
                SettingsDialogViewModel settings = mainViewModel.SettingDialog;
                settings.OperationModeLR2DB = true;
                var dialogs = new RecordingSettingsRouteDialogService
                {
                    ConfirmationResult = failFilePicker
                        ? UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK)
                        : UiDialogResult.Failed(new InvalidOperationException("confirmation failed")),
                    FileResult = new UiFilePickerResult(
                        UiDialogStatus.Failed,
                        error: new InvalidOperationException("file picker failed")),
                    MessageResult = notificationFails
                        ? UiDialogResult.Failed(new InvalidOperationException("notification failed"))
                        : UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK)
                };
                window = new SettingsWindow(dialogs)
                {
                    DataContext = settings,
                    Width = 820,
                    Height = 600
                };
                dialogs.ExpectedOwner = window;
                windowTest.ShowAndWaitForContentRendered(window);
                var page = (GeneralSettingsPage)SettingsTabs.SelectedPage(window);
                foreach (Expander details in FindDescendants<Expander>(page).ToArray()) { details.IsExpanded = true; }
                TestUiDispatcherHost.ProcessQueuedPresentation();
                SettingsPathPicker picker = FindDescendants<SettingsPathPicker>(page).Single(candidate =>
                    candidate.GetBindingExpression(SettingsPathPicker.PathProperty)?.ParentBinding.Path?.Path
                        == nameof(SettingsDialogViewModel.LR2SongDBPath));
                FindDescendants<Button>(picker)
                    .Single(button => Equals(button.Content, picker.BrowseText))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                TestUiDispatcherHost.ProcessQueuedPresentation();

                LogManager.Flush();
                Assert.AreEqual(1, dialogs.ConfirmationRequests.Count);
                Assert.AreEqual(failFilePicker ? 1 : 0, dialogs.FileRequests.Count);
                Assert.AreEqual(1, dialogs.MessageRequests.Count, "Failure notification must not recurse.");
                UiMessageRequest notification = dialogs.MessageRequests.Single();
                Assert.AreSame(window, notification.Owner);
                Assert.AreEqual(Resources.Msg_error_unexpected, notification.MessageBoxText);
                Assert.IsFalse(
                    notification.MessageBoxText.Contains("LR2 song database picker", StringComparison.Ordinal),
                    "Internal route names must remain in diagnostics instead of leaking into localized UI text.");
                TestUiDispatcherHost.AssertNoUnhandledExceptions("共有Dispatcherの期間");
                Assert.AreEqual(expectedLogCount, logTarget.Logs.Count);
                StringAssert.Contains(logTarget.Logs[0], "LR2 song database picker failed");
                if (notificationFails)
                {
                    StringAssert.Contains(logTarget.Logs[1], "failure notification was not shown");
                }
            }
            finally
            {
                if (window?.IsVisible == true)
                {
                    window.CloseForOwnerShutdown();
                }
                LogManager.Flush();
                LogManager.Configuration = originalConfiguration;
            }
        });
    }

    /// <summary>Show 後の ContentRendered が未配送でも owner Close で設定を detach し、実遅延 callback が来ても再接続や未処理例外を起こさないことを確認します。</summary>
    [TestMethod]
    public void SettingsWindow_OwnerShutdownBeforeContentRenderedCannotReactivateDetachedPresentation()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            MainWindowViewModel mainViewModel = MainWindowViewModelTestFactory.Create();
            using SettingsDialogViewModel ownedDialogLifetime = mainViewModel.SettingDialog;
            SettingsDialogViewModel settings = mainViewModel.SettingDialog;
            var window = new SettingsWindow(UndeclaredDialogs.Create())
            {
                DataContext = settings,
                Width = 820,
                Height = 600
            };
            var contentRendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            EventHandler contentRenderedHandler = (_, _) => contentRendered.TrySetResult();
            window.ContentRendered += contentRenderedHandler;
            try
            {
                windowTest.PrepareForOwnedPresentation(window);
                window.Show();
                Assert.IsFalse(contentRendered.Task.IsCompleted,
                    "Show must return before the queued ContentRendered callback in this lifecycle scenario.");

                window.CloseForOwnerShutdown();
                Assert.AreEqual(SettingsWindowCloseReason.OwnerShutdown, window.CloseReason);
                Assert.IsNull(window.DataContext, "Owner shutdown must detach the shared settings DataContext.");
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(contentRendered.Task,
                    "owner-shutdown-delayed-content-rendered");

                Assert.IsTrue(contentRendered.Task.IsCompletedSuccessfully,
                    "The actual delayed ContentRendered callback must be observed after close.");
                TestUiDispatcherHost.AssertNoUnhandledExceptions(
                    "A delayed ContentRendered callback must not escape through Dispatcher.UnhandledException.");
                Assert.IsNull(window.DataContext);
            }
            finally
            {
                window.ContentRendered -= contentRenderedHandler;
                if (window.IsVisible)
                {
                    window.CloseForOwnerShutdown();
                }
            }
        });
    }

    private string CreateDangerSchemaScope(out Settings values, out string scoreDbPath)
    {
        string scope = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_SettingsDanger_" + Guid.NewGuid().ToString("N"));
        string configPath = Path.Combine(scope, "LR2files", "Config", "config.xml");
        scoreDbPath = Path.Combine(scope, "LR2files", "Database", "Score", "player1.db");
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(scoreDbPath)!);
        File.WriteAllText(configPath, "<config><system/><jukebox/><player><id>player1</id></player></config>");
        using (SQLiteConnectionEx database = databaseScope.OpenProviderConnection(scoreDbPath))
        {
            database.CreateTable<LR2ScoreDB.score>();
            database.CreateTable<LR2ScoreDB.player>();
        }
        new Lr2PlayHistorySchemaService(databaseScope).InstallOrRepair(scoreDbPath, isLr2LinkedProfile: true);
        values = TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = true;
                values.LR2RootPath = scope;
                values.LR2ConfigXmlPath = configPath;
                values.LR2SongDBPath = Path.Combine(scope, "LR2files", "Database", "song.db");
            });
        return scope;
    }

    private static DangerDialogContext CreateDangerDialog(
        Settings values,
        DangerDialogService dialogs,
        DangerSchemaDialogPort schemaDialog,
        DangerApplicationDataStore store)
    {
        MainWindowViewModel owner = MainWindowViewModelTestFactory.Create();
        owner.SettingDialog.Dispose();
        var composition = new ApplicationComposition(
            runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(),
            uiScheduler: new WpfUiScheduler(() => Dispatcher.CurrentDispatcher),
            applicationLifetime: TestApplicationContext.CreateLifetime(),
            cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
            dialogService: UndeclaredDialogs.Create());
        return CreateDangerDialog(
            owner,
            new DangerSettingsEditSession(values, []),
            composition,
            dialogs,
            schemaDialog,
            store);
    }

    private static DangerDialogContext CreateDangerDialog(
        MainWindowViewModel owner,
        DangerSettingsEditSession settingsEditSession,
        ApplicationComposition composition,
        DangerDialogService dialogs,
        DangerSchemaDialogPort schemaDialog,
        DangerApplicationDataStore store,
        IApplicationLifetimePort? applicationLifetime = null,
        DangerWorkspacePort? workspace = null,
        DangerStatePort? statePort = null,
        Action<Exception>? reportFailure = null)
    {
        int reloadCount = 0;
        statePort ??= new DangerStatePort(
            reloadScoresOnly: () =>
            {
                reloadCount++;
                return Task.CompletedTask;
            });
        workspace ??= new DangerWorkspacePort();
        var playHistory = new DangerPlayHistoryPort();
        var settings = new SettingsDialogViewModel(MainWindowViewModelTestFactory.GetComposition(owner).DatabaseScope,
            statePort,
            workspace,
            owner.PlaylistWorkspace,
            playHistory,
            owner.LibraryFolderTree,
            composition,
            owner.PlaybackPanel,
            owner.Lr2SongDbSyncWorkflow,
            settingsEditSession,
            reportApplyFailure: reportFailure,
            schemaDialogs: dialogs,
            schemaWindowDialogs: schemaDialog,
            applicationDataUninstallWorkflow: new ApplicationDataUninstallWorkflowOwner(dialogs, store),
            applicationLifetime: applicationLifetime ?? TestApplicationContext.CreateLifetime(),
            cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
            externalShellGateway: ExternalShellGatewayPolicy.Current,
            applicationPathSnapshot: ApplicationPathPolicy.Current,
            audioDeviceCatalog: new TestAudioDeviceCatalog(),
            audioSettingsGateway: new TestAudioSettingsGateway(),
            audioDeviceTestWorkflow: AudioDeviceTestWorkflowTestFactory.Create(), uiScheduler: BeMusicSeeker.TestSupport.Components.TestUiScheduler.CreateDefault());
        return new DangerDialogContext(
            settings,
            settingsEditSession,
            playHistory,
            () => reloadCount);
    }

    private static void ClickAdvancedDangerButton(SettingsWindow window, string content)
    {
        ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationAdvanced");
        TestUiDispatcherHost.ProcessQueuedPresentation();
        var page = (AdvancedSettingsPage)SettingsTabs.SelectedPage(window);
        Button button = FindDescendants<Button>(page).Single(candidate => Equals(candidate.Content, content));
        Assert.IsTrue(button.IsEnabled, content + " button must be enabled for the test fixture.");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
    }

    private static void SetSchemaPresentationStatus(
        SchemaPresentationStatePort statePort,
        string scoreDbPath,
        Lr2PlayHistorySchemaStatus status)
    {
        var snapshot = Lr2PlayHistorySchemaStatusSnapshot.FromResult(new Lr2PlayHistorySchemaCheckResult
        {
            Status = status,
            ScoreDbPath = scoreDbPath,
            Reason = status == Lr2PlayHistorySchemaStatus.Installed ? Lr2PlayHistorySchemaReason.Installed : Lr2PlayHistorySchemaReason.InstallOrRepairAvailable
        });
        statePort.NotifyLr2PlayHistorySchemaStatusChanged(snapshot);
        Assert.IsNotNull(statePort.LastSettingsDialog);
        Assert.AreEqual(
            status == Lr2PlayHistorySchemaStatus.Repairable,
            statePort.LastSettingsDialog.CanInstallOrRepairLr2PlayHistorySchema);
    }

    private static SchemaPresentationContext CreateSchemaPresentationContext(
        string scope,
        Settings values,
        string scoreDbPath)
    {
        MainWindowViewModel owner = MainWindowViewModelTestFactory.Create();
        var settingsSession = new NoOpSettingsEditSession(values);
        var composition = new ApplicationComposition(
            runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(),
            settingsEditSession: settingsSession,
            uiScheduler: new WpfUiScheduler(() => Dispatcher.CurrentDispatcher),
            applicationLifetime: TestApplicationContext.CreateLifetime(),
            cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
            dialogService: UndeclaredDialogs.Create());
        var statePort = new SchemaPresentationStatePort();
        IUiDialogService schemaDialogs = UndeclaredDialogs.Create();
        var settings = new SettingsDialogViewModel(MainWindowViewModelTestFactory.GetComposition(owner).DatabaseScope,
            statePort,
            owner.PlaylistWorkspace,
            owner.PlaylistWorkspace,
            owner.PlayHistory,
            owner.LibraryFolderTree,
            composition,
            owner.PlaybackPanel,
            owner.Lr2SongDbSyncWorkflow,
            settingsSession, new ApplicationDataUninstallWorkflowOwner(schemaDialogs, new Lr2ApplicationDataUninstallStore(MainWindowViewModelTestFactory.GetComposition(owner).DatabaseScope)), schemaDialogs: schemaDialogs,
            applicationLifetime: TestApplicationContext.CreateLifetime(),
            cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
            externalShellGateway: ExternalShellGatewayPolicy.Current,
            applicationPathSnapshot: ApplicationPathPolicy.Current,
            audioDeviceCatalog: new TestAudioDeviceCatalog(),
            audioSettingsGateway: new TestAudioSettingsGateway(),
            audioDeviceTestWorkflow: AudioDeviceTestWorkflowTestFactory.Create(), uiScheduler: BeMusicSeeker.TestSupport.Components.TestUiScheduler.CreateDefault());
        statePort.LastSettingsDialog = settings;
        return new SchemaPresentationContext(scoreDbPath, owner, settings, statePort);
    }

    private sealed class SchemaPresentationContext
    {
        internal SchemaPresentationContext(
            string scoreDbPath,
            MainWindowViewModel owner,
            SettingsDialogViewModel settings,
            SchemaPresentationStatePort statePort)
        {
            ScoreDbPath = scoreDbPath;
            Owner = owner;
            Settings = settings;
            StatePort = statePort;
        }

        internal string ScoreDbPath { get; }

        internal MainWindowViewModel Owner { get; }

        internal SettingsDialogViewModel Settings { get; }

        internal SchemaPresentationStatePort StatePort { get; }
    }

    private static void AssertSchemaBannerState(SettingsStatusBanner banner, string icon, string status)
    {
        Assert.AreEqual(icon, banner.Icon);
        Assert.AreEqual(status, banner.Status);
        AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(banner);
        Assert.IsNotNull(peer);
        Assert.AreEqual(status, peer.GetItemStatus());
    }

    private static IEnumerable<AutomationPeer> EnumerateAutomationDescendants(AutomationPeer parent)
    {
        foreach (AutomationPeer child in parent.GetChildren() ?? [])
        {
            yield return child;
            foreach (AutomationPeer descendant in EnumerateAutomationDescendants(child))
            {
                yield return descendant;
            }
        }
    }

    /// <summary>compiled schema操作の必須処理後に画面の操作受付が復帰した通知を待ちます。</summary>
    private static void AwaitViewOperationTerminal(SettingsDialogViewModel settings)
    {
        TestUiDispatcherHost.AwaitTaskOnDispatcher(settings.SettingsOperationCompletionTask, "settings-view-operation-terminal");
    }

    private void AssertInstalledSchema(string scoreDbPath, bool expectedInstalled)
    {
        using SQLiteConnectionEx database = databaseScope.OpenProviderConnection(scoreDbPath, SQLiteOpenFlags.ReadOnly | SQLiteOpenFlags.FullMutex);
        int objectCount = database.ExecuteScalar<int>(
            "SELECT COUNT(1) FROM sqlite_master WHERE name LIKE 'bms_lr2_%' OR name LIKE 'idx_bms_lr2_%';");
        Assert.AreEqual(expectedInstalled, objectCount > 0);
    }


    private static string GetAppliedApplicationTheme()
    {
        const string prefix = "/BeMusicSeeker;component/Themes/";
        string[] sources = Application.Current.Resources.MergedDictionaries
            .Select(dictionary => dictionary.Source?.OriginalString)
            .Where(value => AppThemeService.AvailableThemes.Any(theme =>
                string.Equals(value, prefix + theme + ".xaml", StringComparison.OrdinalIgnoreCase)))
            .Select(value => value!)
            .ToArray();
        Assert.AreEqual(1, sources.Length, "登録済みテーマの辞書がちょうど一つ適用されている必要があります。");
        return Path.GetFileNameWithoutExtension(sources[0]);
    }

    /// <summary>LR2 root・導入先・二種の出力先が、欄の理由（既存の検証 message と不備の一覧の理由を統合したもの）と status を compiled ページへ受け取り、項目間の誤配線、既存の検証表示の欠落、検証表示 style の不採用を検出します。</summary>
    /// <remarks>BAML の接続を Window 表示なしで観測します。未設定時の判断条件は下位の設定検証、色・説明・Automation の表示は SettingsValidationPresentation が分担します。</remarks>
    [TestMethod]
    public void SettingsPages_RequiredValidationBindingsUseSharedWarningAndErrorPresentation()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            // LR2設定を解決できる状態で、LR2ディレクトリ・導入先・二種の出力先が未設定です（解決できない間は出力先・導入先の理由を出さないため、
            // ここではBindingだけを前提の抑止から切り離して確かめます）。
            string directory = Path.Combine(CaseWorkspace.RootDirectory, "settings-required-validation-" + Guid.NewGuid().ToString("N"));
            Settings values = SettingsMediaTestFixture.CreateValidCustomFolderSettings(Path.Combine(directory, "lr2"), [],
                TestSettingsFactory.OpenSettings(Path.Combine(directory, "user.config")));
            values.LR2RootPath = string.Empty;
            values.BMSInstallDir = string.Empty;
            values.LR2CustomFolderOutputBaseDir = string.Empty;
            values.LR2CustomFolderOutputBaseDirRootType = string.Empty;
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(values);
            SettingsDialogViewModel settings = owner.SettingDialog;
            UserControl[] pages = [new GeneralSettingsPage(), new InstallSettingsPage(), new PlaylistSettingsPage()];
            try
            {
                foreach (UserControl page in pages)
                {
                    page.DataContext = settings;
                    page.ApplyTemplate();
                    page.Measure(new Size(900, double.PositiveInfinity));
                    page.Arrange(new Rect(0, 0, 900, page.DesiredSize.Height));
                    page.UpdateLayout();
                }
                TestUiDispatcherHost.ProcessQueuedPresentation();

                // 入力プロパティで配送先を特定し、各配送先の公開検証プロパティと実 VM 出力を照合する。
                foreach ((UserControl page, string path, SettingsDeficiencyField field, string message) in new[]
                {
                    (pages[0], nameof(SettingsDialogViewModel.LR2RootPath), SettingsDeficiencyField.Lr2Environment, settings.Lr2RootPathValidationMessage),
                    (pages[2], nameof(SettingsDialogViewModel.LR2CustomFolderOutputDir), SettingsDeficiencyField.NormalOutput, settings.CustomFolderOutputDirValidationMessage),
                    (pages[2], nameof(SettingsDialogViewModel.LR2CustomFolderAsRootOutputDir), SettingsDeficiencyField.RootOutput, settings.CustomFolderRootOutputDirValidationMessage)
                })
                {
                    SettingsPathPicker picker = FindDescendants<SettingsPathPicker>(page).Single(candidate =>
                        candidate.GetBindingExpression(SettingsPathPicker.PathProperty)?.ParentBinding.Path?.Path == path);
                    AssertValidationBinding(picker, SettingsPathPicker.ValidationMessageProperty, nameof(SettingsDialogViewModel.FieldReasons), field, message);
                    AssertValidationBinding(picker, SettingsPathPicker.ValidationStatusProperty, nameof(SettingsDialogViewModel.FieldReasonStatuses), field, null);
                    AssertStyleIsAdopted(picker, typeof(SettingsPathPicker));
                }
                ComboBox installCombo = FindDescendants<ComboBox>(pages[1]).Single(candidate =>
                    candidate.GetBindingExpression(Selector.SelectedItemProperty)?.ParentBinding.Path?.Path == nameof(SettingsDialogViewModel.BMSInstallDir));
                SettingsField installField = FindDescendants<SettingsField>(pages[1]).Single(field =>
                    FindDescendants<ComboBox>(field).Contains(installCombo));
                AssertValidationBinding(installField, SettingsField.ValidationMessageProperty, nameof(SettingsDialogViewModel.FieldReasons), SettingsDeficiencyField.InstallDirectory, settings.BmsInstallDirValidationMessage);
                AssertValidationBinding(installField, SettingsField.ValidationStatusProperty, nameof(SettingsDialogViewModel.FieldReasonStatuses), SettingsDeficiencyField.InstallDirectory, null);
                // 導入先の既存の検証表示と一覧の理由は同じ文言のため、欄の理由では一度だけ表示します。
                Assert.AreEqual(Resources.Error_InstallDirNotSelected, settings.BmsInstallDirValidationMessage);
                Assert.AreEqual(settings.BmsInstallDirValidationMessage, settings.FieldReasons[nameof(SettingsDeficiencyField.InstallDirectory)]);
                AssertStyleIsAdopted(installField, typeof(SettingsField));
                AssertStyleIsAdopted(installCombo, "SettingsValidatedComboBoxStyle");

                void AssertValidationBinding(FrameworkElement control, DependencyProperty property, string keyedProperty, SettingsDeficiencyField field, string? existingMessage)
                {
                    string sourceProperty = keyedProperty + "[" + field + "]";
                    BindingExpression? expression = control.GetBindingExpression(property);
                    Assert.IsNotNull(expression, sourceProperty);
                    Assert.AreEqual(BindingStatus.Active, expression.Status, sourceProperty);
                    Assert.AreEqual(sourceProperty, expression.ParentBinding.Path?.Path);
                    PropertyInfo? outputProperty = typeof(SettingsDialogViewModel).GetProperty(keyedProperty);
                    Assert.IsNotNull(outputProperty, sourceProperty);
                    var keyed = (SettingsKeyedText?)outputProperty.GetValue(settings);
                    Assert.IsNotNull(keyed, sourceProperty);
                    string output = keyed[field.ToString()];
                    Assert.IsFalse(string.IsNullOrWhiteSpace(output), sourceProperty);
                    Assert.AreEqual(output, control.GetValue(property), sourceProperty);
                    if (existingMessage != null)
                    {
                        Assert.IsFalse(string.IsNullOrWhiteSpace(existingMessage), sourceProperty);
                        StringAssert.Contains(output, existingMessage, sourceProperty);
                    }
                }
                static void AssertStyleIsAdopted(FrameworkElement control, object key)
                {
                    var expected = control.TryFindResource(key) as Style;
                    Assert.IsNotNull(expected, key.ToString());
                    bool adopted = false;
                    for (Style? candidate = control.Style; candidate != null; candidate = candidate.BasedOn)
                    {
                        adopted |= ReferenceEquals(candidate, expected);
                    }
                    Assert.IsTrue(adopted, key.ToString());
                }
            }
            finally
            {
                foreach (UserControl page in pages) { page.DataContext = null; }
                settings.Dispose();
                if (Directory.Exists(directory)) { Directory.Delete(directory, recursive: true); }
            }
        });
    }

    /// <summary>警告／エラーを入力した実 picker と editor に本文、Automation 状態／説明、意味 palette が届き、色だけに依存した通知にならないことを確認します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public void SettingsValidationPresentation_ExposesWarningAndErrorWithoutRelyingOnColorAlone()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            Grid host = CreateSettingsControlHost();
            var panel = new StackPanel();
            host.Children.Add(panel);
            var warningPicker = new SettingsPathPicker
            {
                Label = "LR2 directory",
                Path = string.Empty,
                ValidationMessage = "Configure the LR2 directory.",
                ValidationStatus = "Warning"
            };
            var errorPicker = new SettingsPathPicker
            {
                Label = "Playlist output",
                Path = string.Empty,
                ValidationMessage = "Select an output directory.",
                ValidationStatus = "Error"
            };
            var errorField = new SettingsField
            {
                Header = "Install destination",
                ValidationMessage = "Select an install destination.",
                ValidationStatus = "Error"
            };
            var errorEditor = new ComboBox
            {
                Style = (Style)host.FindResource("SettingsValidatedComboBoxStyle")
            };
            errorField.Content = errorEditor;
            panel.Children.Add(warningPicker);
            panel.Children.Add(errorPicker);
            panel.Children.Add(errorField);
            var window = new Window { Content = host, Width = 640, Height = 320 };
            try
            {
                windowTest.ShowAndWaitForContentRendered(window);
                window.UpdateLayout();

                TextBox warningEditor = FindDescendants<TextBox>(warningPicker).Single();
                Assert.AreEqual("Warning", AutomationProperties.GetItemStatus(warningEditor));
                Assert.AreEqual(warningPicker.ValidationMessage, AutomationProperties.GetHelpText(warningEditor));
                Assert.AreEqual("Warning", AutomationProperties.GetItemStatus(warningPicker));
                Assert.AreEqual(warningPicker.ValidationMessage, AutomationProperties.GetHelpText(warningPicker));
                AssertBrushColor(warningPicker, "App.WarningTextBrush", warningEditor.BorderBrush);
                Assert.IsTrue(FindDescendants<TextBlock>(warningPicker).Any(text =>
                    text.Text == warningPicker.ValidationMessage && text.Visibility == Visibility.Visible));

                TextBox errorPathEditor = FindDescendants<TextBox>(errorPicker).Single();
                Assert.AreEqual("Error", AutomationProperties.GetItemStatus(errorPathEditor));
                Assert.AreEqual(errorPicker.ValidationMessage, AutomationProperties.GetHelpText(errorPathEditor));
                AssertBrushColor(errorPicker, "App.ErrorTextBrush", errorPathEditor.BorderBrush);
                Assert.IsTrue(FindDescendants<TextBlock>(errorPicker).Any(text =>
                    text.Text == errorPicker.ValidationMessage && text.Visibility == Visibility.Visible));

                Assert.AreEqual("Error", AutomationProperties.GetItemStatus(errorField));
                Assert.AreEqual(errorField.ValidationMessage, AutomationProperties.GetHelpText(errorField));
                Assert.AreEqual("Error", AutomationProperties.GetItemStatus(errorEditor));
                Assert.AreEqual(errorField.ValidationMessage, AutomationProperties.GetHelpText(errorEditor));
                AssertBrushColor(errorField, "App.ErrorTextBrush", errorEditor.BorderBrush);
                Assert.IsTrue(FindDescendants<TextBlock>(errorField).Any(text =>
                    text.Text == errorField.ValidationMessage && text.Visibility == Visibility.Visible));
            }
            finally
            {
                if (window.IsVisible)
                {
                    window.Close();
                }
            }
        });
    }

    /// <summary>実 Window を最小幅で表示して全 navigation を巡り、page と editor の表示領域が viewport から横にはみ出さないことを確認します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public void SettingsWindow_AllPagesFitActualMinimumWidthViewport()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            MainWindowViewModel owner = CreateOwnerForPresentationWithoutNativeCapabilityQuery();
            using SettingsDialogViewModel ownedDialogLifetime = owner.SettingDialog;
            var window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = owner.SettingDialog };
            window.Width = window.MinWidth;
            try
            {
                windowTest.ShowAndWaitForContentRendered(window);
                TabControl navigation = SettingsTabs.Navigation(window);
                ScrollViewer scroller = SettingsTabs.Body(window);
                SettingsPageHost content = SettingsTabs.PageHost(window);

                for (int categoryIndex = 0; categoryIndex < navigation.Items.Count; categoryIndex++)
                {
                    navigation.SelectedIndex = categoryIndex;
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    window.UpdateLayout();

                    var page = (FrameworkElement)content.Content;
                    ContentPresenter pageHost = SettingsTabs.FindVisualAncestor<ContentPresenter>(page)
                        ?? throw new AssertFailedException("ページの表示領域がありません。");
                    string pageName = page.GetType().Name;
                    Assert.IsTrue(scroller.ViewportWidth > 0, pageName);
                    Assert.IsTrue(scroller.ExtentWidth <= scroller.ViewportWidth + 0.5,
                        $"{pageName} produced horizontal extent {scroller.ExtentWidth} in viewport {scroller.ViewportWidth}.");
                    Assert.AreEqual(0d, scroller.ScrollableWidth, 0.5, pageName);
                    Assert.IsTrue(pageHost.ActualWidth <= scroller.ViewportWidth + 0.5, pageName);
                    Assert.IsTrue(page.ActualWidth <= pageHost.ActualWidth + 0.5, pageName);

                    IEnumerable<FrameworkElement> widthOwners = FindDescendants<FrameworkElement>(page)
                        .Where(element => element != page
                            && element.IsDescendantOf(page)
                            && (element is Grid
                                or SettingsSection
                                or SettingsField
                                or SettingsOptionRow
                                or SettingsCheckBoxOption
                                or SettingsPathPicker
                                or SettingsListEditor
                                or TextBox
                                or ComboBox
                                or ListBox
                                or Slider));
                    foreach (FrameworkElement element in widthOwners)
                    {
                        Rect bounds = element.TransformToAncestor(page)
                            .TransformBounds(new Rect(new Point(), element.RenderSize));
                        Assert.IsTrue(bounds.Left >= -0.5 && bounds.Right <= page.ActualWidth + 0.5,
                            $"{pageName}.{element.GetType().Name} bounds {bounds} exceed page width {page.ActualWidth}.");
                    }
                }
            }
            finally
            {
                if (window.IsVisible)
                {
                    window.CloseForOwnerShutdown();
                }
            }
        });
    }

    /// <summary>実 path editor と browse ボタンへラベルを渡し、実 Audio banner の glyph と live 通知が入力内容を表示することを確認します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public void RedesignedSettingsPages_UseAccessibleReusablePresentationContracts()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            MainWindowViewModel owner = CreateOwnerForPresentationWithoutNativeCapabilityQuery();
            using SettingsDialogViewModel ownedDialogLifetime = owner.SettingDialog;
            var window = new SettingsWindow(UndeclaredDialogs.Create())
            {
                DataContext = owner.SettingDialog,
                PlaybackPanel = owner.PlaybackPanel,
                PlaylistWorkspace = owner.PlaylistWorkspace,
                Width = 820,
                Height = 760
            };
            try
            {
                windowTest.ShowAndWaitForContentRendered(window);
                var navigation = (TabControl)window.FindName("settingsNavigation");
                SettingsPageHost pageHost = SettingsTabs.PageHost(window);

                navigation.SelectedItem = window.FindName("navigationPlayerIntegration");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var playerPage = (PlayerIntegrationSettingsPage)pageHost.Content;
                SettingsPathPicker pathPicker = FindDescendants<SettingsPathPicker>(playerPage).Single();
                TextBox pathEditor = FindDescendants<TextBox>(pathPicker).Single();
                Button browseButton = FindDescendants<Button>(pathPicker)
                    .Single(button => Equals(button.Content, pathPicker.BrowseText));
                Assert.AreEqual(pathPicker.Label, AutomationProperties.GetName(pathEditor));
                Assert.AreEqual(pathPicker.BrowseText, AutomationProperties.GetName(browseButton));

                navigation.SelectedItem = navigation.Items.OfType<TabItem>().Single(item => item.Name == "navigationAudio");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var audioPage = (FrameworkElement)pageHost.Content;
                SettingsStatusBanner statusBanner = FindDescendants<SettingsStatusBanner>(audioPage).First();
                statusBanner.Icon = "!";
                statusBanner.Content = "Rendered status message";
                window.UpdateLayout();
                SettingsStatusIcon statusIcon = FindDescendants<SettingsStatusIcon>(statusBanner).Single();
                Assert.AreEqual(statusBanner.Icon, statusIcon.Text);
                Assert.AreEqual(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(statusBanner));
            }
            finally
            {
                if (window.IsVisible)
                {
                    window.CloseForOwnerShutdown();
                }
            }
        });
    }


    /// <summary>実確定ボタンからの通常保存で、実Close・modal復帰と同じMainWindowからの再表示後も同じFolder Task・制限・親L/Pを保持し、Shell終了が実終端を待ちます。</summary>
    [TestMethod]
    public void MainWindow_NormalSettingsCloseEndsModalBeforeActualFileDiffTerminates()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string root = Path.Combine(CaseWorkspace.RootDirectory, "BmsSavedSettings-" + Guid.NewGuid().ToString("N"));
            // 登録済みのルートの配下に追加候補を置くと追加が拒否されるため、登録ルートと追加候補は兄弟の位置に置きます。
            string library = Path.Combine(root, "library");
            string added = Path.Combine(root, "added");
            Directory.CreateDirectory(library);
            Directory.CreateDirectory(added);
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var events = new List<string>();
            var failures = new List<Exception>();
            var lifetime = new DangerApplicationLifetime(events, firstStartup: false);
            Settings values = TestSettingsFactory.CreateIsolatedSettings(value =>
            {
                value.OperationModeLR2DB = false;
                value.BMSRootPath = library; value.StandaloneBmsRootPaths = library; value.BMSInstallDir = library;
                value.TableListURL = UnreachableHttpEndpoint.TableListUrl;
                value.EnablePlaylistUrlCompletion = false; value.ScanBmsFilesOnStartup = false; value.SkipInitPlaylistLoad = true;
                value.ScoreSource = ActiveScoreSource.Lr2; value.EnableBeatorajaBmtOutput = false; value.UseExternalPanelImage = false;
                value.UsePlayeruBMplay = false; value.UsePlayerLR2body = false; value.UsePlayerBMIIDXView = false;
                value.IsLR2BackupEnabled = false;
            });
            var scanner = new SettingsChartFileScanner(CapturedChartFileScanner.FromFixture([], new Dictionary<string, IEnumerable<string>>(), []));
            var composition = new ApplicationComposition(settingsEditSession: new DangerSettingsEditSession(values, events),
                reportSettingsApplyFailure: failures.Add, uiScheduler: new WpfUiScheduler(() => Dispatcher.CurrentDispatcher),
                applicationLifetime: lifetime, cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(ApplicationPathSnapshot.FromExecutablePath(Path.Combine(root, "BeMusicSeeker.exe"))),
                chartFileScanner: scanner, rootFileEnumerator: new FastRootFileEnumerator(),
                dialogService: CreatePreparedSettingsCoordinator(windowTest));
            MainWindowViewModel owner = composition.CreateMainWindowViewModelForTest();
            owner.StartupUpdateWorkflow.NotifyClosing();
            var ownership = new MainWindowTestLifetime(owner, lifetime.ShutdownRequested.Task);
            Window? previousMain = Application.Current.MainWindow;
            MainWindow? main = null;
            SettingsWindow? settings = null;
            Task? apply = null;
            int settingsPresentationCount = 0;
            bool closed = false;
            var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ExceptionDispatchInfo? failure = null;
            try
            {
                TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.ShellActivationWorkflow.ActivateRenderedShell(() => { }, _ => { }, () => false), "normal-settings-shell-initialization");
                Assert.IsTrue(owner.IsInitializationCompleted);
                string chart = Path.Combine(added, "normal.bms");
                File.WriteAllText(chart, "#PLAYER 1\n#TITLE Modal Folder\n#BPM 120\n#00111:01\n");
                var next = CapturedChartFileScanner.FromFixture([chart], new Dictionary<string, IEnumerable<string>> { [added] = [] }, [library]);
                next.ScanObserved = () => { entered.TrySetResult(); release.Wait(); };
                scanner.Current = next;
                main = ownership.CreateWindow(() => new MainWindow(owner, window =>
                {
                    settings = window;
                    settingsPresentationCount++;
                    windowTest.PrepareForOwnedPresentation(window);
                    window.Closed += (_, _) => closed = true;
                    window.ContentRendered += async (_, _) =>
                    {
                        try
                        {
                            if (apply != null)
                            {
                                Assert.AreSame(apply, owner.SettingDialog.SettingsOperationCompletionTask);
                                Assert.IsFalse(apply.IsCompleted);
                                Assert.IsFalse(owner.SettingDialog.IsEditCompletionEnabled);
                                Button confirm = FindDescendants<Button>(window).Single(button => Equals(button.Tag, "confirm:bms"));
                                Assert.IsFalse(confirm.IsEnabled);
                                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationRecording");
                                TestUiDispatcherHost.ProcessQueuedPresentation();
                                float quality = owner.SettingDialog.EncoderQuality == 0.5f ? 0.6f : 0.5f;
                                owner.SettingDialog.EncoderQuality = quality;
                                Assert.AreEqual(quality, values.EncoderQuality);
                                Assert.AreSame(apply, owner.SettingDialog.SettingsOperationCompletionTask);
                                window.Close();
                                return;
                            }
                            await owner.SettingDialog.AddBmsSearchRootPathsAsync([added]);
                            FindDescendants<Button>(window).Single(button => Equals(button.Tag, "confirm:bms"))
                                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            apply = owner.SettingDialog.SettingsOperationCompletionTask;
                            await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, apply, "same-settings-scan");
                            Assert.IsFalse(closed);
                            Assert.IsTrue(window.IsVisible);
                            Assert.AreSame(owner.SettingDialog, window.DataContext);
                            Assert.IsFalse(apply.IsCompleted);
                            Assert.IsTrue(composition.OperationAdmission.IsActive);
                            Assert.IsTrue(composition.PlaylistOperationAdmission.IsActive);
                            bool ordinary = !owner.SettingDialog.ShowRecommUpdatedMsg;
                            owner.SettingDialog.ShowRecommUpdatedMsg = ordinary;
                            Assert.AreEqual(ordinary, values.ShowRecommUpdatedMsg);
                            window.Close();
                            // モーダルの復帰を先に観測し、実Folder Taskの入力gateをここでは解放しません。
                        }
                        catch (Exception exception) { failure = ExceptionDispatchInfo.Capture(exception); window.CloseForOwnerShutdown(); }
                        finally { observed.TrySetResult(); }
                    };
                }));
                Application.Current.MainWindow = main;
                windowTest.PrepareForOwnedPresentation(main);
                main.Show(); main.UpdateLayout();
                if (owner.ProgressHub.IsStartupBackgroundInitializationActive)
                {
                    // 手動Applyのfixture準備として起動後続を回収し、設定受付の解放を別操作のL取得と混同しない。
                    var terminal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    PropertyChangedEventHandler finished = (_, args) =>
                    {
                        if (args.PropertyName == nameof(OperationProgressHubViewModel.IsStartupBackgroundInitializationActive)
                            && !owner.ProgressHub.IsStartupBackgroundInitializationActive) { terminal.TrySetResult(); }
                    };
                    owner.ProgressHub.PropertyChanged += finished;
                    try
                    {
                        if (owner.ProgressHub.IsStartupBackgroundInitializationActive)
                        {
                            TestUiDispatcherHost.AwaitTaskOnDispatcher(terminal.Task, "normal-settings-startup-followup-terminal-before-apply");
                        }
                    }
                    finally { owner.ProgressHub.PropertyChanged -= finished; }
                }
                Visibility previousOverlay = main.PlaybackOverlayVisibility;
                owner.SettingDialog.OpenCommand.Execute();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(observed.Task, "same-settings-operation-and-close");
                failure?.Throw();
                Assert.IsTrue(closed);
                Assert.IsNotNull(settings);
                Assert.IsNull(settings.DataContext);
                Assert.IsFalse(settings.IsVisible);
                Assert.AreEqual(previousOverlay, main.PlaybackOverlayVisibility);
                Assert.IsNotNull(apply);
                Assert.IsFalse(apply.IsCompleted, "通常Closeとmodal復帰は受理済み実Taskの終端ではありません。");
                Assert.IsTrue(composition.OperationAdmission.IsActive);
                Assert.IsTrue(composition.PlaylistOperationAdmission.IsActive);
                owner.SettingDialog.OpenCommand.Execute();
                failure?.Throw();
                Assert.AreEqual(2, settingsPresentationCount, "同じMainWindowが処理中にも新しい設定Windowを表示します。");
                Assert.IsNotNull(settings);
                Assert.IsNull(settings.DataContext);
                Assert.IsFalse(apply.IsCompleted);
                main.Close();
                Assert.IsFalse(lifetime.ShutdownRequested.Task.IsCompleted, "閉じた設定Windowへの参照を失ってもShellは同じTaskをjoinします。");
                release.Set();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(apply, "normal-settings-file-diff-terminal");
                TestUiDispatcherHost.AwaitTaskOnDispatcher(lifetime.ShutdownRequested.Task, "normal-settings-shell-terminal");
                Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
                Assert.IsFalse(composition.OperationAdmission.IsActive);
                Assert.IsFalse(composition.PlaylistOperationAdmission.IsActive);
            }
            catch (Exception exception) { failure = ExceptionDispatchInfo.Capture(exception); }
            finally
            {
                release.Set();
                try
                {
                    if (settings?.IsVisible == true) { settings.CloseForOwnerShutdown(); }
                    try { if (apply != null) { TestUiDispatcherHost.AwaitTaskOnDispatcher(apply, "normal-settings-accepted-cleanup"); } }
                    finally { ownership.DisposeAfterBodyFailure(failure?.SourceException); }
                }
                finally { Application.Current.MainWindow = previousMain; Directory.Delete(root, recursive: true); }
            }
            failure?.Throw();
        });
    }

    /// <summary>設定を二回開くと標準 coordinator が同じ owner／設定を fresh modal に接続し、閉じるたび main の再生 overlay を元に戻すことを確認します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public void MainWindow_PresentsFreshOwnedModalThroughCoordinator()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            var startupEvents = new List<string>();
            var startupLifetime = new DangerApplicationLifetime(startupEvents, firstStartup: true);
            Settings startupSettings = TestSettingsFactory.CreateIsolatedSettings();
            var startupSettingsSession = new DangerSettingsEditSession(startupSettings, startupEvents);
            var composition = new ApplicationComposition(
                runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(),
                settingsEditSession: startupSettingsSession,
                uiScheduler: new WpfUiScheduler(() => Dispatcher.CurrentDispatcher),
                applicationLifetime: startupLifetime,
                cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                dialogService: CreatePreparedSettingsCoordinator(windowTest));
            MainWindowViewModel viewModel = composition.CreateMainWindowViewModelForTest();
            var ownership = new MainWindowTestLifetime(viewModel, startupLifetime.ShutdownRequested.Task);
            MainWindow? owner = null;
            var settingsWindows = new List<SettingsWindow>();
            Exception? interactionFailure = null;
            bool settingsPresented = false;
            ExceptionDispatchInfo? bodyFailure = null;
            Exception? cleanupFailure = null;

            void QueueSettingsPresentationAndClose()
            {
                owner!.Dispatcher.BeginInvoke(
                    DispatcherPriority.Loaded,
                    (Action)(() =>
                    {
                        SettingsWindow? settingsWindow = settingsWindows.LastOrDefault();
                        try
                        {
                            Assert.IsNotNull(settingsWindow, "The settings window factory did not create a window before the modal dispatcher turn.");
                            Assert.IsTrue(settingsWindow!.IsVisible);
                            Assert.AreSame(owner, settingsWindow!.Owner);
                            Assert.AreSame(viewModel.SettingDialog, settingsWindow!.DataContext);
                            Assert.AreSame(viewModel.PlaybackPanel, settingsWindow!.PlaybackPanel);
                            Assert.AreSame(viewModel.PlaylistWorkspace, settingsWindow!.PlaylistWorkspace);
                            Assert.AreEqual(Visibility.Visible, owner!.PlaybackOverlayVisibility);
                            settingsPresented = true;
                        }
                        catch (Exception exception)
                        {
                            interactionFailure = exception;
                        }
                        finally
                        {
                            if (settingsWindow?.IsVisible == true)
                            {
                                settingsWindow.CloseFromPresentation();
                            }
                        }
                    }));
            }

            try
            {
                owner = ownership.CreateWindow(() => new MainWindow(
                    viewModel,
                    settingsWindow =>
                    {
                        settingsWindows.Add(settingsWindow);
                        windowTest.PrepareForOwnedPresentation(settingsWindow);
                    }));
                // main は保存位置を SourceInitialized で復元する。modal の owner と実終了経路を寿命所有者で回収する。
                windowTest.PrepareForOwnedPresentation(owner!);
                owner!.Show();
                owner!.UpdateLayout();
                Visibility previousOverlayVisibility = owner!.PlaybackOverlayVisibility;

                QueueSettingsPresentationAndClose();
                viewModel.SettingDialog.OpenCommand.Execute();
                if (interactionFailure != null)
                {
                    throw new AssertFailedException("The first composed settings modal interaction failed.", interactionFailure);
                }
                Assert.IsTrue(settingsPresented);
                Assert.AreEqual(previousOverlayVisibility, owner!.PlaybackOverlayVisibility);

                settingsPresented = false;
                QueueSettingsPresentationAndClose();
                viewModel.SettingDialog.OpenCommand.Execute();
                if (interactionFailure != null)
                {
                    throw new AssertFailedException("The second composed settings modal interaction failed.", interactionFailure);
                }
                Assert.IsTrue(settingsPresented);
                Assert.AreEqual(previousOverlayVisibility, owner!.PlaybackOverlayVisibility);
                Assert.AreEqual(2, settingsWindows.Count);
                Assert.AreNotSame(settingsWindows[0], settingsWindows[1]);
                Assert.IsTrue(settingsWindows.All(window => window.CloseReason == SettingsWindowCloseReason.Presentation));
            }
            catch (Exception exception)
            {
                bodyFailure = ExceptionDispatchInfo.Capture(exception);
            }
            finally
            {
                try
                {
                    foreach (SettingsWindow settingsWindow in settingsWindows.Where(window => window.IsVisible))
                    {
                        settingsWindow.CloseFromPresentation();
                    }

                    if (owner != null)
                    {
                        ownership?.Dispose();
                    }
                }
                catch (Exception exception)
                {
                    cleanupFailure ??= exception;
                }
                finally
                {
                    try
                    {
                        ownership?.DisposeAfterBodyFailure(bodyFailure?.SourceException ?? cleanupFailure);
                    }
                    catch (Exception exception)
                    {
                        cleanupFailure ??= exception;
                    }
                }
            }

            if (bodyFailure != null)
            {
                if (cleanupFailure != null)
                {
                    bodyFailure.SourceException.Data["TestWindowPresentationCleanupFailure"] = cleanupFailure.ToString();
                }

                bodyFailure.Throw();
            }

            if (cleanupFailure != null)
            {
                windowTest.RegisterCleanupFailureForTesting(cleanupFailure);
            }
        });
    }

    /// <summary>
    /// 設定 Window 生成 hook が失敗しても overlay を元へ戻し、次の明示要求を別 modal で表示・終了できることを確認します。
    /// 表示の失敗は、UI スレッドの即時の経路でも OpenCommand から同期では出さず、元の例外を内部に持つ失敗として Dispatcher の未処理例外へ一度だけ出します。
    /// 失敗をログだけへ格下げする誤りと、同期の例外へ戻す誤りを検出します。
    /// </summary>
    [TestMethod]
    [DoNotParallelize]
    public void MainWindow_SettingsPresentationFailureRestoresPlaybackOverlayVisibility()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            var startupEvents = new List<string>();
            var startupLifetime = new DangerApplicationLifetime(startupEvents, firstStartup: true);
            var startupSettingsSession = new DangerSettingsEditSession(TestSettingsFactory.CreateIsolatedSettings(), startupEvents);
            var composition = new ApplicationComposition(
                runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(),
                settingsEditSession: startupSettingsSession,
                uiScheduler: new WpfUiScheduler(() => Dispatcher.CurrentDispatcher),
                applicationLifetime: startupLifetime,
                cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                dialogService: CreatePreparedSettingsCoordinator(windowTest));
            MainWindowViewModel viewModel = composition.CreateMainWindowViewModelForTest();
            var ownership = new MainWindowTestLifetime(viewModel, startupLifetime.ShutdownRequested.Task);
            MainWindow? owner = null;
            SettingsWindow? createdSettingsWindow = null;
            SettingsWindow? presentedSettingsWindow = null;
            Exception? interactionFailure = null;
            bool secondPresentationObserved = false;
            int settingsWindowCreationCount = 0;
            var sentinel = new InvalidOperationException("settings presentation sentinel");
            ExceptionDispatchInfo? bodyFailure = null;
            Exception? cleanupFailure = null;

            try
            {
                owner = ownership.CreateWindow(() => new MainWindow(
                    viewModel,
                    settingsWindow =>
                    {
                        settingsWindowCreationCount++;
                        if (settingsWindowCreationCount == 1)
                        {
                            createdSettingsWindow = settingsWindow;
                            throw sentinel;
                        }

                        presentedSettingsWindow = settingsWindow;
                        windowTest.PrepareForOwnedPresentation(settingsWindow);
                        owner!.Dispatcher.BeginInvoke(
                            DispatcherPriority.Loaded,
                            (Action)(() =>
                            {
                                try
                                {
                                    Assert.IsTrue(settingsWindow.IsVisible);
                                    Assert.AreSame(owner, settingsWindow.Owner);
                                    Assert.AreSame(viewModel.SettingDialog, settingsWindow.DataContext);
                                    Assert.AreEqual(Visibility.Visible, owner!.PlaybackOverlayVisibility);
                                    secondPresentationObserved = true;
                                }
                                catch (Exception exception)
                                {
                                    interactionFailure = exception;
                                }
                                finally
                                {
                                    if (settingsWindow.IsVisible)
                                    {
                                        settingsWindow.CloseFromPresentation();
                                    }
                                }
                            }));
                    }));
                windowTest.PrepareForOwnedPresentation(owner!);
                owner!.Show();
                owner!.UpdateLayout();
                Visibility previousOverlayVisibility = owner!.PlaybackOverlayVisibility;

                viewModel.SettingDialog.OpenCommand.Execute();
                InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(
                    () => TestUiDispatcherHost.ProcessQueuedBackground());

                StringAssert.Contains(failure.Message, "Settings window failed: Failed");
                Assert.AreSame(sentinel, failure.InnerException);
                Assert.AreEqual(0, TestUiDispatcherHost.TakeUnhandledExceptions().Count, "未処理例外は一度だけ出る。");
                Assert.AreEqual(previousOverlayVisibility, owner!.PlaybackOverlayVisibility);
                Assert.IsNotNull(createdSettingsWindow);
                Assert.IsFalse(createdSettingsWindow!.IsVisible);

                viewModel.SettingDialog.OpenCommand.Execute();
                if (interactionFailure != null)
                {
                    throw new AssertFailedException("The settings modal did not recover after its first factory failure.", interactionFailure);
                }

                Assert.IsTrue(secondPresentationObserved);
                Assert.IsNotNull(presentedSettingsWindow);
                Assert.AreNotSame(createdSettingsWindow, presentedSettingsWindow);
                Assert.AreEqual(SettingsWindowCloseReason.Presentation, presentedSettingsWindow!.CloseReason);
                Assert.IsNull(presentedSettingsWindow!.DataContext);
                Assert.AreEqual(previousOverlayVisibility, owner!.PlaybackOverlayVisibility);
            }
            catch (Exception exception)
            {
                bodyFailure = ExceptionDispatchInfo.Capture(exception);
            }
            finally
            {
                try
                {
                    if (createdSettingsWindow?.IsVisible == true)
                    {
                        createdSettingsWindow.CloseFromPresentation();
                    }

                    if (owner != null)
                    {
                        ownership?.Dispose();
                    }
                }
                catch (Exception exception)
                {
                    cleanupFailure ??= exception;
                }
                finally
                {
                    try
                    {
                        ownership?.DisposeAfterBodyFailure(bodyFailure?.SourceException ?? cleanupFailure);
                    }
                    catch (Exception exception)
                    {
                        cleanupFailure ??= exception;
                    }
                }
            }

            if (bodyFailure != null)
            {
                if (cleanupFailure != null)
                {
                    bodyFailure.SourceException.Data["TestWindowPresentationCleanupFailure"] = cleanupFailure.ToString();
                }

                bodyFailure.Throw();
            }

            if (cleanupFailure != null)
            {
                windowTest.RegisterCleanupFailureForTesting(cleanupFailure);
            }
        });
    }

    /// <summary>
    /// 設定画面の表示が未完了の Task を返しても、OpenCommand は UI スレッドを同期で待たずに戻り、表示中は重ね合わせを保つ。
    /// 後片付け（設定画面の参照の解除と重ね合わせの復元）は表示の終端の後にだけ行い、その後の要求は新しく表示を始める。
    /// 表示の Task を同期で待つ誤り（ホストが止まり、検証全体の制限時間で検出される）と、終端より前に後片付けを済ませる誤りを検出する。
    /// UI スレッドの呼出しなので、同期の待ちは並行の観測では検出できない。
    /// </summary>
    [TestMethod]
    [DoNotParallelize]
    public void MainWindow_SettingsPresentationAwaitsPendingWindowTaskAndCleansUpAfterIt()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            var startupEvents = new List<string>();
            var startupLifetime = new DangerApplicationLifetime(startupEvents, firstStartup: true);
            var startupSettingsSession = new DangerSettingsEditSession(TestSettingsFactory.CreateIsolatedSettings(), startupEvents);
            var pendingDialogs = new PendingSettingsWindowDialogService();
            var composition = new ApplicationComposition(
                runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(),
                settingsEditSession: startupSettingsSession,
                uiScheduler: new WpfUiScheduler(() => Dispatcher.CurrentDispatcher),
                applicationLifetime: startupLifetime,
                cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                dialogService: CreatePreparedSettingsCoordinator(windowTest),
                settingsDialogService: pendingDialogs);
            MainWindowViewModel viewModel = composition.CreateMainWindowViewModelForTest();
            var ownership = new MainWindowTestLifetime(viewModel, startupLifetime.ShutdownRequested.Task);
            MainWindow? owner = null;
            ExceptionDispatchInfo? bodyFailure = null;
            Exception? cleanupFailure = null;

            try
            {
                owner = ownership.CreateWindow(() => new MainWindow(viewModel, _ => { }));
                windowTest.PrepareForOwnedPresentation(owner!);
                owner!.Show();
                owner!.UpdateLayout();
                Visibility previousOverlayVisibility = owner!.PlaybackOverlayVisibility;

                viewModel.SettingDialog.OpenCommand.Execute();

                Assert.AreEqual(1, pendingDialogs.CallCount, "表示は一度だけ依頼する。");
                Assert.AreEqual(Visibility.Visible, owner!.PlaybackOverlayVisibility, "表示中は重ね合わせを保つ。");

                pendingDialogs.CompletePending(0);
                TestUiDispatcherHost.ProcessQueuedBackground();

                Assert.AreEqual(previousOverlayVisibility, owner!.PlaybackOverlayVisibility, "表示の終端の後に重ね合わせを戻す。");

                viewModel.SettingDialog.OpenCommand.Execute();

                Assert.AreEqual(2, pendingDialogs.CallCount, "後片付けの後の要求は、新しく表示を始める。");
                pendingDialogs.CompletePending(1);
                TestUiDispatcherHost.ProcessQueuedBackground();
                Assert.AreEqual(previousOverlayVisibility, owner!.PlaybackOverlayVisibility);
            }
            catch (Exception exception)
            {
                bodyFailure = ExceptionDispatchInfo.Capture(exception);
            }
            finally
            {
                try
                {
                    pendingDialogs.CompleteAllPending();
                    foreach (Window created in pendingDialogs.CreatedWindows)
                    {
                        created.Close();
                    }

                    if (owner != null)
                    {
                        ownership?.Dispose();
                    }
                }
                catch (Exception exception)
                {
                    cleanupFailure ??= exception;
                }
                finally
                {
                    try
                    {
                        ownership?.DisposeAfterBodyFailure(bodyFailure?.SourceException ?? cleanupFailure);
                    }
                    catch (Exception exception)
                    {
                        cleanupFailure ??= exception;
                    }
                }
            }

            if (bodyFailure != null)
            {
                if (cleanupFailure != null)
                {
                    bodyFailure.SourceException.Data["TestWindowPresentationCleanupFailure"] = cleanupFailure.ToString();
                }

                bodyFailure.Throw();
            }

            if (cleanupFailure != null)
            {
                windowTest.RegisterCleanupFailureForTesting(cleanupFailure);
            }
        });
    }

    /// <summary>
    /// 設定画面の表示の Task が取消で終わった場合も、失敗として扱い、重ね合わせを戻したうえで、取消の例外を Dispatcher の未処理例外へ一度だけ出す。
    /// 取消を成功として黙って捨てる誤りと、後片付けを省く誤りを検出する。
    /// </summary>
    [TestMethod]
    [DoNotParallelize]
    public void MainWindow_SettingsPresentationCancelledTask_IsRaisedAsUnhandledExceptionOnce()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            var startupEvents = new List<string>();
            var startupLifetime = new DangerApplicationLifetime(startupEvents, firstStartup: true);
            var startupSettingsSession = new DangerSettingsEditSession(TestSettingsFactory.CreateIsolatedSettings(), startupEvents);
            var pendingDialogs = new PendingSettingsWindowDialogService();
            var composition = new ApplicationComposition(
                runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(),
                settingsEditSession: startupSettingsSession,
                uiScheduler: new WpfUiScheduler(() => Dispatcher.CurrentDispatcher),
                applicationLifetime: startupLifetime,
                cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                dialogService: CreatePreparedSettingsCoordinator(windowTest),
                settingsDialogService: pendingDialogs);
            MainWindowViewModel viewModel = composition.CreateMainWindowViewModelForTest();
            var ownership = new MainWindowTestLifetime(viewModel, startupLifetime.ShutdownRequested.Task);
            MainWindow? owner = null;
            ExceptionDispatchInfo? bodyFailure = null;
            Exception? cleanupFailure = null;

            try
            {
                owner = ownership.CreateWindow(() => new MainWindow(viewModel, _ => { }));
                windowTest.PrepareForOwnedPresentation(owner!);
                owner!.Show();
                owner!.UpdateLayout();
                Visibility previousOverlayVisibility = owner!.PlaybackOverlayVisibility;

                viewModel.SettingDialog.OpenCommand.Execute();
                Assert.AreEqual(1, pendingDialogs.CallCount);

                pendingDialogs.CancelPending(0);
                Assert.ThrowsExactly<TaskCanceledException>(() => TestUiDispatcherHost.ProcessQueuedBackground());

                Assert.AreEqual(previousOverlayVisibility, owner!.PlaybackOverlayVisibility, "取消でも重ね合わせを戻す。");
                Assert.AreEqual(0, TestUiDispatcherHost.TakeUnhandledExceptions().Count, "未処理例外は一度だけ出る。");
            }
            catch (Exception exception)
            {
                bodyFailure = ExceptionDispatchInfo.Capture(exception);
            }
            finally
            {
                try
                {
                    pendingDialogs.CompleteAllPending();
                    foreach (Window created in pendingDialogs.CreatedWindows)
                    {
                        created.Close();
                    }

                    if (owner != null)
                    {
                        ownership?.Dispose();
                    }
                }
                catch (Exception exception)
                {
                    cleanupFailure ??= exception;
                }
                finally
                {
                    try
                    {
                        ownership?.DisposeAfterBodyFailure(bodyFailure?.SourceException ?? cleanupFailure);
                    }
                    catch (Exception exception)
                    {
                        cleanupFailure ??= exception;
                    }
                }
            }

            if (bodyFailure != null)
            {
                if (cleanupFailure != null)
                {
                    bodyFailure.SourceException.Data["TestWindowPresentationCleanupFailure"] = cleanupFailure.ToString();
                }

                bodyFailure.Throw();
            }

            if (cleanupFailure != null)
            {
                windowTest.RegisterCleanupFailureForTesting(cleanupFailure);
            }
        });
    }

    /// <summary>取消可能な設定 Window を native Close すると、取消の完了を presentation へ一回要求することを確認します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public void NativeClose_WhenCancellationIsEnabled_RequestsCancelCompletion()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            MainWindowViewModel viewModel = MainWindowViewModelTestFactory.Create();
            using SettingsDialogViewModel ownedDialogLifetime = viewModel.SettingDialog;
            var presentation = new RecordingPresentationPort();
            viewModel.SettingDialog.AttachPresentationPort(presentation);
            var window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = viewModel.SettingDialog };

            window.Close();
            window.Dispatcher.Invoke(DispatcherPriority.Loaded, new Action(() => { }));

            Assert.AreEqual(1, presentation.CloseRequestCount);
        });
    }

    /// <summary>通常Close/Escは未確定BMT候補を破棄して保存済み項目を保ち、実Windowの閉鎖・再表示でも同じ未完了Taskと操作制限を維持します。実MainWindow接続はFileDiff系列が分担します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [DoNotParallelize]
    public void RunViewOperation_NormalCloseAndEscapePreserveTaskAcrossReopen(bool escape)
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            Settings values = TestSettingsFactory.CreateIsolatedSettings();
            MainWindowViewModel viewModel = MainWindowViewModelTestFactory.Create(values);
            using SettingsDialogViewModel ownedDialogLifetime = viewModel.SettingDialog;
            var presentation = new RecordingPresentationPort();
            viewModel.SettingDialog.AttachPresentationPort(presentation);
            var window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = viewModel.SettingDialog };
            SettingsWindow? reopened = null;
            presentation.CloseAction = window.CloseFromPresentation;
            windowTest.ShowAndWaitForContentRendered(window);
            SynchronizationContext? previousContext = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(window.Dispatcher));
            var operationCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Task? operation = null;
            try
            {
                bool confirmedBmtOutput = values.EnableBeatorajaBmtOutput;
                viewModel.SettingDialog.EnableBeatorajaBmtOutput = !confirmedBmtOutput;
                Assert.IsTrue(viewModel.SettingDialog.CanCancelBmtSettings);
                float savedQuality = viewModel.SettingDialog.EncoderQuality == 0.5f ? 0.6f : 0.5f;
                viewModel.SettingDialog.EncoderQuality = savedQuality;
                operation = window.RunViewOperationAsync(() => operationCompletion.Task);

                Task terminal = viewModel.SettingDialog.SettingsOperationCompletionTask;
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                window.Closed += (_, _) => closed.TrySetResult();
                if (escape)
                {
                    window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent });
                }
                else { window.Close(); }
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(closed.Task, "settings-normal-close");
                Assert.AreEqual(1, presentation.CloseRequestCount);
                Assert.IsNull(window.DataContext);
                Assert.AreEqual(confirmedBmtOutput, viewModel.SettingDialog.EnableBeatorajaBmtOutput, "実閉鎖では未確定のBMT候補を最新確定値へ戻します。");
                Assert.AreEqual(confirmedBmtOutput, values.EnableBeatorajaBmtOutput);
                Assert.AreEqual(savedQuality, values.EncoderQuality, "通常閉鎖で保存済みの通常項目を戻しません。");
                Assert.IsFalse(operation.IsCompleted);
                reopened = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = viewModel.SettingDialog };
                presentation.CloseAction = reopened.CloseFromPresentation;
                windowTest.ShowAndWaitForContentRendered(reopened);
                Assert.AreSame(terminal, viewModel.SettingDialog.SettingsOperationCompletionTask);
                Assert.IsFalse(terminal.IsCompleted);
                Assert.AreEqual(confirmedBmtOutput, viewModel.SettingDialog.EnableBeatorajaBmtOutput);
                Assert.AreEqual(savedQuality, viewModel.SettingDialog.EncoderQuality);
                Assert.IsFalse(viewModel.SettingDialog.IsEditCompletionEnabled);
                ((TabControl)reopened.FindName("settingsNavigation")).SelectedItem = reopened.FindName("navigationRecording");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                float quality = viewModel.SettingDialog.EncoderQuality == 0.5f ? 0.6f : 0.5f;
                viewModel.SettingDialog.EncoderQuality = quality;
                Assert.AreEqual(quality, values.EncoderQuality);

                operationCompletion.SetResult();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(operation, "settings-view-operation-terminal");
                Assert.IsTrue(operation.IsCompletedSuccessfully);

                int started = 0;
                TestUiDispatcherHost.AwaitTaskOnDispatcher(reopened.RunViewOperationAsync(() => { started++; return Task.CompletedTask; }), "settings-next-explicit-operation");
                Assert.AreEqual(1, started);
            }
            finally
            {
                operationCompletion.TrySetResult();
                try
                {
                    if (operation != null) { TestUiDispatcherHost.AwaitTaskOnDispatcher(operation, "settings-view-operation-finally"); }
                }
                finally
                {
                    if (window.IsVisible) { window.CloseForOwnerShutdown(); }
                    if (reopened?.IsVisible == true) { reopened.CloseForOwnerShutdown(); }
                    SynchronizationContext.SetSynchronizationContext(previousContext);
                }
            }
        });
    }

    /// <summary>BMTの実P受付を保持するcompiledボタン操作中も独立した画像確定と通常Closeは可能で、ownerのjoinだけはBMTの実終端を待ちます。</summary>
    /// <remarks>全表の実ファイル投影はSettingDialogEditCompletionTestsが分担し、このケースはP内の外部処理だけをgateで固定して実Windowの配送・別カテゴリ保存・寿命を保証します。</remarks>
    [TestMethod]
    public void BmtButtonWhileOutputIsPending_AllowsIndependentImageConfirmationAndPreservesOwnerJoin()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            string root = Path.Combine(CaseWorkspace.RootDirectory, "SettingsIndependent-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string image = Path.Combine(root, "panel.png");
            File.WriteAllBytes(image, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jCZYAAAAASUVORK5CYII="));
            string configPath = Path.Combine(root, "user.config");
            Settings values = TestSettingsFactory.OpenSettings(configPath);
            values.OperationModeLR2DB = false;
            values.EnableBeatorajaBmtOutput = false;
            values.UseExternalPanelImage = false;
            values.StagefilePath = image;
            values.Save();
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(values);
            owner.SettingDialog.Dispose();
            ApplicationComposition composition = MainWindowViewModelTestFactory.GetComposition(owner);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var workspace = new DangerWorkspacePort { ExportOperation = () => { entered.TrySetResult(); return release.Task; } };
            DangerDialogContext context = CreateDangerDialog(owner, new DangerSettingsEditSession(values, []), composition,
                new DangerDialogService(), new DangerSchemaDialogPort(), new DangerApplicationDataStore(), workspace: workspace);
            using SettingsDialogViewModel settings = context.Settings;
            var window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = settings };
            settings.AttachPresentationPort(new RecordingPresentationPort { CloseAction = window.CloseFromPresentation });
            Task? join = null;
            try
            {
                scope.ShowAndWaitForContentRendered(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationPlayerIntegration");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var playerPage = (FrameworkElement)SettingsTabs.SelectedPage(window);
                FindDescendants<Button>(playerPage).Single(button => Equals(button.Tag, "confirm:bmt"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                TestUiDispatcherHost.AwaitTaskOnDispatcher(entered.Task, "BMT-section-accepted-P");
                join = settings.SettingsOperationCompletionTask;
                Assert.IsFalse(join.IsCompleted);
                Assert.IsTrue(composition.PlaylistOperationAdmission.IsActive);
                Assert.IsTrue(settings.IsAudioOutputSelectionEnabled);
                Assert.IsFalse(settings.IsEditCompletionEnabled);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationAppearance");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var appearance = (FrameworkElement)SettingsTabs.SelectedPage(window);
                FindDescendants<CheckBox>(appearance).Single(check => check.Name == "checkBoxUseExternalPanelImage")
                    .SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                Assert.IsTrue(values.UseExternalPanelImage);
                window.Close();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsNull(window.DataContext);
                AssertSettingsSaved(window.ClosingSettingsSave, "BMT処理中の設定閉鎖で画像設定を保存");
                Assert.IsTrue(TestSettingsFactory.OpenSettings(configPath).UseExternalPanelImage,
                    "独立した局所確定はP待機中も実providerへ保存します。");
                Assert.IsFalse(join.IsCompleted, "表示の失効は受理済みTaskの終端ではありません。");
            }
            finally
            {
                release.TrySetResult();
                if (join != null) { TestUiDispatcherHost.AwaitTaskOnDispatcher(join, "BMT-owner-join"); }
                if (window.IsVisible) { window.CloseForOwnerShutdown(); }
                Directory.Delete(root, recursive: true);
            }
            Assert.IsFalse(composition.PlaylistOperationAdmission.IsActive);
        });
    }

    /// <summary>BMTの失敗を通知し、通常閉鎖・再表示で自動実行せず、次の明示更新と既存の復元確認へ進みます。</summary>
    /// <remarks>実providerとcompiledボタン・通常閉鎖/再表示を接続します。Scoreの実モデル反映とBMTの実ファイル投影はEditCompletion系列が分担し、ここでは実処理portの失敗・成功を固定します。</remarks>
    [TestMethod]
    public void BmtProcessingFailure_AllowsExplicitCurrentUpdateAndRestoreAfterReopen()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            string root = Path.Combine(CaseWorkspace.RootDirectory, "SettingsSectionRetry-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string config = Path.Combine(root, "user.config");
            Settings values = TestSettingsFactory.OpenSettings(config);
            values.OperationModeLR2DB = false;
            values.BMSRootPath = root;
            values.StandaloneBmsRootPaths = root;
            values.BMSInstallDir = root;
            values.ScoreSource = ActiveScoreSource.Beatoraja;
            values.EnableBeatorajaBmtOutput = false;
            values.KeepBeatorajaBmtFilesWhenOutputDisabled = true;
            values.Save();
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(values);
            owner.SettingDialog.Dispose();
            bool fail = true;
            int operations = 0;
            Task<StartupInitializationResult> Reload(StartupProgressOperationKind kind)
            {
                operations++;
                return Task.FromResult(new StartupInitializationResult(fail ? StartupInitializationOutcome.OperationFailed : StartupInitializationOutcome.Succeeded,
                    Failure: fail ? new IOException("section processing failed") : null, OperationKind: kind));
            }
            var statePort = new DangerStatePort(() => Reload(StartupProgressOperationKind.ScoreOnly))
            { ReloadFileDiff = () => Reload(StartupProgressOperationKind.ReloadFileDiff) };
            var workspace = new DangerWorkspacePort
            { ExportOperation = () => { operations++; return fail ? Task.FromException(new IOException("BMT processing failed")) : Task.CompletedTask; } };
            var failures = new List<Exception>();
            var restoreDialogs = new RecordingSettingsRouteDialogService
            {
                ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel)
            };
            DangerDialogContext context = CreateDangerDialog(owner, new DangerSettingsEditSession(values, []),
                MainWindowViewModelTestFactory.GetComposition(owner), new DangerDialogService(), new DangerSchemaDialogPort(), new DangerApplicationDataStore(),
                workspace: workspace, statePort: statePort, reportFailure: failures.Add);
            using SettingsDialogViewModel settings = context.Settings;
            SettingsWindow? window = null;
            void ClickConfirm()
            {
                var page = (FrameworkElement)SettingsTabs.SelectedPage(window!);
                FindDescendants<Button>(page).Single(button => Equals(button.Tag, "confirm:bmt"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                AwaitViewOperationTerminal(settings);
            }
            try
            {
                window = new SettingsWindow(restoreDialogs) { DataContext = settings, PlaylistWorkspace = owner.PlaylistWorkspace };
                scope.ShowAndWaitForContentRendered(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationPlayerIntegration");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(FindDescendants<Button>(window).Single(button => Equals(button.Tag, "cancel:bmt")).IsEnabled);
                settings.KeepBeatorajaBmtFilesWhenOutputDisabled = false;
                ClickConfirm();
                Assert.AreEqual(1, failures.Count);
                Assert.IsNotNull(window.PlaylistWorkspace.PlaylistTreeTables);
                byte[] confirmedBeforeRestore = File.ReadAllBytes(config);
                int savesBeforeRestore = context.SettingsSession.SaveCount;
                TestUiDispatcherHost.AwaitTaskOnDispatcher(window.HandlePlaylistRestoreAsync(), "restore after BMT failure");
                Assert.IsTrue(window.IsVisible);
                Assert.AreEqual(1, restoreDialogs.ConfirmationRequests.Count, "過去BMT失敗だけでは復元確認を拒否しません。");
                Assert.AreEqual(0, restoreDialogs.FileRequests.Count, "既存の復元確認の取消ではpickerを開きません。");
                Assert.AreEqual(0, restoreDialogs.MessageRequests.Count, "終了通知へ進みません。");
                Assert.AreEqual(savesBeforeRestore, context.SettingsSession.SaveCount);
                CollectionAssert.AreEqual(confirmedBeforeRestore, File.ReadAllBytes(config));
                Assert.AreEqual(1, operations, "復元確認の取消でBMTを再実行しません。");
                Assert.AreEqual(1, failures.Count, "復元確認の取消で保存・処理の新しい失敗を作りません。");
                Assert.IsTrue(settings.IsBeatorajaSelectionEnabled);
                Settings fresh = TestSettingsFactory.OpenSettings(config);
                Assert.IsFalse(fresh.KeepBeatorajaBmtFilesWhenOutputDisabled);
                window.Close();
                window = new SettingsWindow(restoreDialogs) { DataContext = settings, PlaylistWorkspace = owner.PlaylistWorkspace };
                scope.ShowAndWaitForContentRendered(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationPlayerIntegration");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(FindDescendants<Button>(window).Single(button => Equals(button.Tag, "cancel:bmt")).IsEnabled);
                Assert.IsTrue(FindDescendants<Button>(window).Single(button => Equals(button.Tag, "confirm:bmt")).IsEnabled, "差分なしでも現在設定から全表を明示更新できます。");
                fail = false;
                Assert.AreEqual(1, operations, "再表示は自動更新しません。");
                ClickConfirm();
                Assert.AreEqual(2, operations);
                Assert.AreEqual(1, failures.Count, "次の明示更新が成功し、新しい失敗を通知しません。");
                Assert.IsTrue(settings.IsEditCancellationEnabled);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(window.HandlePlaylistRestoreAsync(), "restore after explicit current update");
                Assert.AreEqual(2, restoreDialogs.ConfirmationRequests.Count, "明示更新後も通常の復元確認へ進めます。");
                Assert.AreEqual(0, restoreDialogs.FileRequests.Count, "確認取消なので実復元へ進みません。");
                Assert.AreEqual(2, operations);
                Assert.IsTrue(context.SettingsSession.SaveCount >= savesBeforeRestore);
                Assert.IsTrue(window.IsVisible);
            }
            finally
            {
                if (window?.IsVisible == true) { window.CloseForOwnerShutdown(); }
                Directory.Delete(root, recursive: true);
            }
        });
    }

    /// <summary>score失敗後も復元確認へ進み、通常閉鎖・再表示で自動実行せず、次の有効な実入力を保存・読込みできます。</summary>
    /// <remarks>実providerとcompiled CheckBoxの接続を確認します。実SQLite失敗とモデル投影はEditCompletion/Startup系列が担います。</remarks>
    [TestMethod]
    public void ScoreProcessingFailure_AllowsNextSelectionAndRestoreAfterReopen()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            string root = Path.Combine(CaseWorkspace.RootDirectory, "SettingsScoreNext-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string config = Path.Combine(root, "user.config");
            Settings values = TestSettingsFactory.OpenSettings(config);
            string beatoraja = Directory.CreateDirectory(Path.Combine(root, "beatoraja")).FullName;
            File.WriteAllText(Path.Combine(beatoraja, "beatoraja.jar"), string.Empty);
            File.WriteAllText(Path.Combine(beatoraja, BeatorajaConfigService.ConfigFileName), "{\"playername\":\"player\"}");
            string scorePath = Path.Combine(Directory.CreateDirectory(Path.Combine(beatoraja, "player", "player")).FullName, "score.db");
            File.WriteAllBytes(scorePath, []);
            values.OperationModeLR2DB = false;
            values.BMSRootPath = root;
            values.StandaloneBmsRootPaths = root;
            values.BMSInstallDir = root;
            values.BeatorajaRootPath = beatoraja;
            values.BeatorajaPlayerId = "player";
            values.BeatorajaScoreDbPath = scorePath;
            values.ScoreSource = ActiveScoreSource.Beatoraja;
            values.Save();
            MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(values);
            owner.SettingDialog.Dispose();
            bool fail = true;
            int operations = 0;
            var statePort = new DangerStatePort(() =>
            {
                operations++;
                return Task.FromResult(new StartupInitializationResult(fail ? StartupInitializationOutcome.OperationFailed : StartupInitializationOutcome.Succeeded,
                    Failure: fail ? new IOException("score processing failed") : null, OperationKind: StartupProgressOperationKind.ScoreOnly));
            });
            var failures = new List<Exception>();
            var restoreDialogs = new RecordingSettingsRouteDialogService { ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel) };
            DangerDialogContext context = CreateDangerDialog(owner, new DangerSettingsEditSession(values, []),
                MainWindowViewModelTestFactory.GetComposition(owner), new DangerDialogService(), new DangerSchemaDialogPort(), new DangerApplicationDataStore(),
                statePort: statePort, reportFailure: failures.Add);
            using SettingsDialogViewModel settings = context.Settings;
            SettingsWindow? window = null;
            try
            {
                window = new SettingsWindow(restoreDialogs) { DataContext = settings, PlaylistWorkspace = owner.PlaylistWorkspace };
                scope.ShowAndWaitForContentRendered(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationPlayerIntegration");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var page = (FrameworkElement)SettingsTabs.SelectedPage(window);
                var lr2 = (RadioButton)page.FindName("lr2ScoreSourceRadioButton");
                var beatorajaSource = (RadioButton)page.FindName("beatorajaScoreSourceRadioButton");
                byte[] before = File.ReadAllBytes(config);
                statePort.SetLibraryOperationInProgress(true);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(lr2.IsEnabled);
                ClickScoreSource(lr2);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(true, beatorajaSource.IsChecked);
                Assert.AreEqual(false, lr2.IsChecked);
                Assert.AreEqual(ActiveScoreSource.Beatoraja, settings.ScoreSource);
                Assert.AreEqual(0, operations);
                CollectionAssert.AreEqual(before, File.ReadAllBytes(config));
                statePort.SetLibraryOperationInProgress(false);
                TestUiDispatcherHost.ProcessQueuedPresentation();

                ClickScoreSource(lr2);
                AwaitViewOperationTerminal(settings);
                Assert.AreEqual(1, failures.Count);
                Assert.AreEqual(1, operations);
                Assert.AreEqual(ActiveScoreSource.Lr2, TestSettingsFactory.OpenSettings(config).ScoreSource);
                Assert.IsTrue(settings.IsScoreSelectionEnabled);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(window.HandlePlaylistRestoreAsync(), "restore after score failure");
                Assert.AreEqual(1, restoreDialogs.ConfirmationRequests.Count);
                Assert.AreEqual(0, restoreDialogs.FileRequests.Count);
                Assert.AreEqual(1, operations);
                window.Close();
                window = new SettingsWindow(restoreDialogs) { DataContext = settings, PlaylistWorkspace = owner.PlaylistWorkspace };
                scope.ShowAndWaitForContentRendered(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationPlayerIntegration");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(1, operations, "再表示だけでは処理しません。");
                var beatorajaRadio = (RadioButton)((FrameworkElement)SettingsTabs.SelectedPage(window)).FindName("beatorajaScoreSourceRadioButton");
                Assert.IsTrue(beatorajaRadio.IsEnabled);
                fail = false;
                ClickScoreSource(beatorajaRadio);
                AwaitViewOperationTerminal(settings);
                Assert.AreEqual(2, operations);
                Assert.AreEqual(1, failures.Count);
                Assert.AreEqual(ActiveScoreSource.Beatoraja, TestSettingsFactory.OpenSettings(config).ScoreSource);
            }
            finally
            {
                if (window?.IsVisible == true) { window.CloseForOwnerShutdown(); }
                Directory.Delete(root, recursive: true);
            }
        });
    }

    private static void ClickScoreSource(RadioButton radio)
        => typeof(RadioButton).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(radio, null);

    private static Grid CreateSettingsControlHost()
    {
        var host = new Grid();
        host.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/BeMusicSeeker;component/Themes/Light.xaml", UriKind.RelativeOrAbsolute)
        });
        host.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/BeMusicSeeker;component/Views/Settings/SettingsControls.xaml", UriKind.RelativeOrAbsolute)
        });
        return host;
    }


    private static Rect GetVisualBounds(Visual ancestor, FrameworkElement descendant)
        => descendant.TransformToAncestor(ancestor)
            .TransformBounds(new Rect(0d, 0d, descendant.ActualWidth, descendant.ActualHeight));

    private static IEnumerable<T> FindDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root == null)
        {
            yield break;
        }
        var pending = new Stack<DependencyObject>();
        var visited = new HashSet<DependencyObject>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            DependencyObject current = pending.Pop();
            if (!visited.Add(current))
            {
                continue;
            }
            if (current is T match)
            {
                yield return match;
            }
            if (current is Visual or System.Windows.Media.Media3D.Visual3D)
            {
                for (int index = 0; index < VisualTreeHelper.GetChildrenCount(current); index++)
                {
                    pending.Push(VisualTreeHelper.GetChild(current, index));
                }
            }
            foreach (object child in LogicalTreeHelper.GetChildren(current))
            {
                if (child is DependencyObject dependencyObject)
                {
                    pending.Push(dependencyObject);
                }
            }
        }
    }

    private static Color GetApplicationBrushColor(string resourceKey)
    {
        return ((SolidColorBrush)Application.Current.FindResource(resourceKey)).Color;
    }

    private static void AssertBrushColor(FrameworkElement resourceOwner, string resourceKey, Brush actual)
    {
        var expected = (SolidColorBrush)resourceOwner.TryFindResource(resourceKey);
        Assert.IsInstanceOfType<SolidColorBrush>(actual, resourceKey);
        Assert.AreEqual(expected.Color, ((SolidColorBrush)actual).Color, resourceKey);
    }

    /// <summary>表示だけを検証する6ケースで同じ専用draftを接続し、Audioページの自動照会には局所結果を与えます。</summary>
    /// <remarks>自動照会のnative呼出しは表示保証の対象外で、受付・取消・解放は音声workflowの既存ケースが分担します。元childは表示前に破棄し、置換childの寿命は各呼出元のfinally/usingが所有します。</remarks>
    private static MainWindowViewModel CreateOwnerForPresentationWithoutNativeCapabilityQuery()
    {
        Settings values = TestSettingsFactory.CreateIsolatedSettings();
        MainWindowViewModel owner = MainWindowViewModelTestFactory.Create(values);
        owner.SettingDialog.Dispose();
        ApplicationComposition composition = MainWindowViewModelTestFactory.GetComposition(owner);
        var workflow = new AudioDeviceTestWorkflowOwner(
            new NoOpAudioDeviceTestPlaybackPort(),
            new SuccessfulAudioDeviceTestRuntime(),
            new DelegateAudioDeviceCapabilityRuntime(request => new AudioDeviceCapabilityResult(
                request.Backend,
                request.DeviceIdentity,
                request.DeviceName,
                AudioDeviceCapabilityStatus.Available,
                [SampleRate.SAMPLE_RATE_44100Hz])),
                requestAdmission: new TestAudioDeviceTestRequestAdmission());
        IUiDialogService schemaDialogs = UndeclaredDialogs.Create();
        var dialog = new SettingsDialogViewModel(composition.DatabaseScope,
            owner,
            owner.PlaylistWorkspace,
            owner.PlaylistWorkspace,
            owner.PlayHistory,
            owner.LibraryFolderTree,
            composition,
            owner.PlaybackPanel,
            owner.Lr2SongDbSyncWorkflow,
            new NoOpSettingsEditSession(values), new ApplicationDataUninstallWorkflowOwner(schemaDialogs, new Lr2ApplicationDataUninstallStore(composition.DatabaseScope)), schemaDialogs: schemaDialogs,
            applicationLifetime: TestApplicationContext.CreateLifetime(),
            cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
            externalShellGateway: ExternalShellGatewayPolicy.Current,
            applicationPathSnapshot: composition.ApplicationPathSnapshot,
            audioDeviceCatalog: new TestAudioDeviceCatalog(),
            audioSettingsGateway: new SettingsAudioGateway(() => values),
            audioDeviceTestWorkflow: workflow,
            operationAdmission: composition.OperationAdmission, uiScheduler: BeMusicSeeker.TestSupport.Components.TestUiScheduler.CreateDefault());
        typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.SettingDialog))!
            .SetValue(owner, dialog);
        return owner;
    }

    private static SettingsDialogViewModel CreateManualResyncSettingsDialog(
        MainWindowViewModel owner,
        RecordingManualResyncRuntime runtime, Settings? values = null, IUiDialogService? settingsDialogs = null)
    {
        var settingsSession = new ManualResyncSettingsEditSession(
            values ?? TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.OperationModeLR2DB = true;
            }));
        var composition = new ApplicationComposition(
            runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(),
            settingsEditSession: settingsSession,
            uiScheduler: new WpfUiScheduler(() => Dispatcher.CurrentDispatcher),
            applicationLifetime: TestApplicationContext.CreateLifetime(),
            cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
            dialogService: UndeclaredDialogs.Create());
        var workflow = new Lr2SongDbSyncWorkflowOwner(runtime);
        IUiDialogService schemaDialogs = settingsDialogs ?? UndeclaredDialogs.Create();
        return new SettingsDialogViewModel(MainWindowViewModelTestFactory.GetComposition(owner).DatabaseScope,
            new ManualResyncStatePort(),
            new SettingsDialogHarness.RecordingWorkspacePort(),
            owner.PlaylistWorkspace,
            owner.PlayHistory,
            owner.LibraryFolderTree,
            composition,
            owner.PlaybackPanel,
            workflow,
            settingsSession, new ApplicationDataUninstallWorkflowOwner(schemaDialogs, new Lr2ApplicationDataUninstallStore(MainWindowViewModelTestFactory.GetComposition(owner).DatabaseScope)), schemaDialogs: schemaDialogs,
            applicationLifetime: TestApplicationContext.CreateLifetime(),
            cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
            externalShellGateway: ExternalShellGatewayPolicy.Current,
            applicationPathSnapshot: ApplicationPathPolicy.Current,
            audioDeviceCatalog: new TestAudioDeviceCatalog(),
            audioSettingsGateway: new TestAudioSettingsGateway(),
            audioDeviceTestWorkflow: AudioDeviceTestWorkflowTestFactory.Create(), uiScheduler: BeMusicSeeker.TestSupport.Components.TestUiScheduler.CreateDefault());
    }

    private sealed class ManualResyncStatePort : ISettingsDialogStatePort
    {
        public Task CleanUpTemporaryFilesAsync() => Task.CompletedTask;

        public bool HasActiveLibraryProfile => true;

        public bool IsLibraryOperationInProgress => false;


        public Task<StartupInitializationResult> CompleteRequiredInitializationAfterAdmissionAsync(StartupInitializationResult result)
            => Task.FromResult(result with { CompletionPublished = result.Outcome == StartupInitializationOutcome.Succeeded });


        public Task<LeapYearFolderRepairApproval?> PrepareLibraryInitializationAsync() => Task.FromResult<LeapYearFolderRepairApproval?>(null);

        public Task PresentLeapYearFolderRepairAsync(LeapYearFolderRepairNotification? notification) => Task.CompletedTask;

        public Task<StartupInitializationResult> InitializeLibraryAsync(LibraryFileMutationCapability? capability = null,
            LeapYearFolderRepairApproval? leapYearRepairApproval = null, Action<LeapYearFolderRepairNotification>? repairNotificationObserver = null, bool forceBeatorajaBmtProjection = false, Action? initializationCommitted = null) => Task.FromResult(new StartupInitializationResult(StartupInitializationOutcome.Succeeded));

        public Task<StartupInitializationResult> ReloadScoresOnlyAsync(LibraryFileMutationCapability capability) => Task.FromResult(new StartupInitializationResult(StartupInitializationOutcome.Succeeded));

        public Task PresentLibraryDirectoryWarningAsync(BeMusicSeeker.Models.BmsLibraryInternal.LibraryDirectoryPreflightException failure) => Task.CompletedTask;

        public Task PresentInitializationFailureAsync(Exception failure) => Task.CompletedTask;

        public void ReevaluatePendingPackagesForSearchRoots(LibraryFileMutationCapability capability, out Action publication) { publication = () => { }; }

        public Task<StartupInitializationResult> ReloadFileDiffAsync(LibraryFileMutationCapability? capability = null, Lr2SearchRootSnapshot? searchRoots = null) => Task.FromResult(new StartupInitializationResult(StartupInitializationOutcome.Succeeded));

        public event EventHandler LibraryOperationAvailabilityChanged
        {
            add { }
            remove { }
        }

        public event Action<Lr2PlayHistorySchemaStatusSnapshot> Lr2PlayHistorySchemaStatusChanged
        {
            add { }
            remove { }
        }
    }

    private sealed class ManualResyncSettingsEditSession : ISettingsEditSession
    {
        public void SaveEnvironmentForRestart(EnvironmentSettingsChange environment, string historyIdentity)
        {
            environment.Commit(Values);
            Values.PlayHistorySelectedDisplayTargetIdentity = historyIdentity;
            Save();
            Reload();
        }

        internal ManualResyncSettingsEditSession(Settings values)
        {
            Values = values;
        }

        public Settings Values { get; }

        public void Reload()
        {
        }

        public void Save()
        {
        }
    }

    private sealed class RecordingManualResyncRuntime : ILr2SongDbSyncWorkflowRuntime
    {
        internal bool Admitted { get; set; } = true;
        internal Task AdmissionWait { get; set; } = Task.CompletedTask;
        internal Task TerminalWait { get; set; } = Task.CompletedTask;
        internal TaskCompletionSource AdmissionReported { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly object gate = new();

        private readonly List<QueueCall> queueCalls = [];

        internal TaskCompletionSource<QueueCall> QueueAccepted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        bool ILr2SongDbSyncWorkflowRuntime.IsLr2ModeEnabled => true;

        bool ILr2SongDbSyncWorkflowRuntime.IsLibraryAvailable => true;

        internal int QueueCount
        {
            get
            {
                lock (gate)
                {
                    return queueCalls.Count;
                }
            }
        }

        public async Task<bool> QueueAsync(
            string reason,
            bool force,
            bool prepareGeneratedData = false,
            LibraryFileInitializationResult? initializationResult = null, LibraryFileMutationCapability? capability = null, bool acceptedBackground = false, bool includeBuiltinGeneratedData = false, LibraryFileMutationCapability? playlistCapability = null, Lr2SongDbSyncPreparedDataSurface? preparedSurface = null, OperationProgressRequest? originatingRequest = null, BmsLibraryOptionsSnapshot? optionsSnapshot = null, Action<bool>? admissionResult = null)
        {
            QueueCall call = new(reason, force);
            lock (gate)
            {
                queueCalls.Add(call);
            }

            QueueAccepted.TrySetResult(call);
            await AdmissionWait;
            admissionResult?.Invoke(Admitted);
            AdmissionReported.TrySetResult();
            if (Admitted) { await TerminalWait; }
            return Admitted;
        }

        /// <summary>この記録用の窓口では、実受付の拒否をL/Pの使用中による拒否として返します。</summary>
        public async Task<Lr2SongDbSyncManualResyncResult> QueueManualResyncAsync(string reason, Action<bool> admissionResult)
            => await QueueAsync(reason, force: true, prepareGeneratedData: true, admissionResult: admissionResult)
                ? Lr2SongDbSyncManualResyncResult.Accepted
                : Lr2SongDbSyncManualResyncResult.RejectedBusy;



        public Task SyncExternalFolderRowsForCustomFolderOutputBaseChangeAsync(string reason, LibraryFileMutationCapability? capability = null, LibraryFileMutationCapability? playlistCapability = null)
        {
            return Task.CompletedTask;
        }

        public bool Cancel(string reason) => true;

        internal sealed class QueueCall
        {
            internal QueueCall(string reason, bool force)
            {
                Reason = reason;
                Force = force;
            }

            internal string Reason { get; }

            internal bool Force { get; }
        }
    }

    private sealed class DangerDialogContext
    {
        internal DangerDialogContext(
            SettingsDialogViewModel settings,
            DangerSettingsEditSession settingsSession,
            DangerPlayHistoryPort playHistory,
            Func<int> reloadCount)
        {
            Settings = settings;
            SettingsSession = settingsSession;
            PlayHistory = playHistory;
            ReloadCount = reloadCount;
        }

        internal SettingsDialogViewModel Settings { get; }

        internal DangerSettingsEditSession SettingsSession { get; }

        internal DangerPlayHistoryPort PlayHistory { get; }

        internal Func<int> ReloadCount { get; }
    }

    private sealed class StatusBannerBindingSource : INotifyPropertyChanged
    {
        private string? message;

        public string? Message
        {
            get => message;
            set
            {
                if (string.Equals(message, value, StringComparison.Ordinal))
                {
                    return;
                }

                message = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Message)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed class SchemaPresentationStatePort : ISettingsDialogStatePort
    {
        public Task CleanUpTemporaryFilesAsync() => Task.CompletedTask;

        internal SettingsDialogViewModel LastSettingsDialog { get; set; } = null!;

        public bool HasActiveLibraryProfile => false;

        public bool IsLibraryOperationInProgress => false;


        public Task<StartupInitializationResult> CompleteRequiredInitializationAfterAdmissionAsync(StartupInitializationResult result)
            => Task.FromResult(result with { CompletionPublished = result.Outcome == StartupInitializationOutcome.Succeeded });


        public Task<LeapYearFolderRepairApproval?> PrepareLibraryInitializationAsync() => Task.FromResult<LeapYearFolderRepairApproval?>(null);

        public Task PresentLeapYearFolderRepairAsync(LeapYearFolderRepairNotification? notification) => Task.CompletedTask;

        public Task<StartupInitializationResult> InitializeLibraryAsync(LibraryFileMutationCapability? capability = null,
            LeapYearFolderRepairApproval? leapYearRepairApproval = null, Action<LeapYearFolderRepairNotification>? repairNotificationObserver = null, bool forceBeatorajaBmtProjection = false, Action? initializationCommitted = null) => Task.FromResult(new StartupInitializationResult(StartupInitializationOutcome.Succeeded));

        public Task<StartupInitializationResult> ReloadScoresOnlyAsync(LibraryFileMutationCapability capability) => Task.FromResult(new StartupInitializationResult(StartupInitializationOutcome.Succeeded));

        public Task PresentLibraryDirectoryWarningAsync(BeMusicSeeker.Models.BmsLibraryInternal.LibraryDirectoryPreflightException failure) => Task.CompletedTask;

        public Task PresentInitializationFailureAsync(Exception failure) => Task.CompletedTask;

        public void ReevaluatePendingPackagesForSearchRoots(LibraryFileMutationCapability capability, out Action publication) { publication = () => { }; }

        public Task<StartupInitializationResult> ReloadFileDiffAsync(LibraryFileMutationCapability? capability = null, Lr2SearchRootSnapshot? searchRoots = null) => Task.FromResult(new StartupInitializationResult(StartupInitializationOutcome.Succeeded));

        public event EventHandler LibraryOperationAvailabilityChanged
        {
            add { }
            remove { }
        }

        public event Action<Lr2PlayHistorySchemaStatusSnapshot>? Lr2PlayHistorySchemaStatusChanged;

        internal void NotifyLr2PlayHistorySchemaStatusChanged(Lr2PlayHistorySchemaStatusSnapshot snapshot)
            => Lr2PlayHistorySchemaStatusChanged?.Invoke(snapshot);
    }

    private sealed class DangerStatePort : ISettingsDialogStatePort
    {
        public Task CleanUpTemporaryFilesAsync() => Task.CompletedTask;

        private readonly Func<Task> reloadScoresOnly;
        private bool isLibraryOperationInProgress;
        internal Func<Task<StartupInitializationResult>>? ReloadFileDiff { get; init; }

        internal DangerStatePort(Func<Task> reloadScoresOnly)
        {
            this.reloadScoresOnly = reloadScoresOnly ?? throw new ArgumentNullException(nameof(reloadScoresOnly));
        }

        public bool HasActiveLibraryProfile { get; init; } = true;

        public bool IsLibraryOperationInProgress => isLibraryOperationInProgress;

        internal void SetLibraryOperationInProgress(bool value)
        {
            if (isLibraryOperationInProgress == value) { return; }
            isLibraryOperationInProgress = value;
            LibraryOperationAvailabilityChanged?.Invoke(this, EventArgs.Empty);
        }


        public Task<StartupInitializationResult> CompleteRequiredInitializationAfterAdmissionAsync(StartupInitializationResult result)
            => Task.FromResult(result with { CompletionPublished = result.Outcome == StartupInitializationOutcome.Succeeded });


        public Task<LeapYearFolderRepairApproval?> PrepareLibraryInitializationAsync() => Task.FromResult<LeapYearFolderRepairApproval?>(null);

        public Task PresentLeapYearFolderRepairAsync(LeapYearFolderRepairNotification? notification) => Task.CompletedTask;

        public Task<StartupInitializationResult> InitializeLibraryAsync(LibraryFileMutationCapability? capability = null,
            LeapYearFolderRepairApproval? leapYearRepairApproval = null, Action<LeapYearFolderRepairNotification>? repairNotificationObserver = null, bool forceBeatorajaBmtProjection = false, Action? initializationCommitted = null) => Task.FromResult(new StartupInitializationResult(StartupInitializationOutcome.Succeeded));

        public async Task<StartupInitializationResult> ReloadScoresOnlyAsync(LibraryFileMutationCapability capability)
        {
            Task operation = reloadScoresOnly();
            await operation;
            return operation is Task<StartupInitializationResult> result ? await result : new(StartupInitializationOutcome.Succeeded);
        }

        public Task PresentLibraryDirectoryWarningAsync(BeMusicSeeker.Models.BmsLibraryInternal.LibraryDirectoryPreflightException failure) => Task.CompletedTask;

        public Task PresentInitializationFailureAsync(Exception failure) => Task.CompletedTask;

        public void ReevaluatePendingPackagesForSearchRoots(LibraryFileMutationCapability capability, out Action publication) { publication = () => { }; }

        public Task<StartupInitializationResult> ReloadFileDiffAsync(LibraryFileMutationCapability? capability = null, Lr2SearchRootSnapshot? searchRoots = null)
            => ReloadFileDiff?.Invoke() ?? Task.FromResult(new StartupInitializationResult(StartupInitializationOutcome.Succeeded));

        public event EventHandler? LibraryOperationAvailabilityChanged;

        public event Action<Lr2PlayHistorySchemaStatusSnapshot> Lr2PlayHistorySchemaStatusChanged
        {
            add { }
            remove { }
        }
    }

    private sealed class DangerApplicationLifetime : IApplicationLifetimePort
    {
        private readonly List<string> events;

        private bool firstStartup;

        internal DangerApplicationLifetime(List<string> events, bool firstStartup = false)
        {
            this.events = events;
            this.firstStartup = firstStartup;
        }

        public bool IsFirstStartup => firstStartup;

        internal int CoordinatedShutdownCount { get; private set; }

        internal int ShutdownRequestCount { get; private set; }

        /// <summary>既存 lifetime request の実完了を Window cleanup へ通知する。</summary>
        internal TaskCompletionSource ShutdownRequested { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void CompleteFirstStartup()
        {
            firstStartup = false;
        }

        public void MarkCoordinatedShutdownStarted(string reason)
        {
            CoordinatedShutdownCount++;
            events.Add("shutdown-mark:" + reason);
        }

        public void ExitForUnrestoredDestination(System.Exception failure)
        => throw new System.InvalidOperationException("Unexpected unrestored destination exit.", failure);

        /// <summary>テストが所有する一時入力は各fixtureで回収し、アプリ全体の回収を行いません。</summary>
        public Task CompleteTemporaryDirectoriesAsync(Action<string, Exception> logWarning) => Task.CompletedTask;

        /// <summary>テスト用の寿命は、フォールバックなしで確定済みの管理ルートを返します。</summary>
        public Task<BeMusicSeeker.Runtime.TemporaryDirectoryResolution> GetTemporaryDirectoryResolutionAsync() => BeMusicSeeker.TestSupport.Components.TestApplicationContext.CompletedResolution;

        public void RequestShutdown()
        {
            ShutdownRequestCount++;
            events.Add("shutdown-request");
            ShutdownRequested.TrySetResult();
        }

        public Task RestartApplicationAsync() => Task.CompletedTask;
    }

    private sealed class DangerSettingsEditSession : ISettingsEditSession
    {
        public void SaveEnvironmentForRestart(EnvironmentSettingsChange environment, string historyIdentity)
        {
            environment.Commit(Values);
            Values.PlayHistorySelectedDisplayTargetIdentity = historyIdentity;
            Save();
            Reload();
        }

        private readonly List<string> events;

        internal DangerSettingsEditSession(Settings values, List<string> events)
        {
            Values = values;
            this.events = events;
        }

        public Settings Values { get; }

        internal int SaveCount { get; private set; }

        public void Reload()
        {
        }

        public void Save()
        {
            SaveCount++;
            events.Add("settings-save");
        }
    }

    private sealed class DangerWorkspacePort : ISettingsDialogWorkspacePort
    {
        public Task PublishOutputSettingsHeadersAsync(CustomFolderOutputSettingsSnapshot previous) => Task.CompletedTask;

        internal Func<Task>? ExportOperation { get; init; }
        public bool HasPlaylistTables => true;

        public long PlaylistCatalogVersion => 0;

        public IReadOnlyList<PlaylistTablePresentationSnapshot> CapturePlaylistPresentationSnapshots() => [];

        public bool HasUnimportedBeatorajaTableUrlsForBmtOutputGuide(string beatorajaRootPath) => false;

        public void SchedulePlaylistUrlCompletionRefresh(string reason)
        {
        }

        public Task<BeatorajaBmtPreparation> PrepareBeatorajaBmtSettingsAsync(BeatorajaBmtOptionsSnapshot previous, BeatorajaBmtOptionsSnapshot target, LibraryFileMutationCapability capability)
            => Task.FromResult(new BeatorajaBmtPreparation(previous, target, [], []));

        public Task CompleteBeatorajaBmtSettingsAsync(BeatorajaBmtPreparation preparation, LibraryFileMutationCapability capability)
            => ExportOperation?.Invoke() ?? Task.CompletedTask;

        public Task RunWithPlaylistOperationNotificationsAsync(Func<Task> operation, string operationName) => operation();

        public event EventHandler<PlaylistCatalogChangedEventArgs> PlaylistCatalogChanged
        {
            add { }
            remove { }
        }
    }

    private sealed class DangerPlayHistoryPort : ISettingsDialogPlayHistoryPort
    {

        public void RefreshDisplayTargetSetsFromSettings(
            string serializedDisplayTargetSets,
            bool queueRefreshWhenSelectionChanges, string? previousName = null, string? confirmedName = null)
        {
        }
    }

    private sealed class DangerSchemaDialogPort : ILr2PlayHistorySchemaUninstallDialogPort
    {
        private readonly TaskCompletionSource<UiInteractionResult<Lr2PlayHistorySchemaUninstallMode>> completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal bool HoldResult { get; set; }

        internal Lr2PlayHistorySchemaUninstallMode ImmediateResult { get; set; }

        internal int CallCount { get; private set; }

        public Task<UiInteractionResult<Lr2PlayHistorySchemaUninstallMode>> ShowAsync(
            string scoreDbPath,
            CancellationToken cancellationToken = default, string? candidateDiscardNotice = null)
        {
            CallCount++;
            Started.TrySetResult();
            return HoldResult
                ? completion.Task
                : Task.FromResult(new UiInteractionResult<Lr2PlayHistorySchemaUninstallMode>(
                    UiInteractionStatus.Accepted,
                    ImmediateResult,
                    error: null));
        }

        internal void Complete(UiInteractionStatus status)
        {
            completion.TrySetResult(new UiInteractionResult<Lr2PlayHistorySchemaUninstallMode>(status));
        }
    }

    private sealed class DangerApplicationDataStore : IApplicationDataUninstallStore
    {
        private readonly List<string>? events;

        internal DangerApplicationDataStore(List<string>? events = null)
        {
            this.events = events;
        }

        internal int CallCount { get; private set; }

        internal Exception? Failure { get; set; }

        public void Uninstall(string songDbPath)
        {
            CallCount++;
            events?.Add("store");
            if (Failure != null)
            {
                throw Failure;
            }
        }
    }

    private sealed class DangerDialogService : IUiDialogService
    {
        private readonly List<string>? events;
        private readonly TaskCompletionSource<UiDialogResult> confirmationCompletion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal DangerDialogService(List<string>? events = null)
        {
            this.events = events;
        }

        internal bool HoldConfirmation { get; set; }

        internal MessageBoxResult ImmediateConfirmationResult { get; set; } = MessageBoxResult.OK;

        internal TaskCompletionSource ConfirmationStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal int ConfirmationCount { get; private set; }

        internal UiConfirmationRequest LastConfirmationRequest { get; private set; } = null!;

        internal List<UiMessageRequest> Messages { get; } = [];

        internal UiDialogResult MessageResult { get; set; } = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK);

        internal Exception? MessageTaskFailure { get; set; }

        public Task<UiDialogResult> ShowMessageAsync(
            UiMessageRequest request,
            CancellationToken cancellationToken = default)
        {
            Messages.Add(request);
            if (string.Equals(request.MessageBoxText, Resources.Msg_success_uninstall, StringComparison.Ordinal))
            {
                events?.Add("message-success");
            }
            else if (string.Equals(request.MessageBoxText, Resources.Msg_ApplicationWillExit, StringComparison.Ordinal))
            {
                events?.Add("message-exit");
            }
            return MessageTaskFailure == null ? Task.FromResult(MessageResult) : Task.FromException<UiDialogResult>(MessageTaskFailure);
        }

        public Task<UiDialogResult> ConfirmAsync(
            UiConfirmationRequest request,
            CancellationToken cancellationToken = default)
        {
            events?.Add("confirm");
            ConfirmationCount++;
            LastConfirmationRequest = request;
            ConfirmationStarted.TrySetResult();
            return HoldConfirmation
                ? confirmationCompletion.Task
                : Task.FromResult(UiDialogResult.FromMessageBoxResult(ImmediateConfirmationResult));
        }

        internal void CompleteConfirmation(MessageBoxResult result)
        {
            confirmationCompletion.TrySetResult(UiDialogResult.FromMessageBoxResult(result));
        }

        public Task<UiWindowDialogResult<TResult>> ShowWindowAsync<TWindow, TResult>(
            UiWindowDialogRequest<TWindow, TResult> request,
            CancellationToken cancellationToken = default)
            where TWindow : Window => throw new NotSupportedException();

        public Task<UiFilePickerResult> PickFileAsync(
            UiFilePickerRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<UiFolderPickerResult> PickFolderAsync(
            UiFolderPickerRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<UiSaveFilePickerResult> PickSaveFileAsync(
            UiSaveFilePickerRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<UiProgressResult> RunWithProgressAsync(
            UiProgressRequest request,
            Func<UiProgressContext, Task> operation,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class RecordingPresentationPort : ISettingDialogPresentationPort
    {
        internal int CloseRequestCount { get; private set; }

        internal Action? CloseAction { get; set; }

        public void OpenSettingsDialog(bool deferPresentation = false)
        {
        }

        public void OpenInitialSetupLanguageDialog()
        {
        }

        public void CloseSettingsDialog()
        {
            CloseRequestCount++;
            CloseAction?.Invoke();
        }

        public void RefreshAppearanceSelection()
        {
        }
    }

    private enum PlaylistUriCompletionRoute
    {
        CancelButton,
        NativeClose
    }

    internal sealed class RecordingSettingsRouteDialogService : IUiDialogService
    {
        private readonly Queue<string> folderPaths;

        internal RecordingSettingsRouteDialogService(params string[] folderPaths)
        {
            this.folderPaths = new Queue<string>(folderPaths);
        }

        internal Window ExpectedOwner { get; set; } = null!;

        internal List<UiFolderPickerRequest> FolderRequests { get; } = [];

        internal Queue<UiFolderPickerResult> FolderResults { get; } = [];

        internal Queue<Task<UiFolderPickerResult>> FolderTasks { get; } = [];

        internal List<UiSaveFilePickerRequest> SaveFileRequests { get; } = [];

        internal List<UiFilePickerRequest> FileRequests { get; } = [];

        internal Exception? FileSynchronousFailure { get; set; }

        internal List<UiConfirmationRequest> ConfirmationRequests { get; } = [];

        internal Queue<Task<UiDialogResult>> ConfirmationTasks { get; } = [];

        internal List<UiMessageRequest> MessageRequests { get; } = [];

        internal UiDialogResult ConfirmationResult { get; set; } = UiDialogResult.FromMessageBoxResult(MessageBoxResult.No);

        internal UiDialogResult MessageResult { get; set; } = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK);

        /// <summary>設定すると、通知の表示が窓口の例外（失敗したTask）で終わります。</summary>
        internal Exception? MessageFailure { get; set; }

        internal UiSaveFilePickerResult SaveFileResult { get; set; } = new(UiDialogStatus.CancelledByUser);

        internal UiFilePickerResult FileResult { get; set; } = new(UiDialogStatus.CancelledByUser);

        internal Type LastWindowType { get; private set; } = null!;

        internal Window LastCreatedWindow { get; private set; } = null!;

        internal Window LastWindowOwner { get; private set; } = null!;

        public Task<UiDialogResult> ShowMessageAsync(
            UiMessageRequest request,
            CancellationToken cancellationToken = default)
        {
            MessageRequests.Add(request);
            if (MessageFailure != null)
            {
                return Task.FromException<UiDialogResult>(MessageFailure);
            }
            return Task.FromResult(MessageResult);
        }

        public Task<UiDialogResult> ConfirmAsync(
            UiConfirmationRequest request,
            CancellationToken cancellationToken = default)
        {
            ConfirmationRequests.Add(request);
            if (ConfirmationTasks.Count > 0)
            {
                return ConfirmationTasks.Dequeue();
            }
            return Task.FromResult(ConfirmationResult);
        }

        public Task<UiWindowDialogResult<TResult>> ShowWindowAsync<TWindow, TResult>(
            UiWindowDialogRequest<TWindow, TResult> request,
            CancellationToken cancellationToken = default)
            where TWindow : Window
        {
            Assert.AreSame(ExpectedOwner, request.Owner);
            LastWindowOwner = request.Owner;
            LastWindowType = typeof(TWindow);
            TWindow created = request.CreateWindow();
            LastCreatedWindow = created;
            return Task.FromResult(new UiWindowDialogResult<TResult>(
                UiDialogStatus.ClosedByUser,
                request.CreateResult(created)));
        }

        public Task<UiFilePickerResult> PickFileAsync(
            UiFilePickerRequest request,
            CancellationToken cancellationToken = default)
        {
            FileRequests.Add(request);
            if (FileSynchronousFailure != null) { throw FileSynchronousFailure; }
            return Task.FromResult(FileResult);
        }

        public Task<UiFolderPickerResult> PickFolderAsync(
            UiFolderPickerRequest request,
            CancellationToken cancellationToken = default)
        {
            Assert.AreSame(ExpectedOwner, request.Owner);
            FolderRequests.Add(request);
            if (FolderTasks.Count > 0)
            {
                return FolderTasks.Dequeue();
            }
            if (FolderResults.Count > 0)
            {
                return Task.FromResult(FolderResults.Dequeue());
            }
            string path = folderPaths.Dequeue();
            return Task.FromResult(new UiFolderPickerResult(UiDialogStatus.Accepted, [path]));
        }

        public Task<UiSaveFilePickerResult> PickSaveFileAsync(
            UiSaveFilePickerRequest request,
            CancellationToken cancellationToken = default)
        {
            SaveFileRequests.Add(request);
            return Task.FromResult(SaveFileResult);
        }

        public Task<UiProgressResult> RunWithProgressAsync(
            UiProgressRequest request,
            Func<UiProgressContext, Task> operation,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class RecordingNativeWindowTitleBarGateway : INativeWindowTitleBarGateway
    {
        internal int ApplyCount { get; private set; }

        internal NativeWindowTitleBarAppearance LastAppearance { get; private set; }

        public void Apply(IntPtr windowHandle, NativeWindowTitleBarAppearance appearance)
        {
            Assert.AreNotEqual(IntPtr.Zero, windowHandle);
            ApplyCount++;
            LastAppearance = appearance;
        }
    }

    /// <summary>
    /// 設定画面の ShowWindowAsync を、窓を表示せずに未完了の Task で返す窓口です。呼出しの数と作った窓を記録し、
    /// 実際のシナリオの窓口が、モーダルから戻った後に未完了の Task を返しうることを表します。
    /// </summary>
    private sealed class PendingSettingsWindowDialogService : IUiDialogService
    {
        private readonly List<Action> completions = [];

        private readonly List<Action> cancellations = [];

        internal int CallCount { get; private set; }

        internal List<Window> CreatedWindows { get; } = [];

        public Task<UiWindowDialogResult<TResult>> ShowWindowAsync<TWindow, TResult>(
            UiWindowDialogRequest<TWindow, TResult> request,
            CancellationToken cancellationToken = default)
            where TWindow : Window
        {
            CallCount++;
            TWindow created = request.CreateWindow();
            CreatedWindows.Add(created);
            var completion = new TaskCompletionSource<UiWindowDialogResult<TResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
            completions.Add(() => completion.TrySetResult(
                new UiWindowDialogResult<TResult>(UiDialogStatus.ClosedByUser, request.CreateResult(created))));
            cancellations.Add(() => completion.TrySetCanceled());
            return completion.Task;
        }

        /// <summary>依頼の順番号の表示を、利用者が閉じた結果で完了させます。</summary>
        internal void CompletePending(int index) => completions[index]();

        /// <summary>依頼の順番号の表示を、取消で完了させます。</summary>
        internal void CancelPending(int index) => cancellations[index]();

        internal void CompleteAllPending()
        {
            foreach (Action completion in completions)
            {
                completion();
            }
        }

        public Task<UiDialogResult> ShowMessageAsync(UiMessageRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<UiDialogResult> ConfirmAsync(UiConfirmationRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<UiFilePickerResult> PickFileAsync(UiFilePickerRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<UiFolderPickerResult> PickFolderAsync(UiFolderPickerRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<UiSaveFilePickerResult> PickSaveFileAsync(UiSaveFilePickerRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<UiProgressResult> RunWithProgressAsync(UiProgressRequest request, Func<UiProgressContext, Task> operation, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class RecordingReleaseNotesDialogService : IUiDialogService
    {
        internal Window ExpectedOwner { get; set; } = null!;
        internal ReleaseNotesWindow? CreatedWindow { get; private set; }
        internal int WindowCount { get; private set; }

        public Task<UiWindowDialogResult<TResult>> ShowWindowAsync<TWindow, TResult>(UiWindowDialogRequest<TWindow, TResult> request, CancellationToken cancellationToken = default) where TWindow : Window
        {
            Assert.AreSame(ExpectedOwner, request.Owner);
            TWindow created = request.CreateWindow();
            CreatedWindow = created as ReleaseNotesWindow;
            Assert.IsNotNull(CreatedWindow);
            WindowCount++;
            return Task.FromResult(new UiWindowDialogResult<TResult>(UiDialogStatus.ClosedByUser, request.CreateResult(created)));
        }

        public Task<UiDialogResult> ShowMessageAsync(UiMessageRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<UiDialogResult> ConfirmAsync(UiConfirmationRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<UiFilePickerResult> PickFileAsync(UiFilePickerRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<UiFolderPickerResult> PickFolderAsync(UiFolderPickerRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<UiSaveFilePickerResult> PickSaveFileAsync(UiSaveFilePickerRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<UiProgressResult> RunWithProgressAsync(UiProgressRequest request, Func<UiProgressContext, Task> operation, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
