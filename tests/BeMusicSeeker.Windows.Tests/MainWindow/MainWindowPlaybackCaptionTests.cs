using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using BeMusicSeeker.Views.Dialogs;
using Ribbit.BMS;
using Ribbit.Windows;

namespace BeMusicSeeker.Tests;

[TestClass]
[TestCategory("Windows.Shell")]
[DoNotParallelize]
public sealed class MainWindowPlaybackCaptionTests
{
    private const int ExtendedWindowStyle = -20; // GWL_EXSTYLE
    private const uint Topmost = 0x00000008; // WS_EX_TOPMOST
    private const uint PreviousWindow = 3; // GW_HWNDPREV

    /// <summary>150%では1 DIP枠を各辺で2物理ピクセル除き、負の座標と異なる軸倍率でも枠幅が変わらないことを確認します。</summary>
    [TestMethod]
    public void FrameInnerScreenBounds_RoundsThicknessBeforeApplyingItToPhysicalEdges()
    {
        Assert.AreEqual(new Rect(new Point(2, 703), new Point(1498, 749)),
            WindowChromeFrameBounds.CalculateInnerScreenBounds(new Point(0, 701), new Point(1500, 751), new Thickness(1), new DpiScale(1.5, 1.5)));
        Assert.AreEqual(new Rect(new Point(-1498, -250), new Point(-502, -202)),
            WindowChromeFrameBounds.CalculateInnerScreenBounds(new Point(-1500, -251), new Point(-500, -201), new Thickness(1), new DpiScale(1.5, 1.25)));
    }

