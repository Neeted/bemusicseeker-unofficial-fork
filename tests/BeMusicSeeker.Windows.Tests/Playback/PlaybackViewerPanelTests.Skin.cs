using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.Views;
using Ribbit.BMS;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaybackViewerPanelTests
{
    /// <summary>実描画の通常ボムはノーツの前から注記欄とDPの間隔を越えて広がり、譜面枠で止まります。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ViewerHitExplosionSpreadsAcrossTheChartFrame(bool useSprite)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            const double visibleTap = 1.075;
            const double position = 1.065;
            var chart = new SkinProbe(PlaybackLaneMode.Beat14, [SkinTap(8, 1), SkinTap(7, 1), SkinTap(7, visibleTap)]);
            PlaybackChartViewerSettings settings = SkinProbe.Settings with
            {
                ShowHitExplosion = true,
                BombDiameter = 270,
                HitExplosionSkin = useSprite ? PlaybackChartViewerHitExplosionSkin.Ninth : PlaybackChartViewerHitExplosionSkin.Standard,
            };
            SkinPixels plain = chart.Render(position, settings with { ShowHitExplosion = false });
            SkinPixels bomb = chart.Render(position, settings);

            Assert.IsTrue(bomb.DiffersFrom(plain, new Int32Rect(0, 0, chart.Left, SkinProbe.Height)), "ボムが注記欄まで広がります。");
            PlaybackChartViewerLaneSpan partner = chart.Layout.PlayFields[1];
            int rightField = chart.Left + (int)Math.Ceiling(partner.X);
            Assert.IsTrue(bomb.DiffersFrom(plain, new Int32Rect(rightField, 0, (int)partner.Width, SkinProbe.Height)),
                "ボムがDPの間隔を越えます。");
            int keyCenter = chart.LaneCenter(7);
            int middle = (int)Math.Round(SkinProbe.GameY(visibleTap - position) - settings.NoteThickness / 2);
            int radius = (int)(settings.NoteThickness / 4);
            var note = new Int32Rect(keyCenter - radius, middle - radius, 2 * radius + 1, 2 * radius + 1);
            Assert.IsTrue(bomb.DiffersFrom(plain, note), "手前のボムが可視ノーツの画素を変えます。");
            Assert.IsFalse(bomb.DiffersFrom(plain, new Int32Rect(0, SkinProbe.Height, chart.Width, SkinProbe.Margin)),
                "ボムは譜面枠の下へ描きません。");
        });
    }

    /// <summary>保持ボムはビームと保持強調を消しても表示され、同じレーンの通常ボムを抑え、終端では通常ボムへ戻ります。</summary>
    [TestMethod]
    public void ViewerHeldExplosionRestoresFromTheCurrentPosition()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            var chart = new SkinProbe(PlaybackLaneMode.Beat7,
                [SkinTap(8, 0.98), new(8, PlaybackNoteKind.Charge, SkinPoint(1), SkinPoint(2))]);
            PlaybackChartViewerSettings held = SkinProbe.Settings with
            {
                ShowHitExplosion = true,
                HitExplosionSkin = PlaybackChartViewerHitExplosionSkin.Standard,
                HeldLongExplosionSkin = PlaybackChartViewerHeldLongExplosionSkin.SmogStar,
                BombDiameter = 165,
            };
            PlaybackChartViewerSettings hitOnly = held with { HeldLongExplosionSkin = PlaybackChartViewerHeldLongExplosionSkin.None };
            PlaybackChartViewerSettings off = held with { ShowHitExplosion = false };
            Int32Rect frame = chart.Frame;
            const double first = 1.075;
            SkinPixels firstHeld = chart.Render(first, held);
            Assert.IsTrue(firstHeld.DiffersFrom(chart.Render(first, off), frame), "保持演出はビームの設定から独立します。");
            Assert.IsFalse(firstHeld.DiffersFrom(chart.Render(first, held with
            {
                HitExplosionSkin = PlaybackChartViewerHitExplosionSkin.Ninth,
            }), frame), "保持中は通常ボムの種類を変えても同じ演出が出ます。");
            Assert.IsTrue(chart.Render(1.68, held).DiffersFrom(chart.Render(1.68, off), frame), "保持が続く間は演出を表示します。");

            SkinPixels end = chart.Render(2, held);
            Assert.IsFalse(end.DiffersFrom(chart.Render(2, hitOnly), frame), "終端では保持表示の設定から独立して通常ボムを描きます。");
            Assert.IsTrue(end.DiffersFrom(chart.Render(2, off), frame), "終端の配送で通常ボムが表示されます。");
            Assert.IsFalse(chart.Render(0.75, held).DiffersFrom(chart.Render(0.75, off), frame), "始端まで戻ると保持演出は残りません。");
            Assert.IsFalse(firstHeld.DiffersFrom(chart.Render(first, held), frame), "同じ保持位置に戻ると元の演出表示を復元します。");
        });
    }

    /// <summary>キービームは表示を維持しながら、同じレーンのLN胴の背後に描かれます。</summary>
    [TestMethod]
    public void ViewerKeyBeamIsBehindTheLongBody()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            const double position = 1.1;
            const double end = 1.3;
            var chart = new SkinProbe(PlaybackLaneMode.Beat7, [new(1, PlaybackNoteKind.Long, SkinPoint(1), SkinPoint(end))]);
            PlaybackChartViewerSettings settings = SkinProbe.Settings with { KeyBeamLength = 100 };
            SkinPixels withoutBeam = chart.Render(position, settings);
            SkinPixels withBeam = chart.Render(position, settings with { ShowKeyBeam = true });
            int x = chart.LaneCenter(1);
            double endY = SkinProbe.GameY(end - position);
            int beforeBody = (int)((SkinProbe.Judge - settings.KeyBeamLength + endY - settings.NoteThickness) / 2);
            int insideBody = (int)((SkinProbe.Judge + endY) / 2);

            Assert.AreNotEqual(withoutBeam.At(x, beforeBody), withBeam.At(x, beforeBody), "LN胴より上に伸びるビームを表示します。");
            Assert.AreEqual(withoutBeam.At(x, insideBody), withBeam.At(x, insideBody), "LN胴がビームを覆います。");
        });
    }

    /// <summary>画面下端に一部見えるPMS Defaultの頭は、同じ物理行にわずかに掛かる頭を足しても消えません。</summary>
    [TestMethod]
    public void ViewerPmsDefaultDrawsTheVisibleHeadAtTheLowerEdge()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            const int lane = 2;
            const double position = 1;
            PlaybackChartViewerSettings settings = SkinProbe.Settings with
            {
                Mode = PlaybackChartViewerMode.Time,
                PmsNoteSkin = PlaybackChartViewerPmsNoteSkin.Default,
            };
            double edge = SkinProbe.Height + 2 * settings.NoteThickness;
            PlaybackDisplayNote visible = SkinTap(lane, AtY(edge - 0.98));
            PlaybackDisplayNote shallow = SkinTap(lane, AtY(edge - 0.001));
            var blank = new SkinProbe(PlaybackLaneMode.Popn9, []);
            PlaybackChartViewerLane column = blank.Layout.Lanes.Single(item => item.Input == lane);
            var row = new Int32Rect(blank.Left + (int)column.X, SkinProbe.Height - 1, (int)column.Width, 1);
            SkinPixels background = blank.Render(position, settings);
            Assert.IsTrue(new SkinProbe(PlaybackLaneMode.Popn9, [visible]).Render(position, settings).DiffersFrom(background, row));
            Assert.IsTrue(new SkinProbe(PlaybackLaneMode.Popn9, [visible, shallow]).Render(position, settings).DiffersFrom(background, row));

            double AtY(double y) => position + (SkinProbe.Judge - y) / settings.TimePixelsPerSecond;
        });
    }

    /// <summary>48鍵で背景と境界線の強度を個別に0へ変えると、片方だけが黒くなり、中央の白線は残ります。</summary>
    [TestMethod]
    public void ViewerLaneIntensitiesTintOnlyTheirOwnBands()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            PlaybackChartViewerSettings full = SkinProbe.Settings with
            {
                LaneLineThickness = 2,
                LaneBackgroundIntensity = 100,
                LaneLineIntensity = 100,
            };
            var chart = new SkinProbe(PlaybackLaneMode.Keyboard48, [], full);
            const int y = 20;
            int center = chart.LaneCenter(1);
            int boundary = chart.Left + (int)chart.Layout.Lanes.Single(lane => lane.Input == 1).X - 1;
            int middle = chart.Left + (int)chart.Layout.PlayFields[0].Width;
            SkinPixels normal = chart.Render(0, full);
            SkinPixels noBackground = chart.Render(0, full with { LaneBackgroundIntensity = 0 });
            SkinPixels noDivider = chart.Render(0, full with { LaneLineIntensity = 0 });
            uint black = normal.At(0, y);
            Assert.AreNotEqual(black, normal.At(center, y));
            Assert.AreNotEqual(black, normal.At(boundary, y));
            Assert.AreNotEqual(black, normal.At(middle, y));
            Assert.AreEqual((black, normal.At(boundary, y), normal.At(middle, y)),
                (noBackground.At(center, y), noBackground.At(boundary, y), noBackground.At(middle, y)));
            Assert.AreEqual((normal.At(center, y), black, normal.At(middle, y)),
                (noDivider.At(center, y), noDivider.At(boundary, y), noDivider.At(middle, y)));
        });
    }

    /// <summary>同梱の判定素材は表示し、通常版は色が進み、非点滅版は同じコマを使い続けます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ViewerBitmapJudgmentsAnimateOnlyForTheSelectedVersion(bool tricolor)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            var chart = new SkinProbe(PlaybackLaneMode.Beat7, [SkinTap(4, 1)]);
            PlaybackChartViewerSettings still = SkinProbe.Settings with
            {
                ShowJudgmentText = true,
                JudgmentSkin = tricolor ? PlaybackChartViewerJudgmentSkin.TricolorStatic : PlaybackChartViewerJudgmentSkin.DefaultStatic,
            };
            PlaybackChartViewerSettings animated = still with
            {
                JudgmentSkin = tricolor ? PlaybackChartViewerJudgmentSkin.Tricolor : PlaybackChartViewerJudgmentSkin.Default,
            };
            const double firstPosition = 1.02;
            Int32Rect label = chart.Frame;
            SkinPixels hidden = chart.Render(firstPosition, SkinProbe.Settings);
            SkinPixels stillFirst = chart.Render(firstPosition, still);
            SkinPixels animatedFirst = chart.Render(firstPosition, animated);
            Assert.IsTrue(stillFirst.DiffersFrom(hidden, label), "非点滅版を表示します。");
            Assert.IsTrue(animatedFirst.DiffersFrom(hidden, label), "通常版を表示します。");

            double[] laterPositions = [1.09, 1.17, 1.26, 1.38];
            Assert.IsTrue(laterPositions.Any(position => chart.Render(position, animated).DiffersFrom(animatedFirst, label)),
                "通常版の表示は進行とともに変わります。");
            Assert.IsFalse(laterPositions.Any(position => chart.Render(position, still).DiffersFrom(stillFirst, label)),
                "非点滅版の表示は進行しても変わりません。");
        });
    }

    /// <summary>同じ桁数では末尾の絵だけが切り替わり、桁が増えると一セル分広がります。狭いプレイ面でも判定全体を同じ幅で中央に表示します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ViewerCentersJudgmentWithFixedComboCells(bool tricolor)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            var chart = new SkinProbe(PlaybackLaneMode.Beat7,
                [.. Enumerable.Repeat(SkinTap(4, 1), 99), SkinTap(4, 2), .. Enumerable.Repeat(SkinTap(4, 3), 10),
                    SkinTap(4, 4), SkinTap(4, 5)]);
            PlaybackChartViewerSettings settings = SkinProbe.Settings with
            {
                ShowJudgmentText = true,
                JudgmentSkin = tricolor ? PlaybackChartViewerJudgmentSkin.TricolorStatic : PlaybackChartViewerJudgmentSkin.DefaultStatic,
            };
            PlaybackChartViewerSettings narrow = settings with { KeyWidth = 5, BlackKeyWidth = 5, ScratchWidth = 5 };
            chart.Render(1.04, settings);
            Rect[] at99 = chart.ImageRects();
            chart.Render(2.04, settings);
            Rect[] at100 = chart.ImageRects();
            Assert.HasCount(3, at99);
            Assert.HasCount(4, at100);
            foreach (Rect[] cells in new[] { at99, at100 })
            {
                Assert.AreEqual(chart.Width / 2d, (cells[0].Left + cells[^1].Right) / 2, 1e-6);
                Assert.IsTrue(cells.Skip(1).All(cell => cell.Width == cells[1].Width));
            }
            double width99 = at99[^1].Right - at99[0].Left;
            Assert.AreEqual(width99 + at99[1].Width, at100[^1].Right - at100[0].Left, 1e-6);
            chart.Render(2.04, narrow);
            CollectionAssert.AreEqual(at100, chart.ImageRects(), "狭い面でもセルの並びと幅を保ちます。");

            // 110、111、112の順に実際の末尾だけが描き替わることを確認します。
            SkinPixels previous = chart.Render(3.04, settings);
            CollectionAssert.AreEqual(at100, chart.ImageRects());
            int lastX = (int)Math.Floor(at100[^1].Left);
            var prefix = new Int32Rect(0, 0, lastX, SkinProbe.Height);
            var lastCell = new Int32Rect(lastX, 0, (int)Math.Ceiling(at100[^1].Right) - lastX, SkinProbe.Height);
            foreach (double position in new[] { 4.04, 5.04 })
            {
                SkinPixels current = chart.Render(position, settings);
                CollectionAssert.AreEqual(at100, chart.ImageRects(), "末尾の字形が変わっても文字と各桁を動かしません。");
                Assert.IsFalse(current.DiffersFrom(previous, prefix));
                Assert.IsTrue(current.DiffersFrom(previous, lastCell));
                previous = current;
            }
        });
    }

    /// <summary>PMSの三群は選択素材に影響されず、最新群が変わっても文字上端を揃え、末尾のコンボだけを移動します。</summary>
    [TestMethod]
    public void ViewerPopnKeepsLabelsAlignedWhenTheComboMoves()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            var chart = new SkinProbe(PlaybackLaneMode.Popn9, [SkinTap(2, 1), SkinTap(8, 1), SkinTap(5, 1.01), SkinTap(8, 1.2)]);
            PlaybackChartViewerSettings settings = SkinProbe.Settings with
            {
                ShowJudgmentText = true,
                JudgmentScalePercent = 155,
                JudgmentOffsetY = -14,
            };
            SkinPixels first = chart.Render(1.12, settings);
            SkinPixels moved = chart.Render(1.23, settings with { JudgmentSkin = PlaybackChartViewerJudgmentSkin.Default });
            Assert.IsFalse(moved.DiffersFrom(chart.Render(1.23, settings), chart.Frame), "PMSでは専用判定を描きます。");

            PlaybackChartViewerSettings hidden = settings with { ShowJudgmentText = false };
            SkinPixels firstWithoutJudgments = chart.Render(1.12, hidden);
            SkinPixels movedWithoutJudgments = chart.Render(1.23, hidden);
            (int[] First, int[] Moved)[] groupRows = chart.Layout.JudgmentGroups.Select(group =>
            {
                int center = chart.Left + (int)group.Center;
                int width = (int)(group.Width / 2);
                var strip = new Int32Rect(center - width / 2, 0, width, SkinProbe.Height);
                return (First: first.ChangedRows(firstWithoutJudgments, strip), Moved: moved.ChangedRows(movedWithoutJudgments, strip));
            }).ToArray();
            foreach ((int[] First, int[] Moved) group in groupRows)
            {
                Assert.IsNotEmpty(group.First);
                Assert.IsNotEmpty(group.Moved);
                Assert.AreEqual(groupRows[0].First[0], group.First[0], "三群の文字上端は共通です。");
                Assert.AreEqual(group.First[0], group.Moved[0], "コンボが移動しても文字上端を保ちます。");
            }

            Assert.IsGreaterThan(groupRows[1].Moved[^1], groupRows[1].First[^1], "中央の数字が消えます。");
            Assert.IsGreaterThan(groupRows[2].First[^1], groupRows[2].Moved[^1], "右の文字の下に数字が移動します。");
            Assert.AreEqual(groupRows[0].First[^1], groupRows[0].Moved[^1]);
        });
    }

    private static PlaybackDisplayPoint SkinPoint(double seconds) => new(seconds * 2, TimeSpan.FromSeconds(seconds));

    private static PlaybackDisplayNote SkinTap(int lane, double seconds) => new(lane, PlaybackNoteKind.Normal, SkinPoint(seconds), SkinPoint(seconds));

    private sealed class SkinProbe
    {
        internal const int Height = 240;
        internal const int Judge = 180;
        internal const int Margin = 20;

        internal static readonly PlaybackChartViewerSettings Settings = new()
        {
            ViewHeight = Height,
            JudgmentPercent = 100d * Judge / Height,
            TimePixelsPerSecond = 200,
            BeatPixelsPerBeat = 60,
            NoteThickness = 9,
            ShowHitGlow = false,
            ShowHitExplosion = false,
            ShowKeyBeam = false,
            HighlightHeldLong = false,
            ShowJudgmentText = false,
        };

        private readonly PlaybackChartViewerSurface surface = new() { GreatLabel = "GREAT", CoolLabel = "COOL!!" };
        private readonly PlaybackChartViewerPlacement placement;
        private readonly PlaybackChartViewerData data;
        private Exception? renderFailure;

        internal SkinProbe(PlaybackLaneMode mode, PlaybackDisplayNote[] notes, PlaybackChartViewerSettings? settings = null)
        {
            settings ??= Settings;
            placement = new PlaybackChartViewerPlacement(mode, settings);
            Layout = new PlaybackChartViewerLanes(placement, settings);
            data = new PlaybackChartViewerData(new PlaybackDisplayData(mode, 120, 120, notes, [], []));
            surface.RenderFailed += ex => renderFailure = ex;
        }

        internal PlaybackChartViewerLanes Layout { get; }
        internal int Left => (Width - (int)Layout.Width) / 2;
        internal int Width => (int)Layout.Width + 168;
        internal Int32Rect Frame => new(0, 0, Width, Height);

        /// <summary>ボムを無効にした譜面面で、判定文字と各桁の画像の矩形を描画順に読みます。</summary>
        internal Rect[] ImageRects() => ImageRectsIn(VisualTreeHelper.GetDrawing(surface)).ToArray();

        private static IEnumerable<Rect> ImageRectsIn(Drawing drawing) => drawing switch
        {
            ImageDrawing image => [image.Rect],
            DrawingGroup group => group.Children.SelectMany(ImageRectsIn),
            _ => [],
        };

        internal static double GameY(double afterPosition) => Judge - afterPosition * Judge * 1000 / Settings.GameTravelMilliseconds;

        internal int LaneCenter(int input)
        {
            PlaybackChartViewerLane lane = Layout.Lanes.Single(candidate => candidate.Input == input);
            return Left + (int)(lane.X + lane.Width / 2);
        }

        internal SkinPixels Render(double seconds, PlaybackChartViewerSettings settings)
        {
            surface.SetPresentation(data, settings, placement);
            surface.SetPosition(TimeSpan.FromSeconds(seconds));
            surface.Measure(new Size(Width, Height));
            surface.Arrange(new Rect(0, 0, Width, Height));
            surface.UpdateLayout();
            var pixels = SkinPixels.Capture(surface, Width, Height + Margin);
            Assert.IsNull(renderFailure, renderFailure?.ToString());
            return pixels;
        }
    }

    private sealed class SkinPixels(RenderTargetBitmap bitmap)
    {
        private readonly uint[] pixels = ReadPixels(bitmap);
        private readonly int width = bitmap.PixelWidth;

        internal static SkinPixels Capture(Visual target, int width, int height)
        {
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(target);
            return new SkinPixels(bitmap);
        }

        internal uint At(int x, int y) => pixels[y * width + x];

        internal bool DiffersFrom(SkinPixels other, Int32Rect area)
        {
            for (int y = area.Y; y < area.Y + area.Height; y++)
            {
                if (RowDiffers(other, area, y))
                {
                    return true;
                }
            }
            return false;
        }

        internal int[] ChangedRows(SkinPixels other, Int32Rect area)
            => Enumerable.Range(area.Y, area.Height).Where(y => RowDiffers(other, area, y)).ToArray();

        private bool RowDiffers(SkinPixels other, Int32Rect area, int y)
        {
            int offset = y * width + area.X;
            return !pixels.AsSpan(offset, area.Width).SequenceEqual(other.pixels.AsSpan(offset, area.Width));
        }

        private static uint[] ReadPixels(RenderTargetBitmap image)
        {
            uint[] values = new uint[image.PixelWidth * image.PixelHeight];
            image.CopyPixels(values, image.PixelWidth * sizeof(uint), 0);
            return values;
        }
    }
}
