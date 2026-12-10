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

    /// <summary>整数行の間を進むノーツは1/4画素ごとに先端の画素が変わり、整数行へ固定されません。</summary>
    [TestMethod]
    public void ViewerNoteMovesInQuarterPixelSteps()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            const int lane = 1;
            const int referenceY = 127;
            PlaybackChartViewerSettings settings = SkinProbe.Settings with
            {
                Mode = PlaybackChartViewerMode.Time,
                NoteSkin = PlaybackChartViewerNoteSkin.Simple,
                TimePixelsPerSecond = 200,
            };
            var chart = new SkinProbe(PlaybackLaneMode.Beat7, [SkinTap(lane, 1)]);
            int x = chart.LaneCenter(lane);
            uint[] edgePixels = [.. Enumerable.Range(0, 4).Select(step =>
            {
                double y = referenceY + step * 0.25;
                double position = 1 - (SkinProbe.Judge - y) / settings.TimePixelsPerSecond;
                SkinPixels image = chart.Render(position, settings);
                return image.At(x, referenceY);
            })];
            Assert.HasCount(4, edgePixels.Distinct().ToArray(),
                "0、0.25、0.5、0.75物理画素の移動はそれぞれ異なる辺画素を生みます。");
        });
    }

    /// <summary>125% DPIで譜面の原点が物理画素の途中にあるとき、通常LNの露出した終端を1/4画素ずつ進めると、同じ行の胴色が被覆率に応じて背景色へ近づきます。</summary>
    [TestMethod]
    public void ViewerLongBodyEndBlendsInQuarterPixelSteps()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            const double scale = 1.25;
            const float chartOriginY = 0.375f;
            const int row = 159;
            const int lane = 1;
            var chart = new SkinProbe(PlaybackLaneMode.Beat7,
                [new(lane, PlaybackNoteKind.Long, SkinPoint(0.8), SkinPoint(1))]);
            PlaybackChartViewerSettings settings = SkinProbe.Settings with
            {
                Mode = PlaybackChartViewerMode.Time,
                LaneBackgroundIntensity = 100,
            };
            int x = (int)(chart.LaneCenter(lane) * scale);
            // 白鍵の背景は30、全面を覆う胴は190×0.42を丸めた80です。
            for (int step = 0; step < 4; step++)
            {
                double fraction = step * 0.25;
                double localEndY = (row + fraction) / scale - chartOriginY;
                double position = 1 - (SkinProbe.Judge - localEndY) / settings.TimePixelsPerSecond;
                SkinPixels image = chart.Render(position, settings, scale, chartOriginY);
                Assert.AreEqual(0x1e1e1eu, image.At(x, row - 1), "終端の上は白鍵の背景です。");
                Assert.AreEqual(0x505050u, image.At(x, row + 1), "終端の下はLN胴に覆われます。");
                Assert.AreEqual(80 - fraction * (80 - 30), SkinColor(image.At(x, row)).R, 1.0,
                    $"終端が物理行の{fraction}を過ぎた位置で、残りの面積を胴色で覆います。");
            }
        });
    }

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

        internal SkinProbe(PlaybackLaneMode mode, PlaybackDisplayNote[] notes, PlaybackChartViewerSettings? settings = null)
        {
            settings ??= Settings;
            placement = new PlaybackChartViewerPlacement(mode, settings);
            Layout = new PlaybackChartViewerLanes(placement, settings);
            data = new PlaybackChartViewerData(new PlaybackDisplayData(mode, 120, 120, notes, [], []));
        }

        internal PlaybackChartViewerLanes Layout { get; }
        internal int Left => (Width - (int)Layout.Width) / 2;
        internal int Width => (int)Layout.Width + 168;
        internal Int32Rect Frame => new(0, 0, Width, Height);

        internal static double GameY(double afterPosition) => Judge - afterPosition * Judge * 1000 / Settings.GameTravelMilliseconds;

        internal int LaneCenter(int input)
        {
            PlaybackChartViewerLane lane = Layout.Lanes.Single(candidate => candidate.Input == input);
            return Left + (int)(lane.X + lane.Width / 2);
        }

        internal SkinPixels Render(double seconds, PlaybackChartViewerSettings settings, double scale = 1, float chartOriginY = 0)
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
                target.Transform = System.Numerics.Matrix3x2.CreateTranslation(0, chartOriginY);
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
