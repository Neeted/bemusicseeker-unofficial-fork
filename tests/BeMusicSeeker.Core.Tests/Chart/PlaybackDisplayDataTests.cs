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

    /// <summary>SPは採用枝・BASE62・最後の有効指定を使い、STOP前の同時刻と同値の補間先を残します。SPだけの末尾が音や打点を延ばす誤りも検出します。</summary>
    [TestMethod]
    public void BmsSpeedUsesIndependentIdsAndTheUnchangedClock()
    {
        const string source = """
            #BASE 62
            #BPM 120
            #WAV01 beat.wav
            #STOP01 48
            #SCROLLAa -1
            #000SC:00Aa
            #00009:0001
            #00011:01010101
            """;
        const string extra = """

            #RANDOM 2
            #IF 1
            #SPEEDAa 5
            #SPEEDAa 2.5e-1
            #SPEEDAa Infinity
            #SPEEDAa NaN
            #SPEEDAa 1e999
            #SPEEDAa 99x
            #SPEEDaa -2
            #SPEEDab -0
            #SPEED00 9
            #000SP:Aa00Aa00aaAaaaab
            #000SP:00000000Aa000000
            #000SP:ZZ
            #002SP:00aa
            #ELSE
            #SPEEDAa 20
            #001SP:Aa
            #ENDIF
            #ENDRANDOM
            """;
        PlaybackChart baseline = LoadBms(source);
        PlaybackChart chart = LoadBms(source + extra, randomChoice: 1);
        PlaybackDisplayData display = chart.CreateDisplayData();
        Assert.IsTrue(display.IsBms);
        CollectionAssert.AreEqual(new[]
        {
            new PlaybackDisplaySpeed(Point(0, 0), 0.25),
            new PlaybackDisplaySpeed(Point(1, 0.5), 0.25),
            new PlaybackDisplaySpeed(Point(2, 1), 0.25),
            new PlaybackDisplaySpeed(Point(2.5, 1.75), 0.25),
            new PlaybackDisplaySpeed(Point(3, 2), -2),
            new PlaybackDisplaySpeed(Point(3.5, 2.25), -0d),
            new PlaybackDisplaySpeed(Point(10, 5.5), -2),
        }, display.Speeds.ToArray());
        Assert.IsTrue(double.IsNegative(display.Speeds[^2].Value));
        Assert.AreEqual(TimeSpan.FromSeconds(2.5), chart.Duration);
        Assert.AreEqual(baseline.Duration, chart.Duration);
        Assert.AreEqual(baseline.TotalNoteCount, chart.TotalNoteCount);
        CollectionAssert.AreEqual(baseline.AudioEvents.ToArray(), chart.AudioEvents.ToArray());
        CollectionAssert.AreEqual(baseline.CreateDisplayData().Controls.ToArray(), display.Controls.ToArray());
        CollectionAssert.AreEqual(baseline.CreateDisplayData().Measures.ToArray(), display.Measures.ToArray());
        CollectionAssert.AreEqual(baseline.CreateDisplayData().Notes.ToArray(), display.Notes.ToArray());
        PlaybackDisplayData normal = LoadBms("#BPM 120\n#SPEEDaa 5\n#SPEEDAa 2\n#000SP:aaAa\n#00011:01").CreateDisplayData();
        CollectionAssert.AreEqual(new[] { 2d, 2d }, normal.Speeds.Select(point => point.Value).ToArray());
    }

    /// <summary>採用枝の素材、同じ時計の2・4・6秒、04・07・0Aの各層で同位置の最後の非00参照が巻き戻し後も選ばれることを確認します。</summary>
    [TestMethod]
    public void BmsBgaUsesSelectedDefinitionsAndRestoresLayersWhenSeeking()
    {
        const string source = """
            #BPM 120
            #BASE 62
            #BPM01 60
            #RANDOM 1
            #IF 1
            #WAV01 tone.wav
            #BMP00 PoorDefault.png
            #BMP01 First.png
            #BMP02 Selected.PNG
            #BMPaa Clip.AVI
            #BMPAA Upper.PNG
            #BMP03 PoorChannel.png
            #00006:03
            #00108:01
            #00111:0101
            #00104:01
            #00104:0200
            #00104:0000
            #00104:0001
            #00107:aa
            #0010A:aa
            #0010A:AA
            #0010A:00
            #00211:01
            #00204:ZZ
            #00207:AA
            #00207:aa
            #00207:00
            #ELSE
            #BMP02 Rejected.png
            #00104:01
            #ENDIF
            #ENDRANDOM
            """;
        PlaybackChart chart = LoadBms(source);
        PlaybackBgaTimeline bga = chart.CreateBgaTimeline();
        Assert.IsTrue(bga.BlackKeyLayers);
        CollectionAssert.AreEqual(new[] { 2d, 4d, 6d },
            chart.AudioEvents.Select(item => item.Start.ToTimeSpan().TotalSeconds).ToArray());
        CollectionAssert.Contains(chart.Bms?.Resources.FilePaths.ToArray(), "selected.bmp");
        Assert.IsNull(bga.GetEvent(0, TimeSpan.FromSeconds(1)));
        Assert.AreEqual(BgaAt(2, "Selected.PNG"), bga.GetEvent(0, TimeSpan.FromSeconds(2)));
        Assert.AreEqual(BgaAt(4, "First.png"), bga.GetEvent(0, TimeSpan.FromSeconds(4)));
        Assert.AreEqual(BgaAt(6, null), bga.GetEvent(0, TimeSpan.FromSeconds(6)));
        Assert.AreEqual(BgaAt(6, "Clip.AVI"), bga.GetEvent(1, TimeSpan.FromSeconds(6)));
        Assert.AreEqual(BgaAt(2, "Clip.AVI"), bga.GetEvent(1, TimeSpan.FromSeconds(3)));
        Assert.AreEqual(BgaAt(2, "Upper.PNG"), bga.GetEvent(2, TimeSpan.FromSeconds(3)));
        Assert.AreEqual(BgaAt(2, "Selected.PNG"), bga.GetEvent(0, TimeSpan.FromSeconds(3)));
    }

    /// <summary>同じ小節の0AがBPM変更後の拍長で発火し、STOPの時間は同位置より後の発火だけに加わることを確認します。</summary>
    [TestMethod]
    public void BmsUpperLayerUsesTempoAndStopWithinTheMeasure()
    {
        const string source = """
            #BPM 120
            #BPM01 60
            #STOP01 48
            #BMP01 Before.png
            #BMP02 AtStop.png
            #BMP03 After.png
            #00108:00010000
            #00109:0001
            #0010A:0000000102000300
            """;
        PlaybackBgaTimeline bga = LoadBms(source).CreateBgaTimeline();
        // 小節は2秒から始まり、最初の1拍は0.5秒、以降は1秒/拍。2拍進んだ位置で1秒停止します。
        Assert.AreEqual(BgaAt(3, "Before.png"), bga.GetEvent(2, TimeSpan.FromSeconds(3)));
        Assert.AreEqual(BgaAt(3.5, "AtStop.png"), bga.GetEvent(2, TimeSpan.FromSeconds(3.5)));
        Assert.AreEqual(BgaAt(5.5, "After.png"), bga.GetEvent(2, TimeSpan.FromSeconds(5.5)));
    }

    /// <summary>標準とLR2互換の両方で、0Aだけの後続小節を最後のBPMで時刻化し、音声・曲長・小節線を延ばす誤りを検出します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void BmsUpperLayerAfterLastMeasureDoesNotExtendTheChart(bool useLr2)
    {
        const string source = "#BPM 120\n#BPM01 60\n#WAV01 tone.wav\n#00011:01\n#00108:01\n#00111:01\n";
        PlaybackChart baseline = LoadBms(source, useLr2: useLr2);
        PlaybackChart chart = LoadBms(source + "#BMP01 Tail.png\n#0020A:0001\n#0040A:01\n", useLr2: useLr2);
        PlaybackDisplayData display = chart.CreateDisplayData();
        Assert.AreEqual(TimeSpan.FromSeconds(6), chart.Duration);
        Assert.AreEqual(baseline.Duration, chart.Duration);
        Assert.AreEqual(baseline.LastMeasure, chart.LastMeasure);
        CollectionAssert.AreEqual(baseline.AudioEvents.ToArray(), chart.AudioEvents.ToArray());
        CollectionAssert.AreEqual(baseline.CreateDisplayData().Measures.ToArray(), display.Measures.ToArray());
        PlaybackBgaTimeline bga = chart.CreateBgaTimeline();
        Assert.IsNull(bga.GetEvent(2, chart.Duration));
        Assert.AreEqual(BgaAt(8, "Tail.png"), bga.GetEvent(2, TimeSpan.FromSeconds(8)));
        Assert.AreEqual(BgaAt(14, "Tail.png"), bga.GetEvent(2, TimeSpan.FromSeconds(14)));
    }

    /// <summary>最終位置でBPMが0になる場合、追加レイヤーのためだけに進行が必要になる位置を省きます。</summary>
    [TestMethod]
    public void BmsUpperLayerCannotInvalidateAudioAtTerminalZeroBpm()
    {
        PlaybackChart chart = LoadBms("#BPM 120\n#00011:01\n#00003:000\n#BMP01 Edge.png\n#0010A:0102\n#0020A:02\n");
        Assert.AreEqual(TimeSpan.FromSeconds(2), chart.Duration);
        Assert.AreEqual(0, chart.LastMeasure);
        Assert.AreEqual(BgaAt(2, "Edge.png"), chart.CreateBgaTimeline().GetEvent(2, TimeSpan.MaxValue));
    }

    /// <summary>bmsonの不連続ID、同pulseの順序、制御前時刻、未定義・破損イベントと巻き戻しを実譜面入口で確認します。</summary>
    [TestMethod]
    public void BmsonBgaUsesHeaderIdsAndTheAudioClock()
    {
        const string audio = """
            {"info":{"init_bpm":120,"resolution":240},
             "bpm_events":[{"y":480,"bpm":240}],
             "stop_events":[{"y":480,"duration":480}],
             "sound_channels":[{"name":"tone.wav","notes":[{"x":1,"y":480},{"x":1,"y":720}]}]
            """;
        const string visual = """
            ,"bga":{
               "bga_header":[{"id":501,"name":"Base.PNG"},{"id":7,"name":"Layer.GIF"},{"id":0,"name":"First.png"},
                 {"id":8,"name":[]},{"id":9,"name":"\ud800"}],
               "bga_events":[{"y":960,"id":99},{"y":480,"id":0},{"y":480,"id":501},{"y":720,"id":501},
                 {"y":480,"id":[]},{"y":-1,"id":0},{"y":"\ud800","id":7},{"y":7200000000000000000,"id":7}],
               "layer_events":[{"y":0,"id":7},{"y":480,"id":501},{"y":480,"id":7}],
               "poor_events":[{"y":0,"id":0}]}
            """;
        PlaybackChart baseline = Parse(audio + "}");
        PlaybackChart chart = Parse(audio + visual + "}");
        PlaybackBgaTimeline bga = chart.CreateBgaTimeline();
        Assert.IsFalse(bga.BlackKeyLayers);
        Assert.AreEqual(baseline.Duration, chart.Duration);
        Assert.AreEqual(baseline.LastMeasure, chart.LastMeasure);
        CollectionAssert.AreEqual(baseline.AudioEvents.ToArray(), chart.AudioEvents.ToArray());
        CollectionAssert.AreEqual(new[] { 1d, 1.75d }, chart.AudioEvents.Select(item => item.Start.ToTimeSpan().TotalSeconds).ToArray());
        Assert.IsNull(bga.GetEvent(0, TimeSpan.Zero));
        Assert.AreEqual(BgaAt(0, "Layer.GIF"), bga.GetEvent(1, TimeSpan.Zero));
        Assert.IsNull(bga.GetEvent(2, TimeSpan.MaxValue));
        Assert.AreEqual(BgaAt(2, null), bga.GetEvent(0, TimeSpan.MaxValue));
        Assert.AreEqual(BgaAt(1.75, "Base.PNG"), bga.GetEvent(0, TimeSpan.FromSeconds(1.75)));
        Assert.AreEqual(BgaAt(1, "Layer.GIF"), bga.GetEvent(1, TimeSpan.FromSeconds(1)));
        Assert.AreEqual(BgaAt(1, "Base.PNG"), bga.GetEvent(0, TimeSpan.FromSeconds(1)));
    }

    /// <summary>1.0.0譜面の旧配列名と小文字id、0.21の大文字IDを受理し、各版の時計でベースとレイヤーだけを発火します。</summary>
    [TestMethod]
    [DataRow("1.0.0", "id", 0.25)]
    [DataRow("0.21", "ID", 0.5)]
    public void BmsonBgaReadsLegacyArraysAcrossVersions(string version, string idProperty, double layerSeconds)
    {
        string source = $$$"""
            {"version":"{{{version}}}","info":{"init_bpm":120,"resolution":480},"bga":{
             "bgaHeader":[{"{{{idProperty}}}":37,"name":"Layer.png"},{"{{{idProperty}}}":0,"name":"InfiniteFuture.mp4"}],
             "bgaNotes":[{"y":0,"{{{idProperty}}}":0}],
             "layerNotes":[{"y":240,"{{{idProperty}}}":37}],
             "poorNotes":[{"y":480,"{{{idProperty}}}":37}]}}
            """;
        PlaybackBgaTimeline bga = Parse(source).CreateBgaTimeline();
        Assert.AreEqual(BgaAt(0, "InfiniteFuture.mp4"), bga.GetEvent(0, TimeSpan.MaxValue));
        Assert.AreEqual(BgaAt(layerSeconds, "Layer.png"), bga.GetEvent(1, TimeSpan.MaxValue));
        Assert.IsNull(bga.GetEvent(2, TimeSpan.MaxValue));
    }

    /// <summary>新旧が混在したBGAでは現行の配列とidを優先し、旧配列の連結や明示nullからの復帰を検出します。</summary>
    [TestMethod]
    public void BmsonBgaPrefersPresentModernFields()
    {
        const string source = """
            {"info":{"init_bpm":120,"resolution":240},"bga":{
             "bga_header":[{"id":7,"ID":1,"name":"Current.png"},{"id":null,"ID":88,"name":"Hidden.png"}],
             "bgaHeader":[{"ID":9,"name":"Legacy.png"}],
             "bga_events":[{"y":0,"id":7,"ID":9},{"y":240,"id":88},{"y":480,"id":9},{"y":720,"id":null,"ID":7}],
             "bgaNotes":[{"y":960,"ID":7}],
             "layer_events":null,"layerNotes":[{"y":0,"ID":7}]}}
            """;
        PlaybackBgaTimeline bga = Parse(source).CreateBgaTimeline();
        Assert.AreEqual(BgaAt(0, "Current.png"), bga.GetEvent(0, TimeSpan.Zero));
        Assert.AreEqual(BgaAt(0.5, null), bga.GetEvent(0, TimeSpan.FromSeconds(0.5)));
        Assert.AreEqual(BgaAt(1, null), bga.GetEvent(0, TimeSpan.MaxValue));
        Assert.IsNull(bga.GetEvent(1, TimeSpan.MaxValue));
    }

    /// <summary>拡張子でPMSを確定し、索引前のモードと、同じ生チャンネル22のPMS・DP別の物理レーンを確認します。</summary>
    [TestMethod]
    [DataRow(".pms", (int)PlaybackLaneMode.Popn9, 6)]
    [DataRow(".bms", (int)PlaybackLaneMode.Beat10, 10)]
    public void BmsMapsPmsAndDoublePlay(string extension, int mode, int lane)
    {
        PlaybackChart chart = LoadBms("#BPM 120\n#00022:01\n", extension);
        Assert.AreEqual((PlaybackLaneMode)mode, chart.LaneMode);
        PlaybackDisplayData display = chart.CreateDisplayData();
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
        Assert.AreEqual(baseline.Duration, chart.Duration);
        CollectionAssert.AreEqual(baseline.CountTimes.ToArray(), chart.CountTimes.ToArray());
        CollectionAssert.AreEqual(baseline.AudioEvents.ToArray(), chart.AudioEvents.ToArray());
        CollectionAssert.AreEqual(new[] { 0.5, 0.5, 1.25, 1.25, 1.5 },
            chart.AudioEvents.Select(item => item.Start.ToTimeSpan().TotalSeconds).ToArray());
    }

    /// <summary>索引前のモード名の正規化と物理入力番号の範囲を確認し、非対応レーンでも音・進行の採否を維持します。</summary>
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
        Assert.AreEqual((PlaybackLaneMode)expected, chart.LaneMode);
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

    private static PlaybackChart LoadBms(string source, string extension = ".bms", int? randomChoice = null, bool useLr2 = false)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = Path.Combine(workspace.RootDirectory, "display" + extension);
        File.WriteAllText(path, source);
        return randomChoice is int choice
            ? PlaybackChart.FromBms(new BMSFile(path, new Queue<int>([choice])))
            : useLr2 ? PlaybackChart.Load(path, BmsPlaybackTimingMode.Lr2) : PlaybackChart.Load(path);
    }

    private static PlaybackDisplayPoint Point(double beat, double seconds) => new(beat, TimeSpan.FromSeconds(seconds));
    private static PlaybackBgaEvent BgaAt(double seconds, string? path) => new(TimeSpan.FromSeconds(seconds), path);
    private static PlaybackDisplayControl Control(double beat, double seconds, PlaybackDisplayControlKind kind, double value) =>
        new(Point(beat, seconds), kind, value);
    private static PlaybackDisplayNote Note(int lane, PlaybackNoteKind kind, double startBeat, double startTime, double endBeat, double endTime) =>
        new(lane, kind, Point(startBeat, startTime), Point(endBeat, endTime));
}
