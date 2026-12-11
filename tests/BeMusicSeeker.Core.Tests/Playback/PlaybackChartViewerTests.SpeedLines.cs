#nullable enable
using System.Globalization;
using System.Text;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaybackChartViewerTests
{
    // 主BPMを行15、2倍を行10、8倍以上を行0、1/8倍以下と0以下を行30に置く行数です。
    private const int SpeedLineRows = 30;

    /// <summary>速度区間が重なる物理画素の列すべてに線を置き、列境界で次の列へはみ出さず、1画素未満のSTOPも残します。</summary>
    [TestMethod]
    [DataRow(10d, new[] { "Main:15:0-1", "Main:15:3-9", "Maximum:10:2-2", "Stopped:30:5-5" })]
    [DataRow(10.5d, new[] { "Main:15:0-10", "Maximum:10:2-3", "Stopped:30:5-5" })]
    public void SpeedLinesCoverEveryPhysicalColumnOverlappedBySegment(double widthInPixels, string[] expected)
    {
        // 0秒からBPM 60、2秒からBPM 120、3秒からBPM 60、5秒に約0.021秒のSTOPを置きます。
        PlaybackChartViewerSpeedTimeline timeline = LoadSpeedTimeline("""
            #BPM 60
            #STOP01 1
            #WAV01 beat.wav
            #00003:0078
            #00103:3C
            #00109:0001
            #00211:01
            """, TimeSpan.FromSeconds(10));

        IReadOnlyList<PlaybackChartViewerSpeedLineRun> lines = timeline.BuildLines(TimeSpan.FromSeconds(10), widthInPixels, SpeedLineRows);

        AssertLinesAreMerged(lines);
        CollectionAssert.AreEquivalent(expected, lines.Select(Describe).ToArray());
    }

    /// <summary>幅と曲長の比が割り切れない場合も、列境界ちょうどの始点を次の列に置き、境界ちょうどの終端を次の列へはみ出させません。</summary>
    [TestMethod]
    [DataRow(10d, new[] { "Maximum:13:0-0", "Main:15:1-9" })]
    [DataRow(20d, new[] { "Maximum:13:0-1", "Main:15:2-19" })]
    public void SpeedLinesKeepExactColumnBoundariesWhenScaleDoesNotTerminate(double widthInPixels, string[] expected)
    {
        // 曲長3秒で、幅10なら0.3秒、幅20なら0.15秒の倍数が列境界です。BPM 200の1拍後の0.3秒からBPM 150で打鍵します。
        PlaybackChartViewerSpeedTimeline timeline = LoadSpeedTimeline("""
            #BPM 200
            #WAV01 beat.wav
            #00003:00960000
            #00111:01
            """, TimeSpan.FromSeconds(3));
        Assert.AreEqual(TimeSpan.FromSeconds(0.3), timeline.Changes[1].Start, "前提の変化時刻が列境界ちょうどではありません。");

        IReadOnlyList<PlaybackChartViewerSpeedLineRun> lines = timeline.BuildLines(TimeSpan.FromSeconds(3), widthInPixels, SpeedLineRows);

        CollectionAssert.AreEquivalent(expected, lines.Select(Describe).ToArray());
    }

    /// <summary>主BPMを中央とする対数位置を行へ置き、8倍以上と1/8倍以下を端に寄せ、0以下を最下行に置きます。</summary>
    [TestMethod]
    public void SpeedLinesPlaceKindsOnLogScaleWithClampAndStopsAtBottom()
    {
        // 各小節の頭で速度を切り替え、主BPMの120だけに打鍵を置きます。STOPは60の小節の頭に置きます。
        PlaybackChartViewerSpeedTimeline timeline = LoadSpeedTimeline(BuildMeasureBpms(
            [120, 240, 480, 960, 1200, 60, 15, 10], keyBpm: 120, stopMeasure: 5), TimeSpan.FromSeconds(1000));

        IReadOnlyList<PlaybackChartViewerSpeedLineRun> lines = timeline.BuildLines(TimeSpan.FromSeconds(1000), 1000, SpeedLineRows);

        AssertLinesAreMerged(lines);
        CollectionAssert.AreEquivalent(
            new[] { "Main:15", "Other:10", "Other:5", "Other:0", "Maximum:0", "Other:20", "Other:30", "Minimum:30", "Stopped:30" },
            lines.Select(line => $"{line.Kind}:{line.Row}").ToArray());
    }

    /// <summary>同じ物理画素に重なる線は、時刻の前後によらず停止・主・最小・最大・その他の順に優先した種別を表示します。</summary>
    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, false)]
    [DataRow(true, true)]
    [DataRow(false, true)]
    public void SpeedLinesShowHigherPriorityKindWhereLinesShareAPixel(bool lowerKindFirst, bool withStop)
    {
        // 幅1画素にすべての区間を収めます。1000と1200はどちらも8倍以上で行0、10と12は1/8倍以下で行30です。
        // 121は主BPMとの比の対数が約0.012で、最も近い行へ丸めると主BPMと同じ行15になります。
        double[] bpms = lowerKindFirst ? [121, 120, 1000, 1200, 12, 10] : [120, 121, 1200, 1000, 10, 12];
        int? stopMeasure = withStop ? 5 : null;
        PlaybackChartViewerSpeedTimeline timeline = LoadSpeedTimeline(BuildMeasureBpms(bpms, keyBpm: 120, stopMeasure), TimeSpan.FromSeconds(1000));

        IReadOnlyList<PlaybackChartViewerSpeedLineRun> lines = timeline.BuildLines(TimeSpan.FromSeconds(1000), 1, SpeedLineRows);

        PlaybackChartViewerSpeedLineKind?[,] visible = Paint(lines, 1);
        Assert.AreEqual(PlaybackChartViewerSpeedLineKind.Maximum, visible[0, 0]);
        Assert.AreEqual(PlaybackChartViewerSpeedLineKind.Main, visible[0, 15]);
        Assert.AreEqual(withStop ? PlaybackChartViewerSpeedLineKind.Stopped : PlaybackChartViewerSpeedLineKind.Minimum, visible[0, 30]);
    }

    /// <summary>区間の数が列数を大きく超えても、同じ行・種別の線を連続した列で一本にまとめます。</summary>
    [TestMethod]
    public void SpeedLinesMergeAdjacentColumnsIndependentOfSegmentCount()
    {
        // BPM 120と240を1/100小節ごとに交互に置き、100秒の間に数千の速度区間を作ります。
        var source = new StringBuilder("#BPM 120\n#BPM01 120\n#BPM02 240\n#WAV01 beat.wav\n");
        string alternate = string.Concat(Enumerable.Repeat("0102", 50));
        for (int measure = 0; measure < 70; measure++)
        {
            source.Append(CultureInfo.InvariantCulture, $"#{measure:000}08:{alternate}\n");
        }

        PlaybackChartViewerSpeedTimeline timeline = LoadSpeedTimeline(source.ToString(), TimeSpan.FromSeconds(100));
        Assert.IsGreaterThan(5000, timeline.Changes.Count);

        IReadOnlyList<PlaybackChartViewerSpeedLineRun> lines = timeline.BuildLines(TimeSpan.FromSeconds(100), 100, SpeedLineRows);

        AssertLinesAreMerged(lines);
        CollectionAssert.AreEquivalent(new[] { "Main:15:0-99", "Maximum:10:0-99" }, lines.Select(Describe).ToArray());
    }

    private static PlaybackChartViewerSpeedTimeline LoadSpeedTimeline(string source, TimeSpan duration)
        => new PlaybackChartViewerDensity(Load(source, ".bms").CreateDisplayData(), CancellationToken.None, duration).SpeedTimeline;

    private static string BuildMeasureBpms(double[] bpms, double keyBpm, int? stopMeasure)
    {
        var source = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"#BPM {bpms[0]}\n#STOP01 48\n#WAV01 beat.wav\n"));
        for (int measure = 0; measure < bpms.Length; measure++)
        {
            source.Append(CultureInfo.InvariantCulture, $"#BPM{measure + 1:00} {bpms[measure]}\n");
            source.Append(CultureInfo.InvariantCulture, $"#{measure:000}08:{measure + 1:00}\n");
            if (bpms[measure] == keyBpm)
            {
                source.Append(CultureInfo.InvariantCulture, $"#{measure:000}11:01010101\n");
            }

            if (measure == stopMeasure)
            {
                source.Append(CultureInfo.InvariantCulture, $"#{measure:000}09:01\n");
            }
        }

        return source.ToString();
    }

    private static string Describe(PlaybackChartViewerSpeedLineRun line)
        => $"{line.Kind}:{line.Row}:{line.Column}-{line.Column + line.ColumnCount - 1}";

    // 戻り値の順に格子へ塗り、画面と同じ描画順で最後に見える種別を返します。線の厚みは1行として扱います。
    private static PlaybackChartViewerSpeedLineKind?[,] Paint(IReadOnlyList<PlaybackChartViewerSpeedLineRun> lines, int columns)
    {
        var visible = new PlaybackChartViewerSpeedLineKind?[columns, SpeedLineRows + 1];
        foreach (PlaybackChartViewerSpeedLineRun line in lines)
        {
            for (int column = line.Column; column < line.Column + line.ColumnCount; column++)
            {
                visible[column, line.Row] = line.Kind;
            }
        }

        return visible;
    }

    private static void AssertLinesAreMerged(IReadOnlyList<PlaybackChartViewerSpeedLineRun> lines)
    {
        foreach (IGrouping<(int Row, PlaybackChartViewerSpeedLineKind Kind), PlaybackChartViewerSpeedLineRun> group
            in lines.GroupBy(line => (line.Row, line.Kind)))
        {
            PlaybackChartViewerSpeedLineRun[] ordered = [.. group.OrderBy(line => line.Column)];
            for (int i = 1; i < ordered.Length; i++)
            {
                Assert.IsGreaterThan(ordered[i - 1].Column + ordered[i - 1].ColumnCount, ordered[i].Column,
                    $"同じ行・種別の線が重なるか隣接しています: {group.Key}");
            }
        }
    }
}
