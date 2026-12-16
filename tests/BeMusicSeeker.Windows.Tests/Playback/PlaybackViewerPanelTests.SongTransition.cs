using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using Ribbit.BMS;
using static BeMusicSeeker.TestSupport.Components.PlaybackPanelTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaybackViewerPanelTests
{
    /// <summary>初回Ready前は7鍵幅を使い、手動の次曲では旧幅の黒枠からReadyで新しい幅に移ります。音声開始と一方の表示は他方の抽出を待ちません。</summary>
    /// <remarks>実パネルで譜面とBGAの両順を確認します。BGAが先のケースでは内蔵プレイヤーを交換し、その間も子HWNDとGPU資源を保ち、黒枠の提示後に旧曲を再提示しないことを観測します。</remarks>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, true)]
    public void NativeViewerKeepsBlackFramesAndAdoptsEachPreparationIndependently(bool bgaFirst, bool replacePlayer)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string firstPath = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "transition-first.bms", 120, 4);
        string nextPath = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "transition-next.bms", 120, 4);
        const string firstImage = "transition-first.png";
        const string nextImage = "transition-next.png";
        WriteBgaImage(workspace.GetPath(firstImage), _ => Colors.Red);
        WriteBgaImage(workspace.GetPath(nextImage), _ => Colors.Blue);

        var initialOutput = new ViewerTransitionGate();
        var nextOutput = new ViewerTransitionGate();
        var chartExtraction = new ViewerTransitionGate();
        var bgaExtraction = new ViewerTransitionGate();
        const double noteTime = 0.7;
        const double firstPosition = 0.1;
        var clock = new ManualPlaybackTimestamp();
        PlaybackChart first = CreateChart(firstPath, "first", _ => Display(PlaybackLaneMode.Beat5, 1, noteTime), "beat-5k",
            _ => Timeline(firstImage));
        PlaybackChart next = CreateChart(nextPath, "next", _ =>
        {
            chartExtraction.Hold().GetAwaiter().GetResult();
            return Display(PlaybackLaneMode.Beat14, 3, noteTime);
        }, "beat-14k", _ =>
        {
            bgaExtraction.Hold().GetAwaiter().GetResult();
            return Timeline(nextImage);
        });
        int outputRequests = 0;
        ViewerPanelPlayer player = CreatePlayer(replacePlayer ? initialOutput.Hold
            : () => (Interlocked.Increment(ref outputRequests) == 1 ? initialOutput : nextOutput).Hold());

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            PlaybackChartViewerSettings chartSettings = SkinProbe.Settings with
            {
                Mode = PlaybackChartViewerMode.Time,
                Skin = SkinProbe.Settings.Skin with { NoteSkin = PlaybackChartViewerNoteSkin.Simple },
            };
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.TITLE_LARGE };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with
            {
                Chart = new() { Mode = chartSettings.Mode, TimePixelsPerSecond = chartSettings.TimePixelsPerSecond, BeatPixelsPerBeat = chartSettings.BeatPixelsPerBeat },
                Skins = new()
                {
                    Keys7 = chartSettings.Skin with { ViewHeight = 220 },
                    Keys5 = chartSettings.Skin,
                    Keys14 = chartSettings.Skin with { ViewHeight = 252 },
                },
                ShowBga = true,
                BgaAspect = PlaybackViewerBgaAspect.Square,
                BgaPosition = PlaybackViewerBgaPosition.Right,
                SeekDisplay = PlaybackViewerSeekDisplay.Standard,
                OuterBackgroundTransparency = 0,
            });
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, [
                ChartTestValues.Empty() with { Path = firstPath },
                ChartTestValues.Empty() with { Path = nextPath },
            ]);
            var view = new PlaybackPanelView { DataContext = panel, ViewerAvailableHeight = 500 };
            var window = new Window { Content = view, Width = 1000, Height = 540, ShowInTaskbar = false };
            var chart = (FrameworkElement)view.FindName("viewerChartFrame");
            var bga = (FrameworkElement)view.FindName("viewerBgaSurface");
            var hwndHost = (PlaybackViewerHwndHost)view.FindName("viewerHwndHost");
            Task start = Task.CompletedTask;
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                start = panel.StartAtIndex(0);
                AwaitOutput(initialOutput, "初回の出力準備");
                AwaitViewerObservation(window, () => chart.IsVisible && Math.Abs(chart.ActualHeight - 220) < 0.5 && WidthMatches(chart.ActualWidth, PlaybackLaneMode.Beat7),
                    "初回Ready前の7鍵幅");
                initialOutput.Open();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(start, "旧曲の音声開始");
                PlaybackViewerPlayback? firstPlayback = panel.ViewerPlayback;
                Assert.IsNotNull(firstPlayback);
                clock.Advance(TimeSpan.FromSeconds(firstPosition));
                (PlaybackViewerScene Scene, PlaybackClockFrame Clock, PlaybackViewerFrameTiming Timing) firstFrame = AwaitViewerPresentation(view, "旧曲の譜面とBGAのシーン", (scene, position) =>
                    ReferenceEquals(scene.Playback, firstPlayback) && scene.Data is { IsSupported: true }
                    && scene.ReadBga is not null && Math.Abs(position.Position.TotalSeconds - firstPosition) < 0.001);
                BitmapSource original = AwaitViewerPixels(view, "旧曲のノーツと赤いBGA", pixels => BgaCenter(pixels) == Colors.Red);
                Assert.IsTrue(IsWhiteNote(ChartNotePixel(original, PlaybackLaneMode.Beat5, 1, firstPosition)));
                Assert.IsTrue(WidthMatches(firstFrame.Scene.ChartBounds.Width, PlaybackLaneMode.Beat5));
                Assert.AreEqual(240d, firstFrame.Scene.ChartBounds.Height, 0.5);
                Assert.AreEqual(240d, firstFrame.Scene.Settings.Skin.ViewHeight);
                object device = firstFrame.Timing.DeviceIdentity;
                nint handle = hwndHost.Handle;
                Assert.AreNotEqual(nint.Zero, handle);
                Assert.IsTrue(IsWindowVisible(handle));

                bool blackPresented = false;
                bool oldContentReturned = false;
                bool deviceChanged = false;
                bool hwndHidden = false;
                view.ViewerFramePresented += ObserveFrame;
                hwndHost.IsVisibleChanged += ObserveVisibility;
                try
                {
                    if (replacePlayer)
                    {
                        // 次曲の出力ゲートは交換先だけに渡し、新しいプレイヤーで開始したことも確認します。
                        ((ISettingsDialogPlaybackRuntimePort)panel).UsePlayerForNextPlayback(PlaybackPlayerKind.Internal,
                            () => CreatePlayer(nextOutput.Hold), supportsBmson: true);
                    }
                    start = view.RequestNextPlayback();
                    AwaitOutput(nextOutput, "次曲の出力準備");
                    (PlaybackViewerScene Scene, PlaybackClockFrame Clock, PlaybackViewerFrameTiming Timing) blackFrame = AwaitViewerPresentation(view, "次曲Ready前の黒枠", (scene, _) =>
                        scene.Playback is null && scene.Data is null && scene.ReadBga is null);
                    Assert.AreEqual(firstFrame.Scene.ChartBounds.Width, blackFrame.Scene.ChartBounds.Width, 0.5);
                    Assert.AreEqual(240d, blackFrame.Scene.ChartBounds.Height, 0.5);
                    Assert.AreEqual(240d, blackFrame.Scene.Settings.Skin.ViewHeight);
                    Assert.AreEqual(firstFrame.Scene.BgaBounds.Width, blackFrame.Scene.BgaBounds.Width, 0.5);
                    Assert.AreEqual(TimeSpan.Zero, blackFrame.Clock.Position);
                    Assert.IsNull(blackFrame.Scene.Info.Image);
                    Assert.IsNull(blackFrame.Scene.Notice.Image);
                    Assert.IsNull(blackFrame.Scene.SeekOverlay?.Latest);
                    var black = new SkinPixels(AwaitViewerPixels(view, "両枠の黒い提示画素"));
                    AssertBlackInterior(black, ViewerPixelBounds(view, chart));
                    AssertBlackInterior(black, ViewerPixelBounds(view, bga));
                    AssertVisibleHandle();

                    nextOutput.Open();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(start, "両抽出保留中の次曲音声開始");
                    TestUiDispatcherHost.AwaitPresentationOnDispatcher(Task.WhenAll(chartExtraction.Entered, bgaExtraction.Entered),
                        "譜面とBGAの両方が抽出を開始");
                    PlaybackViewerPlayback? nextPlayback = panel.ViewerPlayback;
                    Assert.IsNotNull(nextPlayback);
                    Assert.AreEqual(nextPath, nextPlayback.Chart.Path);
                    Assert.IsTrue(panel.IsPlaying);
                    ObserveNextFrame(hasChart: false, hasBga: false, "次曲Ready直後の新しい幅");
                    AssertVisibleHandle();

                    (bgaFirst ? bgaExtraction : chartExtraction).Open();
                    ObserveNextFrame(hasChart: !bgaFirst, hasBga: bgaFirst, "一方の抽出だけが完了した提示");
                    AssertVisibleHandle();

                    (bgaFirst ? chartExtraction : bgaExtraction).Open();
                    ObserveNextFrame(hasChart: true, hasBga: true, "譜面とBGAが揃った提示");
                    AssertVisibleHandle();
                    Assert.IsTrue(Volatile.Read(ref blackPresented));
                    Assert.IsFalse(Volatile.Read(ref oldContentReturned), "黒枠の提示後に旧曲の時計・譜面・BGAを再採用しました。");
                    Assert.IsFalse(Volatile.Read(ref deviceChanged), "曲替えのためにGPU資源を作り直しました。");
                    Assert.IsFalse(hwndHidden, "曲替えの途中で子HWNDを非表示にしました。");

                    void ObserveNextFrame(bool hasChart, bool hasBga, string stage)
                    {
                        (PlaybackViewerScene Scene, PlaybackClockFrame Clock, PlaybackViewerFrameTiming Timing) frame = AwaitViewerPresentation(view, stage, (scene, _) => ReferenceEquals(scene.Playback, nextPlayback)
                            && (hasChart ? scene.Data is { IsSupported: true } : scene.Data is null)
                            && (scene.ReadBga is not null) == hasBga);
                        Assert.IsTrue(WidthMatches(frame.Scene.ChartBounds.Width, PlaybackLaneMode.Beat14));
                        Assert.AreEqual(252d, frame.Scene.ChartBounds.Height, 0.5);
                        Assert.AreEqual(252d, frame.Scene.Settings.Skin.ViewHeight);
                        Assert.IsNull(frame.Scene.Notice.Image, "抽出の保留を譜面の失敗として表示しません。");
                        Color expectedBga = hasBga ? Colors.Blue : Colors.Black;
                        BitmapSource pixels = AwaitViewerPixels(view, stage, hasBga ? pixels => BgaCenter(pixels) == expectedBga : null);
                        Assert.AreEqual(expectedBga, BgaCenter(pixels));
                        Color note = ChartNotePixel(pixels, PlaybackLaneMode.Beat14, 3, 0);
                        if (hasChart)
                        {
                            Assert.IsTrue(IsWhiteNote(note), "次曲のノーツを実際に提示します。");
                            Assert.IsFalse(IsWhiteNote(ChartNotePixel(pixels, PlaybackLaneMode.Beat14, 1, 0)));
                        }
                        else
                        {
                            Assert.AreEqual(Colors.Black, note, "索引の完成までは譜面を描きません。");
                        }
                    }
                }
                finally
                {
                    hwndHost.IsVisibleChanged -= ObserveVisibility;
                    view.ViewerFramePresented -= ObserveFrame;
                }

                void ObserveFrame(PlaybackViewerScene scene, PlaybackClockFrame clockFrame, PlaybackViewerFrameTiming timing)
                {
                    if (!ReferenceEquals(timing.DeviceIdentity, device)) { Volatile.Write(ref deviceChanged, true); }
                    if (scene.Playback is null && scene.Data is null && scene.ReadBga is null)
                    {
                        Volatile.Write(ref blackPresented, true);
                    }
                    if (Volatile.Read(ref blackPresented) && (ReferenceEquals(scene.Playback, firstPlayback)
                        || ReferenceEquals(scene.Data, firstFrame.Scene.Data) || ReferenceEquals(scene.ReadBga, firstFrame.Scene.ReadBga)))
                    {
                        Volatile.Write(ref oldContentReturned, true);
                    }
                }

                void ObserveVisibility(object sender, DependencyPropertyChangedEventArgs change)
                {
                    if (change.NewValue is false) { hwndHidden = true; }
                }

                void AssertVisibleHandle()
                {
                    Assert.AreEqual(handle, hwndHost.Handle);
                    Assert.IsTrue(IsWindowVisible(handle));
                }
            }
            finally
            {
                initialOutput.Open();
                nextOutput.Open();
                chartExtraction.Open();
                bgaExtraction.Open();
                try { TestUiDispatcherHost.AwaitTaskOnDispatcher(start, "曲開始の回収"); }
                finally { ClosePanel(panel, view, previousDispatcher); }
            }

            void AwaitOutput(ViewerTransitionGate output, string stage) => TestUiDispatcherHost.AwaitPresentationOnDispatcher(
                TestUiDispatcherHost.AwaitNotificationAsync(output.Entered, start, stage), stage);

            bool WidthMatches(double actual, PlaybackLaneMode mode) =>
                Math.Abs(actual - new SkinProbe(mode, [], chartSettings).Width) < 0.5;

            Color BgaCenter(BitmapSource pixels)
            {
                Point sample = ViewerPixelPoint(view, bga, new Point(bga.ActualWidth / 2, bga.ActualHeight / 2));
                return ReadViewerPixel(pixels, (int)sample.X, (int)sample.Y);
            }

            Color ChartNotePixel(BitmapSource pixels, PlaybackLaneMode mode, int input, double position)
            {
                var lanes = new PlaybackChartViewerLanes(new PlaybackChartViewerPlacement(mode, chartSettings), chartSettings);
                PlaybackChartViewerLane lane = lanes.Lanes.Single(candidate => candidate.Input == input);
                double x = (chart.ActualWidth - lanes.Width) / 2 + lane.X + lane.Width / 2;
                double y = chart.ActualHeight - chartSettings.Skin.LiftDip
                    - (noteTime - position) * chartSettings.TimePixelsPerSecond - chartSettings.Skin.NoteThickness / 2;
                Point sample = ViewerPixelPoint(view, chart, new Point(x, y));
                return ReadViewerPixel(pixels, (int)sample.X, (int)sample.Y);
            }
        });

        ViewerPanelPlayer CreatePlayer(Func<Task> waitForOutput) => new(new RecordingPlayerSettingsGateway(),
            new AudioContractFixture.RecordingAudioPlaybackRuntime([])
            {
                InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult(),
                OutputReady = waitForOutput,
            }, path => new ViewerClockPlayer(path == firstPath ? first : next, clock.Read));

        static PlaybackDisplayData Display(PlaybackLaneMode mode, int input, double seconds) =>
            new(mode, 120, 120, [SkinTap(input, seconds)], [], []);

        static PlaybackBgaTimeline Timeline(string image) => new(true, [new(TimeSpan.Zero, image)], [], []);

        static bool IsWhiteNote(Color color) => color is { R: >= 180, G: >= 180, B: >= 180 };
    }

    /// <summary>9KEYSから非対応譜面へ切り替える間は旧寸法を保ち、採用時に7KEYSの通知枠を使います。</summary>
    /// <remarks>非対応の通知中も9KEYSを編集できます。その枠の寸法を変えても実際の通知枠は広がりません。</remarks>
    [TestMethod]
    public void NativeViewerUnsupportedChartUsesSevenKeyBoundsAfterPms()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string firstPath = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "transition-pms.pms", 120, 4);
        string nextPath = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "transition-unsupported.bms", 120, 4);
        PlaybackChart first = CreateChart(firstPath, "PMS", _ => ChartDisplay(PlaybackLaneMode.Popn9), "popn-9k");
        PlaybackChart next = CreateChart(nextPath, "非対応", _ => ChartDisplay(PlaybackLaneMode.Unsupported), "unsupported");
        var nextOutput = new ViewerTransitionGate();
        var clock = new ManualPlaybackTimestamp();
        int outputRequests = 0;
        var player = new ViewerPanelPlayer(new RecordingPlayerSettingsGateway(), new AudioContractFixture.RecordingAudioPlaybackRuntime([])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult(),
            OutputReady = () => Interlocked.Increment(ref outputRequests) == 1 ? Task.CompletedTask : nextOutput.Hold(),
        }, path => new ViewerClockPlayer(path == firstPath ? first : next, clock.Read));

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.TITLE_LARGE };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with
            {
                SeekDisplay = PlaybackViewerSeekDisplay.Standard,
                ShowBga = false,
                Skins = new()
                {
                    Keys7 = PlaybackViewerSkin.Default with { KeyWidth = 23, ViewHeight = 217 },
                    Keys9 = PlaybackViewerSkin.PopnDefault with { ViewHeight = 239 },
                },
            });
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings,
                [ChartTestValues.Empty() with { Path = firstPath }, ChartTestValues.Empty() with { Path = nextPath }]);
            var view = new PlaybackPanelView { DataContext = panel, ViewerAvailableHeight = 500 };
            var window = new Window { Content = view, Width = 900, Height = 540, ShowInTaskbar = false };
            var popup = (Popup)view.FindName("playerSettingsPopup");
            Task start = Task.CompletedTask;
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                scope.TrackPopup(popup);
                start = panel.StartAtIndex(0);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(start, "非対応へ移る前のPMS開始");
                (PlaybackViewerScene Scene, PlaybackClockFrame Clock, PlaybackViewerFrameTiming Timing) pms = AwaitViewerPresentation(view, "9KEYSで最初の曲を提示", (scene, _) => scene.Data is { LaneMode: PlaybackLaneMode.Popn9 });
                Assert.AreEqual(478d, pms.Scene.ChartBounds.Width, 0.5);
                Assert.AreEqual(239d, pms.Scene.ChartBounds.Height, 0.5);

                start = view.RequestNextPlayback();
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(TestUiDispatcherHost.AwaitNotificationAsync(nextOutput.Entered, start, "非対応譜面の出力準備"),
                    "非対応譜面の出力まで待機");
                (PlaybackViewerScene Scene, PlaybackClockFrame Clock, PlaybackViewerFrameTiming Timing) between = AwaitViewerPresentation(view, "非対応譜面のReady前", (scene, _) => scene.Playback is null && scene.Data is null);
                Assert.AreEqual(pms.Scene.ChartBounds.Width, between.Scene.ChartBounds.Width, 0.5);
                Assert.AreEqual(pms.Scene.ChartBounds.Height, between.Scene.ChartBounds.Height, 0.5);
                nextOutput.Open();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(start, "非対応譜面の音声開始");
                var notice = (TextBlock)view.FindName("viewerUnsupportedNotice");
                AwaitViewerNotice(notice, "非対応譜面の通知");
                (PlaybackViewerScene Scene, PlaybackClockFrame Clock, PlaybackViewerFrameTiming Timing) unsupported = AwaitViewerPresentation(view, "非対応の枠を提示", (scene, _) => scene.Data is { IsSupported: false }
                    && scene.Notice.Image is not null);
                // 7KEYSの保存済みの寸法で、白鍵4・黒鍵3・皿・区切り9・左右の注記欄。
                Assert.AreEqual(370d, unsupported.Scene.ChartBounds.Width, 0.5);
                Assert.AreEqual(217d, unsupported.Scene.ChartBounds.Height, 0.5);

                Click((Button)view.FindName("playerSettingsButton"));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(popup.IsOpen);
                var editor = (PlaybackChartViewerSettingsEditor)view.FindName("viewerSettingsEditor");
                var target = (ComboBox)editor.FindName("SkinMode");
                Assert.AreEqual("9KEYS", ((ComboBoxItem)target.SelectedItem).Content);
                TextBox width = ((PlaybackViewerNumberInput)editor.FindName("KeyWidth")).TextEditor;
                width.Text = "64";
                PressKey(width, Key.Enter);
                Assert.AreEqual(64d, settings.LoadViewerPreferences().Skins.Keys9.KeyWidth);
                TextBox height = ((PlaybackViewerNumberInput)editor.FindName("ViewHeight")).TextEditor;
                height.Text = "270";
                PressKey(height, Key.Enter);
                Assert.AreEqual(270d, settings.LoadViewerPreferences().Skins.Keys9.ViewHeight);

                TestUiDispatcherHost.ProcessQueuedPresentation();
                var chartFrame = (FrameworkElement)view.FindName("viewerChartFrame");
                Assert.AreEqual(370d, chartFrame.ActualWidth, 0.5);
                Assert.AreEqual(217d, chartFrame.ActualHeight, 0.5);
                (PlaybackViewerScene Scene, PlaybackClockFrame Clock, PlaybackViewerFrameTiming Timing) edited = AwaitViewerPresentation(view, "9KEYS編集後の非対応通知", (scene, _) => scene.Data is { IsSupported: false }
                    && scene.Notice.Image is not null);
                Assert.AreEqual(370d, edited.Scene.ChartBounds.Width, 0.5);
                Assert.AreEqual(217d, edited.Scene.ChartBounds.Height, 0.5);
                Assert.IsTrue(panel.IsPlaying && notice.IsVisible);
            }
            finally
            {
                popup.IsOpen = false;
                nextOutput.Open();
                try { TestUiDispatcherHost.AwaitTaskOnDispatcher(start, "非対応へ切り替える処理の回収"); }
                finally { ClosePanel(panel, view, previousDispatcher); }
            }
        });
    }

    private static void AssertBlackInterior(SkinPixels pixels, Int32Rect bounds)
    {
        Assert.IsTrue(bounds.Width > 2 && bounds.Height > 2);
        for (int y = bounds.Y + 1; y < bounds.Y + bounds.Height - 1; y++)
        {
            for (int x = bounds.X + 1; x < bounds.X + bounds.Width - 1; x++)
            {
                if (pixels.At(x, y) != 0) { Assert.Fail($"黒枠の内側 ({x}, {y}) に黒以外の画素があります。"); }
            }
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    private sealed class ViewerTransitionGate
    {
        private readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>処理が待合せに到達すると完了します。</summary>
        internal Task Entered => entered.Task;

        /// <summary>待合せへの到達を知らせ、解放によって完了するTaskを返します。</summary>
        internal Task Hold()
        {
            entered.TrySetResult();
            return release.Task;
        }

        /// <summary>到達前でも待合せを解放でき、後片付けでの再呼出しも受け付けます。</summary>
        internal void Open() => release.TrySetResult();
    }
}
