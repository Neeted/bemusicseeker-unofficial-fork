#nullable enable
using System.Globalization;
using BeMusicSeeker.Models;
using Ribbit.BMS;
using Style = BeMusicSeeker.Models.PlaybackChartViewerDrawStyle;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaybackChartViewerTests
{
    // 判定線256 DIP、BPM120、通過2秒なので倍率1のとき64 DIP/拍です。
    private static readonly PlaybackChartViewerSettings DrawSettings = PlaybackChartViewerSettings.Default with
    {
        GameTravelMilliseconds = 2000,
        Skin = PlaybackViewerSkin.Default with { LaneLineThickness = 0, LiftDip = 128, NoteThickness = 1 },
    };

    private static PlaybackChartViewerFrame Project(PlaybackChartViewerData data, Style style, double seconds = 0,
        int cover = 0, PlaybackChartViewerFrame? frame = null)
    {
        frame ??= new PlaybackChartViewerFrame();
        PlaybackChartViewerSettings settings = DrawSettings with
        {
            DrawStyle = style,
            Skin = DrawSettings.Skin with { CoverPermille = cover },
        };
        data.Collect(TimeSpan.FromSeconds(seconds), 384, 1, settings, frame, CreateLayout(data.LaneMode, settings));
        return frame;
    }

    /// <summary>拍1の山が上端ちょうどなら通し、1 DIP上なら標準は全体、OpenLR2風は頭が出たレーンだけを打ち切ります。LN尾の独立積算とBMZの再入も照合します。</summary>
    [TestMethod]
    [DataRow("4", 64d)]
    [DataRow("4.015625", 63d)]
    public void BmsDrawStylesSeparateGlobalLaneAndNoCutoff(string rate, double secondY)
    {
        var data = new PlaybackChartViewerData(Load($"""
            #BPM 120
            #SCROLL01 {rate}
            #SCROLL02 -1
            #000SC:01020000
            #00011:00010100
            #00012:0001
            #00013:0001
            #00053:01010000
            #00054:01000001
            #00111:01
            """, ".bms").CreateDisplayData());
        Assert.IsTrue(data.SupportsDrawStyle);
        foreach (Style style in Enum.GetValues<Style>())
        {
            PlaybackChartViewerFrame frame = Project(data, style);
            int[] lanes = secondY == 64 || style == Style.Bmz ? [1, 2, 3] : style == Style.OpenLr2 ? [2, 3] : [];
            PlaybackChartViewerMarkAt[] notes = [.. frame.Marks.Where(mark => mark.Lane > 0 && mark.Key.Beat == 2)];
            CollectionAssert.AreEquivalent(lanes, notes.Select(mark => mark.Lane).ToArray(), style.ToString());
            Assert.IsTrue(notes.All(mark => mark.Y == secondY));
            Assert.AreEqual(new PlaybackChartViewerBody(4, secondY + 64, 256), frame.Bodies.Single(body => body.Lane == 4));
            Assert.AreEqual(lanes.Length != 0, frame.Marks.Any(mark =>
                mark.Kind == PlaybackChartViewerMarkKind.Measure && mark.Key.Beat == 4 && mark.Y == secondY + 128));
        }
    }

    /// <summary>判定線下へ戻る未来の頭は標準でそのまま、OpenLR2風で判定線、BMZ風で除外です。下側への逸脱では後続を切りません。</summary>
    [TestMethod]
    public void BmsDrawStylesTreatHeadsBelowJudgeIndependently()
    {
        var data = new PlaybackChartViewerData(Load("""
            #BPM 120
            #SCROLL01 -3
            #SCROLL02 4
            #000SC:01020000
            #00011:0000000100000000
            #00012:0001
            """, ".bms").CreateDisplayData());
        AssertPositions(Project(data, Style.Standard), (1, 320), (2, 192));
        AssertPositions(Project(data, Style.OpenLr2), (1, 256), (2, 192));
        PlaybackChartViewerFrame bmz = Project(data, Style.Bmz);
        Assert.IsFalse(bmz.Marks.Any(mark => mark.Lane == 1));
        AssertPositions(bmz, (2, 192));
    }

    private const string SpeedDuringStop = """
        #BPM 120
        #STOP01 48
        #SPEED01 1
        #SPEED02 3
        #SPEED03 0
        #SPEED04 -3
        #00009:0001
        #000SP:00010002
        #001SP:03040200
        #00011:00000001
        #00052:01000001
        #00211:01
        """;

    /// <summary>同値SPを支点にし、STOP中も時刻で補間します。負・0・最終値の保持、正値だけのBMZ風、SP無視のOpenLR2風を同じ譜面と時計で比較します。</summary>
    [TestMethod]
    public void SpeedInterpolatesAcrossTheStopWithoutChangingBeat()
    {
        var data = new PlaybackChartViewerData(Load(SpeedDuringStop, ".bms").CreateDisplayData());
        foreach ((double t, double expected) in new[] { (0d, 1d), (0.5, 1), (1.25, 2), (2, 3), (2.5, 0), (2.75, -1.5), (3, -3), (3.5, 3), (4, 3) })
        {
            PlaybackChartViewerFrame standard = Project(data, Style.Standard, t);
            Assert.AreEqual(expected * 64, standard.Projection.Scale, 1e-8, $"t={t}");
            Assert.AreEqual(64, Project(data, Style.OpenLr2, t).Projection.Scale);
            Assert.AreEqual((t >= 2 ? 3 : expected) * 64, Project(data, Style.Bmz, t).Projection.Scale, 1e-8);
            Assert.AreEqual(standard.Projection.Beat, Project(data, Style.OpenLr2, t).Projection.Beat);
            if (t == 2.5)
            {
                Assert.IsTrue(standard.Projection.IsValid);
                AssertPositions(standard, (1, 256));
                Assert.IsTrue(standard.Marks.All(mark => mark.Y == 256));
            }
        }
        AssertPositions(Project(data, Style.Standard, 1.25), (1, 128), (2, 256));
        AssertPositions(Project(data, Style.Standard, 1.5), (1, 256 - 64 * (7d / 3)), (2, 256));
        Assert.IsFalse(Project(data, Style.Standard, 0).Marks.Any(mark => mark.Kind is PlaybackChartViewerMarkKind.Scroll or PlaybackChartViewerMarkKind.Bpm));
    }

    /// <summary>同じtickの別拍は直前には最初のSPへ補間し、到達時から最後を使います。末尾のSPが曲長を延ばさず補間先になることも確認します。</summary>
    [TestMethod]
    public void SpeedPreservesBothSidesOfSimultaneousAndTrailingAnchors()
    {
        var source = new PlaybackDisplayData(PlaybackLaneMode.Beat7, 120, 120, [], [], [])
        {
            IsBms = true,
            Speeds =
            [
                new(new PlaybackDisplayPoint(2, TimeSpan.FromSeconds(1)), 3),
                new(new PlaybackDisplayPoint(3, TimeSpan.FromSeconds(1)), -1),
            ],
        };
        var data = new PlaybackChartViewerData(source);
        Assert.AreEqual(128, Project(data, Style.Standard, 0.5).Projection.Scale);
        Assert.AreEqual(-64, Project(data, Style.Standard, 1).Projection.Scale);
        var tail = new PlaybackChartViewerData(Load("#BPM 120\n#00011:01\n#SPEED01 5\n#002SP:01", ".bms").CreateDisplayData());
        Assert.AreEqual(128, Project(tail, Style.Standard, 1).Projection.Scale);
    }

    /// <summary>1から−2へ補間する0.5秒ちょうどでは、巨大SCROLLでも打点を判定線に集約し、その前後の一tickでは符号を保ちます。</summary>
    [TestMethod]
    public void SpeedCrossesExactZeroEvenWithHugeScroll()
    {
        var data = new PlaybackChartViewerData(Load("""
            #BPM 120
            #SPEED01 -2
            #SCROLL01 1e20
            #000SC:01
            #000SP:00000001
            #00011:00000001
            """, ".bms").CreateDisplayData());
        var frame = new PlaybackChartViewerFrame();
        foreach (int tick in new[] { -1, 0, 1 })
        {
            var time = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 2 + tick);
            data.Collect(time, 384, 1, DrawSettings, frame);
            double expected = -tick / 5_000_000d;
            Assert.AreEqual(expected, frame.Projection.Speed, Math.Abs(expected) * 1e-8);
            if (tick == 0)
            {
                Assert.AreEqual(0d, frame.Projection.Scale);
                AssertPositions(frame, (1, 256));
            }
            else
            {
                Assert.IsFalse(frame.Marks.Any(mark => mark.Lane == 1));
            }
        }
    }

    /// <summary>同じ時刻でも隣の表現可能な負の支点では、微小な負の倍率を0に寄せません。巨大な対称支点も差のオーバーフローなしで補間します。</summary>
    [TestMethod]
    public void SpeedKeepsTinyNonzeroAndDoesNotOverflowAtExtremeAnchors()
    {
        var nearby = new PlaybackChartViewerData(Load("""
            #BPM 120
            #SPEED01 -2.0000000000000004
            #000SP:00000001
            #00011:00000001
            """, ".bms").CreateDisplayData());
        double expected = -Math.ScaleB(1, -51) / 3;
        Assert.AreEqual(expected, Project(nearby, Style.Standard, 0.5).Projection.Speed, Math.Abs(expected) * 1e-15);

        var duration = TimeSpan.FromSeconds(1);
        var extreme = new PlaybackChartViewerData(Load("""
            #BPM 120
            #SPEED01 0x1.fffffffffffffp1023
            #SPEED02 -0x1.fffffffffffffp1023
            #000SP:0102
            #00011:0001
            """, ".bms").CreateDisplayData(), duration: duration);
        double half = double.MaxValue / 2;
        double ulp = half - Math.BitDecrement(half);
        Assert.AreEqual(half, Project(extreme, Style.Standard, 0.25).Projection.Speed, ulp);
        Assert.AreEqual(0d, Project(extreme, Style.Standard, 0.5).Projection.Speed);
        Assert.AreEqual(-half, Project(extreme, Style.Standard, 0.75).Projection.Speed, ulp);

        // 速度線では両端のBPM積が非有限でも、途中のゼロと負の範囲は失いません。
        PlaybackChartViewerSpeedLineKind?[,] extremeLines = Paint(extreme.Density.SpeedTimeline.BuildLines(duration, 4, SpeedLineRows), 4);
        Assert.AreEqual(PlaybackChartViewerSpeedLineKind.Other, extremeLines[0, 0], "非有限の区間端は最小速度の色を付けません。");
        Assert.IsNotNull(extremeLines[1, SpeedLineRows]);
        Assert.AreNotEqual(PlaybackChartViewerSpeedLineKind.Stopped, extremeLines[1, SpeedLineRows]);
        Assert.AreEqual(PlaybackChartViewerSpeedLineKind.Stopped, extremeLines[2, SpeedLineRows]);
        Assert.AreEqual(PlaybackChartViewerSpeedLineKind.Stopped, extremeLines[3, SpeedLineRows]);
    }

    /// <summary>0.8秒のゼロ点は物理列4の左端です。SCROLLで補間区間を分割しても、手前の列3へ停止色を入れません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SignedSpeedLinesCrossZeroAtThePhysicalBoundary(bool splitByScroll)
    {
        // 200分割中の37番目（0.37秒）で、BPM×SCROLLが84になります。
        string scroll = splitByScroll ? $"#000SC:{new string('0', 74)}01{new string('0', 324)}" : string.Empty;
        var duration = TimeSpan.FromSeconds(2);
        var data = new PlaybackChartViewerData(Load($"""
            #BPM 120
            #SPEED01 4
            #SPEED02 -1
            #SCROLL01 0.7
            #000SP:01000200
            {scroll}
            #00111:01
            """, ".bms").CreateDisplayData(), duration: duration);
        Assert.IsTrue(Project(data, Style.Standard, 0.7999999).Projection.Speed > 0);
        Assert.AreEqual(0d, Project(data, Style.Standard, 0.8).Projection.Speed);
        Assert.IsTrue(Project(data, Style.Standard, 0.8000001).Projection.Speed < 0);
        PlaybackChartViewerSpeedLineKind?[,] lines = Paint(data.Density.SpeedTimeline.BuildLines(duration, 10, SpeedLineRows), 10);
        Assert.IsNotNull(lines[3, SpeedLineRows]);
        Assert.AreNotEqual(PlaybackChartViewerSpeedLineKind.Stopped, lines[3, SpeedLineRows]);
        Assert.AreEqual(PlaybackChartViewerSpeedLineKind.Stopped, lines[4, SpeedLineRows]);
        Assert.AreEqual(PlaybackChartViewerSpeedLineKind.Stopped, lines[5, SpeedLineRows]);
    }

    /// <summary>反転したSPでは負の積算区間が正の胴です。保持頭を判定線に置き、下側の未来頭も反転した向きで投影します。</summary>
    [TestMethod]
    public void NegativeSpeedReversesTheSignedScrollAndLongBody()
    {
        var data = new PlaybackChartViewerData(Load("""
            #BPM 120
            #SCROLL01 -1
            #SPEED01 -1
            #000SC:01
            #000SP:01
            #00011:0001
            #00052:0101
            """, ".bms").CreateDisplayData());
        PlaybackChartViewerFrame start = Project(data, Style.Standard);
        AssertPositions(start, (1, 128), (2, 256));
        Assert.AreEqual(new PlaybackChartViewerBody(2, 128, 256), start.Bodies.Single());
        PlaybackChartViewerFrame held = Project(data, Style.Standard, 0.5);
        AssertPositions(held, (1, 192), (2, 256));
        Assert.AreEqual(new PlaybackChartViewerBody(2, 192, 256), held.HeldLongs.Single());
        AssertPositions(Project(data, Style.OpenLr2), (1, 256), (2, 256));
    }

    /// <summary>BMZ風はSCだけを整数tickへ切り下げ、0.48と0.96tickを後勝ちで統合します。1.92tickの頭と発音は丸めません。</summary>
    [TestMethod]
    public void BmzFloorsOnlyScrollTicksAndUsesTheLastAtEachTick()
    {
        PlaybackDisplayData source = Load("""
            #BPM 120
            #SCROLL01 10
            #SCROLL02 100
            #00002:0.001
            #000SC:0001020000000000
            #00011:0001
            """, ".bms").CreateDisplayData();
        var data = new PlaybackChartViewerData(source);
        AssertPositions(Project(data, Style.Standard), (1, 249.248));
        PlaybackChartViewerFrame bmz = Project(data, Style.Bmz);
        AssertPositions(bmz, (1, 243.2));
        Assert.AreEqual(TimeSpan.FromMilliseconds(1), bmz.Marks.Single(mark => mark.Lane == 1).Key.Time);
        Assert.AreEqual(100, bmz.Marks.Single(mark => mark.Kind == PlaybackChartViewerMarkKind.Scroll).Value);
        Assert.AreEqual(new PlaybackChartViewerSpeedChange(TimeSpan.Zero, 12000), data.Density.SpeedTimelineFor(Style.Bmz).Changes.Single());
        AssertSpeedChanges(data, (0, 120), (0.00025, 1200), (0.0005, 12000));
        AssertPositions(Project(data, Style.Standard), (1, 249.248));
    }

    /// <summary>小節内のBPM制御で端数tickが出る場合も、次の小節頭から前へ移る場合も、BMZ風の拍1は0.5秒ちょうどです。時刻の足し直しで停止色が一列早まるのを防ぎます。</summary>
    [TestMethod]
    [DataRow("0.3334", "0.6666", "#000SC:00000001")]
    [DataRow("0.25005", "0.74995", "#001SC:01")]
    public void BmzDensityUsesExactMeasureTimeForRoundedScroll(string first, string second, string scroll)
    {
        var duration = TimeSpan.FromSeconds(2);
        var density = new PlaybackChartViewerDensity(Load($"""
            #BPM 120
            #SCROLL01 -1
            #00002:{first}
            #00003:007800
            {scroll}
            #00102:{second}
            #00111:01
            """, ".bms").CreateDisplayData(), CancellationToken.None, duration);
        Assert.AreEqual(5_001_000L, density.SpeedTimeline.Changes[1].Start.Ticks);
        PlaybackChartViewerSpeedTimeline bmz = density.SpeedTimelineFor(Style.Bmz);
        Assert.AreEqual(5_000_000L, bmz.Changes[1].Start.Ticks);
        CollectionAssert.AreEquivalent(new[] { "Main:15:0-1", "Stopped:30:2-7" },
            bmz.BuildLines(duration, 8, SpeedLineRows).Select(Describe).ToArray());
    }

    /// <summary>BMZ風の切下げ先が次の小節頭なら、先行小節が瞬時に進む場合もその位置のSTOP前の時刻を使い、元のSCROLLと打点は動かしません。</summary>
    [TestMethod]
    [DataRow("120", 5_000_000L)]
    [DataRow("Infinity", 0L)]
    public void BmzScrollAtAMeasureBoundaryPrecedesItsStop(string initial, long ticks)
    {
        PlaybackDisplayData source = Load($"""
            #BPM {initial}
            #BPM01 120
            #STOP01 48
            #SCROLL01 -1
            #00002:0.25
            #00102:0.0001
            #00108:01
            #00109:01
            #001SC:0001
            #00111:0001
            """, ".bms").CreateDisplayData();
        var density = new PlaybackChartViewerDensity(source, CancellationToken.None);
        Assert.IsNotNull(density.BmzSource);
        PlaybackDisplayPoint rounded = density.BmzSource.Value.Controls.Single(c => c.Kind == PlaybackDisplayControlKind.Scroll).Position;
        Assert.AreEqual(new PlaybackDisplayPoint(1, TimeSpan.FromTicks(ticks)), rounded);
        PlaybackDisplayPoint original = source.Controls.Single(c => c.Kind == PlaybackDisplayControlKind.Scroll).Position;
        Assert.AreEqual(ticks + 5_001_000, original.Time.Ticks);
        Assert.AreEqual(original, source.Notes.Single().Start);
    }

    /// <summary>BPMとSCROLLだけでは正の無限大になる二つの区間も、SPEEDまで掛けた実効速度120と240を区別し、主速度と倍速の行に分けます。</summary>
    [TestMethod]
    public void DensityCombinesLargeScrollWithSpeedBeforeMergingIntervals()
    {
        var duration = TimeSpan.FromSeconds(2);
        var density = new PlaybackChartViewerDensity(Load("""
            #BPM 120
            #SCROLL01 2e306
            #SCROLL02 4e306
            #SPEED01 5e-307
            #000SC:0102
            #000SP:01
            #00011:0101
            """, ".bms").CreateDisplayData(), CancellationToken.None, duration);
        foreach (Style style in new[] { Style.Standard, Style.Bmz })
        {
            PlaybackChartViewerSpeedTimeline timeline = density.SpeedTimelineFor(style);
            CollectionAssert.AreEqual(new[] { 120d, 240d }, timeline.Changes.Select(change => change.Speed).ToArray());
            CollectionAssert.AreEquivalent(new[] { "Main:15:0-4", "Maximum:10:5-9" },
                timeline.BuildLines(duration, 10, SpeedLineRows).Select(Describe).ToArray());
        }
        Assert.IsTrue(density.SpeedTimelineFor(Style.OpenLr2).Changes[0].Speed > 960, "OpenLR2風はSPEEDを掛けません。");
    }

    /// <summary>小さな中間積が0へ丸められる場合と、三つの係数の積が128ビットに収まらない場合も、十進の積の符号と有効桁を保ちます。</summary>
    [TestMethod]
    [DataRow("0.002", "1e-321", "1e306", 2e-18)]
    [DataRow("4000000", "1.0000000000000002e303", "-1.0000000000000003e-303", -4000000.000000002)]
    public void DensityRoundsOnlyTheFinalDecimalProduct(string bpm, string scroll, string speed, double expected)
    {
        PlaybackChartViewerSpeedTimeline timeline = LoadSpeedTimeline($"""
            #BPM {bpm}
            #SCROLL01 {scroll}
            #SPEED01 {speed}
            #000SC:01
            #000SP:01
            #00011:01
            """, TimeSpan.FromSeconds(1));
        Assert.AreEqual(expected, timeline.Changes.Single().Speed);
    }

    /// <summary>巨大なSCROLLの途中または開始時にSPEEDが0になれば後半だけが停止色です。中間積のあふれでゼロになる直前や停止中の線が欠けるのを防ぎます。</summary>
    [TestMethod]
    [DataRow("0001")]
    [DataRow("01")]
    public void DensityKeepsZeroSpeedWithLargeScroll(string scroll)
    {
        var duration = TimeSpan.FromSeconds(2);
        PlaybackChartViewerSpeedTimeline timeline = LoadSpeedTimeline($"""
            #BPM 120
            #SCROLL01 1E308
            #SPEED01 0
            #000SC:{scroll}
            #000SP:0001
            #00011:0100
            #00111:01
            """, duration);
        PlaybackChartViewerSpeedLineKind?[,] lines = Paint(timeline.BuildLines(duration, 10, SpeedLineRows), 10);
        Assert.IsNotNull(lines[4, SpeedLineRows]);
        Assert.AreNotEqual(PlaybackChartViewerSpeedLineKind.Stopped, lines[4, SpeedLineRows]);
        for (int column = 5; column < 10; column++)
        {
            Assert.AreEqual(PlaybackChartViewerSpeedLineKind.Stopped, lines[column, SpeedLineRows], $"列{column}");
        }
        Assert.AreEqual(0d, timeline.Changes[^1].Speed);
    }

    /// <summary>巨大な積算位置から1拍だけ離れた頭・LN・SC短線が潰れず、上端探索でも相対距離が保たれます。</summary>
    [TestMethod]
    public void ScrollKeepsSmallRelativeDistancesAfterHugeTravel()
    {
        var data = new PlaybackChartViewerData(Load("""
            #BPM 120
            #SCROLL01 1e20
            #SCROLL02 1
            #000SC:01020202
            #00011:0001
            #00052:00010001
            #00113:00000100
            """, ".bms").CreateDisplayData());
        PlaybackChartViewerFrame frame = Project(data, Style.Standard, 0.5);
        AssertPositions(frame, (1, 192), (2, 256));
        Assert.AreEqual(new PlaybackChartViewerBody(2, 128, 256), frame.Bodies.Single());
        Assert.IsFalse(frame.Marks.Any(mark => mark.Lane == 3));
        CollectionAssert.AreEqual(new[] { 128d, 192d, 256d },
            frame.Marks.Where(mark => mark.Kind == PlaybackChartViewerMarkKind.Scroll).Select(mark => mark.Y).Order().ToArray());
    }

    /// <summary>カバーの裏も同じ尺度で探索し、横の短線と注記は頭に合わせます。全閉時も押下・判定と短線は消しません。</summary>
    [TestMethod]
    public void CoverScalesTheWholeProjectionAndKeepsEffectsAtFullCover()
    {
        var data = new PlaybackChartViewerData(Load("#BPM 120\n#SCROLL01 2\n#00011:01\n#001SC:00010000\n#00112:00010000", ".bms").CreateDisplayData());
        foreach (int cover in new[] { 500, 1000 })
        {
            PlaybackChartViewerFrame frame = Project(data, Style.Standard, cover: cover);
            Assert.IsTrue(frame.Projection.IsValid);
            Assert.AreEqual(256 * (cover / 1000d), frame.Projection.CoverEnd);
            Assert.AreEqual(cover == 1000, frame.Projection.IsFullyCovered);
            double y = cover == 500 ? 96 : 256;
            AssertPositions(frame, (1, 256), (2, y));
            Assert.AreEqual(y, frame.Marks.Single(mark => mark.Kind == PlaybackChartViewerMarkKind.Scroll).Y);
            if (cover == 500)
            {
                Assert.AreEqual(y, frame.Annotations.Single(row => row.Scroll.HasValue).Y);
            }
            Assert.IsNotEmpty(frame.Effects);
            Assert.IsNotEmpty(frame.Judgments);
        }
        var other = new PlaybackChartViewerData(Load("""
            {"info":{"init_bpm":120},"sound_channels":[{"notes":[{"x":1,"y":240}]}]}
            """).CreateDisplayData());
        Assert.IsFalse(other.SupportsDrawStyle);
        Assert.AreEqual(0d, Project(other, Style.Bmz, cover: 1000).Projection.CoverEnd);
    }

    /// <summary>SPでSC間隔が9→12→9 DIPになる間、短線と基本配置は保ち、12 DIP離れた時だけ倍率を補います。</summary>
    [TestMethod]
    public void SpeedReusesAnnotationPlacementAndFillsOnlyAtTwelveDip()
    {
        string events = new string('0', 32) + "01000002" + new string('0', 88);
        var data = new PlaybackChartViewerData(Load($"""
            #BPM 120
            #SPEED01 0.75
            #SPEED02 1.25
            #STOP01 96
            #SCROLL01 1
            #SCROLL02 2
            #00009:01
            #000SP:0102
            #000SC:{events}
            #00111:01
            """, ".bms").CreateDisplayData());
        var frame = new PlaybackChartViewerFrame();
        PlaybackChartViewerAnnotationLayout? layout = null;
        foreach ((double t, double gap) in new[] { (0d, 9d), (1, 12), (0, 9) })
        {
            Project(data, Style.Standard, t, frame: frame);
            layout ??= frame.AnnotationLayout;
            Assert.IsNotNull(layout);
            Assert.AreSame(layout, frame.AnnotationLayout);
            double[] lines = [.. frame.Marks.Where(mark => mark.Kind == PlaybackChartViewerMarkKind.Scroll).Select(mark => mark.Y).Order()];
            Assert.HasCount(2, lines);
            Assert.AreEqual(gap, lines[1] - lines[0]);
            double[] labels = [.. frame.Annotations.Where(row => row.Scroll != null).Select(row => row.Y).Order()];
            Assert.HasCount(gap == 12 ? 2 : 1, labels);
            Assert.IsTrue(labels.All(lines.Contains));
        }
    }

    /// <summary>負SPの補足SCROLL注記は投影順だけを反転し、同じ演奏座標の最初の時刻を完全・部分ブロックと巻戻しで保ちます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void NegativeSpeedScrollAnnotationsKeepEarliestAtEqualCoordinate(bool fullBlock)
    {
        // 256枠の版では添字32の拍0.5が点索引の第2ブロックの先頭です。
        string scroll = fullBlock
            ? string.Concat(Enumerable.Repeat("01", 64)) + new string('0', 128) + "02" + new string('0', 126)
                + "03" + new string('0', 126)
            : "01010203";
        var data = new PlaybackChartViewerData(Load($"""
            #BPM 120
            #SPEED01 -1
            #SCROLL01 0
            #SCROLL02 -1
            #SCROLL03 2
            #000SP:01
            #000SC:{scroll}
            #00111:01
            """, ".bms").CreateDisplayData());
        var frame = new PlaybackChartViewerFrame();
        foreach (double seconds in new[] { 0.25, 0.3, 0d, 0.25 })
        {
            Project(data, Style.Standard, seconds, frame: frame);
            double beat = seconds == 0 ? 0 : !fullBlock ? 1 : Math.Ceiling(seconds * 128) / 64;
            PlaybackChartViewerAnnotationAt annotation = frame.Annotations.Single(row => row.Y == 256 && row.Scroll.HasValue);
            Assert.AreEqual(0d, annotation.Scroll);
            Assert.AreEqual(new PlaybackChartViewerKey(TimeSpan.FromSeconds(beat / 2), beat), annotation.Key);
            Assert.IsTrue(frame.Marks.Any(mark => mark.Kind == PlaybackChartViewerMarkKind.Scroll && mark.Y == annotation.Y));
        }
    }

    /// <summary>速度線はSPの途中の物理行を通り、STOP中は0です。描画方式を替えても元BPM、打点と選択済みの索引は変わりません。</summary>
    [TestMethod]
    public void DensitySpeedsFollowStyleAndLinearSegmentsWithoutChangingCounts()
    {
        var data = new PlaybackChartViewerData(Load(SpeedDuringStop, ".bms").CreateDisplayData());
        PlaybackChartViewerDensity density = data.Density;
        PlaybackChartViewerSpeedTimeline standard = density.SpeedTimeline;
        PlaybackChartViewerSpeedTimeline open = density.SpeedTimelineFor(Style.OpenLr2);
        PlaybackChartViewerSpeedTimeline bmz = density.SpeedTimelineFor(Style.Bmz);
        CollectionAssert.AreEqual(new[] { 120d, 0, 120 }, open.Changes.Select(change => change.Speed).ToArray());
        Assert.AreEqual(0, standard.Changes.Single(change => change.Start == TimeSpan.FromSeconds(1)).Speed);
        Assert.AreEqual(-360, standard.Changes.Single(change => change.Start == TimeSpan.FromSeconds(3)).Speed);
        Assert.AreEqual(360, bmz.Changes.Last().Speed);
        Assert.AreSame(open, density.SpeedTimelineFor(Style.OpenLr2));
        Assert.AreEqual(standard.Speeds, open.Speeds);
        Assert.AreEqual(standard.Speeds, bmz.Speeds);
        Assert.AreEqual(new PlaybackChartViewerDensityCount(1, 0), density.GetColumn(TimeSpan.FromSeconds(5), 2, 5));
        PlaybackChartViewerSpeedLineKind?[,] lines = Paint(standard.BuildLines(TimeSpan.FromSeconds(5), 20, SpeedLineRows), 20);
        Assert.IsNotNull(lines[3, 12], "0.75～1秒の列では基準速度の約1.5倍を通ります。");
        Assert.AreEqual(PlaybackChartViewerSpeedLineKind.Stopped, lines[4, 30]);
        Assert.AreNotEqual(PlaybackChartViewerSpeedLineKind.Stopped, lines[9, 30], "2.5秒の0は次の列からです。");
        Assert.AreEqual(PlaybackChartViewerSpeedLineKind.Stopped, lines[10, 30]);
        Assert.AreEqual(PlaybackChartViewerSpeedLineKind.Stopped, lines[11, 30]);
    }

    /// <summary>逆向きの胴はOpenLR2風だけ端点を交換します。BMZ風は判定線下の尾を持つ対を除き、画面をまたぐ正の対は両端を切り詰めます。</summary>
    [TestMethod]
    public void FoldedLongsClipAsPairsWithoutLosingHeldEffects()
    {
        var data = new PlaybackChartViewerData(Load("""
            #BPM 120
            #SCROLL01 -2
            #SCROLL02 6
            #000SC:00010200
            #00051:00010100
            #00052:00000101
            """, ".bms").CreateDisplayData());

        // 拍1,2,3は上向きに1,-1,5拍です。
        PlaybackChartViewerFrame standard = Project(data, Style.Standard);
        CollectionAssert.AreEqual(new[] { new PlaybackChartViewerBody(2, 0, 320) }, standard.Bodies);
        PlaybackChartViewerFrame open = Project(data, Style.OpenLr2);
        CollectionAssert.AreEquivalent(new[] { new PlaybackChartViewerBody(1, 192, 256), new PlaybackChartViewerBody(2, 0, 256) }, open.Bodies);
        PlaybackChartViewerFrame bmz = Project(data, Style.Bmz);
        CollectionAssert.AreEqual(new[] { new PlaybackChartViewerBody(2, 0, 256) }, bmz.Bodies);
        Assert.IsFalse(bmz.Marks.Any(mark => mark.Lane == 1));
        AssertPositions(bmz, (2, 256));
        PlaybackChartViewerFrame held = Project(data, Style.Bmz, 0.625);
        Assert.IsFalse(held.Marks.Any(mark => mark.Lane == 1));
        Assert.IsTrue(held.Effects.Any(effect => effect.Lane == 1 && effect.IsHeld));
    }

    /// <summary>全小節で折り返す密なCNをBMZ風で表示し、重なる端点だけをまとめ、別の物理行に現れる端点と胴を消しません。</summary>
    [TestMethod]
    public void BmzCollectsDenseFoldedLongsOnEachDistinctRow()
    {
        var text = new System.Text.StringBuilder("""
            #BPM 120
            #LNMODE 2
            #SCROLL01 0.001
            #SCROLL02 -0.001
            #SCROLL03 1
            #SCROLL04 -1

            """);
        string notes = string.Concat(Enumerable.Repeat("0101", 32));
        string scroll = notes.Replace("0101", "0102", StringComparison.Ordinal);
        for (int measure = 0; measure < 128; measure++)
        {
            text.Append(CultureInfo.InvariantCulture, $"#{measure:000}SC:{scroll}\n#{measure:000}51:{notes}\n");
        }
        // 最後の小節では一組だけ高い行へ伸ばし、短い対と端点の高さが異なることを照合します。
        text.Append("#128SC:0304\n#12851:0101\n");
        var data = new PlaybackChartViewerData(Load(text.ToString(), ".bms").CreateDisplayData());
        PlaybackChartViewerFrame frame = Project(data, Style.Bmz);
        PlaybackChartViewerMarkAt[] caps = [.. frame.Marks.Where(mark => mark.Lane == 1).OrderBy(mark => mark.Y)];
        CollectionAssert.AreEqual(new[] { 128d, 255.996d, 256d }, caps.Select(mark => mark.Y).ToArray());
        Assert.IsTrue(caps.All(mark => mark.Kind == PlaybackChartViewerMarkKind.Charge));
        Assert.AreEqual(new PlaybackChartViewerKey(TimeSpan.FromSeconds(257), 514), caps[0].Key);
        Assert.AreEqual(new PlaybackChartViewerBody(1, 128, 256), frame.Bodies.Single());
    }

    /// <summary>同一・相異の座標が同じ物理行に集中しても全対を調べず、曲頭・途中・巻戻しで先頭の実時刻を保ちます。PMSの負Y行では最も見える実点を採ります。</summary>
    [TestMethod]
    [DataRow(4096, false, false)]
    [DataRow(32768, false, false)]
    [DataRow(4096, true, false)]
    [DataRow(32768, true, false)]
    [DataRow(4096, true, true)]
    [DataRow(32768, true, true)]
    public void BmzCapsBoundCandidateVisitsForDenseOverlappingRows(int count, bool distinct, bool centeredEdge)
    {
        var pairs = new List<PlaybackChartViewerLong>(count);
        for (int i = 0; i < count; i++)
        {
            double drift = distinct ? (centeredEdge ? count - i : i) * 0.001 / count : 0;
            double head = (centeredEdge ? 4.003 : 0.01) + drift;
            double tail = (centeredEdge ? 4.008 : 0.02) + drift;
            pairs.Add(new PlaybackChartViewerLong(
                new PlaybackChartViewerPoint(new PlaybackChartViewerKey(TimeSpan.FromTicks(i * 2L), i * 2d), head),
                new PlaybackChartViewerPoint(new PlaybackChartViewerKey(TimeSpan.FromTicks(i * 2L + 1), i * 2d + 1), tail),
                PlaybackChartViewerMarkKind.Charge));
        }

        var index = new PlaybackChartViewerLongIndex(1, pairs, usesLr2Clock: false, CancellationToken.None, supportsBmz: true);
        var frame = new PlaybackChartViewerFrame();
        var view = new PlaybackChartViewerProjection(PlaybackChartViewerMode.Game, 384, 1, 256, 0, 64, 1, 0, Style.Bmz, 0, 1, false);
        PlaybackChartViewerSettings settings = DrawSettings with
        {
            DrawStyle = Style.Bmz,
            Skin = centeredEdge ? PlaybackViewerSkin.PopnDefault with { NoteThickness = 8, NoteSkin = PlaybackChartViewerNoteSkin.PopStatic } : DrawSettings.Skin,
        };
        foreach (int first in new[] { 0, count / 2 + 1, 0 })
        {
            frame.Reset(settings, view);
            int visits = index.Collect(view, PlaybackChartViewerKey.StartOf(pairs[first].Start.Key.Time),
                PlaybackChartViewerGameCutoff.NoCutoff, frame, centered: centeredEdge);
            Assert.IsLessThan(count / 4, visits, $"全{count}対、調べた候補は{visits}件。");
            Console.WriteLine($"count={count}, distinct={distinct}, centeredEdge={centeredEdge}, first={first}, visits={visits}");
            if (centeredEdge)
            {
                PlaybackChartViewerMarkAt cap = frame.Marks.Single();
                Assert.AreEqual(-1, view.Row(cap.Y));
                Assert.AreEqual(pairs[^1].Start.Key, cap.Key, "上端に掛かる同じ行では最も見える方を残します。");
                Assert.IsEmpty(frame.Bodies);
            }
            else
            {
                CollectionAssert.AreEqual(new[] { 255, 254 }, frame.Marks.Select(mark => view.Row(mark.Y)).ToArray());
                CollectionAssert.AreEqual(new[] { pairs[first].Start.Key, pairs[first].End.Key }, frame.Marks.Select(mark => mark.Key).ToArray());
                Assert.HasCount(1, frame.Bodies);
            }
        }
    }

    /// <summary>
    /// BMZ風の未来のCNで、頭は同じ画素行、尾はその行と判定線の下を交互に通り、全対の座標が異なります。
    /// 先頭対の採否が違っても全対を調べず、送り・巻戻しで採用した最初の実点と胴を維持します。
    /// </summary>
    [TestMethod]
    [DataRow(4096, false)]
    [DataRow(32768, true)]
    public void BmzCapsBoundVisitsAcrossTheJudgeLine(int count, bool rejectedFirst)
    {
        // 4拍目から1/32拍ごとに頭・尾が交互。0.001→-0.001と-0.25→0.2500001の折返しで行内を少しずつ進みます。
        // 先頭が棄却のケースは折返しの順とずれの向きも逆にし、座標順の先頭と時刻順の先頭を分けます。
        var pairs = new List<PlaybackChartViewerLong>(count);
        for (int i = 0; i < count; i++)
        {
            double beat = 4 + i / 16d;
            double drift = (i / 2) * (rejectedFirst ? -1e-7 : 1e-7) / 32;
            bool reject = i % 2 == 0 ? rejectedFirst : !rejectedFirst;
            double head = 0.004 + drift + (rejectedFirst && !reject ? -1e-7 / 32 : 0);
            double tail = head + (reject ? -0.25 : 0.001) / 32;
            pairs.Add(new PlaybackChartViewerLong(Point(beat, head), Point(beat + 1d / 32, tail), PlaybackChartViewerMarkKind.Charge));
        }
        var index = new PlaybackChartViewerLongIndex(1, pairs, usesLr2Clock: false, CancellationToken.None, supportsBmz: true);
        var frame = new PlaybackChartViewerFrame();
        PlaybackChartViewerSettings settings = DrawSettings with { DrawStyle = Style.Bmz };
        foreach (double seconds in new[] { 0d, 0.1, 1, 0 })
        {
            var view = new PlaybackChartViewerProjection(PlaybackChartViewerMode.Game, 384, 1, 256, seconds * 0.002, 64, 1,
                seconds * 2, Style.Bmz, 0, 1, false);
            frame.Reset(settings, view);
            int visits = index.Collect(view, PlaybackChartViewerKey.StartOf(TimeSpan.FromSeconds(seconds)),
                PlaybackChartViewerGameCutoff.NoCutoff, frame, centered: false);
            PlaybackChartViewerPoint first = pairs[rejectedFirst ? 1 : 0].Start;
            Assert.AreEqual(new PlaybackChartViewerMarkAt(1, PlaybackChartViewerMarkKind.Charge, view.Y(first.Game), first.Key, 0),
                frame.Marks.Single());
            Assert.AreEqual(255, view.Row(frame.Marks[0].Y));
            PlaybackChartViewerBody body = frame.Bodies.Single();
            Assert.AreEqual((1, 255, 255), (body.Lane, view.Row(body.Top), view.Row(body.Bottom)));
            Console.WriteLine($"count={count}, t={seconds}, visits={visits}");
            Assert.IsLessThan(count / 4, visits, $"全{count}対、調べた候補は{visits}件。");
        }

        static PlaybackChartViewerPoint Point(double beat, double game)
            => new(new PlaybackChartViewerKey(TimeSpan.FromSeconds(beat / 2), beat), game);
    }

    /// <summary>上下どちらに終端が非有限になっても、BMZ風の有限な未来頭と保持頭だけを残し、胴や終端を補いません。</summary>
    [TestMethod]
    [DataRow("1e308", "00010001")]
    [DataRow("-1e308", "00010001")]
    [DataRow("1e308", "00010100")]
    [DataRow("-1e308", "00010100")]
    public void BmzKeepsFiniteLongHeadWithUnprojectableTail(string scroll, string endpoints)
    {
        var data = new PlaybackChartViewerData(Load($"""
            #BPM 120
            #LNMODE 2
            #SCROLL01 {scroll}
            #000SC:00010000
            #00051:{endpoints}
            """, ".bms").CreateDisplayData());
        PlaybackChartViewerFrame future = Project(data, Style.Bmz);
        AssertPositions(future, (1, 192));
        Assert.IsEmpty(future.Bodies);
        PlaybackChartViewerFrame held = Project(data, Style.Bmz, 0.625);
        AssertPositions(held, (1, 256));
        Assert.IsEmpty(held.Bodies);
        Assert.IsTrue(held.Effects.Single(effect => effect.Lane == 1).IsHeld);
    }

    /// <summary>BMZ風でも中心基準のPMS CN・HCNの頭と尾は、0 DIPおよび上端に実際に掛かる位置に残し、画面外の端を0へ寄せません。</summary>
    [TestMethod]
    [DataRow(2)]
    [DataRow(3)]
    public void BmzKeepsOnlyVisibleCenteredPmsLongCaps(int kind)
    {
        PlaybackChartViewerMarkKind markKind = kind == 2 ? PlaybackChartViewerMarkKind.Charge : PlaybackChartViewerMarkKind.HellCharge;
        var data = new PlaybackChartViewerData(Load($"""
            #BPM 120
            #LNMODE {kind}
            #00051:0001
            #00151:01
            #00052:00010000
            #00152:0001
            #00053:0001
            #00153:0001{new string('0', 60)}
            #00054:0001
            #00154:0001{new string('0', 28)}
            #00155:0001{new string('0', 60)}
            #00255:01
            """, ".pms").CreateDisplayData());
        var frame = new PlaybackChartViewerFrame();
        PlaybackChartViewerSettings settings = DrawSettings with
        {
            DrawStyle = Style.Bmz,
            Skin = PlaybackViewerSkin.PopnDefault with { LiftDip = 128, NoteSkin = PlaybackChartViewerNoteSkin.PopStatic },
        };

        Check(0, 1, 0, 128);  // ちょうど上端に来る未来の尾
        Check(0, 3, -8, 128); // 上端より上に中心があっても部分が見える尾
        Check(0, 4, 128);     // 完全に画面外の尾は描かず、胴だけ上端まで
        Assert.AreEqual(new PlaybackChartViewerBody(4, 0, 128), frame.Bodies.Single(body => body.Lane == 4));
        Check(0, 5, -8);      // 同じ上端の規則を未来の頭にも使う
        Check(1, 2, 0, 256);          // 保持中にちょうど上端に来る尾
        Check(0.9375, 2, -8, 256);    // 上端に部分が見える保持中の尾
        Check(0.921875, 2, 256);      // 上端に接するだけでは尾を作らない

        void Check(double seconds, int lane, params double[] positions)
        {
            data.Collect(TimeSpan.FromSeconds(seconds), 384, 1, settings, frame);
            PlaybackChartViewerMarkAt[] caps = frame.Marks.Where(mark => mark.Lane == lane).ToArray();
            Assert.IsTrue(caps.All(mark => mark.Kind == markKind));
            CollectionAssert.AreEqual(positions, caps.Select(mark => mark.Y).Order().ToArray());
        }
    }

    /// <summary>負SPでは時系列の最小積算位置を上端と比較し、上端までの頭を残して以後の再入を標準だけで止めます。</summary>
    [TestMethod]
    public void NegativeSpeedUsesTheOtherExtremeForCutoffAndSearch()
    {
        var data = new PlaybackChartViewerData(Load("""
            #BPM 120
            #SPEED01 -1
            #SCROLL01 -5
            #SCROLL02 3
            #000SP:01
            #000SC:01020000
            #00011:0001000001000000
            """, ".bms").CreateDisplayData());
        PlaybackChartViewerFrame standard = Project(data, Style.Standard);
        AssertPositions(standard, (1, 96));
        Assert.AreEqual(0.5, standard.Marks.Single(mark => mark.Lane == 1).Key.Beat);
        AssertPositions(Project(data, Style.OpenLr2), (1, 256));
    }

    /// <summary>明示SPは同値でも探索行ですが、線と文字を作りません。上端の外へ初めて出たPMS頭も画面端に掛かる部分を残します。</summary>
    [TestMethod]
    public void StandardIncludesFirstExitPmsHeadAndKeepsSameSpeedAnchor()
    {
        PlaybackDisplayData source = Load("""
            #BPM 120
            #SCROLL01 4.015625
            #SCROLL02 -1
            #SPEED01 1
            #000SP:00010000
            #000SC:01020000
            #00011:00010100
            """, ".pms").CreateDisplayData();
        var data = new PlaybackChartViewerData(source);
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.Zero, 384, 1, DrawSettings with
        {
            Skin = PlaybackViewerSkin.PopnDefault with { LiftDip = 128, ShowScroll = false },
        }, frame);
        AssertPositions(frame, (1, -1));
        Assert.IsFalse(frame.Marks.Any(mark => mark.Kind is PlaybackChartViewerMarkKind.Stop or PlaybackChartViewerMarkKind.Scroll));
        Assert.IsFalse(frame.Annotations.Any(row => row.Scroll.HasValue || row.BpmOrStop.HasValue));
        CollectionAssert.AreEqual(new[] { 1d }, source.Speeds.Select(speed => speed.Value).ToArray());
    }
}
