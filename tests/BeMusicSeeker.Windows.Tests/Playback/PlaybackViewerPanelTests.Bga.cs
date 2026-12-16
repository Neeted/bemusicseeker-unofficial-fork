using System.Collections;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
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
using Resources = BeMusicSeeker.Properties.Resources;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaybackViewerPanelTests
{
    /// <summary>
    /// 実再生パネルでBMSの静止画・動画とbmsonの元アルファを合成し、シークやA–B反復で現在位置の素材を表示します。
    /// 左右交換と幅の変更後も譜面とBGAは実際の提示で接し、非表示・曲替え・停止で不要な動画ファイルが解放されます。
    /// </summary>
    /// <remarks>音声fixtureは実音源セッションを開かないため、音源の復号と先読みを置換します。譜面解析、再生時計、シーク入力、動画復号、DXGIバックバッファーへの描画と提示は製品経路です。</remarks>
    [TestMethod]
    public void BgaCompositesInPlaybackPanelAndClearsOnHideSwitchAndStop()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string video = workspace.GetPath("index-mpeg1.m1v");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "video", "index-mpeg1.m1v"), video);
        string bmsPath = workspace.GetPath("layers.bms");
        string bmsonPath = workspace.GetPath("layers.bmson");
        File.WriteAllText(bmsPath, """
            #PLAYER 1
            #TITLE BMS BGA
            #BPM 120
            #WAV01 tone.wav
            #BMP01 bms-base.png
            #BMP02 bms-layer.png
            #BMP03 bms-upper.png
            #BMP04 index-mpeg1.m1v
            #00004:01
            #00007:02
            #0000A:03
            #00107:04
            #00207:02
            #0020A:04
            #00311:01
            """);
        File.WriteAllText(bmsonPath, """
            {
              "version": "1.0.0",
              "info": {"title":"bmson BGA", "init_bpm":120, "resolution":240},
              "lines": [{"y":0}, {"y":960}, {"y":1920}],
              "sound_channels": [{"name":"tone.wav", "notes":[{"x":1, "y":2880}]}],
              "bga": {
                "bga_header": [{"id":1,"name":"bmson-base.png"}, {"id":2,"name":"bmson-layer.png"}],
                "bga_events": [{"y":960,"id":1}],
                "layer_events": [{"y":960,"id":2}, {"y":1920,"id":1}]
              }
            }
            """);
        Settings values = TestSettingsFactory.CreateIsolatedSettings();
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult(),
        };
        var player = new ViewerPanelPlayer(new SettingsPlayerSettingsGateway(() => values), runtime,
            path => new ViewerClockPlayer(PlaybackChart.Load(path)));

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            var nearBlack = Color.FromRgb(1, 1, 1);
            WriteBgaImage(workspace.GetPath("bms-base.png"), _ => Colors.Red);
            WriteBgaImage(workspace.GetPath("bms-layer.png"), band => band switch
            {
                1 => nearBlack,
                2 => Color.FromArgb(128, 0, 255, 255),
                3 => Colors.Lime,
                7 => Colors.Orange,
                _ => Colors.Black,
            });
            WriteBgaImage(workspace.GetPath("bms-upper.png"), band => band == 3 ? Colors.Blue : Colors.Black);
            WriteBgaImage(workspace.GetPath("bmson-base.png"), _ => Color.FromArgb(128, 0, 0, 255));
            WriteBgaImage(workspace.GetPath("bmson-layer.png"), band => band switch
            {
                0 => Colors.Black,
                1 => Color.FromArgb(128, 255, 255, 0),
                _ => Colors.Transparent,
            });

            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.TITLE_LARGE };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with
            {
                ShowBga = true,
                BgaAspect = PlaybackViewerBgaAspect.Square,
                BgaPosition = PlaybackViewerBgaPosition.Right,
                SeekDisplay = PlaybackViewerSeekDisplay.Standard,
            });
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, [
                ChartTestValues.Empty() with { Path = bmsPath },
                ChartTestValues.Empty(ChartFileKind.Bmson) with { Path = bmsonPath },
            ]);
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 760, Height = 570, ShowInTaskbar = false, UseLayoutRounding = true };
            var bga = (FrameworkElement)view.FindName("viewerBgaSurface");
            var chart = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
            var popup = (Popup)view.FindName("playerSettingsPopup");

            double HorizontalPosition(FrameworkElement surface) => surface.TranslatePoint(new Point(), view).X;

            void CheckPresentedSeam(bool bgaOnLeft)
            {
                double width = ViewerViewport(view).ActualWidth;
                PlaybackViewerScene scene = AwaitViewerPresentation(view, "左右の枠を現在の幅で提示", (current, _) =>
                    current.Size.Width == width && current.ChartBounds.Width > 0 && current.BgaBounds.Width > 0
                    && (current.BgaBounds.Left < current.ChartBounds.Left) == bgaOnLeft).Scene;
                (Rect left, Rect right) = bgaOnLeft ? (scene.BgaBounds, scene.ChartBounds) : (scene.ChartBounds, scene.BgaBounds);
                Assert.AreEqual(left.Right * scene.Dpi.DpiScaleX, right.Left * scene.Dpi.DpiScaleX, 0.00001,
                    "提示した譜面枠とBGA枠の間に隙間も重複もありません。");
            }

            void StartPausedAt(int row, double position)
            {
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(row), "bga-start");
                Assert.IsTrue(panel.IsPlaying);
                Assert.AreEqual(row == 0 ? bmsPath : bmsonPath, panel.ViewerPlayback?.Chart.Path);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "bga-pause");
                SeekPausedTo(position);
            }

            void SeekPausedTo(double position)
            {
                Assert.IsTrue(panel.IsPaused);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var slider = (Slider)view.FindName("sliderPlayer");
                try
                {
                    AwaitViewerObservation(window, () => slider.IsEnabled && slider.Maximum >= position, "BGA表示中のシーク受付");
                }
                catch (TimeoutException failure)
                {
                    throw new AssertFailedException(
                        $"シーク先={position}、スライダー上限={slider.Maximum} 秒、パネル={panel.CurrentlyPlayingDuration}、"
                        + $"実プレイヤー={player.Duration}、ビュー時計={panel.ViewerPlayback?.Duration}。", failure);
                }
                slider.SetCurrentValue(Slider.ValueProperty, position);
                Assert.AreEqual(position, panel.CurrentlyPlayingTime.TotalSeconds, 0.0001);
                Assert.IsTrue(panel.IsPaused);
            }

            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                scope.TrackPopup(popup);
                BgaSample[] stillImage = [
                    new(0, Colors.Red), new(1, nearBlack), new(2, Color.FromRgb(127, 128, 128), 1),
                    new(3, Colors.Blue), new(7, Colors.Orange),
                ];
                StartPausedAt(0, 0.06);
                AwaitBgaPixels(view, bga, "BMS静止画の黒抜き・元アルファ・上層", stillImage);

                // 25fpsの番号付き素材を別々のフレームで止め、前の動画の画素では通らないようにします。
                // 第1フレームは帯0、第2フレームは帯1が明帯（128以上）。純黒の帯7がどちらも下層を隠します。
                const int brightBandTolerance = 127;
                SeekPausedTo(2.06);
                AwaitBgaPixels(view, bga, "BMSの07動画", [new(0, Colors.White, brightBandTolerance), new(7, Colors.Black)]);
                SeekPausedTo(4.10);
                BgaSample[] upperMovie = [new(0, Colors.Black), new(1, Colors.White, brightBandTolerance), new(7, Colors.Black)];
                AwaitBgaPixels(view, bga, "BMSの0A動画", upperMovie);
                Assert.IsFalse(CanOpenBgaVideoExclusively(video), "復号中の動画は読取ハンドルを保持します。");

                Click((Button)view.FindName("playerSettingsButton"));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(popup.IsOpen);
                var editor = (PlaybackChartViewerSettingsEditor)view.FindName("viewerSettingsEditor");
                var aspectRatio = (ComboBox)editor.FindName("BgaAspectRatio");
                SelectChoice(aspectRatio, "16:9");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(chart.IsVisible && bga.IsVisible);
                Assert.IsTrue(HorizontalPosition(chart) < HorizontalPosition(bga), "左右交換前は譜面が左に表示されます。");
                Assert.AreEqual(16d / 9, bga.ActualWidth / bga.ActualHeight, 0.02, "BgaAspectのWidescreenでBGA枠が16:9になります（D9）。");
                CheckPresentedSeam(bgaOnLeft: false);

                var position = (ComboBox)editor.FindName("BgaPosition");
                SelectChoice(position, Resources.Playback_viewer_position_left);
                Assert.AreEqual(PlaybackViewerBgaAspect.Widescreen, settings.LoadViewerPreferences().BgaAspect);
                Assert.AreEqual(PlaybackViewerBgaPosition.Left, settings.LoadViewerPreferences().BgaPosition);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(chart.IsVisible && bga.IsVisible);
                Assert.IsTrue(HorizontalPosition(bga) < HorizontalPosition(chart), "左右交換後はBGAが左に表示されます。");
                double previousWidth = ViewerViewport(view).ActualWidth;
                window.Width += 17;
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreNotEqual(previousWidth, ViewerViewport(view).ActualWidth, "幅を変更した再生面を確認します。");
                CheckPresentedSeam(bgaOnLeft: true);

                var checkbox = (CheckBox)editor.FindName("viewerShowBga");
                var toggle = (IToggleProvider)new CheckBoxAutomationPeer(checkbox).GetPattern(PatternInterface.Toggle);
                Assert.AreEqual(ToggleState.On, toggle.ToggleState);
                toggle.Toggle();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(bga.IsVisible);
                AwaitViewerObservation(window, () => CanOpenBgaVideoExclusively(video), "BGAを消した後の動画回収");
                toggle.Toggle();
                popup.IsOpen = false;
                AwaitBgaPixels(view, bga, "表示を戻した後の同じ曲内位置", upperMovie);
                Assert.IsFalse(CanOpenBgaVideoExclusively(video), "BGAの再表示にも動画が開かれます。");

                StartPausedAt(1, 0.06);
                AwaitViewerObservation(window, () => CanOpenBgaVideoExclusively(video), "曲替え後の動画回収");
                SeekPausedTo(2.06);
                AssertBmsonBgaDuringPractice(view, panel, popup, bga);

                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestStopPlayback(), "bga-stop");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(bga.IsVisible);

                StartPausedAt(0, 4.10);
                AwaitBgaPixels(view, bga, "ファイル変更向け停止の前の動画", upperMovie);
                Assert.IsFalse(CanOpenBgaVideoExclusively(video));
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StopPlaybackForMutationAsync(), "bga-stop-for-mutation");
                Assert.IsTrue(CanOpenBgaVideoExclusively(video), "停止の完了直後に変更対象の動画を開けます。");
            }
            finally
            {
                popup.IsOpen = false;
                ClosePanel(panel, view, previousDispatcher);
            }
        });
    }

    /// <summary>譜面の抽出・索引が失敗しても通知とBGAを提示し、設定変更やシークで再抽出しません。BGAだけの失敗では譜面とシークが動きます。</summary>
    [TestMethod]
    [DataRow(ViewerPreparationFault.ChartExtraction)]
    [DataRow(ViewerPreparationFault.ChartIndex)]
    [DataRow(ViewerPreparationFault.BgaExtraction)]
    public void ViewerPreparationKeepsHealthyOutputWhenTheOtherFails(ViewerPreparationFault failure)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "viewer-preparation.bms", 120, 4);
        const string firstImage = "first.png";
        const string secondImage = "second.png";
        const double noteTime = 1.4;
        const double firstSeek = 0.10;
        const double secondSeek = 1.15;
        int chartExtractions = 0;
        int collectionFailures = 0;
        int bgaExtractions = 0;
        PlaybackDisplayData display = ChartDisplay(PlaybackLaneMode.Beat7) with { Notes = [SkinTap(1, noteTime)] };
        PlaybackChart chart = CreateChart(path, "viewer preparation", _ =>
        {
            Interlocked.Increment(ref chartExtractions);
            return failure switch
            {
                ViewerPreparationFault.ChartExtraction => throw new InvalidOperationException("譜面抽出の故障"),
                ViewerPreparationFault.ChartIndex => display with
                {
                    Measures = new FaultingViewerMeasures(() => Interlocked.Increment(ref collectionFailures)),
                },
                _ => display,
            };
        }, createBgaTimeline: _ =>
        {
            Interlocked.Increment(ref bgaExtractions);
            if (failure == ViewerPreparationFault.BgaExtraction)
            {
                throw new InvalidOperationException("BGA抽出の故障");
            }
            return new PlaybackBgaTimeline(true, [new(TimeSpan.Zero, firstImage), new(TimeSpan.FromSeconds(1), secondImage)], [], []);
        });
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult(),
        };
        var clockSource = new ManualPlaybackTimestamp();
        Settings values = TestSettingsFactory.CreateIsolatedSettings();
        var player = new ViewerPanelPlayer(new SettingsPlayerSettingsGateway(() => values), runtime,
            _ => new ViewerClockPlayer(chart, clockSource.Read));

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            WriteBgaImage(workspace.GetPath(firstImage), _ => Colors.Red);
            WriteBgaImage(workspace.GetPath(secondImage), _ => Colors.Blue);
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.TITLE_LARGE };
            PlaybackChartViewerSettings chartSettings = SkinProbe.Settings with
            {
                Mode = PlaybackChartViewerMode.Time,
                Skin = SkinProbe.Settings.Skin with { NoteSkin = PlaybackChartViewerNoteSkin.Simple },
            };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with
            {
                Chart = new() { Mode = chartSettings.Mode, TimePixelsPerSecond = chartSettings.TimePixelsPerSecond, BeatPixelsPerBeat = chartSettings.BeatPixelsPerBeat },
                Skins = new() { Keys7 = chartSettings.Skin },
                ShowBga = true,
                SeekDisplay = PlaybackViewerSeekDisplay.Standard,
                BgaAspect = PlaybackViewerBgaAspect.Square,
                BgaPosition = PlaybackViewerBgaPosition.Right,
            });
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel, ViewerAvailableHeight = 500 };
            var window = new Window { Content = view, Width = 760, Height = 570 };
            var bga = (FrameworkElement)view.FindName("viewerBgaSurface");
            var chartSurface = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
            var notice = (TextBlock)view.FindName("viewerFailureNotice");
            var slider = (Slider)view.FindName("sliderPlayer");

            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "再生面準備試験の曲開始");
                PlaybackViewerPlayback? adopted = panel.ViewerPlayback;
                Assert.IsNotNull(adopted);
                Assert.AreSame(chart, adopted.Chart);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "再生面準備試験の一時停止");
                Assert.IsTrue(panel.IsPaused);
                AwaitViewerObservation(window, () => slider.IsEnabled && slider.Maximum >= secondSeek, "再生面準備試験のシーク受付");

                SetSeekPosition(slider, adopted, firstSeek);
                if (failure == ViewerPreparationFault.BgaExtraction)
                {
                    BitmapSource before = CaptureHealthyChart(firstSeek);
                    SetSeekPosition(slider, adopted, secondSeek);
                    BitmapSource after = CaptureHealthyChart(secondSeek);

                    var lanes = new PlaybackChartViewerLanes(new PlaybackChartViewerPlacement(PlaybackLaneMode.Beat7, chartSettings), chartSettings);
                    PlaybackChartViewerLane lane = lanes.Lanes.Single(item => item.Input == 1);
                    double x = (chartSurface.ActualWidth - lanes.Width) / 2 + lane.X + lane.Width / 2;
                    double y = chartSurface.ActualHeight - chartSettings.Skin.LiftDip
                        - (noteTime - secondSeek) * chartSettings.TimePixelsPerSecond - chartSettings.Skin.NoteThickness / 2;
                    Point pixel = ViewerPixelPoint(view, chartSurface, new Point(x, y));
                    Assert.IsFalse(IsNote(before, pixel));
                    Assert.IsTrue(IsNote(after, pixel), "BGA抽出に失敗しても、シーク後の譜面にノーツが現れます。");
                    Assert.IsFalse(notice.IsVisible);
                }
                else
                {
                    AwaitViewerNotice(notice, "譜面準備の失敗通知");
                    AwaitViewerPresentation(view, "譜面準備の失敗通知を提示", (scene, frame) =>
                        ReferenceEquals(scene.Playback, adopted) && scene.Notice.Image is not null && scene.ReadBga is not null
                        && scene.Data is null && frame.Position == TimeSpan.FromSeconds(firstSeek));
                    Assert.IsTrue(new SkinPixels(AwaitViewerPixels(view, "譜面準備の失敗通知の画素"))
                        .HasLightText(ViewerPixelBounds(view, notice)));

                    AwaitBgaPixels(view, bga, "譜面失敗後の先頭BGA", [new(3, Colors.Red)]);
                    SetSeekPosition(slider, adopted, secondSeek);
                    AwaitBgaPixels(view, bga, "譜面失敗後にシークしたBGA", [new(3, Colors.Blue)]);
                    panel.CommitViewerPreferences(panel.ViewerPreferences with { BgaPosition = PlaybackViewerBgaPosition.Left });
                    AwaitViewerPresentation(view, "BGAの左右交換", (scene, frame) =>
                        ReferenceEquals(scene.Playback, adopted) && scene.BgaBounds.Left < scene.ChartBounds.Left
                        && frame.Position == TimeSpan.FromSeconds(secondSeek));
                    AwaitBgaPixels(view, bga, "左右交換先のBGA", [new(3, Colors.Blue)]);
                    SetSeekPosition(slider, adopted, firstSeek);
                    AwaitBgaPixels(view, bga, "左右交換後に戻したBGA", [new(3, Colors.Red)]);
                    Assert.IsTrue(notice.IsVisible);
                }

                Assert.IsTrue(panel.IsPaused);

                BitmapSource CaptureHealthyChart(double position)
                {
                    AwaitViewerPresentation(view, "BGA抽出失敗後の譜面を提示", (scene, frame) =>
                        ReferenceEquals(scene.Playback, adopted) && scene.Data is { IsSupported: true } && scene.ReadBga is null
                        && Math.Abs(scene.ChartBounds.Height - chartSettings.Skin.ViewHeight) < 0.5
                        && frame.Position == TimeSpan.FromSeconds(position));
                    return AwaitViewerPixels(view, "BGA抽出失敗後の譜面画素");
                }

                static bool IsNote(BitmapSource pixels, Point point) =>
                    ReadViewerPixel(pixels, (int)point.X, (int)point.Y) is { R: >= 180, G: >= 180, B: >= 180 };
            }
            finally
            {
                ClosePanel(panel, view, previousDispatcher);
            }
        });

        Assert.AreEqual(1, Volatile.Read(ref chartExtractions), "同じ曲の譜面を一度だけ抽出します。");
        Assert.AreEqual(1, Volatile.Read(ref bgaExtractions), "同じ曲のBGAを一度だけ抽出します。");
        Assert.AreEqual(failure == ViewerPreparationFault.ChartIndex ? 1 : 0, Volatile.Read(ref collectionFailures),
            "索引の故障は抽出結果を実際に列挙した段階で起きます。");
    }

    /// <summary>同一曲の表示準備に注入する故障位置です。</summary>
    public enum ViewerPreparationFault
    {
        ChartExtraction,
        ChartIndex,
        BgaExtraction,
    }

    private sealed class FaultingViewerMeasures(Action onFault) : IReadOnlyList<PlaybackMeasureLine>
    {
        public int Count => 2;

        public PlaybackMeasureLine this[int index]
        {
            get
            {
                if (index == 0) { return new PlaybackMeasureLine(0, SkinPoint(0)); }
                if (index != 1) { throw new ArgumentOutOfRangeException(nameof(index)); }
                onFault();
                throw new InvalidOperationException("小節線の索引作成中の故障");
            }
        }

        public IEnumerator<PlaybackMeasureLine> GetEnumerator()
        {
            for (int index = 0; index < Count; index++)
            {
                yield return this[index];
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static void AssertBmsonBgaDuringPractice(PlaybackPanelView view, PlaybackPanelViewModel panel,
        Popup popup, FrameworkElement bga)
    {
        var loopStart = TimeSpan.FromSeconds(2);
        var loopEnd = TimeSpan.FromSeconds(4);
        BgaSample[] startImage = [
            new(0, Colors.Black), new(1, Color.FromRgb(128, 128, 64), 1), new(7, Color.FromRgb(0, 0, 128)),
        ];
        // Bの位置ではアルファ128の青を二枚重ねます。AからBの直前までは別の絵が続きます。
        var layeredBlue = Color.FromRgb(0, 0, 192);
        BgaSample[] endImage = [new(0, layeredBlue, 1), new(7, layeredBlue, 1)];
        AwaitBgaPixels(view, bga, "bmsonの黒と各層の元アルファ", startImage);

        void Invoke(string buttonName)
        {
            var button = (Button)view.FindName(buttonName);
            ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
            TestUiDispatcherHost.ProcessQueuedBackground();
            TestUiDispatcherHost.ProcessQueuedPresentation();
        }

        void Jump(string buttonName, TimeSpan position, BgaSample[] samples, string stage)
        {
            Invoke(buttonName);
            Assert.AreEqual(position, panel.CurrentlyPlayingTime);
            Assert.IsTrue(panel.IsPaused);
            AwaitBgaPixels(view, bga, stage, samples);
        }

        Invoke("playerSettingsButton");
        Assert.IsTrue(popup.IsOpen);
        Jump("playerPracticeNextMeasureButton", loopEnd, endImage, "bmsonの次小節のBGA");
        Jump("playerPracticePreviousMeasureButton", loopStart, startImage, "bmsonの前小節のBGA");
        Invoke("playerPracticeSetAButton");
        Invoke("playerPracticeNextMeasureButton");
        Invoke("playerPracticeSetBButton");

        var loop = (CheckBox)view.FindName("playerPracticeLoopCheckBox");
        ((IToggleProvider)new ToggleButtonAutomationPeer(loop)).Toggle();
        TestUiDispatcherHost.ProcessQueuedPresentation();
        Assert.AreEqual(true, loop.IsChecked);
        Assert.IsTrue(panel.IsPaused);
        Assert.AreEqual(loopEnd, panel.CurrentlyPlayingTime);
        popup.IsOpen = false;
        TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "bga-resume-at-loop-end");
        AwaitBgaPixels(view, bga, "bmsonのA–B反復で折り返した後のBGA", startImage, clockMatches: () =>
        {
            TimeSpan position = panel.CurrentlyPlayingTime;
            return panel.IsPlaying && position >= loopStart && position < loopEnd;
        });
    }

    private readonly record struct BgaSample(int Band, Color Color, int Tolerance = 0);

    private static void AwaitBgaPixels(PlaybackPanelView view, FrameworkElement surface, string stage, BgaSample[] samples,
        Func<bool>? clockMatches = null)
    {
        Assert.IsTrue(surface.IsVisible);
        string? actual = null;
        try
        {
            AwaitViewerPixels(view, stage, observed =>
            {
                // 縦横比2:1の素材と、上下に残る余白から提示済みの物理画素を採取します。
                double width = Math.Min(surface.ActualWidth, surface.ActualHeight * 2);
                double left = (surface.ActualWidth - width) / 2;
                Color[] pixels = samples.Select(sample =>
                {
                    Point point = ViewerPixelPoint(view, surface,
                        new Point(left + width * (sample.Band + 0.5) / 8, surface.ActualHeight / 2));
                    return ReadViewerPixel(observed, (int)point.X, (int)point.Y);
                }).ToArray();
                Point letterbox = ViewerPixelPoint(view, surface,
                    new Point(surface.ActualWidth / 2, (surface.ActualHeight - width / 2) / 4));
                Color upperMargin = ReadViewerPixel(observed, (int)letterbox.X, (int)letterbox.Y);
                actual = $"{string.Join(", ", pixels)}、BGA枠の上側={upperMargin}";
                return upperMargin == Colors.Black && samples.Zip(pixels).All(pair =>
                    Math.Abs(pair.First.Color.R - pair.Second.R) <= pair.First.Tolerance
                    && Math.Abs(pair.First.Color.G - pair.Second.G) <= pair.First.Tolerance
                    && Math.Abs(pair.First.Color.B - pair.Second.B) <= pair.First.Tolerance)
                    && (clockMatches?.Invoke() ?? true);
            });
        }
        catch (TimeoutException failure)
        {
            throw new AssertFailedException($"{stage}の描画待ちが時間切れになりました。実画素={actual ?? "未採取"}", failure);
        }
    }

    private static void AwaitViewerObservation(Window window, Func<bool> condition, string stage)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        DispatcherOperation? sample = null;
        void OnRendering(object? sender, EventArgs e)
        {
            if (sample?.Status == DispatcherOperationStatus.Pending || reached.Task.IsCompleted) { return; }
            // WPFのRendering通知に続く処理と配置を終えてから、UIの状態を読みます。
            sample = window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (condition()) { reached.TrySetResult(); }
            }));
        }

        CompositionTarget.Rendering += OnRendering;
        try { TestUiDispatcherHost.AwaitPresentationOnDispatcher(reached.Task, stage); }
        finally
        {
            CompositionTarget.Rendering -= OnRendering;
            if (sample?.Status == DispatcherOperationStatus.Pending) { sample.Abort(); }
        }
    }

    private static bool CanOpenBgaVideoExclusively(string path)
    {
        const int sharingViolation = unchecked((int)0x80070020);
        try
        {
            using FileStream stream = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException failure) when (failure.HResult == sharingViolation)
        {
            return false;
        }
    }

    private static void WriteBgaImage(string path, Func<int, Color> bandColor)
    {
        const int width = 64;
        const int height = 32;
        const int stride = width * 4;
        byte[] bytes = new byte[height * stride];
        for (int band = 0; band < 8; band++)
        {
            Color color = bandColor(band);
            for (int y = 0; y < height; y++)
            {
                for (int x = band * 8; x < (band + 1) * 8; x++)
                {
                    int offset = y * stride + x * 4;
                    bytes[offset] = color.B;
                    bytes[offset + 1] = color.G;
                    bytes[offset + 2] = color.R;
                    bytes[offset + 3] = color.A;
                }
            }
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bytes, stride)));
        using FileStream output = File.Create(path);
        encoder.Save(output);
    }
}