    /// <summary>実DXGI子ウィンドウが譜面を提示する間の透明なキャプション、入力と配置、再生設定ポップアップや別窓との共存、画面内の重畳時の退避を確認します。閉じる操作はUIの応答を保ったまま描画の終了を待ち、両方のHWNDを回収します。</summary>
    /// <remarks>実ボタンのUIAとownerのWM_NCHITTESTを使い、OSカーソル・フォーカス・DWMの最終合成には依存しません。</remarks>
    [TestMethod]
    public void LargePlayback_ProjectsCaptionAndRetainsOwnerInputAndLayout()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "caption.bms", 120, 4);
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Settings settings = TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.PlayerPanelState = PlayerPanelState.TITLE_LARGE;
                values.PlayerPanelExpandedView = PlayerPanelExpandedView.SOUND_ONLY;
                values.UsePlayerBMIIDXView = false;
                values.UsePlayeruBMplay = false;
                values.UsePlayerLR2body = false;
                values.SinglePlayMode = true;
                values.StartupSelectInstallPending = false;
            });
            var lifetime = new MainWindowPresentationTestHarness.PresentationApplicationLifetime();
            var dialogs = new UiDialogCoordinator(new UiDialogOwnerResolver(), window =>
            {
                scope.PrepareForOwnedPresentation(window);
                return UiDialogOwnerResolver.PushActiveModal(window);
            });
            MainWindowViewModel viewModel = new ApplicationComposition(
                settingsEditSession: new NoOpSettingsEditSession(settings),
                runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(),
                uiScheduler: new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                applicationLifetime: lifetime,
                cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                dialogService: dialogs).CreateMainWindowViewModelForTest();
            var ownership = new MainWindowTestLifetime(viewModel, lifetime.ShutdownRequested.Task);
            nint closedProjection = 0;
            nint closedViewer = 0;
            // Popup が遅延生成するコマンドの終了通知まで、製品と同じ Livet の Dispatcher を使います。
            Dispatcher? previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
            try { ownership.Run(ExerciseMainWindow); }
            finally { Livet.DispatcherHelper.UIDispatcher = previousDispatcher; }

            // テスト基盤が残留 HWND を強制回収する前に、実 Closed による破棄を確認します。
            Assert.AreNotEqual(0, closedProjection);
            Assert.IsFalse(ExternalPlayerHostObservation.IsWindow(closedProjection));
            Assert.AreNotEqual(0, closedViewer);
            Assert.IsFalse(ExternalPlayerHostObservation.IsWindow(closedViewer));

            void ExerciseMainWindow()
            {
                MainWindowPresentationTestHarness.PrepareConstructorOnlyShell(viewModel);
                viewModel.StartupUpdateWorkflow.NotifyClosing();
                viewModel.ProgressHub.StartupProgress.SetStartupUiInteractionBlocked(false);
                SettingsWindow? activeSettings = null;
                MainWindow owner = ownership.CreateWindow(() => new MainWindow(
                    viewModel, window => activeSettings = window));
                ChartFile chart = ChartTestValues.Empty() with { Path = path, Md5 = new string('a', 32), RawTitle = "大型譜面" };
                var entry = new BMSTableEntry { parent = new BMSTable() };
                PlaylistDetailRow row = viewModel.MainChartList.RowProjection.CreatePlaylistDetailSourceRow(
                    null, entry, chart, null, null, null).CreateViewRow();
                viewModel.MainChartList.Rows = new List<object> { row };
                viewModel.MainChartList.SelectedIndex = 0;

                (InternalBMSAutoPlayerSoundOnly? player, PlaybackPracticeTestSupport.SeekClockPlayer _) = PlaybackPracticeTestSupport.CreateSeekPlayer(path);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(viewModel.PlaybackPanel.ReplacePlayerAsync(player), "caption-attach-internal-player");
                MainWindowViewHostTests.ShowMainWindow(scope, owner);
                owner.Width = 1000;
                owner.Height = 720;
                owner.UpdateLayout();
                nint ownerHandle = new WindowInteropHelper(owner).Handle;
                var panel = (PlaybackPanelView)owner.FindName("playbackPanelView");
                var original = (StackPanel)owner.FindName("windowCaptionPanel");
                var presenter = (FrameworkElement)owner.FindName("windowCaptionPresenter");
                var frame = (Border)owner.FindName("windowChromeFrame");
                var chartHost = (Grid)panel.FindName("gridInternalPlayerHost");
                var controls = (FrameworkElement)panel.FindName("gridBMSPlayerControls");
                var toolbar = (FrameworkElement)owner.FindName("mainTableToolbar");
                var table = (FrameworkElement)owner.FindName("customTableView");
                var surface = (Button)panel.FindName("buttonBMSPlayerControlsRotatePanelState");
                var language = (FrameworkElement)owner.FindName("initialSetupLanguageDialog");
                const double chartHeight = 310;
                viewModel.PlaybackPanel.CommitViewerPreferences(viewModel.PlaybackPanel.ViewerPreferences with
                {
                    SeekDisplay = PlaybackViewerSeekDisplay.Standard,
                    ShowBga = true,
                    Chart = viewModel.PlaybackPanel.ViewerPreferences.Chart with { ViewHeight = chartHeight }
                });

                Assert.AreEqual(0, GetProjectedWindows(ownerHandle).Count);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.RequestPlaybackFromTable(0, row), "caption-ready-internal-player");
                Assert.IsTrue(viewModel.PlaybackPanel.HasNowPlayingChart);
                Assert.IsTrue(viewModel.PlaybackPanel.SupportsAbsoluteSeek);

                // 再生要求の終端と、譜面を受け取った画面が面切替を有効にする通知は別に届きます。
                if (!surface.IsEnabled)
                {
                    var surfaceEnabled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    void OnSurfaceEnabled(object sender, DependencyPropertyChangedEventArgs args)
                    {
                        if (args.NewValue is true) { surfaceEnabled.TrySetResult(); }
                    }

                    surface.IsEnabledChanged += OnSurfaceEnabled;
                    try { TestUiDispatcherHost.AwaitPresentationOnDispatcher(surfaceEnabled.Task, "caption-surface-enabled"); }
                    finally { surface.IsEnabledChanged -= OnSurfaceEnabled; }
                }
                Assert.IsTrue(surface.IsVisible);
                var otherWindow = new Window { Owner = owner, Width = 200, Height = 100, Content = new Border() };
                scope.ShowAndWaitForContentRendered(otherWindow);
                nint otherHandle = new WindowInteropHelper(otherWindow).Handle;
                Assert.AreEqual(0u, Win32API.GetWindowLong(otherHandle, ExtendedWindowStyle) & Topmost);
                Win32API.SetWindowPosFlags preservePlacement = Win32API.SetWindowPosFlags.IgnoreMove | Win32API.SetWindowPosFlags.IgnoreResize
                    | Win32API.SetWindowPosFlags.DoNotActivate | Win32API.SetWindowPosFlags.DoNotChangeOwnerZOrder;
                Assert.IsTrue(Win32API.SetWindowPos(ownerHandle, otherHandle, 0, 0, 0, 0, preservePlacement));
                Assert.AreEqual(otherHandle, GetWindow(ownerHandle, PreviousWindow), "大型面に切り替える前から別の窓が手前にあります。");

                InvokeButton(surface);
                nint projection = AssertProjection(ownerHandle, presenter, original, frame);
                Assert.AreEqual(projection, GetWindow(ownerHandle, PreviousWindow), "投影をメイン画面の直上に表示します。");
                Assert.AreEqual(otherHandle, GetWindow(projection, PreviousWindow), "投影が既に手前にある別の窓を覆いません。");
                otherWindow.Close();
                nint viewer = AwaitProjectedChart(owner, panel, projection);
                AssertProjectionAlpha(projection, original);
                AssertLayout();
                AssertPlaybackSettingsPopup(scope, panel, viewModel.PlaybackPanel, ownerHandle, projection);
                Assert.AreEqual(projection, AssertProjection(ownerHandle, presenter, original, frame));
                AssertHits(ownerHandle, viewer, original);

                Rect previous = ExternalPlayerHostObservation.GetRectangle(projection);
                owner.Left += 32;
                owner.Top += 21;
                owner.Width += 83;
                owner.Height += 31;
                Assert.AreEqual(projection, AssertProjection(ownerHandle, presenter, original, frame));
                Assert.AreNotEqual(previous.TopLeft, ExternalPlayerHostObservation.GetRectangle(projection).TopLeft);
                AssertLayout();

                InvokeButton(GetCaptionButton("1"));
                Assert.AreEqual(WindowState.Maximized, owner.WindowState);
                Assert.AreEqual(projection, AssertProjection(ownerHandle, presenter, original, frame));
                AssertLayout();
                InvokeButton(GetCaptionButton("2"));
                Assert.AreEqual(WindowState.Normal, owner.WindowState);
                Assert.AreEqual(projection, AssertProjection(ownerHandle, presenter, original, frame));

                InvokeButton(GetCaptionButton("0"));
                Assert.AreEqual(WindowState.Minimized, owner.WindowState);
                AssertRemoved(projection);
                owner.WindowState = WindowState.Normal;
                projection = AssertProjection(ownerHandle, presenter, original, frame);

                InvokeButton(surface);
                Assert.IsFalse(chartHost.IsVisible);
                AssertRemoved(projection);
                InvokeButton(surface);
                projection = AssertProjection(ownerHandle, presenter, original, frame);
                AssertLayout();

                owner.ShowOverlayDialog(language);
                Assert.AreEqual(Visibility.Visible, panel.OverlayVisibility);
                AssertRemoved(projection);
                Assert.IsFalse(IsWindowVisible(viewer));
                owner.HideOverlayDialog(language);
                projection = AssertProjection(ownerHandle, presenter, original, frame);
                viewer = AwaitProjectedChart(owner, panel, projection);

                // 独立した設定窓の背後では、操作不能なまま譜面と投影を維持します。
                Exception? modalFailure = null;
                bool observedModal = false;
                owner.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    try
                    {
                        Assert.IsNotNull(activeSettings);
                        Assert.IsTrue(activeSettings.IsVisible);
                        Assert.AreSame(owner, activeSettings.Owner);
                        Assert.IsFalse(IsWindowEnabled(ownerHandle));
                        Assert.AreEqual(Visibility.Visible, panel.ModalWindowVisibility);
                        Assert.AreNotEqual(Visibility.Visible, panel.OverlayVisibility);
                        Assert.IsTrue(IsWindowVisible(viewer), "設定の背後でも譜面を退避しません。");
                        Assert.AreEqual(viewer, AwaitProjectedChart(owner, panel, projection));
                        Assert.AreEqual(projection, AssertProjection(ownerHandle, presenter, original, frame));
                        Assert.IsTrue(IsAbove(new WindowInteropHelper(activeSettings).Handle, projection));
                        Assert.IsTrue(IsAbove(projection, ownerHandle));
                        observedModal = true;
                    }
                    catch (Exception exception) { modalFailure = exception; }
                    finally { activeSettings?.CloseFromPresentation(); }
                }));
                viewModel.SettingDialog.OpenCommand.Execute();
                if (modalFailure != null) { throw new AssertFailedException($"設定表示中の譜面・投影の確認に失敗しました。{modalFailure.Message}", modalFailure); }
                Assert.IsTrue(observedModal);
                Assert.IsTrue(IsWindowEnabled(ownerHandle));
                Assert.AreEqual(Visibility.Collapsed, panel.ModalWindowVisibility);
                Assert.AreEqual(projection, AssertProjection(ownerHandle, presenter, original, frame));

                owner.Hide();
                AssertRemoved(projection);
                owner.Show();
                closedProjection = AssertProjection(ownerHandle, presenter, original, frame);
                closedViewer = CloseDuringPresentation(owner, panel, GetCaptionButton("r"), lifetime.ShutdownRequested.Task);

                Button GetCaptionButton(string role) => original.Children.OfType<Button>()
                    .Single(button => button.IsVisible && Equals(button.Content, role));

                void AssertRemoved(nint handle)
                {
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.IsFalse(ExternalPlayerHostObservation.IsWindow(handle));
                    Assert.AreEqual(0, GetProjectedWindows(ownerHandle).Count);
                    Assert.AreEqual(1d, presenter.Opacity);
                }

                void AssertLayout()
                {
                    double Top(FrameworkElement element) => element.TranslatePoint(new Point(), owner).Y;
                    Assert.AreEqual(Top(frame), Top(chartHost), 1d, "譜面は枠の上辺から始まります。");
                    const double controlsHeight = 30;
                    const double reservedLibraryHeight = 160;
                    double expectedChartHeight = Math.Min(chartHeight, Math.Max(80d, panel.ViewerAvailableHeight - reservedLibraryHeight - controlsHeight));
                    Assert.AreEqual(expectedChartHeight, chartHost.ActualHeight, 1d);
                    Assert.AreEqual(Top(chartHost) + expectedChartHeight, Top(controls), 1d);
                    Assert.AreEqual(expectedChartHeight + controlsHeight, panel.ActualHeight, 1d);
                    Assert.AreEqual(Top(panel) + panel.ActualHeight, Top(toolbar), 1d);
                    Assert.AreEqual(Top(toolbar) + toolbar.ActualHeight, Top(table), 1d);
                }
            }
        });
    }

    private static void InvokeButton(Button button)
    {
        var clicked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        RoutedEventHandler onClick = (_, _) => clicked.TrySetResult();
        button.Click += onClick;
        try
        {
            AutomationPeer? peer = UIElementAutomationPeer.CreatePeerForElement(button);
            Assert.IsNotNull(peer);
            var invoke = peer.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
            Assert.IsNotNull(invoke);
            invoke.Invoke();
            TestUiDispatcherHost.AwaitPresentationOnDispatcher(clicked.Task, "caption-button-" + button.Content);
            TestUiDispatcherHost.ProcessQueuedPresentation();
        }
        finally { button.Click -= onClick; }
    }

    private static void AssertPlaybackSettingsPopup(
        TestWindowPresentationScope scope, PlaybackPanelView panel, PlaybackPanelViewModel playback,
        nint ownerHandle, nint projection)
    {
        var button = (Button)panel.FindName("playerSettingsButton");
        var popup = (Popup)panel.FindName("playerSettingsPopup");
        scope.TrackPopup(popup);
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler onOpened = (_, _) => opened.TrySetResult();
        EventHandler onClosed = (_, _) => closed.TrySetResult();
        popup.Opened += onOpened;
        popup.Closed += onClosed;
        try
        {
            InvokeButton(button);
            TestUiDispatcherHost.AwaitPresentationOnDispatcher(opened.Task, "caption-player-settings-opened");
            Assert.IsTrue(popup.IsOpen);
            Assert.IsNotNull(popup.Child);
            nint popupHandle = TestWindowPresentationScope.GetNativeHandle(popup.Child);
            Assert.AreNotEqual(0, popupHandle);
            Assert.AreNotEqual(ownerHandle, popupHandle);
            Assert.AreNotEqual(projection, popupHandle);
            Assert.IsTrue(IsWindowVisible(popupHandle));
            Assert.IsTrue(IsWindowVisible(projection));

            // 矩形を重ねず、実 HWND の最前面属性で両ウィンドウの前後を確認します。
            Assert.AreEqual(Topmost, Win32API.GetWindowLong(popupHandle, ExtendedWindowStyle) & Topmost);
            Assert.AreEqual(0u, Win32API.GetWindowLong(projection, ExtendedWindowStyle) & Topmost);

            var editor = (PlaybackChartViewerSettingsEditor)panel.FindName("viewerSettingsEditor");
            var showBga = (CheckBox)editor.FindName("viewerShowBga");
            Assert.AreEqual(popupHandle, TestWindowPresentationScope.GetNativeHandle(showBga));
            Assert.IsTrue(showBga.IsVisible);
            var toggle = (IToggleProvider)new CheckBoxAutomationPeer(showBga);
            Assert.AreEqual(ToggleState.On, toggle.ToggleState);
            toggle.Toggle();
            Assert.AreEqual(ToggleState.Off, toggle.ToggleState);
            Assert.IsFalse(playback.ViewerPreferences.ShowBga);
            Assert.IsTrue(popup.IsOpen);

            InvokeButton(button);
            TestUiDispatcherHost.AwaitPresentationOnDispatcher(closed.Task, "caption-player-settings-closed");
            Assert.IsFalse(TestWindowPresentationScope.NativeWindowExists(popupHandle));
        }
        finally
        {
            popup.Opened -= onOpened;
            popup.Closed -= onClosed;
            popup.IsOpen = false;
        }
    }

    private static nint AssertProjection(nint owner, FrameworkElement presenter, StackPanel original, Border frame)
    {
        presenter.UpdateLayout();
        TestUiDispatcherHost.ProcessQueuedPresentation();
        List<nint> windows = GetProjectedWindows(owner);
        Assert.AreEqual(1, windows.Count, $"所有 HWND が1個必要です。キャプション親の表示={presenter.IsVisible}、読込み={presenter.IsLoaded}、不透明度={presenter.Opacity}。");
        nint projection = windows[0];
        Assert.AreEqual(owner, GetWindow(projection, 4)); // GW_OWNER
        uint extendedStyle = Win32API.GetWindowLong(projection, ExtendedWindowStyle);
        const uint required = 0x080800A0; // WS_EX_NOACTIVATE | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT
        Assert.AreEqual(required, extendedStyle & required);
        Assert.AreEqual(0u, extendedStyle & Topmost);
        Assert.IsTrue(IsWindowVisible(projection));
        Assert.AreEqual(0d, presenter.Opacity);

        Rect actual = ExternalPlayerHostObservation.GetRectangle(projection);
        Point origin = original.PointToScreen(new Point());
        Point end = original.PointToScreen(new Point(original.ActualWidth, original.ActualHeight));
        DpiScale dpi = VisualTreeHelper.GetDpi(frame);
        Assert.AreEqual(origin.X, actual.Left);
        Assert.AreEqual(end.Y, actual.Bottom);
        Assert.AreEqual(Math.Round(frame.BorderThickness.Top * dpi.DpiScaleY), actual.Top - origin.Y);
        Assert.AreEqual(Math.Round(frame.BorderThickness.Right * dpi.DpiScaleX), end.X - actual.Right);
        return projection;
    }

    private static void AssertProjectionAlpha(nint projection, StackPanel original)
    {
        foreach (Button button in original.Children.OfType<Button>().Where(button => button.IsVisible))
        {
            button.ApplyTemplate();
            var border = (Border)button.Template.FindName("border", button);
            Assert.AreEqual(Colors.Transparent, ((SolidColorBrush)border.Background).Color);
        }

        var source = HwndSource.FromHwnd(projection);
        Assert.IsNotNull(source);
        var root = source.RootVisual as FrameworkElement;
        Assert.IsNotNull(root);
        root.UpdateLayout();
        DpiScale dpi = VisualTreeHelper.GetDpi(root);
        Rect rect = ExternalPlayerHostObservation.GetRectangle(projection);
        int width = (int)rect.Width;
        int height = (int)rect.Height;
        var bitmap = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(root);
        byte[] pixels = new byte[width * height * 4];
        bitmap.CopyPixels(pixels, width * 4, 0);

        foreach (Button button in original.Children.OfType<Button>().Where(button => button.IsVisible))
        {
            Point buttonOrigin = button.PointToScreen(new Point());
            Point buttonEnd = button.PointToScreen(new Point(button.ActualWidth, button.ActualHeight));
            int start = Math.Max(0, (int)Math.Round(buttonOrigin.X - rect.X));
            int end = Math.Min(width, (int)Math.Round(buttonEnd.X - rect.X));
            byte maxAlpha = 0;
            bool hasTransparentPixel = false;
            for (int y = 0; y < height; y++)
            {
                for (int x = start; x < end; x++)
                {
                    byte alpha = pixels[(y * width + x) * 4 + 3];
                    maxAlpha = Math.Max(maxAlpha, alpha);
                    hasTransparentPixel |= alpha == 0;
                }
            }
            Assert.AreEqual(byte.MaxValue, maxAlpha, $"ボタン {button.Content} のグリフが投影されます。");
            Assert.IsTrue(hasTransparentPixel, $"ボタン {button.Content} の背景は透過します。");
        }
    }

    private static nint AwaitProjectedChart(Window owner, PlaybackPanelView panel, nint projection)
    {
        var presented = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnPresented(PlaybackViewerScene scene, PlaybackClockFrame clock, PlaybackViewerFrameTiming timing)
        {
            if (scene.Data is not null) { presented.TrySetResult(); }
        }

        panel.ViewerFramePresented += OnPresented;
        try { TestUiDispatcherHost.AwaitPresentationOnDispatcher(presented.Task, "caption-chart-present"); }
        finally { panel.ViewerFramePresented -= OnPresented; }

        nint viewer = ((HwndHost)panel.FindName("viewerHwndHost")).Handle;
        ExternalPlayerHostObservation.AssertOwnedChild(viewer, owner);
        Assert.IsTrue(IsWindowVisible(viewer));
        Assert.IsTrue(IsWindowVisible(projection));
        Assert.IsTrue(ExternalPlayerHostObservation.GetRectangle(viewer).Contains(ExternalPlayerHostObservation.GetRectangle(projection)),
            "投影の背後を実際に譜面を提示した子ウィンドウが覆います。");
        return viewer;
    }

    private static void AssertHits(nint owner, nint viewer, StackPanel original)
    {
        const int htClient = 1;
        const int htCaption = 2;
        const int htRight = 11;
        const int htTop = 12;
        const int htTopRight = 14;
        double edge = original.ActualWidth;
        Assert.AreEqual(htTop, Hit(10, 2));
        Assert.AreEqual(htRight, Hit(edge - 2, 10));
        Assert.AreEqual(htTopRight, Hit(edge - 2, 2));
        Assert.AreEqual(htClient, Hit(2, 10), "透明なボタン余白も元ボタンの入力です。");
        Assert.AreEqual(htClient, Hit(edge - 6, 10));
        Assert.AreEqual(htCaption, Hit(-10, 10));

        int Hit(double x, double y)
        {
            Point point = original.PointToScreen(new Point(x, y));
            int packed = ((ushort)(short)Math.Round(point.Y) << 16) | (ushort)(short)Math.Round(point.X);
            Assert.IsTrue(ExternalPlayerHostObservation.GetRectangle(viewer).Contains(point));
            Assert.AreEqual(-1, (int)SendMessage(viewer, 0x0084, 0, packed), "描画子は同じ座標の入力を親へ通します。");
            return (int)SendMessage(owner, 0x0084, 0, packed); // WM_NCHITTEST
        }
    }

    private static nint CloseDuringPresentation(MainWindow owner, PlaybackPanelView panel, Button close, Task shutdownRequested)
    {
        var host = (HwndHost)panel.FindName("viewerHwndHost");
        nint viewer = host.Handle;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hidden = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void HoldPresentedFrame(PlaybackViewerScene scene, PlaybackClockFrame clock, PlaybackViewerFrameTiming timing)
        {
            if (scene.Data is not null && entered.TrySetResult())
            {
                // UIが誤って描画スレッドを同期的に待っても、テストが自力で解放して失敗を通知できます。
                released.TrySetResult(release.Task.Wait(TimeSpan.FromSeconds(30)));
                // 描画スレッドが失敗で終わっても、終了処理は回収の終端を待ったうえで先へ進みます。
                throw new InvalidOperationException("caption-presenter-terminal-failure");
            }
        }
        void ObserveVisibility(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is false) { hidden.TrySetResult(); }
        }

        panel.ViewerFramePresented += HoldPresentedFrame;
        host.IsVisibleChanged += ObserveVisibility;
        try
        {
            TestUiDispatcherHost.AwaitPresentationOnDispatcher(entered.Task, "caption-hold-frame");
            InvokeButton(close);
            TestUiDispatcherHost.AwaitPresentationOnDispatcher(
                TestUiDispatcherHost.AwaitNotificationAsync(hidden.Task, owner.CloseCompletion, "caption-hide-viewer"), "caption-hide-viewer");
            TestUiDispatcherHost.ProcessQueuedPresentation();
            Assert.IsTrue(ExternalPlayerHostObservation.IsWindow(viewer));
            Assert.IsTrue(panel.CaptureViewerFrameAsync().IsFaulted, "終了待ちに入った再生面は新規採取を受け付けません。");
            Assert.IsFalse(shutdownRequested.IsCompleted);
            Assert.IsFalse(owner.CloseCompletion.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
            host.IsVisibleChanged -= ObserveVisibility;
            panel.ViewerFramePresented -= HoldPresentedFrame;
        }
        TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.CloseCompletion, "caption-close");
        Assert.IsTrue(released.Task.IsCompletedSuccessfully && released.Task.Result, "UIが応答できる間に描画スレッドを解放します。");
        Assert.IsTrue(owner.CloseCompletion.IsCompletedSuccessfully, "描画スレッドが失敗で終わっても終了を完了します。");
        Assert.IsTrue(shutdownRequested.IsCompletedSuccessfully);
        return viewer;
    }

    // 間に無関係な窓が入っても、相対的な前後関係だけを検査します。
    private static bool IsAbove(nint upper, nint lower)
    {
        HashSet<nint> visited = [];
        for (nint current = GetWindow(lower, PreviousWindow); current != 0 && visited.Add(current); current = GetWindow(current, PreviousWindow))
        {
            if (current == upper) { return true; }
        }
        return false;
    }

    private static List<nint> GetProjectedWindows(nint owner)
    {
        List<nint> owned = [];
        uint thread = GetWindowThreadProcessId(owner, out _);
        Assert.AreNotEqual(0u, thread);
        bool enumerated = EnumThreadWindows(thread, (hwnd, _) =>
        {
            if (GetWindow(hwnd, 4) == owner && HwndSource.FromHwnd(hwnd)?.RootVisual is FrameworkElement and not Window)
            {
                owned.Add(hwnd);
            }
            return true;
        }, 0);
        Assert.IsTrue(enumerated);
        return owned;
    }

    private delegate bool EnumThreadWindowsCallback(nint window, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumThreadWindows(uint threadId, EnumThreadWindowsCallback callback, nint parameter);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint relation);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(nint window);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);
}
