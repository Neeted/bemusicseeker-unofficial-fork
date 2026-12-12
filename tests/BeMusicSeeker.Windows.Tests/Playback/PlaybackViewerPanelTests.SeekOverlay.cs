using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using static BeMusicSeeker.TestSupport.Components.PlaybackPanelTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaybackViewerPanelTests
{
    /// <summary>再生面に重なる標準バー・つまみ・フォーカス枠・反復の両端と区間、および標準・密度でのドラッグ時刻の表示と消去を実提示で確認します。</summary>
    /// <remarks>画面外の実ThumbでIsDraggingを変更し、時刻は本来のテンプレートを通します。標準バーの実効FocusVisualStyleは同じ装飾層に実体化します。ホバーの配送とTab移動による枠の生成は静的レビューと既存のフォーカス試験、シーク入力とドラッグ終了は既存の操作試験で確認します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void NativeViewerShowsOnlyTheIntersectingSeekControls(bool useDensity)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "seek-overlay.bms", 120, 59);
        (InternalBMSAutoPlayerSoundOnly? player, PlaybackPracticeTestSupport.SeekClockPlayer _) = PlaybackPracticeTestSupport.CreateSeekPlayer(path);
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.TITLE_LARGE };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with
            {
                ShowBga = false,
                SeekDisplay = useDensity ? PlaybackViewerSeekDisplay.Density : PlaybackViewerSeekDisplay.Standard,
                OuterBackgroundTransparency = 0,
            });
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel, ViewerAvailableHeight = 600 };
            var canvas = new AdornerDecorator { Child = view };
            var window = new Window { Content = canvas, Width = 1000, Height = 640, UseLayoutRounding = true };
            var slider = (Slider)view.FindName("sliderPlayer");
            var popup = (Popup)view.FindName("playerSettingsPopup");
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                scope.TrackPopup(popup);
                // 表示面が接続される前に置換し、以後は通常のTrack・配置・テーマを使います。
                slider.ApplyTemplate();
                var track = (Track)slider.Template.FindName("PART_Track", slider);
                Thumb original = track.Thumb;
                var thumb = new SeekStateThumb
                {
                    Style = original.Style,
                    Template = original.Template,
                    Foreground = original.Foreground,
                    Width = original.Width,
                    Height = original.Height,
                    Focusable = original.Focusable,
                };
                track.Thumb = thumb;
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "内蔵シークの準備");
                PlaybackViewerPlayback? playback = panel.ViewerPlayback;
                Assert.IsNotNull(playback);
                AwaitSurfaceData((PlaybackChartViewerSurface)view.FindName("chartViewerSurface"));
                const double position = 14;
                SetSeekPosition(slider, playback, position);
                AwaitViewerPresentation(view, "シーク後の停止時計", (scene, clock) =>
                    scene.Data is not null && clock.Position == TimeSpan.FromSeconds(position));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreSame(thumb, track.Thumb);
                TextBlock time = WPFUtil.FindVisualChild<TextBlock>(thumb);
                Assert.IsNotNull(time);
                Assert.AreEqual("00:14", time.Text);
                Assert.IsFalse(time.IsVisible);
                SkinPixels hiddenWpf = CaptureWpfSeekSurface(view, canvas);
                if (!useDensity)
                {
                    foreach (RepeatButton button in new[] { track.DecreaseRepeatButton, track.IncreaseRepeatButton })
                    {
                        var rail = (Border)button.Template.FindName("RailChrome", button);
                        ExpectSeekPaint(view, "標準の軌道", SeekPixelArea(view, rail, new Rect(rail.ActualWidth * 0.8, 0, 6, rail.ActualHeight)), hiddenWpf);
                    }
                    Int32Rect thumbArea = SeekPixelArea(view, thumb, new Rect(thumb.ActualWidth / 2 - 1, 1, 2, thumb.ActualHeight / 4));
                    ExpectSeekPaint(view, "軌道より上のつまみ", thumbArea, hiddenWpf);
                }

                var hidden = new SkinPixels(AwaitViewerPixels(view, "時刻を隠した提示"));
                thumb.SetDragging(true);
                AwaitViewerObservation(window, () => time.IsVisible, "ドラッグ時刻のWPF表示");
                Int32Rect timeArea = SeekPixelArea(view, time, new Rect(time.RenderSize));
                SkinPixels visibleWpf = CaptureWpfSeekSurface(view, canvas);
                ExpectSeekPaint(view, "ドラッグ時刻の字形", timeArea, visibleWpf, hiddenWpf, checkGlyph: true);
                thumb.SetDragging(false);
                AwaitViewerObservation(window, () => !time.IsVisible, "ドラッグ時刻のWPF消去");
                AwaitViewerPixels(view, "時刻部分がドラッグ前の提示画素に戻る", image =>
                    !new SkinPixels(image).DiffersFrom(hidden, timeArea));

                if (!useDensity)
                {
                    Click((Button)view.FindName("playerSettingsButton"));
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.IsTrue(popup.IsOpen);
                    const double start = 80, end = 100;
                    SetEndpoint("playerPracticeSetAButton", start);
                    SetEndpoint("playerPracticeSetBButton", end);
                    Assert.AreEqual(TimeSpan.FromSeconds(start), panel.LoopStart);
                    Assert.AreEqual(TimeSpan.FromSeconds(end), panel.LoopEnd);
                    popup.IsOpen = false;
                    SetSeekPosition(slider, playback, position);
                    AwaitViewerObservation(window, () => canvas.AdornerLayer.GetAdorners(slider)?.Length > 0,
                        "同じシーク値に戻した後の反復表示");
                    SkinPixels markedWpf = CaptureWpfSeekSurface(view, canvas);
                    double radius = thumb.ActualWidth / 2;
                    double travel = track.ActualWidth - 2 * radius;
                    double a = radius + travel * start / slider.Maximum;
                    double b = radius + travel * end / slider.Maximum;
                    double y = track.ActualHeight / 2;
                    // Aは区間より上、Bは区間の右側にある下向きの部分だけを比較します。
                    ExpectSeekPaint(view, "Aの上端", SeekPixelArea(view, track, new Rect(a - 1, y - 6, 2, 3)), markedWpf, hiddenWpf);
                    ExpectSeekPaint(view, "Bの下端", SeekPixelArea(view, track, new Rect(b, y, 1, 6)), markedWpf, hiddenWpf);
                    Int32Rect intervalArea = SeekPixelArea(view, track, new Rect((a + b) / 2, y - 2, 6, 4));
                    ExpectSeekPaint(view, "A–B間", intervalArea, markedWpf, hiddenWpf);

                    // 区間の中点で、上辺の二重線と、その内側に見える反復区間を同じ提示で照合します。
                    double x = track.TranslatePoint(new Point((a + b) / 2, 0), slider).X;
                    Int32Rect outer = SeekPixelArea(view, slider, new Rect(x, 0, 6, 2));
                    Int32Rect inner = SeekPixelArea(view, slider, new Rect(x, 2, 6, 1));
                    Int32Rect focusArea = SeekPixelArea(view, slider, new Rect(x, 0, 6, slider.ActualHeight));
                    var unfocused = new SkinPixels(AwaitViewerPixels(view, "反復区間にフォーカス枠を付ける前の提示"));
                    FocusVisualAssert.AssertKeyboardFocusRing(slider, () =>
                    {
                        TestUiDispatcherHost.ProcessQueuedPresentation();
                        SkinPixels focusedWpf = CaptureWpfSeekSurface(view, canvas);
                        Assert.IsTrue(focusedWpf.DiffersFrom(markedWpf, outer), "WPFの外側2 DIPが再生面に描かれます。");
                        Assert.IsTrue(focusedWpf.DiffersFrom(markedWpf, inner), "WPFの内側1 DIPが再生面に描かれます。");
                        Assert.IsFalse(focusedWpf.DiffersFrom(markedWpf, intervalArea), "二重線の内側には元の反復区間が見えます。");
                        ExpectSeekPaint(view, "フォーカス枠の二重線と内側の反復区間", focusArea, focusedWpf, markedWpf);
                    });
                    AwaitViewerPixels(view, "フォーカス枠を外した後も反復区間を維持", image =>
                        !new SkinPixels(image).DiffersFrom(unfocused, focusArea));
                }

                void SetEndpoint(string name, double seconds)
                {
                    SetSeekPosition(slider, playback, seconds);
                    var button = (Button)view.FindName(name);
                    Assert.IsTrue(button.IsVisible && button.IsEnabled);
                    ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
                    TestUiDispatcherHost.ProcessQueuedBackground();
                }
            }
            finally
            {
                popup.IsOpen = false;
                ClosePanel(panel, view, previousDispatcher);
            }
        });
    }

    private static Int32Rect SeekPixelArea(PlaybackPanelView view, FrameworkElement element, Rect local)
    {
        Point start = ViewerPixelPoint(view, element, local.TopLeft);
        Point end = ViewerPixelPoint(view, element, local.BottomRight);
        Int32Rect viewport = ViewerPixelBounds(view, ViewerViewport(view));
        int left = Math.Max(0, (int)Math.Floor(start.X));
        int top = Math.Max(0, (int)Math.Floor(start.Y));
        int right = Math.Min(viewport.Width, (int)Math.Ceiling(end.X));
        int bottom = Math.Min(viewport.Height, (int)Math.Ceiling(end.Y));
        Assert.IsTrue(left < right && top < bottom, $"実配置 {start}～{end} が再生面 {viewport} と交差します。");
        return new Int32Rect(left, top, right - left, bottom - top);
    }

    private static SkinPixels CaptureWpfSeekSurface(PlaybackPanelView view, AdornerDecorator canvas)
    {
        // 独立にパネルとAdornerLayerを一緒にWPF描画し、HWNDと同じ原点・DPIで比較します。
        DpiScale dpi = VisualTreeHelper.GetDpi(canvas);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(canvas.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(canvas.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(canvas);
        FrameworkElement viewport = ViewerViewport(view);
        Point origin = viewport.TranslatePoint(new Point(), canvas);
        Int32Rect extent = ViewerPixelBounds(view, viewport);
        return new SkinPixels(new CroppedBitmap(bitmap, new Int32Rect((int)Math.Round(origin.X * dpi.DpiScaleX),
            (int)Math.Round(origin.Y * dpi.DpiScaleY), extent.Width, extent.Height)));
    }

    private static void ExpectSeekPaint(PlaybackPanelView view, string stage, Int32Rect area, SkinPixels expected, SkinPixels? before = null, bool checkGlyph = false)
    {
        // 背面との差がある画素に加え、字形の隙間など背面を保つ画素も照合します。
        int changed = 0;
        int preserved = 0;
        for (int y = area.Y; y < area.Y + area.Height; y++)
        {
            for (int x = area.X; x < area.X + area.Width; x++)
            {
                if (SeekColorDistance(expected.At(x, y), before?.At(x, y) ?? 0) > 12) { changed++; }
                else { preserved++; }
            }
        }
        Assert.IsTrue(changed > 0, $"{stage} のWPF描画が再生面内に見つかりません ({area})。");
        if (checkGlyph) { Assert.IsTrue(changed >= 3 && preserved >= 3, $"字形の線と隙間の両方が必要です ({area})。"); }
        AwaitViewerPixels(view, $"{stage}のWPF配置と色 ({area})", image =>
        {
            var actual = new SkinPixels(new CroppedBitmap(image, area));
            for (int y = area.Y; y < area.Y + area.Height; y++)
            {
                for (int x = area.X; x < area.X + area.Width; x++)
                {
                    if (SeekColorDistance(actual.At(x - area.X, y - area.Y), expected.At(x, y)) > 10) { return false; }
                }
            }
            return true;
        });
    }

    private static int SeekColorDistance(uint first, uint second)
    {
        int red = Math.Abs((int)(first >> 16) - (int)(second >> 16));
        int green = Math.Abs((int)((first >> 8) & 255) - (int)((second >> 8) & 255));
        int blue = Math.Abs((int)(first & 255) - (int)(second & 255));
        return Math.Max(red, Math.Max(green, blue));
    }

    private sealed class SeekStateThumb : Thumb
    {
        /// <summary>共有ホストでOSの入力を取得せず、WPF本来のドラッグ状態を切り替えます。</summary>
        internal void SetDragging(bool dragging) => IsDragging = dragging;
    }
}
