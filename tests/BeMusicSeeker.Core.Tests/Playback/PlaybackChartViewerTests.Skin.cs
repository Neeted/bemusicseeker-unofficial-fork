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

    /// <summary>判定は通常LNの終点とCN・HCNの両端を数え、不可視や地雷を数えません。</summary>
    [TestMethod]
    public void JudgmentCountsPlayableNoteEnds()
    {
        PlaybackChartViewerSettings settings = CoordinateSettings with { ShowJudgmentText = true };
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
        data.Collect(TimeSpan.FromSeconds(1.5), 256, 1, settings, frame, layout);
        Assert.AreEqual(6L, frame.Judgments.Single().Combo);
    }

    private static void AssertCombosByGroup(PlaybackChartViewerFrame frame, params (int Group, long? Combo)[] expected)
    {
        CollectionAssert.AreEquivalent(expected, frame.Judgments.Select(judgment => (judgment.Group, judgment.Combo)).ToArray());
    }

    private static PlaybackDisplayNote Tap(int input, double time)
        => new(input, PlaybackNoteKind.Normal, Point(time), Point(time));

    private static PlaybackDisplayPoint Point(double time) => new(time * 2, TimeSpan.FromSeconds(time));
}
