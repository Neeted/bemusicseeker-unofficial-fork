using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using Ribbit.BMS;
using Ribbit.Math;
using static BeMusicSeeker.TestSupport.Components.PlaybackPanelTestSupport;

namespace BeMusicSeeker.Tests;

[TestClass]
[DoNotParallelize]
public sealed partial class PlaybackViewerPanelTests
{
    /// <summary>同じ歯車ポップアップで数値・方式・密度を続けて確定します。旧ファイルの既定、無効値・未確定・同値の保存抑止、実保存失敗からの表示復帰と全表示の既定復帰を検査します。</summary>
    [TestMethod]
    public void ViewerSettingsInOpenPopupCommitRestoreAndRejectInvalidText()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("user.config");
        string savedCopy = workspace.GetPath("settings-before-failure.config");
        Settings values = TestSettingsFactory.OpenSettings(path);
        values.uBMplayVolume = 27;
        values.Save();

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            List<Exception> failures = [];
            PlaybackPanelViewModel panel = CreateViewerPanel(new FakeBmsPlayer(), new SettingsPlaybackSettingsStore(() => values),
                reportSettingsSaveFailure: failures.Add);
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 760, Height = 570, ShowInTaskbar = false };
            var popup = (Popup)view.FindName("playerSettingsPopup");
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                Click((Button)view.FindName("playerSettingsButton"));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(popup.IsOpen);
                var editor = (PlaybackChartViewerSettingsEditor)view.FindName("viewerSettingsEditor");
                var width = (TextBox)editor.FindName("KeyWidth");
                var mode = (ComboBox)editor.FindName("ViewerMode");
                var seek = (ComboBox)editor.FindName("SeekDisplay");
                var surface = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");

                Assert.AreEqual("15", width.Text);
                Assert.AreEqual(0, mode.SelectedIndex);
                Assert.AreEqual(0, seek.SelectedIndex);

                string fractional = 21.5.ToString(CultureInfo.CurrentCulture);
                width.Text = fractional;
                Assert.AreEqual(15d, surface.Settings.KeyWidth);
                PressEnter(width);
                mode.SelectedIndex = 1;
                seek.SelectedIndex = 1;
                Assert.IsTrue(popup.IsOpen);
                Assert.AreEqual(21.5, surface.Settings.KeyWidth);
                Assert.AreEqual(PlaybackChartViewerMode.Time, surface.Settings.Mode);
                AssertViewerSettingsFromDisk(path, 21.5, PlaybackChartViewerMode.Time, density: true);

                width.Text = "65";
                PressEnter(width);
                Assert.AreEqual(fractional, width.Text);
                AssertViewerSettingsFromDisk(path, 21.5, PlaybackChartViewerMode.Time, density: true);

                File.Move(path, savedCopy);
                Directory.CreateDirectory(path);
                try
                {
                    width.Text = fractional;
                    PressEnter(width);
                    Assert.IsEmpty(failures);
                    width.Text = "31";
                    PressEnter(width);
                    Assert.HasCount(1, failures);
                    Assert.AreEqual(fractional, width.Text);
                    Assert.AreEqual(21.5, surface.Settings.KeyWidth);
                    Assert.IsTrue(popup.IsOpen);
                }
                finally
                {
                    Directory.Delete(path);
                    File.Move(savedCopy, path);
                }

                Click((Button)editor.FindName("ResetViewer"));
                AssertViewerSettingsFromDisk(path, 15, PlaybackChartViewerMode.Game, density: false);
                Assert.AreEqual(15d, surface.Settings.KeyWidth);
                Assert.IsTrue(popup.IsOpen);
            }
            finally
            {
                popup.IsOpen = false;
                ClosePanel(panel, view, previousDispatcher);
            }
        });
    }

    /// <summary>画像面のままでは索引を作らず、同じ入力を同じラッパーで開始し直しても旧世代の遅い結果を採用しません。大小どちらでも密度バーの入力がシークに届き、実つまみ範囲から同秒内の別位置と音の余白へシークできます。</summary>
    /// <remarks>出力だけを置換します。Ready、実BMSAutoPlayerの時計、画面の描画・Track・二方向Bindingは製品経路です。索引の完了順を採用譜面のデータ生成で制御します。</remarks>
    [TestMethod]
    public void ViewerAdoptsOnlyReadyGenerationAndSharesTheDensityTrack()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "same.bms", 120, 0);
        var oldPrepareEntered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var newPrepareEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var outputReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var outputObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseOld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseNew = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldPrepareEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var newPrepareEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Settings values = TestSettingsFactory.CreateIsolatedSettings();
        PlaybackChart first = CreateChart(path, "first", token =>
        {
            oldPrepareEntered.TrySetResult(token);
            try
            {
                releaseOld.Task.GetAwaiter().GetResult();
                return ChartDisplay(PlaybackLaneMode.Beat5);
            }
            finally { oldPrepareEnded.TrySetResult(); }
        });
        PlaybackChart second = CreateChart(path, "second", _ =>
        {
            newPrepareEntered.TrySetResult();
            try
            {
                releaseNew.Task.GetAwaiter().GetResult();
                return ChartDisplay(PlaybackLaneMode.Beat7);
            }
            finally { newPrepareEnded.TrySetResult(); }
        });
        int starts = 0;
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult(),
            OutputReady = () => { outputObserved.TrySetResult(); return outputReady.Task; },
        };
        var player = new InternalBMSAutoPlayerSoundOnly(new SettingsPlayerSettingsGateway(() => values), runtime,
            autoPlayerFactory: _ => new ViewerClockPlayer(Interlocked.Increment(ref starts) == 1 ? first : second));

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true };
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel, ViewerAvailableHeight = 350 };
            var window = new Window { Content = view, Width = 760, Height = 540, ShowInTaskbar = false };
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                var host = (FrameworkElement)view.FindName("gridInternalPlayerHost");
                var surface = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
                var density = (PlaybackChartViewerDensitySurface)view.FindName("viewerDensitySurface");
                var slider = (Slider)view.FindName("sliderPlayer");
                var face = (Button)view.FindName("buttonBMSPlayerControlsRotatePanelState");

                Task firstStart = panel.StartAtIndex(0);
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(outputObserved.Task, "viewer-first-before-ready");
                Assert.IsNull(panel.ViewerPlayback);
                Assert.IsFalse(oldPrepareEntered.Task.IsCompleted);
                outputReady.TrySetResult();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(firstStart, "viewer-first-ready");
                PlaybackViewerPlayback? previous = panel.ViewerPlayback;
                Assert.IsNotNull(previous);
                Assert.AreSame(first, previous.Chart);
                Assert.IsFalse(host.IsVisible);
                Assert.IsFalse(oldPrepareEntered.Task.IsCompleted);

                Click(face);
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(oldPrepareEntered.Task, "viewer-previous-preparation");
                Assert.IsTrue(host.IsVisible);
                Assert.IsNull(surface.Data);
                Assert.IsTrue(panel.IsPlaying, "譜面準備の終端を音声開始から待たない。");

                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "viewer-same-file-next-generation");
                PlaybackViewerPlayback? current = panel.ViewerPlayback;
                Assert.IsNotNull(current);
                Assert.AreSame(second, current.Chart);
                Assert.AreNotEqual(previous.Generation, current.Generation);
                Assert.IsNull(surface.Data);
                Assert.IsTrue(oldPrepareEntered.Task.Result.IsCancellationRequested);
                Assert.IsFalse(newPrepareEntered.Task.IsCompleted);
                releaseOld.TrySetResult();
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(newPrepareEntered.Task, "viewer-new-preparation-after-cancel");
                Assert.IsNull(surface.Data);
                releaseNew.TrySetResult();
                AwaitSurfaceData(surface);
                Assert.AreEqual(PlaybackLaneMode.Beat7, surface.Data?.LaneMode);
                Assert.AreEqual(160d, host.ActualHeight, 1d, "一覧と操作帯に可用高を残す。");

                panel.CommitViewerPreferences(panel.ViewerPreferences with { UseDensity = true });
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(density.IsVisible);
                Assert.AreEqual(32d, density.ActualHeight, 0.05);
                Assert.IsNotNull(density.Data);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "viewer-pause");
                Assert.IsTrue(panel.IsPaused);
                Assert.AreEqual(40d, slider.Maximum);

                slider.ApplyTemplate();
                var track = (Track)slider.Template.FindName("PART_Track", slider);
                double start = track.Thumb.ActualWidth / 2;
                double travel = track.ActualWidth - track.Thumb.ActualWidth;
                Point SeekPoint(double seconds) =>
                    track.TranslatePoint(new Point(start + travel * seconds / 40, track.ActualHeight / 2), slider);

                Point densityOrigin = density.TranslatePoint(new Point(), slider);
                Assert.AreEqual(SeekPoint(0).X, densityOrigin.X, 0.05);
                Assert.AreEqual(SeekPoint(40).X, densityOrigin.X + density.ActualWidth, 0.05);
                void AssertDensityHitsSlider()
                {
                    foreach (double x in new[] { 1d, density.ActualWidth / 2, density.ActualWidth - 1 })
                    {
                        foreach (double y in new[] { 1d, 16d, 31d })
                        {
                            Point point = density.TranslatePoint(new Point(x, y), window);
                            var hit = window.InputHitTest(point) as Visual;
                            Assert.IsTrue(hit == slider || (hit != null && slider.IsAncestorOf(hit)),
                                $"密度バーの ({x}, {y}) の入力先は {hit?.GetType().Name} です。シークのSliderまたはその子要素を期待します。");
                        }
                    }
                }
                AssertDensityHitsSlider();
                view.SeekFromPoint(SeekPoint(1.125));
                Assert.AreEqual(1.125, current.CurrentTime.TotalSeconds, 0.0001);
                view.SeekDragFromPoint(SeekPoint(1.875));
                view.EndSeekDrag();
                Assert.AreEqual(1.875, current.CurrentTime.TotalSeconds, 0.0001);
                Slider.IncreaseSmall.Execute(null, slider);
                Assert.IsTrue(current.CurrentTime.TotalSeconds > 1.875);
                view.SeekFromPoint(SeekPoint(39.75));
                Assert.AreEqual(39.75, current.CurrentTime.TotalSeconds, 0.0001);
                Assert.IsTrue(panel.IsPaused);

                panel.ToggleCompactPanel();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(host.IsVisible);
                Assert.IsTrue(density.IsVisible);
                AssertDensityHitsSlider();
                Assert.IsTrue(panel.PlayerPanelState.HasFlag(PlayerPanelState.BMS_PLAYER));
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestStopPlayback(), "viewer-stop");
                Assert.IsNull(panel.ViewerPlayback);
                Assert.IsNull(surface.Data);
                Assert.IsNull(density.Data);
                Assert.IsFalse(density.IsVisible);
            }
            finally
            {
                outputReady.TrySetResult();
                releaseOld.TrySetResult();
                releaseNew.TrySetResult();
                try
                {
                    if (oldPrepareEntered.Task.IsCompleted) { TestUiDispatcherHost.AwaitPresentationOnDispatcher(oldPrepareEnded.Task, "viewer-old-test-gate-cleanup"); }
                    if (newPrepareEntered.Task.IsCompleted) { TestUiDispatcherHost.AwaitPresentationOnDispatcher(newPrepareEnded.Task, "viewer-new-test-gate-cleanup"); }
                }
                finally { ClosePanel(panel, view, previousDispatcher); }
            }
        });
    }

    /// <summary>
    /// 設定を標準へ変えても、LR2の現曲の小節移動・A/B・折返し・先頭シークには現曲の時計を使います。
    /// 折返しで小節とコンボを復元し、新規開始で譜面と密度を標準へ切り替えます。
    /// </summary>
    /// <remarks>実ロードと無音出力で開始し、実パネルへ接続された譜面面と密度面から、異なる開始の時計を混ぜる誤りを検出します。</remarks>
    [TestMethod]
    public void ViewerAndDensityKeepTheCurrentTimingUntilANewStart()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("timing.bms");
        // BPM25の1小節9.6秒を96等分し、0.5秒に未定義STOP、1秒に鍵を置きます。
        // LR2では50msだけ時計が戻ります。末尾の配置は操作中の自然終了を防ぎます。
        string TimingRow(int slot) => string.Concat(Enumerable.Range(0, 96).Select(index => index == slot ? "01" : "00"));
        File.WriteAllText(path, "#PLAYER 1\n#TITLE timing\n#BPM 25\n"
            + $"#00009:{TimingRow(5)}\n#00011:{TimingRow(10)}\n"
            + "#00111:01\n#00211:01\n#01011:01\n");
        Settings values = TestSettingsFactory.OpenSettings(workspace.GetPath("user.config"));
        values.InternalBmsPlaybackTimingMode = BmsPlaybackTimingMode.Lr2;
        var player = new InternalBMSAutoPlayerSoundOnly(new SettingsPlayerSettingsGateway(() => values), new NullOutputPlaybackRuntime());

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.BMS_PLAYER };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with
            {
                UseDensity = true,
                Chart = PlaybackChartViewerSettings.Default with { Mode = PlaybackChartViewerMode.Time },
            });
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel, ViewerAvailableHeight = 350 };
            var window = new Window { Content = view, Width = 760, Height = 540, ShowInTaskbar = false };
            var popup = (Popup)view.FindName("playerSettingsPopup");
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                scope.TrackPopup(popup);
                var surface = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
                var density = (PlaybackChartViewerDensitySurface)view.FindName("viewerDensitySurface");
                var slider = (Slider)view.FindName("sliderPlayer");

                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "viewer-timing-lr2-start");
                AwaitSurfaceData(surface);
                PlaybackViewerPlayback? lr2 = panel.ViewerPlayback;
                Assert.IsNotNull(lr2);
                values.InternalBmsPlaybackTimingMode = BmsPlaybackTimingMode.Standard;
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "viewer-timing-pause");
                Assert.IsTrue(panel.IsPaused);
                Seek(0.5);
                Assert.AreEqual(0.5, lr2.CurrentTime.TotalSeconds, 0.0001);
                AssertViewerClock(lr2.CurrentTime, 0.95, notesInFirstSecond: 1, notesInSecondSecond: 0);

                Click((Button)view.FindName("playerSettingsButton"));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(popup.IsOpen);
                var firstMeasure = TimeSpan.FromSeconds(9.55);
                var secondMeasure = TimeSpan.FromSeconds(19.15);
                InvokePracticeButton("playerPracticeNextMeasureButton");
                Assert.AreEqual(firstMeasure, lr2.CurrentTime);
                InvokePracticeButton("playerPracticeSetAButton");
                InvokePracticeButton("playerPracticeNextMeasureButton");
                Assert.AreEqual(secondMeasure, lr2.CurrentTime);
                InvokePracticeButton("playerPracticeSetBButton");
                InvokePracticeButton("playerPracticePreviousMeasureButton");
                Assert.AreEqual(firstMeasure, lr2.CurrentTime);
                Assert.AreEqual<TimeSpan?>(firstMeasure, panel.LoopStart);
                Assert.AreEqual<TimeSpan?>(secondMeasure, panel.LoopEnd);

                var loop = (CheckBox)view.FindName("playerPracticeLoopCheckBox");
                ((IToggleProvider)new ToggleButtonAutomationPeer(loop)).Toggle();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                InvokePracticeButton("playerPracticeNextMeasureButton");
                Assert.AreEqual(secondMeasure, lr2.CurrentTime);
                Assert.IsTrue(panel.IsPaused && panel.IsPracticeLoopEnabled);
                AwaitStatistics(measure: 2, combo: 3);
                popup.IsOpen = false;

                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "viewer-timing-resume");
                AwaitStatistics(measure: 1, combo: 2);
                Assert.IsTrue(panel.IsPlaying && panel.IsPracticeLoopEnabled);
                Assert.IsTrue(lr2.CurrentTime >= firstMeasure && lr2.CurrentTime < secondMeasure);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "viewer-timing-pause-after-resume");
                Seek(0);
                Assert.IsTrue(panel.IsPaused);
                Assert.AreSame(lr2, panel.ViewerPlayback);
                Assert.AreEqual(TimeSpan.Zero, lr2.CurrentTime);
                AssertViewerClock(lr2.CurrentTime, 0.95, notesInFirstSecond: 1, notesInSecondSecond: 0);

                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestStopPlayback(), "viewer-timing-stop");
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "viewer-timing-standard-start");
                AwaitSurfaceData(surface);
                AssertViewerClock(TimeSpan.Zero, 1, notesInFirstSecond: 0, notesInSecondSecond: 1);

                void InvokePracticeButton(string name)
                {
                    var button = (Button)view.FindName(name);
                    ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
                    TestUiDispatcherHost.ProcessQueuedBackground();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                }

                void AwaitStatistics(int measure, int combo)
                {
                    var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    void Observe(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
                    {
                        if (panel.CurrentlyPlayingMeasure == measure && panel.CurrentlyPlayingCombo == combo)
                        {
                            observed.TrySetResult();
                        }
                    }

                    panel.PropertyChanged += Observe;
                    try
                    {
                        if (panel.CurrentlyPlayingMeasure == measure && panel.CurrentlyPlayingCombo == combo) { return; }
                        TestUiDispatcherHost.AwaitPresentationOnDispatcher(observed.Task, "viewer-loop-measure-and-combo");
                    }
                    finally { panel.PropertyChanged -= Observe; }
                }

                void Seek(double seconds)
                {
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    slider.ApplyTemplate();
                    var track = (Track)slider.Template.FindName("PART_Track", slider);
                    double thumbWidth = track.Thumb.ActualWidth;
                    double x = thumbWidth / 2 + (track.ActualWidth - thumbWidth) * seconds / slider.Maximum;
                    view.SeekFromPoint(track.TranslatePoint(new Point(x, track.ActualHeight / 2), slider));
                }

                void AssertViewerClock(TimeSpan position, double expectedNoteTime, int notesInFirstSecond, int notesInSecondSecond)
                {
                    Assert.IsTrue(surface.IsVisible && density.IsVisible);
                    PlaybackChartViewerData? data = surface.Data;
                    PlaybackChartViewerDensity? densityData = density.Data;
                    Assert.IsNotNull(data);
                    Assert.IsNotNull(densityData);
                    var frame = new PlaybackChartViewerFrame();
                    data.Collect(position, surface.ActualHeight, 1, surface.Settings, frame);
                    PlaybackChartViewerMarkAt key = frame.Marks.Single(mark => mark.Kind == PlaybackChartViewerMarkKind.Normal);
                    Assert.AreEqual(expectedNoteTime, key.Key.Time.TotalSeconds, 0.0000001);
                    var twoSeconds = TimeSpan.FromSeconds(2);
                    Assert.AreEqual(notesInFirstSecond, densityData.GetColumn(twoSeconds, 0, 2).Keys);
                    Assert.AreEqual(notesInSecondSecond, densityData.GetColumn(twoSeconds, 1, 2).Keys);
                }
            }
            finally
            {
                popup.IsOpen = false;
                ClosePanel(panel, view, previousDispatcher);
            }
        });
    }

    /// <summary>配置未対応を表示しても再生は継続し、自然終了でプレイヤー面の旧通知と索引を失効させます。</summary>
    [TestMethod]
    public void ViewerUnsupportedModeStaysLocalAndClearsOnNaturalEnd()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "unsupported.bms", 120, 0);
        Settings values = TestSettingsFactory.CreateIsolatedSettings();
        PlaybackChart chart = CreateChart(path, "unsupported", _ => ChartDisplay(PlaybackLaneMode.Unsupported));
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult(),
        };
        var player = new InternalBMSAutoPlayerSoundOnly(new SettingsPlayerSettingsGateway(() => values), runtime,
            autoPlayerFactory: _ => new ViewerClockPlayer(chart));

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.BMS_PLAYER };
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 760, Height = 540, ShowInTaskbar = false };
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "viewer-unsupported-start");
                var surface = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
                var notice = (TextBlock)view.FindName("viewerUnsupportedNotice");
                AwaitSurfaceData(surface);
                Assert.IsTrue(notice.IsVisible);
                Assert.IsFalse(string.IsNullOrWhiteSpace(notice.Text));
                Assert.IsTrue(panel.IsPlaying);

                var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnCurrentChart(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
                {
                    if (e.PropertyName == nameof(PlaybackPanelViewModel.NowPlayingChart) && !panel.HasNowPlayingChart)
                    {
                        ended.TrySetResult();
                    }
                }
                panel.PropertyChanged += OnCurrentChart;
                try
                {
                    panel.CurrentlyPlayingTime = TimeSpan.FromSeconds(40);
                    TestUiDispatcherHost.AwaitPresentationOnDispatcher(ended.Task, "viewer-natural-end");
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                }
                finally { panel.PropertyChanged -= OnCurrentChart; }

                Assert.IsNull(panel.ViewerPlayback);
                Assert.IsNull(surface.Data);
                Assert.IsFalse(notice.IsVisible);
                Assert.AreEqual(PlayerPanelState.BMS_PLAYER, panel.PlayerPanelState);
            }
            finally { ClosePanel(panel, view, previousDispatcher); }
        });
    }

    /// <summary>表示索引の準備中に停止または終了を受理し、取消後の旧結果を捨てます。終了は音声解放後も索引の実終端まで非同期に待ちます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ViewerStoppingOrShuttingDownCancelsPendingPreparation(bool shutdown)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "pending.bms", 120, 0);
        Settings values = TestSettingsFactory.CreateIsolatedSettings();
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        PlaybackChart chart = CreateChart(path, "pending", token =>
        {
            entered.TrySetResult(token);
            release.Task.GetAwaiter().GetResult();
            return ChartDisplay(PlaybackLaneMode.Beat7);
        });
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult(),
        };
        var player = new ViewerShutdownProbePlayer(new SettingsPlayerSettingsGateway(() => values), runtime, chart);

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.BMS_PLAYER };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with { UseDensity = true });
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 760, Height = 540, ShowInTaskbar = false };
            Task<Task>? closing = null;
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "viewer-pending-start");
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(entered.Task, "viewer-pending-prepare");
                var surface = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
                var density = (PlaybackChartViewerDensitySurface)view.FindName("viewerDensitySurface");
                Assert.IsTrue(surface.IsVisible && density.IsVisible);
                PlaybackViewerPlayback? playback = panel.ViewerPlayback;
                Assert.IsNotNull(playback);
                PlaybackViewerPreparation? preparation = panel.TryStartViewerPreparation(playback);
                Assert.IsNotNull(preparation);

                if (shutdown)
                {
                    panel.BeginShutdown();
                    Assert.IsTrue(entered.Task.Result.IsCancellationRequested);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(player.CloseAudioAsync(), "viewer-pending-audio-closed");
                }
                else
                {
                    TestUiDispatcherHost.AwaitPresentationOnDispatcher(view.RequestStopPlayback(), "viewer-pending-stop");
                    Assert.IsTrue(entered.Task.Result.IsCancellationRequested);
                    Assert.IsFalse(panel.HasNowPlayingChart);
                    panel.BeginShutdown();
                }

                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsNull(panel.ViewerPlayback);
                Assert.IsNull(surface.Data);
                Assert.IsNull(density.Data);

                // 音声解放を済ませ、workerからの呼出しの復帰と終了Taskの終端を別に観測します。
                closing = Task.Factory.StartNew(panel.CloseForShutdown, CancellationToken.None,
                    TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(closing, "viewer-shutdown-returned-task");
                Assert.IsFalse(closing.Result.IsCompleted, "索引の実終端まで終了を完了しません。");
                release.TrySetResult();
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(closing.Unwrap(), "viewer-shutdown-joined-preparation");
                Assert.IsTrue(preparation.Work.IsCompletedSuccessfully);
                Assert.IsNull(preparation.Work.Result);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsNull(surface.Data);
                Assert.IsNull(density.Data);
            }
            finally
            {
                release.TrySetResult();
                ClosePanel(panel, view, previousDispatcher, closing?.Unwrap());
            }
        });
    }

    /// <summary>画像面は大型題名を、内蔵譜面と外部プレイヤーは操作帯に現在曲の題名・字幕・作者を表示します。外部へ移ると旧索引と内蔵用シークを消し、保存した表示要求を保ちます。</summary>
    [TestMethod]
    public void ViewerReleasesInternalDisplayWhenTheExternalPlayerTakesOver()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "external-switch.bms", 120, 0);
        Settings values = TestSettingsFactory.CreateIsolatedSettings();
        int prepared = 0;
        PlaybackChart chart = CreateChart(path, "external-switch", _ =>
        {
            Interlocked.Increment(ref prepared);
            return ChartDisplay(PlaybackLaneMode.Beat7);
        });
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult(),
        };
        var player = new InternalBMSAutoPlayerSoundOnly(new SettingsPlayerSettingsGateway(() => values), runtime,
            autoPlayerFactory: _ => new ViewerClockPlayer(chart));
        var gateway = new RecordingExternalPlayerProcessGateway();
        gateway.Session.KeepRunning = true;
        gateway.Session.MainWindowHandle = new ExternalWindowHandle(new IntPtr(21));
        BMIIDXView2015 external = CreateBmiPlayer(workspace.RootDirectory, gateway);

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.BMS_PLAYER };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with { UseDensity = true });
            ChartFile file = ChartTestValues.Empty() with { Path = path, RawTitle = "題名", Subtitle = "字幕", Artist = "作者" };
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, file);
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 800, Height = 540, ShowInTaskbar = false };
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                panel.AttachWindowHost(new RecordingExternalPlayerWindowHost(new ExternalWindowHandle(view.PlayerHostHandle)));
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "viewer-switch-internal-start");
                var host = (FrameworkElement)view.FindName("gridInternalPlayerHost");
                var surface = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
                var density = (PlaybackChartViewerDensitySurface)view.FindName("viewerDensitySurface");
                AwaitSurfaceData(surface);
                Assert.IsTrue(host.IsVisible && density.IsVisible);
                Assert.IsNotNull(density.Data);
                Assert.AreEqual(1, Volatile.Read(ref prepared));

                var bandTitle = (TextBlock)view.FindName("gridBMSPlayerControlsTitle2");
                var largeTitle = (TextBlock)view.FindName("gridBMSPlayerControlsTitle");
                var subtitle = (TextBlock)view.FindName("gridBMSPlayerControlsSubtitle");
                var artist = (TextBlock)view.FindName("gridBMSPlayerControlsArtist");
                var face = (Button)view.FindName("buttonBMSPlayerControlsRotatePanelState");
                void AssertTitleInBand()
                {
                    Assert.IsTrue(bandTitle.IsVisible && bandTitle.ActualWidth > 0);
                    Assert.AreEqual("題名 字幕 / 作者", bandTitle.Text);
                    Assert.IsFalse(largeTitle.IsVisible);
                }
                TestUiDispatcherHost.ProcessQueuedPresentation();
                AssertTitleInBand();
                Click(face);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(host.IsVisible || bandTitle.IsVisible);
                Assert.IsTrue(largeTitle.IsVisible && subtitle.IsVisible && artist.IsVisible);
                Assert.AreEqual("題名", largeTitle.Text);
                Assert.AreEqual("字幕", subtitle.Text);
                Assert.AreEqual("作者", artist.Text);
                Click(face);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(host.IsVisible);
                AssertTitleInBand();

                ((ISettingsDialogPlaybackRuntimePort)panel).UsePlayerForNextPlayback(PlaybackPlayerKind.BmiIdxView,
                    () => external, supportsBmson: false, allowsTemporaryInstall: false);
                Assert.AreEqual(PlaybackPlayerKind.Internal, panel.ControlsPlayerKind);
                Assert.IsNotNull(surface.Data);
                var externalReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnExternalStarted(object? sender, EventArgs args)
                {
                    if (panel.UsesBmiIdxView && gateway.Session.Started && panel.IsPlaybackReady) { externalReady.TrySetResult(); }
                }
                panel.PlaybackStarted += OnExternalStarted;
                try
                {
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "viewer-switch-external-start");
                    TestUiDispatcherHost.AwaitPresentationOnDispatcher(externalReady.Task, "viewer-switch-external-ready");
                }
                finally { panel.PlaybackStarted -= OnExternalStarted; }
                TestUiDispatcherHost.ProcessQueuedPresentation();

                Assert.AreEqual(PlaybackPlayerKind.BmiIdxView, panel.ControlsPlayerKind);
                Assert.AreEqual(path, panel.NowPlayingChart?.Path);
                Assert.IsTrue(gateway.Session.Started && panel.IsPlaying);
                Assert.AreEqual(PlayerPanelState.BMS_PLAYER, panel.PlayerPanelState);
                Assert.AreEqual(PlayerPanelState.BMS_PLAYER, view.EffectivePlayerPanelState);
                Assert.IsTrue(panel.ViewerPreferences.UseDensity);
                Assert.IsNull(panel.ViewerPlayback);
                Assert.IsFalse(host.IsVisible || density.IsVisible);
                Assert.IsNull(surface.Data);
                Assert.IsNull(density.Data);
                Assert.AreEqual(1, Volatile.Read(ref prepared));
                Assert.IsFalse(((Slider)view.FindName("sliderPlayer")).IsVisible);
                Assert.IsTrue(((FrameworkElement)view.FindName("externalPlayerHost")).IsVisible);
                AssertTitleInBand();
                Assert.IsTrue(((Button)view.FindName("buttonBMSPlayerControlsPlayStopButton")).IsEnabled);
                var forward = (Button)view.FindName("buttonBMSPlayerControlsFastForwardButton");
                if (!forward.IsEnabled)
                {
                    var enabled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    void OnEnabledChanged(object sender, DependencyPropertyChangedEventArgs args)
                    {
                        if (args.NewValue is true) { enabled.TrySetResult(); }
                    }
                    forward.IsEnabledChanged += OnEnabledChanged;
                    try { TestUiDispatcherHost.AwaitPresentationOnDispatcher(enabled.Task, "viewer-switch-external-fast-forward"); }
                    finally { forward.IsEnabledChanged -= OnEnabledChanged; }
                }
                Assert.IsTrue(forward.IsEnabled);
            }
            finally
            {
                gateway.Session.KeepRunning = false;
                ClosePanel(panel, view, previousDispatcher);
            }
        });
    }

    private static PlaybackPanelViewModel CreateViewerPanel(IBMSPlayer player, IPlaybackSettingsStore settings,
        ChartFile? file = null, Action<Exception>? reportSettingsSaveFailure = null)
        => CreateViewerPanel(player, settings, file is null ? [] : [file], reportSettingsSaveFailure);

    private static PlaybackPanelViewModel CreateViewerPanel(IBMSPlayer player, IPlaybackSettingsStore settings,
        List<object> files, Action<Exception>? reportSettingsSaveFailure = null)
    {
        var rows = new MainChartListViewModel { Rows = files };
        return new PlaybackPanelViewModel(player, new WpfPlaybackUiDispatcher(new WpfUiScheduler(() => TestUiDispatcherHost.Dispatcher)),
            new MainChartListPlaybackQueue(rows), settings, new FakePlaybackDialogService(),
            _ => Assert.Fail("入力譜面の準備に失敗しました。"), new ChartFileOperationSynchronizer(), reportSettingsSaveFailure);
    }

    private static void AssertViewerSettingsFromDisk(string path, double width, PlaybackChartViewerMode mode, bool density)
    {
        Settings values = TestSettingsFactory.OpenSettings(path);
        PlaybackViewerPreferences read = new SettingsPlaybackSettingsStore(() => values).LoadViewerPreferences();
        Assert.AreEqual(width, read.Chart.KeyWidth);
        Assert.AreEqual(mode, read.Chart.Mode);
        Assert.AreEqual(density, read.UseDensity);
        Assert.AreEqual(27, values.uBMplayVolume);
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));

    private static void PressEnter(TextBox input)
    {
        var source = PresentationSource.FromVisual(input);
        Assert.IsNotNull(source, "表示済みポップアップの入力コントロールを使う。");
        input.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
    }

    private static void AwaitSurfaceData(PlaybackChartViewerSurface surface)
    {
        if (surface.Data is not null) { return; }
        var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnFrame(object? sender, EventArgs e)
        {
            if (surface.Data is not null) { rendered.TrySetResult(); }
        }
        CompositionTarget.Rendering += OnFrame;
        try { TestUiDispatcherHost.AwaitPresentationOnDispatcher(rendered.Task, "viewer-current-data"); }
        finally { CompositionTarget.Rendering -= OnFrame; }
    }

    private static void ClosePanel(PlaybackPanelViewModel panel, PlaybackPanelView view, Dispatcher previousDispatcher, Task? closing = null)
    {
        try
        {
            panel.BeginShutdown();
            TestUiDispatcherHost.AwaitTaskOnDispatcher(closing ?? panel.CloseForShutdown(), "viewer-shutdown");
        }
        finally
        {
            try { view.DisposePlayerHost(); }
            finally { Livet.DispatcherHelper.UIDispatcher = previousDispatcher; }
        }
    }

    private static PlaybackChart CreateChart(string path, string name, Func<CancellationToken, PlaybackDisplayData> display)
    {
        Fraction bpm = new(120, 1);
        return new PlaybackChart(path, name, name, "", "", "", "", bpm, bpm, bpm, 100, "beat-7k",
            PlaybackTime.FromTimeSpan(TimeSpan.FromSeconds(2)), [], [], [], [], createDisplayData: display);
    }

    private static PlaybackDisplayData ChartDisplay(PlaybackLaneMode mode)
    {
        var point = new PlaybackDisplayPoint(1, TimeSpan.FromSeconds(0.5));
        return new PlaybackDisplayData(mode, 120, 120, [new PlaybackDisplayNote(1, PlaybackNoteKind.Normal, point, point)], [], []);
    }

    private sealed class ViewerShutdownProbePlayer(IPlayerSettingsGateway settings, IAudioPlaybackRuntime runtime, PlaybackChart chart)
        : InternalBMSAutoPlayerSoundOnly(settings, runtime, autoPlayerFactory: _ => new ViewerClockPlayer(chart)), INextSongPreloadPlayer
    {
        private Task? audioClose;

        // 実音声を解放したTaskを共有し、終了Taskが索引だけを待つ状態を順序立てて検査します。
        internal Task CloseAudioAsync() => audioClose ??= base.CloseAsync();

        Task INextSongPreloadPlayer.CloseAsync() => CloseAudioAsync();
    }

    private sealed class ViewerClockPlayer(PlaybackChart chart) : BMSAutoPlayer(chart)
    {
        public override void LoadResources() => MusicDuration = TimeSpan.FromSeconds(40);

        protected override void OnPlaybackStarting()
        {
        }
    }
}
