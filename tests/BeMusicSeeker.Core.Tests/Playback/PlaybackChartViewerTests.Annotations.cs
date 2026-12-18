#nullable enable
using System.Globalization;
using System.Text;
using BeMusicSeeker.Models;
using Ribbit.BMS;
using Kind = BeMusicSeeker.Models.PlaybackChartViewerMarkKind;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaybackChartViewerTests
{
    // 1 DIPを1/64拍・1/64秒とし、12 DIPの間隔を誤差なく比べられる条件です。
    // 判定線を下端に置き、再生位置0ではY = 256 - DIP位置になります。
    private const double AnnotationBase = 120;
    private const double AnnotationHeight = 256;

    private static readonly PlaybackChartViewerSettings AnnotationSettings = PlaybackChartViewerSettings.Default with
    {
        Mode = PlaybackChartViewerMode.Beat,
        TimePixelsPerSecond = 64,
        BeatPixelsPerBeat = 64,
        GameTravelMilliseconds = 4000,
        ReferenceBpm = PlaybackChartViewerReferenceBpm.Main,
        Skin = PlaybackViewerSkin.Default with { LaneLineThickness = 0, LiftDip = 0 },
    };

    /// <summary>
    /// 種類ごとに優先の高い順で、譜面の先頭から直前の注記より12 DIP以上進んだ最初の注記を配置し、優先の高い注記と12 DIP未満なら譲ります。
    /// 区間の代表で間引いて12 DIP弱の間隔の連なりを全滅させる誤り、配置されなかった注記にも譲る誤り、上を残す誤り、左右を混ぜる誤りを検出します。
    /// </summary>
    /// <param name="input">種類（M: 小節、C: SCROLL、S: STOP、B: BPM）と、基準位置からのDIPです。</param>
    /// <param name="expected">表示する行の、配置した点です。</param>
    [TestMethod]
    [DataRow("S+1 S+11 S+13", "S+1 S+13", DisplayName = "同じ種類は先頭から詰める")]
    [DataRow("S+0 S+11.5 S+23 S+34.5 S+46", "S+0 S+23 S+46", DisplayName = "12 DIP弱の間隔でも一つおきに並べる")]
    [DataRow("S+3 C+13", "C+13", DisplayName = "下にあるSTOPもSCROLLに譲る")]
    [DataRow("C+13 S+23", "C+13", DisplayName = "上にあるSTOPもSCROLLに譲る")]
    [DataRow("M+12 C+23", "M+12", DisplayName = "SCROLLは小節に譲る")]
    [DataRow("S+11 M+13", "M+13", DisplayName = "下にあるSTOPは小節に譲る")]
    [DataRow("M+11 S+13", "M+11", DisplayName = "上にあるSTOPは小節に譲る")]
    [DataRow("M+11 M+13", "M+11", DisplayName = "近い小節どうしは先を残す")]
    [DataRow("M+12 M+24", "M+12 M+24", DisplayName = "ちょうど12 DIPなら両方を表示する")]
    [DataRow("S+11 C+13 M+24", "S+11 M+24", DisplayName = "配置されなかったSCROLLにはSTOPが譲らない")]
    [DataRow("M+0 S+6 S+12 S+18 C+24 S+30 S+36", "M+0 S+12 C+24 S+36", DisplayName = "優先の高い注記の隙間を詰める")]
    [DataRow("S+0 M+8 S+15 S+20", "M+8 S+20", DisplayName = "譲った後は優先の高い注記から12 DIP先で探す")]
    [DataRow("B+11 B+13 S+11 M+13", "M+13 B+11", DisplayName = "左右は独立に詰める")]
    public void AnnotationsArePlacedFromTheChartStartByPriority(string input, string expected)
    {
        PlaybackChartViewerData data = CreateAnnotationData(input);
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.Zero, AnnotationHeight, 1, AnnotationSettings, frame);

        Assert.AreEqual(expected, DescribeAnnotations(frame));
        CollectionAssert.IsSubsetOf(input.Split(' ').Where(token => token[0] != 'B').Select(MarkKindOf).Distinct().ToArray(),
            frame.Marks.Select(mark => mark.Kind).Distinct().ToArray(), "間引いた注記の短線は残します。");
    }

    /// <summary>標準演奏の一定尺度で実Yがちょうど12 DIPのSCROLLを残します。同種、優先の低いSTOP、実Yが12 DIP未満の場合を分けて照合します。</summary>
    [TestMethod]
    [DataRow("0.5", false, true)]
    [DataRow("0.499999999999999", false, false)]
    [DataRow("0.5", true, true)]
    [DataRow("0.499999999999999", true, false)]
    public void StandardGameAnnotationsKeepTwelveDipAtACompensatedBoundary(string multiplier, bool stop, bool separated)
    {
        string second = stop ? "#00009:00000000000001000000" : "#000SC:00000000000002000000";
        var data = new PlaybackChartViewerData(Load($"""
            #BPM 120
            #SCROLL01 {multiplier}
            #SCROLL02 2
            #STOP01 48
            #000SC:00000000010000000000
            {second}
            #00011:01
            """, ".bms").CreateDisplayData());
        var frame = new PlaybackChartViewerFrame();
        PlaybackChartViewerSettings settings = AnnotationSettings with
        {
            Mode = PlaybackChartViewerMode.Game,
            GameTravelMilliseconds = 2000,
        };
        foreach (double dpi in new[] { 1d, 1.25 })
        {
            data.Collect(TimeSpan.Zero, 120, dpi, settings, frame);
            Assert.IsFalse(frame.Projection.Interpolating);
            PlaybackChartViewerMarkAt[] marks = [.. frame.Marks.Where(mark => mark.Kind is PlaybackChartViewerMarkKind.Scroll or PlaybackChartViewerMarkKind.Stop).OrderBy(mark => mark.Key)];
            Assert.HasCount(2, marks);
            Assert.AreEqual(72d, marks[0].Y);
            if (separated)
            {
                Assert.AreEqual(60d, marks[1].Y);
            }
            else
            {
                Assert.IsLessThan(12d, marks[0].Y - marks[1].Y);
            }

            double[] labels = [.. frame.Annotations.Where(row => row.Scroll != null || !row.IsRight && row.BpmOrStop != null).Select(row => row.Y).OrderDescending()];
            CollectionAssert.AreEqual(separated ? new[] { 72d, 60d } : new[] { 72d }, labels);
        }
    }

    /// <summary>
    /// 12 DIP弱で落ちた2番目のSCROLLには、次のSTOPも同位置の3番目のSCROLLも譲りません。
    /// 正負のSPで12 DIPちょうどの採用と未満の棄却を区別し、短線や他の候補を巻き添えにしないことを確かめます。
    /// </summary>
    [TestMethod]
    [DataRow(1, "0.499999999999999", "2e-15", false, 2, DisplayName = "最初のSCからSTOPまでちょうど12 DIP")]
    [DataRow(1, "0.499999999999999", "2e-15", true, 2, DisplayName = "同種の次のSCとSTOPを同じ行に置く")]
    [DataRow(1, "1.2", "0.25", false, 2, DisplayName = "12分割のSCからSTOPまで14.5 DIP")]
    [DataRow(1, "0.5", "2e-15", false, 1, DisplayName = "2番目のSCまでちょうど12 DIPなら優先")]
    [DataRow(1, "0.499999999999999", "1e-16", false, 0, DisplayName = "STOPまで12 DIP未満")]
    [DataRow(-1, "0.499999999999999", "2e-15", false, 2, DisplayName = "負SPでSTOPまでちょうど12 DIP")]
    [DataRow(-1, "0.5", "2e-15", false, 1, DisplayName = "負SPで2番目のSCまでちょうど12 DIP")]
    public void GameAnnotationsSkipRejectedBlockers(int speed, string first, string second, bool thirdScroll, int last)
    {
        // 短線を時刻順にSC1・SC2・STOPと数え、最後に採る添字が0ならSC1だけです。
        string scroll = first == "1.2" ? "000000000001020000000000" : thirdScroll ? "00000000010002030000" : "00000000010002000000";
        string stop = first == "1.2" ? "000000000000000100000000" : "00000000000000010000";
        var data = new PlaybackChartViewerData(Load($"""
            #BPM 120
            #SPEED01 {speed}
            #SCROLL01 {first}
            #SCROLL02 {second}
            #SCROLL03 2
            #STOP01 48
            #000SP:01
            #000SC:{scroll}
            #00009:{stop}
            #00011:01
            """, ".bms").CreateDisplayData());
        int lift = speed < 0 ? 120 : 0;
        PlaybackChartViewerSettings settings = DrawSettings with
        {
            Skin = DrawSettings.Skin with { ShowMeasureNumbers = false, LiftDip = lift },
        };
        var frame = new PlaybackChartViewerFrame();
        foreach (double dpi in new[] { 1d, 1.25 })
        {
            data.Collect(TimeSpan.Zero, 120 + lift, dpi, settings, frame);
            Assert.AreEqual(30d * speed, frame.Projection.Scale);
            PlaybackChartViewerMarkAt[] lines = [.. frame.Marks.Where(mark => mark.Kind is Kind.Scroll or Kind.Stop).OrderBy(mark => mark.Key)];
            CollectionAssert.AreEqual(new[] { Kind.Scroll, Kind.Scroll, Kind.Stop }, lines.Select(mark => mark.Kind).ToArray());
            double gap = Math.Abs(lines[0].Y - lines[1].Y);
            Assert.AreEqual(last == 1 ? 0 : -1, gap.CompareTo(12d));
            double stopGap = Math.Abs(lines[0].Y - lines[2].Y);
            if (last == 2)
            {
                Assert.AreEqual(first == "1.2" ? 14.5 : 12d, stopGap);
            }
            else if (last == 0)
            {
                Assert.IsLessThan(12d, stopGap);
            }

            var expected = new List<PlaybackChartViewerAnnotationAt> { new(false, lines[0].Y, lines[0].Key, null, lines[0].Value, null) };
            if (last != 0)
            {
                expected.Add(new(false, lines[last].Y, lines[last].Key, null, last == 1 ? lines[1].Value : thirdScroll ? 2 : null,
                    last == 2 ? 0.5 : null));
            }
            CollectionAssert.AreEqual(expected, frame.Annotations);
            PlaybackChartViewerAnnotationLayout? layout = frame.AnnotationLayout;
            data.Collect(TimeSpan.FromSeconds(0.1), 120 + lift, dpi, settings, frame);
            data.Collect(TimeSpan.Zero, 120 + lift, dpi, settings, frame);
            Assert.AreSame(layout, frame.AnnotationLayout);
            CollectionAssert.AreEqual(expected, frame.Annotations);
        }
    }

    /// <summary>
    /// 負SPの下端と正SPの上端で、積算の残差を含むBPMを実Yが端に一致すれば表示し、外なら隠します。
    /// 先に画面内まで進めてから巻き戻しても、初回と同じ短線・文字になり、逆変換の丸めで文字だけ欠けないことを検出します。
    /// </summary>
    [TestMethod]
    [DataRow(-1, "1.5", 0)]
    [DataRow(-1, "1", 0)]
    [DataRow(-1, "1.4999", 1)]
    [DataRow(-1, "1.5001", -1)]
    [DataRow(1, "4", 0)]
    [DataRow(1, "3.9999", 1)]
    [DataRow(1, "4.0001", -1)]
    public void GameAnnotationsMatchAtProjectedEdgesAfterRewind(int speed, string scroll, int inside)
    {
        // 4分割だけ残差なし、5分割は拍0.8で倍率を変え、拍1.6のBPMを画面端の内側・ちょうど・外側へ置きます。
        var data = new PlaybackChartViewerData(Load($"""
            #BPM 120
            #BPM01 150
            #SPEED01 {speed}
            #SCROLL01 {scroll}
            #000SP:01
            #000SC:{(scroll == "1" ? "00010000" : "0001000000")}
            #00008:{(scroll == "1" ? "00000100" : "0000010000")}
            #00011:0101000000
            """, ".bms").CreateDisplayData());
        PlaybackChartViewerFrame fresh = Project(data, PlaybackChartViewerDrawStyle.Standard);
        PlaybackChartViewerFrame reused = Project(data, PlaybackChartViewerDrawStyle.Standard, 0.1);
        PlaybackChartViewerAnnotationLayout? layout = reused.AnnotationLayout;
        Assert.IsTrue(reused.Annotations.Any(row => row.IsRight && row.BpmOrStop == 150));
        Project(data, PlaybackChartViewerDrawStyle.Standard, frame: reused);
        Assert.AreSame(layout, reused.AnnotationLayout);
        CollectionAssert.AreEqual(fresh.Marks, reused.Marks);
        Assert.AreEqual(64d * speed, fresh.Projection.Scale);
        PlaybackChartViewerMarkAt[] lines = [.. fresh.Marks.Where(mark => mark.Kind == Kind.Bpm && mark.Value == 150)];
        // 下端直下は線の厚みだけが見え、上端を越えた場合は短線も見えません。
        Assert.HasCount(speed > 0 && inside < 0 ? 0 : 1, lines);
        if (lines.Length > 0)
        {
            Assert.AreEqual(inside, Math.Sign(speed < 0 ? 384 - lines[0].Y : lines[0].Y));
        }
        PlaybackChartViewerAnnotationAt[] bpms = [.. fresh.Annotations.Where(row => row.IsRight)];
        Assert.HasCount(inside >= 0 ? 1 : 0, bpms);
        if (inside >= 0)
        {
            Assert.AreEqual(new PlaybackChartViewerAnnotationAt(true, lines[0].Y, lines[0].Key, null, null, 150), bpms[0]);
        }
        CollectionAssert.AreEqual(fresh.Annotations, reused.Annotations);
    }

    /// <summary>
    /// 2の累乗でない尺度で、優先の高い注記からちょうど12 DIP上にある注記を両立させ、近い注記を飛ばした後もその位置で探し直します。
    /// 重なりの判定と次の探索位置を別の式で丸め、同じ候補を探し直し続けて描画が返らない誤りを検出します。
    /// </summary>
    [TestMethod]
    [DataRow(36d)]
    [DataRow(72d)]
    [DataRow(144d)]
    public void AnnotationsPlacedExactlyTwelveDipAboveAHigherOneWithAnyScale(double pixelsPerBeat)
    {
        double gap = 12 / pixelsPerBeat;
        var measures = new List<PlaybackMeasureLine>();
        var controls = new List<PlaybackDisplayControl>();
        for (int i = 0; i < 64; i++)
        {
            double beat = i * 4;
            measures.Add(new PlaybackMeasureLine(i, BeatPoint(beat)));
            controls.Add(new PlaybackDisplayControl(BeatPoint(beat + gap / 2), PlaybackDisplayControlKind.Scroll, 1));
            controls.Add(new PlaybackDisplayControl(BeatPoint(beat + gap), PlaybackDisplayControlKind.Stop, 0));
        }

        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat7, 60, 60, [], measures, controls));
        var frame = new PlaybackChartViewerFrame();
        // 各位置で小節が判定線から半拍上に来ます。
        foreach (double seconds in new[] { 3.5, 63.5, 199.5, 251.5 })
        {
            data.Collect(TimeSpan.FromSeconds(seconds), AnnotationHeight, 1, AnnotationSettings with
            {
                BeatPixelsPerBeat = pixelsPerBeat,
                Skin = AnnotationSettings.Skin with { ShowScroll = false },
            }, frame);
            PlaybackChartViewerAnnotationAt[] rows = [.. frame.Annotations.OrderBy(row => row.Key)];
            PlaybackChartViewerAnnotationAt[] measuresInView = [.. rows.Where(row => row.Measure != null && row.Y >= 13)];
            Assert.IsNotEmpty(measuresInView);
            foreach (PlaybackChartViewerAnnotationAt measure in measuresInView)
            {
                Assert.IsTrue(rows.Any(row => row.Measure == null && row.BpmOrStop != null
                        && Math.Abs(row.Key.Beat - (measure.Key.Beat + gap)) < 1e-9),
                    $"小節の12 DIP上のSTOPを表示します。beat={measure.Key.Beat}, seconds={seconds}");
            }
        }

        frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.FromSeconds(100), AnnotationHeight, 1, AnnotationSettings with { BeatPixelsPerBeat = pixelsPerBeat }, frame);
        Assert.IsTrue(frame.Annotations.Any(row => row.Measure != null), "SCROLLを含めても描画を終えます。");
    }

    /// <summary>
    /// 配置した注記と同じ時刻・拍にある優先の低い左の注記を同じ行へまとめ、近くの別の点はまとめず表示しません。
    /// </summary>
    [TestMethod]
    public void LeftAnnotationsMergeLowerPriorityValuesAtTheSameTimeAndBeat()
    {
        PlaybackChartViewerData data = CreateAnnotationData("M+0 C+0 S+0 S+1 C+48 S+48 S+49");
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.Zero, AnnotationHeight, 1, AnnotationSettings, frame);

        PlaybackChartViewerAnnotationAt[] rows = [.. frame.Annotations.OrderBy(row => row.Key)];
        Assert.HasCount(2, rows);
        Assert.AreEqual((120, (double?)120.5, (double?)120.25), (rows[0].Measure, rows[0].Scroll, rows[0].BpmOrStop));
        Assert.AreEqual(((int?)null, (double?)168.5, (double?)168.25), (rows[1].Measure, rows[1].Scroll, rows[1].BpmOrStop));
        foreach (PlaybackChartViewerAnnotationAt row in rows)
        {
            Assert.IsFalse(row.IsRight);
            Assert.AreEqual(frame.Projection.Row(frame.Projection.Y(row.Key.Beat)), frame.Projection.Row(row.Y), "線と同じ行へ揃えます。");
        }
    }

    /// <summary>演奏軸で同じ座標に並ぶ点は、時刻・拍の小さい小節番号を配置し、同じ座標の別の点はまとめません。</summary>
    [TestMethod]
    public void GameAnnotationsPlaceTheEarlierPointAtTheSamePosition()
    {
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat7, 60, 60, [],
            [new PlaybackMeasureLine(2, BeatPoint(1.25)), new PlaybackMeasureLine(3, BeatPoint(1.75))],
            [new PlaybackDisplayControl(BeatPoint(1), PlaybackDisplayControlKind.Scroll, 0),
             new PlaybackDisplayControl(BeatPoint(1.5), PlaybackDisplayControlKind.Stop, 0),
             new PlaybackDisplayControl(BeatPoint(2), PlaybackDisplayControlKind.Scroll, 1)]));
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.Zero, AnnotationHeight, 1, AnnotationSettings with { Mode = PlaybackChartViewerMode.Game }, frame);

        PlaybackChartViewerAnnotationAt row = frame.Annotations.Single(row => row.Key.Beat > 1 && row.Key.Beat < 2);
        Assert.AreEqual((2, (double?)null, (double?)null), (row.Measure, row.BpmOrStop, row.Scroll));
    }

    /// <summary>画面の上下端の外に配置した小節にも、端の内側の近いSTOPが譲ります。画面端を起点に詰める誤りを検出します。</summary>
    [TestMethod]
    [DataRow("Beat", true)]
    [DataRow("Beat", false)]
    [DataRow("Time", true)]
    [DataRow("Time", false)]
    public void AnnotationsJudgeNeighborsOutsideTheVisibleEdges(string modeName, bool top)
    {
        PlaybackChartViewerMode mode = Enum.Parse<PlaybackChartViewerMode>(modeName);
        // 上端は再生位置のDIP + 256、下端は再生位置のDIPです。端をDIP 600に置き、小節を外側、STOPを内側の10 DIP離れた位置に置きます。
        PlaybackChartViewerData data = CreateAnnotationData(top ? "M+485 S+475" : "M+475 S+485");
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.FromSeconds((top ? 600 - AnnotationHeight : 600) / 64), AnnotationHeight, 1,
            AnnotationSettings with { Mode = mode }, frame);

        Assert.AreEqual(1, frame.Marks.Count(mark => mark.Kind == PlaybackChartViewerMarkKind.Stop), "STOPの短線は画面内にあります。");
        Assert.IsEmpty(frame.Annotations);
    }

    /// <summary>オフにした種類は候補から外し、抑えていた注記を表示します。小節番号をオフにしても小節線は残します。</summary>
    [TestMethod]
    [DataRow("measure", "M+13 S+11", "S+11")]
    [DataRow("scroll", "C+13 S+11 M+48 C+48", "S+11 M+48")]
    [DataRow("stop", "M+0 S+0", "M+0")]
    [DataRow("bpm", "B+0 M+0", "M+0")]
    public void AnnotationOffSettingsRemoveCandidatesBeforeThinning(string off, string input, string expected)
    {
        PlaybackChartViewerSettings settings = off switch
        {
            "measure" => AnnotationSettings with { Skin = AnnotationSettings.Skin with { ShowMeasureNumbers = false } },
            "scroll" => AnnotationSettings with { Skin = AnnotationSettings.Skin with { ShowScroll = false } },
            "stop" => AnnotationSettings with { Skin = AnnotationSettings.Skin with { ShowStop = false } },
            _ => AnnotationSettings with { Skin = AnnotationSettings.Skin with { ShowBpm = false } },
        };
        var frame = new PlaybackChartViewerFrame();
        CreateAnnotationData(input).Collect(TimeSpan.Zero, AnnotationHeight, 1, settings, frame);

        Assert.AreEqual(expected, DescribeAnnotations(frame));
        Assert.IsTrue(frame.Annotations.All(row => off switch
        {
            "measure" => row.Measure == null,
            "scroll" => row.Scroll == null,
            "stop" => row.BpmOrStop == null,
            _ => !row.IsRight,
        }));
        if (off == "measure")
        {
            Assert.IsTrue(frame.Marks.Any(mark => mark.Kind == PlaybackChartViewerMarkKind.Measure), "小節線は残します。");
        }
    }

    /// <summary>
    /// 演奏軸で判定線を過ぎた小節と上端の打切りより先の小節は描きませんが、配置には残り、近いSTOPは譲ったままです。
    /// 描かない点を配置から外して譲っていた注記を出す誤りと、判定線から配置を始める誤りを、新しいフレームでも検出します。
    /// </summary>
    [TestMethod]
    public void GameAnnotationsKeepUndrawnPointsInPlacement()
    {
        PlaybackChartViewerData data = CreateAnnotationData("M+11 S+19", stopSeconds: 0);
        // 判定線を画面の下端より上に置き、通過した小節が画面内に残る条件にします。尺度は48 DIP/拍です。
        PlaybackChartViewerSettings settings = AnnotationSettings with { Mode = PlaybackChartViewerMode.Game, Skin = AnnotationSettings.Skin with { LiftDip = 64 } };
        var frame = new PlaybackChartViewerFrame();

        data.Collect(TimeSpan.FromSeconds(1), AnnotationHeight, 1, settings, frame);
        Assert.AreEqual("M+11", DescribeAnnotations(frame));

        var passed = TimeSpan.FromSeconds(134.4 / 64);
        data.Collect(passed, AnnotationHeight, 1, settings, frame);
        Assert.AreEqual(string.Empty, DescribeAnnotations(frame));
        var fresh = new PlaybackChartViewerFrame();
        data.Collect(passed, AnnotationHeight, 1, settings, fresh);
        double passedY = fresh.Projection.Y(131d / 64);
        Assert.IsTrue(passedY > fresh.Projection.Judge && passedY < AnnotationHeight, "通過した小節は判定線より下の画面内にあります。");
        Assert.AreEqual(string.Empty, DescribeAnnotations(fresh), "判定線から配置を始めません。");
        Assert.IsTrue(fresh.Marks.Any(mark => mark.Kind == PlaybackChartViewerMarkKind.Stop), "STOPの短線は描きます。");

        // 逆走で戻る y=1320 の小節は打切りより先で描きませんが、画面内の同じ高さにあり、打切り前のSTOPはそれに譲ります。
        PlaybackChart chart = Load("""
            {"info":{"init_bpm":120,"resolution":240},
             "lines":[{"y":0},{"y":1320},{"y":2400}],
             "stop_events":[{"y":372,"duration":1}],
             "scroll_events":[{"y":360,"rate":-1},{"y":600,"rate":1},{"y":1080,"rate":-1}],
             "sound_channels":[{"name":"a.wav","notes":[{"x":1,"y":300}]}],
             "key_channels":[{"name":"hidden.wav","notes":[{"x":3,"y":1020}]}]}
            """);
        var reverse = new PlaybackChartViewerData(chart.CreateDisplayData());
        var cutoff = new PlaybackChartViewerFrame();
        // 逆走の始点のSCROLLもSTOPの近くにあるため、小節だけが譲る先になるよう外します。
        reverse.Collect(TimeSpan.FromSeconds(0.5), 256, 1, CoordinateSettings with { Skin = CoordinateSettings.Skin with { ShowScroll = false } }, cutoff);
        Assert.AreEqual(1, cutoff.Marks.Count(mark => mark.Kind == PlaybackChartViewerMarkKind.Stop), "STOPの短線は画面内に描きます。");
        Assert.IsFalse(cutoff.Marks.Any(mark => mark.Kind == PlaybackChartViewerMarkKind.Measure && mark.Y > 0 && mark.Y < 192),
            "打切りより先の小節線は描きません。");
        Assert.IsFalse(cutoff.Annotations.Any(row => row.BpmOrStop != null || row.Measure != null), "近いSTOPは打切りより先の小節に譲ります。");
    }

    /// <summary>
    /// 逆走で同じ高さに来るSCROLLは、譲っていた小節が通過済みになれば補います。
    /// 既に読める行と短線を保ち、通過・巻戻し・DPIによって同じ条件の結果が変わらないことを確認します。
    /// </summary>
    [TestMethod]
    public void GameAnnotationsFillVacancyAfterPassingAMeasure()
    {
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat7, 60, 60, [],
            [new PlaybackMeasureLine(1, BeatPoint(1))],
            [new PlaybackDisplayControl(BeatPoint(2), PlaybackDisplayControlKind.Scroll, -1),
             new PlaybackDisplayControl(BeatPoint(3), PlaybackDisplayControlKind.Scroll, 2)]));
        PlaybackChartViewerSettings settings = AnnotationSettings with { Mode = PlaybackChartViewerMode.Game, Skin = AnnotationSettings.Skin with { LiftDip = 64 } };
        var frame = new PlaybackChartViewerFrame();

        data.Collect(TimeSpan.FromSeconds(1), 320, 1, settings, frame);
        CollectionAssert.AreEqual(new (double Beat, double Y, int? Measure, double? Scroll)[] { (1, 256, 1, null), (2, 192, null, -1) }, Rows(frame));

        var folded = TimeSpan.FromSeconds(1.5);
        data.Collect(folded, 320, 1, settings, frame);
        (double Beat, double Y, int? Measure, double? Scroll)[] expected = [(2, 224, null, -1), (3, 288, null, 2)];
        CollectionAssert.AreEqual(expected, Rows(frame));
        CollectionAssert.AreEqual(new[] { 224d, 288d },
            frame.Marks.Where(mark => mark.Kind == PlaybackChartViewerMarkKind.Scroll).Select(mark => mark.Y).Order().ToArray());

        data.Collect(TimeSpan.FromSeconds(3.25), 320, 1, settings, frame);
        Assert.IsEmpty(frame.Annotations);
        data.Collect(folded, 320, 1.25, settings, frame);
        CollectionAssert.AreEqual(expected, Rows(frame));
        var fresh = new PlaybackChartViewerFrame();
        data.Collect(folded, 320, 1.25, settings, fresh);
        CollectionAssert.AreEqual(Rows(fresh), Rows(frame));

        data.Collect(folded, 320, 1, settings with { Skin = settings.Skin with { ShowScroll = false } }, frame);
        Assert.IsEmpty(frame.Annotations);
        Assert.IsFalse(frame.Marks.Any(mark => mark.Kind == PlaybackChartViewerMarkKind.Scroll));

        static (double Beat, double Y, int? Measure, double? Scroll)[] Rows(PlaybackChartViewerFrame current)
            => current.Annotations.OrderBy(row => row.Key).Select(row => (row.Key.Beat, row.Y, row.Measure, row.Scroll)).ToArray();
    }

    /// <summary>
    /// 逆走で上端の打切りより先にある小節へ譲ったSCROLLを補います。打切り後のSCROLLは本来の位置が画面内でも補いません。
    /// 左のSTOPとの12 DIP境界および右のBPMから独立した配置を確認します。
    /// </summary>
    /// <param name="gap">画面内に残るSTOPとSCROLLの間隔（DIP）です。</param>
    /// <param name="fills">STOPの位置を保ったままSCROLLを補えるかです。</param>
    [TestMethod]
    [DataRow(8, false)]
    [DataRow(12, true)]
    public void GameAnnotationsFillOnlyBeforeCutoffAndAtClearSpacing(int gap, bool fills)
    {
        double stop = 1 - gap / 64d;
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat7, 60, 60, [],
            [new PlaybackMeasureLine(10, BeatPoint(9.9375))],
            [new PlaybackDisplayControl(BeatPoint(stop), PlaybackDisplayControlKind.Stop, 0),
             new PlaybackDisplayControl(BeatPoint(1), PlaybackDisplayControlKind.Bpm, 60),
             new PlaybackDisplayControl(BeatPoint(1), PlaybackDisplayControlKind.Scroll, 2),
             new PlaybackDisplayControl(BeatPoint(4), PlaybackDisplayControlKind.Scroll, -1),
             new PlaybackDisplayControl(BeatPoint(8), PlaybackDisplayControlKind.Scroll, -1),
             new PlaybackDisplayControl(BeatPoint(10), PlaybackDisplayControlKind.Scroll, 1)]));
        PlaybackChartViewerSettings settings = AnnotationSettings with { Mode = PlaybackChartViewerMode.Game, Skin = AnnotationSettings.Skin with { LiftDip = 64 } };
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.FromSeconds(0.5), 320, 1, settings, frame);

        PlaybackChartViewerMarkAt line = frame.Marks.Single(mark => mark.Kind == PlaybackChartViewerMarkKind.Scroll);
        Assert.AreEqual(1d, line.Key.Beat);
        Assert.AreEqual(224d, line.Y);
        PlaybackChartViewerAnnotationAt stopRow = frame.Annotations.Single(row => !row.IsRight && row.BpmOrStop != null);
        Assert.AreEqual((stop, 224d + gap, (double?)0), (stopRow.Key.Beat, stopRow.Y, stopRow.BpmOrStop));
        PlaybackChartViewerAnnotationAt bpmRow = frame.Annotations.Single(row => row.IsRight);
        Assert.AreEqual((1d, 224d, (double?)60), (bpmRow.Key.Beat, bpmRow.Y, bpmRow.BpmOrStop));
        Assert.HasCount(fills ? 3 : 2, frame.Annotations);
        if (fills)
        {
            PlaybackChartViewerAnnotationAt row = frame.Annotations.Single(row => row.Scroll != null);
            Assert.AreEqual((1d, 224d, (double?)2), (row.Key.Beat, row.Y, row.Scroll));
        }
    }

    /// <summary>極端なSCROLLで積算座標の丸めが12 DIPの座標差を吸収しても、固定された行を同じ高さに補い直しません。</summary>
    [TestMethod]
    public void GameAnnotationsFillDoesNotRepeatALargeFixedCoordinate()
    {
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat7, 60, 60, [],
            [new PlaybackMeasureLine(3, BeatPoint(3))],
            [new PlaybackDisplayControl(BeatPoint(0), PlaybackDisplayControlKind.Scroll, 4503599627370496),
             new PlaybackDisplayControl(BeatPoint(1), PlaybackDisplayControlKind.Scroll, -1),
             new PlaybackDisplayControl(BeatPoint(2), PlaybackDisplayControlKind.Scroll, 1)]));
        PlaybackChartViewerSettings settings = AnnotationSettings with { Mode = PlaybackChartViewerMode.Game, Skin = AnnotationSettings.Skin with { LiftDip = 64 } };
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.FromSeconds(1.5), 320, 1, settings, frame);

        PlaybackChartViewerAnnotationAt row = frame.Annotations.Single(annotation => annotation.Scroll != null);
        Assert.AreEqual((2d, 288d, (double?)1), (row.Key.Beat, row.Y, row.Scroll));
    }

    /// <summary>積算座標の差が丸めで小さくても、投影後にSTOPからちょうど12 DIP離れたSCROLLを補います。</summary>
    [TestMethod]
    public void GameAnnotationsFillAtTwelveDipWithAFractionalCoordinate()
    {
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat7, 60, 60, [],
            [new PlaybackMeasureLine(8, BeatPoint(8))],
            [new PlaybackDisplayControl(BeatPoint(2), PlaybackDisplayControlKind.Stop, 0),
             new PlaybackDisplayControl(BeatPoint(13d / 6), PlaybackDisplayControlKind.Scroll, 2),
             new PlaybackDisplayControl(BeatPoint(4), PlaybackDisplayControlKind.Scroll, -0.9),
             new PlaybackDisplayControl(BeatPoint(8), PlaybackDisplayControlKind.Scroll, 1)]));
        PlaybackChartViewerSettings settings = AnnotationSettings with { Mode = PlaybackChartViewerMode.Game, Skin = AnnotationSettings.Skin with { LiftDip = 64 } };
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.FromSeconds(0.5), 352, 1, settings, frame);

        Assert.HasCount(2, frame.Annotations);
        Assert.AreEqual(180d, frame.Annotations.Single(row => row.BpmOrStop != null).Y);
        PlaybackChartViewerAnnotationAt scroll = frame.Annotations.Single(row => row.Scroll != null);
        Assert.AreEqual((168d, (double?)2), (scroll.Y, scroll.Scroll));
    }

    /// <summary>
    /// 通過済みの小節に譲った演奏座標0のSCROLLを、表示中のSCROLLからちょうど12 DIP上に補います。
    /// 空きの端を譜面座標へ逆変換したときの丸めで、座標0の候補を取りこぼす誤りを検出します。
    /// </summary>
    [TestMethod]
    public void GameAnnotationsFillAtZeroCoordinateWithTwelveDipGap()
    {
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat7, 60, 60, [],
            [new PlaybackMeasureLine(0, BeatPoint(0))],
            [new PlaybackDisplayControl(BeatPoint(1), PlaybackDisplayControlKind.Scroll, -1),
             new PlaybackDisplayControl(BeatPoint(2.1875), PlaybackDisplayControlKind.Scroll, 1),
             new PlaybackDisplayControl(BeatPoint(2.375), PlaybackDisplayControlKind.Scroll, 2)]));
        PlaybackChartViewerSettings settings = AnnotationSettings with { Mode = PlaybackChartViewerMode.Game, Skin = AnnotationSettings.Skin with { LiftDip = 64 } };
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.FromSeconds(0.1), 320, 1, settings, frame);

        (double Beat, double Y, double? Scroll)[] expected = [(1, 198.4, -1), (2.1875, 274.4, 1), (2.375, 262.4, 2)];
        CollectionAssert.AreEqual(expected, frame.Annotations.OrderBy(row => row.Key).Select(row => (row.Key.Beat, row.Y, row.Scroll)).ToArray());
    }

    /// <summary>
    /// 逆走のSCROLLは投影位置が画面内でも、短線の抽出範囲外なら倍率を補いません。
    /// 大きな演奏座標で短線なしに倍率だけ出る誤りを検出し、範囲内の短線と倍率の位置は維持します。
    /// </summary>
    [TestMethod]
    public void GameAnnotationsFillOnlyWithinScrollLineRange()
    {
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat7, 60, 60, [],
            [new PlaybackMeasureLine(1, BeatPoint(1))],
            [new PlaybackDisplayControl(BeatPoint(0), PlaybackDisplayControlKind.Scroll, 1e15),
             new PlaybackDisplayControl(BeatPoint(1), PlaybackDisplayControlKind.Scroll, 1),
             new PlaybackDisplayControl(BeatPoint(2), PlaybackDisplayControlKind.Scroll, -1),
             new PlaybackDisplayControl(BeatPoint(3), PlaybackDisplayControlKind.Scroll, 2)]));
        PlaybackChartViewerSettings settings = AnnotationSettings with
        {
            Mode = PlaybackChartViewerMode.Game,
            Skin = AnnotationSettings.Skin with { LiftDip = 65, EventLineThickness = 1 },
        };
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.FromSeconds(2), 320, 1, settings, frame);

        Assert.AreEqual(318.75, frame.Projection.Y(1e15), "拍3の投影位置は画面内にあります。");
        PlaybackChartViewerMarkAt line = frame.Marks.Single(mark => mark.Kind == PlaybackChartViewerMarkKind.Scroll);
        Assert.AreEqual((2d, 255d, -1d), (line.Key.Beat, line.Y, line.Value));
        Assert.IsFalse(frame.Annotations.Any(row => row.Key.Beat == 3 && row.Scroll != null), "短線の抽出範囲外のSCROLLは補いません。");
        PlaybackChartViewerAnnotationAt row = frame.Annotations.Single();
        Assert.AreEqual((2d, 255d, (double?)-1), (row.Key.Beat, row.Y, row.Scroll));
    }

    /// <summary>
    /// 固定行のYに12 DIPを足した境界とSCROLLの位置が一致しても、投影位置の差が12 DIP未満なら補いません。
    /// 表示中の倍率と両方の短線の高さは維持します。
    /// </summary>
    [TestMethod]
    public void GameAnnotationsFillDoesNotRoundAGapUpToTwelveDip()
    {
        const double reverseScroll = -0.749999999999999;
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat7, 60, 60, [],
            [new PlaybackMeasureLine(0, BeatPoint(0))],
            [new PlaybackDisplayControl(BeatPoint(0.25), PlaybackDisplayControlKind.Scroll, reverseScroll),
             new PlaybackDisplayControl(BeatPoint(0.5), PlaybackDisplayControlKind.Scroll, 2)]));
        PlaybackChartViewerSettings settings = AnnotationSettings with { Mode = PlaybackChartViewerMode.Game, Skin = AnnotationSettings.Skin with { LiftDip = 64 } };
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.FromSeconds(0.1), 320, 1, settings, frame);

        PlaybackChartViewerMarkAt[] lines = [.. frame.Marks.Where(mark => mark.Kind == PlaybackChartViewerMarkKind.Scroll).OrderBy(mark => mark.Key)];
        CollectionAssert.AreEqual(new[] { (0.25, 246.4), (0.5, 258.4) }, lines.Select(line => (line.Key.Beat, line.Y)).ToArray());
        Assert.IsLessThan(12d, lines[1].Y - lines[0].Y);
        Assert.IsFalse(frame.Annotations.Any(row => row.Key.Beat == 0.5 && row.Scroll != null), "投影後に12 DIP離れていないSCROLLは補いません。");
        PlaybackChartViewerAnnotationAt row = frame.Annotations.Single();
        Assert.AreEqual((0.25, 246.4, (double?)reverseScroll), (row.Key.Beat, row.Y, row.Scroll));
    }

    /// <summary>
    /// 演奏軸で表示の高さにより間隔が12 DIPの前後に変わっても、STOPを先頭から一定の周期で並べ、連なりが全滅しません。
    /// 区間の代表で間引いて12 DIP弱で一つしか残らない誤りと、画面の下端から詰めて周期の起点がずれる誤りを検出します。
    /// </summary>
    /// <param name="height">表示の高さです。尺度は高さ/4 DIP/拍になります。</param>
    /// <param name="period">表示するSTOPの周期です。</param>
    [TestMethod]
    [DataRow(256d, 1)]
    [DataRow(255d, 2)]
    [DataRow(128d, 2)]
    [DataRow(127d, 3)]
    public void GameAnnotationSpacingFollowsHeightWithoutCollapsing(double height, int period)
    {
        PlaybackDisplayControl[] stops = [.. Enumerable.Range(0, 64).Select(k =>
            new PlaybackDisplayControl(BeatPoint(k * 0.1875), PlaybackDisplayControlKind.Stop, 0))];
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat7, 60, 60, [], [], stops));
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.FromSeconds(0.9), height, 1, AnnotationSettings with { Mode = PlaybackChartViewerMode.Game }, frame);

        PlaybackChartViewerProjection view = frame.Projection;
        Assert.AreEqual(height / 4, view.Scale, 1e-9);
        HashSet<double> shown = [.. frame.Annotations.Select(row => row.Key.Beat)];
        int checkedCount = 0;
        for (int k = 0; k < 64; k++)
        {
            double y = view.Y(k * 0.1875);
            if (y < 12 || y > view.Judge - 24)
            {
                continue;
            }

            checkedCount++;
            Assert.AreEqual(k % period == 0, shown.Contains(k * 0.1875), $"k={k}");
        }

        Assert.IsGreaterThan(3, checkedCount);
    }

    /// <summary>時間軸・拍軸では、表示の高さを変えても共通する範囲で表示する注記が変わりません。</summary>
    [TestMethod]
    [DataRow("Time")]
    [DataRow("Beat")]
    public void TimeAndBeatAnnotationsDoNotDependOnHeight(string modeName)
    {
        PlaybackChartViewerMode mode = Enum.Parse<PlaybackChartViewerMode>(modeName);
        var data = new PlaybackChartViewerData(LoadDenseStops().CreateDisplayData());
        PlaybackChartViewerSettings settings = AnnotationSettings with { Mode = mode };
        foreach (double seconds in new[] { 1.0, 2.37, 5.5 })
        {
            var small = new PlaybackChartViewerFrame();
            var large = new PlaybackChartViewerFrame();
            data.Collect(TimeSpan.FromSeconds(seconds), 256, 1, settings, small);
            data.Collect(TimeSpan.FromSeconds(seconds), 1024, 1, settings, large);
            Assert.IsNotEmpty(small.Annotations);
            CollectionAssert.AreEquivalent(small.Annotations.Select(row => row.Key).ToArray(),
                large.Annotations.Where(row => row.Y >= 1024 - 256).Select(row => row.Key).ToArray(), $"seconds={seconds}");
        }
    }

    /// <summary>
    /// 使い回すフレームで前進・飛越し・巻戻し・尺度や表示設定や表示方式・dpi・表示索引の切替と復帰を経ても、
    /// 毎回、同じ入力を新しいフレームに与えた結果と注記の行が一致します。延長の境界や使い回しの無効化の漏れを検出します。
    /// </summary>
    [TestMethod]
    [DataRow("Time")]
    [DataRow("Beat")]
    [DataRow("Game")]
    public void ReusedAnnotationPlacementMatchesAFreshFrame(string modeName)
    {
        PlaybackChartViewerMode mode = Enum.Parse<PlaybackChartViewerMode>(modeName);
        var data = new PlaybackChartViewerData(LoadMixedAnnotations().CreateDisplayData());
        var other = new PlaybackChartViewerData(LoadDenseStops().CreateDisplayData());
        PlaybackChartViewerSettings settings = AnnotationSettings with { Mode = mode, Skin = AnnotationSettings.Skin with { LiftDip = 64 } };
        var frame = new PlaybackChartViewerFrame();
        int step = 0;
        for (int i = 0; i < 80; i++)
        {
            AssertSame(data, 2 + i * 0.0037, settings);
        }

        AssertSame(data, 9, settings);
        AssertSame(data, 0.5, settings);
        AssertSame(data, 4, settings);
        AssertSame(data, 4, settings with { TimePixelsPerSecond = 100, BeatPixelsPerBeat = 100, GameTravelMilliseconds = 2500 });
        AssertSame(data, 4.1, settings);
        AssertSame(data, 4.1, settings, rate: 1.5);
        AssertSame(data, 4.2, settings);
        AssertSame(data, 4.2, settings, height: 300);
        AssertSame(data, 4.2, settings with { Skin = settings.Skin with { LiftDip = 128 } });
        AssertSame(data, 4.2, settings with { ReferenceBpm = PlaybackChartViewerReferenceBpm.Maximum });
        AssertSame(data, 4.3, settings);
        foreach (PlaybackChartViewerSettings toggled in new[]
        {
            settings with { Skin = settings.Skin with { ShowMeasureNumbers = false } }, settings with { Skin = settings.Skin with { ShowScroll = false } },
            settings with { Skin = settings.Skin with { ShowStop = false } }, settings with { Skin = settings.Skin with { ShowBpm = false } },
        })
        {
            AssertSame(data, 4.4, toggled);
            AssertSame(data, 4.4, settings);
        }

        AssertSame(data, 4.5, settings with { Mode = mode == PlaybackChartViewerMode.Time ? PlaybackChartViewerMode.Beat : PlaybackChartViewerMode.Time });
        AssertSame(data, 4.5, settings);
        AssertSame(data, 4.6, settings, dpi: 1.25);
        AssertSame(other, 4.6, settings);
        AssertSame(data, 4.6, settings);
        AssertSame(data, 1, settings);

        void AssertSame(PlaybackChartViewerData current, double seconds, PlaybackChartViewerSettings currentSettings,
            double rate = 1, double height = AnnotationHeight, double dpi = 1)
        {
            var playback = new PlaybackClockFrame(TimeSpan.FromSeconds(seconds), 0, new PlaybackRateTimeline(rate));
            current.Collect(playback, height, dpi, currentSettings, frame);
            var fresh = new PlaybackChartViewerFrame();
            current.Collect(playback, height, dpi, currentSettings, fresh);
            CollectionAssert.AreEquivalent(fresh.Annotations, frame.Annotations, $"step={step}, seconds={seconds}");
            step++;
        }
    }

    /// <summary>
    /// 1拍ごとの小節の間に1/48拍ごとのSTOPが並ぶ譜面を少しずつ進め、窓内の注記の表示有無が再生位置と表示倍率で変わらず、
    /// 表示しない注記には必ずそれが譲った注記があり、隙間なく詰まることを確認します。
    /// 画面上端や物理画素行の代表を起点に間引いて、小節番号や密集したSTOPがフレームごとに出入りする誤りと、必要以上に間引く誤りを検出します。
    /// </summary>
    [TestMethod]
    [DataRow("Time")]
    [DataRow("Beat")]
    [DataRow("Game")]
    public void AnnotationsKeepTheSameSetWhileScrolling(string modeName)
    {
        PlaybackChartViewerMode mode = Enum.Parse<PlaybackChartViewerMode>(modeName);
        PlaybackDisplayData source = LoadDenseStops().CreateDisplayData();
        var data = new PlaybackChartViewerData(source);
        PlaybackChartViewerSettings settings = AnnotationSettings with { Mode = mode, Skin = AnnotationSettings.Skin with { LiftDip = 64 } };
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.Zero, AnnotationHeight, 1, settings, frame);
        var shown = new Dictionary<PlaybackChartViewerKey, bool>();
        // SCROLLはすべて1倍なので、演奏軸の座標は拍と一致します。
        (PlaybackChartViewerKey Key, int Priority)[] candidates =
        [
            .. source.Measures.Select(measure => (new PlaybackChartViewerKey(measure.Position.Time, measure.Position.Beat), 3)),
            .. source.Controls.Select(control => (new PlaybackChartViewerKey(control.Position.Time, control.Position.Beat),
                control.Kind == PlaybackDisplayControlKind.Scroll ? 2 : 1)),
        ];
        Assert.IsGreaterThan(1000, candidates.Length);

        foreach (double dpi in new[] { 1, 1.25 })
        {
            for (int step = 0; step < 240; step++)
            {
                var position = TimeSpan.FromSeconds(1 + step * 0.0057);
                data.Collect(position, AnnotationHeight, dpi, settings, frame);
                AssertFrame(frame, $"dpi={dpi}, step={step}");
                if (step % 40 == 0)
                {
                    HashSet<PlaybackChartViewerKey> keys = [.. frame.Annotations.Select(row => row.Key)];
                    data.Collect(position, AnnotationHeight, 1.5, settings, frame);
                    CollectionAssert.AreEquivalent(keys.ToArray(), frame.Annotations.Select(row => row.Key).ToArray(),
                        $"表示倍率で注記を変えません。step={step}");
                }
            }
        }

        void AssertFrame(PlaybackChartViewerFrame current, string label)
        {
            PlaybackChartViewerProjection view = current.Projection;
            double low = mode == PlaybackChartViewerMode.Game ? 12 : 0;
            double high = mode == PlaybackChartViewerMode.Game ? view.Judge - 24 : view.Height;
            HashSet<PlaybackChartViewerKey> keys = [.. current.Annotations.Select(row => row.Key)];
            foreach ((PlaybackChartViewerKey key, int priority) in candidates)
            {
                double y = view.Y(Coordinate(key));
                if (y < low || y > high)
                {
                    continue;
                }

                bool isShown = keys.Contains(key);
                if (shown.TryGetValue(key, out bool previous))
                {
                    Assert.AreEqual(previous, isShown, $"表示有無が変わりました。beat={key.Beat}, {label}");
                }
                else
                {
                    shown.Add(key, isShown);
                }

                if (!isShown && y >= low + 12 && y <= high - 12)
                {
                    // 同じ種類で12 DIP未満だけ下にあるか、優先の高い種類で上下12 DIP未満にある表示中の注記に譲ったはずです。
                    Assert.IsTrue(current.Annotations.Any(row => !row.IsRight && (Placed(row) == priority
                            ? row.Y - y > 0 && row.Y - y < 12 - 1e-6
                            : Placed(row) > priority && Math.Abs(y - row.Y) < 12 - 1e-6)),
                        $"譲る先なしに表示しません。beat={key.Beat}, {label}");
                }

                if (priority == 3)
                {
                    Assert.IsTrue(current.Annotations.Any(row => row.Key == key && row.Measure != null && row.BpmOrStop != null),
                        $"小節番号が同じ位置のSTOPと並んでいません。beat={key.Beat}, {label}");
                }
            }

            double Coordinate(PlaybackChartViewerKey key) => mode == PlaybackChartViewerMode.Time ? key.Time.TotalSeconds : key.Beat;

            foreach (bool isRight in new[] { false, true })
            {
                double[] ys = [.. current.Annotations.Where(row => row.IsRight == isRight).Select(row => row.Y).Order()];
                for (int i = 1; i < ys.Length; i++)
                {
                    Assert.IsGreaterThanOrEqualTo(12 - 1e-6, ys[i] - ys[i - 1], $"注記が重なります。{label}");
                }
            }
        }
    }

    private static int Placed(PlaybackChartViewerAnnotationAt row) => row.Measure != null ? 3 : row.Scroll != null ? 2 : 1;

    private static PlaybackChart LoadMixedAnnotations()
    {
        // 1拍ごとの小節線、7単位ごとのSTOP、小節線のすぐ下に密集するSTOP、0倍・逆走を含むSCROLLとBPMの変化を置きます。
        var json = new StringBuilder("""{"info":{"init_bpm":120,"resolution":240},"lines":[""");
        json.AppendJoin(',', Enumerable.Range(0, 24).Select(beat => $$"""{"y":{{beat * 240}}}"""));
        json.Append("""],"stop_events":[""");
        json.AppendJoin(',', Enumerable.Range(0, 24 * 240 / 7).Select(i => i * 7)
            .Concat(Enumerable.Range(1, 23).SelectMany(beat => new[] { beat * 240 - 3, beat * 240 - 2, beat * 240 - 1 }))
            .Distinct().Order().Select(y => $$"""{"y":{{y}},"duration":1}"""));
        json.Append("""],"scroll_events":[{"y":600,"rate":0.5},{"y":1200,"rate":0},{"y":1500,"rate":-1},{"y":1800,"rate":1},"""
            + """{"y":3000,"rate":2},{"y":3600,"rate":1}],"bpm_events":[{"y":610,"bpm":180},{"y":2400,"bpm":90},{"y":2405,"bpm":95},"""
            + """{"y":3600,"bpm":150}],"sound_channels":[{"name":"a.wav","notes":[{"x":1,"y":5760}]}]}""");
        return Load(json.ToString());
    }

    private static PlaybackChart LoadDenseStops()
    {
        // 1拍240単位で、1拍ごとの小節線、5単位ごとの1単位のSTOP、4拍ごとのSCROLLを置きます。
        var json = new StringBuilder("""{"info":{"init_bpm":120,"resolution":240},"lines":[""");
        json.AppendJoin(',', Enumerable.Range(0, 24).Select(beat => $$"""{"y":{{beat * 240}}}"""));
        json.Append("""],"stop_events":[""");
        json.AppendJoin(',', Enumerable.Range(0, 24 * 48).Select(i => $$"""{"y":{{i * 5}},"duration":1}"""));
        json.Append("""],"scroll_events":[""");
        json.AppendJoin(',', Enumerable.Range(0, 6).Select(i => $$"""{"y":{{i * 960 + 120}},"rate":1}"""));
        json.Append("""],"sound_channels":[{"name":"a.wav","notes":[{"x":1,"y":5760}]}]}""");
        return Load(json.ToString());
    }

    /// <param name="stopSeconds">STOPの秒数です。省略すると種類ごとの小数を加えた見分け用の値にします。</param>
    private static PlaybackChartViewerData CreateAnnotationData(string input, double? stopSeconds = null)
    {
        var measures = new List<PlaybackMeasureLine>();
        var controls = new List<PlaybackDisplayControl>();
        foreach (string token in input.Split(' '))
        {
            double offset = double.Parse(token[1..], CultureInfo.InvariantCulture);
            PlaybackDisplayPoint point = DipPoint(AnnotationBase + offset);
            // 同じ点に並ぶ注記の値を見分けられるよう、種類ごとの小数を加えます。
            double value = AnnotationBase + offset;
            switch (token[0])
            {
                case 'M':
                    measures.Add(new PlaybackMeasureLine((int)value, point));
                    break;
                case 'C':
                    controls.Add(new PlaybackDisplayControl(point, PlaybackDisplayControlKind.Scroll, value + 0.5));
                    break;
                case 'S':
                    controls.Add(new PlaybackDisplayControl(point, PlaybackDisplayControlKind.Stop, stopSeconds ?? value + 0.25));
                    break;
                default:
                    controls.Add(new PlaybackDisplayControl(point, PlaybackDisplayControlKind.Bpm, value + 0.75));
                    break;
            }
        }

        measures.Sort((a, b) => a.Position.Beat.CompareTo(b.Position.Beat));
        controls.Sort((a, b) => a.Position.Beat.CompareTo(b.Position.Beat));
        // 制御はどれも再生位置より後ろにあるため、各軸の原点は再生位置の秒・拍のままです。
        return new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat7, 60, 60, [], measures, controls));
    }

    private static string DescribeAnnotations(PlaybackChartViewerFrame frame)
        => string.Join(' ', frame.Annotations
            .OrderBy(row => row.IsRight)
            .ThenBy(row => row.Key)
            .Select(row => (row.IsRight ? "B" : row.Measure != null ? "M" : row.Scroll != null ? "C" : "S")
                + "+" + (row.Key.Beat * 64 - AnnotationBase).ToString(CultureInfo.InvariantCulture)));

    private static PlaybackChartViewerMarkKind MarkKindOf(string token) => token[0] switch
    {
        'M' => PlaybackChartViewerMarkKind.Measure,
        'C' => PlaybackChartViewerMarkKind.Scroll,
        _ => PlaybackChartViewerMarkKind.Stop,
    };

    private static PlaybackDisplayPoint DipPoint(double dip) => new(dip / 64, TimeSpan.FromSeconds(dip / 64));

    private static PlaybackDisplayPoint BeatPoint(double beat) => new(beat, TimeSpan.FromSeconds(beat));
}
