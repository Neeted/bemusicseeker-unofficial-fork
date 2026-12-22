using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
using Livet.Commands;
using NLog;
using NLog.Config;
using NLog.Targets;
using Ribbit.Logging;
using static BeMusicSeeker.TestSupport.Components.PlaybackPanelTestSupport;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class PlaybackPanelViewModelTests
{
    private readonly BeMusicSeeker.Properties.Settings testSettings = TestSettingsFactory.CreateIsolatedSettings();

    private static void FlushSettings(Settings settings, bool expectedSuccess = true)
    {
        Task<bool> flush = settings.Deferred.FlushAsync();
        TestUiDispatcherHost.AwaitTaskOnDispatcher(flush, "playback-settings-flush");
        Assert.AreEqual(expectedSuccess, flush.GetAwaiter().GetResult());
    }

    /// <summary>再生設定の小節移動で一時停止中の再生位置を変え、ボタンで指定したA・B点を有効にすると範囲外からA点に戻ります。</summary>
    /// <remarks>実Popupのボタンとチェックから内蔵プレイヤーまでの接続を確認します。小節境界・反復条件の組合せはCoreの再生テストが扱います。</remarks>
    [TestMethod]
    [DoNotParallelize]
    public void PlaybackPanelView_PracticeControlsApplyLoopAndMeasureNavigation()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "practice.bms", 30, 4);
        File.AppendAllText(path, "#00111:0001\n");
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            InternalBMSAutoPlayerSoundOnly player = PlaybackPracticeTestSupport.CreatePlayer();
            var rows = new MainChartListViewModel { Rows = new List<object> { ChartTestValues.Empty() with { Path = path } } };
            var settings = new InMemoryPlaybackSettingsStore();
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with { SeekDisplay = PlaybackViewerSeekDisplay.Standard });
            var panel = new PlaybackPanelViewModel(player,
                new WpfPlaybackUiDispatcher(new WpfUiScheduler(() => TestUiDispatcherHost.Dispatcher)),
                new MainChartListPlaybackQueue(rows), settings, new FakePlaybackDialogService(),
                _ => Assert.Fail("再生失敗"), new ChartFileOperationSynchronizer());
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 800, Height = 360, ShowInTaskbar = false };
            var playbackSettings = (Button)view.FindName("playerSettingsButton");
            var menu = (Popup)view.FindName("playerSettingsPopup");
            var setA = (Button)view.FindName("playerPracticeSetAButton");
            var setB = (Button)view.FindName("playerPracticeSetBButton");
            var loop = (CheckBox)view.FindName("playerPracticeLoopCheckBox");
            var previous = (Button)view.FindName("playerPracticePreviousMeasureButton");
            var next = (Button)view.FindName("playerPracticeNextMeasureButton");

            static void Invoke(Button button)
            {
                ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
                TestUiDispatcherHost.ProcessQueuedBackground();
                TestUiDispatcherHost.ProcessQueuedPresentation();
            }

            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                scope.TrackPopup(menu);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "practice-start");
                Invoke(playbackSettings);
                Assert.IsFalse(next.IsEnabled, "再生中は小節移動を操作できません。");

                panel.TogglePause();
                panel.CurrentlyPlayingTime = TimeSpan.FromSeconds(1);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Invoke(next);
                Assert.AreEqual(TimeSpan.FromSeconds(8), panel.CurrentlyPlayingTime);
                Invoke(previous);
                Assert.AreEqual(TimeSpan.Zero, panel.CurrentlyPlayingTime);

                Invoke(next);
                Invoke(setA);
                Invoke(next);
                Invoke(setB);
                Assert.AreEqual(TimeSpan.FromSeconds(16), panel.LoopEnd);
                panel.CurrentlyPlayingTime = TimeSpan.FromSeconds(24);
                ((IToggleProvider)new ToggleButtonAutomationPeer(loop)).Toggle();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(panel.IsPracticeLoopEnabled);
                Assert.AreEqual(TimeSpan.FromSeconds(8), panel.CurrentlyPlayingTime);
                Assert.IsTrue(panel.IsPaused);
            }
            finally
            {
                try
                {
                    menu.IsOpen = false;
                    panel.BeginShutdown();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.CloseForShutdown(), "practice-shutdown");
                }
                finally
                {
                    view.DisposePlayerHost();
                    window.Content = null;
                    window.Close();
                    Livet.DispatcherHelper.UIDispatcher = previousDispatcher;
                }
            }
        });
    }

    /// <summary>再生設定ボタンを一度押して開いた実設定面で、音量とREPEATを続けて変更でき、チェック表示と設定が同期します。マウス終端と終了開始で最終音量を保存します。</summary>
    /// <remarks>実コントロールの入力とBindingを観測します。実クリックとEscでの開閉はDesktop、音声runtimeへの接続は設定画面とAudioContractsで確認します。</remarks>
    [TestMethod]
    [DoNotParallelize]
    public void PlaybackPanelView_VolumeMenuCommitsOnMouseCompletionAndShutdown()
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool workspaceDisposed = false;
        void DisposeWorkspace()
        {
            if (workspaceDisposed) { return; }
            workspaceDisposed = true;
            workspace.Dispose();
        }
        try
        {
            TestUiDispatcherHost.RunWindowTest(scope =>
            {
                Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
                Livet.DispatcherHelper.UIDispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                string directory = workspace.RootDirectory;
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, "user.config");
                Settings values = TestSettingsFactory.OpenSettings(path);
                values.uBMplayVolume = 50;
                values.RepeatPlayMode = false;
                values.Save();
                var player = new FakeBmsPlayer();
                PlaybackPanelViewModel panel = CreatePanel(testSettings, player, new SettingsPlaybackSettingsStore(() => values));
                var view = new PlaybackPanelView { DataContext = panel };
                var window = new Window { Content = view, Width = 640, Height = 360, ShowInTaskbar = false };
                var playbackSettings = (Button)view.FindName("playerSettingsButton");
                var menu = (Popup)view.FindName("playerSettingsPopup");
                try
                {
                    scope.ShowAndWaitForContentRendered(window);
                    playbackSettings.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, playbackSettings));
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.IsTrue(menu.IsOpen);
                    var slider = (Slider)view.FindName("playerVolumeSlider");
                    var repeat = (CheckBox)view.FindName("playerRepeatCheckBox");
                    slider.SetCurrentValue(Slider.ValueProperty, 37d);
                    Assert.AreEqual(37, panel.PlayerVolume);
                    Assert.AreEqual(50, values.uBMplayVolume);
                    Assert.AreEqual(37, player.LastVolume);
                    slider.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0,
                        System.Windows.Input.MouseButton.Left)
                    { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent });
                    Assert.AreEqual(37, values.uBMplayVolume);
                    FlushSettings(values);
                    Assert.AreEqual(37, TestSettingsFactory.OpenSettings(path).uBMplayVolume);
                    ((IToggleProvider)new ToggleButtonAutomationPeer(repeat)).Toggle();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.IsTrue(menu.IsOpen);
                    Assert.AreEqual(true, repeat.IsChecked);
                    Assert.IsTrue(values.RepeatPlayMode);
                    slider.SetCurrentValue(Slider.ValueProperty, 44d);
                    Assert.AreEqual(37, values.uBMplayVolume);
                    panel.BeginShutdown();
                    FlushSettings(values);
                    Assert.AreEqual(44, TestSettingsFactory.OpenSettings(path).uBMplayVolume);
                }
                finally
                {
                    try
                    {
                        menu.IsOpen = false;
                        TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.CloseForShutdown(), "main-volume-terminal");
                        view.DisposePlayerHost();
                        window.Content = null;
                        window.Close();
                        DisposeWorkspace();
                    }
                    finally { Livet.DispatcherHelper.UIDispatcher = previousDispatcher; }
                }
            });
        }
        finally { DisposeWorkspace(); }
    }

    /// <summary>内蔵の実再生設定から速度・音程・連動を操作し、刻みのない実効値と丸めた表示、解除後の保持、音量の操作終端での保存を確認します。</summary>
    /// <remarks>実PopupでSliderの双方向Binding、CheckBoxと音量の完了イベントを動かします。保存結果は独立に設定を開いて確認し、音声出力は既存の代替を使います。</remarks>
    [TestMethod]
    [DoNotParallelize]
    public void PlaybackPanelView_InternalAudioMenuAdjustsControlsAndCommitsBusVolumes()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("user.config");
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            Settings settings = TestSettingsFactory.OpenSettings(path);
            settings.Commit((nameof(Settings.uBMplayVolume), 38),
                (nameof(Settings.InternalPlayerKeyVolume), 67), (nameof(Settings.InternalPlayerBgmVolume), 82));
            var panel = new PlaybackPanelViewModel(PlaybackPracticeTestSupport.CreatePlayer(), new ImmediatePlaybackUiDispatcher(),
                new MainChartListPlaybackQueue(new MainChartListViewModel()), new SettingsPlaybackSettingsStore(() => settings),
                new FakePlaybackDialogService(), _ => Assert.Fail("再生失敗"), new ChartFileOperationSynchronizer());
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 640, Height = 360, ShowInTaskbar = false };
            var popup = (Popup)view.FindName("playerSettingsPopup");
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                scope.TrackPopup(popup);
                var button = (Button)view.FindName("playerSettingsButton");
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(popup.IsOpen);

                var master = (Slider)view.FindName("playerVolumeSlider");
                var key = (Slider)view.FindName("playerKeyVolumeSlider");
                var bgm = (Slider)view.FindName("playerBgmVolumeSlider");
                var speed = (Slider)view.FindName("playerPlaybackSpeedSlider");
                var pitch = (Slider)view.FindName("playerPlaybackPitchSlider");
                Slider.IncreaseSmall.Execute(null, master);
                Assert.AreEqual(39, panel.PlayerVolume);
                Slider.MinimizeValue.Execute(null, speed);
                Assert.AreEqual(0.50, panel.PlaybackSpeed, 0.001);
                Slider.IncreaseSmall.Execute(null, speed);
                Assert.AreEqual(0.55, panel.PlaybackSpeed, 0.001);
                Slider.MaximizeValue.Execute(null, speed);
                Assert.AreEqual(2.00, panel.PlaybackSpeed, 0.001);
                Slider.MinimizeValue.Execute(null, pitch);
                Assert.AreEqual(-12d, panel.PlaybackPitch);
                Slider.IncreaseSmall.Execute(null, pitch);
                Assert.AreEqual(-11d, panel.PlaybackPitch);
                Slider.MaximizeValue.Execute(null, pitch);
                Assert.AreEqual(12d, panel.PlaybackPitch);

                var link = (CheckBox)view.FindName("playerLinkSpeedAndPitchCheckBox");
                var speedValue = (TextBlock)view.FindName("playerPlaybackSpeedValue");
                var pitchValue = (TextBlock)view.FindName("playerPlaybackPitchValue");
                var toggleLink = (IToggleProvider)new ToggleButtonAutomationPeer(link);
                Assert.AreEqual(false, link.IsChecked);
                speed.SetCurrentValue(Slider.ValueProperty, 1.10d);
                toggleLink.Toggle();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(true, link.IsChecked);
                Assert.IsTrue(settings.InternalPlayerLinkSpeedAndPitch);
                Assert.AreEqual(1.10d, panel.PlaybackSpeed, 1e-12);
                Assert.AreEqual(1.6500422849992202d, panel.PlaybackPitch, 1e-12);
                Assert.AreEqual(panel.PlaybackPitch, pitch.Value, 1e-12);
                string pitchSeparator = pitchValue.Language.GetSpecificCulture().NumberFormat.NumberDecimalSeparator;
                Assert.AreEqual($"+1{pitchSeparator}65", pitchValue.Text);

                pitch.SetCurrentValue(Slider.ValueProperty, 0d);
                Slider.IncreaseSmall.Execute(null, pitch);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(1d, panel.PlaybackPitch);
                Assert.AreEqual(1.0594630943592953d, panel.PlaybackSpeed, 1e-12);
                Assert.AreEqual(panel.PlaybackSpeed, speed.Value, 1e-12);
                string speedSeparator = speedValue.Language.GetSpecificCulture().NumberFormat.NumberDecimalSeparator;
                Assert.AreEqual($"1{speedSeparator}06×", speedValue.Text);

                toggleLink.Toggle();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(false, link.IsChecked);
                Assert.IsFalse(settings.InternalPlayerLinkSpeedAndPitch);
                Slider.DecreaseSmall.Execute(null, pitch);
                Assert.AreEqual(0d, panel.PlaybackPitch);
                Assert.AreEqual(1.0594630943592953d, panel.PlaybackSpeed, 1e-12);
                Assert.AreEqual(panel.PlaybackSpeed, speed.Value, 1e-12);

                FileAttributes attributes = File.GetAttributes(path);
                File.SetAttributes(path, attributes | FileAttributes.ReadOnly);
                try
                {
                    toggleLink.Toggle();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    FlushSettings(settings, expectedSuccess: false);
                    Assert.IsTrue(settings.Deferred.HasFailure);
                    Assert.AreEqual(true, link.IsChecked);
                    Assert.AreEqual(1d, pitch.Value, 1e-12);
                    Assert.AreEqual(1.0594630943592953d, speed.Value, 1e-12);
                }
                finally { File.SetAttributes(path, attributes); }
                FlushSettings(settings);
                Assert.IsTrue(TestSettingsFactory.OpenSettings(path).InternalPlayerLinkSpeedAndPitch);

                key.SetCurrentValue(Slider.ValueProperty, 43d);
                Assert.AreEqual(43, panel.KeyVolume);
                Assert.AreEqual(67, settings.InternalPlayerKeyVolume);
                key.RaiseEvent(new DragCompletedEventArgs(0, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
                Assert.AreEqual(43, settings.InternalPlayerKeyVolume);
                Assert.IsTrue(popup.IsOpen);

                Slider.DecreaseSmall.Execute(null, bgm);
                Assert.AreEqual(81, panel.BgmVolume);
                Assert.AreEqual(82, settings.InternalPlayerBgmVolume);
                PresentationSource source = PresentationSource.FromVisual(bgm) ?? throw new AssertFailedException("再生設定が表示されていません。");
                bgm.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Left) { RoutedEvent = Keyboard.PreviewKeyUpEvent });
                Assert.AreEqual(81, settings.InternalPlayerBgmVolume);
                Assert.IsTrue(popup.IsOpen);

                // ホイールの1段階は操作の終端と同じで、閉じる・フォーカス移動なしで保存値が新しい値になる。
                Assert.IsTrue(SliderWheelBehavior.Step(bgm, 120, hasKeyboardFocus: true));
                Assert.AreEqual(82, panel.BgmVolume);
                Assert.AreEqual(82, settings.InternalPlayerBgmVolume);
                Assert.IsTrue(popup.IsOpen);

                bgm.SetCurrentValue(Slider.ValueProperty, 57d);
                Assert.AreEqual(57, panel.BgmVolume);
                Assert.AreEqual(82, settings.InternalPlayerBgmVolume);
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                EventHandler onClosed = (_, _) => closed.TrySetResult();
                popup.Closed += onClosed;
                try
                {
                    button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
                    // IsOpen の変更後に HWND が閉じ、Closed で音量が確定します。
                    TestUiDispatcherHost.AwaitPresentationOnDispatcher(closed.Task, "playback-audio-menu-closed");
                }
                finally { popup.Closed -= onClosed; }
                Assert.IsFalse(popup.IsOpen);
                FlushSettings(settings);
                Settings saved = TestSettingsFactory.OpenSettings(path);
                Assert.AreEqual(39, saved.uBMplayVolume);
                Assert.AreEqual(43, saved.InternalPlayerKeyVolume);
                Assert.AreEqual(57, saved.InternalPlayerBgmVolume);
            }
            finally
            {
                try
                {
                    popup.IsOpen = false;
                    panel.BeginShutdown();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.CloseForShutdown(), "playback-audio-controls-shutdown");
                }
                finally
                {
                    try { view.DisposePlayerHost(); }
                    finally
                    {
                        try
                        {
                            window.Content = null;
                            window.Close();
                        }
                        finally { Livet.DispatcherHelper.UIDispatcher = previousDispatcher; }
                    }
                }
            }
        });
    }

    /// <summary>停止中に確定した次回BMIIDXViewへ明示開始すると、旧playerの解放中にDispatcherが動いても面要求を失わず、通常配置で実効面と保存状態を一回切り替えます。</summary>
    /// <remarks>実owner・View・DispatcherとBMIIDXViewを接続し、processとwindow操作だけを既存gatewayで代替します。旧Closeの待機中に実UI操作を回収し、要求Taskと面callback自身、後置したUI操作の終端を別々に待ちます。共有WPF資源を回収まで所有するため非並列です。</remarks>
    [TestMethod]
    [DoNotParallelize]
    [DataRow(true)]
    [DataRow(false)]
    public void SurfaceRequest_PendingPlayerReplacementSelectsAvailableSurface(bool playButton)
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool workspaceDisposed = false;
        void DisposeWorkspace()
        {
            if (workspaceDisposed) { return; }
            workspaceDisposed = true;
            workspace.Dispose();
        }
        try
        {
            TestUiDispatcherHost.RunWindowTest(scope =>
            {
                string directory = workspace.RootDirectory;
                string path = Path.Combine(directory, "chart.bms");
                File.WriteAllText(path, "#TITLE 次回方式の明示再生");
                var closeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseClose = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var surfaceReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var previous = new PreloadBmsPlayer
                {
                    CloseCompletion = () => { closeEntered.TrySetResult(); return releaseClose.Task; }
                };
                var processGateway = new RecordingExternalPlayerProcessGateway();
                processGateway.Session.KeepRunning = true;
                processGateway.Session.MainWindowHandle = new ExternalWindowHandle(new IntPtr(21));
                int starts = 0;
                processGateway.Session.BeforeStart = () => Interlocked.Increment(ref starts);
                BMIIDXView2015 replacement = CreateBmiPlayer(directory, processGateway);
                ChartFile chart = ChartTestValues.Empty() with { Path = path, RawTitle = "次回方式の明示再生" };
                var rows = new MainChartListViewModel { Rows = new List<object> { chart }, SelectedIndex = 0 };
                var settings = new InMemoryPlaybackSettingsStore { PlayerPanelState = PlayerPanelState.TITLE_SMALL, PlayerPanelExpandedView = PlayerPanelExpandedView.BMS_PLAYER };
                var dialogs = new FakePlaybackDialogService();
                var panel = new PlaybackPanelViewModel(previous,
                    new WpfPlaybackUiDispatcher(new WpfUiScheduler(() => TestUiDispatcherHost.Dispatcher)),
                    new MainChartListPlaybackQueue(rows), settings, dialogs, _ => Assert.Fail("入力不良へ読み替えません。"), new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
                var view = new PlaybackPanelView { DataContext = panel };
                var window = new Window { Content = view, Width = 640, Height = 360, ShowInTaskbar = false };
                Task? request = null;
                DispatcherOperation? surfaceDrain = null;
                int surfaceRequests = 0;
                try
                {
                    scope.ShowAndWaitForContentRendered(window);
                    panel.AttachWindowHost(new RecordingExternalPlayerWindowHost(new ExternalWindowHandle(view.PlayerHostHandle)));
                    Assert.IsTrue(panel.IsStoppedOrPaused);
                    Assert.AreEqual(PlayerPanelState.TITLE_SMALL, settings.PlayerPanelState);
                    Assert.AreEqual(PlayerPanelSurface.CompactImage, view.EffectivePlayerPanelState);
                    ((ISettingsDialogPlaybackRuntimePort)panel).UsePlayerForNextPlayback(PlaybackPlayerKind.BmiIdxView,
                        () => replacement, supportsBmson: false, allowsTemporaryInstall: false);
                    Action selectSurface = view.CaptureBmsPlayerSurfaceRequest();
                    void ReceiveSurface()
                    {
                        surfaceRequests++;
                        try
                        {
                            selectSurface();
                            surfaceReceived.TrySetResult();
                        }
                        catch (Exception failure)
                        {
                            surfaceReceived.TrySetException(failure);
                            throw;
                        }
                    }
                    request = playButton
                        ? panel.HandlePlayButton(ReceiveSurface)
                        : panel.HandleTableRowActivation(0, chart, ReceiveSurface);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(
                        TestUiDispatcherHost.AwaitNotificationAsync(closeEntered.Task, request, "pending-surface-old-close"), "pending-surface-old-close");
                    // 面要求を旧playerの解放中に投稿する誤りを検出するため、DataBindの実配送後に解放します。
                    TestUiDispatcherHost.ProcessQueuedBackground();
                    releaseClose.TrySetResult();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(request, "pending-surface-request-terminal");
                    surfaceDrain = window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.DataBind);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(surfaceDrain.Task, "pending-surface-posted-ui-terminal");
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(
                        TestUiDispatcherHost.AwaitNotificationAsync(surfaceReceived.Task, surfaceDrain.Task, "pending-surface-callback"), "pending-surface-callback");
                    Assert.AreEqual(1, surfaceRequests);
                    Assert.AreEqual(PlayerPanelSurface.PlayerSurface, view.EffectivePlayerPanelState);
                    Assert.AreEqual(PlayerPanelState.TITLE_LARGE, settings.PlayerPanelState, "面の要求が一回でパネルを開きます。");
                    Assert.AreEqual(PlayerPanelExpandedView.BMS_PLAYER, settings.PlayerPanelExpandedView, "拡大時の表示は変えません。");
                    Assert.AreEqual(path, panel.NowPlayingChart?.Path);
                    Assert.AreEqual(1, starts);
                    StringAssert.Contains(processGateway.LaunchRequest.Arguments, path);
                    Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);
                }
                finally
                {
                    releaseClose.TrySetResult();
                    previous.CloseCompletion = null;
                    try
                    {
                        if (request != null)
                        {
                            TestUiDispatcherHost.AwaitTaskOnDispatcher(request, "pending-surface-request-cleanup");
                            surfaceDrain ??= window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.DataBind);
                            TestUiDispatcherHost.AwaitTaskOnDispatcher(surfaceDrain.Task, "pending-surface-ui-cleanup");
                            TestUiDispatcherHost.AwaitTaskOnDispatcher(
                                TestUiDispatcherHost.AwaitNotificationAsync(surfaceReceived.Task, surfaceDrain.Task, "pending-surface-callback-cleanup"), "pending-surface-callback-cleanup");
                        }
                    }
                    finally
                    {
                        processGateway.Session.KeepRunning = false;
                        panel.BeginShutdown();
                        try { TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.CloseForShutdown(), "pending-surface-player-shutdown"); }
                        finally
                        {
                            view.DisposePlayerHost();
                            window.Content = null;
                            window.Close();
                            DisposeWorkspace();
                        }
                    }
                }
            });
        }
        finally { DisposeWorkspace(); }
    }

    /// <summary>実uBMplayの自然終了時の原子復元失敗を一回通知・診断し、自動次曲へ進みません。開始中の同期終了では同じ失敗の通知を開始側が所有します。</summary>
    /// <remarks>Naturalは終了単独、PreviousStartはAの終了通知未配送でBを明示開始、CurrentStartは現開始中の同期終了です。Stop/ShutdownBeforeReturnは実復元故障確定後のB返却を保留し実停止/終了で世代を失効、共有拒否を先に解放してから全Taskを回収します。元原因・INI path・起動阻止・明示再試行と旧snapshotの表示保全を確認し、通知故障も封じます。NLog共有構成を復元まで非並列で所有します。</remarks>
    [TestMethod]
    [DoNotParallelize]
    [DataRow("Natural", false)]
    [DataRow("Natural", true)]
    [DataRow("PreviousStart", false)]
    [DataRow("PreviousStart", true)]
    [DataRow("CurrentStart", false)]
    [DataRow("CurrentStart", true)]
    [DataRow("StopBeforeReturn", false)]
    [DataRow("ShutdownBeforeReturn", false)]
    public async Task NaturalExit_UbmplayRestoreFailureNotifiesOnceWithoutAdvancing(string exitTiming, bool failNotification)
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool workspaceDisposed = false;
        void DisposeWorkspace()
        {
            if (workspaceDisposed) { return; }
            workspaceDisposed = true;
            workspace.Dispose();
        }
        try
        {
            string root = workspace.RootDirectory;
            Directory.CreateDirectory(root);
            string executable = Path.Combine(root, "uBMplay.exe");
            string chart = Path.Combine(root, "chart.bms");
            string replacement = Path.Combine(root, "replacement.bms");
            string ini = Path.Combine(root, "ubm.ini");
            File.WriteAllText(executable, "");
            File.WriteAllText(chart, "chart");
            File.WriteAllText(replacement, "replacement");
            File.WriteAllText(ini, "[Main]\nAlwaysOnTop=True\nVSYNC=True\n[Option]\nBGA=1\nAutoSeparate=False\nSkinType=2\nVolume=12\n");
            byte[] original = File.ReadAllBytes(ini);
            var gateway = new RecordingExternalPlayerProcessGateway();
            gateway.Session.KeepRunning = true;
            gateway.Session.MainWindowHandle = new ExternalWindowHandle(new IntPtr(31));
            var host = new RecordingExternalPlayerWindowHost(new ExternalWindowHandle(new IntPtr(99)))
            {
                EnumeratedWindows = [gateway.Session.MainWindowHandle],
                WindowClassName = "ThunderRT6FormDC",
                WindowTitle = chart
            };
            var player = new uBMplay(executable, new RecordingPlayerSettingsGateway(), gateway);
            ((IExternalWindowPlayer)player).AttachWindowHost(host);
            var dialogs = new FakePlaybackDialogService { PlaybackFailureException = failNotification ? new IOException("通知故障") : null };
            var rows = new MainChartListViewModel { Rows = new List<object> { ChartTestValues.Empty() with { Path = chart }, ChartTestValues.Empty() with { Path = replacement } } };
            var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
                new InMemoryPlaybackSettingsStore(), dialogs, _ => { }, new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
            Logger diagnosticLogger = NLogWrapper.GetLogger(typeof(PlaybackPanelViewModelTests));
            System.Reflection.FieldInfo? fileLoggerProvider = typeof(NLogWrapper).GetField("_FileLogger",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(fileLoggerProvider);
            var originalFileLogger = (Func<Logger>?)fileLoggerProvider.GetValue(null);
            LoggingConfiguration? originalLogging = LogManager.Configuration;
            using var logs = new MemoryTarget { Layout = "${message}|${exception:format=tostring}" };
            var logging = new LoggingConfiguration();
            logging.AddRule(LogLevel.Warn, LogLevel.Fatal, logs);
            LogManager.Configuration = logging;
            fileLoggerProvider.SetValue(null, (Func<Logger>)(() => diagnosticLogger));
            FileStream? heldIni = null;
            Action? deliverExit = null;
            using var releaseStartReturn = new ManualResetEventSlim();
            var restoreAttempted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Task? replacementStart = null;
            Task? close = null;
            bool interruptReturn = exitTiming is "StopBeforeReturn" or "ShutdownBeforeReturn";
            bool shuttingDown = exitTiming == "ShutdownBeforeReturn";
            try
            {
                if (exitTiming == "CurrentStart")
                {
                    gateway.Session.BeforeStart = () =>
                    {
                        heldIni = new FileStream(ini, FileMode.Open, FileAccess.Read, FileShare.Read);
                        gateway.Session.KeepRunning = false;
                        deliverExit = gateway.Session.CaptureExitedNotification();
                        gateway.Session.OnNextHasExited = deliverExit;
                    };
                }
                await panel.StartAtIndex(0);
                if (exitTiming != "CurrentStart")
                {
                    deliverExit = gateway.Session.CaptureExitedNotification();
                    heldIni = new FileStream(ini, FileMode.Open, FileAccess.Read, FileShare.Read);
                    gateway.Session.KeepRunning = false;
                    if (interruptReturn)
                    {
                        Action oldExit = deliverExit;
                        gateway.Session.OnNextHasExited = () =>
                        {
                            oldExit();
                            restoreAttempted.TrySetResult();
                            releaseStartReturn.Wait();
                        };
                        replacementStart = Task.Run(() => panel.StartAtIndex(1));
                        await TestUiDispatcherHost.AwaitNotificationAsync(restoreAttempted.Task, replacementStart, "ubm-restore-failed-before-start-return");
                        Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount, "最外要求の返却前には終了snapshotを配送しません。");
                        Assert.IsFalse(original.SequenceEqual(File.ReadAllBytes(ini)), "共有拒否で実復元が失敗した一時bytesを観測します。");
                        if (shuttingDown)
                        {
                            panel.BeginShutdown();
                            close = panel.CloseForShutdown();
                        }
                        else { close = panel.StopPlayback(closeProcess: true); }
                        ChartFile? expectedChart = panel.NowPlayingChart;
                        int expectedStatus = panel.PlaybackStatusValue;
                        string expectedHeader = panel.PlayerHeaderTitle;
                        Assert.IsFalse(close.IsCompleted, "実closeはBの開始終端を待ちます。");
                        heldIni.Dispose();
                        releaseStartReturn.Set();
                        await Task.WhenAll(replacementStart, close);
                        Assert.AreSame(expectedChart, panel.NowPlayingChart, "失効したBの故障は停止/終了後の表示対象を変えません。");
                        Assert.AreEqual(expectedStatus, panel.PlaybackStatusValue);
                        Assert.AreEqual(expectedHeader, panel.PlayerHeaderTitle);
                    }
                    else if (exitTiming == "PreviousStart")
                    {
                        gateway.Session.OnNextHasExited = deliverExit;
                        Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);
                        await panel.StartAtIndex(1);
                    }
                    else { deliverExit(); }
                }
                Assert.IsNotNull(deliverExit);
                deliverExit();
                Assert.AreEqual(1, dialogs.PlaybackFailureNotificationCount);
                Assert.IsNotNull(dialogs.LastPlaybackFailure);
                Exception failure = dialogs.LastPlaybackFailure;
                IOException? restorationFailure = Causes(failure).OfType<IOException>().FirstOrDefault(cause => cause.Message.Contains(ini, StringComparison.Ordinal));
                Assert.IsNotNull(restorationFailure, "包装形式によらず実INI置換失敗とpathを保持します。");
                Assert.IsNotNull(restorationFailure.InnerException, "実INI置換失敗の元原因を保持します。");
                StringAssert.Contains(failure.ToString(), ini);
                if (!shuttingDown) { Assert.IsNull(panel.NowPlayingChart); }
                Assert.IsFalse(panel.IsPlaying);
                if (!shuttingDown) { Assert.AreEqual((int)ChartFileStatus.NONE, panel.PlaybackStatusValue); }
                Assert.AreEqual(exitTiming == "PreviousStart" || interruptReturn ? 1 : 0, rows.SelectedIndex);
                Assert.AreEqual(1, gateway.PrepareCount, "復元故障では自動次曲や新mainの開始へ進みません。");
                if (interruptReturn) { CollectionAssert.AreEqual(original, File.ReadAllBytes(ini), "後段closeは共有拒否解除後に成功し、別の復元失敗通知を作りません。"); }
                else { Assert.IsFalse(original.SequenceEqual(File.ReadAllBytes(ini)), "復元失敗時は一時bytesとbackupを保持します。"); }
                LogManager.Flush();
                string[] failureLogs = logs.Logs.Where(log => log.StartsWith("playback_failed|", StringComparison.Ordinal)).ToArray();
                Assert.AreEqual(1, failureLogs.Length, "同じ復元故障を終了と開始で重ねて診断しません。");
                StringAssert.Contains(failureLogs[0], ini);
                StringAssert.Contains(failureLogs[0], restorationFailure.InnerException.Message);

                if (shuttingDown) { return; }

                heldIni?.Dispose();
                var retry = new RecordingExternalPlayerProcessSession
                {
                    KeepRunning = true,
                    MainWindowHandle = new ExternalWindowHandle(new IntPtr(32))
                };
                gateway.EnqueuePreparedSession(retry);
                host.EnumeratedWindows = [retry.MainWindowHandle];
                host.WindowTitle = replacement;
                await panel.StartAtIndex(1);
                Assert.AreEqual(2, gateway.PrepareCount);
                Assert.IsNotNull(panel.NowPlayingChart);
                Assert.AreEqual(replacement, panel.NowPlayingChart.Path);
                Assert.IsTrue(panel.IsPlaying);
                deliverExit();
                Assert.AreEqual(1, dialogs.PlaybackFailureNotificationCount);
                Assert.AreEqual(replacement, panel.NowPlayingChart.Path, "旧snapshotは再試行で始めた現曲を消しません。");
                retry.KeepRunning = false;
                await panel.StopPlayback(closeProcess: true);
                CollectionAssert.AreEqual(original, File.ReadAllBytes(ini));
            }
            finally
            {
                try
                {
                    heldIni?.Dispose();
                    releaseStartReturn.Set();
                    try
                    {
                        try { if (replacementStart != null) { await replacementStart; } }
                        finally { if (close != null) { await close; } }
                    }
                    finally
                    {
                        try { await panel.CloseForShutdown(); }
                        finally { DisposeWorkspace(); }
                    }
                }
                finally
                {
                    LogManager.Flush();
                    fileLoggerProvider.SetValue(null, originalFileLogger);
                    LogManager.Configuration = originalLogging;
                }
            }

            static IEnumerable<Exception> Causes(Exception failure)
            {
                yield return failure;
                IEnumerable<Exception> innerCauses = failure is AggregateException aggregate ? aggregate.InnerExceptions
                    : failure.InnerException is Exception cause ? [cause] : [];
                foreach (Exception inner in innerCauses)
                {
                    foreach (Exception nested in Causes(inner)) { yield return nested; }
                }
            }
        }
        finally { DisposeWorkspace(); }
    }

    /// <summary>
    /// 実一時コピーを二件残留させ、元名復元と変更受付の解放後に一度だけ通知します。
    /// 通知Taskの終端を待ち、開始原因と独立した回収・復元原因を一回の失敗通知へ保持します。残留通知の故障で原因を置換せず、第三者fileと退避元を保全します。
    /// </summary>
    /// <remarks>Windowsの削除共有拒否だけを実FSで作り、playerのReadyと通知の寿命は既存の代替実装で制御します。</remarks>
    [TestMethod]
    [DoNotParallelize]
    [DataRow(false, false, false)]
    [DataRow(false, true, false)]
    [DataRow(true, true, false)]
    [DataRow(true, false, true)]
    public async Task TemporaryCopy_ResidueNotifiesOnceAfterCleanupWithoutChangingPlayback(bool failStart, bool failNotification, bool failRestore)
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool workspaceDisposed = false;
        void DisposeWorkspace()
        {
            if (workspaceDisposed) { return; }
            workspaceDisposed = true;
            workspace.Dispose();
        }
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                Assert.Inconclusive("Windowsの削除共有規則を使う実FSケースです。");
            }
            string directory = workspace.RootDirectory;
            string source = Path.Combine(directory, "source");
            string destination = Path.Combine(directory, "destination");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            string chartPath = Path.Combine(source, "chart.bms");
            string audioPath = Path.Combine(destination, "kick.wav");
            File.WriteAllText(chartPath, "#WAV01 kick.wav");
            File.WriteAllText(Path.Combine(source, "kick.wav"), "audio");
            File.WriteAllText(Path.Combine(destination, "chart.bms"), "existing chart");
            string songDb = Path.Combine(directory, "song.db");
            File.WriteAllBytes(songDb, []);
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var notified = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseNotification = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var player = new PreloadBmsPlayer { Ready = ready.Task, Completion = completion.Task };
            var operations = new ChartFileOperationSynchronizer();
            bool gateActiveAtNotification = true;
            bool sourceRestoredAtNotification = false;
            string? originalBytesAtNotification = null;
            string? retreatedBytesAtNotification = null;
            var startFailure = new InvalidDataException("一時試聴の開始失敗");
            string? notifiedDirectory = null;
            var dialogs = new FakePlaybackDialogService
            {
                TemporaryFilesRemainNotification = path =>
                {
                    notifiedDirectory = path;
                    gateActiveAtNotification = operations.IsActive;
                    sourceRestoredAtNotification = File.Exists(chartPath) && !File.Exists(Path.Combine(source, "chart_.bms"));
                    originalBytesAtNotification = File.ReadAllText(chartPath);
                    string retreated = Path.Combine(source, "chart_.bms");
                    retreatedBytesAtNotification = File.Exists(retreated) ? File.ReadAllText(retreated) : null;
                    notified.TrySetResult();
                    return failNotification
                        ? Task.FromException(new InvalidOperationException("残留通知の表示失敗"))
                        : releaseNotification.Task;
                }
            };
            PlaybackPanelViewModel panel = CreateTemporaryInstallPanel(testSettings, chartPath, destination, songDb,
                player, dialogs, out _, operations, packageRoot: source);
            Logger diagnosticLogger = NLogWrapper.GetLogger(typeof(PlaybackPanelViewModelTests));
            System.Reflection.FieldInfo? fileLoggerProvider = typeof(NLogWrapper).GetField("_FileLogger",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(fileLoggerProvider);
            var originalFileLogger = (Func<Logger>?)fileLoggerProvider.GetValue(null);
            LoggingConfiguration? originalLogging = LogManager.Configuration;
            using var logs = new MemoryTarget { Layout = "${message}|${exception:format=tostring}" };
            var logging = new LoggingConfiguration();
            logging.AddRule(LogLevel.Warn, LogLevel.Fatal, logs);
            LogManager.Configuration = logging;
            fileLoggerProvider.SetValue(null, (Func<Logger>)(() => diagnosticLogger));
            Task start = panel.StartAtIndex(0);
            FileStream? heldChart = null;
            FileStream? heldAudio = null;
            try
            {
                await TestUiDispatcherHost.AwaitNotificationAsync(player.StartObserved.Task, start, "temporary-residue-start");
                string copiedPath = await player.StartObserved.Task;
                heldChart = new FileStream(copiedPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                heldAudio = new FileStream(audioPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (failRestore) { File.WriteAllText(chartPath, "third party chart"); }
                if (failStart) { ready.SetException(startFailure); }
                else { ready.SetResult(); }
                await TestUiDispatcherHost.AwaitNotificationAsync(notified.Task, start, "temporary-residue-notification");
                if (!failNotification) { Assert.IsFalse(start.IsCompleted, "通知の表示終端を待ちます。"); }
                releaseNotification.TrySetResult();
                await start;

                Assert.AreEqual(1, dialogs.TemporaryFilesRemainNotificationCount);
                Assert.AreEqual(destination, notifiedDirectory);
                Assert.IsFalse(gateActiveAtNotification);
                Assert.AreEqual(!failRestore, sourceRestoredAtNotification);
                if (failStart)
                {
                    var aggregate = dialogs.LastPlaybackFailure as AggregateException;
                    Assert.IsNotNull(aggregate);
                    Exception[] causes = aggregate.Flatten().InnerExceptions.ToArray();
                    Assert.AreEqual(failRestore ? 4 : 3, causes.Length);
                    Assert.AreEqual(1, causes.Count(cause => ReferenceEquals(cause, startFailure)));
                    Assert.AreEqual(failRestore ? 3 : 2, causes.Count(cause => cause is IOException));
                    Assert.IsFalse(causes.Any(cause => cause.Message == "残留通知の表示失敗"), "任意の通知故障は開始・回収・復元の原因へ置き換えません。");
                    Assert.IsNull(panel.NowPlayingChart);
                }
                if (failRestore)
                {
                    Assert.AreEqual("third party chart", originalBytesAtNotification);
                    Assert.AreEqual("#WAV01 kick.wav", retreatedBytesAtNotification);
                    LogManager.Flush();
                    Assert.IsTrue(logs.Logs.Any(log => log.Contains("temporary_preview_restore_failed", StringComparison.Ordinal)
                        && log.Contains(chartPath, StringComparison.Ordinal)
                        && log.Contains(Path.Combine(source, "chart_.bms"), StringComparison.Ordinal)
                        && log.Contains(nameof(IOException), StringComparison.Ordinal)));
                }
                LogManager.Flush();
                Assert.AreEqual(2, logs.Logs.Count(log => log.Contains("temporary_preview_cleanup_failed", StringComparison.Ordinal)
                    && log.Contains(nameof(IOException), StringComparison.Ordinal)), "二件の回収失敗は集約通知とともに元path付き診断にも残します。");
                Assert.AreEqual(!failStart, panel.IsPlaying);
                Assert.AreEqual(failStart ? 1 : 0, dialogs.PlaybackFailureNotificationCount);
                Assert.AreEqual("existing chart", File.ReadAllText(Path.Combine(destination, "chart.bms")));
                Assert.IsTrue(File.Exists(copiedPath));
                Assert.IsTrue(File.Exists(audioPath));
                heldChart.Dispose();
                heldAudio.Dispose();
                await panel.StopPlayback(closeProcess: true);
                Assert.IsTrue(File.Exists(copiedPath), "停止時に回収を再試行しません。");
                Assert.IsTrue(File.Exists(audioPath));
                Assert.AreEqual(1, dialogs.TemporaryFilesRemainNotificationCount);
            }
            finally
            {
                try
                {
                    releaseNotification.TrySetResult();
                    ready.TrySetCanceled();
                    completion.TrySetResult();
                    try { await start; }
                    finally
                    {
                        try { await panel.StopPlayback(closeProcess: true); }
                        finally
                        {
                            heldChart?.Dispose();
                            heldAudio?.Dispose();
                            DisposeWorkspace();
                        }
                    }
                }
                finally
                {
                    LogManager.Flush();
                    fileLoggerProvider.SetValue(null, originalFileLogger);
                    LogManager.Configuration = originalLogging;
                }
            }
        }
        finally { DisposeWorkspace(); }
    }

    /// <summary>実素材の読取り失敗にplayer停止失敗が重なってもcopy元原因を一度通知し、停止原因と譜面pathを診断して所有物・元名・Lを回収します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public async Task TemporaryCopy_CopyFailurePreservesPrimaryWhenStopAlsoFails()
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool workspaceDisposed = false;
        void DisposeWorkspace()
        {
            if (workspaceDisposed) { return; }
            workspaceDisposed = true;
            workspace.Dispose();
        }
        try
        {
            string root = workspace.RootDirectory;
            string source = Path.Combine(root, "source");
            string destination = Path.Combine(root, "destination");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(destination);
            string chart = Path.Combine(source, "chart.bms");
            string material = Path.Combine(source, "unreadable.wav");
            string songDb = Path.Combine(root, "song.db");
            File.WriteAllText(chart, "chart original");
            File.WriteAllText(material, "material original");
            File.WriteAllText(Path.Combine(destination, "chart.bms"), "existing chart");
            File.WriteAllBytes(songDb, []);
            var stopFailure = new InvalidOperationException("停止の二次故障");
            var player = new FakeBmsPlayer { BeforeClose = () => throw stopFailure };
            var dialogs = new FakePlaybackDialogService();
            var operations = new ChartFileOperationSynchronizer();
            PlaybackPanelViewModel panel = CreateTemporaryInstallPanel(testSettings, chart, destination, songDb, player, dialogs, out _, operations, packageRoot: source);
            Logger diagnosticLogger = NLogWrapper.GetLogger(typeof(PlaybackPanelViewModelTests));
            System.Reflection.FieldInfo? fileLoggerProvider = typeof(NLogWrapper).GetField("_FileLogger",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(fileLoggerProvider);
            var originalFileLogger = (Func<Logger>?)fileLoggerProvider.GetValue(null);
            LoggingConfiguration? originalLogging = LogManager.Configuration;
            using var logs = new MemoryTarget { Layout = "${message}|${exception:format=tostring}" };
            var logging = new LoggingConfiguration();
            logging.AddRule(LogLevel.Warn, LogLevel.Fatal, logs);
            LogManager.Configuration = logging;
            fileLoggerProvider.SetValue(null, (Func<Logger>)(() => diagnosticLogger));
            try
            {
                using (var unreadable = new FileStream(material, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    await panel.HandlePlayButton(null!);
                }
                Assert.AreEqual(1, dialogs.PlaybackFailureNotificationCount);
                Assert.IsInstanceOfType<AggregateException>(dialogs.LastPlaybackFailure);
                Assert.IsTrue(((AggregateException)dialogs.LastPlaybackFailure).Flatten().InnerExceptions
                    .Any(failure => failure is IOException && failure.Message.Contains(material, StringComparison.Ordinal)));
                Assert.IsFalse(player.Commands.Any(command => command.StartsWith("PlayStart:", StringComparison.Ordinal)));
                Assert.IsFalse(operations.IsActive);
                Assert.AreEqual("chart original", File.ReadAllText(chart));
                Assert.IsFalse(File.Exists(Path.Combine(source, "chart_.bms")));
                CollectionAssert.AreEqual(new[] { Path.Combine(destination, "chart.bms") }, Directory.GetFiles(destination));
                LogManager.Flush();
                Assert.IsTrue(logs.Logs.Any(log => log.Contains("temporary_preview_stop_failed", StringComparison.Ordinal)
                    && log.Contains(chart, StringComparison.Ordinal) && log.Contains(stopFailure.Message, StringComparison.Ordinal)));
            }
            finally
            {
                player.BeforeClose = null;
                try { await panel.CloseForShutdown(); }
                finally
                {
                    LogManager.Flush();
                    fileLoggerProvider.SetValue(null, originalFileLogger);
                    LogManager.Configuration = originalLogging;
                    DisposeWorkspace();
                }
            }
        }
        finally { DisposeWorkspace(); }
    }

    /// <summary>曲長が届いた準備中も再生ボタンを操作できます。シーク操作は再生可能になってから時刻へ反映し、再生中のクリックと明示Pause後のドラッグで再生状態を保ちます。</summary>
    /// <remarks>実Trackへの座標入力とプレイヤー通知の往復で、操作時のBindingの欠落を検出します。PLAY中のdragによる一時停止と再開の接続は<see cref="PlaybackPanelView_SeekDragEndsReachThePanelThatStartedTheDrag"/>、切替の判断の組合せはCoreのケース、engineの状態・時計保持は既存Realtimeテストへ分担します。</remarks>
    [TestMethod]
    [DoNotParallelize]
    public void PlaybackPanelView_SeekPreservesTrackBindingAndPlaybackState()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        List<Exception> cleanupFailures = [];
        try
        {
            TestUiDispatcherHost.RunWindowTest(scope =>
            {
                Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
                string? path = null;
                PlaybackPanelViewModel? panel = null;
                PlaybackPanelView? view = null;
                Window? window = null;
                Task selection = Task.CompletedTask;
                var releaseReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void Cleanup(Action cleanup)
                {
                    try { cleanup(); }
                    catch (Exception failure) { cleanupFailures.Add(failure); }
                }
                try
                {
                    Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                    path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "seek.bms", 120, 4);
                    (InternalBMSAutoPlayerSoundOnly? player, PlaybackPracticeTestSupport.SeekClockPlayer? clock) = PlaybackPracticeTestSupport.CreateSeekPlayer(path,
                        beforeReady: () => releaseReady.Task.GetAwaiter().GetResult());
                    var rows = new MainChartListViewModel { Rows = new List<object> { ChartTestValues.Empty() with { Path = path } } };
                    var settings = new InMemoryPlaybackSettingsStore();
                    settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with { SeekDisplay = PlaybackViewerSeekDisplay.Standard });
                    panel = new PlaybackPanelViewModel(player,
                        new WpfPlaybackUiDispatcher(new WpfUiScheduler(() => TestUiDispatcherHost.Dispatcher)),
                        new MainChartListPlaybackQueue(rows), settings, new FakePlaybackDialogService(),
                        _ => Assert.Fail("Unexpected playback failure."), new ChartFileOperationSynchronizer(),
                        temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
                    view = new PlaybackPanelView();
                    view.DataContext = panel;
                    window = new Window();
                    window.Content = view;
                    window.Width = 800;
                    window.Height = 360;
                    window.ShowInTaskbar = false;
                    scope.ShowAndWaitForContentRendered(window);
                    var slider = (Slider)view.FindName("sliderPlayer");
                    var play = (Button)view.FindName("buttonBMSPlayerControlsPlayAndPauseButton");
                    var durationApplied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    PropertyChangedEventHandler onDuration = (_, change) =>
                    {
                        if (change.PropertyName == nameof(PlaybackPanelViewModel.CurrentlyPlayingDuration)
                            && panel.CurrentlyPlayingDuration > TimeSpan.Zero)
                        {
                            durationApplied.TrySetResult();
                        }
                    };
                    panel.PropertyChanged += onDuration;
                    try
                    {
                        selection = panel.StartAtIndex(0);
                        TestUiDispatcherHost.AwaitPresentationOnDispatcher(
                            TestUiDispatcherHost.AwaitNotificationAsync(durationApplied.Task, selection, "seek-positive-duration"),
                            "seek-positive-duration");
                    }
                    finally { panel.PropertyChanged -= onDuration; }
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.IsTrue(play.IsVisible && play.IsEnabled);
                    Assert.AreEqual(Visibility.Collapsed, slider.Visibility, "曲長を受け取っても、Readyまではシークバーを出しません。");
                    slider.SetCurrentValue(Slider.ValueProperty, 30d);
                    Assert.AreEqual(TimeSpan.Zero, clock.CurrentTime, "Ready前はシーク値が時計を動かしません。");
                    releaseReady.SetResult();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(selection, "seek-start");
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    slider.ApplyTemplate();
                    window.UpdateLayout();
                    var track = (Track)slider.Template.FindName("PART_Track", slider);
                    Assert.IsTrue(slider.IsVisible && slider.IsEnabled);
                    Point middle = track.TranslatePoint(new Point(track.ActualWidth / 2, track.ActualHeight / 2), slider);

                    view.SeekFromPoint(middle);
                    Assert.AreEqual(60d, player.CurrentTime.TotalSeconds, 0.001);
                    slider.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent });
                    Assert.IsTrue(panel.IsPlaying, "再生中のクリックだけで一時停止しません。");
                    Assert.AreEqual(0, clock.PauseToggles);

                    // シーク後のプレイヤー通知も同じSliderへ届きます。
                    player.CurrentTime = TimeSpan.FromSeconds(40);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.AreEqual(40d, slider.Value, 0.001);

                    // シークバーはホイールで位置もシーク要求も変えず、処理済みにもしない。
                    Assert.IsFalse(SliderWheelBehavior.GetIsEnabled(slider), "シークバーはホイール動作の対象外です。");
                    foreach (RoutedEvent wheelEvent in new[] { Mouse.PreviewMouseWheelEvent, Mouse.MouseWheelEvent })
                    {
                        var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 120)
                        { RoutedEvent = wheelEvent, Source = slider };
                        slider.RaiseEvent(wheel);
                        Assert.IsFalse(wheel.Handled);
                    }
                    Assert.AreEqual(40d, slider.Value, 0.001);
                    Assert.AreEqual(40d, player.CurrentTime.TotalSeconds, 0.001);

                    panel.TogglePause();
                    Assert.IsTrue(panel.IsPaused);
                    view.SeekFromPoint(new Point(slider.ActualWidth + 100, middle.Y));
                    Assert.AreEqual(120d, player.CurrentTime.TotalSeconds, 0.001);
                    view.SeekDragFromPoint(middle);
                    slider.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent });
                    Assert.AreEqual(60d, player.CurrentTime.TotalSeconds, 0.001);
                    Assert.IsTrue(panel.IsPaused, "明示Pauseから始めたドラッグの終了で再開しません。");
                    Assert.AreEqual(1, clock.PauseToggles);
                }
                finally
                {
                    // 部分setupも回収し、一つの二次故障で残りの資源回収・共有状態の復元を飛ばしません。
                    if (panel != null)
                    {
                        Cleanup(panel.BeginShutdown);
                        releaseReady.TrySetResult();
                        Cleanup(() => TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.CloseForShutdown(), "seek-shutdown"));
                    }
                    Cleanup(() => TestUiDispatcherHost.AwaitTaskOnDispatcher(selection, "seek-start-cleanup"));
                    if (view != null) { Cleanup(view.DisposePlayerHost); }
                    if (window != null)
                    {
                        Cleanup(() => window.Content = null);
                        Cleanup(() =>
                        {
                            if (!Application.Current.Windows.Cast<Window>().Contains(window)) { return; }
                            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            EventHandler onClosed = (_, _) => closed.TrySetResult();
                            window.Closed += onClosed;
                            try
                            {
                                window.Close();
                                TestUiDispatcherHost.AwaitPresentationOnDispatcher(closed.Task, "seek-window-closed");
                            }
                            finally { window.Closed -= onClosed; }
                        });
                    }
                    if (path != null) { Cleanup(() => File.Delete(path)); }
                    Cleanup(() => Livet.DispatcherHelper.UIDispatcher = previousDispatcher);
                }
            });
        }
        catch (Exception failure)
        {
            // scopeが選ぶ本文・表示観測の失敗を優先し、局所cleanupの二次故障を添付します。
            if (cleanupFailures.Count != 0)
            {
                failure.Data["SeekCleanupFailures"] = new AggregateException(cleanupFailures).ToString();
            }
            throw;
        }
        if (cleanupFailures.Count != 0) { throw new AggregateException("Seek fixture cleanup failed.", cleanupFailures); }
    }

    /// <summary>
    /// PLAY中のseekのdragは最初の移動で一回だけ一時停止し、mouse-up・領域外への移動・捕捉の喪失・Unloaded・DataContextの変更のどれでも、
    /// dragを始めた再生パネルへ終了が一回だけ届いて再開します。替わった後の再生パネルには影響しません。
    /// </summary>
    /// <remarks>
    /// 終了の契機の接続漏れ、重なった終了による二重の切替、替わった後のDataContextへ終了を送って元の再生パネルを一時停止のまま残す誤り、
    /// dragからの表示面の切替を検出します。実WindowのLoaded・Unloadedとeventの経路を使うため表示し、非並列にします。
    /// 切替の判断の組合せはCoreのケースが担い、ボタン押下中のMouseMoveからの接続は実入力を作れないため静的確認へ分担します。
    /// </remarks>
    [TestMethod]
    [DoNotParallelize]
    public void PlaybackPanelView_SeekDragEndsReachThePanelThatStartedTheDrag()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "drag.bms", 120, 4);
            var panels = new List<PlaybackPanelViewModel>();
            var starts = new List<Task>();
            (PlaybackPanelViewModel Panel, PlaybackPracticeTestSupport.SeekClockPlayer Clock) CreatePlayingPanel()
            {
                (InternalBMSAutoPlayerSoundOnly? player, PlaybackPracticeTestSupport.SeekClockPlayer? clock) = PlaybackPracticeTestSupport.CreateSeekPlayer(path);
                var rows = new MainChartListViewModel { Rows = new List<object> { ChartTestValues.Empty() with { Path = path } } };
                var settings = new InMemoryPlaybackSettingsStore();
                settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with { SeekDisplay = PlaybackViewerSeekDisplay.Standard });
                var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
                    settings, new FakePlaybackDialogService(), _ => Assert.Fail("Unexpected invalid chart warning."),
                    new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
                panels.Add(panel);
                Task start = panel.StartAtIndex(0);
                starts.Add(start);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(start, "seek-drag-start");
                Assert.IsTrue(panel.IsPlaying);
                return (panel, clock);
            }

            var view = new PlaybackPanelView();
            var window = new Window
            {
                Width = 640d,
                Height = 360d,
                Content = view,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None
            };
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            try
            {
                // 終了受付のコマンド通知も、このケースが所有するUI Dispatcherへ配送します。
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                (PlaybackPanelViewModel? panel, PlaybackPracticeTestSupport.SeekClockPlayer? clock) = CreatePlayingPanel();
                view.DataContext = panel;
                windowTest.ShowAndWaitForContentRendered(window);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var slider = (Slider)view.FindName("sliderPlayer");
                slider.ApplyTemplate();
                window.UpdateLayout();
                var track = (Track)slider.Template.FindName("PART_Track", slider);
                PlayerPanelState panelState = panel.PlayerPanelState;

                void DragWhilePlaying(PlaybackPanelViewModel target, PlaybackPracticeTestSupport.SeekClockPlayer targetClock)
                {
                    int before = targetClock.PauseToggles;
                    view.SeekDragFromPoint(new Point(-100, 9));
                    Assert.AreEqual(0d, targetClock.CurrentTime.TotalSeconds, 0.001);
                    double halfThumb = track.Thumb.ActualWidth / 2;
                    var middle = new Point(halfThumb + (track.ActualWidth - 2 * halfThumb) / 2, track.ActualHeight / 2);
                    view.SeekDragFromPoint(track.TranslatePoint(middle, slider));
                    Assert.AreEqual(60d, targetClock.CurrentTime.TotalSeconds, 0.001, "drag中も位置を反映します。");
                    Assert.IsTrue(target.IsPaused, "PLAY中のdragは最初の移動で一時停止します。");
                    Assert.AreEqual(before + 1, targetClock.PauseToggles, "移動を繰り返しても切替は一回です。");
                }
                void RaiseMouseUp() => track.Thumb.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseUpEvent });
                void RaiseMouseLeave() => slider.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseLeaveEvent });
                void RaiseLostCapture() => track.Thumb.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.LostMouseCaptureEvent });

                foreach ((string name, Action end, Action overlappingEnd) in new (string, Action, Action)[]
                {
                    ("mouse-up", RaiseMouseUp, RaiseLostCapture),
                    ("mouse-leave", RaiseMouseLeave, RaiseMouseUp),
                    ("lost-capture", RaiseLostCapture, RaiseMouseLeave)
                })
                {
                    int before = clock.PauseToggles;
                    DragWhilePlaying(panel, clock);
                    end();
                    Assert.IsTrue(panel.IsPlaying, name + " でdragが終わり、再開します。");
                    Assert.AreEqual(before + 2, clock.PauseToggles, name);
                    overlappingEnd();
                    Assert.IsTrue(panel.IsPlaying, name + " に別の終了が重なっても切り替えません。");
                    Assert.AreEqual(before + 2, clock.PauseToggles, name);
                    Assert.AreEqual(panelState, panel.PlayerPanelState, "dragは表示面を切り替えません。");
                }

                int beforeUnloaded = clock.PauseToggles;
                DragWhilePlaying(panel, clock);
                window.Content = null;
                window.UpdateLayout();
                // PlaybackPanelViewのLoaded／Unloadedで購読と表示状態が切り替わるため、Backgroundまで消化する。
                TestUiDispatcherHost.ProcessQueuedBackground();
                Assert.IsFalse(view.IsLoaded);
                Assert.IsTrue(panel.IsPlaying, "Unloadedでdragが終わり、再開します。");
                Assert.AreEqual(beforeUnloaded + 2, clock.PauseToggles);
                window.Content = view;
                window.UpdateLayout();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                TestUiDispatcherHost.ProcessQueuedBackground();
                Assert.IsTrue(view.IsLoaded);
                RaiseMouseUp();
                Assert.IsTrue(panel.IsPlaying);
                Assert.AreEqual(beforeUnloaded + 2, clock.PauseToggles, "付け直しと遅れた終了では切り替えません。");

                (PlaybackPanelViewModel? replacementPanel, PlaybackPracticeTestSupport.SeekClockPlayer? replacementClock) = CreatePlayingPanel();
                int beforeReplacement = clock.PauseToggles;
                DragWhilePlaying(panel, clock);
                view.DataContext = replacementPanel;
                Assert.IsTrue(panel.IsPlaying, "DataContextの変更でdragが終わり、dragを始めた再生パネルが再開します。");
                Assert.AreEqual(beforeReplacement + 2, clock.PauseToggles);
                RaiseMouseUp();
                Assert.AreEqual(beforeReplacement + 2, clock.PauseToggles);
                Assert.IsTrue(replacementPanel.IsPlaying, "替わった後の再生パネルは切り替えません。");
                Assert.AreEqual(0, replacementClock.PauseToggles);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                window.UpdateLayout();
                DragWhilePlaying(replacementPanel, replacementClock);
                RaiseMouseUp();
                Assert.IsTrue(replacementPanel.IsPlaying);
                Assert.AreEqual(2, replacementClock.PauseToggles);
                Assert.AreEqual(beforeReplacement + 2, clock.PauseToggles, "以前の再生パネルは操作しません。");
            }
            finally
            {
                try
                {
                    window.Content = null;
                    view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                    foreach (PlaybackPanelViewModel createdPanel in panels) { createdPanel.BeginShutdown(); }
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(
                        Task.WhenAll(panels.Select(createdPanel => createdPanel.CloseForShutdown()).Concat(starts)),
                        "seek-drag-shutdown");
                }
                finally
                {
                    try { view.DisposePlayerHost(); }
                    finally
                    {
                        try { window.Close(); }
                        finally { Livet.DispatcherHelper.UIDispatcher = previousDispatcher; }
                    }
                }
            }
        });
    }

    private static void WriteArtworkFixture(string directory, string name, int width)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, 1, 96, 96, PixelFormats.Gray8, null, new byte[width], width)));
        using FileStream file = File.Create(Path.Combine(directory, name));
        encoder.Save(file);
    }

    private static void AssertArtworkFixture(ImageSource? source, int width)
    {
        var bitmap = source as BitmapSource;
        Assert.IsNotNull(bitmap);
        Assert.AreEqual(width, bitmap.PixelWidth);
    }

    /// <summary>実選曲A→B→素材なしで画像・バナーが入れ替わり、曲の画像がないときは設定した外部画像または既定画像に戻ります。</summary>
    /// <remarks>実際に復号した画像を作成時の原寸で識別し、表示する素材の取り違えと前曲の素材の残留を確認します。</remarks>
    [TestMethod]
    [DoNotParallelize]
    public void PlaybackPanelView_ChartSelectionReplacesArtworkAndRestoresDefaultWhenAbsent()
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool workspaceDisposed = false;
        void DisposeWorkspace()
        {
            if (workspaceDisposed) { return; }
            workspaceDisposed = true;
            workspace.Dispose();
        }
        try
        {
            int unexpectedNotificationCount = 0;
            TestUiDispatcherHost.RunWindowTest(scope =>
            {
                string directory = workspace.RootDirectory;
                Directory.CreateDirectory(directory);
                var player = new PreloadBmsPlayer { SupportsBmson = true };
                var rows = new MainChartListViewModel();
                var settings = new InMemoryPlaybackSettingsStore();
                var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
                    settings, new FakePlaybackDialogService(), _ => System.Threading.Interlocked.Increment(ref unexpectedNotificationCount), new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
                var view = new PlaybackPanelView { DataContext = panel };
                var window = new Window { Content = view, Width = 640, Height = 360, ShowInTaskbar = false };
                Task selection = Task.CompletedTask;
                var artwork = (Image)view.FindName("gridBMSPlayerImage");
                var banner = (Border)view.FindName("gridBMSPlayerControlsBanner");
                try
                {
                    WriteArtworkFixture(directory, "stage-a.png", 2);
                    WriteArtworkFixture(directory, "banner-a.png", 3);
                    WriteArtworkFixture(directory, "stage-b.png", 4);
                    WriteArtworkFixture(directory, "banner-b.png", 5);
                    WriteArtworkFixture(directory, "external.png", 6);
                    string[] paths = [Path.Combine(directory, "first.bms"), Path.Combine(directory, "second.bmson"), Path.Combine(directory, "third.bms")];
                    foreach (string path in paths)
                    {
                        File.WriteAllText(path, "");
                    }

                    ChartFile[] charts = [
                        ((ChartTestValues.Empty() with { Path = paths[0], Stagefile = "stage-a.png", Banner = "banner-a.png" })),
                        (ChartTestValues.Empty(ChartFileKind.Bmson) with { Path = paths[1], Stagefile = "stage-b.png", Banner = "banner-b.png" }),
                        ((ChartTestValues.Empty() with { Path = paths[2] }))
                    ];
                    rows.Rows = charts.Select(chart => (object)rows.RowProjection.CreateLibraryRow(null, chart)).ToList();
                    scope.ShowAndWaitForContentRendered(window);
                    window.UpdateLayout();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    settings.UseExternalPanelImage = true;
                    settings.StagefilePath = Path.Combine(directory, "external.png");
                    panel.NotifySettingsChanged();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    AssertArtworkFixture(artwork.Source, 6);
                    for (int index = 0; index < charts.Length; index++)
                    {
                        selection = index == 0 ? panel.StartAtIndex(0) : panel.Next();
                        TestUiDispatcherHost.AwaitTaskOnDispatcher(selection, "ChartArtwork.selection");
                        window.UpdateLayout();
                        TestUiDispatcherHost.ProcessQueuedPresentation();
                        if (index < 2)
                        {
                            AssertArtworkFixture(artwork.Source, index == 0 ? 2 : 4);
                            AssertArtworkFixture((banner.Background as ImageBrush)?.ImageSource, index == 0 ? 3 : 5);
                        }
                        else
                        {
                            AssertArtworkFixture(artwork.Source, 6);
                            Assert.IsNull(banner.Background);
                            settings.UseExternalPanelImage = false;
                            panel.NotifySettingsChanged();
                            TestUiDispatcherHost.ProcessQueuedPresentation();
                            Assert.AreSame(view.FindResource("Playback.DefaultImage"), artwork.Source);
                        }
                    }
                    view.DataContext = null;
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.IsNull(artwork.Source);
                    Assert.IsNull(banner.Background);
                }
                finally
                {
                    panel.BeginShutdown();
                    try
                    {
                        TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.CloseForShutdown(), "ChartArtwork.shutdown");
                        TestUiDispatcherHost.AwaitTaskOnDispatcher(selection, "ChartArtwork.selection-cleanup");
                    }
                    finally
                    {
                        view.DisposePlayerHost();
                        window.Content = null;
                        window.Close();
                        DisposeWorkspace();
                    }
                }
            });
            Assert.AreEqual(0, unexpectedNotificationCount, "想定外の通知を呼び出しません。");
        }
        finally { DisposeWorkspace(); }
    }

    /// <summary>正常な素材の曲から破損・欠落素材の曲へ送っても前曲の素材を残さず、利用できる同曲素材または既定画像を表示して再生を続けます。</summary>
    /// <remarks>実際に復号した画像を素材の原寸で識別します。元のパスと例外を診断で確認し、NLog構成は準備から復元まで所有します。</remarks>
    [TestMethod]
    [DoNotParallelize]
    [DataRow("broken-stage")]
    [DataRow("broken-banner")]
    [DataRow("broken-both")]
    [DataRow("missing-both")]
    [DataRow("missing-external")]
    [DataRow("broken-external")]
    public void PlaybackPanelView_ArtworkFailureKeepsCurrentSelectionAndPlayback(string scenario)
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool workspaceDisposed = false;
        void DisposeWorkspace()
        {
            if (workspaceDisposed) { return; }
            workspaceDisposed = true;
            workspace.Dispose();
        }
        try
        {
            int unexpectedNotificationCount = 0;
            TestUiDispatcherHost.RunWindowTest(scope =>
            {
                string directory = workspace.RootDirectory;
                LoggingConfiguration? originalLogging = null;
                bool loggingSnapshotCaptured = false;
                MemoryTarget? logs = null;
                PlaybackPanelViewModel? panel = null;
                PlaybackPanelView? view = null;
                Window? window = null;
                Task selection = Task.CompletedTask;
                Exception? primaryFailure = null;
                List<Exception> cleanupFailures = [];
                void Cleanup(Action cleanup)
                {
                    try
                    {
                        cleanup();
                    }
                    catch (Exception exception)
                    {
                        cleanupFailures.Add(exception);
                    }
                }
                try
                {
                    Directory.CreateDirectory(directory);
                    _ = NLogWrapper.GetLogger(typeof(PlaybackPanelView));
                    // 一回限りの初期化を復元で取り消さないよう、成功後の構成だけを退避します。
                    originalLogging = LogManager.Configuration;
                    loggingSnapshotCaptured = true;
                    logs = new MemoryTarget();
                    logs.Layout = "${message}|${exception:format=tostring}";
                    var configuration = new LoggingConfiguration();
                    string loggerName = typeof(PlaybackPanelView).FullName ?? throw new InvalidOperationException("Playback panel logger name is unavailable.");
                    configuration.AddRule(LogLevel.Warn, LogLevel.Fatal, logs, loggerName);
                    LogManager.Configuration = configuration;
                    var settings = new InMemoryPlaybackSettingsStore
                    {
                        UseExternalPanelImage = scenario.EndsWith("external", StringComparison.Ordinal),
                        StagefilePath = Path.Combine(directory, "external.png")
                    };
                    var player = new PreloadBmsPlayer { SupportsBmson = true };
                    var rows = new MainChartListViewModel();
                    var dialogs = new FakePlaybackDialogService();
                    panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
                        settings, dialogs, _ => System.Threading.Interlocked.Increment(ref unexpectedNotificationCount), new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
                    view = new PlaybackPanelView();
                    view.DataContext = panel;
                    window = new Window();
                    window.Content = view;
                    window.Width = 640;
                    window.Height = 360;
                    window.ShowInTaskbar = false;
                    var artwork = (Image)view.FindName("gridBMSPlayerImage");
                    var banner = (Border)view.FindName("gridBMSPlayerControlsBanner");
                    WriteArtworkFixture(directory, "stage-a.png", 2);
                    WriteArtworkFixture(directory, "banner-a.png", 3);
                    WriteArtworkFixture(directory, "stage-b.png", 4);
                    WriteArtworkFixture(directory, "banner-b.png", 5);
                    if (scenario is "broken-stage" or "broken-both")
                    {
                        File.WriteAllText(Path.Combine(directory, "stage-b.png"), "broken stage image");
                    }
                    if (scenario is "broken-banner" or "broken-both")
                    {
                        File.WriteAllText(Path.Combine(directory, "banner-b.png"), "broken banner image");
                    }
                    if (scenario == "broken-external")
                    {
                        File.WriteAllText(settings.StagefilePath, "broken external image");
                    }
                    string[] paths = [Path.Combine(directory, "first.bms"), Path.Combine(directory, "second.bmson")];
                    foreach (string path in paths)
                    {
                        File.WriteAllText(path, "");
                    }
                    bool chartMaterialsAbsent = scenario is "missing-both" or "missing-external" or "broken-external";
                    ChartFile[] charts = [
                        ChartTestValues.Empty() with { Path = paths[0], Stagefile = "stage-a.png", Banner = "banner-a.png" },
                        ChartTestValues.Empty(ChartFileKind.Bmson) with
                        {
                            Path = paths[1],
                            Stagefile = chartMaterialsAbsent ? "missing-stage.png" : "stage-b.png",
                            Banner = chartMaterialsAbsent ? "missing-banner.png" : "banner-b.png"
                        }
                    ];
                    rows.Rows = charts.Select(chart => (object)rows.RowProjection.CreateLibraryRow(null, chart)).ToList();
                    scope.ShowAndWaitForContentRendered(window);
                    window.UpdateLayout();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    for (int index = 0; index < charts.Length; index++)
                    {
                        selection = index == 0 ? panel.StartAtIndex(0) : panel.Next();
                        TestUiDispatcherHost.AwaitTaskOnDispatcher(selection, "ArtworkFailure.selection");
                        TestUiDispatcherHost.ProcessQueuedPresentation();
                        Assert.AreEqual(charts[index].Path, panel.NowPlayingChart?.Path);
                        Assert.AreEqual(ChartFileStatus.PLAY, panel.GetPlaybackStatus(charts[index]));
                        if (index == 0)
                        {
                            AssertArtworkFixture(artwork.Source, 2);
                            AssertArtworkFixture((banner.Background as ImageBrush)?.ImageSource, 3);
                        }
                        else if (scenario == "broken-stage")
                        {
                            Assert.AreSame(view.FindResource("Playback.DefaultImage"), artwork.Source);
                            AssertArtworkFixture((banner.Background as ImageBrush)?.ImageSource, 5);
                        }
                        else if (scenario == "broken-banner")
                        {
                            AssertArtworkFixture(artwork.Source, 4);
                            AssertArtworkFixture((banner.Background as ImageBrush)?.ImageSource, 4);
                        }
                        else
                        {
                            Assert.AreSame(view.FindResource("Playback.DefaultImage"), artwork.Source);
                            Assert.IsNull(banner.Background);
                        }
                    }
                    Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount);
                    CollectionAssert.AreEqual(paths, player.Starts.ToArray());
                    LogManager.Flush();
                    string diagnostics = string.Join(Environment.NewLine, logs.Logs);
                    string expectedPath = scenario.EndsWith("external", StringComparison.Ordinal)
                        ? settings.StagefilePath
                        : Path.Combine(directory, scenario == "broken-banner" ? "banner-b.png" : scenario == "missing-both" ? "missing-stage.png" : "stage-b.png");
                    string expectedDiagnostic = logs.Logs.FirstOrDefault(entry => entry.Contains(expectedPath, StringComparison.Ordinal))
                        ?? throw new AssertFailedException("失敗素材の元pathを診断に残していません: " + expectedPath);
                    StringAssert.Contains(expectedDiagnostic, "playback_artwork failed");
                    if (scenario is "broken-both" or "missing-both")
                    {
                        StringAssert.Contains(diagnostics, Path.Combine(directory, scenario == "broken-both" ? "banner-b.png" : "missing-banner.png"));
                    }
                    if (scenario is "missing-both" or "missing-external")
                    {
                        StringAssert.Contains(expectedDiagnostic, nameof(FileNotFoundException));
                    }
                    else
                    {
                        Assert.IsTrue(expectedDiagnostic.Contains("Exception", StringComparison.Ordinal), "実decoderの元例外を同じpathの診断に残します。");
                    }
                }
                catch (Exception exception)
                {
                    primaryFailure = exception;
                    throw;
                }
                finally
                {
                    // 部分setupも回収し、後片付けの二次故障で元のsetup・本文故障を置き換えません。
                    if (panel != null)
                    {
                        Cleanup(panel.BeginShutdown);
                        Cleanup(() => TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.CloseForShutdown(), "ArtworkFailure.shutdown"));
                    }
                    Cleanup(() => TestUiDispatcherHost.AwaitTaskOnDispatcher(selection, "ArtworkFailure.selection-cleanup"));
                    if (view != null)
                    {
                        Cleanup(view.DisposePlayerHost);
                    }
                    if (window != null)
                    {
                        Cleanup(() => window.Content = null);
                        Cleanup(window.Close);
                    }
                    if (Directory.Exists(directory))
                    {
                        Cleanup(() => DisposeWorkspace());
                    }
                    Cleanup(() => LogManager.Flush());
                    if (loggingSnapshotCaptured)
                    {
                        Cleanup(() => LogManager.Configuration = originalLogging);
                    }
                    if (logs != null)
                    {
                        Cleanup(logs.Dispose);
                    }
                    if (cleanupFailures.Count != 0)
                    {
                        var cleanupFailure = new AggregateException("ArtworkFailure fixture cleanup failed.", cleanupFailures);
                        if (primaryFailure != null)
                        {
                            primaryFailure.Data["ArtworkFailureCleanupFailures"] = cleanupFailure.ToString();
                        }
                        else
                        {
                            throw cleanupFailure;
                        }
                    }
                }
            });
            Assert.AreEqual(0, unexpectedNotificationCount, "想定外の通知を呼び出しません。");
        }
        finally { DisposeWorkspace(); }
    }

    /// <summary>初期状態で非表示の子HWNDを所有UIスレッド上に生成し、指定した題名・字幕・作者を画面に反映します。</summary>
    /// <remarks>実Windowを表示してWin32の親と所有スレッド、コンパイル済みBindingでの題名表示を確認します。</remarks>
    [TestMethod]
    [DoNotParallelize]
    public void PlaybackPanelView_CompiledTreeMaterializesCurrentSurfaceAndHeader()
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool workspaceDisposed = false;
        void DisposeWorkspace()
        {
            if (workspaceDisposed) { return; }
            workspaceDisposed = true;
            workspace.Dispose();
        }
        try
        {
            TestUiDispatcherHost.RunWindowTest(windowTest =>
            {
                string directory = workspace.RootDirectory;
                var window = new Window
                {
                    Width = 640d,
                    Height = 360d,
                    ShowInTaskbar = false,
                    WindowStyle = WindowStyle.None
                };
                try
                {
                    var settings = new InMemoryPlaybackSettingsStore
                    {
                        PlayerPanelState = PlayerPanelState.TITLE_LARGE
                    };
                    PlaybackPanelViewModel panel = CreatePanel(testSettings, CreateBmiPlayer(directory), settings);
                    string[] values = new string[29];
                    values[0] = "0123456789abcdef0123456789abcdef";
                    values[1] = "Current Title";
                    values[2] = "[Current Subtitle]";
                    values[3] = "Current Artist";
                    values[7] = Path.Combine(Path.GetTempPath(), "current.bms");
                    ChartFile current = ChartSongStorageMapping.FromBmsRow(ChartSongStorageMapping.FromRawSongValues(values));
                    panel.SetBmsPlayerHeader(current);

                    var view = new PlaybackPanelView { DataContext = panel };
                    window.Content = view;
                    windowTest.ShowAndWaitForContentRendered(window);
                    window.UpdateLayout();
                    TestUiDispatcherHost.ProcessQueuedPresentation();

                    var playerHost = (ExternalPlayerHwndHost)view.FindName("externalPlayerHost");
                    Assert.AreEqual(Visibility.Collapsed, playerHost.Visibility);
                    ExternalPlayerHostObservation.AssertOwnedChild(playerHost.Handle, window);
                    Assert.AreEqual(playerHost.Handle, view.PlayerHostHandle);
                    var title = (TextBlock)view.FindName("gridBMSPlayerControlsTitle");
                    var subtitle = (TextBlock)view.FindName("gridBMSPlayerControlsSubtitle");
                    var artist = (TextBlock)view.FindName("gridBMSPlayerControlsArtist");

                    Assert.AreEqual("Current Title", title.Text);
                    Assert.AreEqual("[Current Subtitle]", subtitle.Text);
                    Assert.AreEqual("Current Artist", artist.Text);
                }
                finally
                {
                    (window.Content as PlaybackPanelView)?.DisposePlayerHost();
                    window.Content = null;
                    window.Close();
                    DisposeWorkspace();
                }
            });
        }
        finally { DisposeWorkspace(); }
    }

    /// <summary>親ホストの接続までは面切替を無効にし、保存した要求面を保持します。接続後は停止中でも面を選べ、再生・画面内の重ね合わせ・別窓・切離しと再接続で同じ子HWNDの物理寸法と選択面を保ちます。</summary>
    /// <remarks>実Windowのcompiled controlと子HWNDを使い、外部プロセスとそのウィンドウ操作は既存窓口で代替します。</remarks>
    [TestMethod]
    [DoNotParallelize]
    public void PlaybackPanelView_PlayerSurfaceAndOverlayPreserveHostAndPhysicalLayout()
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool workspaceDisposed = false;
        void DisposeWorkspace()
        {
            if (workspaceDisposed) { return; }
            workspaceDisposed = true;
            workspace.Dispose();
        }
        try
        {
            int unexpectedNotificationCount = 0;
            TestUiDispatcherHost.RunWindowTest(scope =>
            {
                string directory = workspace.RootDirectory;
                string path = Path.Combine(directory, "playing.bms");
                File.WriteAllText(path, "#TITLE external surface");
                var gateway = new RecordingExternalPlayerProcessGateway();
                gateway.Session.KeepRunning = true;
                gateway.Session.MainWindowHandle = new ExternalWindowHandle(new IntPtr(21));
                BMIIDXView2015 player = CreateBmiPlayer(directory, gateway);
                var rows = new MainChartListViewModel { Rows = new List<object> { ChartTestValues.Empty() with { Path = path } } };
                var settings = new InMemoryPlaybackSettingsStore { PlayerPanelState = PlayerPanelState.TITLE_LARGE, PlayerPanelExpandedView = PlayerPanelExpandedView.BMS_PLAYER };
                var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
                    settings, new FakePlaybackDialogService(),
                    _ => System.Threading.Interlocked.Increment(ref unexpectedNotificationCount), new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
                var view = new PlaybackPanelView { DataContext = panel };
                var window = new Window { Content = view, Width = 800d, Height = 400d, WindowStyle = WindowStyle.None };
                try
                {
                    scope.ShowAndWaitForContentRendered(window);
                    var host = (ExternalPlayerHwndHost)view.FindName("externalPlayerHost");
                    IntPtr handle = host.Handle;
                    ExternalPlayerHostObservation.AssertOwnedChild(handle, window);
                    var surface = (Button)view.FindName("buttonBMSPlayerControlsRotatePanelState");
                    Assert.IsTrue(surface.IsVisible);
                    Assert.IsFalse(surface.IsEnabled);
                    Assert.AreEqual(PlayerPanelSurface.TitleImage, view.EffectivePlayerPanelState, "ホストの接続前は面を表示できません。");
                    surface.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, surface));
                    Assert.AreEqual(PlayerPanelExpandedView.BMS_PLAYER, settings.PlayerPanelExpandedView, "接続前は無効で、押しても切り替わりません。");

                    panel.AttachWindowHost(new RecordingExternalPlayerWindowHost(new ExternalWindowHandle(handle)));
                    view.EnsureSelectedSurfaceAvailable();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.IsTrue(surface.IsVisible && surface.IsEnabled);
                    Assert.AreEqual(PlayerPanelSurface.PlayerSurface, view.EffectivePlayerPanelState);
                    surface.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, surface));
                    Assert.AreEqual(PlayerPanelExpandedView.SOUND_ONLY, settings.PlayerPanelExpandedView, "接続後は停止中でも拡大時の表示を切り替えます。");
                    Assert.AreEqual(PlayerPanelState.TITLE_LARGE, settings.PlayerPanelState, "開閉は変えません。");
                    Assert.AreEqual(PlayerPanelSurface.TitleImage, view.EffectivePlayerPanelState);
                    Assert.IsNull(panel.NowPlayingChart);
                    Assert.AreEqual(0, gateway.PrepareCount, "面の選択でプレイヤーを起動しません。");

                    TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "external-surface-start");
                    Assert.IsTrue(gateway.Session.Started);
                    Assert.AreEqual(path, panel.NowPlayingChart?.Path);
                    surface.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, surface));
                    Assert.AreEqual(PlayerPanelExpandedView.BMS_PLAYER, settings.PlayerPanelExpandedView);
                    Assert.AreEqual(PlayerPanelSurface.PlayerSurface, view.EffectivePlayerPanelState);
                    window.UpdateLayout();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.AreEqual(Visibility.Visible, host.Visibility);
                    AssertHostVisibility(true);
                    DpiScale dpi = VisualTreeHelper.GetDpi(host);
                    Rect rectangle = ExternalPlayerHostObservation.GetRectangle(handle);
                    Assert.AreEqual(587d, rectangle.Width, 1d);
                    Assert.AreEqual(256d, rectangle.Height, 1d);
                    var body = (Grid)view.FindName("gridBMSPlayerBody");
                    Point bodyOrigin = body.PointToScreen(new Point());
                    Assert.AreEqual(bodyOrigin.X + body.ActualWidth * dpi.DpiScaleX / 2d, rectangle.X + rectangle.Width / 2d, 1d);
                    Assert.AreEqual(bodyOrigin.Y + body.ActualHeight * dpi.DpiScaleY, rectangle.Bottom, 1d);

                    // 片方でも退避中なら隠し、両方が解除されたら手動の面復元をせずに再表示します。
                    AssertHost(Visibility.Collapsed, Visibility.Visible, false);
                    AssertHost(Visibility.Collapsed, Visibility.Collapsed, true);
                    AssertHost(Visibility.Visible, Visibility.Collapsed, false);
                    AssertHost(Visibility.Visible, Visibility.Visible, false);
                    AssertHost(Visibility.Hidden, Visibility.Visible, false);
                    AssertHost(Visibility.Hidden, Visibility.Hidden, true);
                    AssertHost(Visibility.Visible, Visibility.Visible, false);
                    AssertHost(Visibility.Visible, Visibility.Collapsed, false);
                    AssertHost(Visibility.Collapsed, Visibility.Collapsed, true);

                    void AssertHost(Visibility overlay, Visibility modal, bool visible)
                    {
                        view.OverlayVisibility = overlay;
                        view.ModalWindowVisibility = modal;
                        window.UpdateLayout();
                        TestUiDispatcherHost.ProcessQueuedPresentation();
                        Assert.AreEqual(PlayerPanelSurface.PlayerSurface, view.EffectivePlayerPanelState);
                        Assert.AreEqual(visible ? Visibility.Visible : Visibility.Collapsed, host.Visibility);
                        AssertHostVisibility(visible);
                    }

                    void AssertHostVisibility(bool visible)
                    {
                        // 配置確定後に保留されている入力も消化し、WPFと子HWNDの両方の表示を確認します。
                        TestUiDispatcherHost.ProcessQueuedBackground();
                        Assert.AreEqual(visible, host.IsVisible);
                        Assert.AreEqual(handle, host.Handle);
                        Assert.IsTrue(ExternalPlayerHostObservation.IsWindow(handle));
                        Assert.AreEqual(visible, TestWindowPresentationScope.IsNativeWindowVisible(handle));
                    }

                    // E3: 外部プレイヤーの面を表示中に閉じても、アニメーションを使わず最終状態へ切り替わります。
                    panel.PlayerPanelState = PlayerPanelState.TITLE_SMALL;
                    Assert.AreEqual(PlayerPanelSurface.CompactImage, view.EffectivePlayerPanelState);
                    Assert.IsFalse(IsPanelAnimated(view), "プレイヤー面を表示中の閉じる操作は即時です。");
                    Assert.AreEqual(Visibility.Collapsed, host.Visibility);
                    panel.PlayerPanelState = PlayerPanelState.TITLE_LARGE;
                    Assert.AreEqual(PlayerPanelSurface.PlayerSurface, view.EffectivePlayerPanelState);
                    Assert.IsFalse(IsPanelAnimated(view), "プレイヤー面を表示する開く操作は即時です。");

                    // 退避中に題名へ切り替わった場合は、別窓を閉じても外部面を再表示しません。
                    view.ModalWindowVisibility = Visibility.Visible;
                    panel.ToggleExpandedView();
                    view.ModalWindowVisibility = Visibility.Collapsed;
                    window.UpdateLayout();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.AreEqual(PlayerPanelExpandedView.SOUND_ONLY, settings.PlayerPanelExpandedView);
                    Assert.AreEqual(Visibility.Collapsed, host.Visibility);
                    AssertHostVisibility(false);

                    panel.ToggleExpandedView();
                    panel.PlayerPanelState = PlayerPanelState.TITLE_SMALL;
                    window.Content = null;
                    window.UpdateLayout();
                    // PlaybackPanelViewのLoaded／Unloadedで購読と表示状態が切り替わるため、Backgroundまで消化する。
                    TestUiDispatcherHost.ProcessQueuedBackground();
                    Assert.IsTrue(ExternalPlayerHostObservation.IsWindow(handle));
                    window.Content = view;
                    window.UpdateLayout();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    // PlaybackPanelViewのLoaded／Unloadedで購読と表示状態が切り替わるため、Backgroundまで消化する。
                    TestUiDispatcherHost.ProcessQueuedBackground();
                    Assert.AreEqual(PlayerPanelState.TITLE_SMALL, panel.PlayerPanelState);
                    Assert.AreEqual(PlayerPanelExpandedView.BMS_PLAYER, panel.PlayerPanelExpandedView);
                    Assert.AreEqual(PlayerPanelSurface.CompactImage, view.EffectivePlayerPanelState);
                    Assert.AreEqual(handle, host.Handle);
                    ExternalPlayerHostObservation.AssertOwnedChild(handle, window);
                }
                finally
                {
                    panel.BeginShutdown();
                    gateway.Session.KeepRunning = false;
                    try { TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.CloseForShutdown(), "external-surface-shutdown"); }
                    finally
                    {
                        view.DisposePlayerHost();
                        window.Content = null;
                        window.Close();
                        DisposeWorkspace();
                    }
                }
            });
            Assert.AreEqual(0, unexpectedNotificationCount, "想定外の通知を呼び出しません。");
        }
        finally { DisposeWorkspace(); }
    }

    /// <summary>パネルの高さ・題名の余白・バナーの不透明度・ぼかしのいずれかにアニメーションが掛かっているかを返します。</summary>
    private static bool IsPanelAnimated(PlaybackPanelView view)
    {
        var title = (FrameworkElement)view.FindName("gridBMSPlayerTitlePanel");
        var banner = (FrameworkElement)view.FindName("gridBMSPlayerControlsBanner");
        var blur = (System.Windows.Media.Effects.BlurEffect)((UIElement)view.FindName("gridBMSPlayerImage")).Effect;
        // アニメーションの時計は最初の描画の刻みで有効になるため、時計の保持（HasAnimatedProperties）も併せて観測します。
        return view.HasAnimatedProperties || title.HasAnimatedProperties || banner.HasAnimatedProperties || blur.HasAnimatedProperties
            || DependencyPropertyHelper.GetValueSource(view, FrameworkElement.HeightProperty).IsAnimated
            || DependencyPropertyHelper.GetValueSource(title, FrameworkElement.MarginProperty).IsAnimated
            || DependencyPropertyHelper.GetValueSource(banner, UIElement.OpacityProperty).IsAnimated
            || DependencyPropertyHelper.GetValueSource(blur, System.Windows.Media.Effects.BlurEffect.RadiusProperty).IsAnimated;
    }

    /// <summary>閉じて停止中の「BMSプレイヤー」と、外部プレイヤーで再生中に開いた「音声のみ」で、保存された拡大時の表示から作るツールチップが言語を変えると翻訳されます。言語の変更中も保存値・表示面・再生状態と現在曲を保ちます。</summary>
    /// <remarks>言語変更通知が実ボタンのBindingへ届くことを確認します。期待値は表示リソースから組み立て、外部プレイヤーの起動・終了は記録窓口で観測し、表示言語は終了時に復元します。</remarks>
    [TestMethod]
    [DoNotParallelize]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public void PlaybackPanelView_ExpandedViewTooltipFollowsLanguageWithoutChangingSurfaceOrPlayback(bool bmsPlayerView, bool playing)
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        try
        {
            TestUiDispatcherHost.RunWindowTest(scope =>
            {
                CultureInfo? previousCulture = Resources.Culture;
                string directory = workspace.RootDirectory;
                string path = Path.Combine(directory, "tooltip.bms");
                File.WriteAllText(path, "#TITLE tooltip");
                var gateway = new RecordingExternalPlayerProcessGateway();
                gateway.Session.KeepRunning = true;
                gateway.Session.MainWindowHandle = new ExternalWindowHandle(new IntPtr(21));
                BMIIDXView2015 player = CreateBmiPlayer(directory, gateway);
                var rows = new MainChartListViewModel { Rows = new List<object> { ChartTestValues.Empty() with { Path = path } } };
                var settings = new InMemoryPlaybackSettingsStore
                {
                    PlayerPanelState = bmsPlayerView ? PlayerPanelState.TITLE_SMALL : PlayerPanelState.TITLE_LARGE,
                    PlayerPanelExpandedView = bmsPlayerView ? PlayerPanelExpandedView.BMS_PLAYER : PlayerPanelExpandedView.SOUND_ONLY
                };
                var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
                    settings, new FakePlaybackDialogService(), _ => Assert.Fail("想定外の再生失敗通知です。"), new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
                var view = new PlaybackPanelView { DataContext = panel };
                var window = new Window { Content = view, Width = 800d, Height = 400d, ShowInTaskbar = false };
                try
                {
                    ResourceService.Current.ChangeCulture("ja-JP");
                    scope.ShowAndWaitForContentRendered(window);
                    var host = (ExternalPlayerHwndHost)view.FindName("externalPlayerHost");
                    panel.AttachWindowHost(new RecordingExternalPlayerWindowHost(new ExternalWindowHandle(host.Handle)));
                    if (playing)
                    {
                        TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "tooltip-start");
                    }
                    window.UpdateLayout();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    // 前提: 要求した組合せで、実効の表示面と再生状態が対象になっている。
                    Assert.AreEqual(bmsPlayerView ? PlayerPanelSurface.CompactImage : PlayerPanelSurface.TitleImage, view.EffectivePlayerPanelState);
                    Assert.AreEqual(playing, panel.IsPlaying);

                    var button = (Button)view.FindName("buttonBMSPlayerControlsRotatePanelState");
                    PlayerPanelState requested = panel.PlayerPanelState;
                    PlayerPanelExpandedView requestedView = panel.PlayerPanelExpandedView;
                    PlayerPanelSurface effective = view.EffectivePlayerPanelState;
                    string? chartPath = panel.NowPlayingChart?.Path;
                    int prepares = gateway.PrepareCount;
                    int closeRequests = gateway.Session.CloseMainWindowCount;
                    int kills = gateway.Session.KillCount;

                    string TooltipForCurrentCulture()
                    {
                        string? tooltip = button.ToolTip as string;
                        Assert.IsNotNull(tooltip);
                        Assert.AreEqual(
                            Resources.Playback_expanded_view + ": " + (bmsPlayerView
                                ? Resources.Playback_expanded_view_bms_player
                                : Resources.Playback_expanded_view_sound_only),
                            tooltip);
                        return tooltip;
                    }

                    string initialTooltip = TooltipForCurrentCulture();
                    ResourceService.Current.ChangeCulture("en-US");
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.AreNotEqual(initialTooltip, TooltipForCurrentCulture());

                    ResourceService.Current.ChangeCulture("ja-JP");
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.AreEqual(initialTooltip, TooltipForCurrentCulture());
                    Assert.AreEqual(effective, view.EffectivePlayerPanelState);
                    Assert.AreEqual(requested, settings.PlayerPanelState);
                    Assert.AreEqual(requestedView, settings.PlayerPanelExpandedView);
                    Assert.AreEqual(playing, panel.IsPlaying);
                    Assert.AreEqual(chartPath, panel.NowPlayingChart?.Path);
                    Assert.AreEqual(prepares, gateway.PrepareCount);
                    Assert.AreEqual(closeRequests, gateway.Session.CloseMainWindowCount);
                    Assert.AreEqual(kills, gateway.Session.KillCount);
                }
                finally
                {
                    ResourceService.Current.ChangeCulture(previousCulture?.Name ?? "en-US");
                    Resources.Culture = previousCulture;
                    panel.BeginShutdown();
                    gateway.Session.KeepRunning = false;
                    try { TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.CloseForShutdown(), "tooltip-shutdown"); }
                    finally
                    {
                        view.DisposePlayerHost();
                        window.Content = null;
                        window.Close();
                    }
                }
            });
        }
        finally { workspace.Dispose(); }
    }

    /// <summary>利用不能な外部プレイヤー面を指定した小型表示から、別の再生パネルや大小切替を通して今のパネルの題名を表示します。</summary>
    /// <remarks>実Windowで題名のBindingと大小切替ボタンの接続を確認します。表示面を選べる条件はCoreの再生パネルテストが扱います。</remarks>
    [TestMethod]
    [DoNotParallelize]
    public void PlaybackPanelView_PresentsCurrentHeaderAfterContextAndSizeChanges()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            var window = new Window { Width = 640d, Height = 360d, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
            PlaybackPanelViewModel compactPanel = CreatePanel(testSettings, new FakeBmsPlayer(), new InMemoryPlaybackSettingsStore());
            compactPanel.PlayerPanelState = PlayerPanelState.TITLE_SMALL;
            compactPanel.SetBmsPlayerHeader(ChartTestValues.Empty() with { RawTitle = "Compact chart" });
            PlaybackPanelViewModel expandedPanel = CreatePanel(testSettings, new FakeBmsPlayer(), new InMemoryPlaybackSettingsStore());
            expandedPanel.PlayerPanelState = PlayerPanelState.TITLE_LARGE;
            expandedPanel.SetBmsPlayerHeader(ChartTestValues.Empty() with { RawTitle = "Expanded chart" });
            var view = new PlaybackPanelView { DataContext = compactPanel };
            window.Content = view;
            try
            {
                windowTest.ShowAndWaitForContentRendered(window);
                var compactTitle = (TextBlock)view.FindName("gridBMSPlayerControlsTitle2");
                var title = (TextBlock)view.FindName("gridBMSPlayerControlsTitle");
                Assert.AreEqual(PlayerPanelSurface.CompactImage, view.EffectivePlayerPanelState);
                Assert.IsTrue(compactTitle.IsVisible);
                StringAssert.Contains(compactTitle.Text, "Compact chart");

                view.DataContext = expandedPanel;
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(title.IsVisible);
                Assert.AreEqual("Expanded chart", title.Text);
                Assert.IsFalse(compactTitle.IsVisible);

                view.DataContext = compactPanel;
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(compactTitle.IsVisible);
                StringAssert.Contains(compactTitle.Text, "Compact chart");
                var resize = (Button)view.FindName("buttonBMSPlayerControlsRotatePanelState2");
                resize.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, resize));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(PlayerPanelSurface.TitleImage, view.EffectivePlayerPanelState, "プレイヤー面を表示できない場合は題名を表示します。");
                Assert.IsFalse(compactTitle.IsVisible);
                Assert.AreEqual("Compact chart", title.Text);
            }
            finally
            {
                view.DisposePlayerHost();
                window.Content = null;
                window.Close();
            }
        });
    }

    /// <summary>Viewを再読込みした後は旧購読期間の開始通知と受理済み面要求を破棄し、新しい期間の通知と停止中の面要求だけ適用します。</summary>
    /// <remarks>実WindowのLoaded・compiled binding・子HWNDまたはanimationを観測するため表示し、共有WPF資源を使うこのケースだけ非並列にします。</remarks>
    [TestMethod]
    [DoNotParallelize]
    public void PlaybackPanelView_ReloadRejectsEventsQueuedByThePreviousSubscription()
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool workspaceDisposed = false;
        void DisposeWorkspace()
        {
            if (workspaceDisposed) { return; }
            workspaceDisposed = true;
            workspace.Dispose();
        }
        try
        {
            TestUiDispatcherHost.RunWindowTest(windowTest =>
            {
                string directory = workspace.RootDirectory;
                var queuedDispatcher = new QueuedPlaybackUiDispatcher();
                var panel = new PlaybackPanelViewModel(
                    CreateBmiPlayer(directory),
                    queuedDispatcher,
                    new MainChartListPlaybackQueue(new MainChartListViewModel()),
                    new InMemoryPlaybackSettingsStore(),
                    new FakePlaybackDialogService(),
                    _ => { },
                    new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
                var view = new PlaybackPanelView { DataContext = panel };
                var window = new Window
                {
                    Width = 640d,
                    Height = 360d,
                    Content = view,
                    ShowInTaskbar = false,
                    WindowStyle = WindowStyle.None
                };
                int startingCount = 0;
                int startedCount = 0;
                view.PlaybackStarting += (_, _) => startingCount++;
                view.PlaybackStarted += (_, _) => startedCount++;

                try
                {
                    windowTest.ShowAndWaitForContentRendered(window);
                    window.UpdateLayout();
                    IntPtr parentHandle = view.PlayerHostHandle;
                    ExternalPlayerHostObservation.AssertOwnedChild(parentHandle, window);
                    panel.AttachWindowHost(new RecordingExternalPlayerWindowHost(new ExternalWindowHandle(parentHandle)));
                    view.EnsureSelectedSurfaceAvailable();
                    queuedDispatcher.RunAll();
                    TestUiDispatcherHost.ProcessQueuedPresentation();

                    panel.PlayerPanelState = PlayerPanelState.TITLE_SMALL;
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.Start(requestPlayerSurface: view.CaptureBmsPlayerSurfaceRequest()), "old-surface-request");
                    long oldGeneration = panel.BeginPlayback(ChartTestValues.Empty(), 0);
                    panel.NotifyPlaybackStarted(oldGeneration);
                    window.Content = null;
                    window.UpdateLayout();
                    // PlaybackPanelViewのLoaded／Unloadedで購読と表示状態が切り替わるため、Backgroundまで消化する。
                    TestUiDispatcherHost.ProcessQueuedBackground();
                    window.Content = view;
                    window.UpdateLayout();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    // PlaybackPanelViewのLoaded／Unloadedで購読と表示状態が切り替わるため、Backgroundまで消化する。
                    TestUiDispatcherHost.ProcessQueuedBackground();

                    queuedDispatcher.RunAll();
                    Assert.AreEqual(0, startingCount);
                    Assert.AreEqual(0, startedCount);
                    Assert.AreEqual(PlayerPanelState.TITLE_SMALL, panel.PlayerPanelState, "旧購読期間の面の要求ではパネルを開きません。");

                    TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StopPlayback(), "old-notification-session-stop");
                    queuedDispatcher.RunAll();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.Start(requestPlayerSurface: view.CaptureBmsPlayerSurfaceRequest()), "current-surface-request");
                    long currentGeneration = panel.BeginPlayback(ChartTestValues.Empty(), 0);
                    panel.NotifyPlaybackStarted(currentGeneration);
                    queuedDispatcher.RunAll();
                    Assert.AreEqual(1, startingCount);
                    Assert.AreEqual(1, startedCount);
                    Assert.AreEqual(PlayerPanelState.TITLE_LARGE, panel.PlayerPanelState, "現在の購読期間の面の要求でパネルを開きます。");
                }
                finally
                {
                    panel.BeginShutdown();
                    try { TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.CloseForShutdown(), "reload-subscription-shutdown"); }
                    finally
                    {
                        view.DisposePlayerHost();
                        window.Content = null;
                        window.Close();
                        DisposeWorkspace();
                    }
                }
            });
        }
        finally { DisposeWorkspace(); }
    }

    /// <summary>DataContext交換・Unloadedで遅延した前曲ボタンの再開を取消し、旧購読通知とバナーを持ち越さず新VMの通知もUIへ安全に渡すことを確認します。</summary>
    /// <remarks>実WindowのLoaded・compiled binding・子HWNDまたはanimationを観測するため表示し、時計だけを明示配送へ置換します。共有WPF資源を使うため非並列にします。</remarks>
    [TestMethod]
    [DoNotParallelize]
    public void PlaybackPanelView_UnloadedCancelsPendingPreviousButtonRestart()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            var player = new FakeBmsPlayer();
            PlaybackPanelViewModel panel = CreatePanel(testSettings, player);
            var replacementPlayer = new FakeBmsPlayer();
            PlaybackPanelViewModel replacementPanel = CreatePanel(testSettings, replacementPlayer);
            var timers = new List<ManualPreviousButtonTimer>();
            var panels = new List<PlaybackPanelViewModel> { panel, replacementPanel };
            var view = new PlaybackPanelView(_ =>
            {
                var timer = new ManualPreviousButtonTimer();
                timers.Add(timer);
                return timer;
            })
            { DataContext = panel };
            int viewStartingCount = 0;
            int viewStartedCount = 0;
            view.PlaybackStarting += (_, _) => viewStartingCount++;
            view.PlaybackStarted += (_, _) => viewStartedCount++;
            var window = new Window
            {
                Width = 640d,
                Height = 360d,
                Content = view,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None
            };

            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            try
            {
                // 終了受付のコマンド通知も、このケースが所有するUI Dispatcherへ配送します。
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                windowTest.ShowAndWaitForContentRendered(window);
                Assert.IsTrue(view.IsLoaded);

                long generation = panel.BeginPlayback(ChartTestValues.Empty(), 0);
                panel.NotifyPlaybackStarted(generation);
                Assert.AreEqual(1, viewStartingCount);
                Assert.AreEqual(1, viewStartedCount);

                Task restartObserved = player.WaitForCommandAsync("Restart");
                view.HandlePreviousButtonClick(1);
                ManualPreviousButtonTimer initialTimer = timers.Single();
                Assert.AreEqual(1, initialTimer.StartCount);
                Assert.AreEqual(1, initialTimer.SubscriberCount);
                initialTimer.DeliverTick();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(
                    restartObserved,
                    "PlaybackPanelView_UnloadedCancelsPendingPreviousButtonRestart.initial-restart");
                while (player.Commands.TryDequeue(out _))
                {
                }

                Assert.AreEqual(1, initialTimer.DeliveryCount);
                view.HandlePreviousButtonClick(1);
                Assert.AreEqual(2, initialTimer.StartCount);
                int initialStops = initialTimer.StopCount;
                view.DataContext = replacementPanel;
                AssertPreviousButtonTimerCancelled(initialTimer, initialStops);
                Assert.IsFalse(player.Commands.Contains("Restart"));
                Assert.IsFalse(replacementPlayer.Commands.Contains("Restart"));

                Task replacementRestartObserved = replacementPlayer.WaitForCommandAsync("Restart");
                view.HandlePreviousButtonClick(1);
                ManualPreviousButtonTimer replacementTimer = timers.Last();
                Assert.AreNotSame(initialTimer, replacementTimer);
                Assert.AreEqual(1, replacementTimer.StartCount);
                Assert.AreEqual(1, replacementTimer.SubscriberCount);
                replacementTimer.DeliverTick();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(
                    replacementRestartObserved,
                    "PlaybackPanelView_UnloadedCancelsPendingPreviousButtonRestart.replacement-restart");
                while (replacementPlayer.Commands.TryDequeue(out _))
                {
                }

                var queuedDispatcher = new QueuedPlaybackUiDispatcher();
                var queuedPanel = new PlaybackPanelViewModel(
                    new FakeBmsPlayer(),
                    queuedDispatcher,
                    new MainChartListPlaybackQueue(new MainChartListViewModel()),
                    new SettingsPlaybackSettingsStore(() => testSettings),
                    new FakePlaybackDialogService(),
                    _ => { },
                    new ChartFileOperationSynchronizer(), temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
                panels.Add(queuedPanel);
                view.DataContext = queuedPanel;
                long queuedGeneration = queuedPanel.BeginPlayback(ChartTestValues.Empty(), 0);
                queuedPanel.NotifyPlaybackStarted(queuedGeneration);
                view.DataContext = replacementPanel;
                queuedDispatcher.RunAll();
                Assert.AreEqual(1, viewStartingCount);
                Assert.AreEqual(1, viewStartedCount);

                var banner = (Border)view.FindName("gridBMSPlayerControlsBanner");
                banner.Background = Brushes.Red;
                banner.BorderThickness = new Thickness(1);
                PlaybackPanelViewModel bannerPanel = CreatePanel(testSettings, new FakeBmsPlayer());
                panels.Add(bannerPanel);
                view.DataContext = bannerPanel;
                Assert.IsNull(banner.Background);
                Assert.AreEqual(new Thickness(0), banner.BorderThickness);
                view.DataContext = replacementPanel;

                Exception? backgroundException = null;
                var backgroundThread = new Thread(() =>
                {
                    try
                    {
                        replacementPanel.SetBmsPlayerHeader(ChartTestValues.Empty());
                    }
                    catch (Exception ex)
                    {
                        backgroundException = ex;
                    }
                });
                backgroundThread.Start();
                backgroundThread.Join();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsNull(backgroundException);

                view.HandlePreviousButtonClick(1);
                ManualPreviousButtonTimer unloadedTimer = timers.Last();
                Assert.AreEqual(1, unloadedTimer.StartCount);
                Assert.AreEqual(1, unloadedTimer.SubscriberCount);
                int unloadedStops = unloadedTimer.StopCount;
                window.Content = null;
                window.UpdateLayout();
                // PlaybackPanelViewのLoaded／Unloadedで購読と表示状態が切り替わるため、Backgroundまで消化する。
                TestUiDispatcherHost.ProcessQueuedBackground();

                Assert.IsFalse(view.IsLoaded);
                AssertPreviousButtonTimerCancelled(unloadedTimer, unloadedStops);
                Assert.IsFalse(replacementPlayer.Commands.Contains("Restart"));

                window.Content = view;
                window.UpdateLayout();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                // PlaybackPanelViewのLoaded／Unloadedで購読と表示状態が切り替わるため、Backgroundまで消化する。
                TestUiDispatcherHost.ProcessQueuedBackground();
                Assert.IsTrue(view.IsLoaded);
                Task reloadedRestartObserved = replacementPlayer.WaitForCommandAsync("Restart");
                view.HandlePreviousButtonClick(1);
                ManualPreviousButtonTimer reloadedTimer = timers.Last();
                Assert.AreNotSame(unloadedTimer, reloadedTimer);
                Assert.AreEqual(1, reloadedTimer.StartCount);
                Assert.AreEqual(1, reloadedTimer.SubscriberCount);
                unloadedTimer.DeliverTick();
                Assert.AreEqual(0, unloadedTimer.DeliveryCount);
                Assert.IsFalse(unloadedTimer.IsRunning);
                reloadedTimer.DeliverTick();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(
                    reloadedRestartObserved,
                    "PlaybackPanelView_UnloadedCancelsPendingPreviousButtonRestart.reloaded-restart");
                Assert.AreEqual(1, reloadedTimer.DeliveryCount);
            }
            finally
            {
                try
                {
                    window.Content = null;
                    view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                    foreach (PlaybackPanelViewModel createdPanel in panels) { createdPanel.BeginShutdown(); }
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(
                        Task.WhenAll(panels.Select(createdPanel => createdPanel.CloseForShutdown())),
                        "previous-button-cancellation-shutdown");
                }
                finally
                {
                    try { view.DisposePlayerHost(); }
                    finally
                    {
                        try { window.Close(); }
                        finally { Livet.DispatcherHelper.UIDispatcher = previousDispatcher; }
                    }
                }
            }
        });
    }

    /// <summary>内蔵と3レガシー方式で、停止中と曲の開始後に使える音声設定、早巻き、HS操作を確認します。</summary>
    /// <remarks>実View・Bindingと実レガシーplayerを使い、OSのprocess・window操作だけを代替します。方式の切替は設定画面のケースで確認します。</remarks>
    [TestMethod]
    [DoNotParallelize]
    [DataRow("Internal")]
    [DataRow("Ubmplay")]
    [DataRow("BmiIdxView")]
    [DataRow("Lr2")]
    public void PlaybackPanelView_OnlyShowsControlsOfferedByPlaybackMethod(string method)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string chartPath = workspace.GetPath("chart.bms");
        File.WriteAllText(chartPath, "#TITLE test");
        bool supportsWinding = method != "Lr2";
        bool supportsHighSpeed = method is "Ubmplay" or "BmiIdxView";
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher priorDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var handle = new ExternalWindowHandle(new IntPtr(21));
            var processGateway = new RecordingExternalPlayerProcessGateway();
            processGateway.Session.KeepRunning = true;
            processGateway.Session.MainWindowHandle = handle;
            var windowHost = new RecordingExternalPlayerWindowHost(default)
            {
                EnumeratedWindows = [handle],
                WindowClassName = "ThunderRT6FormDC",
                WindowTitle = chartPath
            };
            var settingsGateway = new RecordingPlayerSettingsGateway();
            var wait = new ExternalPlayerWaitPolicy(TimeSpan.FromSeconds(10), wait: _ => { });
            string MakeExecutable(string name)
            {
                string path = workspace.GetPath(name);
                File.WriteAllBytes(path, []);
                return path;
            }
            LR2body CreateLr2()
            {
                string configPath = workspace.GetPath("config.xml");
                File.WriteAllText(configPath, "<config><system><windowsize_x>800</windowsize_x><windowsize_y>600</windowsize_y><screenmode>1</screenmode></system><sound><volumemaster>100</volumemaster></sound><jukebox /></config>");
                return new LR2body(MakeExecutable("LR2body.exe"), new Lr2ConfigOwner(TestLr2ConfigFactory.Load(configPath)),
                    settingsGateway, processGateway, wait);
            }
            IBMSPlayer player = method switch
            {
                "Internal" => new FakeBmsPlayer(),
                "Ubmplay" => new uBMplay(MakeExecutable("uBMplay.exe"), settingsGateway, processGateway, wait),
                "BmiIdxView" => new BMIIDXView2015(MakeExecutable("BMIIDXView2015.exe"), settingsGateway, processGateway, wait),
                _ => CreateLr2()
            };
            var rows = new MainChartListViewModel
            {
                Rows = new List<object> { ChartTestValues.Empty() with { Path = chartPath } }
            };
            var panel = new PlaybackPanelViewModel(player,
                new WpfPlaybackUiDispatcher(new WpfUiScheduler(() => TestUiDispatcherHost.Dispatcher)),
                new MainChartListPlaybackQueue(rows), new InMemoryPlaybackSettingsStore(), new FakePlaybackDialogService(),
                _ => Assert.Fail("譜面の開始に失敗しました。"), new ChartFileOperationSynchronizer());
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 640, Height = 360, ShowInTaskbar = false };
            var playbackSettings = (Button)view.FindName("playerSettingsButton");
            var popup = (Popup)view.FindName("playerSettingsPopup");
            var forward = (Button)view.FindName("buttonBMSPlayerControlsFastForwardButton");
            var highSpeed = (Button)view.FindName("playerHighSpeedUpButton");
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                panel.AttachWindowHost(windowHost);
                playbackSettings.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, playbackSettings));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(popup.IsOpen);
                Assert.AreEqual(supportsWinding ? Visibility.Visible : Visibility.Collapsed, forward.Visibility);
                Assert.IsFalse(forward.IsEnabled);
                Assert.AreEqual(supportsHighSpeed, highSpeed.IsVisible);
                if (supportsHighSpeed) { Assert.IsFalse(highSpeed.IsEnabled); }
                AssertAvailableAudioControls(view, master: true, internalControls: method == "Internal");

                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "playback-controls-start");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(panel.IsPlaying);
                Assert.AreEqual(supportsWinding, forward.IsVisible && forward.IsEnabled);
                Assert.AreEqual(supportsHighSpeed, highSpeed.IsVisible && highSpeed.IsEnabled);
                AssertAvailableAudioControls(view, master: true, internalControls: method == "Internal");
            }
            finally
            {
                popup.IsOpen = false;
                processGateway.Session.KeepRunning = false;
                try
                {
                    panel.BeginShutdown();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.CloseForShutdown(), "playback-controls-shutdown");
                }
                finally
                {
                    try { view.DisposePlayerHost(); }
                    finally
                    {
                        window.Content = null;
                        window.Close();
                        Livet.DispatcherHelper.UIDispatcher = priorDispatcher;
                    }
                }
            }
        });
    }

    /// <summary>
    /// 表示切替ボタンは、内蔵では現在曲がある間、埋込み対応の外部方式では停止中も表示し、LR2では表示しません。
    /// 閉じたパネルで実際の再生ボタンを押すと、面を表示できる外部方式（uBMplay・BMIIDXView2015）だけがパネルを開き、
    /// 内蔵とLR2は閉じたままで、拡大時の表示は変えません。
    /// </summary>
    [TestMethod]
    [DoNotParallelize]
    [DataRow("Internal", false, false)]
    [DataRow("Ubmplay", true, true)]
    [DataRow("BmiIdxView", true, true)]
    [DataRow("Lr2", false, false)]
    public void PlaybackPanelView_PlayButtonFromClosedPanelOpensOnlyForEmbeddedExternalSurfaces(string method, bool buttonWhileStopped, bool opens)
    {
        // uBMplayの埋込みはOSが対応する場合だけ表示します。対応の判定は製品と同じ基準で期待値に反映します。
        if (method == "Ubmplay" && Ribbit.Util.Extensions.OperatingSystemExt.IsLaterOrEqual(Environment.OSVersion, Ribbit.Util.Extensions.OperatingSystemExt.WindowsProductName.WindowsServer2012))
        {
            buttonWhileStopped = opens = false;
        }
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string chartPath = workspace.GetPath("chart.bms");
        File.WriteAllText(chartPath, "#TITLE test");
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher priorDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var handle = new ExternalWindowHandle(new IntPtr(21));
            var processGateway = new RecordingExternalPlayerProcessGateway();
            processGateway.Session.KeepRunning = true;
            processGateway.Session.MainWindowHandle = handle;
            var settingsGateway = new RecordingPlayerSettingsGateway();
            var wait = new ExternalPlayerWaitPolicy(TimeSpan.FromSeconds(10), wait: _ => { });
            string MakeExecutable(string name)
            {
                string path = workspace.GetPath(name);
                File.WriteAllBytes(path, []);
                return path;
            }
            LR2body CreateLr2()
            {
                string configPath = workspace.GetPath("config.xml");
                File.WriteAllText(configPath, "<config><system><windowsize_x>800</windowsize_x><windowsize_y>600</windowsize_y><screenmode>1</screenmode></system><sound><volumemaster>100</volumemaster></sound><jukebox /></config>");
                return new LR2body(MakeExecutable("LR2body.exe"), new Lr2ConfigOwner(TestLr2ConfigFactory.Load(configPath)),
                    settingsGateway, processGateway, wait);
            }
            IBMSPlayer player = method switch
            {
                "Internal" => new FakeBmsPlayer(),
                "Ubmplay" => new uBMplay(MakeExecutable("uBMplay.exe"), settingsGateway, processGateway, wait),
                "BmiIdxView" => new BMIIDXView2015(MakeExecutable("BMIIDXView2015.exe"), settingsGateway, processGateway, wait),
                _ => CreateLr2()
            };
            var rows = new MainChartListViewModel
            {
                Rows = new List<object> { ChartTestValues.Empty() with { Path = chartPath } },
                SelectedIndex = 0
            };
            var settings = new InMemoryPlaybackSettingsStore { PlayerPanelState = PlayerPanelState.TITLE_SMALL, PlayerPanelExpandedView = PlayerPanelExpandedView.BMS_PLAYER };
            var panel = new PlaybackPanelViewModel(player,
                new WpfPlaybackUiDispatcher(new WpfUiScheduler(() => TestUiDispatcherHost.Dispatcher)),
                new MainChartListPlaybackQueue(rows), settings, new FakePlaybackDialogService(),
                _ => Assert.Fail("譜面の開始に失敗しました。"), new ChartFileOperationSynchronizer());
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 640, Height = 360, ShowInTaskbar = false };
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                panel.AttachWindowHost(new RecordingExternalPlayerWindowHost(new ExternalWindowHandle(view.PlayerHostHandle))
                {
                    EnumeratedWindows = [handle],
                    WindowClassName = "ThunderRT6FormDC",
                    WindowTitle = chartPath
                });
                view.EnsureSelectedSurfaceAvailable();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var surface = (Button)view.FindName("buttonBMSPlayerControlsRotatePanelState");
                Assert.AreEqual(buttonWhileStopped, surface.IsVisible, "停止中の表示切替ボタンは、埋込み対応の外部方式だけが表示します。");

                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "closed-panel-play-button");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(panel.IsPlaying);
                Assert.AreEqual(opens, !settings.PlayerPanelState.HasFlag(PlayerPanelState.TITLE_SMALL));
                Assert.AreEqual(opens ? PlayerPanelSurface.PlayerSurface : PlayerPanelSurface.CompactImage, view.EffectivePlayerPanelState);
                Assert.AreEqual(PlayerPanelExpandedView.BMS_PLAYER, settings.PlayerPanelExpandedView);
                Assert.AreEqual(method == "Internal" || buttonWhileStopped, surface.IsVisible, "現在曲がある間は内蔵も表示します。");
            }
            finally
            {
                processGateway.Session.KeepRunning = false;
                try
                {
                    panel.BeginShutdown();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.CloseForShutdown(), "closed-panel-play-button-shutdown");
                }
                finally
                {
                    try { view.DisposePlayerHost(); }
                    finally
                    {
                        window.Content = null;
                        window.Close();
                        Livet.DispatcherHelper.UIDispatcher = priorDispatcher;
                    }
                }
            }
        });
    }

    /// <summary>実ViewでmBMplayの曲移動・停止の起動引数を確認します。任意の別窓方式へ切り替えると停止を表示せず、選択曲の再生と全体設定を操作できます。</summary>
    /// <remarks>外部プロセスは起動窓口の引数で観測し、方式別の操作の有無は実コントロールで確認します。</remarks>
    [TestMethod]
    [DoNotParallelize]
    public void PlaybackPanelView_MbmplayPreviousClickAndStopLaunchExternalCommands()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string executable = workspace.GetPath("mBMplay.exe");
        string first = workspace.GetPath("first.bms");
        string current = workspace.GetPath("current.pms");
        foreach (string path in new[] { executable, first, current }) { File.WriteAllBytes(path, []); }
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            var rows = new MainChartListViewModel
            {
                Rows = new List<object> { ChartTestValues.Empty() with { Path = first }, ChartTestValues.Empty() with { Path = current } },
                SelectedIndex = 1
            };
            var starter = new RecordingExternalProgramStarter();
            var settings = new InMemoryPlaybackSettingsStore { PlayerPanelState = PlayerPanelState.TITLE_LARGE, PlayerPanelExpandedView = PlayerPanelExpandedView.BMS_PLAYER };
            var panel = new PlaybackPanelViewModel(new FakeBmsPlayer(),
                new WpfPlaybackUiDispatcher(new WpfUiScheduler(() => TestUiDispatcherHost.Dispatcher)),
                new MainChartListPlaybackQueue(rows), settings, new FakePlaybackDialogService(),
                _ => Assert.Fail("Unexpected invalid chart."), new ChartFileOperationSynchronizer(), externalProgramLaunchGateway: starter.Gateway);
            Assert.IsTrue(ExternalProgramArgumentTemplate.TryParse("--play {filePath}", out ExternalProgramArgumentTemplate arguments, out _));
            panel.UseExternalProgramForNextPlayback(new(PlaybackPlayerKind.Mbmplay, executable, arguments));
            var settingsOpened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var view = new PlaybackPanelView(_ => throw new AssertFailedException("mBMplayは遅延判定を使いません。"))
            {
                DataContext = panel,
                SettingsCommand = new ViewModelCommand(() => settingsOpened.TrySetResult())
            };
            var window = new Window { Content = view, Width = 640, Height = 360, ShowInTaskbar = false };
            Dispatcher priorDispatcher = Livet.DispatcherHelper.UIDispatcher;
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                var popup = (Popup)view.FindName("playerSettingsPopup");
                var menuButton = (Button)view.FindName("playerSettingsButton");
                scope.TrackPopup(popup);
                menuButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, menuButton));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(popup.IsOpen);
                AssertAvailableAudioControls(view, master: false, internalControls: false);
                menuButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, menuButton));
                TestUiDispatcherHost.ProcessQueuedPresentation();

                var play = (Button)view.FindName("buttonBMSPlayerControlsPlayAndPauseButton");
                var previous = (Button)view.FindName("buttonBMSPlayerControlsPreviousButton");
                var stop = (Button)view.FindName("buttonBMSPlayerControlsPlayStopButton");
                var surface = (Button)view.FindName("buttonBMSPlayerControlsRotatePanelState");
                var compact = (Button)view.FindName("buttonBMSPlayerControlsRotatePanelState2");
                Button openSettings = ((StackPanel)compact.Parent).Children.OfType<Button>()
                    .Single(button => AutomationProperties.GetAutomationId(button) == "OpenSettings");
                Assert.IsFalse(surface.IsEnabled);
                Assert.IsTrue(compact.IsEnabled);
                Assert.AreEqual(PlayerPanelState.TITLE_LARGE, settings.PlayerPanelState);
                surface.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, surface));
                Assert.AreEqual(PlayerPanelState.TITLE_LARGE, settings.PlayerPanelState);
                Assert.AreEqual(PlayerPanelExpandedView.BMS_PLAYER, settings.PlayerPanelExpandedView);
                compact.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, compact));
                Assert.AreEqual(PlayerPanelState.TITLE_SMALL, settings.PlayerPanelState, "大小切替は開閉だけを変えます。");
                Assert.AreEqual(PlayerPanelExpandedView.BMS_PLAYER, settings.PlayerPanelExpandedView, "拡大時の表示は変えません。");
                Assert.IsTrue(previous.IsEnabled);
                Assert.IsTrue(stop.IsEnabled);
                previous.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
                TestUiDispatcherHost.AwaitTaskOnDispatcher(starter.WaitForStartAsync(), "mBMplay previous");
                Assert.AreEqual(0, rows.SelectedIndex);
                CollectionAssert.AreEqual(new[] { "--play", first }, starter.Starts.Single().ArgumentList.ToArray());

                view.HandlePreviousButtonClick(2);
                rows.SelectedIndex = -1;
                stop.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
                TestUiDispatcherHost.AwaitTaskOnDispatcher(starter.WaitForStartAsync(), "mBMplay stop");
                Assert.AreEqual(2, starter.Starts.Length);
                Assert.AreEqual(executable, starter.Starts[1].FileName);
                CollectionAssert.AreEqual(new[] { "-t" }, starter.Starts[1].ArgumentList.ToArray());
                Assert.IsNull(panel.NowPlayingChart);

                rows.SelectedIndex = 0;
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestNextPlayback(), "mBMplay next");
                Assert.AreEqual(1, rows.SelectedIndex);
                CollectionAssert.AreEqual(new[] { "--play", current }, starter.Starts[2].ArgumentList.ToArray());

                panel.UseExternalProgramForNextPlayback(new(PlaybackPlayerKind.Custom, executable, arguments));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(Visibility.Collapsed, stop.Visibility);
                Assert.IsTrue(play.IsVisible && play.IsEnabled);
                Assert.IsFalse(surface.IsEnabled);
                Assert.IsTrue(compact.IsEnabled);
                Assert.AreEqual(PlayerPanelState.TITLE_SMALL, settings.PlayerPanelState);
                compact.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, compact));
                Assert.AreEqual(PlayerPanelState.TITLE_LARGE, settings.PlayerPanelState);
                Assert.AreEqual(PlayerPanelExpandedView.BMS_PLAYER, settings.PlayerPanelExpandedView);
                ((IInvokeProvider)new ButtonAutomationPeer(openSettings).GetPattern(PatternInterface.Invoke)).Invoke();
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(settingsOpened.Task, "external playback general settings");
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "custom playback");
                CollectionAssert.AreEqual(new[] { "--play", current }, starter.Starts[3].ArgumentList.ToArray());
                Assert.IsNull(panel.NowPlayingChart);
            }
            finally
            {
                try
                {
                    panel.BeginShutdown();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.CloseForShutdown(), "external playback panel shutdown");
                }
                finally
                {
                    try { view.DisposePlayerHost(); }
                    finally
                    {
                        try
                        {
                            window.Content = null;
                            window.Close();
                        }
                        finally { Livet.DispatcherHelper.UIDispatcher = priorDispatcher; }
                    }
                }
            }
        });
    }

    private static void AssertAvailableAudioControls(PlaybackPanelView view, bool master, bool internalControls)
    {
        var volume = (Slider)view.FindName("playerVolumeSlider");
        Assert.AreEqual(master, volume.IsVisible && volume.IsEnabled);
        foreach (string name in new[] { "playerKeyVolumeSlider", "playerBgmVolumeSlider", "playerPlaybackSpeedSlider", "playerPlaybackPitchSlider", "playerLinkSpeedAndPitchCheckBox" })
        {
            var control = (Control)view.FindName(name);
            Assert.AreEqual(internalControls, control.IsVisible && control.IsEnabled, name);
        }
    }

    /// <summary>公開の既定構成で500msの実Dispatcherタイマーから再開コマンドへ接続することを確認します。</summary>
    /// <remarks>実Loadedと既定時計の接続だけを担い、取消しは明示配送、クリック判定はCoreのジェスチャーテストへ分担します。</remarks>
    [TestMethod]
    [DoNotParallelize]
    public void PlaybackPanelView_DefaultPreviousButtonTimerRestartsPlayback()
    {
        TestUiDispatcherHost.RunWindowTest(windowTest =>
        {
            var player = new FakeBmsPlayer();
            PlaybackPanelViewModel panel = CreatePanel(testSettings, player);
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window
            {
                Width = 640d,
                Height = 360d,
                Content = view,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None
            };
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            try
            {
                // 終了受付のコマンド通知も、このケースが所有するUI Dispatcherへ配送します。
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                windowTest.ShowAndWaitForContentRendered(window);
                Assert.IsTrue(view.IsLoaded);
                Task restartObserved = player.WaitForCommandAsync("Restart");
                view.HandlePreviousButtonClick(1);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(
                    restartObserved, "PlaybackPanelView_DefaultPreviousButtonTimerRestartsPlayback.restart");
                Assert.AreEqual(1, player.Commands.Count(command => command == "Restart"));
            }
            finally
            {
                try
                {
                    window.Content = null;
                    view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                    panel.BeginShutdown();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.CloseForShutdown(), "previous-button-default-shutdown");
                }
                finally
                {
                    try { view.DisposePlayerHost(); }
                    finally
                    {
                        try { window.Close(); }
                        finally { Livet.DispatcherHelper.UIDispatcher = previousDispatcher; }
                    }
                }
            }
        });
    }

    private static void AssertPreviousButtonTimerCancelled(ManualPreviousButtonTimer timer, int previousStopCount)
    {
        Assert.AreEqual(previousStopCount + 1, timer.StopCount, "Viewが保留中の時計を停止します。");
        Assert.IsFalse(timer.IsRunning);
        Assert.AreEqual(0, timer.SubscriberCount, "停止とは別にViewがTick購読を解除します。");
        int attempts = timer.DeliveryAttemptCount;
        int deliveries = timer.DeliveryCount;
        timer.DeliverTick();
        Assert.AreEqual(attempts + 1, timer.DeliveryAttemptCount);
        Assert.AreEqual(deliveries, timer.DeliveryCount, "旧時計から明示配送してもViewは受信しません。");
    }

    /// <summary>停止と購読解除を独立して観測し、停止後も旧通知の配送を試せる前曲ボタン専用時計。</summary>
    private sealed class ManualPreviousButtonTimer : PlaybackPanelView.IPreviousButtonTimer
    {
        public event EventHandler? Tick;
        internal int StartCount { get; private set; }
        internal int StopCount { get; private set; }
        internal int DeliveryAttemptCount { get; private set; }
        internal int DeliveryCount { get; private set; }
        internal bool IsRunning { get; private set; }
        internal int SubscriberCount => Tick?.GetInvocationList().Length ?? 0;

        public void Start()
        {
            StartCount++;
            IsRunning = true;
        }

        public void Stop()
        {
            StopCount++;
            IsRunning = false;
        }

        internal void DeliverTick()
        {
            DeliveryAttemptCount++;
            // Stopは購読を消さず、配送も抑えません。解除漏れを停止状態で隠さないためです。
            foreach (EventHandler handler in Tick?.GetInvocationList() ?? [])
            {
                DeliveryCount++;
                handler(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>Pause中・演奏完了後にも管理入力の解除は停止へ収束し、停止待ち中の試聴を予約せず、次の明示要求だけを開始します。</summary>
    /// <remarks>実panelと共通受付・目録store・SQLite/FSを接続します。playerのclose待機は状態・受付の保証で、実decode終端はAudioContractsTestsが担当します。</remarks>
    [TestMethod]
    // 独立Lを持つfixtureが同一processの共通session markerを初期公開するため、準備から開始Task終端・固有root回収まで非並列で所有します。本番の同一Lによる直列化と、case内のBusy・非予約・次明示要求の判定は維持します。
    [DoNotParallelize]
    [DataRow(false)] // Pauseした現在曲と、異なる管理入力の先読み候補。
    [DataRow(true)] // 完了して現在曲が外れた後でも管理入力を回収。
    public async Task PendingRemoval_ConvergesPausedOrCompletedPlaybackAndRejectsNewStart(bool completed)
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool workspaceDisposed = false;
        void DisposeWorkspace()
        {
            if (workspaceDisposed) { return; }
            workspaceDisposed = true;
            workspace.Dispose();
        }
        try
        {
            var databaseScope = new ApplicationDatabaseScope();
            string root = workspace.RootDirectory;
            string managed = TempDirectoryPublisher.Get("pending-panel");
            Directory.CreateDirectory(root);
            string current = Path.Combine(root, "current.bms");
            string pendingPath = Path.Combine(managed, "pending.bms");
            File.WriteAllText(current, "#TITLE current");
            File.WriteAllText(pendingPath, "#TITLE pending");
            string db = Path.Combine(root, "song.db");
            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), db).EnsureAppOwnedSchema();
            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), db).EnsureLibraryStartupSchema();
            var library = new TestBmsLibrary(databaseScope, db, null, null, new ResilientFileMutationService(),
                new FileDbReportRecordingDialogs(), new TestUiScheduler(() => null));
            library.ChartPackagesPending = new ObservableCollection<ChartPackage>([new ChartPackage { path = managed }]);
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var player = new PreloadBmsPlayer { Completion = completion.Task };
            var rows = new MainChartListViewModel { Rows = new List<object> { ChartTestValues.Empty() with { Path = current }, ChartTestValues.Empty() with { Path = pendingPath } } };
            var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(), new MainChartListPlaybackQueue(rows),
                new InMemoryPlaybackSettingsStore { SinglePlay = true }, new FakePlaybackDialogService(), failure => Assert.Fail(failure.ToString()), library.OperationAdmission, temporaryPreviewHold: PlaybackPanelTestSupport.ShortTemporaryPreviewHold);
            var owner = new PackageCatalogWorkflowOwner(() => library, library.OperationAdmission, new ChartMutationActivityOwner(),
                new FileDbReportRecordingDialogs(), panel, mutation => Task.Run(mutation));
            Task<PackageCatalogMutationResult>? removal = null;
            try
            {
                await panel.StartAtIndex(0);
                if (completed)
                {
                    completion.SetResult();
                    await panel.Next(player);
                    Assert.IsNull(panel.NowPlayingChart);
                }
                else
                {
                    panel.TogglePause();
                    Assert.IsTrue(panel.IsPaused);
                }
                player.CloseCompletion = () => { entered.TrySetResult(); return cleanup.Task; };
                int preparations = player.Preloads.Count;
                removal = owner.ClearAllAsync(PackageCatalogSection.Pending);
                await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, removal, "pending-panel-stop");
                Assert.IsTrue(File.Exists(pendingPath));
                Assert.IsTrue(library.OperationAdmission.IsActive);
                await panel.StartAtIndex(0);
                Assert.AreEqual(1, player.Starts.Count);
                cleanup.SetResult();
                Assert.IsTrue((await removal).Succeeded);
                Assert.IsFalse(Directory.Exists(managed));
                Assert.IsNull(panel.NowPlayingChart);
                Assert.IsFalse(panel.IsPlaying);
                Assert.IsFalse(panel.IsPaused);
                Assert.IsTrue(panel.IsStoppedOrPaused);
                Assert.AreEqual(0, panel.PlaybackStatusValue & (int)ChartFileStatus.PLAYALL);
                Assert.AreEqual(preparations, player.Preloads.Count, "停止後に先読みを再登録しません。");
                Assert.AreEqual(1, player.Starts.Count, "停止後に自動再開しません。");
                Assert.IsFalse(library.OperationAdmission.IsActive);
                player.CloseCompletion = null;
                await panel.StartAtIndex(0);
                Assert.AreEqual(2, player.Starts.Count);
            }
            finally
            {
                cleanup.TrySetResult();
                if (removal != null) { await removal; }
                player.CloseCompletion = null;
                completion.TrySetResult();
                await panel.CloseForShutdown();
                await completion.Task;
                library.RequestShutdown("pending-panel-test");
                TempDirectoryPublisher.TryDeleteManagedPath(managed);
                DisposeWorkspace();
            }
        }
        finally { DisposeWorkspace(); }
    }
}
