using BeMusicSeeker.Models;
using Ribbit.BMS;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaybackChartViewerTests
{
    /// <summary>FLIP後の同時打鍵は画面の左を先に数え、同じレーンの同時打鍵も失いません。前後にシークすると各面の最後の打鍵時点の共通コンボを復元します。</summary>
    [TestMethod]
    public void JudgmentsRestoreSharedComboInArrangedOrder()
    {
        PlaybackChartViewerSettings settings = CoordinateSettings with { FlipDouble = true, Skin = CoordinateSettings.Skin with { ShowJudgmentText = true } };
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
            Left = new PlaybackChartViewerSideSettings { Arrangement = PlaybackChartViewerArrangement.Numeric }.WithSequence(keys, sequence),
            Skin = CoordinateSettings.Skin with { ShowJudgmentText = true },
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
        PlaybackChartViewerSettings settings = CoordinateSettings with { GameTravelMilliseconds = 2000, Skin = CoordinateSettings.Skin with { ShowJudgmentText = true } };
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
        data.Collect(position, 320, 1, CoordinateSettings with { GameTravelMilliseconds = 100, Skin = CoordinateSettings.Skin with { LiftDip = 80 } }, frame);
        Assert.IsTrue(frame.Marks.Any(mark => mark is { Lane: 2, Kind: PlaybackChartViewerMarkKind.Normal }));
        data.Collect(position, 320, 1, CoordinateSettings with { GameTravelMilliseconds = 60, Skin = CoordinateSettings.Skin with { LiftDip = 80 } }, frame);
        Assert.IsFalse(frame.Marks.Any(mark => mark is { Lane: 2, Kind: PlaybackChartViewerMarkKind.Normal }));
    }

    /// <summary>PMSで先頭の2鍵を入れ替えても、段とレーン幅、beat系の色は左からの表示位置に従います。</summary>
    [TestMethod]
    [DataRow(5, "21345")]
    [DataRow(9, "213456789")]
    public void PmsBeatLaneWidthsAndColorsFollowDisplayedPosition(int keys, string sequence)
    {
        PlaybackChartViewerSettings settings = CoordinateSettings with
        {
            Left = new PlaybackChartViewerSideSettings { Arrangement = PlaybackChartViewerArrangement.Numeric }.WithSequence(keys, sequence),
            Skin = CoordinateSettings.Skin with
            {
                KeyWidth = 23,
                BlackKeyWidth = 12,
                NoteSkin = PlaybackChartViewerNoteSkin.Simple,
            },
        };
        PlaybackChartViewerLanes layout = CreateLayout(keys == 5 ? PlaybackLaneMode.Popn5 : PlaybackLaneMode.Popn9, settings);
        PlaybackChartViewerLane odd = layout.Lanes[0];
        PlaybackChartViewerLane even = layout.Lanes[1];
        Assert.AreEqual((2, settings.Skin.KeyWidth, PlaybackChartViewerLanes.WhiteNote), (odd.Input, odd.Width, odd.Color));
        Assert.AreEqual((1, settings.Skin.BlackKeyWidth, PlaybackChartViewerLanes.BlueNote), (even.Input, even.Width, even.Color));
        Assert.IsFalse(odd.IsPmsUpper);
        Assert.IsTrue(even.IsPmsUpper);
    }

    /// <summary>拍拡大は全軸で小節頭を起点に半拍で減衰します。SCROLL・倍率・グローとは独立し、BPM変更とSTOPには追従し、表情だけが停止中も曲内時刻で進みます。</summary>
    [TestMethod]
    public void PopnAnimationUsesSongPositionAndMeasureBeatOnEveryAxis()
    {
        var anchor = new PlaybackDisplayPoint(1.25, TimeSpan.FromSeconds(0.625));
        var stop = new PlaybackDisplayPoint(1.5, TimeSpan.FromSeconds(0.875));
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Popn9, 120, 120,
            [Tap(1, 1.5)], [new(2, anchor)], [new(anchor, PlaybackDisplayControlKind.Bpm, 60),
                new(anchor, PlaybackDisplayControlKind.Scroll, 0), new(stop, PlaybackDisplayControlKind.Stop, 0.5)]));
        var frame = new PlaybackChartViewerFrame();
        foreach (PlaybackChartViewerMode mode in Enum.GetValues<PlaybackChartViewerMode>())
        {
            PlaybackChartViewerSettings settings = PlaybackViewerPreferences.Default.Resolve(PlaybackSkinMode.Keys9) with { Mode = mode };
            foreach (PlaybackChartViewerNoteSkin style in new[] { PlaybackChartViewerNoteSkin.Pop, PlaybackChartViewerNoteSkin.PmsBeatPulse })
            {
                settings = settings with { Skin = settings.Skin with { NoteSkin = style } };
                Check(625, 1, true);
                Check(750, 0.8535533905932737, true);
                Check(875, 0.5, false);
                Check(1200, 0.5, true);
                Check(1625, 0, false);
                Check(2124, 0, true);
                Check(2125, 1, true);
                Check(625, 1, true);
                Check(379, 0, false);
                Check(380, 0, true);
                Check(759, (1 + Math.Cos(Math.Tau * 0.134)) / 2, true);
                Check(760, (1 + Math.Cos(Math.Tau * 0.135)) / 2, false);

                void Check(int ms, double pulse, bool closed)
                {
                    var clock = new PlaybackClockFrame(TimeSpan.FromMilliseconds(ms), 5, new PlaybackRateTimeline(2));
                    data.Collect(clock, 321, 1, settings, frame);
                    Assert.AreEqual(pulse, frame.Pulse, 1e-8, $"{style}/{mode} {ms}ms");
                    Assert.AreEqual(style == PlaybackChartViewerNoteSkin.Pop && closed, frame.ClosedEyes);
                    Assert.IsNull(frame.GlowPhase);
                    if (mode == PlaybackChartViewerMode.Time && ms == 1200)
                    {
                        AssertPositions(frame, (1, 282.6));
                    }
                }
            }
        }
        var unknown = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Popn9, double.NaN, 120, [Tap(1, 1)], [], []));
        unknown.Collect(TimeSpan.FromSeconds(1), 321, 1,
            PlaybackViewerPreferences.Default.Resolve(PlaybackSkinMode.Keys9) with { Mode = PlaybackChartViewerMode.Time }, frame);
        Assert.AreEqual(0d, frame.Pulse);
        AssertPositions(frame, (1, 321));
    }

    /// <summary>5列PMSのPOPは中央の赤を軸に対称で、配置変更後も5列と2・1・2の判定群を保ちます。9列との取り違えや皿の追加を検出します。</summary>
    [TestMethod]
    public void PopFiveSharesSkinButKeepsFiveMirroredLanes()
    {
        PlaybackChartViewerSettings settings = PlaybackViewerPreferences.Default.Resolve(PlaybackSkinMode.Keys9) with
        {
            Left = new() { Arrangement = PlaybackChartViewerArrangement.Mirror },
        };
        PlaybackChartViewerLanes five = CreateLayout(PlaybackLaneMode.Popn5, settings);
        PlaybackChartViewerLanes nine = CreateLayout(PlaybackLaneMode.Popn9, settings);
        Assert.AreEqual(310d, nine.Width);
        CollectionAssert.AreEqual(new[] { 5, 4, 3, 2, 1 }, five.Lanes.Select(lane => lane.Input).ToArray());
        CollectionAssert.AreEqual(new[] { 0x20d34f, 0x27abf8, 0xff3544, 0x27abf8, 0x20d34f }, five.Lanes.Select(lane => lane.Color).ToArray());
        CollectionAssert.AreEqual(nine.Lanes.Skip(2).Take(5).Select(lane => lane.Color).ToArray(), five.Lanes.Select(lane => lane.Color).ToArray());
        CollectionAssert.AreEqual(new[] { 0, 0, 1, 2, 2 }, five.Lanes.Select(lane =>
            five.TryGetJudgmentLane(lane.Input, out PlaybackChartViewerJudgmentLane target) ? target.Group : -1).ToArray());
    }

    /// <summary>通常LN、CN、HCNの離鍵だけを幅の減衰へ渡します。再押下を古い終端で上書きせず、保持・ボム・判定の寿命は延ばしません。</summary>
    [TestMethod]
    public void PmsReleaseIsSeparateFromHitAndNewerPress()
    {
        PlaybackChartViewerSettings settings = PlaybackViewerPreferences.Default.Resolve(PlaybackSkinMode.Keys9);
        settings = settings with { Skin = settings.Skin with { ShowLongKeyBeam = true } };
        PlaybackChartViewerLanes layout = CreateLayout(PlaybackLaneMode.Popn9, settings);
        var frame = new PlaybackChartViewerFrame();
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Popn9, 120, 120,
            [new(1, PlaybackNoteKind.Long, Point(0), Point(1)), new(2, PlaybackNoteKind.Charge, Point(0), Point(1)),
             new(3, PlaybackNoteKind.HellCharge, Point(0), Point(1)), Tap(2, 1.02), Tap(3, 1)], [], []));
        data.Collect(TimeSpan.FromSeconds(0.8), 321, 1, settings, frame, layout);
        Assert.HasCount(3, frame.HeldLongs);
        Assert.IsTrue(frame.Effects.All(effect => effect.IsHeld && double.IsFinite(effect.HeldBombAge)));
        data.Collect(TimeSpan.FromMilliseconds(1025), 321, 1, settings, frame, layout);
        Assert.IsEmpty(frame.HeldLongs);
        Assert.HasCount(3, frame.Effects);
        foreach (PlaybackChartViewerEffectAt effect in frame.Effects)
        {
            Assert.IsFalse(effect.IsHeld);
            Assert.IsTrue(double.IsPositiveInfinity(effect.HeldBombAge));
            Assert.AreEqual(effect.Lane != 1, double.IsFinite(effect.PressAge));
            Assert.AreEqual(effect.Lane == 1, double.IsFinite(effect.ReleaseAge));
            Assert.AreEqual(effect.Lane == 2 ? 0.005 : 0.025, effect.HitAge, 1e-8);
        }
        settings = settings with { Skin = settings.Skin with { ShowHitExplosion = false } };
        data.Collect(new PlaybackClockFrame(TimeSpan.FromMilliseconds(1050), 9, new PlaybackRateTimeline(2)), 321, 1, settings, frame, layout);
        Assert.AreEqual(0.025, frame.Effects.Single(effect => effect.Lane == 1).ReleaseAge, 1e-8);
        data.Collect(TimeSpan.FromMilliseconds(1050), 321, 1, settings, frame, layout);
        Assert.IsFalse(frame.Effects.Any(effect => effect.Lane == 1));
        data.Collect(TimeSpan.FromMilliseconds(1340), 321, 1, settings, frame, layout);
        Assert.AreEqual(7L, frame.Judgments.Single().Combo);
        data.Collect(TimeSpan.FromMilliseconds(1341), 321, 1, settings, frame, layout);
        Assert.IsEmpty(frame.Judgments);
    }

    /// <summary>5列でもLN・CN・HCNと保持できない始端は二つのスイッチに従い、ボム・保持強調・通常打鍵は独立します。</summary>
    [TestMethod]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void PmsLongBeamRequiresBothSwitches(bool beam, bool longBeam)
    {
        PlaybackChartViewerSettings settings = PlaybackViewerPreferences.Default.Resolve(PlaybackSkinMode.Keys9);
        settings = settings with { Skin = settings.Skin with { ShowKeyBeam = beam, ShowLongKeyBeam = longBeam } };
        PlaybackChartViewerLanes layout = CreateLayout(PlaybackLaneMode.Popn5, settings);
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Popn5, 120, 120,
            [new(1, PlaybackNoteKind.Long, Point(0), Point(1)), new(2, PlaybackNoteKind.Charge, Point(0), Point(1)),
             new(3, PlaybackNoteKind.HellCharge, Point(0), Point(1)), new(4, PlaybackNoteKind.Charge, Point(0), Point(0)), Tap(5, 0)], [], []));
        var frame = new PlaybackChartViewerFrame();
        foreach (int ms in new[] { 0, 25, 800, 1000, 1025, 1050 })
        {
            data.Collect(TimeSpan.FromMilliseconds(ms), 321, 1, settings, frame, layout);
            Assert.HasCount(ms < 1000 ? 3 : 0, frame.HeldLongs);
            foreach (int lane in new[] { 1, 2, 3 })
            {
                PlaybackChartViewerEffectAt effect = frame.Effects.Single(e => e.Lane == lane);
                Assert.AreEqual(ms < 1000, double.IsFinite(effect.HeldBombAge));
                Assert.AreEqual(ms >= 1000, double.IsFinite(effect.HitAge));
                Assert.AreEqual(beam && longBeam && ms < 1050, effect.PmsBeamWidth > 0);
                if (effect.IsHeld) { Assert.AreEqual(1d, effect.PmsBeamWidth); }
            }
            if (ms <= 25)
            {
                Assert.AreEqual(beam && longBeam, frame.Effects.Single(e => e.Lane == 4).PmsBeamWidth > 0);
                Assert.AreEqual(beam, frame.Effects.Single(e => e.Lane == 5).PmsBeamWidth > 0);
            }
        }
    }

    private static void AssertCombosByGroup(PlaybackChartViewerFrame frame, params (int Group, long? Combo)[] expected)
    {
        CollectionAssert.AreEquivalent(expected, frame.Judgments.Select(judgment => (judgment.Group, judgment.Combo)).ToArray());
    }

    private static PlaybackDisplayNote Tap(int input, double time)
        => new(input, PlaybackNoteKind.Normal, Point(time), Point(time));

    private static PlaybackDisplayPoint Point(double time) => new(time * 2, TimeSpan.FromSeconds(time));
}
