using System.Globalization;
using System.IO;
using System.Resources;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.Views;
using Ribbit.BMS;
using Vortice.Direct2D1;
using Vortice.DXGI;
using D2D = Vortice.Direct2D1;
using D3D = Vortice.Direct3D;
using D3D11 = Vortice.Direct3D11;
using DCommon = Vortice.DCommon;
using Dxgi = Vortice.DXGI;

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

    /// <summary>通常・保持ボムは同梱シートのコマを切り替え、黒縁の背後を保ちながら明色を加算します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ViewerBombSheetAddsColorAndPreservesBlackBorders(bool held)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            const int lane = 1;
            var chart = new SkinProbe(PlaybackLaneMode.Beat7, held
                ? [new PlaybackDisplayNote(lane, PlaybackNoteKind.Charge, SkinPoint(1), SkinPoint(2))]
                : [SkinTap(lane, 1)]);
            PlaybackChartViewerSettings settings = SkinProbe.Settings with
            {
                ShowHitExplosion = true,
                HitExplosionSkin = PlaybackChartViewerHitExplosionSkin.Ninth,
                HeldLongExplosionSkin = PlaybackChartViewerHeldLongExplosionSkin.SmogStar,
                BombDiameter = 269,
                LaneBackgroundIntensity = 100,
            };
            BitmapSource sheet = ReadSpriteSheet(held ? "smog-star-ln-bomb.png" : "ninth-bomb.png");
            int side = held ? 265 : 269;
            int columns = held ? 5 : 3;
            var destination = new Rect(chart.LaneCenter(lane) - side / 2d,
                SkinProbe.Judge - 8.5 * 198 / 659 - side / 2d, side, side);

            // いずれも素材の先頭行と後続行を選び、指定コマの色と照合します。
            CheckFrame(1, held ? 1.0175 : 1.01875);
            CheckFrame(held ? 11 : 5, held ? 1.134 : 1.06875);

            void CheckFrame(int frame, double position)
            {
                var cell = new Int32Rect(frame % columns * side, frame / columns * side, side, side);
                SkinPixels plain = chart.Render(position, settings with { ShowHitExplosion = false });
                SkinPixels actual = chart.Render(position, settings);
                var border = new Point(134, 8);
                var inside = new Point(134, 100);
                (int X, int Y) borderPixel = SpritePixel(destination, cell, border);
                (int X, int Y) insidePixel = SpritePixel(destination, cell, inside);

                Assert.AreNotEqual(0u, plain.At(borderPixel.X, borderPixel.Y), "黒い縁の下に可視のレーンがあります。");
                Assert.AreEqual(plain.At(borderPixel.X, borderPixel.Y), actual.At(borderPixel.X, borderPixel.Y),
                    $"コマ{frame}の黒い縁は下を暗くしません。");
                Color below = SkinColor(plain.At(insidePixel.X, insidePixel.Y));
                Color painted = SkinColor(actual.At(insidePixel.X, insidePixel.Y));
                Assert.IsTrue(painted.R >= below.R && painted.G >= below.G && painted.B >= below.B);
                Assert.AreNotEqual(below, painted, "黒縁とは別の明るい絵素が色を加えます。");
                AssertSpriteColor(sheet, cell, inside, painted, below, $"ボムのコマ{frame}");
            }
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

    /// <summary>通常版は同梱シートの色面と数字を順に描き、非点滅版は先頭色を保ちます。数字の端に隣のセルの色を混ぜません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ViewerBitmapJudgmentsAnimateOnlyForTheSelectedVersion(bool tricolor)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            const double materialScale = 198d / 659;
            int digitWidth = tricolor ? 84 : 83;
            int digitHeight = tricolor ? 127 : 102;
            int digitOffset = tricolor ? 360 : 355;
            int labelWidth = tricolor ? 346 : 337;
            int labelHeight = tricolor ? 127 : 95;
            int contentWidth = digitOffset + digitWidth;
            PlaybackChartViewerSettings still = SkinProbe.Settings with
            {
                ShowJudgmentText = true,
                KeyWidth = 64,
                BlackKeyWidth = 58,
                ScratchWidth = 60,
                LaneBackgroundIntensity = 0,
                LaneLineIntensity = 0,
                JudgmentSkin = tricolor ? PlaybackChartViewerJudgmentSkin.TricolorStatic : PlaybackChartViewerJudgmentSkin.DefaultStatic,
            };
            var chart = new SkinProbe(PlaybackLaneMode.Beat7, [SkinTap(4, 1)], still);
            // 右端の最終画素は端から0.16 px内側です。クランプしない線形補間なら隣のセルを参照します。
            double right = Math.Floor((chart.Width + contentWidth * 1.1) / 2) + 0.66;
            double scale = (2 * right - chart.Width) / contentWidth;
            still = still with { JudgmentScalePercent = scale / materialScale * 100 };
            PlaybackChartViewerSettings animated = still with
            {
                JudgmentSkin = tricolor ? PlaybackChartViewerJudgmentSkin.Tricolor : PlaybackChartViewerJudgmentSkin.Default,
            };
            double left = chart.Width - right;
            double bottomAboveJudge = tricolor ? 173 : 186;
            double top = SkinProbe.Judge - (bottomAboveJudge + digitHeight / 2d) * materialScale - digitHeight / 2d * scale;
            var labelBounds = new Rect(left, top + (digitHeight - labelHeight) * scale, labelWidth * scale, labelHeight * scale);
            var digitBounds = new Rect(left + digitOffset * scale, top, digitWidth * scale, digitHeight * scale);
            BitmapSource sheet = ReadSpriteSheet(tricolor ? "tricolor-judgment.png" : "default-judgment.png");
            SkinPixels first = chart.Render(1.02, still);
            double[] positions = [1.02, 1.05, 1.08];
            for (int color = 0; color < positions.Length; color++)
            {
                SkinPixels displayed = chart.Render(positions[color], animated);
                var label = new Int32Rect(tricolor ? (color + 1) * 390 + 22 : (color + 1) * 343 + 3,
                    tricolor ? 23 : 16, labelWidth, labelHeight);
                var digit = new Int32Rect(digitWidth, tricolor ? (color + 4) * 172 + 23 : (color + 4) * 127 + 9,
                    digitWidth, digitHeight);
                CheckColor(displayed, label, labelBounds, new Point(54, 40), $"判定色{color}");
                CheckColor(displayed, digit, digitBounds, new Point(40, 50), $"コンボ1の色{color}");
                Assert.IsFalse(chart.Render(positions[color], still).DiffersFrom(first, chart.Frame),
                    "非点滅版は同じ絵を保ちます。");

                if (tricolor && color == 1)
                {
                    const int y = 74;
                    int last = digit.X + digit.Width - 1;
                    Assert.AreEqual(Colors.Black, ReadViewerPixel(sheet, last, digit.Y + y));
                    Assert.IsTrue(ReadViewerPixel(sheet, last + 1, digit.Y + y).R >= 6,
                        "元シートの隣のセルには赤い画素があります。");
                    int x = (int)Math.Floor(right);
                    int row = (int)Math.Floor(digitBounds.Top + (y + 0.5) * scale);
                    Assert.AreEqual(0u, displayed.At(x, row), "コンボ1の右端に数字2の赤が混ざりません。");
                }
            }

            void CheckColor(SkinPixels displayed, Int32Rect cell, Rect destination, Point sample, string stage)
            {
                (int X, int Y) pixel = SpritePixel(destination, cell, sample);
                AssertSpriteColor(sheet, cell, sample, SkinColor(displayed.At(pixel.X, pixel.Y)), Colors.Black, stage);
            }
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
                // レーン幅を変えても同じ黒地で比較し、半透明の輪郭が背景色で変化する影響を除きます。
                LaneBackgroundIntensity = 0,
                LaneLineIntensity = 0,
                ShowJudgmentText = true,
                JudgmentSkin = tricolor ? PlaybackChartViewerJudgmentSkin.TricolorStatic : PlaybackChartViewerJudgmentSkin.DefaultStatic,
            };
            PlaybackChartViewerSettings narrow = settings with { KeyWidth = 5, BlackKeyWidth = 5, ScratchWidth = 5 };
            // 同梱素材のセル幅は既定の表示倍率で約25 DIPです。桁増加で左端は半セル移り、
            // 末尾だけの変化は、同じ三桁幅の右端一セルに留まります。
            double pixel = 198d / 659 * settings.JudgmentScalePercent / 100;
            double cellWidth = (tricolor ? 84 : 83) * pixel;
            double twoDigitsWidth = (tricolor ? 360 : 355) * pixel + 2 * cellWidth;
            double threeDigitsWidth = twoDigitsWidth + cellWidth;

            int[] at99 = JudgmentColumns(1.04, settings);
            int[] at100 = JudgmentColumns(2.04, settings);
            Assert.IsNotEmpty(at99);
            Assert.IsNotEmpty(at100);
            Assert.AreEqual((chart.Width - twoDigitsWidth) / 2, at99[0], 4);
            Assert.AreEqual((chart.Width - threeDigitsWidth) / 2, at100[0], 4);
            Assert.AreEqual(cellWidth / 2, at99[0] - at100[0], 1.0);
            Assert.AreEqual((chart.Width + threeDigitsWidth) / 2, at100[^1], 5);
            CollectionAssert.AreEqual(at100, JudgmentColumns(2.04, narrow), "狭い面でも文字と各桁の位置を保ちます。");

            SkinPixels previous = chart.Render(3.04, settings);
            int lastX = (int)Math.Floor((chart.Width + threeDigitsWidth) / 2 - cellWidth);
            var prefix = new Int32Rect(0, 0, lastX, SkinProbe.Height);
            var lastCell = new Int32Rect(lastX, 0, chart.Width - lastX, SkinProbe.Height);
            foreach (double position in new[] { 4.04, 5.04 })
            {
                SkinPixels current = chart.Render(position, settings);
                Assert.IsFalse(current.DiffersFrom(previous, prefix), "同じ桁数では判定文字と前方の桁を動かしません。");
                Assert.IsTrue(current.DiffersFrom(previous, lastCell), "末尾の字形はコンボの増加に応じます。");
                previous = current;
            }

            int[] JudgmentColumns(double position, PlaybackChartViewerSettings applied)
            {
                SkinPixels hidden = chart.Render(position, applied with { ShowJudgmentText = false });
                return chart.Render(position, applied).ChangedColumns(hidden, chart.Frame);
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

    /// <summary>
    /// 小数倍率で譜面の原点が物理画素の途中にあるとき、ノーツ頭は同じ物理画素行の中のどの位置にあっても
    /// 揃えた行から上へ四捨五入した厚さの画素数で均一に描かれ、同時刻の小節線・小節番号と一緒に1行単位で動きます。
    /// 小節番号と3種類のイベント注記も、最下描画行が対応線の最下行から1画素以内に収まります。
    /// 頭の縁の補間、原点のずれ、厚さの偶数丸め、注記の小数位置への追従や線中央への配置を検出します。
    /// </summary>
    [TestMethod]
    [DataRow(1.25, 0.3f, 0.375f, 10.0)]
    [DataRow(1.5, 0.4f, 0.5f, 7.0)]
    public void ViewerNoteAndMeasureAdvanceByWholePhysicalRows(double scale, float originX, float originY, double thickness)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            const int lane = 1;
            const int otherLane = 3;
            const int row = 130;
            var chart = new SkinProbe(PlaybackLaneMode.Beat7, [SkinTap(lane, 1)], measures: [new(1, SkinPoint(1))],
                controls: [
                    new(SkinPoint(1.12), PlaybackDisplayControlKind.Scroll, 1.5),
                    new(SkinPoint(1.24), PlaybackDisplayControlKind.Stop, 0.5),
                    new(SkinPoint(1.36), PlaybackDisplayControlKind.Bpm, 150),
                ]);
            PlaybackChartViewerSettings settings = SkinProbe.Settings with
            {
                Mode = PlaybackChartViewerMode.Time,
                NoteSkin = PlaybackChartViewerNoteSkin.Simple,
                NoteThickness = thickness,
                EventLineThickness = 6,
            };
            int top = NearestEdge(originY * scale);
            int head = RoundedPixels(thickness, scale);
            int measure = RoundedPixels(settings.MeasureLineThickness, scale);
            int x = NearestEdge(originX * scale) + (int)(chart.LaneCenter(lane) * scale);
            int otherX = NearestEdge(originX * scale) + (int)(chart.LaneCenter(otherLane) * scale);

            SkinPixels[] images = [.. new[] { 0.125, 0.375, 0.625, 0.875 }.Select(fraction =>
                chart.Render(chart.TimeAtRow(row + fraction, scale, settings), settings, scale, originY, originX))];
            SkinPixels first = images[0];
            foreach (SkinPixels image in images.Skip(1))
            {
                Assert.IsFalse(image.DiffersFrom(first, image.Frame), "同じ物理画素行の中の位置では描画が変わりません。");
            }

            int bottom = top + row;
            for (int y = bottom - head; y < bottom; y++)
            {
                Assert.AreEqual((uint)PlaybackChartViewerLanes.WhiteNote, first.At(x, y), $"頭の行{y}は全面が頭の色です。");
            }

            Assert.AreEqual(0x1e1e1eu, first.At(x, bottom - head - 1), "頭の上は白鍵の背景です。");
            Assert.AreEqual(0x1e1e1eu, first.At(x, bottom), "頭の下は白鍵の背景です。");
            for (int y = bottom - measure; y < bottom; y++)
            {
                Assert.AreEqual(0xffffffu, first.At(otherX, y), $"小節線の行{y}は頭と同じ下端に揃います。");
            }

            Assert.AreEqual(0x1e1e1eu, first.At(otherX, bottom - measure - 1), "小節線の上は白鍵の背景です。");
            Assert.AreEqual(0x1e1e1eu, first.At(otherX, bottom), "小節線の下は白鍵の背景です。");
            first.AssertLaneColors(chart, scale, [PlaybackChartViewerLanes.WhiteNote, 0xffffff]);

            int left = NearestEdge(originX * scale) + NearestEdge(chart.Left * scale);
            int right = left + NearestEdge(chart.Layout.Width * scale);
            int marker = RoundedPixels(8, scale);
            AssertLabelBottom("小節番号", bottom, otherX, 0xffffff, 0, left - marker);
            AssertLabelBottom("SCROLL", bottom - RoundedPixels(24, scale), left - marker / 2, 0xffff00, 0, left - marker);
            AssertLabelBottom("STOP", bottom - RoundedPixels(48, scale), left - marker / 2, 0xff00ff, 0, left - marker);
            AssertLabelBottom("BPM", bottom - RoundedPixels(72, scale), right + marker / 2, 0x00ff00, right + marker, first.Frame.Width);

            void AssertLabelBottom(string name, int edge, int lineX, uint color, int start, int end)
            {
                Assert.AreEqual(color, first.At(lineX, edge - 1), $"{name}の線がありません。");
                Assert.AreNotEqual(color, first.At(lineX, edge), $"{name}の線の下端がずれています。");
                // 各注記は24 DIP間隔。文字欄の下半分から隣の注記に届かない範囲で最下行を探します。
                int last = Enumerable.Range(edge - 6, 16).LastOrDefault(
                    y => Enumerable.Range(start, end - start).Any(x => first.At(x, y) != 0), -1);
                Assert.IsTrue(Math.Abs(last - (edge - 1)) <= 1, $"{name}の最下行は{last}、線は{edge - 1}です。");
            }

            SkinPixels moved = chart.Render(chart.TimeAtRow(row + 1.375, scale, settings), settings, scale, originY, originX);
            var moving = new Int32Rect(0, top, first.Frame.Width, row + 6);
            Assert.IsTrue(first.EqualsShifted(moved, moving, 1), "頭・小節線・小節番号はそろって1行下へ移ります。");
        });
    }

    /// <summary>
    /// 小節線の上に1 DIPごとにSTOPが並ぶ時間軸の譜面を、物理画素行の中と数行先の位置で描きます。
    /// どのフレームでも小節線の行に白い小節番号があり、同じ点のSTOPの紫の文字がその右に並ぶことを確認します。
    /// 描画側に重なりの判定を残してSTOPに小節番号を隠させる誤りと、まとめた行の並びを崩す誤りを検出します。
    /// </summary>
    [TestMethod]
    public void ViewerDrawsMeasureNumberAmongDenseStopsBesideItsStop()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            const double scale = 1.25;
            PlaybackDisplayControl[] stops = [.. Enumerable.Range(0, 31).Select(dip =>
                new PlaybackDisplayControl(SkinPoint(1 + dip / 200d), PlaybackDisplayControlKind.Stop, 0.006))];
            var chart = new SkinProbe(PlaybackLaneMode.Beat7, [], measures: [new(1, SkinPoint(1))], controls: stops);
            PlaybackChartViewerSettings settings = SkinProbe.Settings with { Mode = PlaybackChartViewerMode.Time };
            int textRight = (int)Math.Floor((chart.Left - 12) * scale);
            foreach (double row in new[] { 130.125, 130.375, 130.625, 130.875, 133.5, 136.25, 139.75 })
            {
                SkinPixels image = chart.Render(chart.TimeAtRow(row, scale, settings), settings, scale);
                int line = (int)Math.Floor(row);
                int white = -1;
                int purple = -1;
                for (int y = line - (int)(6 * scale) - 1; y <= line + (int)(6 * scale) + 1; y++)
                {
                    for (int x = 0; x < textRight; x++)
                    {
                        uint pixel = image.At(x, y);
                        uint red = pixel >> 16;
                        uint green = (pixel >> 8) & 0xff;
                        uint blue = pixel & 0xff;
                        if (red >= 160 && green >= 160 && blue >= 160)
                        {
                            white = Math.Max(white, x);
                        }
                        else if (red >= 160 && blue >= 160 && green < 96)
                        {
                            purple = Math.Max(purple, x);
                        }
                    }
                }

                Assert.IsGreaterThanOrEqualTo(0, white, $"小節番号の文字がありません。row={row}");
                Assert.IsGreaterThan(white, purple, $"STOPの文字が小節番号の右にありません。row={row}");
            }
        });
    }

    /// <summary>
    /// 小数倍率で譜面の原点が物理画素の途中にあるとき、通常LNの露出した終端を1/4画素ずつ進めても、
    /// 胴は終端を含む物理画素行から均一な胴色で描かれ、その上は背景のままです。端を被覆率で薄める誤りを検出します。
    /// </summary>
    [TestMethod]
    [DataRow(1.25, 0.375f)]
    [DataRow(1.5, 0.5f)]
    public void ViewerLongBodyStaysOnWholePhysicalRows(double scale, float originY)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            const int row = 159;
            const int lane = 1;
            var chart = new SkinProbe(PlaybackLaneMode.Beat7,
                [new(lane, PlaybackNoteKind.Long, SkinPoint(0.8), SkinPoint(1))]);
            PlaybackChartViewerSettings settings = SkinProbe.Settings with { Mode = PlaybackChartViewerMode.Time };
            int x = (int)(chart.LaneCenter(lane) * scale);
            int end = NearestEdge(originY * scale) + row;
            // 白鍵の背景は30、胴は190×0.42を丸めた80です。
            foreach (double fraction in new[] { 0.125, 0.375, 0.625, 0.875 })
            {
                double localEnd = (row + fraction) / scale;
                double position = 1 - (SkinProbe.Judge - localEnd) / settings.TimePixelsPerSecond;
                SkinPixels image = chart.Render(position, settings, scale, originY);
                Assert.AreEqual(0x1e1e1eu, image.At(x, end - 1), $"終端が行の{fraction}にあっても、終端の行の上は背景です。");
                for (int y = end; y < end + 4; y++)
                {
                    Assert.AreEqual(0x505050u, image.At(x, y), $"終端が行の{fraction}にあっても、行{y}は均一な胴色です。");
                }
            }
        });
    }

    /// <summary>
    /// 小数倍率で原点が画素の途中にある止まった1フレームで、判定線は揃えた判定線の行から上へ四捨五入した厚さで描かれ、
    /// 0.2 DIPのBPM線は1画素、0 DIPの小節線は描かれません。レーンの範囲には既知の色だけが現れ、縁の混色がありません。
    /// 中点を偶数丸めする、0に最小1画素を適用する、判定線やレーン境界を揃えない誤りを検出します。
    /// </summary>
    [TestMethod]
    [DataRow(1.25, 0.3f, 0.375f)]
    [DataRow(1.5, 0.4f, 0.5f)]
    public void ViewerLinesAndLanesUseRoundedPhysicalPixels(double scale, float originX, float originY)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            const int row = 130;
            var chart = new SkinProbe(PlaybackLaneMode.Beat7, [], measures: [new(1, SkinPoint(1))],
                controls: [new(SkinPoint(1), PlaybackDisplayControlKind.Bpm, 120)]);
            PlaybackChartViewerSettings settings = SkinProbe.Settings with
            {
                Mode = PlaybackChartViewerMode.Time,
                JudgmentLineThickness = 3,
                EventLineThickness = 0.2,
                MeasureLineThickness = 0,
            };
            SkinPixels image = chart.Render(chart.TimeAtRow(row + 0.375, scale, settings), settings, scale, originY, originX);
            int top = NearestEdge(originY * scale);
            int left = NearestEdge(originX * scale);
            int x = left + (int)(chart.LaneCenter(1) * scale);

            int judge = top + (int)Math.Floor(SkinProbe.Judge * scale);
            int[] red = [.. Enumerable.Range(0, image.Frame.Height).Where(y => image.At(x, y) == 0xff0000u)];
            CollectionAssert.AreEqual(Enumerable.Range(judge - RoundedPixels(3, scale), RoundedPixels(3, scale)).ToArray(), red,
                "判定線は揃えた判定線の行から上へ、3 DIPを四捨五入した画素数で描きます。");

            int bpmX = left + (int)((chart.Left + chart.Layout.Width + 4) * scale);
            int[] green = [.. Enumerable.Range(0, image.Frame.Height).Where(y => image.At(bpmX, y) == 0x00ff00u)];
            CollectionAssert.AreEqual(new[] { top + row - 1 }, green, "0.2 DIPのBPM線は揃えた行の直上の1画素です。");
            image.AssertLaneColors(chart, scale, []);
        });
    }

    /// <summary>
    /// 不可視ノーツの枠は整数画素の太さで描き、厚さが1画素になる頭では中を抜かずに全面を枠の色で塗ります。
    /// 厚い頭では中央が背景のまま残ります。枠の辺が重なる寸法で素材の作成に失敗し、譜面が描けなくなる誤りを検出します。
    /// </summary>
    [TestMethod]
    [DataRow(1.0, 1.0, true)]
    [DataRow(1.25, 1.0, true)]
    [DataRow(1.0, 9.0, false)]
    public void ViewerInvisibleOutlineFollowsWholePixelThickness(double scale, double thickness, bool filled)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            const int lane = 1;
            const int row = 130;
            var chart = new SkinProbe(PlaybackLaneMode.Beat7, [new(lane, PlaybackNoteKind.Invisible, SkinPoint(1), SkinPoint(1))]);
            PlaybackChartViewerSettings settings = SkinProbe.Settings with
            {
                Mode = PlaybackChartViewerMode.Time,
                NoteThickness = thickness,
                ShowInvisible = true,
            };
            SkinPixels image = chart.Render(chart.TimeAtRow(row + 0.375, scale, settings), settings, scale);
            int x = (int)(chart.LaneCenter(lane) * scale);
            int head = RoundedPixels(thickness, scale);
            Assert.AreEqual(0xffff00u, image.At(x, row - head), "頭の上端の行は枠の色です。");
            Assert.AreEqual(0xffff00u, image.At(x, row - 1), "頭の下端の行は枠の色です。");
            Assert.AreEqual(filled ? 0xffff00u : 0x1e1e1eu, image.At(x, row - head / 2 - 1),
                filled ? "1画素の頭は全面を枠の色で塗ります。" : "厚い頭の中央は抜かれて背景が見えます。");
            Assert.AreEqual(0x1e1e1eu, image.At(x, row - head - 1), "頭の上は背景です。");
        });
    }

    private static int NearestEdge(double pixel) => (int)Math.Floor(pixel + 0.5);

    private static int RoundedPixels(double length, double scale)
        => length > 0 ? Math.Max(1, (int)Math.Round(length * scale, MidpointRounding.AwayFromZero)) : 0;

    private static BitmapSource ReadSpriteSheet(string name)
    {
        var resources = new ResourceManager("BeMusicSeeker.g", typeof(PlaybackPanelView).Assembly);
        using Stream stream = resources.GetStream("assets/images/playback/" + name, CultureInfo.InvariantCulture)
            ?? throw new FileNotFoundException(name);
        var image = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        return new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0);
    }

    private static (int X, int Y) SpritePixel(Rect destination, Int32Rect cell, Point sample) =>
        ((int)Math.Floor(destination.X + (sample.X + 0.5) * destination.Width / cell.Width),
            (int)Math.Floor(destination.Y + (sample.Y + 0.5) * destination.Height / cell.Height));

    private static Color SkinColor(uint pixel) =>
        Color.FromRgb((byte)(pixel >> 16), (byte)(pixel >> 8), (byte)pixel);

    private static void AssertSpriteColor(BitmapSource sheet, Int32Rect cell, Point sample, Color pixel, Color below, string stage)
    {
        // 画素中心の小数座標で線形補間されても、基準色は同じシートの近傍色の範囲に収まります。
        Color[] nearby = [.. Enumerable.Range(-1, 3).SelectMany(dy => Enumerable.Range(-1, 3)
            .Select(dx => ReadViewerPixel(sheet, cell.X + (int)sample.X + dx, cell.Y + (int)sample.Y + dy)))];
        AssertChannel(pixel.R, below.R, color => color.R);
        AssertChannel(pixel.G, below.G, color => color.G);
        AssertChannel(pixel.B, below.B, color => color.B);

        void AssertChannel(int actual, int background, Func<Color, byte> channel)
        {
            int minimum = Math.Min(255, background + nearby.Min(channel));
            int maximum = Math.Min(255, background + nearby.Max(channel));
            Assert.IsTrue(actual >= minimum - 1 && actual <= maximum + 1,
                $"{stage} 実画素={pixel}、背後={below}、チャンネル={actual}、期待範囲={minimum}～{maximum}。");
        }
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

        private readonly PlaybackChartViewerPlacement placement;
        private readonly PlaybackChartViewerData data;

        internal SkinProbe(PlaybackLaneMode mode, PlaybackDisplayNote[] notes, PlaybackChartViewerSettings? settings = null,
            PlaybackMeasureLine[]? measures = null, PlaybackDisplayControl[]? controls = null)
        {
            settings ??= Settings;
            placement = new PlaybackChartViewerPlacement(mode, settings);
            Layout = new PlaybackChartViewerLanes(placement, settings);
            data = new PlaybackChartViewerData(new PlaybackDisplayData(mode, 120, 120, notes, measures ?? [], controls ?? []));
        }

        internal PlaybackChartViewerLanes Layout { get; }
        internal int Left => (Width - (int)Layout.Width) / 2;
        internal int Width => (int)Layout.Width + 168;
        internal Int32Rect Frame => new(0, 0, Width, Height);

        /// <summary>時間軸で、1秒の点が譜面内の物理画素の座標 <paramref name="pixelY"/> に来る再生位置です。</summary>
        internal double TimeAtRow(double pixelY, double scale, PlaybackChartViewerSettings settings)
            => 1 - (Judge - pixelY / scale) / settings.TimePixelsPerSecond;

        internal static double GameY(double afterPosition) => Judge - afterPosition * Judge * 1000 / Settings.GameTravelMilliseconds;

        internal int LaneCenter(int input)
        {
            PlaybackChartViewerLane lane = Layout.Lanes.Single(candidate => candidate.Input == input);
            return Left + (int)(lane.X + lane.Width / 2);
        }

        internal SkinPixels Render(double seconds, PlaybackChartViewerSettings settings, double scale = 1, float chartOriginY = 0,
            float chartOriginX = 0)
        {
            const Dxgi.Format format = Dxgi.Format.B8G8R8A8_UNorm;
            D3D11.D3D11.D3D11CreateDevice(nint.Zero, D3D.DriverType.Warp, D3D11.DeviceCreationFlags.BgraSupport,
                [D3D.FeatureLevel.Level_11_0], out D3D11.ID3D11Device? device, out D3D11.ID3D11DeviceContext? context).CheckError();
            using (device)
            using (context)
            {
                Assert.IsNotNull(device);
                Assert.IsNotNull(context);
                using IDXGIDevice dxgiDevice = device.QueryInterface<Dxgi.IDXGIDevice>();
                using ID2D1Factory1 factory = D2D.D2D1.D2D1CreateFactory<D2D.ID2D1Factory1>(D2D.FactoryType.SingleThreaded, D2D.DebugLevel.None);
                using D2D.ID2D1Device d2dDevice = factory.CreateDevice(dxgiDevice);
                using D2D.ID2D1DeviceContext contextBase = d2dDevice.CreateDeviceContext(D2D.DeviceContextOptions.None);
                using ID2D1DeviceContext3 target = contextBase.QueryInterface<D2D.ID2D1DeviceContext3>();
                using D3D11.ID3D11Texture2D texture = device.CreateTexture2D(new D3D11.Texture2DDescription
                {
                    Width = (uint)Math.Ceiling(Width * scale),
                    Height = (uint)Math.Ceiling((Height + Margin) * scale),
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = format,
                    SampleDescription = new Dxgi.SampleDescription(1, 0),
                    Usage = D3D11.ResourceUsage.Default,
                    BindFlags = D3D11.BindFlags.RenderTarget,
                });
                using IDXGISurface surface = texture.QueryInterface<Dxgi.IDXGISurface>();
                float renderDpi = (float)(96 * scale);
                var properties = new D2D.BitmapProperties1(new DCommon.PixelFormat(format, DCommon.AlphaMode.Ignore),
                    renderDpi, renderDpi, D2D.BitmapOptions.Target | D2D.BitmapOptions.CannotDraw);
                using D2D.ID2D1Bitmap1 bitmap = target.CreateBitmapFromDxgiSurface(surface, properties);
                target.Target = bitmap;
                target.SetDpi(renderDpi, renderDpi);
                var dpi = new DpiScale(scale, scale);
                var size = new Size(Width, Height);
                using var renderer = new PlaybackChartRenderer(target);
                renderer.Prepare(data, settings, placement, "GREAT", "COOL!!", dpi, size);
                target.BeginDraw();
                target.Clear(new Vortice.Mathematics.Color4(0, 0, 0, 1));
                target.Transform = System.Numerics.Matrix3x2.CreateTranslation(chartOriginX, chartOriginY);
                renderer.Draw(new PlaybackClockFrame(TimeSpan.FromSeconds(seconds)), size);
                target.EndDraw().CheckError();
                target.Target = null;
                return new SkinPixels(PlaybackViewerPresenter.ReadBack(device, context, texture, dpi));
            }
        }
    }

    private sealed class SkinPixels(BitmapSource bitmap)
    {
        private readonly uint[] pixels = ReadPixels(bitmap);
        private readonly int width = bitmap.PixelWidth;

        internal Int32Rect Frame => new(0, 0, width, pixels.Length / width);

        internal uint At(int x, int y) => pixels[y * width + x];

        /// <summary>範囲の各行が、<paramref name="other"/> で <paramref name="rows"/> 行下の同じ列と一致するかを返します。</summary>
        internal bool EqualsShifted(SkinPixels other, Int32Rect area, int rows)
        {
            for (int y = area.Y; y < area.Y + area.Height; y++)
            {
                if (!pixels.AsSpan(y * width + area.X, area.Width)
                    .SequenceEqual(other.pixels.AsSpan((y + rows) * width + area.X, area.Width)))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// 譜面枠の高さ全体で、レーンの左右端から2画素内側の範囲に、背景・境界・判定線と指定した色だけが現れることを表明します。
        /// 縁を混色すると、どの既知の色とも異なる画素が現れます。
        /// </summary>
        internal void AssertLaneColors(SkinProbe chart, double scale, int[] drawnColors)
        {
            HashSet<uint> known = [0x000000, 0x0a0a0a, 0x1e1e1e, 0x404040, 0xff0000, .. drawnColors.Select(color => (uint)color)];
            int left = (int)Math.Ceiling(chart.Left * scale) + 2;
            int right = (int)Math.Floor((chart.Left + chart.Layout.Width) * scale) - 2;
            int bottom = (int)Math.Floor(SkinProbe.Height * scale) - 2;
            for (int y = 2; y < bottom; y++)
            {
                for (int x = left; x < right; x++)
                {
                    Assert.IsTrue(known.Contains(At(x, y)), $"({x}, {y}) の画素 {At(x, y):x6} は既知の色ではありません。");
                }
            }
        }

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

        internal bool HasLightText(Int32Rect area)
        {
            for (int y = area.Y; y < area.Y + area.Height; y++)
            {
                for (int x = area.X; x < area.X + area.Width; x++)
                {
                    uint pixel = At(x, y);
                    if ((pixel & 0xff) >= 210 && ((pixel >> 8) & 0xff) >= 210 && (pixel >> 16) >= 210)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        internal int[] ChangedColumns(SkinPixels other, Int32Rect area) =>
            [.. Enumerable.Range(area.X, area.Width).Where(x =>
                DiffersFrom(other, new Int32Rect(x, area.Y, 1, area.Height)))];

        private bool RowDiffers(SkinPixels other, Int32Rect area, int y)
        {
            int offset = y * width + area.X;
            return !pixels.AsSpan(offset, area.Width).SequenceEqual(other.pixels.AsSpan(offset, area.Width));
        }

        private static uint[] ReadPixels(BitmapSource image)
        {
            uint[] values = new uint[image.PixelWidth * image.PixelHeight];
            image.CopyPixels(values, image.PixelWidth * sizeof(uint), 0);
            for (int index = 0; index < values.Length; index++)
            {
                values[index] &= 0x00ff_ffff;
            }
            return values;
        }
    }
}
