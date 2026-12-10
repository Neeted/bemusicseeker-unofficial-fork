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

    /// <summary>全軸で二重線の設定を通常LN・CN・HCNの終端だけに適用し、始端と通常ノーツを保ちます。</summary>
    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public void ViewerLongEndSettingAppliesOnlyToLongEndsOnAllAxes(int axis)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            const double start = 0.05;
            const double end = 0.25;
            var chart = new SkinProbe(PlaybackLaneMode.Beat7,
                [new(1, PlaybackNoteKind.Long, SkinPoint(start), SkinPoint(end)),
                 new(2, PlaybackNoteKind.Charge, SkinPoint(start), SkinPoint(end)),
                 new(3, PlaybackNoteKind.HellCharge, SkinPoint(start), SkinPoint(end)),
                 SkinTap(4, end)]);
            PlaybackChartViewerSettings settings = SkinProbe.Settings with { Mode = (PlaybackChartViewerMode)axis };
            SkinPixels off = chart.Render(0, settings);
            SkinPixels on = chart.Render(0, settings with { ShowDoubleLongEnds = true });
            int thickness = (int)settings.NoteThickness;
            var starts = new Int32Rect(chart.Left, Y(start) - thickness, (int)chart.Layout.Width, thickness);
            Assert.IsFalse(on.DiffersFrom(off, starts), "終端設定で始端は変わりません。");
            for (int input = 1; input <= 3; input++)
            {
                Assert.IsTrue(on.DiffersFrom(off, AroundEnd(input)), $"レーン{input}のLN終端に設定を反映します。");
            }

            Assert.IsFalse(on.DiffersFrom(off, AroundEnd(4)), "終端と同じ時刻にある通常ノーツは変わりません。");
            Assert.IsFalse(chart.Render(0, settings).DiffersFrom(off, chart.Frame), "オフへ戻すと元の表示に戻ります。");

            Int32Rect AroundEnd(int input)
            {
                PlaybackChartViewerLane lane = chart.Layout.Lanes.Single(candidate => candidate.Input == input);
                return new Int32Rect(chart.Left + (int)lane.X, Y(end) - 2 * thickness, (int)lane.Width, 3 * thickness);
            }

            int Y(double seconds) => (int)Math.Round(SkinProbe.Judge - seconds * (settings.Mode switch
            {
                PlaybackChartViewerMode.Game => SkinProbe.Judge * 1000 / settings.GameTravelMilliseconds,
                PlaybackChartViewerMode.Time => settings.TimePixelsPerSecond,
                _ => 2 * settings.BeatPixelsPerBeat,
            }));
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

    /// <summary>桁数が変わっても判定の見える範囲を面の中央に揃え、面を狭めても同じ幅で外側へ表示します。</summary>
    [TestMethod]
    public void ViewerCentersVisibleJudgmentAcrossNarrowLanes()
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            var chart = new SkinProbe(PlaybackLaneMode.Beat7, [SkinTap(4, 1), .. Enumerable.Repeat(SkinTap(4, 2), 9)]);
            PlaybackChartViewerSettings settings = SkinProbe.Settings with
            {
                ShowJudgmentText = true,
                JudgmentSkin = PlaybackChartViewerJudgmentSkin.TricolorStatic,
            };
            PlaybackChartViewerSettings narrow = settings with { KeyWidth = 5, BlackKeyWidth = 5, ScratchWidth = 5 };
            foreach (double position in new[] { 1.04, 2.04 })
            {
                (int Left, int Right) normalBounds = VisibleColumns(settings);
                (int Left, int Right) narrowBounds = VisibleColumns(narrow);
                Assert.AreEqual(normalBounds, narrowBounds, "プレイ面の幅を変えても同じ判定を同じ幅で表示します。");
                Assert.AreEqual(chart.Width / 2d, (normalBounds.Left + normalBounds.Right) / 2d, 1,
                    "判定文字と現在のコンボを合わせた可視範囲が中央に揃います。");

                (int Left, int Right) VisibleColumns(PlaybackChartViewerSettings active)
                {
                    SkinPixels visible = chart.Render(position, active);
                    SkinPixels hidden = chart.Render(position, active with { ShowJudgmentText = false });
                    int[] columns = Enumerable.Range(0, chart.Width)
                        .Where(x => visible.DiffersFrom(hidden, new Int32Rect(x, 0, 1, SkinProbe.Height))).ToArray();
                    Assert.IsNotEmpty(columns);
                    return (columns[0], columns[^1] + 1);
                }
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

        internal SkinProbe(PlaybackLaneMode mode, PlaybackDisplayNote[] notes)
        {
            placement = new PlaybackChartViewerPlacement(mode, Settings);
            Layout = new PlaybackChartViewerLanes(placement, Settings);
            data = new PlaybackChartViewerData(new PlaybackDisplayData(mode, 120, 120, notes, [], []));
            surface.RenderFailed += ex => renderFailure = ex;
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
