using BeMusicSeeker.TestSupport.Files;
using Ribbit.BMS;
using static BeMusicSeeker.TestSupport.Components.BmsonPlaybackFixture;

namespace BeMusicSeeker.Tests;

/// <summary>通常の再生入口で採用した譜面と時計を、ビューア用の物理配置へ投影する契約を検証します。</summary>
[TestClass]
public sealed class PlaybackDisplayDataTests
{
    /// <summary>固定RANDOM枝のWAV、小節を跨ぐ5xのLN、LNOBJ、不可視・地雷、変長小節と同位置の制御を同じ時計で扱います。</summary>
    [TestMethod]
    public void BmsUsesSelectedBranchAndCanonicalTiming()
    {
        const string selected = """
            #BPM 120
            #RANDOM 2
            #IF 1
            #WAV01 chosen.wav
            #LNOBJ 02
            #LNMODE 2
            #BPM01 240
            #STOP01 192
            #SCROLLG1 -1
            #SCROLLG2 0
            #00051:01
            #00102:0.5
            #00151:0001
            #00108:0001
            #00109:0001
            #001SC:00g1
            #001SC:000000g2
            #00113:0102
            #00139:0001
            #001D6:0001
            #00252:01
            #009SC:G1
            #ELSE
            #WAV01 rejected.wav
            #LNMODE 3
            #00121:01
            #ENDIF
            """;
        PlaybackChart chart = LoadBms(selected, randomChoice: 1);
        PlaybackDisplayData display = chart.CreateDisplayData();
        Assert.AreEqual(PlaybackLaneMode.Beat7, display.Mode);
        Assert.AreEqual(120d, display.InitialBpm);
        Assert.AreEqual(PlaybackNoteKind.Charge, display.Notes.Single(note => note.Lane == 2).Kind);
        CollectionAssert.AreEquivalent(new[]
        {
            Note(1, PlaybackNoteKind.Charge, 0, 0, 5, 2.5),
            Note(3, PlaybackNoteKind.Charge, 4, 2, 5, 2.5),
            Note(2, PlaybackNoteKind.Charge, 6, 3.75, 6, 3.75),
            Note(7, PlaybackNoteKind.Invisible, 5, 2.5, 5, 2.5),
            Note(8, PlaybackNoteKind.Mine, 5, 2.5, 5, 2.5),
        }, display.Notes.ToArray());
        CollectionAssert.AreEqual(new[]
        {
            new PlaybackMeasureLine(0, Point(0, 0)),
            new PlaybackMeasureLine(1, Point(4, 2)),
            new PlaybackMeasureLine(2, Point(6, 3.75)),
        }, display.Measures.ToArray());
        CollectionAssert.AreEqual(new[]
        {
            Control(5, 2.5, PlaybackDisplayControlKind.Bpm, 240),
            Control(5, 2.5, PlaybackDisplayControlKind.Stop, 1),
            Control(5, 2.5, PlaybackDisplayControlKind.Scroll, -1),
            Control(5.5, 3.625, PlaybackDisplayControlKind.Scroll, 0),
        }, display.Controls.ToArray());
        Assert.AreEqual(TimeSpan.FromSeconds(4.75), chart.Duration);
        Assert.AreEqual(5, chart.TotalNoteCount);
        CollectionAssert.AreEqual(new[] { ("chosen.wav", 0d), ("chosen.wav", 2d), ("chosen.wav", 3.75) },
            chart.AudioEvents.OrderBy(item => item.Start)
                .Select(item => (chart.ResourceNames[item.ResourceIndex], item.Start.ToTimeSpan().TotalSeconds)).ToArray());
    }

