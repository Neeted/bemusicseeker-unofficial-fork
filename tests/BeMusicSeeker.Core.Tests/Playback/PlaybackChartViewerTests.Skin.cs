using BeMusicSeeker.Models;
using Ribbit.BMS;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaybackChartViewerTests
{
    /// <summary>beat DPの設定値は両面の境界の間に取り、0で境界が接します。48鍵は同じ設定でも白線を共有します。</summary>
    [TestMethod]
    [DataRow(10, 155d)]
    [DataRow(14, 198d)]
    [DataRow(48, 380d)]
    public void DoubleFieldsKeepTheirOwnWidths(int keys, double sideWidth)
    {
        PlaybackLaneMode mode = keys switch
        {
            10 => PlaybackLaneMode.Beat10,
            14 => PlaybackLaneMode.Beat14,
            _ => PlaybackLaneMode.Keyboard48,
        };
        bool beat = keys != 48;
        foreach (double gap in new[] { 0d, 42d, 256d })
        {
            PlaybackChartViewerLanes layout = CreateLayout(mode, PlaybackChartViewerSettings.Default with { BeatDoubleGap = gap });
            double expectedGap = beat ? gap : 0;
            Assert.AreEqual(2 * sideWidth + expectedGap, layout.Width);
            Assert.AreEqual(new PlaybackChartViewerLaneSpan(0, sideWidth), layout.PlayFields[0]);
            Assert.AreEqual(new PlaybackChartViewerLaneSpan(sideWidth + expectedGap, sideWidth), layout.PlayFields[1]);
            if (beat)
            {
                Assert.IsTrue(layout.Bands.Any(band => band == new PlaybackChartViewerLaneBand(sideWidth - 2, 2, 0x404040)));
                Assert.IsTrue(layout.Bands.Any(band => band == new PlaybackChartViewerLaneBand(sideWidth + gap, 2, 0x404040)));
                Assert.IsFalse(layout.Bands.Any(band => band.X >= sideWidth && band.X < sideWidth + gap));
            }
            else
            {
                Assert.AreEqual(new PlaybackChartViewerLaneBand(379, 2, 0xffffff),
                    layout.Bands.Single(band => band.Color == 0xffffff));
                Assert.IsTrue(layout.TryGetJudgmentLane(25, out PlaybackChartViewerJudgmentLane up));
                Assert.IsTrue(layout.TryGetJudgmentLane(26, out PlaybackChartViewerJudgmentLane down));
                Assert.AreEqual(up.Group, down.Group);
                Assert.AreEqual(up.Order + 1, down.Order);
            }
        }

        PlaybackChartViewerLanes withoutBorders = CreateLayout(mode,
            PlaybackChartViewerSettings.Default with { LaneLineThickness = 0, BeatDoubleGap = 256 });
        Assert.AreEqual(beat ? mode == PlaybackLaneMode.Beat10 ? 538d : 616d : 698d, withoutBorders.Width);
        Assert.IsFalse(withoutBorders.Bands.Any(band => band.Color == 0xffffff));
    }

    /// <summary>FLIP後の同時打鍵は画面の左を先に数え、同じレーンの同時打鍵も失いません。各面は最後の打鍵時点の共通コンボを保持します。</summary>
    [TestMethod]
    public void JudgmentsRestoreSharedComboInArrangedOrder()
    {
        PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default with { ShowJudgmentText = true, FlipDouble = true };
        PlaybackChartViewerLanes layout = CreateLayout(PlaybackLaneMode.Beat14, settings);
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat14, 120, 120,
            [Tap(2, 0.1), Tap(1, 1), Tap(9, 1), Tap(9, 1), Tap(9, 1.25)], [], []));
        var frame = new PlaybackChartViewerFrame();

        Collect(1.5);
        Assert.AreEqual(new PlaybackChartViewerJudgmentAt(0, 0.25, 5), frame.Judgments.Single());
        Collect(1.49);
        Assert.AreEqual(new PlaybackChartViewerJudgmentAt(1, 0.49, 4), frame.Judgments[1]);
        Collect(1);
        CollectionAssert.AreEqual(
            new PlaybackChartViewerJudgmentAt[] { new(0, 0, 3), new(1, 0, 4) }, frame.Judgments);
        Collect(0.1);
        Assert.AreEqual(new PlaybackChartViewerJudgmentAt(1, 0, 1), frame.Judgments.Single());
        Collect(1);
        Assert.AreEqual(4L, frame.Judgments[1].Combo);
        Collect(1.75);
        Assert.IsEmpty(frame.Judgments);

        void Collect(double seconds) => data.Collect(TimeSpan.FromSeconds(seconds), 321, 1, settings, frame, layout);
    }

    /// <summary>PMSは配置先で三つの群に分け、最後に打鍵した群だけに共通数字を表示します。同時なら画面右側が最後です。</summary>
    [TestMethod]
    [DataRow(5, "54321", 5, 3, 1)]
    [DataRow(9, "987654321", 9, 5, 1)]
    public void PopnJudgmentsGroupByDestinationAndShowOneCombo(int keys, string sequence, int left, int middle, int right)
    {
        PlaybackLaneMode mode = keys == 5 ? PlaybackLaneMode.Popn5 : PlaybackLaneMode.Popn9;
        PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default with
        {
            ShowJudgmentText = true,
            Left = new PlaybackChartViewerSideSettings { Arrangement = PlaybackChartViewerArrangement.Numeric }.WithSequence(keys, sequence),
        };
        PlaybackChartViewerLanes layout = CreateLayout(mode, settings);
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(mode, 120, 120,
            [Tap(right, 1), Tap(middle, 1), Tap(left, 0.9), Tap(left, 1.2)], [], []));
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.FromSeconds(1), 321, 1, settings, frame, layout);
        CollectionAssert.AreEqual(new PlaybackChartViewerJudgmentAt[] { new(0, 0.1, null), new(1, 0, null), new(2, 0, 3) },
            frame.Judgments);
        data.Collect(TimeSpan.FromSeconds(1.2), 321, 1, settings, frame, layout);
        CollectionAssert.AreEqual(new PlaybackChartViewerJudgmentAt[] { new(0, 0, 4), new(1, 0.2, null), new(2, 0.2, null) },
            frame.Judgments);
    }

    /// <summary>判定とボムは通常LNの終点、CNとHCNの配送された両端を数え、不可視や地雷を数えません。</summary>
    [TestMethod]
    public void JudgmentCountsOnlyPlayableDispatchedPoints()
    {
        PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default with { ShowJudgmentText = true };
        PlaybackChartViewerLanes layout = CreateLayout(PlaybackLaneMode.Beat7, settings);
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat7, 120, 120,
            [Tap(1, 0.1), new(1, PlaybackNoteKind.Long, Point(0.5), Point(1.5)),
             new(2, PlaybackNoteKind.Charge, Point(0.5), Point(1.5)),
             new(3, PlaybackNoteKind.HellCharge, Point(0.5), Point(1.5)),
             new(4, PlaybackNoteKind.Mine, Point(0.5), Point(0.5)),
             new(5, PlaybackNoteKind.Invisible, Point(0.5), Point(0.5))], [], []));
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.FromSeconds(0.5), 321, 1, settings, frame, layout);
        Assert.AreEqual(3L, frame.Judgments.Single().Combo);
        data.Collect(TimeSpan.FromSeconds(1), 321, 1, settings, frame, layout);
        Assert.IsEmpty(frame.Judgments);
        data.Collect(TimeSpan.FromSeconds(1.5), 321, 1, settings, frame, layout);
        Assert.AreEqual(6L, frame.Judgments.Single().Combo);

        var lr2 = new PlaybackChartViewerData(Load("""
            #BPM 120
            #BPM01 -120
            #LNMODE 2
            #00008:00010000
            #00011:00000000000100000000000000000000
            #00052:01000000000100000000000000000000
            #00053:00000000000100000100000000000000
            """, ".bms", useLr2: true).CreateDisplayData());
        lr2.Collect(TimeSpan.FromSeconds(0.375), 321, 1, settings, frame, layout);
        Assert.AreEqual(new PlaybackChartViewerJudgmentAt(0, 0.375, 1), frame.Judgments.Single());
        lr2.Collect(TimeSpan.FromSeconds(0.5), 321, 1, settings, frame, layout);
        Assert.IsEmpty(frame.Judgments);
    }

    /// <summary>グローはノーツがなくても小節頭と拍に同期し、停止・SCROLL逆走・LR2逆走・前後シークで元譜面の拍を読みます。演奏軸以外では全演出を消します。</summary>
    [TestMethod]
    public void GlowUsesMeasureRelativeSongBeatAndOnlyGameAxis()
    {
        PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default with { ShowHitGlow = true, ShowJudgmentText = true };
        PlaybackChartViewerLanes layout = CreateLayout(PlaybackLaneMode.Beat7, settings);
        var withoutMeasures = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat7, 120, 120,
            [], [], [new PlaybackDisplayControl(Point(0), PlaybackDisplayControlKind.Scroll, 0)]));
        var withMeasures = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat7, 120, 120,
            [Tap(1, 2.125)], [new PlaybackMeasureLine(1, Point(1.125))],
            [new PlaybackDisplayControl(Point(0), PlaybackDisplayControlKind.Scroll, -1),
             new PlaybackDisplayControl(Point(1.25), PlaybackDisplayControlKind.Stop, 0.5)]));
        var lr2 = new PlaybackChartViewerData(Load("""
            #BPM 120
            #BPM01 -120
            #00008:00010000
            """, ".bms", useLr2: true).CreateDisplayData());
        var frame = new PlaybackChartViewerFrame();
        AssertPhase(withoutMeasures, 0.625, 0.25);
        AssertPhase(withMeasures, 1.0625, 0.125);
        AssertPhase(withMeasures, 1.125, 0);
        AssertPhase(withMeasures, 1.375, 0.25);
        AssertPhase(withMeasures, 1.625, 0.25);
        AssertPhase(withMeasures, 2.125, 0);
        AssertPhase(withMeasures, 1.125, 0);
        AssertPhase(lr2, 0.375, 0.75);
        AssertPhase(lr2, 0.625, 0.75);
        AssertPhase(lr2, 0.5, 0);
        foreach (PlaybackChartViewerMode mode in new[] { PlaybackChartViewerMode.Beat, PlaybackChartViewerMode.Time })
        {
            withMeasures.Collect(TimeSpan.FromSeconds(2.125), 321, 1, settings with { Mode = mode }, frame, layout);
            Assert.IsNull(frame.GlowPhase);
            Assert.IsEmpty(frame.Effects);
            Assert.IsEmpty(frame.Judgments);
        }

        withMeasures.Collect(TimeSpan.FromSeconds(2.125), 0, 1, settings, frame, layout);
        Assert.IsNull(frame.GlowPhase);
        Assert.IsEmpty(frame.Judgments);

        void AssertPhase(PlaybackChartViewerData data, double seconds, double phase)
        {
            data.Collect(TimeSpan.FromSeconds(seconds), 321, 1, settings, frame, layout);
            Assert.IsNotNull(frame.GlowPhase);
            Assert.AreEqual(phase, frame.GlowPhase.Value, 1e-8);
        }
    }

    private static PlaybackDisplayNote Tap(int input, double time)
        => new(input, PlaybackNoteKind.Normal, Point(time), Point(time));

    private static PlaybackDisplayPoint Point(double time) => new(time * 2, TimeSpan.FromSeconds(time));
}
