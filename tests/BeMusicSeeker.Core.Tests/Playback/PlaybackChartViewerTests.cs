#nullable enable
using System.Globalization;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Files;
using Ribbit.BMS;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed partial class PlaybackChartViewerTests
{
    // 手計算した譜面上の位置を照合するための条件です。
    private static readonly PlaybackChartViewerSettings CoordinateSettings = PlaybackChartViewerSettings.Default with
    {
        Mode = PlaybackChartViewerMode.Game,
        GameTravelMilliseconds = 500,
        ReferenceBpm = PlaybackChartViewerReferenceBpm.Main,
        TimePixelsPerSecond = 80,
        BeatPixelsPerBeat = 32,
        Skin = PlaybackViewerSkin.Default with { LaneLineThickness = 0, LiftDip = 64 },
    };

    /// <summary>リフトは設定高ではなく実高から引き、縮小時だけ通過距離を1画素に制限します。無効寸法の後の復帰と、演奏以外の尺度不変も検査します。</summary>
    [TestMethod]
    [DataRow(1d)]
    [DataRow(1.25)]
    [DataRow(1.5)]
    public void LiftUsesActualHeightAndPreservesOnePixel(double dpi)
    {
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat7, 120, 120, [Tap(1, 0)], [], []));
        var frame = new PlaybackChartViewerFrame();
        foreach (PlaybackChartViewerMode mode in Enum.GetValues<PlaybackChartViewerMode>())
        {
            PlaybackChartViewerSettings settings = CoordinateSettings with
            {
                Mode = mode,
                Skin = CoordinateSettings.Skin with { ViewHeight = 500, LiftDip = 80, LaneLineThickness = 2 },
            };
            Verify(321, mode == PlaybackChartViewerMode.Game ? 239 : 241);
            Verify(80, 1 / dpi);
            foreach ((double h, double d) in new[] { (0d, dpi), (0.5, dpi), (80, 0d), (80, -1d), (double.NaN, dpi), (80, double.PositiveInfinity) })
            {
                data.Collect(TimeSpan.Zero, h, d, settings, frame);
                Assert.IsFalse(frame.Projection.IsValid);
                Assert.IsEmpty(frame.Marks);
            }
            Verify(321, mode == PlaybackChartViewerMode.Game ? 239 : 241);
            settings = settings with { Skin = settings.Skin with { LiftDip = 1080 } };
            Verify(80, 1 / dpi);
            settings = settings with { Skin = settings.Skin with { LiftDip = 0 } };
            Verify(1080, mode == PlaybackChartViewerMode.Game ? 1078 : 1080);

            void Verify(double height, double judge)
            {
                data.Collect(TimeSpan.Zero, height, dpi, settings, frame);
                Assert.IsTrue(frame.Projection.IsValid);
                Assert.AreEqual(judge, frame.Projection.Judge, 1e-8);
                Assert.AreEqual(Math.Max(1, (int)Math.Floor(judge * dpi)), frame.Projection.Row(frame.Marks.Single().Y));
                Assert.AreEqual(mode switch { PlaybackChartViewerMode.Time => 80, PlaybackChartViewerMode.Beat => 32, _ => judge },
                    frame.Projection.Scale, 1e-8);
            }
        }
    }

    /// <summary>主BPMが120の採用譜面で、STOP中の三方式の打点位置と倍率による距離の変化を照合します。</summary>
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
        var data = new PlaybackChartViewerData(source);
        PlaybackChartViewerFrame game = Read(data, PlaybackChartViewerMode.Game, 1.5);
        AssertPositions(game, (1, 96), (2, 96), (3, 144));
        AssertPositions(Read(data, PlaybackChartViewerMode.Game, 1.75), (1, 96), (2, 96), (3, 144));

        PlaybackChartViewerFrame time = Read(data, PlaybackChartViewerMode.Time, 1.5);
        AssertPositions(time, (1, 142), (2, 132), (3, 127), (7, 242));
        AssertPositions(Read(data, PlaybackChartViewerMode.Time, 1.75), (1, 162), (2, 152), (3, 147));
        AssertPositions(Read(data, PlaybackChartViewerMode.Game, 1.75, rate: 2), (1, 144), (2, 144), (3, 168));
        AssertPositions(Read(data, PlaybackChartViewerMode.Time, 1.75, rate: 2), (1, 177), (2, 172), (3, 169.5));

        PlaybackChartViewerFrame beat = Read(data, PlaybackChartViewerMode.Beat, 1.5);
        AssertPositions(beat, (1, 176), (2, 160), (3, 152), (7, 200));
        AssertPositions(Read(data, PlaybackChartViewerMode.Beat, 1.75), (1, 176), (2, 160), (3, 152));
        AssertPositions(Read(data, PlaybackChartViewerMode.Beat, 1.75, rate: 2), (1, 176), (2, 160), (3, 152));
        double[] measures = beat.Marks.Where(mark => mark.Kind == PlaybackChartViewerMarkKind.Measure)
            .OrderBy(mark => mark.Value).Select(mark => mark.Y).ToArray();
        CollectionAssert.AreEqual(new[] { 256d, 128d, 64d }, measures);

        var shortMeasures = new PlaybackChartViewerData(Load("#BPM 1000000000\n#00012:01\n#00111:01\n", ".bms").CreateDisplayData());
        var atMeasureStart = new PlaybackChartViewerFrame();
        shortMeasures.Collect(TimeSpan.FromTicks(2), 256, 1, CoordinateSettings with { Mode = PlaybackChartViewerMode.Beat }, atMeasureStart);
        AssertPositions(atMeasureStart, (1, 192));
    }

    /// <summary>採用時計の4種類の基準BPMに各再生倍率を掛けたとき、同じ1/4拍が手計算の位置に来ます。</summary>
    [TestMethod]
    [DataRow(1d, 60d, 48d, 120d, 30d)]
    [DataRow(2d, 30d, 24d, 60d, 15d)]
    public void GameTravelTimeUsesTheChosenReferenceBpm(double rate, double start, double main, double minimum, double maximum)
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
            (PlaybackChartViewerReferenceBpm.Start, start),
            (PlaybackChartViewerReferenceBpm.Main, main),
            (PlaybackChartViewerReferenceBpm.Minimum, minimum),
            (PlaybackChartViewerReferenceBpm.Maximum, maximum),
        })
        {
            data.Collect(new PlaybackClockFrame(TimeSpan.Zero, 0, new PlaybackRateTimeline(rate)), 320, 1, PlaybackChartViewerSettings.Default with
            {
                GameTravelMilliseconds = 500,
                ReferenceBpm = reference,
                Skin = PlaybackViewerSkin.Default with { LaneLineThickness = 0, LiftDip = 80 },
            }, frame);
            AssertPositions(frame, (7, 240 - distance));
        }
    }

    /// <summary>
    /// 基準BPMのOFFは譜面のBPMによらずBPM 150と再生倍率を基準にし、大量のSTOPで遅くした超高BPMの譜面でも、
    /// 実際に進んだ拍に比例した位置へノーツを置きます。MAIN等への退避や再生倍率の掛け忘れを検出します。
    /// </summary>
    [TestMethod]
    [DataRow(1d, 38.4, 115.2)]
    [DataRow(2d, 115.2, 153.6)]
    public void GameOffUsesFixedBpmInsteadOfStopDelayedChartBpm(double rate, double atThreeBeats, double atThreeAndHalfBeats)
    {
        // 1/48拍ごとのSTOPは1000000/48拍 × 60/1.2e8秒 = 1/96秒止まり、実際の進行はBPM 120相当になります。
        var data = new PlaybackChartViewerData(Load(
            "#BPM 120000000\n#STOP01 1000000\n#00009:" + string.Concat(Enumerable.Repeat("01", 192)) + "\n#00111:01\n",
            ".bms").CreateDisplayData());
        double moveSeconds = 60d / (120000000d * 48);
        PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default with
        {
            Mode = PlaybackChartViewerMode.Game,
            GameTravelMilliseconds = 500,
            ReferenceBpm = PlaybackChartViewerReferenceBpm.Off,
            Skin = PlaybackViewerSkin.Default with { LaneLineThickness = 0, LiftDip = 64 },
        };
        foreach ((int stop, double expected) in new[] { (144, atThreeBeats), (168, atThreeAndHalfBeats) })
        {
            // j番目のSTOPの中点では、現在拍がj/48拍に止まっています。
            double seconds = stop * (1d / 96 + moveSeconds) + 1d / 192;
            var frame = new PlaybackChartViewerFrame();
            data.Collect(new PlaybackClockFrame(TimeSpan.FromSeconds(seconds), 0, new PlaybackRateTimeline(rate)), 256, 1, settings, frame);
            AssertPositions(frame, (1, expected));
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
        PlaybackChartViewerSettings settings = CoordinateSettings with
        {
            Skin = CoordinateSettings.Skin with
            {
                NoteThickness = 4,
                ShowInvisible = false,
                ShowBpm = true,
                ShowStop = true,
                ShowScroll = true,
                ShowMeasureNumbers = true,
            },
        };
        foreach (PlaybackChartViewerSettings variant in new[]
        {
            settings,
            settings with {
                Skin = settings.Skin with
                {
                    ShowInvisible = true,
                    ShowBpm = false,
                    ShowStop = false,
                    ShowScroll = false,
                    ShowMeasureNumbers = false,
                },
            },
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
    }

    /// <summary>単調な頭の0倍区間では過去の同座標点を除き、以後の点を物理画素行ごとに最初の頭へまとめます。</summary>
    [TestMethod]
    public void GameCollectsMonotoneHeadsInPhysicalRowsAfterStart()
    {
        PlaybackDisplayNote[] notes = new[] { 0.375, 0.5, 0.75, 1, 1 + 1d / 768, 1 + 1d / 384, 1.25, 4 }
            .Select(beat => new PlaybackDisplayNote(1, PlaybackNoteKind.Normal, Point(beat), Point(beat)))
            .ToArray();
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat7, 120, 120, notes, [],
            [new PlaybackDisplayControl(Point(0.25), PlaybackDisplayControlKind.Scroll, 0),
             new PlaybackDisplayControl(Point(1), PlaybackDisplayControlKind.Scroll, 1),
             new PlaybackDisplayControl(Point(2), PlaybackDisplayControlKind.Scroll, 1e308)]));
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.FromSeconds(0.25), 256, 1.25, CoordinateSettings, frame);

        PlaybackChartViewerMarkAt[] heads = frame.Marks.Where(mark => mark.Kind == PlaybackChartViewerMarkKind.Normal).ToArray();
        CollectionAssert.AreEqual(new[] { 0.5, 1 + 1d / 768, 1.25 }, heads.Select(mark => mark.Key.Beat).ToArray());
        Assert.AreEqual(192, heads[0].Y, 0.0001);
        Assert.AreEqual(191.75, heads[1].Y, 0.0001);
        Assert.AreEqual(144, heads[2].Y, 0.0001);

        static PlaybackDisplayPoint Point(double beat) => new(beat, TimeSpan.FromSeconds(beat / 2));
    }

    /// <summary>同時刻の単調な頭は不可視点またはLN終端の拍で打ち切り、手前の頭と上端まで続く保持LNを残します。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void GameCutsMonotoneHeadsAtTheFirstInvisiblePointOrLongTail(bool invisible)
    {
        var heldStart = new PlaybackDisplayPoint(0, TimeSpan.Zero);
        var sharedTime = TimeSpan.FromSeconds(0.25);
        var first = new PlaybackDisplayPoint(0.5, sharedTime);
        var exit = new PlaybackDisplayPoint(1.25, sharedTime);
        var reverse = new PlaybackDisplayPoint(1.5, sharedTime);
        var afterExit = new PlaybackDisplayPoint(2.25, sharedTime);
        PlaybackDisplayNote[] notes =
        [
            new(1, PlaybackNoteKind.Normal, first, first),
            new(1, PlaybackNoteKind.Normal, afterExit, afterExit),
            new(2, PlaybackNoteKind.Long, heldStart, invisible ? afterExit : exit),
        ];
        if (invisible)
        {
            notes = [.. notes, new(3, PlaybackNoteKind.Invisible, exit, exit)];
        }

        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat7, 120, 120, notes, [],
            [new PlaybackDisplayControl(reverse, PlaybackDisplayControlKind.Scroll, -1)]));
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.Zero, 256, 1, CoordinateSettings with
        {
            Skin = CoordinateSettings.Skin with { NoteThickness = 4, HighlightHeldLong = true, ShowInvisible = false },
        }, frame);

        PlaybackChartViewerMarkAt head = frame.Marks.Single(mark => mark.Kind == PlaybackChartViewerMarkKind.Normal);
        Assert.AreEqual(new PlaybackChartViewerKey(sharedTime, 0.5), head.Key);
        Assert.AreEqual(96, head.Y, 0.0001);
        Assert.IsFalse(frame.Marks.Any(mark => mark.Lane == 3));
        CollectionAssert.AreEqual(new[] { new PlaybackChartViewerBody(2, 0, 192) }, frame.HeldLongs);
    }

    /// <summary>単調なPMSの頭を画面端の物理画素行にまとめても、上下端に深く掛かる帯を残し、端に触れるだけの頭は除きます。</summary>
    [TestMethod]
    public void GameKeepsTheVisiblePmsHeadInEachEdgeRow()
    {
        const double height = 256;
        const double bottomY = 259.5;
        const double topY = -0.125;
        PlaybackDisplayNote[] notes = new[] { 260d, 259.875, bottomY, topY, -0.25, -4.125 }
            .Select(y =>
            {
                // 0.5拍まで逆走した後は、演奏座標が元の拍から1を引いた値になります。
                PlaybackDisplayPoint point = Point(1 + (192 - y) / 192);
                return new PlaybackDisplayNote(1, PlaybackNoteKind.Normal, point, point);
            })
            .ToArray();
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Popn9, 120, 120, notes, [],
            [new PlaybackDisplayControl(Point(0), PlaybackDisplayControlKind.Scroll, -1),
             new PlaybackDisplayControl(Point(0.5), PlaybackDisplayControlKind.Scroll, 1)]));
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.Zero, height, 1.25, CoordinateSettings with
        {
            Skin = CoordinateSettings.Skin with { NoteThickness = 4, NoteSkin = PlaybackChartViewerNoteSkin.PopStatic },
        }, frame);

        double[] heads = frame.Marks.Where(mark => mark.Kind == PlaybackChartViewerMarkKind.Normal).Select(mark => mark.Y).ToArray();
        Assert.HasCount(2, heads);
        Assert.AreEqual(bottomY, heads[0], 0.0001);
        Assert.AreEqual(topY, heads[1], 0.0001);

        static PlaybackDisplayPoint Point(double beat) => new(beat, TimeSpan.FromSeconds(beat / 2));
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
        PlaybackChartViewerSettings settings = CoordinateSettings with { TimePixelsPerSecond = 800, Skin = CoordinateSettings.Skin with { LiftDip = 80 } };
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

    /// <summary>指定した数列を画面の左から読み、DP FLIPで左右の元パートを皿・ホイールごと交換します。</summary>
    [TestMethod]
    public void LayoutUsesDestinationOrderAcrossPartFlip()
    {
        PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default with
        {
            Left = new() { Arrangement = PlaybackChartViewerArrangement.Numeric, Keys7 = "1357246" },
            Right = new() { Arrangement = PlaybackChartViewerArrangement.Mirror },
            Playside = PlaybackChartViewerPlayside.P2,
        };
        PlaybackChartViewerLanes single = CreateLayout(PlaybackLaneMode.Beat7, settings);
        CollectionAssert.AreEqual(new[] { 1, 3, 5, 7, 2, 4, 6, 8 }, single.Lanes.Select(lane => lane.Input).ToArray());
        PlaybackChartViewerLanes dual = CreateLayout(PlaybackLaneMode.Beat14, settings with { FlipDouble = true });
        CollectionAssert.AreEqual(new[] { 16, 9, 11, 13, 15, 10, 12, 14, 7, 6, 5, 4, 3, 2, 1, 8 },
            dual.Lanes.Select(lane => lane.Input).ToArray());
        PlaybackChartViewerLanes wheelSingle = CreateLayout(PlaybackLaneMode.Keyboard24, settings);
        CollectionAssert.AreEqual(new[] { 25, 26 }, wheelSingle.Lanes.TakeLast(2).Select(lane => lane.Input).ToArray());
        PlaybackChartViewerLanes wheelDouble = CreateLayout(PlaybackLaneMode.Keyboard48, settings with { FlipDouble = true });
        CollectionAssert.AreEqual(new[] { 51, 52 }, wheelDouble.Lanes.Take(2).Select(lane => lane.Input).ToArray());
        CollectionAssert.AreEqual(new[] { 25, 26 }, wheelDouble.Lanes.TakeLast(2).Select(lane => lane.Input).ToArray());
    }

    private static PlaybackChartViewerLanes CreateLayout(PlaybackLaneMode mode, PlaybackChartViewerSettings settings) =>
        new(new PlaybackChartViewerPlacement(mode, settings), settings);

    /// <summary>5・7・9鍵は連続数字、24鍵はカンマ・空白で指定でき、重複・欠落を拒否して他の鍵数の確定値を維持します。</summary>
    [TestMethod]
    public void NumericSequenceKeepsIndependentKeyCountsAndRejectsInvalidInput()
    {
        var initial = new PlaybackChartViewerSideSettings { Arrangement = PlaybackChartViewerArrangement.Numeric, Keys7 = "1357246" };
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

            if (mode != PlaybackLaneMode.Popn9)
            {
                PlaybackChartViewerPlacement rightRerolled = leftRerolled.Reroll(true, settings.Right);
                CollectionAssert.AreEqual(nextLeft, rightRerolled.SourceKeys(false).ToArray());
                int[] nextRight = rightRerolled.SourceKeys(true).ToArray();
                CollectionAssert.AreNotEqual(right, nextRight);
                CollectionAssert.AreEquivalent(Enumerable.Range(1, count).ToArray(), nextRight);
            }

            PlaybackChartViewerPlacement resized = leftRerolled.WithSettings(settings, settings with
            {
                FlipDouble = true,
                Right = new() { Arrangement = PlaybackChartViewerArrangement.Mirror },
                Skin = settings.Skin with { KeyWidth = 27 },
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

    /// <summary>通常LN・CN・HCNの途中へシークすると保持を復元し、終端へ移動すると解除します。</summary>
    [TestMethod]
    public void LongNotesRestoreTheirHoldAcrossSeek()
    {
        var data = new PlaybackChartViewerData(Load("""
            {"info":{"init_bpm":120,"resolution":240},
             "sound_channels":[{"name":"a.wav","notes":[
               {"x":1,"y":240,"l":480,"t":1},
               {"x":2,"y":240,"l":480,"t":2},
               {"x":3,"y":240,"l":480,"t":3}]}]}
            """).CreateDisplayData());
        var frame = new PlaybackChartViewerFrame();
        PlaybackChartViewerSettings settings = CoordinateSettings with { Skin = CoordinateSettings.Skin with { HighlightHeldLong = true } };

        AssertHeldAt(1, 1, 2, 3);
        AssertHeldAt(1.5);
        AssertHeldAt(0.25);
        AssertHeldAt(0.75, 1, 2, 3);

        void AssertHeldAt(double seconds, params int[] lanes)
        {
            data.Collect(TimeSpan.FromSeconds(seconds), 256, 1, settings, frame);
            CollectionAssert.AreEquivalent(lanes, frame.HeldLongs.Select(body => body.Lane).ToArray());
        }
    }

    /// <summary>LR2の逆走後も未配送の打点は譜面に残ります。配送済みのCN始端からだけ保持と判定が始まり、未配送の点ではコンボは進みません。</summary>
    [TestMethod]
    public void Lr2RestoresHoldAndComboOnlyFromDispatchedPoints()
    {
        PlaybackDisplayData source = Load("""
            #BPM 120
            #BPM01 -120
            #LNMODE 2
            #00008:00010000
            #00011:00000000000100000000000000000000
            #00052:01000000000100000000000000000000
            #00053:00000000000100000100000000000000
            """, ".bms", useLr2: true).CreateDisplayData();
        var data = new PlaybackChartViewerData(source);
        var frame = new PlaybackChartViewerFrame();
        PlaybackChartViewerSettings settings = CoordinateSettings with { Skin = CoordinateSettings.Skin with { HighlightHeldLong = true, ShowJudgmentText = true } };
        PlaybackChartViewerLanes layout = CreateLayout(source.Mode, settings);

        Collect(0);
        Assert.AreEqual(1L, frame.Judgments.Single().Combo);
        Collect(0.6);
        Assert.IsTrue(frame.Marks.Any(mark => mark.Lane == 1 && mark.Kind == PlaybackChartViewerMarkKind.Normal));
        Assert.AreEqual(2, frame.HeldLongs.Single().Lane);
        Collect(0.625);
        Assert.IsEmpty(frame.HeldLongs);
        Assert.IsTrue(frame.Judgments.All(judgment => judgment.Combo == 1),
            "未配送の通常ノートとCNの端点では共有コンボが進みません。");

        void Collect(double seconds) => data.Collect(TimeSpan.FromSeconds(seconds), 256, 1, settings, frame, layout);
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
        Assert.AreEqual(default(PlaybackChartViewerDensityCount), density.GetColumn(TimeSpan.FromSeconds(4), 3, 4));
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

    private static PlaybackChartViewerFrame Read(PlaybackChartViewerData data, PlaybackChartViewerMode mode, double seconds, double rate = 1)
    {
        var frame = new PlaybackChartViewerFrame();
        var playback = new PlaybackClockFrame(TimeSpan.FromSeconds(seconds), 0, new PlaybackRateTimeline(rate));
        data.Collect(playback, 256, 1, CoordinateSettings with { Mode = mode }, frame);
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
