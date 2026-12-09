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

namespace BeMusicSeeker.Tests;

public sealed partial class PlaybackViewerPanelTests
{
    /// <summary>
    /// 実再生パネルを一時停止してシークし、右側でBMSの静止画・動画とbmsonの元アルファを合成することを確認します。
    /// bmsonの小節移動とA–B反復で移動先の画素へ切り替わり、旧時刻の画素が残らないことを確認します。
    /// 枠の比率と左右交換、黒い譜面枠と外側の透明度を確認します。BGAを切ると自然幅の譜面が中央に戻り、動画が回収されます。
    /// </summary>
    /// <remarks>音声fixtureは実音源セッションを開かないため、音源の復号と先読みを置換します。譜面解析、再生時計、シーク入力、動画復号、WPF描画は製品経路です。</remarks>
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
        var player = new BgaPanelPlayer(new SettingsPlayerSettingsGateway(() => values), runtime);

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
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.BMS_PLAYER };
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, [
                ChartTestValues.Empty() with { Path = bmsPath },
                ChartTestValues.Empty(ChartFileKind.Bmson) with { Path = bmsonPath },
            ]);
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 760, Height = 570, ShowInTaskbar = false };
            var host = (FrameworkElement)view.FindName("gridInternalPlayerHost");
            var chart = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
            var bga = (PlaybackBgaSurface)view.FindName("viewerBgaSurface");
            var popup = (Popup)view.FindName("playerSettingsPopup");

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
                AwaitBgaPixels(window, bga, "BMS静止画の黒抜き・元アルファ・上層", stillImage, checkMargins: true);
                Rect chartInHost = chart.TransformToAncestor(host).TransformBounds(new Rect(chart.RenderSize));
                Rect bgaInHost = bga.TransformToAncestor(host).TransformBounds(new Rect(bga.RenderSize));
                Assert.AreEqual(280d, chartInHost.Width, 1d);
                Assert.AreEqual(bgaInHost.Width, bgaInHost.Height, 1d);
                Assert.AreEqual(chartInHost.Right, bgaInHost.Left, 1d);
                Assert.AreEqual(host.ActualWidth, chartInHost.Left + bgaInHost.Right, 1d);
                var outer = (Border)view.FindName("viewerOuterBackground");
                Assert.AreEqual(0.5d, outer.Opacity);
                panel.CommitViewerPreferences(panel.ViewerPreferences with
                {
                    WidescreenBga = true,
                    SwapBga = true,
                    OuterBackgroundTransparency = 100,
                });
                view.Width = 410;
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Rect narrowChart = chart.TransformToAncestor(host).TransformBounds(new Rect(chart.RenderSize));
                Rect narrowBga = bga.TransformToAncestor(host).TransformBounds(new Rect(bga.RenderSize));
                Assert.AreEqual(16d / 9, narrowBga.Width / narrowBga.Height, 0.02);
                Assert.AreEqual(narrowBga.Right, narrowChart.Left, 1d);
                Assert.AreEqual(host.ActualWidth, narrowBga.Left + narrowChart.Right, 1d);
                Assert.IsLessThan(chartInHost.Width, narrowChart.Width);
                Assert.AreEqual(0d, outer.Opacity);
                RenderTargetBitmap frames = RenderPlaybackWindow(window);
                AssertPixel(frames, chart.TranslatePoint(new Point(2, 2), window), Colors.Black);
                AssertPixel(frames, bga.TranslatePoint(new Point(2, 2), window), Colors.Black);
                view.Width = double.NaN;
                panel.CommitViewerPreferences(panel.ViewerPreferences with { WidescreenBga = false, SwapBga = false });
                TestUiDispatcherHost.ProcessQueuedPresentation();

                // 25fpsの番号付き素材を別々のフレームで止め、前の動画の画素では通らないようにします。
                // 第1フレームは帯0、第2フレームは帯1が明帯（128以上）。純黒の帯7がどちらも下層を隠します。
                const int brightBandTolerance = 127;
                SeekPausedTo(2.06);
                AwaitBgaPixels(window, bga, "BMSの07動画", [new(0, Colors.White, brightBandTolerance), new(7, Colors.Black)]);
                SeekPausedTo(4.10);
                BgaSample[] upperMovie = [new(0, Colors.Black), new(1, Colors.White, brightBandTolerance), new(7, Colors.Black)];
                AwaitBgaPixels(window, bga, "BMSの0A動画", upperMovie);
                Assert.IsFalse(CanOpenBgaVideoExclusively(video), "復号中の動画は読取ハンドルを保持します。");

                Click((Button)view.FindName("playerSettingsButton"));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(popup.IsOpen);
                var editor = (PlaybackChartViewerSettingsEditor)view.FindName("viewerSettingsEditor");
                var checkbox = (CheckBox)editor.FindName("viewerShowBga");
                var toggle = (IToggleProvider)new CheckBoxAutomationPeer(checkbox).GetPattern(PatternInterface.Toggle);
                Assert.AreEqual(ToggleState.On, toggle.ToggleState);
                toggle.Toggle();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(bga.IsVisible);
                Rect chartAlone = chart.TransformToAncestor(host).TransformBounds(new Rect(chart.RenderSize));
                Assert.AreEqual(chartInHost.Width, chartAlone.Width, 1d);
                Assert.AreEqual(host.ActualWidth, chartAlone.Left + chartAlone.Right, 1d);
                AwaitViewerObservation(window, () => CanOpenBgaVideoExclusively(video), "BGAを消した後の動画回収");
                toggle.Toggle();
                popup.IsOpen = false;
                AwaitBgaPixels(window, bga, "表示を戻した後の同じ曲内位置", upperMovie);
                Assert.IsFalse(CanOpenBgaVideoExclusively(video), "BGAの再表示にも動画が開かれます。");

                StartPausedAt(1, 0.06);
                BgaSample[] empty = [new(0, Colors.Black), new(3, Colors.Black), new(7, Colors.Black)];
                AwaitBgaPixels(window, bga, "曲替え後の最初のBGA発火前", empty);
                Assert.AreEqual(bgaInHost.Width, bga.ActualWidth, 1d);
                Assert.AreEqual(bgaInHost.Height, bga.ActualHeight, 1d);
                SeekPausedTo(2.06);
                AssertBmsonBgaDuringPractice(window, view, panel, popup, bga);

                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestStopPlayback(), "bga-stop");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(bga.IsVisible);

                StartPausedAt(0, 4.10);
                AwaitBgaPixels(window, bga, "ファイル変更向け停止の前の動画", upperMovie);
                Assert.IsFalse(CanOpenBgaVideoExclusively(video));
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StopPlaybackForMutationAsync(), "bga-stop-for-mutation");
                Assert.IsTrue(CanOpenBgaVideoExclusively(video), "停止の完了直後に変更対象の動画を開けます。");
                StartPausedAt(0, 0.06);
                AwaitBgaPixels(window, bga, "停止後に同じ曲を開き直した際の静止画", stillImage);
            }
            finally
            {
                popup.IsOpen = false;
                ClosePanel(panel, view, previousDispatcher);
            }
        });
    }

    private static void AssertBmsonBgaDuringPractice(Window window, PlaybackPanelView view, PlaybackPanelViewModel panel,
        Popup popup, PlaybackBgaSurface bga)
    {
        var loopStart = TimeSpan.FromSeconds(2);
        var loopEnd = TimeSpan.FromSeconds(4);
        BgaSample[] startImage = [
            new(0, Colors.Black), new(1, Color.FromRgb(128, 128, 64), 1), new(7, Color.FromRgb(0, 0, 128)),
        ];
        // Bの位置ではアルファ128の青を二枚重ねます。AからBの直前までは別の絵が続きます。
        var layeredBlue = Color.FromRgb(0, 0, 192);
        BgaSample[] endImage = [new(0, layeredBlue, 1), new(7, layeredBlue, 1)];
        AwaitBgaPixels(window, bga, "bmsonの黒と各層の元アルファ", startImage);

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
            AwaitBgaPixels(window, bga, stage, samples);
        }

        Invoke("playerSettingsButton");
        Assert.IsTrue(popup.IsOpen);
        Jump("playerPracticeNextMeasureButton", loopEnd, endImage, "bmsonの次小節のBGA");
        Jump("playerPracticePreviousMeasureButton", loopStart, startImage, "bmsonの前小節のBGA");
        Invoke("playerPracticeSetAButton");
        Jump("playerPracticeNextMeasureButton", loopEnd, endImage, "bmsonのB地点のBGA");
        Invoke("playerPracticeSetBButton");

        var loop = (CheckBox)view.FindName("playerPracticeLoopCheckBox");
        ((IToggleProvider)new ToggleButtonAutomationPeer(loop)).Toggle();
        TestUiDispatcherHost.ProcessQueuedPresentation();
        Assert.AreEqual(true, loop.IsChecked);
        Assert.IsTrue(panel.IsPaused);
        Assert.AreEqual(loopEnd, panel.CurrentlyPlayingTime);
        PlaybackViewerPlayback? playback = panel.ViewerPlayback;
        Assert.IsNotNull(playback);
        long revisionAtB = 0;
        AwaitViewerObservation(window, () =>
            playback.TryGetPosition(out TimeSpan position, out revisionAtB) && position == loopEnd, "bmsonのB地点の時計");

        popup.IsOpen = false;
        TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "bga-resume-at-loop-end");
        AwaitBgaPixels(window, bga, "bmsonのA–B反復で折り返した後のBGA", startImage, clockMatches: () =>
            panel.IsPlaying && ReferenceEquals(playback, panel.ViewerPlayback)
            && playback.TryGetPosition(out TimeSpan position, out long revision) && revision > revisionAtB
            && position >= loopStart && position < loopEnd);
    }

    private sealed class BgaPanelPlayer(IPlayerSettingsGateway settings, IAudioPlaybackRuntime runtime)
        : InternalBMSAutoPlayerSoundOnly(settings, runtime,
            autoPlayerFactory: path => new ViewerClockPlayer(PlaybackChart.Load(path))), INextSongPreloadPlayer
    {
        // 音声出力を置換したケースの先読みでは、実デバイスの音声セッションを取得しません。
        Task INextSongPreloadPlayer.PrepareNextAsync(NextSongPreloadInput input, Action<Exception> onFailure) => Task.CompletedTask;
    }

    private readonly record struct BgaSample(int Band, Color Color, int Tolerance = 0);

    private static void AwaitBgaPixels(Window window, PlaybackBgaSurface surface, string stage, BgaSample[] samples,
        bool checkMargins = false, Func<bool>? clockMatches = null)
    {
        string? actual = null;
        try
        {
            AwaitViewerObservation(window, () =>
            {
                if (!surface.IsVisible || surface.ActualWidth < 1 || surface.ActualHeight < 1) { return false; }

                // 素材は横8帯の2:1。各帯の中央と素材範囲外をWindow上の実位置で測ります。
                double width = Math.Min(surface.ActualWidth, surface.ActualHeight * 2);
                double height = width / 2;
                double left = (surface.ActualWidth - width) / 2;
                double top = (surface.ActualHeight - height) / 2;
                var observed = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight),
                    96, 96, PixelFormats.Pbgra32);
                observed.Render(window);

                byte[] bytes = new byte[4];
                Color ReadPixel(double x, double y)
                {
                    Point point = surface.TranslatePoint(new Point(x, y), window);
                    observed.CopyPixels(new Int32Rect((int)point.X, (int)point.Y, 1, 1), bytes, 4, 0);
                    return Color.FromArgb(bytes[3], bytes[2], bytes[1], bytes[0]);
                }

                Color[] pixels = samples.Select(sample => ReadPixel(left + width * (sample.Band + 0.5) / 8,
                    surface.ActualHeight / 2)).ToArray();
                actual = string.Join(", ", pixels);
                for (int i = 0; i < samples.Length; i++)
                {
                    Color expected = samples[i].Color;
                    int tolerance = samples[i].Tolerance;
                    Color pixel = pixels[i];
                    if (pixel.A != expected.A || Math.Abs(pixel.R - expected.R) > tolerance
                        || Math.Abs(pixel.G - expected.G) > tolerance || Math.Abs(pixel.B - expected.B) > tolerance)
                    {
                        return false;
                    }
                }

                if (clockMatches is not null && !clockMatches()) { return false; }
                if (!checkMargins) { return true; }
                (Color before, Color after) = top > left
                    ? (ReadPixel(surface.ActualWidth / 2, top / 2), ReadPixel(surface.ActualWidth / 2, top + height + top / 2))
                    : (ReadPixel(left / 2, surface.ActualHeight / 2), ReadPixel(left + width + left / 2, surface.ActualHeight / 2));
                actual += $"、余白={before}, {after}";
                return before == Colors.Black && after == Colors.Black;
            }, stage);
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
            // Renderingが通知されたフレームのOnRenderと配置を終えてから画像化します。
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