    /// <summary>明示BASE62でSCの大小を区別し、SCの定義で従来の音源ID判定が変わる誤りを検出します。</summary>
    [TestMethod]
    public void BmsScrollIdsAreIndependentOfAudioIndexEncoding()
    {
        const string source = "#BPM 120\n#WAV01 a.wav\n#SCROLLAA -1\n#SCROLLaa 0\n#000SC:AAaa\n#00011:01\n";
        PlaybackChart base62 = LoadBms("#BASE 62\n" + source);
        PlaybackChart normal = LoadBms(source);
        CollectionAssert.AreEqual(new[]
        {
            Control(0, 0, PlaybackDisplayControlKind.Scroll, -1),
            Control(2, 1, PlaybackDisplayControlKind.Scroll, 0),
        }, base62.CreateDisplayData().Controls.ToArray());
        CollectionAssert.AreEqual(new[]
        {
            Control(0, 0, PlaybackDisplayControlKind.Scroll, 0),
            Control(2, 1, PlaybackDisplayControlKind.Scroll, 0),
        }, normal.CreateDisplayData().Controls.ToArray());
        Assert.AreEqual(IndexEncoding.Base16, normal.Bms?.IndexEncoding);
        Assert.AreEqual("a.wav", normal.ResourceNames[normal.AudioEvents.Single().ResourceIndex]);
    }

    /// <summary>拡張子でPMSを確定し、同じ生チャンネル22でもPMSとDPの物理レーンを区別します。</summary>
    [TestMethod]
    [DataRow(".pms", (int)PlaybackLaneMode.Popn9, 6)]
    [DataRow(".bms", (int)PlaybackLaneMode.Beat10, 10)]
    public void BmsMapsPmsAndDoublePlay(string extension, int mode, int lane)
    {
        PlaybackDisplayData display = LoadBms("#BPM 120\n#00022:01\n", extension).CreateDisplayData();
        Assert.AreEqual((PlaybackLaneMode)mode, display.Mode);
        Assert.AreEqual(lane, display.Notes.Single().Lane);
    }

    /// <summary>
    /// 重層と不正LNの採否、STOPを含む時計、同じレーン・位置の通常・不可視・地雷の共存を確認します。
    /// 表示用の入力を発音や進行へ加える誤りも検出します。
    /// </summary>
    [TestMethod]
    public void BmsonKeepsAcceptedNotesAndUsesTheAudioClockForDecorations()
    {
        const string main = """
            {"info":{"init_bpm":120,"resolution":240,"ln_type":2},
             "lines":[{"y":720},{"y":0},{"y":480},{"y":0},{"y":480}],
             "bpm_events":[{"y":240,"bpm":240}],
             "stop_events":[{"y":240,"duration":240},{"y":240,"duration":240}],
             "sound_channels":[
                {"name":"first.wav","notes":[{"x":1,"y":240,"l":480,"t":3},{"x":2,"y":480,"l":240,"t":8},{"x":4,"y":240}]},
                {"name":"layer.wav","notes":[{"x":1,"y":240,"l":480,"t":1},{"x":1,"y":480},{"x":1,"y":720,"up":true},{"x":4,"y":240,"l":240}]}]
            """;
        const string decorations = """
            ,"scroll_events":[{"y":240,"rate":0},{"y":240,"rate":-1},{"y":-1,"rate":5},{"y":7200000000000000000,"rate":3}],
            "key_channels":[{"name":"invisible.wav","notes":[{"x":4,"y":240},{"x":3,"y":480},{"x":1,"y":-1},{"x":1,"y":7200000000000000000}]}],
            "mine_channels":[{"name":"mine.wav","notes":[{"x":4,"y":240},{"x":6,"y":720},{"x":6,"y":null}]},null]
            """;
        PlaybackChart baseline = Parse(main + "}");
        PlaybackChart chart = Parse(main + decorations + "}");
        PlaybackDisplayData display = chart.CreateDisplayData();
        Assert.AreEqual(PlaybackLaneMode.Beat7, display.Mode);
        Assert.AreEqual(120d, display.InitialBpm);
        CollectionAssert.AreEquivalent(new[]
        {
            Note(1, PlaybackNoteKind.HellCharge, 1, 0.5, 3, 1.5),
            Note(2, PlaybackNoteKind.Charge, 2, 1.25, 3, 1.5),
            Note(4, PlaybackNoteKind.Normal, 1, 0.5, 1, 0.5),
            Note(4, PlaybackNoteKind.Invisible, 1, 0.5, 1, 0.5),
            Note(4, PlaybackNoteKind.Mine, 1, 0.5, 1, 0.5),
            Note(3, PlaybackNoteKind.Invisible, 2, 1.25, 2, 1.25),
            Note(6, PlaybackNoteKind.Mine, 3, 1.5, 3, 1.5),
        }, display.Notes.ToArray());
        CollectionAssert.AreEqual(new[]
        {
            Control(1, 0.5, PlaybackDisplayControlKind.Bpm, 240),
            Control(1, 0.5, PlaybackDisplayControlKind.Stop, 0.5),
            Control(1, 0.5, PlaybackDisplayControlKind.Scroll, 0),
            Control(1, 0.5, PlaybackDisplayControlKind.Scroll, -1),
        }, display.Controls.ToArray());
        CollectionAssert.AreEqual(new[]
        {
            new PlaybackMeasureLine(0, Point(0, 0)),
            new PlaybackMeasureLine(0, Point(0, 0)),
            new PlaybackMeasureLine(1, Point(2, 1.25)),
            new PlaybackMeasureLine(2, Point(2, 1.25)),
            new PlaybackMeasureLine(3, Point(3, 1.5)),
        }, display.Measures.ToArray());
        Assert.AreEqual(5, chart.TotalNoteCount);
        Assert.AreEqual(TimeSpan.FromSeconds(1.5), chart.Duration);
        Assert.AreEqual(baseline.Duration, chart.Duration);
        CollectionAssert.AreEqual(baseline.CountTimes.ToArray(), chart.CountTimes.ToArray());
        CollectionAssert.AreEqual(baseline.AudioEvents.ToArray(), chart.AudioEvents.ToArray());
        CollectionAssert.AreEqual(new[] { 0.5, 0.5, 1.25, 1.25, 1.5 },
            chart.AudioEvents.Select(item => item.Start.ToTimeSpan().TotalSeconds).ToArray());
    }

