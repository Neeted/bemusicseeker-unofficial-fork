#nullable enable
using System.Globalization;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Files;
using Ribbit.BMS;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class PlaybackChartViewerTests
{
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
        shortMeasures.Collect(TimeSpan.FromTicks(2), 256, 1, PlaybackChartViewerSettings.Default with { Mode = PlaybackChartViewerMode.Beat }, atMeasureStart);
        AssertPositions(atMeasureStart, (1, 192));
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
        PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default;
        foreach (PlaybackChartViewerSettings variant in new[]
        {
            settings,
            settings with { ShowInvisible = true, ShowBpm = false, ShowStop = false, ShowScroll = false, ShowMeasureNumbers = false },
        })
        {
            var game = new PlaybackChartViewerFrame();
            data.Collect(TimeSpan.FromSeconds(0.5), 256, 1, variant, game);
            CollectionAssert.AreEquivalent(new[] { 144d, 192d }, game.Marks.Where(mark => mark.Lane == 1).Select(mark => mark.Y).ToArray());
            AssertPositions(game, (2, -24), (4, 192), (5, 144));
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
        }
    }

    /// <summary>時間・拍の両軸で、枠の外の小節・イベントは太さの半分が届く種類だけ残り、同じ点のノーツは頭の実寸に従います。</summary>
    [TestMethod]
    [DataRow((int)PlaybackChartViewerMode.Time)]
    [DataRow((int)PlaybackChartViewerMode.Beat)]
    public void CenteredLinesReachIntoTheViewAtBothEdges(int axis)
    {
        var data = new PlaybackChartViewerData(Load("""
            {"info":{"init_bpm":120,"resolution":240},
             "lines":[{"y":0},{"y":1920}],"scroll_events":[{"y":1920,"rate":2}],
             "sound_channels":[{"notes":[{"x":1,"y":1920}]}]}
            """).CreateDisplayData());
        var frame = new PlaybackChartViewerFrame();
        PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default with { Mode = (PlaybackChartViewerMode)axis, BeatPixelsPerBeat = 40 };
        // 8拍は4秒、いずれの軸も80 DIP/秒。判定位置192から見た線の中心はそれぞれ−1と261になります。
        foreach ((double seconds, double center) in new[] { (1.5875, -1d), (4.8625, 261d) })
        {
            foreach (bool thickMeasure in new[] { true, false })
            {
                data.Collect(TimeSpan.FromSeconds(seconds), 256, 1, settings with
                {
                    MeasureLineThickness = thickMeasure ? 16 : 1,
                    EventLineThickness = thickMeasure ? 1 : 16,
                }, frame);
                PlaybackChartViewerMarkAt mark = frame.Marks.Single();
                Assert.AreEqual(thickMeasure ? PlaybackChartViewerMarkKind.Measure : PlaybackChartViewerMarkKind.Scroll, mark.Kind);
                Assert.AreEqual(center, mark.Y, 0.0001);
            }
        }
        if (settings.Mode == PlaybackChartViewerMode.Beat)
        {
            data.Collect(TimeSpan.FromSeconds(1.4625), 256, 1, settings with { MeasureLineThickness = 16 }, frame);
            Assert.IsTrue(frame.Grid.Any(line => !line.IsBeat && Math.Abs(line.Y + 1) < 0.0001),
                "7.75拍の補助線は上端から7 DIP見えます。");
        }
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
            var layout = new PlaybackChartViewerLanes(source.Mode, defaults);
            Assert.AreEqual(8, source.Notes.Single().Lane);
            Assert.AreEqual(1d, layout.Lanes.Single(lane => lane.Input == 8).X);
            Assert.AreEqual(0xe04a4a, layout.Lanes.Single(lane => lane.Input == 8).Color);
        }

        var seven = new PlaybackChartViewerLanes(PlaybackLaneMode.Beat7, defaults);
        var fourteen = new PlaybackChartViewerLanes(PlaybackLaneMode.Beat14, defaults);
        var keyboard = new PlaybackChartViewerLanes(PlaybackLaneMode.Keyboard24, defaults);
        var keyboardDouble = new PlaybackChartViewerLanes(PlaybackLaneMode.Keyboard48, defaults);
        Assert.AreEqual(144d, seven.Width);
        Assert.AreEqual(305d, fourteen.Width);
        Assert.AreEqual(256d, keyboard.Width);
        Assert.AreEqual(511d, keyboardDouble.Width);
        Assert.AreEqual(18d, fourteen.Bands.Single(band => band.Color == 0x808080).Width);
        Assert.AreEqual(274d, fourteen.Lanes.Single(lane => lane.Input == 16).X);
        Assert.AreEqual(1d, keyboard.Lanes.Single(lane => lane.Input == 25).X);
        Assert.AreEqual(1d, keyboard.Lanes.Single(lane => lane.Input == 26).X);
        Assert.AreEqual(32d, keyboard.Lanes.Single(lane => lane.Input == 1).X);
        Assert.AreEqual(40d, keyboard.Lanes.Single(lane => lane.Input == 2).X);
        Assert.AreEqual(48d, keyboard.Lanes.Single(lane => lane.Input == 3).X);
        Assert.AreEqual(0x505050, seven.Lanes.Single(lane => lane.Input == 1).BodyColor);
        PlaybackChartViewerSettings narrower = defaults with { NoteWidthPercent = 60 };
        PlaybackChartViewerLane key = seven.Lanes.Single(lane => lane.Input == 1);
        Assert.AreEqual(9d, key.NoteWidth(narrower));
        Assert.AreEqual(3d, key.NoteX(narrower) - key.X);

        PlaybackDisplayData pms = Load("#BPM 120\n#00022:01\n", ".pms").CreateDisplayData();
        Assert.AreEqual(6, pms.Notes.Single().Lane);
        Assert.AreEqual(0x30b9f9, new PlaybackChartViewerLanes(pms.Mode, defaults).Lanes[5].Color);
        Assert.AreEqual(0xff6c6c, new PlaybackChartViewerLanes(PlaybackLaneMode.Popn5, defaults).Lanes[^1].Color);

        PlaybackDisplayData unsupported = Load("""
            {"info":{"init_bpm":120,"mode_hint":"unknown"},
             "sound_channels":[{"name":"a.wav","notes":[{"x":1,"y":0}]}]}
            """).CreateDisplayData();
        Assert.IsFalse(new PlaybackChartViewerData(unsupported).IsSupported);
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
        Assert.AreEqual(15d, normalized.KeyWidth);
        Assert.AreEqual(64d, normalized.ScratchWidth);
        Assert.AreEqual(256d, normalized.ViewHeight);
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
        data.Collect(TimeSpan.FromSeconds(seconds), 256, dpi, PlaybackChartViewerSettings.Default with { Mode = mode }, frame);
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
