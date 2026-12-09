#nullable enable
using System.Globalization;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Files;
using Ribbit.BMS;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed partial class PlaybackChartViewerTests
{
    // 旧寸法で計算した座標を参照するケースでは測定条件として明示します。
    private static readonly PlaybackChartViewerSettings CoordinateSettings = PlaybackChartViewerSettings.Default with
    {
        JudgmentPercent = 75,
        TimePixelsPerSecond = 80,
        BeatPixelsPerBeat = 32,
    };

    /// <summary>主BPMが120の採用譜面で、STOP中の三方式の位置、4拍と2拍の小節、細グリッドを手計算値と照合します。</summary>
    [TestMethod]
    public void AxesKeepTheirOwnUnitsAndStopBehavior()
    {
        PlaybackDisplayData source = Load("""
            {"info":{"init_bpm":120,"resolution":240},
             "bpm_events":[{"y":480,"bpm":240}],
             "stop_events":[{"y":480,"duration":960}],
             "scroll_events":[{"y":600,"rate":0},{"y":720,"rate":-1}],
             "lines":[{"y":0},{"y":960},{"y":1440}],
             "sound_channels":[{"name":"a.wav","notes":[
               {"x":4,"y":0},{"x":4,"y":120},{"x":4,"y":240},{"x":4,"y":360},
               {"x":7,"y":420},{"x":1,"y":600},{"x":2,"y":720},{"x":3,"y":780}]}]}
            """).CreateDisplayData();
        Assert.AreEqual(120d, source.MainBpm);
        var data = new PlaybackChartViewerData(source);
        PlaybackChartViewerFrame game = Read(data, PlaybackChartViewerMode.Game, 1.5);
        AssertPositions(game, (1, 96), (2, 96), (3, 144));
        AssertPositions(Read(data, PlaybackChartViewerMode.Game, 1.75), (1, 96), (2, 96), (3, 144));

        PlaybackChartViewerFrame time = Read(data, PlaybackChartViewerMode.Time, 1.5);
        AssertPositions(time, (1, 142), (2, 132), (3, 127), (7, 242));
        AssertPositions(Read(data, PlaybackChartViewerMode.Time, 1.75), (1, 162), (2, 152), (3, 147));

        PlaybackChartViewerFrame beat = Read(data, PlaybackChartViewerMode.Beat, 1.5);
        AssertPositions(beat, (1, 176), (2, 160), (3, 152), (7, 200));
        AssertPositions(Read(data, PlaybackChartViewerMode.Beat, 1.75), (1, 176), (2, 160), (3, 152));
        double[] measures = beat.Marks.Where(mark => mark.Kind == PlaybackChartViewerMarkKind.Measure)
            .OrderBy(mark => mark.Value).Select(mark => mark.Y).ToArray();
        CollectionAssert.AreEqual(new[] { 256d, 128d, 64d }, measures);
        Assert.IsTrue(beat.Grid.Contains(new PlaybackChartViewerGridLine(224, IsBeat: true)));
        Assert.IsTrue(beat.Grid.Contains(new PlaybackChartViewerGridLine(248, IsBeat: false)));
        Assert.IsTrue(beat.Grid.Contains(new PlaybackChartViewerGridLine(240, IsBeat: false)));
        Assert.IsFalse(beat.Grid.Any(grid => grid.Y == 128));

        var shortMeasures = new PlaybackChartViewerData(Load("#BPM 1000000000\n#00012:01\n#00111:01\n", ".bms").CreateDisplayData());
        var atMeasureStart = new PlaybackChartViewerFrame();
        shortMeasures.Collect(TimeSpan.FromTicks(2), 256, 1, CoordinateSettings with { Mode = PlaybackChartViewerMode.Beat }, atMeasureStart);
        AssertPositions(atMeasureStart, (1, 192));
    }

    /// <summary>採用時計の4種類のBPMで、同じ1/4拍の位置が手計算した距離に変わります。</summary>
    [TestMethod]
    public void GameTravelTimeUsesTheChosenReferenceBpm()
    {
        var data = new PlaybackChartViewerData(Load("""
            {"info":{"init_bpm":120,"resolution":240},
             "bpm_events":[{"y":240,"bpm":150},{"y":480,"bpm":60},{"y":720,"bpm":240}],
             "sound_channels":[{"notes":[{"x":7,"y":60},{"x":1,"y":240},{"x":2,"y":300},
               {"x":3,"y":360},{"x":1,"y":960}]}]}
            """).CreateDisplayData());
        var frame = new PlaybackChartViewerFrame();
        foreach ((PlaybackChartViewerReferenceBpm reference, double distance) in new[]
        {
            (PlaybackChartViewerReferenceBpm.Start, 60d),
            (PlaybackChartViewerReferenceBpm.Main, 48d),
            (PlaybackChartViewerReferenceBpm.Minimum, 120d),
            (PlaybackChartViewerReferenceBpm.Maximum, 30d),
        })
        {
            data.Collect(TimeSpan.Zero, 320, 1, PlaybackChartViewerSettings.Default with
            {
                JudgmentPercent = 75,
                GameTravelMilliseconds = 500,
                ReferenceBpm = reference,
            }, frame);
            Assert.AreEqual(240d, frame.Projection.Judge);
            AssertPositions(frame, (7, 240 - distance));
        }
    }

    /// <summary>逆走中に下端から戻る頭を拾い、上端を越える不可視点で先を打ち切ります。保持LNは判定線から上端、逆向きのLNは胴なしになります。</summary>
    [TestMethod]
    public void GameStopsAtTheFirstUpperExitAndKeepsActiveLongNotes()
    {
        PlaybackChart chart = Load("""
            {"info":{"init_bpm":120,"resolution":240},
             "lines":[{"y":0},{"y":2400}],
             "scroll_events":[{"y":360,"rate":-1},{"y":600,"rate":1},{"y":1080,"rate":-1}],
             "sound_channels":[{"name":"a.wav","notes":[
               {"x":1,"y":300},{"x":1,"y":600},{"x":1,"y":720},{"x":1,"y":1260},
               {"x":2,"y":990},{"x":4,"y":120,"l":1140,"t":1},
               {"x":5,"y":300,"l":120,"t":1},{"x":6,"y":420,"l":60,"t":2}]}],
             "key_channels":[{"name":"hidden.wav","notes":[{"x":3,"y":1020}]}]}
            """);
        var data = new PlaybackChartViewerData(chart.CreateDisplayData());
        PlaybackChartViewerSettings settings = CoordinateSettings;
        foreach (PlaybackChartViewerSettings variant in new[]
        {
            settings,
            settings with { ShowInvisible = true, ShowBpm = false, ShowStop = false, ShowScroll = false, ShowMeasureNumbers = false },
        })
        {
            var game = new PlaybackChartViewerFrame();
            data.Collect(TimeSpan.FromSeconds(0.5), 256, 1, variant, game);
            CollectionAssert.AreEquivalent(new[] { 144d, 192d }, game.Marks.Where(mark => mark.Lane == 1).Select(mark => mark.Y).ToArray());
            AssertPositions(game, (4, 192), (5, 144));
            Assert.IsFalse(game.Marks.Any(mark => mark.Lane == 2), "上端の外にある頭は描画対象にしません。");
            CollectionAssert.AreEquivalent(new[] { 144d, 192d }, game.Marks.Where(mark => mark.Lane == 6).Select(mark => mark.Y).ToArray());
            CollectionAssert.AreEqual(new[] { new PlaybackChartViewerBody(4, 0, 192) }, game.Bodies);
        }

        PlaybackChartViewerFrame time = Read(data, PlaybackChartViewerMode.Time, 0.5);
        Assert.IsTrue(time.Marks.Any(mark => mark.Lane == 1 && Math.Abs(mark.Y - 22) < 0.0001));
        PlaybackChartViewerFrame beat = Read(data, PlaybackChartViewerMode.Beat, 0.5);
        Assert.IsTrue(beat.Marks.Any(mark => mark.Lane == 1 && mark.Y == 56));
    }

    /// <summary>演奏軸で保持LNの終端だけが無限になるとき、判定線に頭を残します。時間軸では同じLNの両端と胴を投影できます。</summary>
    [TestMethod]
    public void HeldLongNoteKeepsItsHeadWhenTheScrollIntegralOverflows()
    {
        var data = new PlaybackChartViewerData(Load("""
            #BPM 120
            #SCROLL01 1E308
            #000SC:01
            #00051:0101
            """, ".bms").CreateDisplayData());

        // 0.125秒は0.25拍。2拍目の終端だけがSCROLLの積分でdoubleの上限を超えます。
        PlaybackChartViewerFrame game = Read(data, PlaybackChartViewerMode.Game, 0.125);
        AssertPositions(game, (1, 192));
        Assert.IsEmpty(game.Bodies);
        PlaybackChartViewerFrame time = Read(data, PlaybackChartViewerMode.Time, 0.125);
        AssertPositions(time, (1, 202));
        CollectionAssert.AreEqual(new[] { new PlaybackChartViewerBody(1, 122, 202) }, time.Bodies);
    }

    /// <summary>特殊STOPで末端の時刻が頭より早いCNも、時間軸は両端と胴を残し、演奏軸は未到達の印と頭が残る間の胴を描きます。</summary>
    [TestMethod]
    public void Lr2SpecialStopKeepsChargeNotePairAcrossSeek()
    {
        // BPM25の1/8小節を48分割した38枠目は950msです。同位置の特殊STOPで次の枠から50ms戻します。
        string beforeHead = new('0', 76);
        PlaybackChart chart = Load($"""
            #BPM 25
            #STOP01 -1
            #LNMODE 2
            #WAV01 charge.wav
            #00002:0.125
            #00009:{beforeHead}01{new string('0', 18)}
            #00051:{beforeHead}0101{new string('0', 16)}
            """, ".bms", useLr2: true);
        PlaybackDisplayData source = chart.CreateDisplayData();
        PlaybackDisplayNote note = source.Notes.Single();
        Assert.AreEqual(1, note.Lane);
        Assert.AreEqual(PlaybackNoteKind.Charge, note.Kind);
        Assert.AreEqual(19d / 48, note.Start.Beat, 1e-9);
        Assert.AreEqual(13d / 32, note.End.Beat, 1e-9);
        Assert.AreEqual(TimeSpan.FromMilliseconds(950), note.Start.Time);
        Assert.AreEqual(TimeSpan.FromMilliseconds(925), note.End.Time);
        PlaybackAudioEvent sound = chart.AudioEvents.Single();
        Assert.AreEqual("charge.wav", chart.ResourceNames[sound.ResourceIndex]);
        Assert.AreEqual(TimeSpan.FromMilliseconds(950), sound.Start.ToTimeSpan());

        var data = new PlaybackChartViewerData(source);
        var frame = new PlaybackChartViewerFrame();
        PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default with
        {
            JudgmentPercent = 75,
            TimePixelsPerSecond = 800,
            GameTravelMilliseconds = 500,
        };
        AssertBeforeBothEnds();
        AssertBetweenEnds();
        AssertFrame(PlaybackChartViewerMode.Time, 975, [(950, 260), (925, 280)], (260, 280));
        AssertFrame(PlaybackChartViewerMode.Game, 975, [], null);
        AssertBetweenEnds();
        AssertBeforeBothEnds();

        void AssertBeforeBothEnds()
        {
            AssertFrame(PlaybackChartViewerMode.Time, 900, [(950, 200), (925, 220)], (200, 220));
            AssertFrame(PlaybackChartViewerMode.Game, 900, [(950, 216), (925, 204)], (204, 216));
        }

        void AssertBetweenEnds()
        {
            AssertFrame(PlaybackChartViewerMode.Time, 937.5, [(950, 230), (925, 250)], (230, 250));
            AssertFrame(PlaybackChartViewerMode.Game, 937.5, [(950, 234)], (222, 234));
        }

        void AssertFrame(PlaybackChartViewerMode mode, double milliseconds,
            (int AtMilliseconds, double Y)[] expectedMarks, (double Top, double Bottom)? expectedBody)
        {
            data.Collect(TimeSpan.FromMilliseconds(milliseconds), 320, 1, settings with { Mode = mode }, frame);
            string context = $"{mode} {milliseconds}ms";
            PlaybackChartViewerMarkAt[] marks = frame.Marks.Where(mark => mark.Lane != 0).ToArray();
            Assert.AreEqual(expectedMarks.Length, marks.Length, context);
            foreach ((int atMilliseconds, double y) in expectedMarks)
            {
                PlaybackChartViewerMarkAt mark = marks.Single(item => item.Key.Time == TimeSpan.FromMilliseconds(atMilliseconds));
                Assert.AreEqual(1, mark.Lane, context);
                Assert.AreEqual(PlaybackChartViewerMarkKind.Charge, mark.Kind, context);
                Assert.AreEqual(y, mark.Y, 1e-8, context);
            }

            if (expectedBody is { } expected)
            {
                PlaybackChartViewerBody body = frame.Bodies.Single();
                Assert.AreEqual(1, body.Lane, context);
                Assert.AreEqual(expected.Top, body.Top, 1e-8, context);
                Assert.AreEqual(expected.Bottom, body.Bottom, 1e-8, context);
            }
            else
            {
                Assert.IsEmpty(frame.Bodies, context);
            }
            Assert.IsEmpty(frame.HeldLongs, "終端が先に届くCNは保持しません。");
        }
    }

    /// <summary>時間・拍の両軸で、下端の外の小節・イベント・拍グリッドは、上に延びる線幅が画面に達する場合に残ります。</summary>
    [TestMethod]
    [DataRow((int)PlaybackChartViewerMode.Time)]
    [DataRow((int)PlaybackChartViewerMode.Beat)]
    public void LinesReachAboveTheirBottomEdgeInTimeAndBeat(int axis)
    {
        var data = new PlaybackChartViewerData(Load("""
            {"info":{"init_bpm":120,"resolution":240},
             "lines":[{"y":0},{"y":1920}],"scroll_events":[{"y":1920,"rate":2}],
             "sound_channels":[{"notes":[{"x":1,"y":1920}]}]}
            """).CreateDisplayData());
        var frame = new PlaybackChartViewerFrame();
        PlaybackChartViewerSettings settings = CoordinateSettings with
        {
            Mode = (PlaybackChartViewerMode)axis,
            BeatPixelsPerBeat = 40,
            NoteThickness = 1,
        };
        // 8拍は4秒、いずれの軸も80 DIP/秒。下端が262 DIPの点で線幅8 DIPが画面下2 DIPへ掛かります。
        foreach (bool thickMeasure in new[] { true, false })
        {
            data.Collect(TimeSpan.FromSeconds(4.875), 256, 1, settings with
            {
                MeasureLineThickness = thickMeasure ? 8 : 1,
                EventLineThickness = thickMeasure ? 1 : 8,
            }, frame);
            PlaybackChartViewerMarkAt mark = frame.Marks.Single();
            Assert.AreEqual(thickMeasure ? PlaybackChartViewerMarkKind.Measure : PlaybackChartViewerMarkKind.Scroll, mark.Kind);
            Assert.AreEqual(262d, mark.Y, 0.0001);
        }

        data.Collect(TimeSpan.FromSeconds(1.5875), 256, 1, settings with
        {
            MeasureLineThickness = 8,
            EventLineThickness = 8,
        }, frame);
        Assert.IsEmpty(frame.Marks, "下端が上端の外に出た線とノーツは見えません。");

        if (settings.Mode == PlaybackChartViewerMode.Beat)
        {
            data.Collect(TimeSpan.FromSeconds(4.75), 256, 1, settings with { MeasureLineThickness = 8 }, frame);
            Assert.IsTrue(frame.Grid.Any(line => !line.IsBeat && Math.Abs(line.Y - 262) < 0.0001),
                "7.75拍の補助線の上側2 DIPが見えます。");
        }
    }

    /// <summary>演奏軸でSCROLLが負の場合も、線の太さごとに画面下端での部分可視を判定します。</summary>
    [TestMethod]
    public void GameKeepsPartiallyVisibleEventBelowTheView()
    {
        var start = new PlaybackDisplayPoint(0, TimeSpan.Zero);
        var point = new PlaybackDisplayPoint(1, TimeSpan.FromSeconds(0.5));
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat7, 120, 120,
            [new PlaybackDisplayNote(2, PlaybackNoteKind.Normal, point, point)],
            [new PlaybackMeasureLine(1, point)],
            [new PlaybackDisplayControl(start, PlaybackDisplayControlKind.Scroll, -6d / 256),
                new PlaybackDisplayControl(point, PlaybackDisplayControlKind.Bpm, 120)]));
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.Zero, 256, 1, PlaybackChartViewerSettings.Default with
        {
            NoteThickness = 1,
            MeasureLineThickness = 1,
            EventLineThickness = 8,
        }, frame);
        PlaybackChartViewerMarkAt bpm = frame.Marks.Single(mark => mark.Key.Time == point.Time);
        Assert.AreEqual(PlaybackChartViewerMarkKind.Bpm, bpm.Kind);
        Assert.AreEqual(262d, bpm.Y, 0.0001);
    }

    /// <summary>明示空の小節線を維持し、BPMが無限の区間でも時間と確定した拍・有限区間の演奏位置を使います。</summary>
    [TestMethod]
    public void EmptyLinesAndInfiniteBpmPreserveAvailableAxes()
    {
        var empty = new PlaybackChartViewerData(Load("""
            {"info":{"init_bpm":120},"lines":[],"sound_channels":[{"notes":[{"x":1,"y":480}]}]}
            """).CreateDisplayData());
        PlaybackChartViewerFrame beat = Read(empty, PlaybackChartViewerMode.Beat, 0);
        Assert.IsFalse(beat.Marks.Any(mark => mark.Kind == PlaybackChartViewerMarkKind.Measure));
        AssertPositions(beat, (1, 128));

        string infinity = CultureInfo.GetCultureInfo("en-US").NumberFormat.PositiveInfinitySymbol;
        var finitePart = new PlaybackChartViewerData(Load($"""
            #BPM {infinity}
            #BPM02 120
            #00008:00020000
            #00011:00000001
            #00012:00000001
            #00013:00000001
            #00014:0001000000000000
            """, ".bms").CreateDisplayData());
        AssertPositions(Read(finitePart, PlaybackChartViewerMode.Time, 0.25), (4, 212));
        Assert.IsTrue(Read(finitePart, PlaybackChartViewerMode.Beat, 0).Marks.Any(mark => mark.Lane == 4 && mark.Y == 176));
        Assert.IsTrue(Read(finitePart, PlaybackChartViewerMode.Game, 0.75).Marks.Any(mark => mark.Lane == 1 && mark.Y == 96));
    }

    /// <summary>BMSとbmsonで同じ物理番号を使い、皿の外側配置、DP余白、鍵幅と頭幅の独立、黒鍵の中心を確認します。</summary>
    [TestMethod]
    public void LaneWidthsFollowPhysicalModeAndNoteWidth()
    {
        PlaybackChartViewerSettings defaults = PlaybackChartViewerSettings.Default;
        string beat5 = """{"info":{"init_bpm":120,"mode_hint":"beat-5k"},"sound_channels":[{"notes":[{"x":8,"y":0}]}]}""";
        foreach (PlaybackChart chart in new[] { Load(beat5), Load("#BPM 120\n#00016:01\n", ".bms") })
        {
            PlaybackDisplayData source = chart.CreateDisplayData();
            PlaybackChartViewerLanes layout = CreateLayout(source.Mode, defaults);
            Assert.AreEqual(8, source.Notes.Single().Lane);
            Assert.AreEqual(2d, layout.Lanes.Single(lane => lane.Input == 8).X);
            Assert.AreEqual(0xe04a4a, layout.Lanes.Single(lane => lane.Input == 8).Color);
        }

        PlaybackChartViewerLanes seven = CreateLayout(PlaybackLaneMode.Beat7, defaults);
        PlaybackChartViewerLanes fourteen = CreateLayout(PlaybackLaneMode.Beat14, defaults);
        PlaybackChartViewerLanes keyboard = CreateLayout(PlaybackLaneMode.Keyboard24, defaults);
        PlaybackChartViewerLanes keyboardDouble = CreateLayout(PlaybackLaneMode.Keyboard48, defaults);
        Assert.AreEqual(198d, seven.Width);
        Assert.AreEqual(438d, fourteen.Width);
        Assert.AreEqual(381d, keyboard.Width);
        Assert.AreEqual(760d, keyboardDouble.Width);
        Assert.AreEqual(395d, fourteen.Lanes.Single(lane => lane.Input == 16).X, 1e-9);
        Assert.AreEqual(2d, keyboard.Lanes.Single(lane => lane.Input == 25).X);
        Assert.AreEqual(2d, keyboard.Lanes.Single(lane => lane.Input == 26).X);
        Assert.AreEqual(45d, keyboard.Lanes.Single(lane => lane.Input == 1).X);
        Assert.AreEqual(59.5d, keyboard.Lanes.Single(lane => lane.Input == 2).X);
        Assert.AreEqual(69d, keyboard.Lanes.Single(lane => lane.Input == 3).X);
        Assert.AreEqual(0x505050, seven.Lanes.Single(lane => lane.Input == 1).BodyColor);
        PlaybackChartViewerSettings narrower = defaults with { NoteWidthPercent = 60 };
        PlaybackChartViewerLane key = seven.Lanes.Single(lane => lane.Input == 1);
        Assert.AreEqual(13.2d, key.NoteWidth(narrower), 1e-9);
        Assert.AreEqual(4.4d, key.NoteX(narrower) - key.X, 1e-9);

        PlaybackDisplayData pms = Load("#BPM 120\n#00022:01\n", ".pms").CreateDisplayData();
        Assert.AreEqual(6, pms.Notes.Single().Lane);
        Assert.AreEqual(0x30b9f9, CreateLayout(pms.Mode, defaults).Lanes[5].Color);
        Assert.AreEqual(0xff6c6c, CreateLayout(PlaybackLaneMode.Popn5, defaults).Lanes[^1].Color);

        PlaybackDisplayData unsupported = Load("""
            {"info":{"init_bpm":120,"mode_hint":"unknown"},
             "sound_channels":[{"name":"a.wav","notes":[{"x":1,"y":0}]}]}
            """).CreateDisplayData();
        Assert.IsFalse(new PlaybackChartViewerData(unsupported).IsSupported);
    }

    /// <summary>数列を画面の左から読む非自己逆置換、行き先色、DP FLIPと外側の皿、SP/DPのホイールを確認します。</summary>
    [TestMethod]
    public void LayoutUsesDestinationOrderAndColorsAcrossPartFlip()
    {
        PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default with
        {
            Left = new() { Arrangement = PlaybackChartViewerArrangement.Numeric, Keys7 = "1357246" },
            Right = new() { Arrangement = PlaybackChartViewerArrangement.Mirror },
            ScratchOnRight = true,
        };
        PlaybackChartViewerLanes single = CreateLayout(PlaybackLaneMode.Beat7, settings);
        CollectionAssert.AreEqual(new[] { 1, 3, 5, 7, 2, 4, 6, 8 }, single.Lanes.Select(lane => lane.Input).ToArray());
        Assert.AreEqual(0x5074fe, single.Lanes[1].Color);
        Assert.AreEqual(17d, single.Lanes[1].Width);
        Assert.AreEqual(0xbebebe, single.Lanes[4].Color);
        Assert.AreEqual(22d, single.Lanes[4].Width);
        PlaybackChartViewerLanes dual = CreateLayout(PlaybackLaneMode.Beat14, settings with { FlipDouble = true });
        CollectionAssert.AreEqual(new[] { 16, 9, 11, 13, 15, 10, 12, 14, 7, 6, 5, 4, 3, 2, 1, 8 },
            dual.Lanes.Select(lane => lane.Input).ToArray());
        PlaybackChartViewerLanes wheelSingle = CreateLayout(PlaybackLaneMode.Keyboard24, settings);
        CollectionAssert.AreEqual(new[] { 25, 26 }, wheelSingle.Lanes.TakeLast(2).Select(lane => lane.Input).ToArray());
        PlaybackChartViewerLanes wheelDouble = CreateLayout(PlaybackLaneMode.Keyboard48, settings with { FlipDouble = true });
        CollectionAssert.AreEqual(new[] { 51, 52 }, wheelDouble.Lanes.Take(2).Select(lane => lane.Input).ToArray());
        CollectionAssert.AreEqual(new[] { 25, 26 }, wheelDouble.Lanes.TakeLast(2).Select(lane => lane.Input).ToArray());
        Assert.AreEqual(wheelDouble.Lanes[0].X, wheelDouble.Lanes[1].X);
    }

    private static PlaybackChartViewerLanes CreateLayout(PlaybackLaneMode mode, PlaybackChartViewerSettings settings) =>
        new(new PlaybackChartViewerPlacement(mode, settings), settings);

    /// <summary>5・7・9鍵は連続数字、24鍵はカンマ・空白で指定でき、重複・欠落を拒否して他の鍵数の確定値を維持します。</summary>
    [TestMethod]
    public void NumericSequenceKeepsIndependentKeyCountsAndRejectsInvalidInput()
    {
        var initial = new PlaybackChartViewerSideSettings { Arrangement = PlaybackChartViewerArrangement.Numeric, Keys7 = "1357246" };
        Assert.AreEqual(initial, initial.WithSequence(24, initial.Sequence(24)));
        PlaybackChartViewerSideSettings confirmed = initial.WithSequence(24,
            "24, 1, 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16 17 18 19 20 21 22 23")
            .WithSequence(5, "23154").WithSequence(9, "234567891");
        Assert.AreEqual("24 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16 17 18 19 20 21 22 23", confirmed.Sequence(24));
        Assert.AreEqual("23154", confirmed.Sequence(5));
        Assert.AreEqual("1357246", confirmed.Sequence(7));
        Assert.AreEqual("234567891", confirmed.Sequence(9));
        Assert.AreEqual(confirmed, confirmed.WithSequence(24, confirmed.Sequence(24).Replace("24 1", "24 24")));
        Assert.AreEqual(confirmed, confirmed.WithSequence(24, confirmed.Sequence(24).Replace("24 1", "24,,1")));
        Assert.AreEqual(confirmed, confirmed.WithSequence(7, "135724"));
        Assert.AreEqual(confirmed, confirmed.WithSequence(5, "23164"));
        Assert.AreEqual(confirmed, confirmed.WithSequence(9, "234567892"));
    }

    /// <summary>各鍵数のR-RANDOMは正規・MIRRORを除く正逆循環です。再抽選の対象側だけが直前と異なり、FLIP・寸法・他方の変更では保持します。</summary>
    [TestMethod]
    public void RotationalRandomUsesOnlyNontrivialRotationsAndRetainsEachSide()
    {
        PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default with
        {
            Left = new() { Arrangement = PlaybackChartViewerArrangement.RotationalRandom },
            Right = new() { Arrangement = PlaybackChartViewerArrangement.Random },
        };
        foreach ((PlaybackLaneMode mode, int count) in new[]
        {
            (PlaybackLaneMode.Beat10, 5), (PlaybackLaneMode.Beat14, 7),
            (PlaybackLaneMode.Popn9, 9), (PlaybackLaneMode.Keyboard48, 24),
        })
        {
            var placement = new PlaybackChartViewerPlacement(mode, settings);
            int[] left = placement.SourceKeys(false).ToArray();
            int[] right = placement.SourceKeys(true).ToArray();
            AssertRotation(left, count);

            PlaybackChartViewerPlacement leftRerolled = placement.Reroll(false, settings.Left);
            int[] nextLeft = leftRerolled.SourceKeys(false).ToArray();
            AssertRotation(nextLeft, count);
            CollectionAssert.AreNotEqual(left, nextLeft);
            CollectionAssert.AreEqual(right, leftRerolled.SourceKeys(true).ToArray());
            CollectionAssert.AreEqual(left, placement.SourceKeys(false).ToArray());

            PlaybackChartViewerPlacement rightRerolled = leftRerolled.Reroll(true, settings.Right);
            CollectionAssert.AreEqual(nextLeft, rightRerolled.SourceKeys(false).ToArray());
            if (mode == PlaybackLaneMode.Popn9)
            {
                Assert.AreSame(leftRerolled, rightRerolled);
            }
            else
            {
                int[] nextRight = rightRerolled.SourceKeys(true).ToArray();
                CollectionAssert.AreNotEqual(right, nextRight);
                CollectionAssert.AreEquivalent(Enumerable.Range(1, count).ToArray(), nextRight);
            }

            PlaybackChartViewerPlacement resized = rightRerolled.WithSettings(settings, settings with
            {
                KeyWidth = 27,
                FlipDouble = true,
                Right = new() { Arrangement = PlaybackChartViewerArrangement.Mirror },
            });
            CollectionAssert.AreEqual(nextLeft, resized.SourceKeys(false).ToArray());
        }

        static void AssertRotation(int[] keys, int count)
        {
            CollectionAssert.AreEquivalent(Enumerable.Range(1, count).ToArray(), keys);
            int direction = (keys[1] - keys[0] + count) % count;
            Assert.IsTrue(direction == 1 || direction == count - 1);
            Assert.IsTrue(keys.Zip(keys.Skip(1)).All(pair => (pair.Second - pair.First + count) % count == direction));
            Assert.AreNotEqual(direction == 1 ? 1 : count, keys[0]);
        }
    }

    /// <summary>通常LNの頭は押下時刻、端は判定時刻です。CN・HCNの両端とタップは判定し、逆シーク・密集・SCROLL再通過でも押下と終端を曲内時刻から復元します。キービームとLNの強調は独立です。</summary>
    [TestMethod]
    public void EffectsRestoreMostRecentDispatchedHitAndNaturalHoldAtSongTime()
    {
        PlaybackDisplayPoint At(double time) => new(time * 2, TimeSpan.FromSeconds(time));
        PlaybackDisplayNote Note(int lane, PlaybackNoteKind kind, double start, double end) => new(lane, kind, At(start), At(end));
        var notes = new List<PlaybackDisplayNote>
        {
            Note(1, PlaybackNoteKind.Long, 0.5, 1.5),
            Note(1, PlaybackNoteKind.Long, 1.75, 2),
            Note(1, PlaybackNoteKind.Normal, 0.85, 0.85),
            Note(2, PlaybackNoteKind.Charge, 0.5, 1.5),
            Note(3, PlaybackNoteKind.HellCharge, 0.5, 1.5),
            Note(4, PlaybackNoteKind.Mine, 0.5, 0.5),
            Note(5, PlaybackNoteKind.Invisible, 0.5, 0.5),
            Note(5, PlaybackNoteKind.Long, 0.6, 0.65),
            Note(6, PlaybackNoteKind.Charge, 1.25, 1),
        };
        notes.AddRange(Enumerable.Range(0, 10_000).Select(i => Note(7, PlaybackNoteKind.Normal, 0.01 + i / 25000d, 0.01 + i / 25000d)));
        notes.Add(Note(7, PlaybackNoteKind.Normal, 0.499, 0.499));
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat7, 120, 120, notes,
            [], [new PlaybackDisplayControl(At(1), PlaybackDisplayControlKind.Scroll, -1)]));
        var frame = new PlaybackChartViewerFrame();
        ReadAt(0.5);
        AssertAt(1, 0, double.PositiveInfinity, held: true);
        AssertAt(2, 0, 0, held: true);
        AssertAt(3, 0, 0, held: true);
        AssertAt(7, 0.001, 0.001);
        CollectionAssert.AreEquivalent(new[] { 1, 2, 3 }, frame.HeldLongs.Select(body => body.Lane).ToArray());
        Assert.IsFalse(frame.Effects.Any(effect => effect.Lane is 4 or 5));

        ReadAt(0.64);
        AssertAt(5, 0.04, double.PositiveInfinity, held: true);
        ReadAt(0.65);
        AssertAt(5, double.PositiveInfinity, 0);
        Assert.IsFalse(frame.HeldLongs.Any(body => body.Lane == 5));

        ReadAt(0.9);
        AssertAt(1, 0.05, 0.05);
        Assert.IsTrue(frame.HeldLongs.Any(body => body.Lane == 1));
        ReadAt(1);
        AssertAt(1, 0.5, 0.15, held: true);
        AssertAt(2, 0.5, 0.5, held: true);
        AssertAt(3, 0.5, 0.5, held: true);
        Assert.IsFalse(frame.Effects.Any(effect => effect.Lane == 7));
        Assert.IsFalse(frame.HeldLongs.Any(body => body.Lane == 6));

        ReadAt(1, PlaybackChartViewerSettings.Default with { HighlightHeldLong = false });
        AssertAt(1, 0.5, 0.15, held: true);
        Assert.IsEmpty(frame.HeldLongs);
        ReadAt(1, PlaybackChartViewerSettings.Default with { ShowKeyBeam = false });
        AssertAt(1, double.PositiveInfinity, 0.15);
        Assert.IsTrue(frame.Effects.All(effect => !effect.IsHeld && double.IsPositiveInfinity(effect.PressAge)));
        CollectionAssert.AreEquivalent(new[] { 1, 2, 3 }, frame.HeldLongs.Select(body => body.Lane).ToArray());

        ReadAt(1.25);
        AssertAt(6, 0, 0);
        Assert.IsFalse(frame.HeldLongs.Any(body => body.Lane == 6));
        ReadAt(1.5);
        AssertAt(1, double.PositiveInfinity, 0);
        AssertAt(2, double.PositiveInfinity, 0);
        AssertAt(3, double.PositiveInfinity, 0);
        Assert.IsEmpty(frame.HeldLongs);
        ReadAt(0.499);
        AssertAt(7, 0, 0);
        Assert.IsEmpty(frame.HeldLongs);
        ReadAt(0.5);
        AssertAt(1, 0, double.PositiveInfinity, held: true);

        void ReadAt(double time, PlaybackChartViewerSettings? settings = null)
            => data.Collect(At(time).Time, 256, 1, settings ?? PlaybackChartViewerSettings.Default, frame);

        void AssertAt(int lane, double press, double hit, bool held = false)
        {
            PlaybackChartViewerEffectAt effect = frame.Effects.Single(effect => effect.Lane == lane);
            Assert.AreEqual(press, effect.PressAge, 1e-8);
            Assert.AreEqual(hit, effect.HitAge, 1e-8);
            Assert.AreEqual(held, effect.IsHeld);
        }
    }

    /// <summary>LR2の逆走後は未配送の打点とCN終端からの判定を抑え、配送済みの頭から始まった自然順のCNは終端時刻まで保持します。</summary>
    [TestMethod]
    public void EffectsIgnoreUndispatchedLr2Points()
    {
        var data = new PlaybackChartViewerData(Load("""
            #BPM 120
            #BPM01 -120
            #LNMODE 2
            #00008:00010000
            #00011:00000000000100000000000000000000
            #00052:01000000000100000000000000000000
            #00053:00000000000100000100000000000000
            """, ".bms", useLr2: true).CreateDisplayData());
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.FromSeconds(0.6), 256, 1, PlaybackChartViewerSettings.Default, frame);
        Assert.IsTrue(frame.Marks.Any(mark => mark.Lane == 1 && mark.Kind == PlaybackChartViewerMarkKind.Normal));
        Assert.AreEqual(2, frame.HeldLongs.Single().Lane);
        PlaybackChartViewerEffectAt held = frame.Effects.Single();
        Assert.AreEqual(2, held.Lane);
        Assert.IsTrue(held.IsHeld);
        Assert.AreEqual(0.6, held.PressAge, 1e-8);
        data.Collect(TimeSpan.FromSeconds(0.625), 256, 1, PlaybackChartViewerSettings.Default, frame);
        Assert.IsEmpty(frame.Effects);
        Assert.IsEmpty(frame.HeldLongs);
        data.Collect(TimeSpan.FromSeconds(0.75), 256, 1, PlaybackChartViewerSettings.Default, frame);
        Assert.IsEmpty(frame.Effects, "未配送のCN始端から保持や押下を開始しません。");
        Assert.IsEmpty(frame.HeldLongs);
    }

    /// <summary>密度は始点のみを数え、縮小時は最大の秒の内訳を選び、音源末端まで無打点区間を残します。</summary>
    [TestMethod]
    public void DensityKeepsExactCountsAndDoesNotMixTheWinningSecond()
    {
        string notes = string.Join(",", Enumerable.Range(0, 1299).Select(y => $$"""{"x":1,"y":{{y}}}""")
            .Concat(Enumerable.Range(4800, 1299).Select(y => $$"""{"x":1,"y":{{y}}}"""))
            .Concat(Enumerable.Range(4800, 10).Select(y => $$"""{"x":8,"y":{{y}}}""")));
        PlaybackChart chart = Load($$"""
            {"info":{"init_bpm":120,"resolution":2400},
             "sound_channels":[{"name":"a.wav","notes":[{{notes}},{"x":8,"y":0},
                {"x":2,"y":1340,"l":3900,"t":3},{"x":0,"y":4800}]}],
             "key_channels":[{"notes":[{"x":3,"y":4800}]}],
             "mine_channels":[{"notes":[{"x":3,"y":4800}]}]}
            """);
        var data = new PlaybackChartViewerData(chart.CreateDisplayData());
        PlaybackChartViewerDensity density = data.Density;
        var twoSeconds = TimeSpan.FromSeconds(2);
        Assert.AreEqual(new PlaybackChartViewerDensityCount(1300, 1), density.GetColumn(twoSeconds, 0, 2));
        Assert.AreEqual(new PlaybackChartViewerDensityCount(1299, 10), density.GetColumn(twoSeconds, 1, 2));
        Assert.AreEqual(new PlaybackChartViewerDensityCount(1299, 10), density.GetColumn(twoSeconds, 0, 1));
        Assert.AreEqual(new PlaybackChartViewerDensityCount(1299, 10), density.GetColumn(TimeSpan.FromSeconds(1.5), 0, 1.25));
        Assert.AreEqual(default(PlaybackChartViewerDensityCount), density.GetColumn(TimeSpan.FromSeconds(4), 3, 4));

        PlaybackChartViewerFrame game = Read(data, PlaybackChartViewerMode.Game, 0, dpi: 2);
        Assert.AreEqual(game.Marks.Count(mark => mark.Lane == 1),
            game.Marks.Where(mark => mark.Lane == 1).Select(mark => Math.Floor(mark.Y * 2)).Distinct().Count());
        Assert.IsTrue(game.Marks.Count(mark => mark.Lane == 1) < 250);
    }

    /// <summary>編集中の有効値を正確に保持し、保存値の欠落と範囲外の項目には既定値を適用します。</summary>
    [TestMethod]
    public void SettingsRetainIndependentSpeedsAndNormalizeInvalidSavedValues()
    {
        var settings = new PlaybackChartViewerSettings
        {
            KeyWidth = double.NaN,
            ScratchWidth = 64,
            ViewHeight = 79,
            NoteWidthPercent = 9,
            JudgmentPercent = 95,
            GameTravelMilliseconds = 2.5,
            TimePixelsPerSecond = 81.25,
            BeatPixelsPerBeat = 48,
            Mode = (PlaybackChartViewerMode)99,
        };
        PlaybackChartViewerSettings normalized = settings.Normalize();
        Assert.AreEqual(22d, normalized.KeyWidth);
        Assert.AreEqual(64d, normalized.ScratchWidth);
        Assert.AreEqual(321d, normalized.ViewHeight);
        Assert.AreEqual(100d, normalized.NoteWidthPercent);
        Assert.AreEqual(95d, normalized.JudgmentPercent);
        Assert.AreEqual(2.5, normalized.GameTravelMilliseconds);
        Assert.AreEqual(81.25, normalized.TimePixelsPerSecond);
        Assert.AreEqual(48d, normalized.BeatPixelsPerBeat);
        Assert.AreEqual(PlaybackChartViewerMode.Game, normalized.Mode);
    }

    /// <summary>bmsonのBPMとSCROLLを同じ実時刻で合成し、正STOPと逆向きの区間だけを実効速度へ反映します。</summary>
    [TestMethod]
    public void DensitySpeedsUseTheAdoptedClockAndCoalesceSimultaneousChanges()
    {
        var data = new PlaybackChartViewerData(Load("""
            {"info":{"init_bpm":120,"resolution":240},
             "bpm_events":[{"y":480,"bpm":240},{"y":1440,"bpm":60},{"y":1440,"bpm":180}],
             "stop_events":[{"y":720,"duration":0},{"y":960,"duration":960}],
             "scroll_events":[{"y":480,"rate":0.5},{"y":1200,"rate":-1},{"y":1440,"rate":1}],
             "sound_channels":[{"name":"a.wav","notes":[{"x":1,"y":1920}]}]}
            """).CreateDisplayData());

        Assert.AreEqual(120d, data.Speeds.StartBpm);
        Assert.AreEqual(120d, data.Speeds.MinimumBpm);
        Assert.AreEqual(240d, data.Speeds.MaximumBpm);
        AssertSpeedChanges(data, (0, 120), (1.5, 0), (2.5, 120), (2.75, -240), (3, 180));
    }

    /// <summary>実採用RANDOM枝でBPMとSCROLLを相殺した区間は一定速度にまとめ、元BPMの範囲は保持します。</summary>
    [TestMethod]
    public void DensitySpeedsUseOnlyTheChosenRandomBranch()
    {
        var data = new PlaybackChartViewerData(Load("""
            #BPM 120
            #RANDOM 1
            #IF 1
            #BPM01 240
            #SCROLL01 0.5
            #00008:00010000
            #000SC:00010000
            #ELSE
            #BPM01 960
            #SCROLL01 -8
            #00008:00010000
            #000SC:00010000
            #ENDIF
            #ENDRANDOM
            #WAV01 beat.wav
            #00111:01
            """, ".bms").CreateDisplayData());
        Assert.AreEqual(120d, data.Speeds.StartBpm);
        Assert.AreEqual(120d, data.Speeds.MinimumBpm);
        Assert.AreEqual(240d, data.Speeds.MaximumBpm);
        AssertSpeedChanges(data, (0, 120));
    }

    /// <summary>LR2風の0起動、特殊STOPとSCROLLの無視、正STOPと逆走を実採用の拍時計と照合します。</summary>
    [TestMethod]
    public void DensitySpeedsUseLr2FirstReachedIntervalsAndReverse()
    {
        PlaybackDisplayData source = Load("""
            #BPM 0
            #BPM01 25
            #BPM02 -50
            #BPM03 100
            #STOP01 -1
            #STOP02 48
            #SCROLL01 0.5
            #WAV01 beat.wav
            #00008:01000203
            #00009:00010002
            #000SC:00010000
            #00111:01
            """, ".bms", useLr2: true).CreateDisplayData();
        var data = new PlaybackChartViewerData(source);
        Assert.AreEqual(25d, data.Speeds.StartBpm);
        Assert.AreEqual(25d, data.Speeds.MinimumBpm);
        Assert.AreEqual(100d, data.Speeds.MaximumBpm);
        AssertSpeedChanges(data, (0, 25), (4.75, -50), (5.95, 0), (6.55, -100));
        Lr2PlaybackClock? clock = source.Lr2Clock;
        Assert.IsNotNull(clock);
        Assert.AreEqual(clock.GetBeatAt(TimeSpan.FromSeconds(5.95)), clock.GetBeatAt(TimeSpan.FromSeconds(6.25)), 1e-9);
        Assert.AreEqual(-0.5d, clock.GetBeatAt(TimeSpan.FromSeconds(5.35)) - clock.GetBeatAt(TimeSpan.FromSeconds(4.75)), 1e-9);
    }

    /// <summary>十進入力の積が同じ区間を一つにまとめ、doubleで区別できる微小な差を残します。</summary>
    [TestMethod]
    [DataRow("1.1", 110d)]
    [DataRow("1.0999999999999999", 109.99999999999999)]
    public void DensitySpeedsDistinguishDecimalProductsFromFloatingPointRounding(string scroll, double expected)
    {
        PlaybackDisplayData source = Load($"""
            #BPM 110
            #BPM01 100
            #SCROLL01 {scroll}
            #00008:0001
            #000SC:0001
            #WAV01 beat.wav
            #00111:01
            """, ".bms").CreateDisplayData();
        var data = new PlaybackChartViewerData(source);
        if (expected == 110)
        {
            AssertSpeedChanges(data, (0, 110));
        }
        else
        {
            AssertSpeedChanges(data, (0, 110), (120d / 110, expected));
        }
    }

    /// <summary>LR2風の冒頭で即上書きされたBPMを、無打鍵時の主BPMにも元BPMの範囲にも使いません。</summary>
    [TestMethod]
    [DataRow("", 120d)]
    [DataRow("#00111:01", 180d)]
    public void Lr2MainBpmWithoutKeysUsesTheFirstAdoptedBpm(string key, double expectedMain)
    {
        PlaybackDisplayData source = Load($"""
            #BPM 0
            #BPM01 120
            #BPM02 180
            #00003:3C
            #00008:01
            #00108:02
            #WAV01 beat.wav
            #00101:01
            {key}
            """, ".bms", useLr2: true).CreateDisplayData();
        Assert.AreEqual(expectedMain, source.MainBpm);
        var data = new PlaybackChartViewerData(source);
        Assert.AreEqual(new PlaybackChartViewerSpeeds(120, expectedMain, 120, 180), data.Speeds);
        AssertSpeedChanges(data, (0, 120), (2, 180));
    }

    private static void AssertSpeedChanges(PlaybackChartViewerData data, params (double Seconds, double Speed)[] expected)
    {
        IReadOnlyList<PlaybackChartViewerSpeedChange> actual = data.Density.SpeedTimeline.Changes;
        Assert.HasCount(expected.Length, actual);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.AreEqual(expected[i].Seconds, actual[i].Start.TotalSeconds, 1e-7);
            Assert.AreEqual(expected[i].Speed, actual[i].Speed);
        }
    }

    private static PlaybackChart Load(string source, string extension = ".bmson", bool useLr2 = false)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("viewer" + extension);
        File.WriteAllText(path, source);
        return useLr2 ? PlaybackChart.Load(path, BmsPlaybackTimingMode.Lr2) : PlaybackChart.Load(path);
    }

    private static PlaybackChartViewerFrame Read(PlaybackChartViewerData data, PlaybackChartViewerMode mode, double seconds, double dpi = 1)
    {
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.FromSeconds(seconds), 256, dpi, CoordinateSettings with { Mode = mode }, frame);
        return frame;
    }

    private static void AssertPositions(PlaybackChartViewerFrame frame, params (int Lane, double Y)[] expected)
    {
        foreach ((int lane, double y) in expected)
        {
            Assert.AreEqual(y, frame.Marks.Single(mark => mark.Lane == lane).Y, 0.0001, $"lane={lane}");
        }
    }
}