    /// <summary>モード名の正規化と物理入力番号の範囲を確認し、非対応レーンでも音・進行の採否を維持します。</summary>
    [TestMethod]
    [DataRow("beat-5k", (int)PlaybackLaneMode.Beat5, new[] { 1, 5, 8 })]
    [DataRow(" BEAT-7K ", (int)PlaybackLaneMode.Beat7, new[] { 1, 5, 6, 8 })]
    [DataRow("beat-10k", (int)PlaybackLaneMode.Beat10, new[] { 1, 5, 8, 9, 13, 16 })]
    [DataRow("keyboard-24k", (int)PlaybackLaneMode.Keyboard24, new[] { 1, 5, 6, 8, 9, 13, 14, 16, 26 })]
    [DataRow("keyboard-24k-double", (int)PlaybackLaneMode.Keyboard48, new[] { 1, 5, 6, 8, 9, 13, 14, 16, 26, 27, 52 })]
    [DataRow("other-layout", (int)PlaybackLaneMode.Unsupported, new int[0])]
    public void BmsonFiltersDisplayByPhysicalLane(string hint, int expected, int[] lanes)
    {
        const string input = """
            {"info":{"init_bpm":120,"mode_hint":"mode"},
             "sound_channels":[{"name":"a.wav","notes":[{"x":0,"y":0},{"x":1,"y":1},{"x":5,"y":5},
                {"x":6,"y":6},{"x":8,"y":8},{"x":9,"y":9},{"x":13,"y":13},{"x":14,"y":14},{"x":16,"y":16},
                {"x":26,"y":26},{"x":27,"y":27},{"x":52,"y":52},{"x":53,"y":53}]}]}
            """;
        PlaybackChart chart = Parse(input.Replace("\"mode\"", "\"" + hint + "\"", StringComparison.Ordinal));
        PlaybackDisplayData display = chart.CreateDisplayData();
        Assert.AreEqual(hint, chart.ModeHint);
        Assert.AreEqual((PlaybackLaneMode)expected, display.Mode);
        CollectionAssert.AreEqual(lanes, display.Notes.Select(note => note.Lane).Order().ToArray());
        Assert.AreEqual(13, chart.AudioEvents.Count);
        Assert.AreEqual(12, chart.TotalNoteCount);
    }

