using BeMusicSeeker.Models;
using Ribbit.BMS;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaybackChartViewerTests
{
    /// <summary>FLIP後の同時打鍵は画面の左を先に数え、同じレーンの同時打鍵も失いません。前後にシークすると各面の最後の打鍵時点の共通コンボを復元します。</summary>
    [TestMethod]
    public void JudgmentsRestoreSharedComboInArrangedOrder()
    {
        PlaybackChartViewerSettings settings = CoordinateSettings with { ShowJudgmentText = true, FlipDouble = true };
        PlaybackChartViewerLanes layout = CreateLayout(PlaybackLaneMode.Beat14, settings);
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat14, 120, 120,
            [Tap(2, 0.1), Tap(1, 1), Tap(9, 1), Tap(9, 1), Tap(9, 1.25)], [], []));
        var frame = new PlaybackChartViewerFrame();

        AssertCombosAt(1.25, (0, 5), (1, 4));
        AssertCombosAt(0.1, (1, 1));
        AssertCombosAt(1, (0, 3), (1, 4));

        void AssertCombosAt(double seconds, params (int Group, long? Combo)[] expected)
        {
            data.Collect(TimeSpan.FromSeconds(seconds), 256, 1, settings, frame, layout);
            AssertCombosByGroup(frame, expected);
        }
    }

    /// <summary>PMSは配置先で三つの群に分け、最後に打鍵した群だけに共通数字を表示します。同時なら画面右側が最後です。</summary>
    [TestMethod]
    [DataRow(5, "54321", 5, 3, 1)]
    [DataRow(9, "987654321", 9, 5, 1)]
    public void PopnJudgmentsGroupByDestinationAndShowOneCombo(int keys, string sequence, int left, int middle, int right)
    {
        PlaybackLaneMode mode = keys == 5 ? PlaybackLaneMode.Popn5 : PlaybackLaneMode.Popn9;
        PlaybackChartViewerSettings settings = CoordinateSettings with
        {
            ShowJudgmentText = true,
            Left = new PlaybackChartViewerSideSettings { Arrangement = PlaybackChartViewerArrangement.Numeric }.WithSequence(keys, sequence),
        };
        PlaybackChartViewerLanes layout = CreateLayout(mode, settings);
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(mode, 120, 120,
            [Tap(right, 1), Tap(middle, 1), Tap(left, 0.9), Tap(left, 1.2)], [], []));
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.FromSeconds(1), 256, 1, settings, frame, layout);
        AssertCombosByGroup(frame, (0, null), (1, null), (2, 3));
        data.Collect(TimeSpan.FromSeconds(1.2), 256, 1, settings, frame, layout);
        AssertCombosByGroup(frame, (0, 4), (1, null), (2, null));
    }

    /// <summary>通常LNは終端の判定だけを残し、CN・HCNは始端と同種の頭を終端にも表示します。三種の胴を表示し、不可視や地雷はコンボに数えません。</summary>
    [TestMethod]
    public void JudgmentCountsPlayableNoteEnds()
    {
        PlaybackChartViewerSettings settings = CoordinateSettings with { ShowJudgmentText = true, GameTravelMilliseconds = 2000 };
        PlaybackChartViewerLanes layout = CreateLayout(PlaybackLaneMode.Beat7, settings);
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat7, 120, 120,
            [Tap(1, 0.1), new(1, PlaybackNoteKind.Long, Point(0.5), Point(1.5)),
             new(2, PlaybackNoteKind.Charge, Point(0.5), Point(1.5)),
             new(3, PlaybackNoteKind.HellCharge, Point(0.5), Point(1.5)),
             new(4, PlaybackNoteKind.Mine, Point(0.5), Point(0.5)),
             new(5, PlaybackNoteKind.Invisible, Point(0.5), Point(0.5))], [], []));
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.FromSeconds(0.5), 256, 1, settings, frame, layout);
        Assert.AreEqual(3L, frame.Judgments.Single().Combo);
        CollectionAssert.AreEquivalent(new[]
        {
            (1, PlaybackChartViewerMarkKind.Long, 0.5),
            (2, PlaybackChartViewerMarkKind.Charge, 0.5), (2, PlaybackChartViewerMarkKind.Charge, 1.5),
            (3, PlaybackChartViewerMarkKind.HellCharge, 0.5), (3, PlaybackChartViewerMarkKind.HellCharge, 1.5),
        }, frame.Marks.Where(mark => mark.Lane is >= 1 and <= 3)
            .Select(mark => (mark.Lane, mark.Kind, mark.Key.Time.TotalSeconds)).ToArray());
        CollectionAssert.AreEquivalent(new[] { 1, 2, 3 }, frame.Bodies.Select(body => body.Lane).ToArray());
        data.Collect(TimeSpan.FromSeconds(1.5), 256, 1, settings, frame, layout);
        Assert.AreEqual(6L, frame.Judgments.Single().Combo);
    }

    /// <summary>LR2の負STOPで画面外の通常LN終端が先に来る場合、その終端で探索を打ち切り、後に来る画面内の頭を除きます。</summary>
    [TestMethod]
    public void HiddenNormalLongEndStillStopsGameCollection()
    {
        // 950msにある通常頭より上へ出る通常LN終端は、特殊STOPにより925msに先行します。
        string prefix = new('0', 76);
        var data = new PlaybackChartViewerData(Load($"""
            #BPM 25
            #STOP01 -1
            #WAV01 note.wav
            #00002:0.125
            #00009:{prefix}01{new string('0', 18)}
            #00051:{prefix}0101{new string('0', 16)}
            #00012:{prefix}01{new string('0', 18)}
            """, ".bms", useLr2: true).CreateDisplayData());
        var frame = new PlaybackChartViewerFrame();
        var position = TimeSpan.FromMilliseconds(900);
        data.Collect(position, 320, 1, CoordinateSettings with { GameTravelMilliseconds = 100 }, frame);
        Assert.IsTrue(frame.Marks.Any(mark => mark is { Lane: 2, Kind: PlaybackChartViewerMarkKind.Normal }));
        data.Collect(position, 320, 1, CoordinateSettings with { GameTravelMilliseconds = 60 }, frame);
        Assert.IsFalse(frame.Marks.Any(mark => mark is { Lane: 2, Kind: PlaybackChartViewerMarkKind.Normal }));
    }

    /// <summary>PMSで先頭の2鍵を入れ替えても、利用者指定の白鍵幅・黒鍵幅とbeat系の色は左からの表示位置に従います。</summary>
    [TestMethod]
    [DataRow(5, "21345")]
    [DataRow(9, "213456789")]
    public void PmsBeatLaneWidthsAndColorsFollowDisplayedPosition(int keys, string sequence)
    {
        PlaybackChartViewerSettings settings = CoordinateSettings with
        {
            KeyWidth = 23,
            BlackKeyWidth = 12,
            PmsNoteSkin = PlaybackChartViewerPmsNoteSkin.BeatSimple,
            Left = new PlaybackChartViewerSideSettings { Arrangement = PlaybackChartViewerArrangement.Numeric }.WithSequence(keys, sequence),
        };
        PlaybackChartViewerLanes layout = CreateLayout(keys == 5 ? PlaybackLaneMode.Popn5 : PlaybackLaneMode.Popn9, settings);
        PlaybackChartViewerLane odd = layout.Lanes[0];
        PlaybackChartViewerLane even = layout.Lanes[1];
        Assert.AreEqual((2, settings.KeyWidth, PlaybackChartViewerLanes.WhiteNote), (odd.Input, odd.Width, odd.Color));
        Assert.AreEqual((1, settings.BlackKeyWidth, PlaybackChartViewerLanes.BlueNote), (even.Input, even.Width, even.Color));
    }

    private static void AssertCombosByGroup(PlaybackChartViewerFrame frame, params (int Group, long? Combo)[] expected)
    {
        CollectionAssert.AreEquivalent(expected, frame.Judgments.Select(judgment => (judgment.Group, judgment.Combo)).ToArray());
    }

    private static PlaybackDisplayNote Tap(int input, double time)
        => new(input, PlaybackNoteKind.Normal, Point(time), Point(time));

    private static PlaybackDisplayPoint Point(double time) => new(time * 2, TimeSpan.FromSeconds(time));
}
