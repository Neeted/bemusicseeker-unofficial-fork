using System.Globalization;
using System.IO;
using System.Resources;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Files;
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
                Skin = SkinProbe.Settings.Skin with
                {
                    ShowHitExplosion = true,
                    BombDiameter = 270,
                    HitExplosionSkin = useSprite ? PlaybackChartViewerHitExplosionSkin.Ninth : PlaybackChartViewerHitExplosionSkin.Standard,
                },
            };
            SkinPixels plain = chart.Render(position, settings with { Skin = settings.Skin with { ShowHitExplosion = false } });
            SkinPixels bomb = chart.Render(position, settings);

            Assert.IsTrue(bomb.DiffersFrom(plain, new Int32Rect(0, 0, chart.Left, SkinProbe.Height)), "ボムが注記欄まで広がります。");
            PlaybackChartViewerLaneSpan partner = chart.Layout.PlayFields[1];
            int rightField = chart.Left + (int)Math.Ceiling(partner.X);
            Assert.IsTrue(bomb.DiffersFrom(plain, new Int32Rect(rightField, 0, (int)partner.Width, SkinProbe.Height)),
                "ボムがDPの間隔を越えます。");
            int keyCenter = chart.LaneCenter(7);
            int middle = (int)Math.Round(SkinProbe.GameY(visibleTap - position) - settings.Skin.NoteThickness / 2);
            int radius = (int)(settings.Skin.NoteThickness / 4);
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
                Skin = SkinProbe.Settings.Skin with
                {
                    ShowHitExplosion = true,
                    HitExplosionSkin = PlaybackChartViewerHitExplosionSkin.Ninth,
                    HeldLongExplosionSkin = PlaybackChartViewerHeldLongExplosionSkin.SmogStar,
                    BombDiameter = 269,
                    LaneBackgroundIntensity = 100,
                },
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
                SkinPixels plain = chart.Render(position, settings with { Skin = settings.Skin with { ShowHitExplosion = false } });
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
                Skin = SkinProbe.Settings.Skin with
                {
                    ShowHitExplosion = true,
                    HitExplosionSkin = PlaybackChartViewerHitExplosionSkin.Standard,
                    HeldLongExplosionSkin = PlaybackChartViewerHeldLongExplosionSkin.SmogStar,
                    BombDiameter = 165,
                },
            };
            PlaybackChartViewerSettings hitOnly = held with { Skin = held.Skin with { HeldLongExplosionSkin = PlaybackChartViewerHeldLongExplosionSkin.None } };
            PlaybackChartViewerSettings off = held with { Skin = held.Skin with { ShowHitExplosion = false } };
            Int32Rect frame = chart.Frame;
            const double first = 1.075;
            SkinPixels firstHeld = chart.Render(first, held);
            Assert.IsTrue(firstHeld.DiffersFrom(chart.Render(first, off), frame), "保持演出はビームの設定から独立します。");
            Assert.IsFalse(firstHeld.DiffersFrom(chart.Render(first, held with
            {
                Skin = held.Skin with { HitExplosionSkin = PlaybackChartViewerHitExplosionSkin.Ninth },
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
            PlaybackChartViewerSettings settings = SkinProbe.Settings with { Skin = SkinProbe.Settings.Skin with { KeyBeamLength = 100 } };
            SkinPixels withoutBeam = chart.Render(position, settings);
            SkinPixels withBeam = chart.Render(position, settings with { Skin = settings.Skin with { ShowKeyBeam = true } });
            int x = chart.LaneCenter(1);
            double endY = SkinProbe.GameY(end - position);
            int beforeBody = (int)((SkinProbe.Judge - settings.Skin.KeyBeamLength + endY - settings.Skin.NoteThickness) / 2);
            int insideBody = (int)((SkinProbe.Judge + endY) / 2);

            Assert.AreNotEqual(withoutBeam.At(x, beforeBody), withBeam.At(x, beforeBody), "LN胴より上に伸びるビームを表示します。");
            Assert.AreEqual(withoutBeam.At(x, insideBody), withBeam.At(x, insideBody), "LN胴がビームを覆います。");
        });
    }

    /// <summary>画面下端に一部見える静止POPの頭は、同じ物理行にわずかに掛かる頭を足しても消えません。</summary>
    [TestMethod]
    public void ViewerStaticPopDrawsTheVisibleHeadAtTheLowerEdge()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            const int lane = 2;
            const double position = 1;
            PlaybackChartViewerSettings settings = SkinProbe.TimeSettings with
            {
                Skin = SkinProbe.TimeSettings.Skin with { NoteSkin = PlaybackChartViewerNoteSkin.PopStatic, NoteThickness = 6 },
            };
            double edge = SkinProbe.Height + settings.Skin.NoteThickness;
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
                Skin = SkinProbe.Settings.Skin with
                {
                    LaneLineThickness = 2,
                    LaneBackgroundIntensity = 100,
                    LaneLineIntensity = 100,
                },
            };
            var chart = new SkinProbe(PlaybackLaneMode.Keyboard48, [], full);
            const int y = 20;
            int center = chart.LaneCenter(1);
            int boundary = chart.Left + (int)chart.Layout.Lanes.Single(lane => lane.Input == 1).X - 1;
            int middle = chart.Left + (int)chart.Layout.PlayFields[0].Width;
            SkinPixels normal = chart.Render(0, full);
            SkinPixels noBackground = chart.Render(0, full with { Skin = full.Skin with { LaneBackgroundIntensity = 0 } });
            SkinPixels noDivider = chart.Render(0, full with { Skin = full.Skin with { LaneLineIntensity = 0 } });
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
                Skin = SkinProbe.Settings.Skin with
                {
                    ShowJudgmentText = true,
                    KeyWidth = 64,
                    BlackKeyWidth = 58,
                    ScratchWidth = 60,
                    LaneBackgroundIntensity = 0,
                    LaneLineIntensity = 0,
                    JudgmentSkin = tricolor ? PlaybackChartViewerJudgmentSkin.TricolorStatic : PlaybackChartViewerJudgmentSkin.DefaultStatic,
                },
            };
            var chart = new SkinProbe(PlaybackLaneMode.Beat7, [SkinTap(4, 1)], still);
            // 右端の最終画素は端から0.16 px内側です。クランプしない線形補間なら隣のセルを参照します。
            double right = Math.Floor((chart.Width + contentWidth * 1.1) / 2) + 0.66;
            double scale = (2 * right - chart.Width) / contentWidth;
            still = still with { Skin = still.Skin with { JudgmentScalePercent = scale / materialScale * 100 } };
            PlaybackChartViewerSettings animated = still with
            {
                Skin = still.Skin with
                {
                    JudgmentSkin = tricolor ? PlaybackChartViewerJudgmentSkin.Tricolor : PlaybackChartViewerJudgmentSkin.Default,
                },
            };
            double left = chart.Width - right;
            double bottomAboveJudge = tricolor ? 173 : 186;
            double top = SkinProbe.Judge + 1 - (bottomAboveJudge + digitHeight / 2d) * materialScale - digitHeight / 2d * scale;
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
                Skin = SkinProbe.Settings.Skin with
                {
                    LaneBackgroundIntensity = 0,
                    LaneLineIntensity = 0,
                    ShowJudgmentText = true,
                    JudgmentSkin = tricolor ? PlaybackChartViewerJudgmentSkin.TricolorStatic : PlaybackChartViewerJudgmentSkin.DefaultStatic,
                },
            };
            PlaybackChartViewerSettings narrow = settings with { Skin = settings.Skin with { KeyWidth = 5, BlackKeyWidth = 5, ScratchWidth = 5 } };
            // 同梱素材のセル幅は既定の表示倍率で約25 DIPです。桁増加で左端は半セル移り、
            // 末尾だけの変化は、同じ三桁幅の右端一セルに留まります。
            double pixel = 198d / 659 * settings.Skin.JudgmentScalePercent / 100;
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
                SkinPixels hidden = chart.Render(position, applied with { Skin = applied.Skin with { ShowJudgmentText = false } });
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
                Skin = SkinProbe.Settings.Skin with
                {
                    ShowJudgmentText = true,
                    JudgmentScalePercent = 155,
                    JudgmentOffsetY = -14,
                },
            };
            SkinPixels first = chart.Render(1.12, settings);
            SkinPixels moved = chart.Render(1.23, settings with { Skin = settings.Skin with { JudgmentSkin = PlaybackChartViewerJudgmentSkin.Default } });
            Assert.IsFalse(moved.DiffersFrom(chart.Render(1.23, settings), chart.Frame), "PMSでは専用判定を描きます。");

            PlaybackChartViewerSettings hidden = settings with { Skin = settings.Skin with { ShowJudgmentText = false } };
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
            PlaybackChartViewerSettings settings = SkinProbe.TimeSettings with
            {
                Skin = SkinProbe.TimeSettings.Skin with
                {
                    NoteSkin = PlaybackChartViewerNoteSkin.Simple,
                    NoteThickness = thickness,
                    EventLineThickness = 6,
                    MeasureLineOpacity = 100,
                },
            };
            int top = NearestEdge(originY * scale);
            int head = RoundedPixels(thickness, scale);
            int measure = RoundedPixels(settings.Skin.MeasureLineThickness, scale);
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
            PlaybackChartViewerSettings settings = SkinProbe.TimeSettings;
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
            PlaybackChartViewerSettings settings = SkinProbe.TimeSettings;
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
            PlaybackChartViewerSettings settings = SkinProbe.TimeSettings with
            {
                Skin = SkinProbe.TimeSettings.Skin with
                {
                    JudgmentLineThickness = 3,
                    EventLineThickness = 0.2,
                    MeasureLineThickness = 0,
                },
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
            PlaybackChartViewerSettings settings = SkinProbe.TimeSettings with
            {
                Skin = SkinProbe.TimeSettings.Skin with { NoteThickness = thickness, ShowInvisible = true },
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

    /// <summary>幅36の静止POPは真円の弧と平らな切断面、内側だけの陰影と白帯を持ち、左右対称です。</summary>
    /// <remarks>再準備後の物理画素を比較し、中央だけでなく切断面の両端と図形外も確認します。</remarks>
    [TestMethod]
    [DataRow(1.0)]
    [DataRow(1.25)]
    [DataRow(1.5)]
    public void ViewerPopHasFlatCutsAndShadesOnlyInsideTheCircle(double scale)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            PlaybackChartViewerSettings baseline = PmsSettings(PlaybackChartViewerNoteSkin.PopStatic);
            // 下段の安静時の幅は44 DIP×90%÷1.1＝36 DIP。円弧の同じ内外を観察します。
            PlaybackChartViewerSettings settings = baseline with { Skin = baseline.Skin with { KeyWidth = 44, NoteWidthPercent = 90 } };
            var chart = new SkinProbe(PlaybackLaneMode.Popn9, [.. Enumerable.Range(1, 9).Select(i => SkinTap(i, .89875))], settings);
            SkinPixels blank = new SkinProbe(PlaybackLaneMode.Popn9, [], settings).Render(.5, settings, scale);
            SkinPixels face = chart.Render(.5, settings, scale, reprepare: true);
            int x = (int)(chart.LaneCenter(5) * scale);
            int y = (int)(100 * scale);
            int X(double dx) => x + (int)(dx * scale);
            int Y(double dy) => y + (int)(dy * scale);
            Color ColorAt(double dx, double dy) => SkinColor(face.At(X(dx), Y(dy)));
            Assert.AreNotEqual(blank.At(X(13), Y(9)), face.At(X(13), Y(9)), "弧の内側です。");
            Assert.AreEqual(blank.At(X(17), Y(9)), face.At(X(17), Y(9)), "真円の外側に影はありません。");
            Assert.AreEqual(blank.At(x, Y(11)), face.At(x, Y(11)), "上下は平らに切ります。");
            Assert.AreEqual(blank.At(x, Y(-12)), face.At(x, Y(-12)));
            Color field = ColorAt(0, -4);
            Assert.IsTrue(field.R > 210 && field.G < 75 && field.B < 90, $"中央は赤のままです: {field}");
            Assert.IsTrue(ColorAt(0, -9).R < field.R && ColorAt(0, 9).R < field.R);
            Assert.IsTrue(ColorAt(-16, 4).R < field.R && ColorAt(16, 4).R < field.R);
            Color stripe = ColorAt(0, 0);
            Assert.IsTrue(stripe.G > 200 && stripe.G < 240 && Math.Abs(stripe.R - stripe.B) < 10);
            Assert.IsTrue(ColorAt(-16, 0).G < stripe.G && ColorAt(16, 0).G < stripe.G);
            for (int lane = 1; lane <= 4; lane++)
            {
                Color left = SkinColor(face.At((int)(chart.LaneCenter(lane) * scale), Y(4)));
                Color right = SkinColor(face.At((int)(chart.LaneCenter(10 - lane) * scale), Y(4)));
                Assert.AreEqual(left.R, right.R, 2, $"列{lane}");
                Assert.AreEqual(left.G, right.G, 2, $"列{lane}");
                Assert.AreEqual(left.B, right.B, 2, $"列{lane}");
            }
        });
    }

    /// <summary>半拍以後にある目の切替境界だけを観測し、静止POPの開眼固定と同一位置の再現を確認します。</summary>
    [TestMethod]
    public void ViewerPopEyesFollowSongTimeIndependentlyOfSize()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            SkinPixels open = At(.379, PlaybackChartViewerNoteSkin.Pop);
            SkinPixels closed = At(.380, PlaybackChartViewerNoteSkin.Pop);
            SkinPixels stillClosed = At(.759, PlaybackChartViewerNoteSkin.Pop);
            SkinPixels reopened = At(.760, PlaybackChartViewerNoteSkin.Pop);
            Assert.IsTrue(open.DiffersFrom(closed, open.Frame));
            Assert.IsFalse(closed.DiffersFrom(stillClosed, open.Frame));
            Assert.IsFalse(open.DiffersFrom(reopened, open.Frame));
            Assert.IsFalse(open.DiffersFrom(At(.380, PlaybackChartViewerNoteSkin.PopStatic), open.Frame));
            Assert.IsFalse(open.DiffersFrom(At(.500, PlaybackChartViewerNoteSkin.PopStatic), open.Frame));
            Assert.IsFalse(closed.DiffersFrom(At(.380, PlaybackChartViewerNoteSkin.Pop), open.Frame));

            static SkinPixels At(double seconds, PlaybackChartViewerNoteSkin style)
            {
                PlaybackChartViewerSettings settings = PmsSettings(style);
                return new SkinProbe(PlaybackLaneMode.Popn9, [SkinTap(5, seconds + .39875)], settings).Render(seconds, settings);
            }
        });
    }

    /// <summary>同じレーン幅でも配置先の下段・上段で可視幅が異なり、拍ごとの拡大で中心と配色は動きません。</summary>
    /// <remarks>元鍵2と5を交換し、左右への偏り、元鍵での段判定、幅率の無視、アトラス余白の計上と常時拡大を検出します。</remarks>
    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, false)]
    [DataRow(true, true)]
    [DataRow(false, true)]
    public void ViewerPmsPulseKeepsTheCenterAndBaseColors(bool pop, bool fiveKeys)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            const double dpi = 2.5;
            PlaybackLaneMode mode = fiveKeys ? PlaybackLaneMode.Popn5 : PlaybackLaneMode.Popn9;
            PlaybackChartViewerSettings baseline = PmsSettings(pop ? PlaybackChartViewerNoteSkin.Pop : PlaybackChartViewerNoteSkin.PmsBeatPulse);
            PlaybackChartViewerSettings animated = baseline with
            {
                Left = new PlaybackChartViewerSideSettings { Arrangement = PlaybackChartViewerArrangement.Numeric }
                    .WithSequence(fiveKeys ? 5 : 9, fiveKeys ? "15342" : "153426789"),
                Skin = baseline.Skin with { KeyWidth = 55, BlackKeyWidth = 55, NoteWidthPercent = 88 },
            };
            PlaybackChartViewerSettings fixedSize = animated with
            {
                Skin = animated.Skin with { NoteSkin = pop ? PlaybackChartViewerNoteSkin.PopStatic : PlaybackChartViewerNoteSkin.PmsBeat },
            };
            SkinPixels plain = new SkinProbe(mode, [], animated).Render(0, animated, dpi);
            SkinPixels max = At(0, animated);
            SkinPixels quarter = At(.125, animated);
            SkinPixels half = At(.25, animated);
            Assert.IsFalse(half.DiffersFrom(At(0, fixedSize), plain.Frame));
            Assert.IsFalse(half.DiffersFrom(At(.5, fixedSize), plain.Frame));

            // 左余白84、最初の境界1、ピッチ56 DIP。元鍵2は左から5列目、元鍵5は2列目です。
            const double lower = 841.25, upper = 421.25;
            CheckColumn(lower, stillWidth: 110, quarterWidth: 115.5, maxWidth: 121);
            CheckColumn(upper, stillWidth: 100, quarterWidth: 105, maxWidth: 110);

            int row = pop ? 267 : 250; // 顔や白帯ではなく色面を比較する。
            Color lowerColor = SkinColor(half.At((int)lower, row));
            Color upperColor = SkinColor(half.At((int)upper, row));
            if (pop && fiveKeys)
            {
                Assert.IsTrue(lowerColor.G > 165 && lowerColor.R < 60, lowerColor.ToString());
                Assert.IsTrue(upperColor.B > 195 && upperColor.B > upperColor.R + 100, upperColor.ToString());
            }
            else if (pop)
            {
                Assert.IsTrue(lowerColor.R > 200 && lowerColor.G < 70, lowerColor.ToString());
                Assert.IsTrue(upperColor.R > 185 && upperColor.G > 155 && upperColor.B < 65, upperColor.ToString());
            }
            else
            {
                Assert.IsTrue(lowerColor.R > 160 && lowerColor.B - lowerColor.R < 25, lowerColor.ToString());
                Assert.IsTrue(upperColor.B > upperColor.R + 90, upperColor.ToString());
            }
            Assert.AreEqual(lowerColor.G, SkinColor(max.At((int)lower, row)).G, 10);
            Assert.AreEqual(upperColor.B, SkinColor(max.At((int)upper, row)).B, 10);

            void CheckColumn(double center, double stillWidth, double quarterWidth, double maxWidth)
            {
                var area = new Int32Rect((int)center - 68, 215, 136, 70);
                Check(half, stillWidth, pop ? 50 : 25);
                Check(quarter, quarterWidth, pop ? 53 : 26.5);
                Check(max, maxWidth, pop ? 56 : 28);

                void Check(SkinPixels image, double expectedWidth, double expectedHeight)
                {
                    int[] columns = image.ChangedColumns(plain, area);
                    // 縦の線形補間で隣接行に付く微かな色は、高さを測る色面には数えません。
                    int[] rows = [.. Enumerable.Range(area.Y, area.Height).Where(y =>
                    {
                        Color pixel = SkinColor(image.At((int)center, y));
                        Color background = SkinColor(plain.At((int)center, y));
                        return Math.Abs(pixel.R - background.R) >= 32 || Math.Abs(pixel.G - background.G) >= 32
                            || Math.Abs(pixel.B - background.B) >= 32;
                    })];
                    Assert.IsNotEmpty(columns);
                    Assert.IsNotEmpty(rows);
                    Assert.AreEqual(expectedWidth, columns.Length, 1.0, $"中心{center} 幅{expectedWidth}");
                    Assert.AreEqual(center, (columns[0] + columns[^1] + 1) / 2d, .75);
                    Assert.AreEqual(expectedHeight, rows.Length, 1.5, $"中心{center} 高さ{expectedHeight}");
                    Assert.AreEqual(250, (rows[0] + rows[^1] + 1) / 2d, 1.0);
                }
            }

            SkinPixels At(double t, PlaybackChartViewerSettings settings) =>
                new SkinProbe(mode, [SkinTap(2, t + .39875), SkinTap(5, t + .39875)], settings).Render(t, settings, dpi);
        });
    }

    /// <summary>通常のレーン幅では最大でも隣の列・注記欄にノーツを出さず、下段の頭は最外列でもレーン幅に達します。</summary>
    [TestMethod]
    public void ViewerPopPulseStaysInsideItsDestinationLane()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            PlaybackChartViewerSettings settings = PmsSettings(PlaybackChartViewerNoteSkin.Pop);
            SkinPixels blank = new SkinProbe(PlaybackLaneMode.Popn9, [], settings).Render(.5, settings);
            SkinPixels peak = new SkinProbe(PlaybackLaneMode.Popn9,
                [SkinTap(1, .89875), SkinTap(5, .89875), SkinTap(9, .89875)], settings).Render(.5, settings);
            // 既定の下段36、上段30、境界1 DIPに左注記欄84 DIPを足した下段の範囲。
            CollectionAssert.AreEqual(
                new[] { (85, 120), (221, 256), (357, 392) },
                new[] { (85, 120), (221, 256), (357, 392) }.Select(lane =>
                {
                    int[] changed = peak.ChangedColumns(blank, new Int32Rect(lane.Item1 - 4, 88, 44, 24));
                    return (changed[0], changed[^1]);
                }).ToArray());
            Assert.IsFalse(peak.DiffersFrom(blank, new Int32Rect(121, 88, 100, 24)));
            Assert.IsFalse(peak.DiffersFrom(blank, new Int32Rect(257, 88, 100, 24)));
            Assert.IsFalse(peak.DiffersFrom(blank, new Int32Rect(0, 0, 85, SkinProbe.Height)));
            Assert.IsFalse(peak.DiffersFrom(blank, new Int32Rect(393, 0, blank.Frame.Width - 393, SkinProbe.Height)));
        });
    }

    /// <summary>過小な枠で隣接する正幅が同じ1画素に収まるときも、同一行なら右、異なる行なら下が前面です。</summary>
    [TestMethod]
    public void ViewerPmsKeepsTheDisplayOrderAtTheMinimumWidth()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            PlaybackChartViewerSettings baseline = PmsSettings(PlaybackChartViewerNoteSkin.PmsBeatPulse);
            PlaybackChartViewerSettings settings = baseline with
            {
                Skin = baseline.Skin with { KeyWidth = 1, BlackKeyWidth = 1, LaneLineThickness = 0 },
            };
            // 枠幅12 DIPの中央へ9列を縮めると、列5と6は共に物理画素6を使う。
            const int x = 6, y = 100;
            PlaybackDisplayNote left = SkinTap(5, .89875);
            PlaybackDisplayNote right = SkinTap(6, .89875);
            PlaybackDisplayNote lowerLeft = SkinTap(5, .88875);
            SkinPixels blank = Draw();
            SkinPixels a = Draw(left);
            SkinPixels b = Draw(right);
            SkinPixels same = Draw(right, left);
            SkinPixels lower = Draw(lowerLeft, right);
            Assert.AreNotEqual(blank.At(x, y), a.At(x, y));
            Assert.AreNotEqual(blank.At(x, y), b.At(x, y));
            Assert.AreNotEqual(a.At(x, y), b.At(x, y));
            Assert.AreEqual(b.At(x, y), same.At(x, y));
            Assert.AreEqual(Draw(lowerLeft).At(x, y), lower.At(x, y));
            Assert.AreNotEqual(lower.At(x, y), same.At(x, y));

            SkinPixels Draw(params PlaybackDisplayNote[] taps) =>
                new SkinProbe(PlaybackLaneMode.Popn9, taps, settings).Render(.5, settings, chartWidth: 12);
        });
    }

    /// <summary>最大時だけ上下端へ届く頭を、同行重複の間引きや中央行基準の抽出で落としません。</summary>
    [TestMethod]
    public void ViewerPopIncludesTheMaximumPulseAtBothVerticalEdges()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            PlaybackChartViewerSettings settings = PmsSettings(PlaybackChartViewerNoteSkin.Pop);
            PlaybackChartViewerSettings fixedSize = PmsSettings(PlaybackChartViewerNoteSkin.PopStatic);
            var chart = new SkinProbe(PlaybackLaneMode.Popn9,
                [SkinTap(5, 1.44875), SkinTap(5, 1.4485), SkinTap(5, .14875), SkinTap(5, .1485)], settings);
            SkinPixels blank = new SkinProbe(PlaybackLaneMode.Popn9, [], settings).Render(.5, settings);
            SkinPixels pulse = chart.Render(.5, settings);
            Assert.IsFalse(chart.Render(.5, fixedSize).DiffersFrom(blank, blank.Frame));
            int x = chart.LaneCenter(5);
            Assert.AreNotEqual(blank.At(x, 0), pulse.At(x, 0));
            Assert.AreNotEqual(blank.At(x, 239), pulse.At(x, 239));
            Assert.AreEqual(blank.At(x, 240), pulse.At(x, 240));
        });
    }

    /// <summary>静止版との差が出るのは通常とLN・CN・HCNの頭だけです。胴、地雷、不可視枠は拡大しません。</summary>
    [TestMethod]
    public void ViewerPmsExpandsOnlyLongHeadsAndNormalNotes()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            PlaybackChartViewerSettings settings = PmsSettings(PlaybackChartViewerNoteSkin.PmsBeatPulse);
            PlaybackChartViewerSettings fixedSize = PmsSettings(PlaybackChartViewerNoteSkin.PmsBeat);
            var chart = new SkinProbe(PlaybackLaneMode.Popn9,
                [new(1, PlaybackNoteKind.Long, SkinPoint(.79875), SkinPoint(1.09875)),
                 new(3, PlaybackNoteKind.Charge, SkinPoint(.79875), SkinPoint(1.09875)),
                 new(5, PlaybackNoteKind.HellCharge, SkinPoint(.79875), SkinPoint(1.09875)),
                 new(7, PlaybackNoteKind.Mine, SkinPoint(.79875), SkinPoint(.79875)),
                 new(9, PlaybackNoteKind.Invisible, SkinPoint(.79875), SkinPoint(.79875))], settings);
            SkinPixels active = chart.Render(.5, settings);
            SkinPixels still = chart.Render(.5, fixedSize);
            SkinPixels empty = new SkinProbe(PlaybackLaneMode.Popn9, [], settings).Render(.5, settings);
            foreach (int lane in new[] { 1, 3, 5 })
            {
                int x = chart.LaneCenter(lane);
                Assert.AreNotEqual(still.At(x + 17, 120), active.At(x + 17, 120), $"列{lane} 始端");
                if (lane == 1)
                {
                    Assert.AreEqual(empty.At(x, 57), active.At(x, 57), "通常LNは終端に頭を追加しません。");
                }
                else
                {
                    Assert.AreNotEqual(still.At(x + 17, 60), active.At(x + 17, 60), $"列{lane} 終端");
                }
                Assert.AreNotEqual(empty.At(x + 17, 90), active.At(x + 17, 90), "胴の幅は縮めません。");
                Assert.IsFalse(still.DiffersFrom(active, new Int32Rect(x - 21, 70, 42, 40)));
            }
            foreach (int lane in new[] { 7, 9 })
            {
                var area = new Int32Rect(chart.LaneCenter(lane) - 22, 105, 44, 23);
                Assert.HasCount(36, active.ChangedColumns(empty, area), "地雷・不可視枠の幅は縮めません。");
                Assert.IsFalse(active.DiffersFrom(still, area));
            }
        });
    }

    /// <summary>非表示相当の高さとDPI変更を挟んでも、同じ曲位置の表情と最大拡大は新しいWARPデバイスと一致します。</summary>
    /// <remarks>再作成後の描画を照合します。GPUの消失そのものやOSによるモニターの移動は起こしません。</remarks>
    [TestMethod]
    public void ViewerPopRebuildsTheAtlasWithoutResettingPhase()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            PlaybackChartViewerSettings settings = PmsSettings(PlaybackChartViewerNoteSkin.Pop);
            var chart = new SkinProbe(PlaybackLaneMode.Popn9, [SkinTap(4, .89875), SkinTap(5, .89875)], settings);
            SkinPixels blank = new SkinProbe(PlaybackLaneMode.Popn9, [], settings).Render(.5, settings, 1.5);
            SkinPixels resized = chart.Render(.5, settings, 1.5, reprepare: true);
            SkinPixels fresh = chart.Render(.5, settings, 1.5);
            Assert.IsTrue(resized.DiffersFrom(blank, fresh.Frame));
            Assert.IsFalse(resized.DiffersFrom(fresh, fresh.Frame));
        });
    }

    /// <summary>最小の幅と厚さでもPOPが消えず、拡大が終わると同じ位置の静止顔に戻ります。</summary>
    [TestMethod]
    public void ViewerPopRetainsTheSmallestHead()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            PlaybackChartViewerSettings baseline = PmsSettings(PlaybackChartViewerNoteSkin.Pop);
            PlaybackChartViewerSettings thin = baseline with { Skin = baseline.Skin with { KeyWidth = 1, BlackKeyWidth = 1, NoteWidthPercent = 10, NoteThickness = 1 } };
            var chart = new SkinProbe(PlaybackLaneMode.Popn9, [SkinTap(5, .64875)], thin);
            SkinPixels blank = new SkinProbe(PlaybackLaneMode.Popn9, [], thin).Render(.25, thin);
            SkinPixels still = chart.Render(.25, thin);
            var area = new Int32Rect(chart.LaneCenter(5) - 1, 98, 3, 4);
            Assert.IsTrue(still.DiffersFrom(blank, area));
            Assert.IsFalse(still.DiffersFrom(chart.Render(.25, thin with { Skin = thin.Skin with { NoteSkin = PlaybackChartViewerNoteSkin.PopStatic } }), area));
        });
    }

    /// <summary>狭い譜面枠の右端に丸まる正幅のPMSレーンは、枠内の最後の1物理画素に各部品を描きます。</summary>
    /// <remarks>100% DPI・境界なしで、頭、LN胴、地雷、不可視枠、全幅ビームを対照の画素と比べます。右の注記欄を広げません。</remarks>
    [TestMethod]
    public void ViewerPmsKeepsTheOuterPixelOnANarrowSurface()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            const int width = 164;
            const int lane = 9;
            const int right = 134;
            PlaybackChartViewerSettings pms = PmsSettings(PlaybackChartViewerNoteSkin.PmsBeat);
            PlaybackChartViewerSettings settings = pms with { Skin = pms.Skin with { KeyWidth = 1, BlackKeyWidth = 30, LaneLineThickness = 0, NoteWidthPercent = 100 } };
            // 125 DIPの自然幅を、中央の104.96 DIPへ縮小します。
            // 右端列の左右[133.64032, 134.48)はどちらも134に丸まるので、描画列は[133, 134)です。
            SkinPixels blank = new SkinProbe(PlaybackLaneMode.Popn9, [], settings).Render(.5, settings, chartWidth: width);
            SkinPixels all = new SkinProbe(PlaybackLaneMode.Popn9,
                [SkinTap(lane, .89875),
                 new(lane, PlaybackNoteKind.Long, SkinPoint(.69875), SkinPoint(.79875)),
                 new(lane, PlaybackNoteKind.Mine, SkinPoint(1.09875), SkinPoint(1.09875)),
                 new(lane, PlaybackNoteKind.Invisible, SkinPoint(1.19875), SkinPoint(1.19875))], settings)
                .Render(.5, settings, chartWidth: width);
            Assert.AreNotEqual(blank.At(right - 1, 100), all.At(right - 1, 100), "PMS-beat静止の頭を描きます。");
            Assert.AreNotEqual(blank.At(right - 1, 128), all.At(right - 1, 128), "LN胴を描きます。");
            Assert.AreEqual(0x880000u, all.At(right - 1, 55), "地雷を描きます。");
            Assert.AreEqual(0xffff00u, all.At(right - 1, 35), "不可視枠を描きます。");
            var outside = new Int32Rect(right, 0, width - right, SkinProbe.Height);
            Assert.AreEqual(0u, blank.At(right, 100), "右の注記欄にレーンを広げません。");
            Assert.IsFalse(all.DiffersFrom(blank, outside), "頭と胴を外周より外に描きません。");

            PlaybackChartViewerSettings without = settings with { Mode = PlaybackChartViewerMode.Game };
            PlaybackChartViewerSettings beam = without with { Skin = without.Skin with { ShowKeyBeam = true } };
            var press = new SkinProbe(PlaybackLaneMode.Popn9, [SkinTap(lane, 1)], beam);
            SkinPixels lit = press.Render(1, beam, chartWidth: width);
            SkinPixels dark = press.Render(1, without, chartWidth: width);
            CollectionAssert.AreEqual(new[] { right - 1 }, lit.ChangedColumns(dark, new Int32Rect(right - 3, 60, 6, 1)),
                "全幅ビームも端の1物理画素を使います。");
            Assert.IsFalse(lit.DiffersFrom(dark, outside));
        });
    }

    /// <summary>PMSは下段だけ両境界を含め、通常押下・LN離鍵から濃さを保ったまま50msで中央へ縮めます。</summary>
    [TestMethod]
    [DataRow(false, 5, 38)]
    [DataRow(false, 6, 30)]
    [DataRow(true, 5, 38)]
    [DataRow(true, 6, 30)]
    public void ViewerPmsBeamNarrowsWithoutDimming(bool longNote, int lane, int initialWidth)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            PlaybackChartViewerSettings without = PmsSettings(PlaybackChartViewerNoteSkin.PopStatic) with { Mode = PlaybackChartViewerMode.Game };
            PlaybackChartViewerSettings beam = without with { Skin = without.Skin with { ShowKeyBeam = true, ShowLongKeyBeam = longNote } };
            PlaybackDisplayNote note = longNote ? new(lane, PlaybackNoteKind.Long, SkinPoint(.1), SkinPoint(1)) : SkinTap(lane, 1);
            var chart = new SkinProbe(PlaybackLaneMode.Popn9, [note], beam);
            int center = chart.LaneCenter(lane);
            var area = new Int32Rect(center - 22, 60, 44, 1);
            SkinPixels full = Sample(1, initialWidth);
            if (longNote) { Assert.AreEqual(Sample(.95, initialWidth).At(center, 60), full.At(center, 60)); }
            SkinPixels narrower = Sample(1.025, null);
            Sample(1.05, 0);
            Assert.AreEqual(full.At(center, 60), narrower.At(center, 60));
            if (lane == 5)
            {
                SkinPixels adjacent = new SkinProbe(PlaybackLaneMode.Popn9, [note, SkinTap(6, 1)], beam).Render(1, beam);
                Assert.AreEqual(full.At(center + 18, 60), adjacent.At(center + 18, 60), "共有する境界の輝度を二重に加算しません。");
                Assert.AreNotEqual(full.At(center + 21, 60), adjacent.At(center + 21, 60));
            }

            SkinPixels Sample(double at, int? width)
            {
                SkinPixels lit = chart.Render(at, beam);
                int[] columns = lit.ChangedColumns(chart.Render(at, without), area);
                if (width is int expected) { Assert.HasCount(expected, columns, $"t={at}"); }
                else { Assert.IsTrue(columns.Length > 0 && columns.Length < initialWidth, $"t={at}"); }
                if (columns.Length > 0)
                {
                    Assert.AreEqual(center - .5, (columns[0] + columns[^1]) / 2d, .51);
                }
                return lit;
            }
        });
    }

    /// <summary>100%透過ではなく白の不透明度で、小節線だけを有色背景に合成します。拍目盛り、小節番号とイベントは変えません。</summary>
    [TestMethod]
    public void ViewerMeasureOpacityAffectsOnlyTheMeasureStroke()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            PlaybackChartViewerSettings settings = PmsSettings(PlaybackChartViewerNoteSkin.PopStatic) with { Mode = PlaybackChartViewerMode.Beat };
            var chart = new SkinProbe(PlaybackLaneMode.Popn9, [], settings, [new(1, SkinPoint(0))],
                [new(SkinPoint(.75), PlaybackDisplayControlKind.Bpm, 140)]);
            SkinPixels none = Draw(0);
            SkinPixels half = Draw(50);
            SkinPixels full = Draw(100);
            int x = chart.LaneCenter(5);
            const int y = SkinProbe.Judge - 1;
            Assert.AreEqual(0x582020u, none.At(x, y));
            Assert.AreEqual(0xffffffu, full.At(x, y));
            Color mixed = SkinColor(half.At(x, y));
            Assert.AreEqual(171.5, mixed.R, 1);
            Assert.AreEqual(143.5, mixed.G, 1);
            Assert.AreEqual(143.5, mixed.B, 1);
            Assert.AreEqual(0x808080u, none.At(x, y - 60));
            Assert.IsFalse(none.DiffersFrom(full, new Int32Rect(chart.Left, 0, (int)chart.Layout.Width, y)));
            var left = new Int32Rect(0, 0, chart.Left, SkinProbe.Height);
            var right = new Int32Rect(chart.Width - chart.Left, 0, chart.Left, SkinProbe.Height);
            SkinPixels blank = new SkinProbe(PlaybackLaneMode.Popn9, [], settings).Render(0, settings);
            Assert.IsTrue(none.DiffersFrom(blank, left), "番号を残します。");
            Assert.IsTrue(none.DiffersFrom(blank, right), "BPMの印を残します。");
            Assert.IsFalse(none.DiffersFrom(full, left));
            Assert.IsFalse(none.DiffersFrom(full, right));

            SkinPixels Draw(double opacity) => chart.Render(0, settings with { Skin = settings.Skin with { MeasureLineOpacity = opacity } });
        });
    }

    /// <summary>点滅するPMSの判定線は最低時の暗い上下端まで赤く発光し、最大時の暖色の芯は中央の細い範囲に収まります。</summary>
    /// <remarks>承認済みの見本を縦6倍で描いた色と幅の範囲を、画面外の実描画で確認します。</remarks>
    [TestMethod]
    public void ViewerPmsFlashDrawsWarmNarrowCoreAndLitEdges()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            const int scale = 6, height = 8 * scale;
            const int bottom = SkinProbe.Judge * scale, top = bottom - height;
            PlaybackChartViewerSettings settings = PmsJudgmentFlashSettings();
            var chart = new SkinProbe(PlaybackLaneMode.Popn9, [], settings);
            int x = chart.LaneCenter(5) * scale;
            SkinPixels dim = chart.Render(0, settings, scale);
            SkinPixels peak = chart.Render(1.5, settings, scale);

            Assert.AreEqual(dim.At(x, top - 1), peak.At(x, top - 1), "線上の譜面背景は発光しません。");
            Assert.AreEqual(dim.At(x, bottom), peak.At(x, bottom), "線下の譜面背景は発光しません。");
            Color[] darkRows = ReadRows(dim);
            Color[] brightRows = ReadRows(peak);
            Color center = brightRows.MaxBy(PmsLineBrightness);
            for (int row = 0; row < height; row++)
            {
                Color hot = brightRows[row];
                Assert.IsTrue(hot.R > hot.G && hot.G > hot.B, $"最大時の行 {row} が暖色ではありません: {hot}");
                Assert.IsTrue(PmsLineBrightness(hot) > PmsLineBrightness(darkRows[row]), $"行 {row} は最低時より明るくなります。");
            }

            AssertReferenceColor(brightRows[0], 125, 21, 16);
            AssertReferenceColor(center, 255, 185, 168);
            AssertReferenceColor(brightRows[^1], 134, 38, 32);
            Assert.AreEqual(7d, PmsLineBrightness(darkRows[0]), 3);
            Assert.AreEqual(7d, PmsLineBrightness(darkRows[^1]), 3);
            Assert.AreEqual(33d, PmsLineBrightness(darkRows[11]), 5);
            Assert.AreEqual(33d, PmsLineBrightness(darkRows[36]), 5);
            Assert.AreEqual(84d, darkRows.Max(PmsLineBrightness), 5);
            Assert.AreEqual(111d, PmsLineBrightness(brightRows[11]), 5);
            Assert.AreEqual(199d, PmsLineBrightness(center), 5);
            Assert.AreEqual(124d, PmsLineBrightness(brightRows[36]), 5);

            int[] lit = [.. Enumerable.Range(0, height).Where(row => PmsLineBrightness(brightRows[row]) >= 175)];
            Assert.IsTrue(lit.Length is >= 8 and <= 10, $"中央の明芯の幅は {lit.Length} 物理行です。");
            Assert.AreEqual(lit.Length, lit[^1] - lit[0] + 1, "芯が途中で途切れたり複数に分かれたりしません。");
            Assert.IsTrue(lit[0] < height / 2 && lit[^1] >= height / 2, "明芯は線の中央付近に収まります。");

            Console.WriteLine($"9KEYS判定線: 最低/最大の中央Y′={darkRows.Max(PmsLineBrightness):F2}/{PmsLineBrightness(center):F2}; "
                + $"最大の上下端Y′={PmsLineBrightness(brightRows[0]):F2}/{PmsLineBrightness(brightRows[^1]):F2}; 芯={lit.Length / (double)scale:F2} DIP");

            Color[] ReadRows(SkinPixels frame) =>
                [.. Enumerable.Range(top, height).Select(y => SkinColor(frame.At(x, y)))];
        });

        static void AssertReferenceColor(Color pixel, double r, double g, double b)
        {
            Assert.AreEqual(r, pixel.R, 6, $"R: {pixel}");
            Assert.AreEqual(g, pixel.G, 6, $"G: {pixel}");
            Assert.AreEqual(b, pixel.B, 6, $"B: {pixel}");
        }
    }

    /// <summary>PMSは曲内時刻で最低・中・最低・最大を繰り返し、各行の明暗を直線補間します。</summary>
    /// <remarks>山の上り下り、STOP中の曲内時計、二周期目とグローの独立を実描画で確認します。</remarks>
    [TestMethod]
    public void ViewerPmsFlashAndGlowAreIndependent()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            const int scale = 2, height = 8 * scale;
            const int bottom = SkinProbe.Judge * scale, top = bottom - height;
            PlaybackChartViewerSettings settings = PmsJudgmentFlashSettings();
            var chart = new SkinProbe(PlaybackLaneMode.Popn9, [], settings);
            int x = chart.LaneCenter(5) * scale;
            var strip = new Int32Rect(x, top, 1, height);
            SkinPixels dark = chart.Render(0, settings, scale);
            SkinPixels middle = chart.Render(.5, settings, scale);
            SkinPixels bright = chart.Render(1.5, settings, scale);
            Assert.IsTrue(PmsLineBrightness(Row(middle, top + height / 2)) > PmsLineBrightness(Row(dark, top + height / 2)) + 40,
                "弱い山も最低時とはっきり区別できます。");
            AssertMix(middle, .5);
            Assert.IsFalse(dark.DiffersFrom(chart.Render(1, settings, scale), strip));
            Assert.IsFalse(dark.DiffersFrom(chart.Render(2, settings, scale), strip));
            Assert.IsFalse(middle.DiffersFrom(chart.Render(2.5, settings, scale), strip));
            Assert.IsFalse(bright.DiffersFrom(chart.Render(3.5, settings, scale), strip));
            Assert.IsFalse(middle.DiffersFrom(chart.Render(1.25, settings, scale), strip));
            Assert.IsFalse(middle.DiffersFrom(chart.Render(1.75, settings, scale), strip));

            foreach ((double seconds, double amount) in new[] { (.125, .125), (.625, .375), (1.125, .25), (1.625, .75), (1.875, .25) })
            {
                AssertMix(chart.Render(seconds, settings, scale), amount);
            }

            // 各頂点の前後25 msも変化するため、山の頂点に保持はありません。
            foreach ((double seconds, SkinPixels summit) in new[] { (.5, middle), (1.5, bright) })
            {
                int y = top + height / 2;
                double summitY = PmsLineBrightness(Row(summit, y));
                foreach (double nearby in new[] { seconds - .025, seconds + .025 })
                {
                    double actual = PmsLineBrightness(Row(chart.Render(nearby, settings, scale), y));
                    Assert.IsTrue(summitY - actual > 1, $"{nearby:F3} 秒では頂点より暗いこと。");
                }
            }

            var stoppedBeat = new SkinProbe(PlaybackLaneMode.Popn9, [], settings,
                controls: [new(SkinPoint(1.24), PlaybackDisplayControlKind.Stop, 0.5)]);
            AssertMix(stoppedBeat.Render(1.375, settings, scale), .75);

            SkinPixels glow = chart.Render(1.5, settings with { Skin = settings.Skin with { ShowHitGlow = true } }, scale);
            Assert.IsFalse(glow.DiffersFrom(bright, strip));
            Assert.AreNotEqual(bright.At(x, top - 6), glow.At(x, top - 6));

            var five = new SkinProbe(PlaybackLaneMode.Popn5, [], settings);
            SkinPixels fivePeak = five.Render(1.5, settings, scale);
            for (int y = top; y < bottom; y++)
            {
                Assert.AreEqual(bright.At(x, y), fivePeak.At(five.LaneCenter(3) * scale, y), $"5鍵PMSと9鍵PMSの行 {y}");
            }

            Color Row(SkinPixels frame, int y) => SkinColor(frame.At(x, y));

            void AssertMix(SkinPixels frame, double amount)
            {
                for (int y = top; y < bottom; y++)
                {
                    Color from = Row(dark, y), to = Row(bright, y), actual = Row(frame, y);
                    Assert.AreEqual(from.R + (to.R - from.R) * amount, actual.R, 3, $"行{y} R（{amount}）");
                    Assert.AreEqual(from.G + (to.G - from.G) * amount, actual.G, 3, $"行{y} G（{amount}）");
                    Assert.AreEqual(from.B + (to.B - from.B) * amount, actual.B, 3, $"行{y} B（{amount}）");
                }
            }
        });
    }

    /// <summary>点滅OFFや他軸では、事前に点滅ブラシを準備しても従来の黒縁と赤帯を保ちます。</summary>
    [TestMethod]
    public void ViewerPmsNonFlashingAxesKeepTheirBlackBorders()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            const int scale = 2;
            const int bottom = SkinProbe.Judge * scale, top = bottom - 8 * scale;
            PlaybackChartViewerSettings settings = PmsJudgmentFlashSettings();
            var chart = new SkinProbe(PlaybackLaneMode.Popn9, [], settings);
            int x = chart.LaneCenter(5) * scale;
            var strip = new Int32Rect(x, top, 1, bottom - top);
            PlaybackChartViewerSettings off = settings with { Skin = settings.Skin with { FlashJudgmentLine = false } };
            SkinPixels still = chart.Render(1.5, off, scale, prepareFirst: settings);
            Assert.IsFalse(still.DiffersFrom(chart.Render(.5, off, scale), strip));
            Assert.IsFalse(still.DiffersFrom(chart.Render(1.5, settings with { Mode = PlaybackChartViewerMode.Time }, scale), strip));
            Assert.IsFalse(still.DiffersFrom(chart.Render(1.5, settings with { Mode = PlaybackChartViewerMode.Beat }, scale), strip));
            Assert.IsTrue(still.DiffersFrom(chart.Render(0, settings, scale), strip), "点滅中の最低色は静止時の配色とは別です。");

            for (int y = top; y < bottom; y++)
            {
                uint pixel = still.At(x, y);
                if (y < top + 3 || y >= bottom - 3)
                {
                    Assert.AreEqual(0u, pixel, $"静止時の黒縁 {y}");
                }
                else
                {
                    Color color = SkinColor(pixel);
                    Assert.IsTrue(color.R > color.G && color.R > color.B, $"静止時の赤帯 {y}: {color}");
                }
            }
            double center = PmsLineBrightness(SkinColor(still.At(x, top + 7)));
            Assert.IsTrue(center > PmsLineBrightness(SkinColor(still.At(x, top + 3))) + 20);
            Assert.IsTrue(center > PmsLineBrightness(SkinColor(still.At(x, bottom - 4))) + 20);
        });
    }

    /// <summary>演奏軸の投影が有限範囲を超えたときも、従来の静止した判定線を準備順に依存せず描きます。</summary>
    [TestMethod]
    public void ViewerPmsInvalidProjectionKeepsItsStaticJudgmentLine()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            const int scale = 2, height = 8 * scale;
            const int bottom = SkinProbe.Judge * scale, top = bottom - height;
            PlaybackChartViewerSettings on = PmsJudgmentFlashSettings();
            PlaybackChartViewerSettings off = on with { Skin = on.Skin with { FlashJudgmentLine = false } };
            // 先頭の有限なSCROLL倍率では、0.25秒の投影は有限、1.5秒（3拍）の積分は+∞になります。
            var chart = new SkinProbe(PlaybackLaneMode.Popn9, [], on,
                controls: [new(SkinPoint(0), PlaybackDisplayControlKind.Scroll, 1e308)]);
            int x = chart.LaneCenter(5) * scale;
            var strip = new Int32Rect(x, top, 1, height);
            SkinPixels still = chart.Render(1.5, off, scale);
            Assert.IsFalse(still.DiffersFrom(chart.Render(1.5, on, scale), strip));
            Assert.IsFalse(still.DiffersFrom(chart.Render(1.5, on, scale, prepareFirst: off), strip));
            Assert.IsTrue(still.DiffersFrom(chart.Render(.25, on, scale), strip), "投影が有限の間は点滅します。");
        });
    }

    private static PlaybackChartViewerSettings PmsJudgmentFlashSettings()
    {
        PlaybackChartViewerSettings baseline = PmsSettings(PlaybackChartViewerNoteSkin.PopStatic);
        return baseline with
        {
            Mode = PlaybackChartViewerMode.Game,
            Skin = baseline.Skin with { JudgmentLineThickness = 8, FlashJudgmentLine = true },
        };
    }

    private static double PmsLineBrightness(Color color) => .2126 * color.R + .7152 * color.G + .0722 * color.B;

    /// <summary>正の太さ3 DIP以下は丸めで赤を漏らさず黒だけ、太さ0では有色背景のままです。</summary>
    /// <remarks>先に太い線を準備し、ブラシが再利用される設定変更を含めます。</remarks>
    [TestMethod]
    [DataRow(1.0, 2.0, 2)]
    [DataRow(3.0, 1.25, 4)]
    [DataRow(3.0, 2.0, 6)]
    [DataRow(0.0, 2.0, 0)]
    public void ViewerNarrowPmsJudgmentLineUsesOnlyItsBlackBorders(double thickness, double scale, int pixels)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            PlaybackChartViewerSettings baseline = PmsSettings(PlaybackChartViewerNoteSkin.PopStatic) with { Mode = PlaybackChartViewerMode.Game };
            PlaybackChartViewerSettings wide = baseline with { Skin = baseline.Skin with { JudgmentLineThickness = 8, FlashJudgmentLine = true } };
            PlaybackChartViewerSettings narrow = baseline with { Skin = wide.Skin with { JudgmentLineThickness = thickness } };
            var chart = new SkinProbe(PlaybackLaneMode.Popn9, [], narrow);
            SkinPixels output = chart.Render(1.5, narrow, scale, prepareFirst: wide);
            int x = (int)(239 * scale);
            int bottom = (int)(180 * scale);
            for (int y = bottom - pixels; y < bottom; y++)
            {
                Assert.AreEqual(0u, output.At(x, y));
            }
            Assert.AreEqual(0x582020u, output.At(x, bottom - pixels - 1));
            Assert.AreEqual(0x582020u, output.At(x, bottom));
        });
    }

    /// <summary>beat・keyboardの判定線はPMSの幅や赤帯の明滅を使いません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ViewerOtherJudgmentLinesKeepTheirSolidColor(bool keyboard)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            PlaybackChartViewerSettings settings = SkinProbe.Settings with
            {
                Mode = PlaybackChartViewerMode.Game,
                Skin = SkinProbe.Settings.Skin with { JudgmentLineThickness = 8, FlashJudgmentLine = true },
            };
            var chart = new SkinProbe(keyboard ? PlaybackLaneMode.Keyboard24 : PlaybackLaneMode.Beat7, [], settings);
            SkinPixels frame = chart.Render(1.5, settings, 2);
            int x = chart.LaneCenter(1) * 2;
            for (int y = 344; y < 360; y++) { Assert.AreEqual(0xff0000u, frame.At(x, y)); }
            Assert.AreNotEqual(0xff0000u, frame.At(x, 343));
            Assert.AreNotEqual(0xff0000u, frame.At(x, 360));
        });
    }

    /// <summary>判定文字と数字の内部画素は120msまで57%、320msで18%になり、その直後に消えます。</summary>
    [TestMethod]
    public void ViewerPmsJudgmentFadesAsOne()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            PlaybackChartViewerSettings off = PmsSettings(PlaybackChartViewerNoteSkin.PopStatic) with { Mode = PlaybackChartViewerMode.Game };
            PlaybackChartViewerSettings on = off with { Skin = off.Skin with { ShowJudgmentText = true } };
            var chart = new SkinProbe(PlaybackLaneMode.Popn9, [SkinTap(5, 1)], on);
            int x = chart.LaneCenter(5) * 2;
            // 白い1の縦棒と、Oの縦棒に沿った同一点の緑成分を背景と比較します。
            SkinPixels plain = chart.Render(1, off, 2);
            SkinPixels first = chart.Render(1, on, 2);
            foreach ((double age, double opacity) in new[] { (0d, .57), (.12, .57), (.22, .375), (.32, .18), (.321, 0d) })
            {
                SkinPixels image = chart.Render(1 + age, on, 2);
                Assert.AreEqual(32 + 223 * opacity, SkinColor(image.At(x + 3, 276)).G, 2, $"数字 {age}");
                int left = x - 10;
                int background = SkinColor(plain.At(left, 236)).G;
                int initial = SkinColor(first.At(left, 236)).G - background;
                Assert.IsGreaterThan(30, initial);
                Assert.AreEqual(background + initial * opacity / .57, SkinColor(image.At(left, 236)).G, 2, $"文字 {age}");
            }
        });
    }

    /// <summary>PMSの判定文字と数字は新しい基準寸法と位置を使い、追加の上下補正と倍率、桁増加後の中央揃えを保ちます。</summary>
    [TestMethod]
    public void ViewerPmsComboAddsDigitsBelowTheFixedLabel()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            const double dpi = 4;
            const int center = 956; // 上下左右の設定が既定の9KEYSの中央群は239 DIP。
            PlaybackChartViewerSettings off = PmsSettings(PlaybackChartViewerNoteSkin.PopStatic) with { Mode = PlaybackChartViewerMode.Game };
            PlaybackChartViewerSettings on = off with { Skin = off.Skin with { ShowJudgmentText = true } };
            var chart = new SkinProbe(PlaybackLaneMode.Popn9, [.. Enumerable.Range(1, 10).Select(i => SkinTap(5, .1 * i))], on);
            SkinPixels nine = chart.Render(.95, on, dpi);
            SkinPixels ten = chart.Render(1.05, on, dpi);
            SkinPixels ninePlain = chart.Render(.95, off, dpi);
            SkinPixels tenPlain = chart.Render(1.05, off, dpi);
            // 判定位置180 DIPの71 DIP上から描き、輪郭は外側へ約0.8 DIP広がります。
            var label = new Int32Rect(center - 210, 432, 420, 70);
            var digits = new Int32Rect(center - 80, 515, 160, 67);
            CheckBounds(ten, tenPlain, label, 299);
            // 1は幅の細い字形のため、等幅セル中央から見た左余白が0より約10画素広くなります。
            CheckBounds(ten, tenPlain, digits, 107, 5);
            CheckBounds(nine, ninePlain, digits, 53, -1);
            Assert.IsFalse(nine.DiffersFrom(ten, label));
            Assert.IsFalse(ten.DiffersFrom(tenPlain, new Int32Rect(center - 210, 0, 420, 432)));
            Assert.IsFalse(ten.DiffersFrom(tenPlain, new Int32Rect(center - 210, 502, 420, 13)));
            Assert.IsFalse(ten.DiffersFrom(tenPlain, new Int32Rect(center - 210, 582, 420, 124)));

            // 正の7 DIPは上へ。倍率120%でも文字上端を基準に桁送りと行間を拡大します。
            PlaybackChartViewerSettings adjusted = on with { Skin = on.Skin with { JudgmentOffsetY = 7, JudgmentScalePercent = 120 } };
            SkinPixels shifted = chart.Render(1.05, adjusted, dpi);
            CheckBounds(shifted, tenPlain, new Int32Rect(center - 210, 404, 420, 84), 359);
            CheckBounds(shifted, tenPlain, new Int32Rect(center - 85, 503, 170, 80), 129, 6);
            Assert.IsFalse(shifted.DiffersFrom(tenPlain, new Int32Rect(center - 210, 0, 420, 404)));
            Assert.IsFalse(shifted.DiffersFrom(tenPlain, new Int32Rect(center - 210, 583, 420, 123)));

            static void CheckBounds(SkinPixels image, SkinPixels plain, Int32Rect area, int width, int offset = 0)
            {
                int[] columns = image.ChangedColumns(plain, area);
                int[] rows = image.ChangedRows(plain, area);
                Assert.IsNotEmpty(columns);
                Assert.IsNotEmpty(rows);
                Assert.AreEqual(width, columns[^1] - columns[0] + 1, 3);
                Assert.AreEqual(center + offset, (columns[0] + columns[^1] + 1) / 2d, 1.5);
                Assert.AreEqual(area.Y, rows[0], 1.0);
                Assert.AreEqual(area.Y + area.Height - 1, rows[^1], 1.0);
            }
        });
    }

    /// <summary>50%のカバーは同じ投影でノーツ頭と横のSC線を移動させ、演奏の中央だけを覆います。DPの間隔への塗り漏れや他軸への誤適用も検出します。</summary>
    /// <remarks>リフト60 DIP、実高240 DIPのWARP実描画を読み戻し、中央と横の短線の位置を物理画素で別々に確認します。</remarks>
    [TestMethod]
    [DataRow(false, 1d)]
    [DataRow(true, 2d)]
    public void ViewerLaneCoverProjectsNotesAndLeavesSideMarkersAndDoubleGap(bool pms, double dpi)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            PlaybackChartViewerSettings baseline = (pms ? PmsSettings(PlaybackChartViewerNoteSkin.PmsBeat) : SkinProbe.Settings) with
            {
                Mode = PlaybackChartViewerMode.Game,
                GameTravelMilliseconds = 500,
            };
            if (!pms)
            {
                baseline = baseline with { Skin = baseline.Skin with { NoteSkin = PlaybackChartViewerNoteSkin.Simple } };
            }

            var source = new PlaybackDisplayData(pms ? PlaybackLaneMode.Popn9 : PlaybackLaneMode.Beat14, 120, 120,
                [SkinTap(1, .25)], [], [new(SkinPoint(.625), PlaybackDisplayControlKind.Scroll, 1)])
            { IsBms = true };
            var chart = new SkinProbe(source, baseline);
            PlaybackChartViewerSettings covered = baseline with { Skin = baseline.Skin with { CoverPermille = 500, CoverSkin = PlaybackChartViewerCoverSkin.Gray } };
            SkinPixels plain = chart.Render(0, baseline, dpi);
            SkinPixels half = chart.Render(0, covered, dpi);
            int x = Pixel(chart.LaneCenter(1));
            uint coverColor = pms ? 0u : 0x2a2a2a;
            Assert.AreNotEqual(coverColor, plain.At(x, Pixel(40)), "0%では上部のレーン背景を覆わない。");
            Assert.AreEqual(coverColor, half.At(x, Pixel(40)));
            Assert.AreEqual(coverColor, half.At(x, Pixel(90) - 1), "カバーは実効判定位置180 DIPの半分まで。");
            Assert.AreNotEqual(coverColor, half.At(x, Pixel(90)), "90 DIPより下へカバーを延ばさない。");
            int headRow = Pixel(135) - 1;
            Assert.AreNotEqual(plain.At(x, headRow), half.At(x, headRow), "250 ms先の頭の判定基準位置は135 DIP。");
            Assert.AreNotEqual(half.At(x, Pixel(110)), half.At(x, headRow), "頭を消さず、カバー外のノーツ色を描く。");
            int markerX = Pixel(chart.Left - 4);
            int markerBottom = Pixel(67.5);
            Assert.AreEqual(0xffff00u, half.At(markerX, markerBottom - 1), "625 ms先のSCの横短線は67.5 DIPの直上。");
            Assert.AreNotEqual(0xffff00u, half.At(markerX, markerBottom));
            if (!pms)
            {
                int gap = Pixel(chart.Left + (chart.Layout.PlayFields[0].Width + chart.Layout.PlayFields[1].X) / 2);
                Assert.AreEqual(0u, half.At(gap, Pixel(40)), "二つのプレイ面の中央間隔を塗りません。");
                Assert.AreEqual(coverColor, half.At(Pixel(chart.LaneCenter(9)), Pixel(40)), "2Pにもカバーを描きます。");
            }

            foreach (PlaybackChartViewerMode guide in new[] { PlaybackChartViewerMode.Time, PlaybackChartViewerMode.Beat })
            {
                SkinPixels sameGuide = chart.Render(0, baseline with { Mode = guide }, dpi);
                SkinPixels coveredGuide = chart.Render(0, covered with { Mode = guide }, dpi);
                Assert.IsFalse(sameGuide.DiffersFrom(coveredGuide, new Int32Rect(0, 0, Pixel(chart.Width), Pixel(SkinProbe.Height))),
                    $"{guide}ではカバーが投影や画素を変えません。");
            }

            int Pixel(double dip) => (int)Math.Floor(dip * dpi);
        });
    }

    /// <summary>100%ではPMSの判定帯と中央揃えの頭を隠し、判定線より下に頭を漏らしません。ボム・判定文字・コンボはカバーより手前に残ります。</summary>
    [TestMethod]
    public void ViewerFullLaneCoverHidesThePmsHeadBelowTheJudgmentLineButKeepsEffects()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            PlaybackChartViewerSettings baseline = PmsSettings(PlaybackChartViewerNoteSkin.PmsBeat) with
            {
                Mode = PlaybackChartViewerMode.Game,
                Skin = PmsSettings(PlaybackChartViewerNoteSkin.PmsBeat).Skin with { JudgmentLineThickness = 8 },
            };
            var source = new PlaybackDisplayData(PlaybackLaneMode.Popn9, 120, 120,
                [SkinTap(2, 1), SkinTap(5, 1.0625)], [new(1, SkinPoint(1.0625))], [])
            { IsBms = true };
            var chart = new SkinProbe(source, baseline);
            PlaybackChartViewerSettings covered = baseline with { Skin = baseline.Skin with { CoverPermille = 1000 } };
            SkinPixels visible = chart.Render(1.0625, baseline);
            SkinPixels full = chart.Render(1.0625, covered);
            int judgeX = chart.LaneCenter(8);
            Assert.AreNotEqual(0u, visible.At(judgeX, 176), "比較元では判定線が見える。");
            Assert.AreEqual(0u, full.At(judgeX, 176));
            Assert.AreEqual(0u, full.At(judgeX, 179), "カバーの下端は判定位置180 DIPに揃える。");
            int headX = chart.LaneCenter(5);
            Assert.AreNotEqual(visible.At(headX, 190), visible.At(headX, 182), "比較元のPMSの頭は判定線より下にも出る。");
            Assert.AreEqual(visible.At(headX, 190), full.At(headX, 182), "全閉では下半分にも頭や判定帯が漏れない。");

            SkinPixels judgment = chart.Render(1.0625, covered with { Skin = covered.Skin with { ShowJudgmentText = true } });
            Assert.IsTrue(judgment.DiffersFrom(full, new Int32Rect(0, 113, chart.Width, 14)), "判定文字はカバーの手前。");
            Assert.IsTrue(judgment.DiffersFrom(full, new Int32Rect(0, 128, chart.Width, 14)), "コンボもカバーの手前。");
            SkinPixels bomb = chart.Render(1.0625, covered with { Skin = covered.Skin with { ShowHitExplosion = true } });
            Assert.IsTrue(bomb.DiffersFrom(full, new Int32Rect(0, 155, chart.Width, 25)), "ボムは覆われた領域にも描く。");
        });
    }

    /// <summary>同じ7KEYSでも、LR2風のBMSにはレーンカバーを適用し、bmsonの演奏軸には適用しません。</summary>
    /// <remarks>実解析から描画用の出自を渡すため、レーン数や時計のnull判定だけで形式を代用する誤りを区別できます。</remarks>
    [TestMethod]
    public void ViewerLaneCoverUsesChartFormatNotTheLr2Clock()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string bms = workspace.GetPath("cover.bms");
        string bmson = workspace.GetPath("cover.bmson");
        File.WriteAllText(bms, "#PLAYER 1\n#TITLE LR2 cover\n#BPM 120\n#WAV01 tone.wav\n#00018:0001\n");
        File.WriteAllText(bmson, """
            {"version":"1.0.0","info":{"title":"bmson cover","mode_hint":"beat-7k","init_bpm":120,"resolution":240},
             "lines":[{"y":0},{"y":960}],"sound_channels":[{"name":"tone.wav","notes":[{"x":6,"y":480}]}]}
            """);
        PlaybackDisplayData lr2 = PlaybackChart.Load(bms, BmsPlaybackTimingMode.Lr2).CreateDisplayData();
        PlaybackDisplayData ownClock = PlaybackChart.Load(bmson, BmsPlaybackTimingMode.Lr2).CreateDisplayData();
        Assert.IsNotNull(lr2.Lr2Clock);
        Assert.AreEqual(PlaybackLaneMode.Beat7, lr2.Mode);
        Assert.AreEqual(lr2.Mode, ownClock.Mode);

        TestUiDispatcherHost.Invoke(() =>
        {
            PlaybackChartViewerSettings baseline = SkinProbe.Settings;
            PlaybackChartViewerSettings covered = baseline with { Skin = baseline.Skin with { CoverPermille = 500 } };
            var lr2Chart = new SkinProbe(lr2, covered);
            int x = lr2Chart.LaneCenter(6);
            Assert.AreNotEqual(lr2Chart.Render(.25, baseline).At(x, 40), lr2Chart.Render(.25, covered).At(x, 40));
            var bmsonChart = new SkinProbe(ownClock, covered);
            Assert.IsFalse(bmsonChart.Render(.25, baseline).DiffersFrom(bmsonChart.Render(.25, covered), bmsonChart.Frame));
        });
    }

    private static PlaybackChartViewerSettings PmsSettings(PlaybackChartViewerNoteSkin style) =>
        SkinProbe.Settings with
        {
            Mode = PlaybackChartViewerMode.Time,
            Skin = PlaybackViewerSkin.PopnDefault with
            {
                ViewHeight = SkinProbe.Height,
                LiftDip = SkinProbe.Height - SkinProbe.Judge,
                NoteSkin = style,
                JudgmentLineThickness = 0,
                FlashJudgmentLine = false,
                ShowHitExplosion = false,
                ShowKeyBeam = false,
                HighlightHeldLong = false,
                ShowJudgmentText = false,
                ShowInvisible = true,
            },
        };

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

        internal static readonly PlaybackChartViewerSettings Settings = PlaybackChartViewerSettings.Default with
        {
            TimePixelsPerSecond = 200,
            BeatPixelsPerBeat = 60,
            Skin = PlaybackViewerSkin.Default with
            {
                ViewHeight = Height,
                LiftDip = Height - Judge - PlaybackViewerSkin.Default.LaneLineThickness,
                NoteThickness = 9,
                ShowHitGlow = false,
                ShowHitExplosion = false,
                ShowKeyBeam = false,
                HighlightHeldLong = false,
                ShowJudgmentText = false,
            },
        };

        // 時間軸には下枠がないため、同じ判定位置に合わせるには下枠分だけリフトを増やします。
        internal static readonly PlaybackChartViewerSettings TimeSettings = Settings with
        {
            Mode = PlaybackChartViewerMode.Time,
            Skin = Settings.Skin with { LiftDip = Height - Judge },
        };

        private readonly PlaybackChartViewerPlacement placement;
        private readonly PlaybackChartViewerData data;

        internal SkinProbe(PlaybackLaneMode mode, PlaybackDisplayNote[] notes, PlaybackChartViewerSettings? settings = null,
            PlaybackMeasureLine[]? measures = null, PlaybackDisplayControl[]? controls = null)
            : this(new PlaybackDisplayData(mode, 120, 120, notes, measures ?? [], controls ?? []), settings)
        {
        }

        internal SkinProbe(PlaybackDisplayData source, PlaybackChartViewerSettings? settings = null)
        {
            settings ??= Settings;
            placement = new PlaybackChartViewerPlacement(source.Mode, settings);
            Layout = new PlaybackChartViewerLanes(placement, settings);
            data = new PlaybackChartViewerData(source);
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
            float chartOriginX = 0, bool reprepare = false, double? chartWidth = null, PlaybackChartViewerSettings? prepareFirst = null)
        {
            double renderWidth = chartWidth ?? Width;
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
                    Width = (uint)Math.Ceiling(renderWidth * scale),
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
                var size = new Size(renderWidth, Height);
                using var renderer = new PlaybackChartRenderer(target);
                if (reprepare)
                {
                    var previousDpi = new DpiScale(1, 1);
                    var hidden = new Size(renderWidth, 0);
                    target.SetDpi(96, 96);
                    renderer.Prepare(data, settings, placement, "GREAT", "COOL!!", previousDpi, size);
                    target.BeginDraw();
                    renderer.Draw(new PlaybackClockFrame(TimeSpan.FromSeconds(.25)), size);
                    target.EndDraw().CheckError();
                    renderer.Prepare(data, settings, placement, "GREAT", "COOL!!", previousDpi, hidden);
                    target.BeginDraw();
                    renderer.Draw(new PlaybackClockFrame(TimeSpan.FromSeconds(.3)), hidden);
                    target.EndDraw().CheckError();
                    target.SetDpi(renderDpi, renderDpi);
                }
                if (prepareFirst is not null)
                {
                    renderer.Prepare(data, prepareFirst, placement, "GREAT", "COOL!!", dpi, size);
                }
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
            HashSet<uint> known = [0x000000, 0x0a0a0a, 0x1e1e1e, 0x595959, 0x404040, 0xff0000, .. drawnColors.Select(color => (uint)color)];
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