    /// <summary>数える始終点を分け、通常LNの終点をCN・HCNと同じ打鍵数にする誤りを検出します。</summary>
    [TestMethod]
    [DataRow(1, (int)PlaybackNoteKind.Long, 100d)]
    [DataRow(2, (int)PlaybackNoteKind.Charge, 160d)]
    [DataRow(3, (int)PlaybackNoteKind.HellCharge, 160d)]
    public void MainBpmCountsChargeEndingsButNotLongEndings(int kind, int expected, double bpm)
    {
        PlaybackChart bms = LoadBms($"#BPM 100\n#LNMODE {kind}\n#BPM01 160\n#00008:0001\n#00051:0101\n#00052:0101\n#00013:0001\n");
        PlaybackChart bmson = Parse($$"""
            {"info":{"init_bpm":100,"ln_type":{{kind}}},
             "bpm_events":[{"y":240,"bpm":160}],
             "sound_channels":[{"name":"a.wav","notes":[{"x":1,"y":0,"l":240},{"x":2,"y":0,"l":240},{"x":3,"y":240}]}]}
            """);
        foreach (PlaybackChart chart in new[] { bms, bmson })
        {
            PlaybackDisplayData display = chart.CreateDisplayData();
            Assert.AreEqual(bpm, display.MainBpm);
            Assert.IsTrue(display.Notes.Where(note => note.Lane is 1 or 2).All(note => note.Kind == (PlaybackNoteKind)expected));
            Assert.AreEqual(5, chart.TotalNoteCount);
        }
    }

    /// <summary>同数の主BPMに既存の走査順を使い、無打鍵なら有効な初期BPMを返します。</summary>
    [TestMethod]
    public void MainBpmBreaksTiesByJavaBucketOrderAndDefaultsToInitialWithoutHits()
    {
        Assert.AreEqual(160d, LoadBms("#BPM 100\n#BPM01 160\n#00008:0001\n#00011:0101\n").CreateDisplayData().MainBpm);
        Assert.AreEqual(125d, LoadBms("#BPM 125\n#BPM01 150\n#00008:0001\n#00031:01\n").CreateDisplayData().MainBpm);
        Assert.AreEqual(160d, Parse("""
            {"info":{"init_bpm":100},"bpm_events":[{"y":240,"bpm":160}],
             "sound_channels":[{"notes":[{"x":1,"y":0},{"x":1,"y":240}]}]}
            """).CreateDisplayData().MainBpm);
        Assert.AreEqual(125d, Parse("""
            {"info":{"init_bpm":125},"bpm_events":[{"y":240,"bpm":150}],
             "sound_channels":[{"notes":[{"x":0,"y":0}]}]}
            """).CreateDisplayData().MainBpm);
    }

    /// <summary>120 BPMで100秒に1打鍵、240 BPMで0.25秒に2打鍵を置き、滞在時間で主BPMを選ぶ誤りを検出します。</summary>
    [TestMethod]
    public void MainBpmFollowsHitCountWithUnequalTempoDurations()
    {
        PlaybackChart chart = Parse("""
            {"info":{"init_bpm":120,"resolution":240},"lines":[],
             "bpm_events":[{"y":48000,"bpm":240}],
             "sound_channels":[{"name":"a.wav","notes":[{"x":1,"y":0},{"x":1,"y":48000},{"x":1,"y":48240}]}]}
            """);
        CollectionAssert.AreEqual(new[] { 0d, 100d, 100.25 },
            chart.AudioEvents.Select(item => item.Start.ToTimeSpan().TotalSeconds).ToArray());
        Assert.AreEqual(240d, chart.CreateDisplayData().MainBpm);
    }

    private static PlaybackChart LoadBms(string source, string extension = ".bms", int? randomChoice = null)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = Path.Combine(workspace.RootDirectory, "display" + extension);
        File.WriteAllText(path, source);
        return randomChoice is int choice
            ? PlaybackChart.FromBms(new BMSFile(path, new Queue<int>([choice])))
            : PlaybackChart.Load(path);
    }

    private static PlaybackDisplayPoint Point(double beat, double seconds) => new(beat, TimeSpan.FromSeconds(seconds));
    private static PlaybackDisplayControl Control(double beat, double seconds, PlaybackDisplayControlKind kind, double value) =>
        new(Point(beat, seconds), kind, value);
    private static PlaybackDisplayNote Note(int lane, PlaybackNoteKind kind, double startBeat, double startTime, double endBeat, double endTime) =>
        new(lane, kind, Point(startBeat, startTime), Point(endBeat, endTime));
}
