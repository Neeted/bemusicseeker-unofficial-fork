using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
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
using Ribbit.Media.Audio;
using static BeMusicSeeker.Tests.SettingsRootTestFixture;
using static BeMusicSeeker.Tests.SettingsWindowTestFixture;
using static BeMusicSeeker.TestSupport.Components.SettingsMediaTestFixture;
using static BeMusicSeeker.TestSupport.Wpf.SettingsStartupTestFixture;

namespace BeMusicSeeker.Tests;

/// <summary>受理済み設定操作と所有画面・アプリ終了の終端を検証します。</summary>
/// <remarks>共有 culture・theme・Bass 受付と composition 購読を使うため非並列にします。</remarks>
[TestClass]
[TestCategory("Windows.SettingsCompletion")]
[DoNotParallelize]
public sealed class SettingDialogOperationShutdownTests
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

    /// <summary>実ownerは設定担当から準備中・必須UI待ち・局所BMT待ちのTaskを直接取得し、実終端前に保存・runtime終了へ進みません。</summary>
    /// <remarks>実MainWindow・モーダル・compiled開始/BMTボタンとCloseを使用します。初回開始は初期化を始める時点で設定Windowを閉じるため、required-ui行はShellのCloseの前に設定Windowが閉鎖済みで、終了後に再表示・通知・失敗がないことも確かめます。BMT物理媒体の整合は局所BMT系列が分担し、ここは実P内のport終端を保持します。</remarks>
    [TestMethod]
    [DataRow("preparation")]
    [DataRow("required-ui")]
    [DataRow("local-bmt")]
    public void MainWindow_OwnerShutdownWaitsForAcceptedSettingsOperationBeforeRuntimeShutdown(string boundary)
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            string root = CreateTemporaryRoot(CaseWorkspace);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var lifetime = new SettingsOperationLifetime();
            Settings values = CreateValidCustomFolderSettings(root, [], TestSettingsFactory.OpenSettings(Path.Combine(root, "user.config")));
            string validSong = values.LR2SongDBPath;
            string oldBeatoraja = Path.Combine(root, "old-beatoraja");
            WriteBeatorajaRoot(oldBeatoraja, "old", ["old"], createScoreFiles: false);
            values.BeatorajaRootPath = oldBeatoraja;
            values.BeatorajaPlayerId = "old";
            values.BeatorajaScoreDbPath = BeatorajaConfigService.GetScoreDbPath(oldBeatoraja, "old");
            values.BeatorajaBmtTablePath = BeatorajaConfigService.GetTablePath(oldBeatoraja);
            values.EnableBeatorajaBmtOutput = boundary == "local-bmt";
            // 実activationを案内まで終え、後の設定モーダルは同じownerが表示します。
            values.LR2SongDBPath = string.Empty;
            values.Save();
            var session = new CountingSettingsEditSession(values) { PersistOwnedValues = true };
            var dialogs = new RecordingRootDialogService { ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.No) };
            var ui = new StartupCompletionTestFixture.CompletionUiScheduler(new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher));
            var failures = new List<Exception>();
            var composition = new ApplicationComposition(settingsEditSession: session, uiScheduler: ui, applicationLifetime: lifetime,
                reportSettingsApplyFailure: failures.Add, cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                settingsDialogService: new SettingsOperationDialogs(dialogs, window => PrepareSettingsModal(scope, window)), fileDbMutationDialogService: dialogs, runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(TestBmsFactory.MissingEverythingBridge),
                rootFileEnumerator: new FastRootFileEnumerator(), audioDeviceCatalog: new TestAudioDeviceCatalog(),
                dialogService: UndeclaredDialogs.Create());
            MainWindowViewModel owner = composition.CreateMainWindowViewModelForTest();
            Window? previousMain = Application.Current.MainWindow;
            MainWindow? main = null;
            SettingsWindow? settingsWindow = null;
            int settingsWindowCreations = 0;
            int messagesBeforeStart = 0;
            Task? operation = null;
            Task? interaction = null;
            var ownership = new MainWindowTestLifetime(owner, lifetime.ShutdownRequested.Task);
            Exception? bodyFailure = null;
            try
            {
                owner.SettingDialog.AttachPresentationPort(new RecordingSettingsDialogPresentationPort());
                TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.ShellActivationWorkflow.ActivateRenderedShell(() => { }, _ => { }, () => false), "settings-operation-initial-guidance");
                values.Commit((nameof(Settings.LR2SongDBPath), validSong));
                if (boundary == "preparation")
                {
                    new BmsLibraryDbGateway(composition.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), validSong).EnsureAppOwnedSchema();
                    string candidate = Path.Combine(root, "LeapCandidate");
                    Directory.CreateDirectory(candidate);
                    Directory.SetLastWriteTime(candidate, new DateTime(2024, 2, 29, 12, 0, 0));
                    using LR2SongDBExtended db = composition.DatabaseScope.OpenSongWrite(validSong);
                    db.CreateTable<LR2SongDB.song>(); db.CreateTable<LR2SongDB.folder>();
                    db.Insert(new LR2SongDB.folder { path = candidate + Path.DirectorySeparatorChar, type = 1, adddate = 0 });
                    dialogs.ConfirmationObservedAsync = () => { entered.TrySetResult(); return release.Task; };
                }
                if (boundary == "required-ui")
                {
                    ui.IsCompletionBoundary = () => !composition.OperationAdmission.IsActive && !composition.PlaylistOperationAdmission.IsActive
                        && owner.IsLibraryOperationInProgress && !owner.IsInitializationCompleted;
                    ui.Arm();
                }
                if (boundary == "local-bmt")
                {
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.InitializeAsync(), "settings-operation-bmt-initialization");
                    AwaitStartupBackgroundCompletionOnDispatcher(owner, "settings-operation-bmt-background-terminal");
                    owner.SettingDialog.Dispose();
                    var workspace = new SettingsOperationWorkspace(() => { entered.TrySetResult(); return release.Task; });
                    IUiDialogService schemaDialogs = UndeclaredDialogs.Create();
                    var dialog = new SettingsDialogViewModel(composition.DatabaseScope, owner, workspace, owner.PlaylistWorkspace, owner.PlayHistory, owner.LibraryFolderTree,
                        composition, owner.PlaybackPanel, owner.Lr2SongDbSyncWorkflow, session, new ApplicationDataUninstallWorkflowOwner(schemaDialogs, new Lr2ApplicationDataUninstallStore(composition.DatabaseScope)), schemaDialogs: schemaDialogs, reportApplyFailure: failures.Add,
                        applicationLifetime: lifetime, cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                        externalShellGateway: ExternalShellGatewayPolicy.Current, applicationPathSnapshot: ApplicationPathPolicy.Current,
                        audioDeviceCatalog: new TestAudioDeviceCatalog(), audioSettingsGateway: new SettingsAudioGateway(() => values),
                        audioDeviceTestWorkflow: AudioDeviceTestWorkflowTestFactory.Create(), uiScheduler: BeMusicSeeker.TestSupport.Components.TestUiScheduler.CreateDefault());
                    PropertyInfo settingDialogProperty = typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.SettingDialog))
                        ?? throw new AssertFailedException("設定ViewModelの接続プロパティがありません。");
                    settingDialogProperty.SetValue(owner, dialog);
                }
                BassAudioRuntime.Initialize();
                main = ownership.CreateWindow(() => new MainWindow(owner, created =>
                {
                    settingsWindow = created;
                    settingsWindowCreations++;
                    scope.PrepareForOwnedPresentation(created);
                    created.ContentRendered += (_, _) => created.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,
                        (Action)(() => interaction = ExerciseAsync(created)));
                }));
                scope.PrepareForOwnedPresentation(main);
                Application.Current.MainWindow = main;
                main.Show(); main.UpdateLayout();
                owner.SettingDialog.OpenCommand.Execute();
                Assert.IsNotNull(interaction);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(interaction, "settings-operation-owner-interaction");

                async Task ExerciseAsync(SettingsWindow presented)
                {
                    MainWindow shell = main ?? throw new AssertFailedException("ownerの表示前に設定操作を開始しました。");
                    try
                    {
                        if (boundary == "local-bmt")
                        {
                            ((TabControl)presented.FindName("settingsNavigation")).SelectedItem = presented.FindName("navigationPlayerIntegration");
                            TestUiDispatcherHost.ProcessQueuedPresentation();
                            FindDescendants<Button>(presented).Single(button => Equals(button.Tag, "confirm:bmt"))
                                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                        else
                        {
                            messagesBeforeStart = dialogs.MessageCount;
                            ((Button)presented.FindName("buttonOK")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                        operation = owner.SettingDialog.SettingsOperationCompletionTask;
                        Task arrival = boundary == "required-ui" ? ui.Entered.Task : entered.Task;
                        await TestUiDispatcherHost.AwaitNotificationAsync(arrival, operation, "accepted-settings-operation-boundary");
                        Assert.IsFalse(operation.IsCompleted);
                        // 初回開始は初期化を始める時点で設定画面を閉じ、必須UI待ちの間に画面は残りません。
                        if (boundary == "required-ui")
                        {
                            Assert.IsFalse(presented.IsVisible);
                            Assert.IsNull(presented.DataContext);
                        }
                        shell.Close();
                        await Task.Yield();
                        Assert.IsFalse(presented.IsVisible);
                        Assert.IsNull(presented.DataContext);
                        FieldInfo settingsWindowField = typeof(MainWindow).GetField("settingsWindow", BindingFlags.NonPublic | BindingFlags.Instance)
                            ?? throw new AssertFailedException("設定Windowの所有フィールドがありません。");
                        Assert.IsNull(settingsWindowField.GetValue(shell));
                        Assert.IsFalse(operation.IsCompleted);
                        Assert.IsFalse(shell.CloseCompletion.IsCompleted);
                        Assert.AreEqual(0, session.SaveCount);
                        Assert.IsFalse(lifetime.ShutdownRequested.Task.IsCompleted);
                        Assert.IsFalse(BassAudioRuntime.OperationGate.AdmissionClosed);
                        release.TrySetResult(); ui.Release.TrySetResult();
                        await operation;
                        await shell.CloseCompletion;
                        Assert.IsTrue(lifetime.ShutdownRequested.Task.IsCompleted);
                        Assert.IsTrue(session.SaveCount > 0);
                        if (boundary == "required-ui")
                        {
                            // 終了の要求は設定画面の再表示にも通知にも読み替えません。
                            Assert.AreEqual(1, settingsWindowCreations);
                            Assert.AreEqual(0, failures.Count);
                            Assert.AreEqual(messagesBeforeStart, dialogs.MessageCount);
                        }
                    }
                    finally { release.TrySetResult(); ui.Release.TrySetResult(); }
                }
            }
            catch (Exception failure) { bodyFailure = failure; throw; }
            finally
            {
                release.TrySetResult(); ui.Release.TrySetResult();
                try
                {
                    if (operation != null) { TestUiDispatcherHost.AwaitTaskOnDispatcher(operation, "settings-operation-terminal-cleanup"); }
                    if (interaction != null) { TestUiDispatcherHost.AwaitTaskOnDispatcher(interaction, "settings-operation-interaction-cleanup"); }
                }
                finally
                {
                    settingsWindow?.CloseForOwnerShutdown();
                    ownership.DisposeAfterBodyFailure(bodyFailure);
                    Application.Current.MainWindow = previousMain;
                    Directory.Delete(root, recursive: true);
                }
            }
        });
    }

    /// <summary>手動同期の実受付でSettingsモーダルだけが先に閉じても、MainWindowは引き継いだ実Taskの終端まで終了・保存・runtime終了を待ちます。</summary>
    /// <remarks>実MainWindow・実モーダル・実ボタン/確認・通常owner/実LR2受付を接続します。実同期完了後のruntime返却だけを保持し、library自身の終了待ちによってSettings Taskの引継ぎ欠落が隠れない条件にします。</remarks>
    [TestMethod]
    public void MainWindow_ManualResyncModalClosesBeforeTaskAndShellShutdownJoinsTransferredOperation()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            var lifetime = new SettingsOperationLifetime();
            CountingSettingsEditSession? session = null;
            using var fixture = new StartupCompletionTestFixture.CompletionFixture(lr2Mode: true, lifetime: lifetime, rootFileEnumerator: new FastRootFileEnumerator(),
                settingsSessionFactory: values =>
                {
                    values.Save();
                    return session = new CountingSettingsEditSession(values) { PersistOwnedValues = true };
                });
            CountingSettingsEditSession settingsSession = session ?? throw new AssertFailedException("設定sessionが構成されていません。");
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var actualRuntime = new BmsLr2SongDbSyncWorkflowRuntime(() => fixture.Library, () => fixture.Playlist, () => fixture.Settings.OperationModeLR2DB);
            var terminalRuntime = new SettingsOperationTerminalRuntime(actualRuntime, entered, release.Task);
            MainWindowViewModel owner = fixture.Owner;
            Window? previousMain = Application.Current.MainWindow;
            SettingsWindow? settingsWindow = null;
            Window? confirmationWindow = null;
            Exception? confirmationFailure = null;
            Task? operation = null;
            Exception? bodyFailure = null;
            var ownership = new MainWindowTestLifetime(owner, lifetime.ShutdownRequested.Task);
            try
            {
                Assert.AreEqual(string.Empty, SettingsDeficiency.FormatDiagnostic(owner.SettingDialog.BuildDeficiencies()));
                fixture.OptionalRelease.TrySetResult();
                Task initialization = owner.ShellActivationWorkflow.ActivateRenderedShell(() => { }, _ => { }, () => false);
                fixture.Track(initialization);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(initialization, "manual-resync-shell-initialization");
                Assert.IsTrue(owner.IsInitializationCompleted && owner.HasActiveLibraryProfile);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(fixture.WaitForBackgroundTerminalAsync(), "manual-resync-shell-background-terminal");
                // このcaseは元Ownerを持つ実確認モーダルとOKボタンの応答まで観測します。
                fixture.Dialogs.SettingsModalScopeFactory = window => PrepareSettingsModal(scope, window);
                fixture.Dialogs.ConfirmationObservedAsync = request => new UiDialogCoordinator(new UiDialogOwnerResolver(), window =>
                {
                    scope.PrepareForOwnedPresentation(window);
                    return UiDialogOwnerResolver.PushActiveModal(window);
                }).ConfirmAsync(request);
                owner.SettingDialog.Dispose();
                IUiDialogService schemaDialogs = UndeclaredDialogs.Create();
                var dialog = new SettingsDialogViewModel(fixture.Composition.DatabaseScope, owner, owner.PlaylistWorkspace, owner.PlaylistWorkspace, owner.PlayHistory, owner.LibraryFolderTree,
                    fixture.Composition, owner.PlaybackPanel, new Lr2SongDbSyncWorkflowOwner(terminalRuntime), settingsSession, new ApplicationDataUninstallWorkflowOwner(schemaDialogs, new Lr2ApplicationDataUninstallStore(fixture.Composition.DatabaseScope)), schemaDialogs: schemaDialogs,
                    applicationLifetime: lifetime, cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                    externalShellGateway: ExternalShellGatewayPolicy.Current, applicationPathSnapshot: fixture.Composition.ApplicationPathSnapshot,
                    audioDeviceCatalog: new TestAudioDeviceCatalog(), audioSettingsGateway: new SettingsAudioGateway(() => fixture.Settings),
                    audioDeviceTestWorkflow: AudioDeviceTestWorkflowTestFactory.Create(), uiScheduler: BeMusicSeeker.TestSupport.Components.TestUiScheduler.CreateDefault());
                PropertyInfo settingDialogProperty = typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.SettingDialog))
                    ?? throw new AssertFailedException("設定ViewModelの接続プロパティがありません。");
                settingDialogProperty.SetValue(owner, dialog);
                BassAudioRuntime.Initialize();
                MainWindow main = ownership.CreateWindow(() => new MainWindow(owner, created =>
                {
                    settingsWindow = created;
                    scope.PrepareForOwnedPresentation(created);
                    created.ContentRendered += (_, _) => created.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, (Action)(() =>
                    {
                        ((TabControl)created.FindName("settingsNavigation")).SelectedItem = created.FindName("navigationPlayerIntegration");
                        created.UpdateLayout();
                        // 実確認のモーダルloopで既存OKボタンを承認します。物理入力やフォーカスは使いません。
                        created.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, (Action)(() =>
                        {
                            try
                            {
                                confirmationWindow = Application.Current.Windows.OfType<Window>()
                                    .Single(window => window.IsVisible && ReferenceEquals(window.Owner, created));
                                FindDescendants<Button>(confirmationWindow).Single(button => Equals(button.Content, "OK"))
                                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            }
                            catch (Exception failure) { confirmationFailure = failure; confirmationWindow?.Close(); created.CloseForOwnerShutdown(); }
                        }));
                        FindDescendants<Button>(created).Single(button => Equals(button.Content, Resources.Lr2_song_db_sync_data_resync))
                            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        operation = owner.SettingDialog.SettingsOperationCompletionTask;
                    }));
                }));
                scope.PrepareForOwnedPresentation(main);
                Application.Current.MainWindow = main;
                main.Show(); main.UpdateLayout();
                int savesBefore = settingsSession.SaveCount;
                owner.SettingDialog.OpenCommand.Execute();
                // Executeの復帰はShowDialogとMainWindowのfinallyを通過した後です。この後で初めてShellを閉じます。
                Assert.IsNull(confirmationFailure);
                Assert.IsNotNull(confirmationWindow);
                Assert.IsNotNull(settingsWindow);
                Assert.IsNotNull(operation);
                Assert.AreEqual(SettingsWindowCloseReason.ManualResync, settingsWindow.CloseReason);
                Assert.IsFalse(settingsWindow.IsVisible);
                Assert.IsNull(settingsWindow.DataContext);
                Assert.AreSame(operation, owner.SettingDialog.SettingsOperationCompletionTask);
                Assert.IsFalse(owner.SettingDialog.IsSettingsOperationAvailable);
                Assert.IsTrue(owner.SettingDialog.IsEditCancellationEnabled, "自動閉鎖後も同じTaskを保持し、通常の再表示・閉鎖は実操作の終端と分けます。");
                TestUiDispatcherHost.AwaitTaskOnDispatcher(TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, operation,
                    "manual-resync-runtime-return-gate"), "manual-resync-runtime-return-gate");
                Assert.IsTrue(terminalRuntime.WasAccepted);
                Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
                Assert.IsFalse(fixture.Composition.PlaylistOperationAdmission.IsActive);
                Assert.IsFalse(operation.IsCompleted);
                main.Close();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.ShellShutdownWorkflow.RequestWindowCloseAsync(), "manual-resync-shell-preparation-terminal");
                Assert.IsTrue(owner.ShellShutdownWorkflow.IsShutdownPrepared);
                // UI上の同期呼出しだけでは終了用Dispatcher操作がまだ始まらないため、実際に配送を進めます。
                TestUiDispatcherHost.AwaitTaskOnDispatcher(main.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task,
                    "manual-resync-shell-terminal-dispatch");
                Assert.IsFalse(main.CloseCompletion.IsCompleted);
                Assert.IsFalse(lifetime.ShutdownRequested.Task.IsCompleted);
                Assert.IsFalse(BassAudioRuntime.OperationGate.AdmissionClosed);
                Assert.AreEqual(savesBefore, settingsSession.SaveCount);
                release.TrySetResult();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(operation, "manual-resync-transferred-task-terminal");
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(main.CloseCompletion, "manual-resync-shell-terminal");
                Assert.IsTrue(lifetime.ShutdownRequested.Task.IsCompleted);
                Assert.IsTrue(settingsSession.SaveCount > savesBefore);
            }
            catch (Exception failure) { bodyFailure = failure; throw; }
            finally
            {
                release.TrySetResult(); fixture.OptionalRelease.TrySetResult();
                try
                {
                    if (confirmationWindow?.IsVisible == true) { confirmationWindow.Close(); }
                    if (operation != null) { TestUiDispatcherHost.AwaitTaskOnDispatcher(operation, "manual-resync-shell-cleanup-operation"); }
                }
                finally
                {
                    settingsWindow?.CloseForOwnerShutdown();
                    ownership.DisposeAfterBodyFailure(bodyFailure);
                    Application.Current.MainWindow = previousMain;
                }
            }
        });
    }

    /// <summary>設定モーダルの表示中の登録を表示範囲へ接続します。MainWindowの生成フックで準備済みのWindowは再登録しません。</summary>
    private static IDisposable PrepareSettingsModal(TestWindowPresentationScope scope, Window window)
    {
        if (!TestWindowPresentationScope.IsPrepared(window)) { scope.PrepareForOwnedPresentation(window); }
        return UiDialogOwnerResolver.PushActiveModal(window);
    }

    /// <summary>この終了検査の設定モーダルだけを実表示し、確認待機などの既存観測は同じ記録窓口に残します。</summary>
    private sealed class SettingsOperationDialogs(RecordingRootDialogService recorded, Func<Window, IDisposable> modalScopeFactory) : IUiDialogService
    {
        /// <summary>設定Windowと終了理由の型組だけを実owner・モーダル寿命へ接続します。</summary>
        public Task<UiWindowDialogResult<TResult>> ShowWindowAsync<TWindow, TResult>(
            UiWindowDialogRequest<TWindow, TResult> request, CancellationToken cancellationToken = default) where TWindow : Window
            => typeof(TWindow) == typeof(SettingsWindow) && typeof(TResult) == typeof(SettingsWindowCloseReason)
                ? new UiDialogCoordinator(new UiDialogOwnerResolver(), modalScopeFactory).ShowWindowAsync(request, cancellationToken)
                : recorded.ShowWindowAsync(request, cancellationToken);

        /// <summary>通知の記録と固定応答を既存窓口へ渡します。</summary>
        public Task<UiDialogResult?> ShowMessageAsync(UiMessageRequest request, CancellationToken cancellationToken = default)
            => recorded.ShowMessageAsync(request, cancellationToken);

        /// <summary>確認要求を既存の受理済み操作gateへ渡します。</summary>
        public Task<UiDialogResult> ConfirmAsync(UiConfirmationRequest request, CancellationToken cancellationToken = default)
            => recorded.ConfirmAsync(request, cancellationToken);

        /// <summary>ファイル選択の既存応答契約を維持します。</summary>
        public Task<UiFilePickerResult> PickFileAsync(UiFilePickerRequest request, CancellationToken cancellationToken = default)
            => recorded.PickFileAsync(request, cancellationToken);

        /// <summary>フォルダ選択の既存記録と応答契約を維持します。</summary>
        public Task<UiFolderPickerResult> PickFolderAsync(UiFolderPickerRequest request, CancellationToken cancellationToken = default)
            => recorded.PickFolderAsync(request, cancellationToken);

        /// <summary>保存先選択の既存非対応契約を維持します。</summary>
        public Task<UiSaveFilePickerResult> PickSaveFileAsync(UiSaveFilePickerRequest request, CancellationToken cancellationToken = default)
            => recorded.PickSaveFileAsync(request, cancellationToken);

        /// <summary>進捗表示の既存非対応契約を維持します。</summary>
        public Task<UiProgressResult> RunWithProgressAsync(UiProgressRequest request, Func<UiProgressContext, Task> operation,
            CancellationToken cancellationToken = default)
            => recorded.RunWithProgressAsync(request, operation, cancellationToken);
    }

    /// <summary>実LR2処理と両受付の解放を終えた後の返却Taskだけを保持し、Shellが独立に所有するSettings Taskの待機を識別します。</summary>
    private sealed class SettingsOperationTerminalRuntime(ILr2SongDbSyncWorkflowRuntime actual, TaskCompletionSource entered, Task release) : ILr2SongDbSyncWorkflowRuntime
    {
        public bool IsLr2ModeEnabled => actual.IsLr2ModeEnabled;
        public bool IsLibraryAvailable => actual.IsLibraryAvailable;
        internal bool WasAccepted { get; private set; }
        public async Task<bool> QueueAsync(string reason, bool force, bool prepareGeneratedData = false,
            LibraryFileInitializationResult? initializationResult = null, LibraryFileMutationCapability? capability = null,
            bool acceptedBackground = false, bool includeBuiltinGeneratedData = false, LibraryFileMutationCapability? playlistCapability = null,
            Lr2SongDbSyncPreparedDataSurface? preparedSurface = null, OperationProgressRequest? originatingRequest = null,
            BmsLibraryOptionsSnapshot? optionsSnapshot = null, Action<bool>? admissionResult = null)
        {
            bool accepted = await actual.QueueAsync(reason, force, prepareGeneratedData, initializationResult,
                capability, acceptedBackground, includeBuiltinGeneratedData, playlistCapability, preparedSurface, originatingRequest,
                optionsSnapshot, value => { WasAccepted = value; admissionResult?.Invoke(value); });
            if (accepted) { entered.TrySetResult(); await release; }
            return accepted;
        }
        public Task SyncExternalFolderRowsForCustomFolderOutputBaseChangeAsync(string reason,
            LibraryFileMutationCapability? capability = null, LibraryFileMutationCapability? playlistCapability = null)
            => actual.SyncExternalFolderRowsForCustomFolderOutputBaseChangeAsync(reason, capability, playlistCapability);
    }

    private sealed class SettingsOperationLifetime : IApplicationLifetimePort
    {
        internal TaskCompletionSource ShutdownRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsFirstStartup => false;
        public void CompleteFirstStartup() { }
        public void MarkCoordinatedShutdownStarted(string reason) { }
        public void ExitForUnrestoredDestination(Exception failure) => throw new InvalidOperationException("Unexpected exit", failure);
        /// <summary>テストが所有する一時入力は各fixtureで回収し、アプリ全体の回収を行いません。</summary>
        public Task CompleteTemporaryDirectoriesAsync(Action<string, Exception> logWarning) => Task.CompletedTask;

        /// <summary>テスト用の寿命は、フォールバックなしで確定済みの管理ルートを返します。</summary>
        public Task<BeMusicSeeker.Runtime.TemporaryDirectoryResolution> GetTemporaryDirectoryResolutionAsync() => BeMusicSeeker.TestSupport.Components.TestApplicationContext.CompletedResolution;

        public void RequestShutdown() => ShutdownRequested.TrySetResult();
        public Task RestartApplicationAsync() => Task.CompletedTask;
    }

    private sealed class SettingsOperationWorkspace(Func<Task> export) : ISettingsDialogWorkspacePort
    {
        public Task PublishOutputSettingsHeadersAsync(CustomFolderOutputSettingsSnapshot previous) => Task.CompletedTask;

        public bool HasPlaylistTables => true;
        public long PlaylistCatalogVersion => 0;
        public IReadOnlyList<PlaylistTablePresentationSnapshot> CapturePlaylistPresentationSnapshots() => [];
        public bool HasUnimportedBeatorajaTableUrlsForBmtOutputGuide(string root) => false;
        public void SchedulePlaylistUrlCompletionRefresh(string reason) { }
        public async Task<BeatorajaBmtPreparation> PrepareBeatorajaBmtSettingsAsync(BeatorajaBmtOptionsSnapshot previous, BeatorajaBmtOptionsSnapshot target, LibraryFileMutationCapability capability)
        {
            await export();
            return new(previous, target, [], []);
        }

        public Task CompleteBeatorajaBmtSettingsAsync(BeatorajaBmtPreparation preparation, LibraryFileMutationCapability capability)
            => Task.CompletedTask;

        public Task RunWithPlaylistOperationNotificationsAsync(Func<Task> operation, string name) => operation();
        public event EventHandler<PlaylistCatalogChangedEventArgs> PlaylistCatalogChanged { add { } remove { } }
    }
}
