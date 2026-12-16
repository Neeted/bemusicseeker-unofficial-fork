using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
using Ribbit.BMS;
using static BeMusicSeeker.TestSupport.Components.PlaybackPanelTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaybackViewerPanelTests
{
    /// <summary>大型の実提示は別窓の背後でも時計に沿ってノーツとBGAを更新し、一時停止、リサイズ、画面内の重ね合わせの後も現在位置を描きます。曲替え・停止・終端では旧曲の面を残しません。</summary>
    [TestMethod]
    public void NativeViewerPresentsCurrentNotesAcrossResizePauseHideAndSongSwitch()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string firstPath = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "present-first.bms", 120, 4);
        string secondPath = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "present-second.bms", 120, 4);
        const double noteTime = 0.8;
        PlaybackChartViewerSettings noteSettings = SkinProbe.Settings with
        {
            Mode = PlaybackChartViewerMode.Time,
            Skin = SkinProbe.Settings.Skin with { NoteSkin = PlaybackChartViewerNoteSkin.Simple },
        };
        const string red = "present-red.png";
        const string blue = "present-blue.png";
        WriteBgaImage(workspace.GetPath(red), _ => Colors.Red);
        WriteBgaImage(workspace.GetPath(blue), _ => Colors.Blue);
        PlaybackChart MakeChart(string path, int lane) => CreateChart(path, path,
            _ => new PlaybackDisplayData(PlaybackLaneMode.Beat7, 120, 120, [SkinTap(lane, noteTime)], [], []),
            createBgaTimeline: _ => new PlaybackBgaTimeline(true,
                [new(TimeSpan.Zero, red), new(TimeSpan.FromSeconds(0.2), blue), new(TimeSpan.FromSeconds(0.4), red)], [], []));

        var clockSource = new ManualPlaybackTimestamp();
        PlaybackChart firstChart = MakeChart(firstPath, 1);
        PlaybackChart secondChart = MakeChart(secondPath, 3);
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult(),
        };
        Settings values = TestSettingsFactory.CreateIsolatedSettings();
        var player = new ViewerPanelPlayer(new SettingsPlayerSettingsGateway(() => values), runtime,
            path => new ViewerClockPlayer(path == firstPath ? firstChart : secondChart, clockSource.Read));

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.TITLE_LARGE };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with
            {
                Chart = new() { Mode = noteSettings.Mode, TimePixelsPerSecond = noteSettings.TimePixelsPerSecond, BeatPixelsPerBeat = noteSettings.BeatPixelsPerBeat },
                Skins = new() { Keys7 = noteSettings.Skin },
                ShowBga = true,
                BgaAspect = PlaybackViewerBgaAspect.Square,
                BgaPosition = PlaybackViewerBgaPosition.Right,
                SeekDisplay = PlaybackViewerSeekDisplay.Standard,
                OuterBackgroundTransparency = 0,
            });
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, [
                ChartTestValues.Empty() with { Path = firstPath },
                ChartTestValues.Empty() with { Path = secondPath },
            ]);
            var view = new PlaybackPanelView { DataContext = panel, ViewerAvailableHeight = 500 };
            var window = new Window { Content = view, Width = 760, Height = 570 };
            var chart = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
            var bga = (FrameworkElement)view.FindName("viewerBgaSurface");
            var hwndHost = (PlaybackViewerHwndHost)view.FindName("viewerHwndHost");
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                PlaybackViewerPlayback first = StartAt(0);
                AdvanceClock(0.10);
                BitmapSource earlier = At(first, 0.10, "最初のノーツ提示");
                AwaitBgaPixels(view, bga, "別窓を開く前の赤いBGA", [new(3, Colors.Red)]);
                view.ModalWindowVisibility = Visibility.Visible;
                AdvanceClock(0.18);
                BitmapSource later = At(first, 0.28, "別窓を開いて時計を進めた後の提示");
                AwaitBgaPixels(view, bga, "別窓の背後で更新した青いBGA", [new(3, Colors.Blue)]);
                Assert.IsTrue(IsWhiteNote(earlier, 1, 0.10));
                Assert.IsFalse(IsWhiteNote(earlier, 1, 0.28));
                Assert.IsTrue(IsWhiteNote(later, 1, 0.28));
                Assert.IsFalse(IsWhiteNote(later, 1, 0.10));
                Assert.AreNotEqual(nint.Zero, hwndHost.Handle);

                panel.TogglePause();
                Assert.IsTrue(panel.IsPaused);
                AdvanceClock(0.17);
                BitmapSource paused = At(first, 0.28, "一時停止中の提示");
                AwaitBgaPixels(view, bga, "一時停止中の青いBGA", [new(3, Colors.Blue)]);
                Assert.IsFalse(new SkinPixels(paused).DiffersFrom(new SkinPixels(later), ViewerPixelBounds(view, chart)));

                window.Width += 100;
                TestUiDispatcherHost.ProcessQueuedPresentation();
                BitmapSource resized = At(first, 0.28, "幅を変えた後の提示");
                Assert.IsGreaterThan(paused.PixelWidth, resized.PixelWidth);
                Assert.AreEqual(paused.PixelHeight, resized.PixelHeight);
                Assert.IsTrue(IsWhiteNote(resized, 1, 0.28));

                view.OverlayVisibility = Visibility.Visible;
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(ViewerViewport(view).IsVisible, "オーバーレイの背後でも大型パネルの占有領域を保ちます。");
                AssertViewerCaptureUnavailable(view, hwndHost);
                panel.TogglePause();
                AdvanceClock(0.18);
                view.OverlayVisibility = Visibility.Collapsed;
                TestUiDispatcherHost.ProcessQueuedPresentation();
                BitmapSource restored = At(first, 0.46, "別窓を開いたまま画面内の重ね合わせから復帰");
                AwaitBgaPixels(view, bga, "復帰時の現在位置の赤いBGA", [new(3, Colors.Red)]);
                view.ModalWindowVisibility = Visibility.Collapsed;
                Assert.IsTrue(IsWhiteNote(restored, 1, 0.46));
                Assert.IsFalse(IsWhiteNote(restored, 1, 0.28));

                PlaybackViewerPlayback second = StartAt(1);
                Assert.AreNotSame(first, second);
                BitmapSource switched = At(second, 0, "曲替え直後の新曲の提示");
                Assert.IsTrue(IsWhiteNote(switched, 3, 0));
                Assert.IsFalse(IsWhiteNote(switched, 1, 0));
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestStopPlayback(), "native-viewer-stop");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                AssertViewerCaptureUnavailable(view, hwndHost);

                At(StartAt(0), 0, "停止後の提示再開");
                int presented = 0;
                void CountPresentations(PlaybackViewerScene scene, PlaybackClockFrame clock, PlaybackViewerFrameTiming timing) =>
                    Interlocked.Increment(ref presented);
                view.ViewerFramePresented += CountPresentations;
                try
                {
                    Task firstClose = view.CloseNativeViewerAsync();
                    Task secondClose = view.CloseNativeViewerAsync();
                    Assert.AreSame(firstClose, secondClose);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(firstClose, "native-viewer-close");
                    int closedCount = Volatile.Read(ref presented);
                    view.OverlayVisibility = Visibility.Visible;
                    view.OverlayVisibility = Visibility.Collapsed;
                    window.Width += 20;
                    AwaitViewerObservation(window, () => true, "終端後のWPF表示");
                    AssertViewerCaptureUnavailable(view, hwndHost);
                    Assert.AreEqual(closedCount, Volatile.Read(ref presented), "資源回収の終端後にフレームを通知しません。");
                }
                finally
                {
                    view.ViewerFramePresented -= CountPresentations;
                }
            }
            finally
            {
                ClosePanel(panel, view, previousDispatcher);
            }

            void AdvanceClock(double seconds) => clockSource.Advance(TimeSpan.FromSeconds(seconds));

            PlaybackViewerPlayback StartAt(int row)
            {
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(row), "native-viewer-start");
                Assert.IsTrue(panel.IsPlaying);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                PlaybackViewerPlayback? playback = panel.ViewerPlayback;
                Assert.IsNotNull(playback);
                return playback;
            }

            BitmapSource At(PlaybackViewerPlayback playback, double seconds, string stage)
            {
                Assert.IsTrue(chart.IsVisible);
                double width = ViewerViewport(view).ActualWidth;
                AwaitViewerPresentation(view, stage, (scene, clock) =>
                    ReferenceEquals(playback, scene.Playback) && scene.Data is { IsSupported: true }
                    && Math.Abs(scene.Size.Width - width) < 0.5 && Math.Abs(scene.ChartBounds.Height - noteSettings.Skin.ViewHeight) < 0.5
                    && Math.Abs(clock.Position.TotalSeconds - seconds) < 0.001);
                return AwaitViewerPixels(view, stage);
            }

            bool IsWhiteNote(BitmapSource pixels, int input, double position)
            {
                var placement = new PlaybackChartViewerPlacement(PlaybackLaneMode.Beat7, noteSettings);
                var layout = new PlaybackChartViewerLanes(placement, noteSettings);
                PlaybackChartViewerLane lane = layout.Lanes.Single(item => item.Input == input);
                double x = (chart.ActualWidth - layout.Width) / 2 + lane.X + lane.Width / 2;
                double y = chart.ActualHeight - noteSettings.Skin.LiftDip
                    - (noteTime - position) * noteSettings.TimePixelsPerSecond - noteSettings.Skin.NoteThickness / 2;
                Point point = ViewerPixelPoint(view, chart, new Point(x, y));
                return ReadViewerPixel(pixels, (int)point.X, (int)point.Y) is { R: >= 180, G: >= 180, B: >= 180 };
            }
        });
    }

    /// <summary>外側だけに背景の0/50/100%を混ぜ、INFOの開閉を同じ実提示へ反映します。</summary>
    [TestMethod]
    public void NativeViewerCompositesOuterBackgroundAndInfo()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "present-info.bms", 120, 4);
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.TITLE_LARGE };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with { ShowBga = false, SeekDisplay = PlaybackViewerSeekDisplay.Standard });
            PlaybackPanelViewModel panel = CreateViewerPanel(PlaybackPracticeTestSupport.CreatePlayer(), settings,
                ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel, ViewerAvailableHeight = 630 };
            var window = new Window { Content = view, Width = 1000, Height = 650 };
            var popup = (Popup)view.FindName("playerSettingsPopup");
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                scope.TrackPopup(popup);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "native-info-start");
                panel.TogglePause();
                Assert.IsTrue(panel.IsPaused);
                var source = (Image)view.FindName("gridBMSPlayerImage");
                var chart = (FrameworkElement)view.FindName("viewerChartFrame");
                var info = (FrameworkElement)view.FindName("viewerInfoText");
                byte[] color = [50, 100, 200, 255];
                var sample = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, color, 4);
                sample.Freeze();
                source.Source = sample;
                FrameworkElement viewport = ViewerViewport(view);
                TestUiDispatcherHost.ProcessQueuedPresentation();

                CaptureBackground(0, Colors.Black);
                CaptureBackground(50, Color.FromRgb(100, 50, 25));
                BitmapSource beforeInfo = CaptureBackground(100, Color.FromRgb(200, 100, 50));
                Click((Button)view.FindName("playerSettingsButton"));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(popup.IsOpen);
                var infoButton = (Button)view.FindName("playerInfoButton");
                Assert.IsTrue(infoButton.IsEnabled);
                Click(infoButton);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(info.IsVisible);
                Int32Rect infoArea = ViewerPixelBounds(view, info);
                AwaitViewerPresentation(view, "INFOを表示して提示", (scene, _) => scene.Info.Image is not null);
                BitmapSource withInfo = AwaitViewerPixels(view, "INFOの提示画素");
                var withoutText = new SkinPixels(beforeInfo);
                Assert.IsTrue(new SkinPixels(withInfo).HasLightText(infoArea), "INFOの領域に明色の文字が現れます。");
                Point shaded = ViewerPixelPoint(view, info, new Point(2, 2));
                AssertViewerColor(Color.FromRgb(160, 80, 40), ReadViewerPixel(withInfo, (int)shaded.X, (int)shaded.Y));
                Assert.AreEqual(ReadViewerPixel(beforeInfo, 20, 30), ReadViewerPixel(withInfo, 20, 30));
                Click(infoButton);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                AwaitViewerPresentation(view, "INFOを閉じて提示", (scene, _) => scene.Info.Image is null);
                Assert.IsFalse(new SkinPixels(AwaitViewerPixels(view, "INFOを閉じた後の画素")).DiffersFrom(withoutText, infoArea));

                BitmapSource CaptureBackground(int transparency, Color expected)
                {
                    panel.CommitViewerPreferences(panel.ViewerPreferences with { OuterBackgroundTransparency = transparency });
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    AwaitViewerPresentation(view, $"背景を{transparency}%に変更", (scene, _) =>
                        scene.BackgroundOpacity == transparency / 100d && scene.Data is not null);
                    BitmapSource image = AwaitViewerPixels(view, $"外側の背景{transparency}%");
                    Point outer = ViewerPixelPoint(view, viewport, new Point(20, 30));
                    Point padding = ViewerPixelPoint(view, chart, new Point(4, 30));
                    AssertViewerColor(expected, ReadViewerPixel(image, (int)outer.X, (int)outer.Y));
                    Assert.AreEqual(Colors.Black, ReadViewerPixel(image, (int)padding.X, (int)padding.Y),
                        "外側の透明度を変えても譜面枠の下地を黒に保ちます。");
                    return image;
                }
            }
            finally
            {
                popup.IsOpen = false;
                ClosePanel(panel, view, previousDispatcher);
            }
        });
    }

    private static void AssertViewerCaptureUnavailable(PlaybackPanelView view, PlaybackViewerHwndHost hwndHost)
    {
        Assert.IsFalse(hwndHost.IsVisible);
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            TestUiDispatcherHost.AwaitPresentationOnDispatcher(view.CaptureViewerFrameAsync(), "停止中の採取"));
    }

    private static (PlaybackViewerScene Scene, PlaybackClockFrame Clock, PlaybackViewerFrameTiming Timing) AwaitViewerPresentation(
        PlaybackPanelView view, string stage,
        Func<PlaybackViewerScene, PlaybackClockFrame, bool> condition)
    {
        var reached = new TaskCompletionSource<(PlaybackViewerScene Scene, PlaybackClockFrame Clock, PlaybackViewerFrameTiming Timing, bool UiThread)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher ui = view.Dispatcher;
        void OnPresented(PlaybackViewerScene scene, PlaybackClockFrame clock, PlaybackViewerFrameTiming timing)
        {
            if (condition(scene, clock))
            {
                reached.TrySetResult((scene, clock, timing, ui.CheckAccess()));
            }
        }

        view.ViewerFramePresented += OnPresented;
        try
        {
            TestUiDispatcherHost.AwaitPresentationOnDispatcher(reached.Task, stage);
            (PlaybackViewerScene Scene, PlaybackClockFrame Clock, PlaybackViewerFrameTiming Timing, bool UiThread) frame = reached.Task.GetAwaiter().GetResult();
            Assert.IsFalse(frame.UiThread, "DXGIの提示通知はWPF Dispatcherから独立しています。");
            Assert.IsTrue(frame.Timing.DrawStarted > 0 && frame.Timing.PresentCompleted >= frame.Timing.DrawStarted);
            Assert.IsTrue(frame.Timing.ClockQpc > 0);
            return (frame.Scene, frame.Clock, frame.Timing);
        }
        finally
        {
            view.ViewerFramePresented -= OnPresented;
        }
    }

    private static BitmapSource AwaitViewerPixels(PlaybackPanelView view, string stage, Func<BitmapSource, bool>? matches = null)
    {
        var limit = TimeSpan.FromSeconds(15);
        long start = Stopwatch.GetTimestamp();
        TestUiDispatcherHost.ProcessQueuedPresentation();
        TimeSpan remaining = limit - Stopwatch.GetElapsedTime(start);
        while (remaining > TimeSpan.Zero)
        {
            Task<BitmapSource> capture = view.CaptureViewerFrameAsync();
            try
            {
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(capture, stage, remaining);
                BitmapSource image = capture.GetAwaiter().GetResult();
                Assert.IsTrue(image.IsFrozen);
                if (matches?.Invoke(image) ?? true)
                {
                    return image;
                }
            }
            catch (OperationCanceledException) when (capture.IsCanceled)
            {
                // 索引の到着やINFOの更新で表示が置き換わる場合だけ、最新の要求で採取します。
            }

            remaining = limit - Stopwatch.GetElapsedTime(start);
        }

        throw new TimeoutException(stage + "の提示画素を観測できません。");
    }

    private static FrameworkElement ViewerViewport(PlaybackPanelView view) => (FrameworkElement)view.FindName("gridInternalPlayerHost");

    private static Point ViewerPixelPoint(PlaybackPanelView view, FrameworkElement element, Point point)
    {
        FrameworkElement viewport = ViewerViewport(view);
        Point position = element.TranslatePoint(point, viewport);
        DpiScale dpi = VisualTreeHelper.GetDpi(viewport);
        return new Point(position.X * dpi.DpiScaleX, position.Y * dpi.DpiScaleY);
    }

    private static Int32Rect ViewerPixelBounds(PlaybackPanelView view, FrameworkElement element)
    {
        FrameworkElement viewport = ViewerViewport(view);
        Point upperLeft = ViewerPixelPoint(view, element, new Point(0, 0));
        Point lowerRight = ViewerPixelPoint(view, element, new Point(element.ActualWidth, element.ActualHeight));
        DpiScale dpi = VisualTreeHelper.GetDpi(viewport);
        int left = Math.Max(0, (int)Math.Ceiling(upperLeft.X));
        int top = Math.Max(0, (int)Math.Ceiling(upperLeft.Y));
        int right = (int)Math.Floor(Math.Min(lowerRight.X, viewport.ActualWidth * dpi.DpiScaleX));
        int bottom = (int)Math.Floor(Math.Min(lowerRight.Y, viewport.ActualHeight * dpi.DpiScaleY));
        return new Int32Rect(left, top, right - left, bottom - top);
    }

    private static void AssertViewerColor(Color expected, Color actual)
    {
        Assert.IsTrue(Math.Abs(expected.R - actual.R) <= 1 && Math.Abs(expected.G - actual.G) <= 1
            && Math.Abs(expected.B - actual.B) <= 1, $"期待色={expected}、実画素={actual}。");
    }

    private static Color ReadViewerPixel(BitmapSource pixels, int x, int y)
    {
        byte[] bgr = new byte[4];
        pixels.CopyPixels(new Int32Rect(x, y, 1, 1), bgr, 4, 0);
        return Color.FromRgb(bgr[2], bgr[1], bgr[0]);
    }
}
