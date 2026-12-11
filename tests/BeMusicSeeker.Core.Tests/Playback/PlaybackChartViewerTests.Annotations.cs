#nullable enable
using System.Globalization;
using System.Text;
using BeMusicSeeker.Models;
using Ribbit.BMS;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaybackChartViewerTests
{
    // 1 DIPを1/64拍・1/64秒とし、区間の境界（12 DIPの倍数）に誤差なく注記を置ける条件です。
    // 判定線を下端に置き、再生位置0ではY = 256 - DIP位置になります。
    private const double AnnotationBase = 120;
    private const double AnnotationHeight = 256;

    private static readonly PlaybackChartViewerSettings AnnotationSettings = PlaybackChartViewerSettings.Default with
    {
        Mode = PlaybackChartViewerMode.Beat,
        JudgmentPercent = 100,
        TimePixelsPerSecond = 64,
        BeatPixelsPerBeat = 64,
        GameTravelMilliseconds = 4000,
        ReferenceBpm = PlaybackChartViewerReferenceBpm.Main,
    };

    /// <summary>
    /// 区間ごとに優先の高い種類の最も上の注記を代表にし、隣の区間の代表と12 DIP未満なら優先の低い方、同じ優先なら下を隠します。
    /// 代表でない注記を他の行から離れていても表示する誤り、隠れた代表の抑制を省く誤り、左右を混ぜる誤りを検出します。
    /// </summary>
    /// <param name="input">種類（M: 小節、C: SCROLL、S: STOP、B: BPM）と、基準位置からのDIPです。</param>
    /// <param name="expected">表示する行の代表です。</param>
    [TestMethod]
    [DataRow("S+1 S+11 S+13", "S+13", DisplayName = "代表でないSTOPは表示しない")]
    [DataRow("C+13 S+23", "C+13", DisplayName = "区間内ではSCROLLがSTOPに優先する")]
    [DataRow("M+12 C+23", "M+12", DisplayName = "区間内では小節がSCROLLに優先する")]
    [DataRow("S+11 M+13", "M+13", DisplayName = "上の小節が下の隣のSTOPを隠す")]
    [DataRow("M+11 S+13", "M+11", DisplayName = "下の小節が上の隣のSTOPを隠す")]
    [DataRow("M+11 M+13", "M+13", DisplayName = "近い小節どうしは上を残す")]
    [DataRow("M+12 M+24", "M+12 M+24", DisplayName = "ちょうど12 DIPなら両方を表示する")]
    [DataRow("S+11 C+13 M+24", "M+24", DisplayName = "隠れたSCROLLも下のSTOPを隠す")]
    [DataRow("B+11 B+13 S+11 M+13", "M+13 B+13", DisplayName = "左右は独立に間引く")]
    public void LeftAnnotationsKeepOneRepresentativePerBucketByPriority(string input, string expected)
    {
        PlaybackChartViewerData data = CreateAnnotationData(input);
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.Zero, AnnotationHeight, 1, AnnotationSettings, frame);

        Assert.AreEqual(expected, DescribeAnnotations(frame));
        CollectionAssert.IsSubsetOf(input.Split(' ').Where(token => token[0] != 'B').Select(MarkKindOf).Distinct().ToArray(),
            frame.Marks.Select(mark => mark.Kind).Distinct().ToArray(), "間引いた注記の短線は残します。");
    }

    /// <summary>
    /// 代表と同じ時刻・拍にある優先の低い左の注記を同じ行へまとめ、同じ区間の別の点はまとめず表示しません。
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

    /// <summary>演奏軸で同じ座標に並ぶ点は、時刻・拍の大きい小節番号を代表にし、同じ座標の別の点はまとめません。</summary>
    [TestMethod]
    public void GameAnnotationsPreferTheLaterPointAtTheSamePosition()
    {
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat7, 60, 60, [],
            [new PlaybackMeasureLine(2, BeatPoint(1.25)), new PlaybackMeasureLine(3, BeatPoint(1.75))],
            [new PlaybackDisplayControl(BeatPoint(1), PlaybackDisplayControlKind.Scroll, 0),
             new PlaybackDisplayControl(BeatPoint(1.5), PlaybackDisplayControlKind.Stop, 0),
             new PlaybackDisplayControl(BeatPoint(2), PlaybackDisplayControlKind.Scroll, 1)]));
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.Zero, AnnotationHeight, 1, AnnotationSettings with { Mode = PlaybackChartViewerMode.Game }, frame);

        PlaybackChartViewerAnnotationAt row = frame.Annotations.Single(row => row.Key.Beat > 1 && row.Key.Beat < 2);
        Assert.AreEqual((3, (double?)null, (double?)null), (row.Measure, row.BpmOrStop, row.Scroll));
    }

    /// <summary>画面の上下端の外にある隣の区間の小節が、端の内側にあるSTOPを抑えます。</summary>
    [TestMethod]
    [DataRow("Beat", true)]
    [DataRow("Beat", false)]
    [DataRow("Time", true)]
    [DataRow("Time", false)]
    public void AnnotationsJudgeNeighborsOutsideTheVisibleEdges(string modeName, bool top)
    {
        PlaybackChartViewerMode mode = Enum.Parse<PlaybackChartViewerMode>(modeName);
        // 上端は再生位置のDIP + 256、下端は再生位置のDIPです。端をDIP 600に置き、両者を区間49と50へ分けます。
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
            "measure" => AnnotationSettings with { ShowMeasureNumbers = false },
            "scroll" => AnnotationSettings with { ShowScroll = false },
            "stop" => AnnotationSettings with { ShowStop = false },
            _ => AnnotationSettings with { ShowBpm = false },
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

    /// <summary>演奏軸で判定線を過ぎた小節は候補から外れ、それまで抑えていたSTOPを表示します。</summary>
    [TestMethod]
    public void GameAnnotationsDropPassedPoints()
    {
        PlaybackChartViewerData data = CreateAnnotationData("M+11 S+19");
        PlaybackChartViewerSettings settings = AnnotationSettings with { Mode = PlaybackChartViewerMode.Game };
        var frame = new PlaybackChartViewerFrame();

        data.Collect(TimeSpan.FromSeconds(1), AnnotationHeight, 1, settings, frame);
        Assert.AreEqual("M+11", DescribeAnnotations(frame));

        data.Collect(TimeSpan.FromSeconds(134.4 / 64), AnnotationHeight, 1, settings, frame);
        Assert.AreEqual("S+19", DescribeAnnotations(frame));
    }

    /// <summary>
    /// 1拍ごとの小節の間に1/48拍ごとのSTOPが並ぶ譜面を少しずつ進め、窓内の注記の表示有無が再生位置と表示倍率で変わらないことを確認します。
    /// 画面上端や物理画素行の代表を起点に間引いて、小節番号や密集したSTOPがフレームごとに出入りする誤りを検出します。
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
        PlaybackChartViewerSettings settings = AnnotationSettings with { Mode = mode, JudgmentPercent = 75 };
        var frame = new PlaybackChartViewerFrame();
        data.Collect(TimeSpan.Zero, AnnotationHeight, 1, settings, frame);
        var shown = new Dictionary<PlaybackChartViewerKey, bool>();
        // SCROLLはすべて1倍なので、演奏軸の座標は拍と一致します。
        (PlaybackChartViewerKey Key, bool IsMeasure)[] candidates =
        [
            .. source.Measures.Select(measure => (new PlaybackChartViewerKey(measure.Position.Time, measure.Position.Beat), true)),
            .. source.Controls.Select(control => (new PlaybackChartViewerKey(control.Position.Time, control.Position.Beat), false)),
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
            foreach ((PlaybackChartViewerKey key, bool isMeasure) in candidates)
            {
                double y = view.Y(mode == PlaybackChartViewerMode.Time ? key.Time.TotalSeconds : key.Beat);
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

                if (isMeasure)
                {
                    Assert.IsTrue(current.Annotations.Any(row => row.Key == key && row.Measure != null && row.BpmOrStop != null),
                        $"小節番号が同じ位置のSTOPと並んでいません。beat={key.Beat}, {label}");
                }
            }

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

    private static PlaybackChartViewerData CreateAnnotationData(string input)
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
                    controls.Add(new PlaybackDisplayControl(point, PlaybackDisplayControlKind.Stop, value + 0.25));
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
