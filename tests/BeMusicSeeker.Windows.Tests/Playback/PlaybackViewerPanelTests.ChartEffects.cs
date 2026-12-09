using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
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
    private static readonly Color WhiteKey = Color.FromRgb(0xbe, 0xbe, 0xbe);
    private static readonly Color BlueKey = Color.FromRgb(0x50, 0x74, 0xfe);
    private static readonly Color WhiteLongBody = Color.FromRgb(0x50, 0x50, 0x50);
    private static readonly Color BlueLongBody = Color.FromRgb(0x22, 0x31, 0x6b);
    private static readonly Color HeldWhiteLong = Color.FromRgb(0x94, 0x94, 0x94);
    private static readonly Color HeldBlueLong = Color.FromRgb(0x3e, 0x5a, 0xc6);
    private static readonly Color WhiteBeam = Color.FromRgb(0x4f, 0x9f, 0xff);
    private static readonly Color BlueBeam = Color.FromRgb(0x9f, 0xfe, 0xff);
    private static readonly Color ScratchBeam = Color.FromRgb(0xae, 0xff, 0xff);
    private static readonly Color BeatGlow = Color.FromRgb(0x00, 0xe1, 0xd8);
    private static readonly Color BombLight = Color.FromRgb(0x64, 0xde, 0xff);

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

                Seek(2.125);
                AwaitEffects(ChartEffect.Glow);
                Seek(1.2);
                AwaitEffects(all);
                AssertArrangedEffectPositions(surface, left);

                RenderTargetBitmap judgmentOn = RenderSurface(surface);
                Toggle("ShowJudgmentText");
                AwaitEffects(all & ~ChartEffect.Judgment);
                AssertPixelBounds(new Rect(left + (198 - 97) / 2d, 106, 97, 35),
                    ChangedPixels(RenderSurface(surface), judgmentOn));
                Toggle("ShowJudgmentText");
                AwaitEffects(all);

                var position = (PlaybackViewerNumberInput)editor.FindName("JudgmentPercent");
                position.TextEditor.Text = "1";
                PressKey(position.TextEditor, Key.Enter);
                Seek(1.01);
                AwaitViewerObservation(window, () => Near(surface.Settings.JudgmentPercent, 1)
                    && HasWarmJudgmentPixels(surface, top: 4), "upper-edge-great");
                RenderTargetBitmap upperEdge = RenderSurface(surface);
                Toggle("ShowJudgmentText");
                AwaitViewerObservation(window, () => !HasWarmJudgmentPixels(surface, top: 4),
                    "upper-edge-great-off");
                Rect upperBounds = ChangedPixels(upperEdge, RenderSurface(surface));
                AssertPixelBounds(new Rect(left + (198 - 97) / 2d, 0, 97, 35), upperBounds);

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

    /// <summary>beat DPの横線・拍グロー・左右のコンボ・ボムを照合します。ボムの中央越えと注記側のクリップ、横縮小の前後で円の直径が変わらないこと、間隔変更後の譜面幅とBGA位置を確認します。</summary>
    [TestMethod]
    public void BeatDoubleDrawsSplitFieldsAndClipsBombsAtOuterEdges()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            var hit = new PlaybackDisplayPoint(2, TimeSpan.FromSeconds(1));
            var earlier = new PlaybackDisplayPoint(0.5, TimeSpan.FromSeconds(0.25));
            PlaybackDisplayNote[] notes =
            [
                new(8, PlaybackNoteKind.Normal, hit, hit),
                new(7, PlaybackNoteKind.Normal, hit, hit),
                .. Enumerable.Repeat(new PlaybackDisplayNote(9, PlaybackNoteKind.Normal, hit, hit), 8),
                .. Enumerable.Repeat(new PlaybackDisplayNote(7, PlaybackNoteKind.Normal, earlier, earlier), 78),
            ];
            var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat14, 120, 120, notes,
                [new PlaybackMeasureLine(1, hit)], [new PlaybackDisplayControl(hit, PlaybackDisplayControlKind.Bpm, 120)]));
            PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default with
            {
                ViewHeight = 256,
                JudgmentPercent = 75,
                BombDiameter = 220,
                NoteWidthPercent = 10,
                ShowJudgmentText = true,
                ShowHitGlow = true,
            };
            var surface = new PlaybackChartViewerSurface { Data = data, Settings = settings, GreatLabel = BeMusicSeeker.Properties.Resources.Playback_viewer_great };
            var chartFrame = new Grid { Children = { surface } };
            var bga = new Border();
            var layout = new PlaybackChartViewerLayout { Width = 1100, Height = 256, Children = { chartFrame, bga } };
            var window = new Window
            {
                Content = layout,
                SizeToContent = SizeToContent.WidthAndHeight,
                ShowInTaskbar = false,
                ShowActivated = false,
            };
            scope.ShowAndWaitForContentRendered(window);
            const double left = 84;
            const double right = left + 198 + 42;
            const double outerRight = right + 198;
            Draw(1);

            Rect[] red = GeometryRects(surface, Colors.Red).OrderBy(rect => rect.Left).ToArray();
            Assert.HasCount(2, red);
            AssertRect(new Rect(left, 188, 198, 4), red[0]);
            AssertRect(new Rect(right, 188, 198, 4), red[1]);
            Rect[] measures = GeometryRects(surface, Colors.White).OrderBy(rect => rect.Left).ToArray();
            Assert.HasCount(2, measures);
            AssertRect(new Rect(left, 191, 198, 1), measures[0]);
            AssertRect(new Rect(right, 191, 198, 1), measures[1]);
            AssertRect(new Rect(outerRight, 191, 8, 1), GeometryRects(surface, Colors.Lime).Single());
            AssertRect(new Rect(left + 2, -63, 41, 255), GradientRects(surface, ScratchBeam).Single());
            AssertRect(new Rect(left + 174, -63, 22, 255),
                GradientRects(surface, WhiteBeam).Single(rect => rect.Left < right));

            Rect[] glow = GradientRects(surface, BeatGlow).OrderBy(rect => rect.Left).ToArray();
            Assert.HasCount(2, glow);
            AssertRect(new Rect(left, 168, 198, 20), glow[0]);
            AssertRect(new Rect(right, 168, 198, 20), glow[1]);
            // 78打点の後、同時刻に左を2打、右を8打します。各面で保持する判定は80と88です。
            surface.Settings = settings with { ShowHitExplosion = false, ShowKeyBeam = false };
            Draw(1);
            RenderTargetBitmap first = RenderSurface(surface);
            AssertCombo(first, (int)left, zeroLast: true);
            AssertCombo(first, (int)right, zeroLast: false);

            // ボムが消える時刻への到着でも、各面のコンボは500msまで同じ値を復元します。
            Color strongGlow = PixelAt(first, 126, 185);
            Draw(1.375);
            RenderTargetBitmap beforeExpiry = RenderSurface(surface);
            Color weakGlow = PixelAt(beforeExpiry, 126, 185);
            Assert.IsTrue(strongGlow.G > weakGlow.G * 3 && weakGlow.G > 0,
                $"グローは拍頭で強く、0.7拍以降も消えません。拍頭={strongGlow}、減衰後={weakGlow}");
            AssertCombo(beforeExpiry, (int)left, zeroLast: true);
            AssertCombo(beforeExpiry, (int)right, zeroLast: false);
            Draw(1.5);
            Assert.IsTrue(Ink(RenderSurface(surface), new Int32Rect((int)left, 104, 438, 39)).IsEmpty);
            Assert.HasCount(2, GradientRects(surface, BeatGlow).ToArray());

            // 右面の打点からのボムで差が生まれないよう、左打点だけの譜面で越境を確認します。
            surface.Data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat14, 120, 120,
                notes.Take(2).ToArray(), [], []));
            surface.Settings = settings with { ShowHitExplosion = false, ShowKeyBeam = false, ShowJudgmentText = false, ShowHitGlow = false };
            Draw(1.06);
            RenderTargetBitmap without = RenderSurface(surface);
            surface.Settings = surface.Settings with { ShowHitExplosion = true };
            Draw(1.06);
            RenderTargetBitmap withBomb = RenderSurface(surface);
            Assert.AreEqual(Colors.Black, PixelAt(without, 300, 189));
            Assert.IsFalse(PixelsEqual(without, withBomb, 288, 150, 30, 46), "ボムが黒い中央の余白に広がります。");
            Assert.IsFalse(PixelsEqual(without, withBomb, 328, 160, 15, 32), "ボムが右面に達します。");
            Assert.IsTrue(PixelsEqual(without, withBomb, 4, 145, 78, 70), "外側の注記欄の画素は変化しません。");
            Draw(1.25);
            RenderTargetBitmap expiredBomb = RenderSurface(surface);
            surface.Settings = surface.Settings with { ShowHitExplosion = false };
            Draw(1.25);
            Assert.IsTrue(PixelsEqual(expiredBomb, RenderSurface(surface), 0, 0, 606, 256), "250msでボムの画素が消えます。");

            double oldBgaX = bga.TranslatePoint(new Point(), layout).X;
            surface.Settings = surface.Settings with { BeatDoubleGap = 0, Mode = PlaybackChartViewerMode.Beat };
            Draw(1);
            Assert.AreEqual(564d, surface.ActualWidth, 0.05);
            Assert.AreEqual(oldBgaX - 21, bga.TranslatePoint(new Point(), layout).X, 0.05);
            Rect[] boundaries = GeometryRects(surface, Color.FromRgb(0x40, 0x40, 0x40))
                .Where(rect => Near(rect.Top, 0) && Near(rect.Height, 256) && rect.Left >= 279 && rect.Left < 285)
                .OrderBy(rect => rect.Left).ToArray();
            Assert.HasCount(2, boundaries);
            AssertRect(new Rect(280, 0, 2, 256), boundaries[0]);
            AssertRect(new Rect(282, 0, 2, 256), boundaries[1]);

            surface.Settings = surface.Settings with { BeatDoubleGap = 42 };
            Draw(1);
            Assert.AreEqual(606d, surface.ActualWidth, 0.05);
            Assert.AreEqual(oldBgaX, bga.TranslatePoint(new Point(), layout).X, 0.05);

            layout.Width = 500;
            Draw(1);
            Assert.AreEqual(500d * 606 / (606 + 256), surface.ActualWidth, 0.05);
            surface.Settings = surface.Settings with { BeatDoubleGap = 0 };
            Draw(1);
            Assert.AreEqual(500d * 564 / (564 + 256), surface.ActualWidth, 0.05);
            Assert.AreEqual(surface.ActualWidth, bga.TranslatePoint(new Point(), layout).X, 0.05);

            // 内側の単打を表示の高さの半分に置き、レーン外周と上下端から発光域を離します。
            surface.Data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat14, 120, 120,
                [new(7, PlaybackNoteKind.Normal, hit, hit)], [], []));
            surface.Settings = settings with
            {
                Mode = PlaybackChartViewerMode.Game,
                JudgmentPercent = 50,
                BombDiameter = 100,
                ShowKeyBeam = false,
                ShowJudgmentText = false,
                ShowHitGlow = false,
            };
            Rect natural = MeasureBomb(1100);
            Rect compressed = MeasureBomb(500);
            Assert.AreEqual(natural.Width, compressed.Width, 4, "横縮小でボムの横径を変えません。");
            Assert.AreEqual(natural.Height, compressed.Height, 4, "横縮小でボムの縦径を変えません。");

            Rect MeasureBomb(double availableWidth)
            {
                layout.Width = availableWidth;
                surface.Settings = surface.Settings with { ShowHitExplosion = false };
                Draw(1.17);
                double chartWidth = surface.ActualWidth;
                Assert.AreEqual(606 * Math.Min(1, availableWidth / (606 + 256)), chartWidth, 0.05);
                RenderTargetBitmap off = RenderSurface(surface);
                surface.Settings = surface.Settings with { ShowHitExplosion = true };
                Draw(1.17);
                Rect bounds = ChangedPixels(off, RenderSurface(surface));
                Assert.IsTrue(!bounds.IsEmpty && bounds.Width <= 102 && bounds.Height <= 102,
                    $"発光域があり、縦・横径は設定最大の100 DIP以内です（画素への丸めを2画素まで許容）。{bounds}");
                Assert.AreEqual(bounds.Width, bounds.Height, 6, $"発光域の縦・横径が揃います。{bounds}");
                Assert.AreEqual(128, bounds.Y + bounds.Height / 2, 2, "判定線下端が円の中心です。");
                return bounds;
            }

            void Draw(double seconds)
            {
                surface.SetPosition(TimeSpan.FromSeconds(seconds));
                TestUiDispatcherHost.ProcessQueuedPresentation();
            }
        });
    }

    /// <summary>PMSの三群の文字と最新の群の数字を実描画で照合します。色の周期、拡大と上下端、拍軸での非表示を確認します。</summary>
    [TestMethod]
    public void PopnJudgmentDrawsThreeLabelsAndOneComboWithBoundedScaling()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            var hit = new PlaybackDisplayPoint(2, TimeSpan.FromSeconds(1));
            // 3群に計8打点を置き、最後の群だけに数字8が出ます。
            var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Popn9, 120, 120,
                [new(1, PlaybackNoteKind.Normal, hit, hit), new(5, PlaybackNoteKind.Normal, hit, hit),
                    .. Enumerable.Repeat(new PlaybackDisplayNote(9, PlaybackNoteKind.Normal, hit, hit), 6)], [], []));
            PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default with
            {
                ViewHeight = 256,
                JudgmentPercent = 75,
                KeyWidth = 64,
                ShowJudgmentText = true,
                ShowHitExplosion = false,
            };
            var surface = new PlaybackChartViewerSurface { Data = data, Settings = settings, CoolLabel = BeMusicSeeker.Properties.Resources.Playback_viewer_cool };
            var size = new Size(764, 256);
            Draw(1);
            RenderTargetBitmap withBeam = RenderSurface(surface);
            foreach (int center in new[] { 118, 382, 646 })
            {
                Color beam = PixelAt(withBeam, center, 180);
                Assert.IsTrue(IsMagenta(beam), $"押下したPMS鍵のキービームがマゼンタです。X={center}, 色={beam}");
            }

            surface.Settings = settings with { ShowKeyBeam = false };
            Draw(1);
            RenderTargetBitmap first = RenderSurface(surface);
            foreach (double x in new[] { 134.5, 333, 531.5 })
            {
                AssertColoredShape(first, new Rect(x, 118, 98, 19));
            }
            Assert.IsTrue(Ink(first, new Int32Rect(84, 138, 420, 19)).IsEmpty, "左と中央の群に数字は表示しません。");
            Rect digit = new(572.5, 138, 16, 19);
            AssertColoredShape(first, digit);
            AssertEight(first, new Int32Rect(572, 138, 17, 19));
            AssertPhase(first, bluePink: true);

            Draw(1.0625);
            AssertPhase(RenderSurface(surface), bluePink: false);
            Draw(1.125);
            AssertPhase(RenderSurface(surface), bluePink: true);

            // 判定以外の画素を差し引き、枠の上下に寄っても字形を切らずに収まることを確認します。
            foreach (double offset in new[] { -1080d, 1080d })
            {
                surface.Settings = settings with { ShowKeyBeam = false, ShowJudgmentText = false };
                Draw(1);
                RenderTargetBitmap off = RenderSurface(surface);
                surface.Settings = surface.Settings with { JudgmentOffsetY = offset, JudgmentScalePercent = 400, ShowJudgmentText = true };
                Draw(1);
                Rect bounds = ChangedPixels(off, RenderSurface(surface));
                Assert.IsFalse(bounds.IsEmpty);
                Assert.IsTrue(bounds.Left >= 83 && bounds.Right <= 681, $"判定全体が譜面の左右に収まります。{bounds}");
                if (offset > 0)
                {
                    Assert.AreEqual(0, bounds.Top, 2);
                }
                else
                {
                    Assert.AreEqual(256, bounds.Bottom, 2);
                }
            }

            surface.Settings = settings with { ShowKeyBeam = false };
            Draw(1.5);
            Assert.IsTrue(Ink(RenderSurface(surface), new Int32Rect(84, 116, 596, 43)).IsEmpty);
            surface.Settings = settings with { Mode = PlaybackChartViewerMode.Time, ShowHitExplosion = true, ShowHitGlow = true };
            Draw(1);
            RenderTargetBitmap timeAxis = RenderSurface(surface);
            surface.Settings = surface.Settings with { ShowHitExplosion = false, ShowHitGlow = false, ShowJudgmentText = false, ShowKeyBeam = false };
            Draw(1);
            Assert.IsTrue(ChangedPixels(timeAxis, RenderSurface(surface)).IsEmpty, "時間軸では演奏の演出が描画されません。");

            static bool IsMagenta(Color color) => color.R - color.G > 20 && color.B - color.G > 20;

            static void AssertPhase(RenderTargetBitmap bitmap, bool bluePink)
            {
                Color[] upper = ReadColors(bitmap, new Int32Rect(134, 118, 99, 5));
                Color[] lower = ReadColors(bitmap, new Int32Rect(134, 132, 99, 5));
                if (bluePink)
                {
                    Assert.IsTrue(upper.Any(c => c.B - c.R > 20 && c.B - c.G > 15));
                    Assert.IsTrue(lower.Any(IsMagenta));
                }
                else
                {
                    Assert.IsTrue(upper.Any(c => c.R - c.G > 20 && c.R - c.B > 20));
                    Assert.IsTrue(lower.Any(c => c.G - c.R > 10 && c.G - c.B > 20));
                }
            }

            void Draw(double seconds)
            {
                surface.SetPosition(TimeSpan.FromSeconds(seconds));
                surface.Measure(size);
                surface.Arrange(new Rect(size));
            }
        });
    }

    private static bool HasWarmJudgmentPixels(PlaybackChartViewerSurface surface, int top)
    {
        // このSP譜面では暖色の判定が出る高さに、青系のビームとLNだけが重なります。
        int left = (int)Math.Floor((surface.ActualWidth - 198) / 2) + 40;
        return ReadColors(RenderSurface(surface), new Int32Rect(left, top, 118, 35))
            .Any(color => color.R - color.G > 20);
    }

    private static void AssertCombo(RenderTargetBitmap bitmap, int fieldLeft, bool zeroLast)
    {
        AssertColoredShape(bitmap, new Rect(fieldLeft + 42, 106, 77, 35));
        AssertColoredShape(bitmap, new Rect(fieldLeft + 122, 106, 34, 35));
        AssertEight(bitmap, new Int32Rect(fieldLeft + 122, 106, 17, 35));
        var lastDigit = new Int32Rect(fieldLeft + 139, 106, 17, 35);
        if (zeroLast)
        {
            List<Rect> holes = DarkHoles(bitmap, lastDigit);
            Assert.HasCount(1, holes, "0はひとつの暗部を囲みます。");
            Rect hole = holes[0];
            Assert.IsTrue(hole.Height > 15 && hole.Top < 123 && hole.Bottom > 123,
                $"0の縦長い暗部が字形の中央を通ります。{hole}");
        }
        else
        {
            AssertEight(bitmap, lastDigit);
        }
    }

    private static void AssertEight(RenderTargetBitmap bitmap, Int32Rect area)
    {
        Rect[] holes = DarkHoles(bitmap, area).OrderBy(hole => hole.Top).ToArray();
        Assert.HasCount(2, holes, "8は上下に二つの暗部を持ちます。");
        Assert.IsTrue(holes[0].Bottom <= holes[1].Top);
    }

    private static List<Rect> DarkHoles(RenderTargetBitmap bitmap, Int32Rect area)
    {
        Color[] colors = ReadColors(bitmap, area);
        bool[] visited = new bool[colors.Length];
        var holes = new List<Rect>();
        var pending = new Queue<int>();
        for (int pixel = 0; pixel < colors.Length; pixel++)
        {
            if (visited[pixel] || IsInk(colors[pixel])) { continue; }

            bool touchesEdge = false;
            int count = 0;
            Rect bounds = Rect.Empty;
            Add(pixel);
            while (pending.TryDequeue(out int next))
            {
                int x = next % area.Width;
                int y = next / area.Width;
                count++;
                bounds.Union(new Rect(area.X + x, area.Y + y, 1, 1));
                touchesEdge |= x == 0 || x == area.Width - 1 || y == 0 || y == area.Height - 1;
                if (x > 0) { Add(next - 1); }
                if (x < area.Width - 1) { Add(next + 1); }
                if (y > 0) { Add(next - area.Width); }
                if (y < area.Height - 1) { Add(next + area.Width); }
            }

            if (!touchesEdge && count >= 3) { holes.Add(bounds); }
        }

        return holes;

        void Add(int pixel)
        {
            if (visited[pixel] || IsInk(colors[pixel])) { return; }
            visited[pixel] = true;
            pending.Enqueue(pixel);
        }
    }

    private static void AssertColoredShape(RenderTargetBitmap bitmap, Rect expected)
    {
        int left = (int)Math.Floor(expected.Left) - 2;
        int top = (int)Math.Floor(expected.Top) - 2;
        var area = new Int32Rect(left, top, (int)Math.Ceiling(expected.Right) + 2 - left, (int)Math.Ceiling(expected.Bottom) + 2 - top);
        Color[] colors = ReadColors(bitmap, area);
        AssertPixelBounds(expected, PixelBounds(area, i => IsInk(colors[i])));
        Assert.IsTrue(colors.Count(IsInk) < expected.Width * expected.Height * 0.8, "字形の周りと内側に暗部が残ります。");
    }

    private static void AssertPixelBounds(Rect expected, Rect bounds)
    {
        Assert.IsFalse(bounds.IsEmpty, $"文字領域に色の付いた字形があります。{expected}");
        Assert.AreEqual(expected.Left, bounds.Left, 2);
        Assert.AreEqual(expected.Right, bounds.Right, 2);
        Assert.AreEqual(expected.Top, bounds.Top, 2);
        Assert.AreEqual(expected.Bottom, bounds.Bottom, 2);
    }

    private static bool IsInk(Color color)
        => Math.Max(color.R, Math.Max(color.G, color.B)) - Math.Min(color.R, Math.Min(color.G, color.B)) > 30;

    private static Rect Ink(RenderTargetBitmap bitmap, Int32Rect area)
    {
        Color[] colors = ReadColors(bitmap, area);
        return PixelBounds(area, i => IsInk(colors[i]));
    }

    private static Rect ChangedPixels(RenderTargetBitmap before, RenderTargetBitmap after)
    {
        Assert.AreEqual(before.PixelWidth, after.PixelWidth);
        Assert.AreEqual(before.PixelHeight, after.PixelHeight);
        var area = new Int32Rect(0, 0, before.PixelWidth, before.PixelHeight);
        Color[] previous = ReadColors(before, area);
        Color[] current = ReadColors(after, area);
        return PixelBounds(area, i => Math.Abs(previous[i].R - current[i].R) > 4
            || Math.Abs(previous[i].G - current[i].G) > 4 || Math.Abs(previous[i].B - current[i].B) > 4);
    }

    private static Rect PixelBounds(Int32Rect area, Func<int, bool> visible)
    {
        Rect bounds = Rect.Empty;
        for (int i = 0; i < area.Width * area.Height; i++)
        {
            if (visible(i)) { bounds.Union(new Rect(area.X + i % area.Width, area.Y + i / area.Width, 1, 1)); }
        }

        return bounds;
    }

    private static Color[] ReadColors(RenderTargetBitmap bitmap, Int32Rect area)
    {
        int width = area.Width;
        int count = width * area.Height;
        byte[] bytes = new byte[count * 4];
        bitmap.CopyPixels(area, bytes, width * 4, 0);
        var colors = new Color[count];
        for (int i = 0; i < count; i++)
        {
            int offset = i * 4;
            colors[i] = Color.FromRgb(bytes[offset + 2], bytes[offset + 1], bytes[offset]);
        }

        return colors;
    }

    private static RenderTargetBitmap RenderSurface(PlaybackChartViewerSurface surface)
    {
        var bitmap = new RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(surface);
        return bitmap;
    }

    private static Color PixelAt(RenderTargetBitmap bitmap, int x, int y)
    {
        byte[] pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
    }

    private static bool PixelsEqual(RenderTargetBitmap one, RenderTargetBitmap two, int x, int y, int width, int height)
    {
        byte[] first = new byte[4 * width * height];
        byte[] second = new byte[first.Length];
        var region = new Int32Rect(x, y, width, height);
        one.CopyPixels(region, first, 4 * width, 0);
        two.CopyPixels(region, second, 4 * width, 0);
        return first.AsSpan().SequenceEqual(second);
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
            if (drawing is GeometryDrawing { Geometry: EllipseGeometry })
            {
                visible |= ChartEffect.Explosion;
            }
            else if (drawing is GeometryDrawing { Geometry: RectangleGeometry rectangle, Brush: SolidColorBrush brush }
                && Near(rectangle.Rect.Bottom, 192) && rectangle.Rect.Height > 8
                && (brush.Color == HeldWhiteLong || brush.Color == HeldBlueLong))
            {
                visible |= ChartEffect.HeldLong;
            }
            else if (drawing is GeometryDrawing { Geometry: RectangleGeometry, Brush: LinearGradientBrush gradient })
            {
                Color bottom = gradient.GradientStops[^1].Color;
                if (bottom == WhiteBeam || bottom == BlueBeam || bottom == ScratchBeam)
                {
                    visible |= ChartEffect.Beam;
                }
                else if (bottom == BeatGlow)
                {
                    visible |= ChartEffect.Glow;
                }
            }
        }

        return HasWarmJudgmentPixels(surface, top: 106) ? visible | ChartEffect.Judgment : visible;
    }

    private static void AssertArrangedEffectPositions(PlaybackChartViewerSurface surface, double left)
    {
        // 1.2秒では元5鍵のLNを150ms保持し、CN・HCNの始端と通常打鍵が直近の判定です。
        Assert.IsTrue(GeometryRects(surface, HeldWhiteLong).Any(rect => Near(rect.Left, left + 88)
            && Near(rect.Width, 22) && Near(rect.Top, 57.6) && Near(rect.Bottom, 192)));
        Assert.IsTrue(HasBeam(WhiteBeam, left + 88, 22), "元5鍵の持続ビームは画面の3列目です。");
        Assert.IsTrue(HasBeam(BlueBeam, left + 112, 17), "元7鍵の持続ビームは画面の4列目です。");
        Assert.IsTrue(HasBeam(BlueBeam, left + 155, 17), "元4鍵の持続ビームは画面の6列目です。");

        (Drawing Drawing, Matrix Transform)[] drawings = ViewerDrawings(surface).ToArray();
        foreach (double center in new[] { left + 77.5, left + 120.5, left + 163.5 })
        {
            Assert.IsTrue(drawings.Any(item => item.Drawing is GeometryDrawing
            { Geometry: EllipseGeometry ellipse, Brush: SolidColorBrush { Color: var color } }
                && color == Colors.White && Near(item.Transform.Transform(ellipse.Center).X, center)
                && Near(item.Transform.Transform(ellipse.Center).Y, 192)), $"ボムの白い核 {center}");
            Assert.IsTrue(drawings.Any(item => item.Drawing is GeometryDrawing
            { Geometry: EllipseGeometry ellipse, Pen.Brush: SolidColorBrush { Color: var color } }
                && color == BombLight && Near(item.Transform.Transform(ellipse.Center).X, center)
                && Near(item.Transform.Transform(ellipse.Center).Y, 192)), $"ボムの青い光輪 {center}");
        }

        Rect glow = GradientRects(surface, BeatGlow).Single();
        AssertRect(new Rect(left, 168, 198, 20), glow);
        bool HasBeam(Color color, double x, double width) => GradientRects(surface, color).Any(rect =>
            Near(rect.Left, x) && Near(rect.Bottom, 192) && Near(rect.Width, width) && Near(rect.Height, 255));
    }

    private static IEnumerable<Rect> GradientRects(PlaybackChartViewerSurface surface, Color end)
        => ViewerDrawings(surface)
            .Where(item => item.Drawing is GeometryDrawing
            {
                Geometry: RectangleGeometry,
                Brush: LinearGradientBrush gradient,
            } && gradient.GradientStops[0].Color.A == 0 && gradient.GradientStops[^1].Color == end)
            .Select(item => new MatrixTransform(item.Transform).TransformBounds(item.Drawing.Bounds));

    private static void AssertRect(Rect expected, Rect actual)
    {
        Assert.AreEqual(expected.X, actual.X, 0.05);
        Assert.AreEqual(expected.Y, actual.Y, 0.05);
        Assert.AreEqual(expected.Width, actual.Width, 0.05);
        Assert.AreEqual(expected.Height, actual.Height, 0.05);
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
