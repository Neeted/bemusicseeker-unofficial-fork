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
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using static BeMusicSeeker.TestSupport.Components.PlaybackPanelTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaybackViewerPanelTests
{
    private static readonly Color WhiteKey = Color.FromRgb(0xbe, 0xbe, 0xbe);
    private static readonly Color BlueKey = Color.FromRgb(0x50, 0x74, 0xfe);
    private static readonly Color WhiteLongBody = Color.FromRgb(0x50, 0x50, 0x50);
    private static readonly Color BlueLongBody = Color.FromRgb(0x22, 0x31, 0x6b);
    private static readonly Color HeldWhiteLong = Color.FromRgb(0x94, 0x94, 0x94);
    private static readonly Color HeldBlueLong = Color.FromRgb(0x3e, 0x5a, 0xc6);

    /// <summary>非自己逆の数値配置を採用した実パネルで、通常ノーツ、LN・CN・HCN、地雷、不可視の実描画を照合します。同じ譜面で保持と打鍵が共存する時刻にシークし、5種の演出を実設定から個別に切り替え、判定線1%でも判定文字が枠内の画素に出ることを確認します。</summary>
    [TestMethod]
    public void ViewerDrawsArrangedNotesAndSwitchesEachEffectIndependently()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("arranged-effects.bmson");
        File.WriteAllText(path, """
            {"info":{"init_bpm":120,"resolution":240,"mode_hint":"beat-7k"},
             "lines":[],
             "sound_channels":[{"name":"notes.wav","notes":[{"x":3,"y":480},{"x":5,"y":504,"l":240,"t":1},
                {"x":7,"y":528,"l":96,"t":2},{"x":4,"y":552,"l":72,"t":3},{"x":1,"y":1920}]}],
             "mine_channels":[{"notes":[{"x":2,"y":576}]}],
             "key_channels":[{"notes":[{"x":6,"y":588}]}]}
            """);

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.BMS_PLAYER };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with
            {
                ShowBga = false,
                Chart = PlaybackChartViewerSettings.Default with
                {
                    Left = new() { Arrangement = PlaybackChartViewerArrangement.Numeric, Keys7 = "1357246" },
                    ViewHeight = 256,
                    JudgmentPercent = 75,
                    ShowInvisible = true,
                    ShowMeasureNumbers = false,
                    ShowBpm = false,
                },
            });
            PlaybackPanelViewModel panel = CreateViewerPanel(PlaybackPracticeTestSupport.CreatePlayer(), settings,
                ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel, ViewerAvailableHeight = 700 };
            var window = new Window { Content = view, Width = 800, Height = 650, ShowInTaskbar = false };
            var popup = (Popup)view.FindName("playerSettingsPopup");
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                scope.TrackPopup(popup);
                var surface = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "arranged-effects-start");
                AwaitSurfaceData(surface);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "arranged-effects-pause");
                Assert.IsTrue(panel.IsPaused);
                Assert.AreEqual(256d, surface.ActualHeight, 0.05);

                // 全幅198 DIP。元の3・5・7・2・4・6鍵は2～7列目になります。
                double left = (surface.ActualWidth - 198) / 2;
                Seek(0.9);
                AwaitArrangedNotes(window, surface, left);

                Seek(1.2);
                Click((Button)view.FindName("playerSettingsButton"));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(popup.IsOpen);
                var editor = (PlaybackChartViewerSettingsEditor)view.FindName("viewerSettingsEditor");

                const ChartEffect defaults = ChartEffect.HeldLong | ChartEffect.Explosion | ChartEffect.Beam;
                const ChartEffect all = defaults | ChartEffect.Judgment | ChartEffect.Glow;
                AwaitEffects(defaults);
                Toggle("ShowJudgmentText");
                AwaitEffects(defaults | ChartEffect.Judgment);
                Toggle("ShowHitGlow");
                AwaitEffects(all);
                AssertArrangedEffectPositions(surface, left);

                foreach ((string name, ChartEffect effect) in new[]
                {
                    ("HighlightHeldLong", ChartEffect.HeldLong),
                    ("ShowHitExplosion", ChartEffect.Explosion),
                    ("ShowKeyBeam", ChartEffect.Beam),
                    ("ShowJudgmentText", ChartEffect.Judgment),
                    ("ShowHitGlow", ChartEffect.Glow),
                })
                {
                    Toggle(name);
                    AwaitEffects(all & ~effect);
                    Toggle(name);
                    AwaitEffects(all);
                }

                var position = (PlaybackViewerNumberInput)editor.FindName("JudgmentPercent");
                position.TextEditor.Text = "1";
                PressKey(position.TextEditor, Key.Enter);
                Seek(1);
                Rect glyph = Rect.Empty;
                AwaitViewerObservation(window, () =>
                {
                    Rect[] glyphs = ViewerDrawings(surface)
                        .Where(item => item.Drawing is GlyphRunDrawing)
                        .Select(item => new MatrixTransform(item.Transform).TransformBounds(item.Drawing.Bounds)).ToArray();
                    if (glyphs.Length != 1) { return false; }
                    glyph = glyphs[0];
                    return glyph.Height > 0 && glyph.Top >= 0 && glyph.Bottom <= surface.ActualHeight
                        && Near(surface.Settings.JudgmentPercent, 1);
                }, "upper-edge-perfect");
                Rect bounds = surface.TransformToAncestor(window).TransformBounds(glyph);
                int x = (int)Math.Floor(bounds.X);
                int y = (int)Math.Floor(bounds.Y);
                var area = new Int32Rect(x, y, (int)Math.Ceiling(bounds.Right) - x, (int)Math.Ceiling(bounds.Bottom) - y);
                byte[] pixels = ReadJudgmentArea();
                Toggle("ShowJudgmentText");
                AwaitViewerObservation(window, () => !ViewerDrawings(surface).Any(item => item.Drawing is GlyphRunDrawing),
                    "upper-edge-perfect-off");
                Assert.IsFalse(pixels.SequenceEqual(ReadJudgmentArea()), "同じ打点で判定文字を消すと、枠内の字形に対応する画素が変わります。");

                byte[] ReadJudgmentArea()
                {
                    byte[] result = new byte[4 * area.Width * area.Height];
                    RenderPlaybackWindow(window).CopyPixels(area, result, 4 * area.Width, 0);
                    return result;
                }

                void Toggle(string name)
                {
                    var input = (CheckBox)editor.FindName(name);
                    input.BringIntoView();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    ((IToggleProvider)new ToggleButtonAutomationPeer(input)).Toggle();
                }

                void AwaitEffects(ChartEffect expected) => AwaitViewerObservation(window,
                    () => ObserveEffects(surface) == expected, "arranged-effects-" + expected);
            }
            finally
            {
                popup.IsOpen = false;
                ClosePanel(panel, view, previousDispatcher);
            }

            void Seek(double seconds)
            {
                var slider = (Slider)view.FindName("sliderPlayer");
                slider.ApplyTemplate();
                var track = (Track)slider.Template.FindName("PART_Track", slider);
                double thumbWidth = track.Thumb.ActualWidth;
                double x = thumbWidth / 2 + (track.ActualWidth - thumbWidth) * seconds / slider.Maximum;
                view.SeekFromPoint(track.TranslatePoint(new Point(x, track.ActualHeight / 2), slider));
            }
        });
    }

    private static void AwaitArrangedNotes(Window window, PlaybackChartViewerSurface surface, double left)
    {
        // 192 DIPを500 msで通過します。0.9秒のシーク先から各端点の差を座標へ換算します。
        (Color Color, Rect Bounds)[] expected =
        [
            (BlueKey, new Rect(left + 69, 149.6, 17, 4)),
            (WhiteKey, new Rect(left + 88, 130.4, 22, 4)),
            (WhiteLongBody, new Rect(left + 88, 0, 22, 134.4)),
            (BlueKey, new Rect(left + 112, 111.2, 17, 4)),
            (BlueKey, new Rect(left + 112, 34.4, 17, 4)),
            (BlueLongBody, new Rect(left + 112, 38.4, 17, 76.8)),
            (BlueKey, new Rect(left + 155, 92, 17, 4)),
            (BlueKey, new Rect(left + 155, 34.4, 17, 4)),
            (BlueLongBody, new Rect(left + 155, 38.4, 17, 57.6)),
            (Color.FromRgb(0x88, 0, 0), new Rect(left + 131, 72.8, 22, 4)),
            (Colors.Yellow, new Rect(left + 174, 63.2, 22, 1)),
            (Colors.Yellow, new Rect(left + 174, 66.2, 22, 1)),
            (Colors.Yellow, new Rect(left + 174, 64.2, 1, 2)),
            (Colors.Yellow, new Rect(left + 195, 64.2, 1, 2)),
        ];
        AwaitViewerObservation(window, () => expected.All(item => GeometryRects(surface, item.Color).Any(actual =>
            Near(actual.Left, item.Bounds.Left) && Near(actual.Top, item.Bounds.Top)
            && Near(actual.Width, item.Bounds.Width) && Near(actual.Height, item.Bounds.Height))), "arranged-note-geometry");
    }

    private static ChartEffect ObserveEffects(PlaybackChartViewerSurface surface)
    {
        ChartEffect visible = 0;
        foreach ((Drawing drawing, Matrix _) in ViewerDrawings(surface))
        {
            if (drawing is GeometryDrawing { Geometry: EllipseGeometry ellipse })
            {
                visible |= Near(ellipse.Center.Y, 192) ? ChartEffect.Glow : ChartEffect.Explosion;
            }
            else if (drawing is GeometryDrawing { Geometry: RectangleGeometry rectangle, Brush: SolidColorBrush brush }
                && Near(rectangle.Rect.Bottom, 192) && rectangle.Rect.Height > 8)
            {
                Color color = brush.Color;
                if (color == HeldWhiteLong || color == HeldBlueLong)
                {
                    visible |= ChartEffect.HeldLong;
                }
                if (color == WhiteKey || color == BlueKey)
                {
                    visible |= ChartEffect.Beam;
                }
            }
            else if (drawing is GlyphRunDrawing)
            {
                visible |= ChartEffect.Judgment;
            }
        }

        return visible;
    }

    private static void AssertArrangedEffectPositions(PlaybackChartViewerSurface surface, double left)
    {
        // 1.2秒では元5鍵のLNを150ms保持し、CN・HCNの始端と通常打鍵が直近の判定です。
        Assert.IsTrue(GeometryRects(surface, HeldWhiteLong).Any(rect => Near(rect.Left, left + 88)
            && Near(rect.Width, 22) && Near(rect.Top, 57.6) && Near(rect.Bottom, 192)));
        Assert.IsTrue(HasBeam(WhiteKey, left + 99), "元5鍵の持続ビームは画面の3列目です。");
        Assert.IsTrue(HasBeam(BlueKey, left + 120.5), "元7鍵の持続ビームは画面の4列目です。");
        Assert.IsTrue(HasBeam(BlueKey, left + 163.5), "元4鍵の持続ビームは画面の6列目です。");

        (Drawing Drawing, Matrix Transform)[] drawings = ViewerDrawings(surface).ToArray();
        EllipseGeometry[] blueEllipses = drawings.Select(item => item.Drawing)
            .OfType<GeometryDrawing>().Where(drawing => drawing.Brush is SolidColorBrush brush && brush.Color == BlueKey)
            .Select(drawing => drawing.Geometry).OfType<EllipseGeometry>().ToArray();
        foreach (double center in new[] { left + 120.5, left + 163.5 })
        {
            Assert.IsTrue(blueEllipses.Any(ellipse => Near(ellipse.Center.X, center) && Near(ellipse.Center.Y, 192)),
                $"グローの中心 {center}");
            Assert.IsTrue(blueEllipses.Any(ellipse => Near(ellipse.Center.X, center) && ellipse.Center.Y < 189),
                $"ボムの中心 {center}");
        }

        double[] judgmentCenters = drawings
            .Where(item => item.Drawing is GlyphRunDrawing { ForegroundBrush: SolidColorBrush brush } && brush.Color == Colors.White)
            .Select(item => new MatrixTransform(item.Transform).TransformBounds(item.Drawing.Bounds))
            .Select(bounds => bounds.Left + bounds.Width / 2).OrderBy(center => center).ToArray();
        Assert.HasCount(3, judgmentCenters);
        Assert.AreEqual(left + 77.5, judgmentCenters[0], 1.5);
        Assert.AreEqual(left + 120.5, judgmentCenters[1], 1.5);
        Assert.AreEqual(left + 163.5, judgmentCenters[2], 1.5);

        bool HasBeam(Color color, double center) => GeometryRects(surface, color).Any(rect =>
            Near(rect.Left + rect.Width / 2, center) && Near(rect.Bottom, 192) && rect.Height > 8);
    }

    private static bool Near(double actual, double expected) => Math.Abs(actual - expected) < 0.05;

    private static IEnumerable<(Drawing Drawing, Matrix Transform)> ViewerDrawings(Visual surface)
    {
        DrawingGroup? drawing = VisualTreeHelper.GetDrawing(surface);
        return drawing is null ? [] : Traverse(drawing, Matrix.Identity);

        static IEnumerable<(Drawing Drawing, Matrix Transform)> Traverse(Drawing drawing, Matrix parent)
        {
            if (drawing is DrawingGroup group)
            {
                Matrix transform = group.Transform?.Value ?? Matrix.Identity;
                transform.Append(parent);
                foreach (Drawing item in group.Children)
                {
                    foreach ((Drawing child, Matrix position) in Traverse(item, transform))
                    {
                        yield return (child, position);
                    }
                }
            }
            else
            {
                yield return (drawing, parent);
            }
        }
    }

    [Flags]
    private enum ChartEffect
    {
        HeldLong = 1,
        Explosion = 2,
        Beam = 4,
        Judgment = 8,
        Glow = 16,
    }
}
