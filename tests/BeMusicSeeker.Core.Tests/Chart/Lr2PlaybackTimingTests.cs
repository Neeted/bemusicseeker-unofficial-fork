using BeMusicSeeker.TestSupport.Files;
using Ribbit.BMS;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class Lr2PlaybackTimingTests
{
    /// <summary>正のSTOPは到達位置を止め、同じ位置の03/08がある場合は変更後のBPMで発音・小節をずらします。</summary>
    [TestMethod]
    [DataRow("", 0.5d, 1.5d, 2.5d)]
    [DataRow("#00003:00F00000", 0.25d, 1d, 1.5d)]
    [DataRow("#00008:00010000", 0.25d, 1d, 1.5d)]
    public void PositiveStopUsesBpmAtTheSamePosition(string bpmChange, double stopSeconds,
        double nextNoteSeconds, double nextMeasureSeconds)
    {
        PlaybackChart chart = Load($"""
            #BPM 120
            #BPM01 240
            #STOP01 48
            #WAV01 beat.wav
            #00009:00010000
            {bpmChange}
            #00011:00010100
            #00111:01
            """);
        PlaybackDisplayData display = chart.CreateDisplayData();
        PlaybackDisplayControl stop = display.Controls.Single(control => control.Kind == PlaybackDisplayControlKind.Stop);
        Assert.AreEqual(TimeSpan.FromSeconds(0.5), stop.Position.Time);
        Assert.AreEqual(stopSeconds, stop.Value, 1e-9);
        Assert.AreEqual(TimeSpan.FromSeconds(nextMeasureSeconds), display.Measures.Single(line => line.Number == 1).Position.Time);
        double[] expected = [0.5d, nextNoteSeconds, nextMeasureSeconds];
        CollectionAssert.AreEqual(expected, AudioStarts(chart));
        CollectionAssert.AreEqual(expected, display.Notes.Select(note => note.Start.Time.TotalSeconds).ToArray());
        Lr2PlaybackClock? clock = chart.Bms?.Lr2Clock;
        Assert.IsNotNull(clock);
        Assert.AreEqual(1d, clock.GetBeatAt(TimeSpan.FromSeconds(0.5 + stopSeconds / 2)), 1e-9);
    }

    /// <summary>未定義・-1・ゼロのSTOPは特殊STOPになり、有効な正値を非正の再宣言で失いません。SC・SPを取り込む誤りも検出します。</summary>
    [TestMethod]
    [DataRow("", 4.75d)]
    [DataRow("#STOP01 -1", 4.75d)]
    [DataRow("#STOP01 0", 4.75d)]
    [DataRow("#STOP01 48\n#STOP01 -1", 7.2d)]
    [DataRow("#STOP01 48\n#STOP01 0", 7.2d)]
    public void IgnoresNonpositiveStopDefinitionsAndScroll(string stopDefinition, double expectedNextNote)
    {
        PlaybackChart chart = Load($"""
            #BPM 25
            #WAV01 note.wav
            {stopDefinition}
            #SCROLL01 -2
            #SPEED01 3
            #000SP:00010000
            #00009:00010000
            #000SC:00010000
            #00011:00000100
            """);
        PlaybackDisplayData display = chart.CreateDisplayData();
        Assert.AreEqual(expectedNextNote, AudioStarts(chart).Single(), 1e-9);
        Assert.AreEqual(expectedNextNote, display.Notes.Single().Start.Time.TotalSeconds, 1e-9);
        Assert.IsEmpty(display.Speeds);
        Assert.IsFalse(display.Controls.Any(control => control.Kind == PlaybackDisplayControlKind.Scroll));
        Lr2PlaybackClock? clock = chart.Bms?.Lr2Clock;
        Assert.IsNotNull(clock);
        Assert.AreEqual(2d, clock.GetBeatAt(TimeSpan.FromSeconds(expectedNextNote)), 1e-9);
    }

    /// <summary>RANDOMの同じ採用枝から曲情報・音・制御を取り、互換制御のIDがWAV/BMPの推定を広げる誤りを検出します。</summary>
    [TestMethod]
    public void UsesOneRandomBranchWithoutChangingResourceEncoding()
    {
        const string source = """
            #BPM 25
            #RANDOM 1
            #IF 1
            #TITLE selected
            #WAV0A selected.wav
            #BMP0B selected.bmp
            #BPMZZ -240
            #STOPG1 -1
            #00009:00G10000
            #00011:00000A00
            #ELSE
            #TITLE rejected
            #WAV0A rejected.wav
            #BMP0B rejected.bmp
            #STOPG1 48
            #00012:0A
            #ENDIF
            """;
        PlaybackChart chart = Load(source);
        BMSFile? bms = chart.Bms;
        Assert.IsNotNull(bms);
        Assert.AreEqual(IndexEncoding.Base16, bms.IndexEncoding);
        Assert.AreEqual("selected.bmp", bms.BmpArray[0xB]);
        Assert.AreEqual("selected", chart.Title);
        Assert.AreEqual(1, chart.TotalNoteCount);
        PlaybackAudioEvent audio = chart.AudioEvents.Single();
        Assert.AreEqual("selected.wav", chart.ResourceNames[audio.ResourceIndex]);
        Assert.AreEqual(TimeSpan.FromSeconds(4.75), audio.Start.ToTimeSpan());
        PlaybackDisplayNote note = chart.CreateDisplayData().Notes.Single();
        Assert.AreEqual(1, note.Lane);
        Assert.AreEqual(TimeSpan.FromSeconds(4.75), note.Start.Time);
    }

    /// <summary>負BPMで逆走を開始し、後続の正08で速度だけ変わっても鏡映を続け、後続の発音とコンボを抑止します。</summary>
    [TestMethod]
    public void ReverseClockMirrorsAndSuppressesLaterPlayback()
    {
        const string source = """
            #BPM 120
            #BPM01 -120
            #BPM02 240
            #WAV01 first.wav
            #WAV02 later.wav
            #00008:00010200
            #00001:01000200
            #00011:00010002
            """;
        PlaybackChart chart = Load(source);
        Lr2PlaybackClock? clock = chart.Bms?.Lr2Clock;
        Assert.IsNotNull(clock);
        Assert.AreEqual(TimeSpan.FromSeconds(0.5), clock.ReverseTime);
        Assert.AreEqual(0.5d, clock.GetBeatAt(TimeSpan.FromSeconds(0.75)), 1e-9);
        Assert.AreEqual(-0.5d, clock.GetBeatAt(TimeSpan.FromSeconds(1.125)), 1e-9);
        // 最終小節末は1.5秒。長音などで再生が続く間は、最終BPMで逆走を続けます。
        Assert.AreEqual(-4d, clock.GetBeatAt(TimeSpan.FromSeconds(2)), 1e-9);
        Assert.IsTrue(clock.IsDispatched(TimeSpan.FromSeconds(0.5)));
        Assert.IsFalse(clock.IsDispatched(TimeSpan.FromSeconds(1.125)));
        CollectionAssert.AreEqual(new[] { 0d, 0.5d }, AudioStarts(chart));
        var displayIndex = new BMSPlayerDisplayIndex(chart);
        Assert.AreEqual(0, displayIndex.GetNoteStatisticsAt(TimeSpan.FromMilliseconds(499)).Combo);
        Assert.AreEqual(1, displayIndex.GetNoteStatisticsAt(TimeSpan.FromMilliseconds(500)).Combo);
        Assert.AreEqual(1, displayIndex.GetNoteStatisticsAt(TimeSpan.FromSeconds(1.5)).Combo);
        Assert.AreEqual(2, chart.TotalNoteCount);
        Assert.AreEqual(2, chart.CreateDisplayData().Notes.Count);
    }

    /// <summary>特殊STOPで前後するBGAの3層をシークで引き直し、逆走後も最後に発火した素材と起点時刻を保ちます。</summary>
    [TestMethod]
    public void BgaLayersFollowSpecialStopAndStayActiveThroughReverse()
    {
        PlaybackChart chart = Load($"""
            #BPM 25
            #BPM01 -25
            #BPM02 50
            #STOP01 -1
            #BMP01 base-a.bmp
            #BMP02 base-b.bmp
            #BMP03 layer.bmp
            #BMP04 upper.bmp
            #BMP05 later-base.bmp
            #BMP06 later-layer.bmp
            #BMP07 later-upper.bmp
            #00002:0.125
            {Channel("09", (38, "01"))}
            {Channel("08", (43, "01"), (44, "02"))}
            {Channel("04", (38, "01"), (39, "02"), (45, "05"))}
            {Channel("07", (40, "03"), (46, "06"))}
            {Channel("0A", (41, "04"), (47, "07"))}
            """);
        PlaybackBgaTimeline bga = chart.CreateBgaTimeline();

        var baseA = new PlaybackBgaEvent(TimeSpan.FromMilliseconds(950), "base-a.bmp");
        var baseB = new PlaybackBgaEvent(TimeSpan.FromMilliseconds(925), "base-b.bmp");
        var layer = new PlaybackBgaEvent(TimeSpan.FromMilliseconds(950), "layer.bmp");
        var upper = new PlaybackBgaEvent(TimeSpan.FromMilliseconds(975), "upper.bmp");
        AssertLayersAt(940, baseB, null, null);
        AssertLayersAt(965, baseA, layer, null);
        AssertLayersAt(940, baseB, null, null);
        AssertLayersAt(975, baseA, layer, upper);
        AssertLayersAt(1100, baseA, layer, upper);
        PlaybackBgaEvent? upperInReverse = bga.GetEvent(2, TimeSpan.FromMilliseconds(1100));
        Assert.AreEqual<TimeSpan?>(TimeSpan.FromMilliseconds(125),
            TimeSpan.FromMilliseconds(1100) - upperInReverse?.Start);

        void AssertLayersAt(int milliseconds, PlaybackBgaEvent baseEvent, PlaybackBgaEvent? middleEvent,
            PlaybackBgaEvent? upperEvent)
        {
            var time = TimeSpan.FromMilliseconds(milliseconds);
            CollectionAssert.AreEqual(new PlaybackBgaEvent?[] { baseEvent, middleEvent, upperEvent },
                new[] { bga.GetEvent(0, time), bga.GetEvent(1, time), bga.GetEvent(2, time) }, $"{milliseconds}msのBGA");
        }

        static string Channel(string channel, params (int Slot, string Id)[] references)
        {
            // BPM25の1/8小節を48分割すると、通常の一枠は25msです。
            string[] slots = new string[48];
            Array.Fill(slots, "00");
            foreach ((int slot, string id) in references)
            {
                slots[slot] = id;
            }
            return "#000" + channel + ":" + string.Concat(slots);
        }
    }

    /// <summary>未定義08を互換では負BPMとして発火させ、標準時刻は従来どおり進めます。</summary>
    [TestMethod]
    public void UndefinedExtendedBpmReversesOnlyInLr2()
    {
        const string source = "#BPM 120\n#WAV01 note.wav\n#00008:00010000\n#00011:00000100\n";
        PlaybackChart chart = Load(source);
        Lr2PlaybackClock? clock = chart.Bms?.Lr2Clock;
        Assert.IsNotNull(clock);
        Assert.AreEqual(TimeSpan.FromSeconds(0.5), clock.ReverseTime);
        Assert.AreEqual(0, chart.AudioEvents.Count);
        Assert.AreEqual(1d, AudioStarts(Load(source, lr2: false)).Single());
    }

    /// <summary>時刻を持てない基底負BPMまたはゼロ08は既存の譜面入力失敗へ渡し、標準の従来時刻を保持します。</summary>
    [TestMethod]
    [DataRow("#BPM -120", 6d / 13)]
    [DataRow("#BPM 120\n#BPM01 0\n#00008:01000000", 0.5d)]
    public void RejectsUnusableTimingWithoutChangingStandard(string timing, double standardNoteSeconds)
    {
        string source = timing + "\n#WAV01 note.wav\n#00011:00010000\n";
        BMSFile.InvalidBmsFileException exception = Assert.ThrowsExactly<BMSFile.InvalidBmsFileException>(() => Load(source));
        Assert.IsTrue(exception.IsInputFailure);
        Assert.AreEqual(standardNoteSeconds, AudioStarts(Load(source, lr2: false)).Single(), 1e-7);
    }

    /// <summary>
    /// LR2互換の小節長（02）は空白を除かずatof相当で先頭の数値を読み、正の値だけを更新する。
    /// 標準方式の規則（空白除去、桁区切り）を使う誤りや、数値でも0の定義が直前の値を消す誤りを検出する。
    /// </summary>
    [TestMethod]
    [DataRow("#00002:0.75abc", 1.5d)]
    [DataRow("#00002:0.75\n#00002:1,5", 2d)]
    [DataRow("#00002:0.75\n#00002:0. 5", 1.5d)]
    public void Lr2MeasureLengthReadsTheLeadingNumberLikeAtof(string definition, double expectedSeconds)
    {
        PlaybackChart chart = Load($"#BPM 120\n#WAV01 note.wav\n{definition}\n#00111:01\n");
        Assert.AreEqual(expectedSeconds, AudioStarts(chart).Single(), 1e-9);
    }

    /// <summary>
    /// 指数表記の拡張BPMと大きなBPMの下のSTOPで、標準方式の絶対tickと両方式の音の開始時刻が一致する。
    /// 指数表記を読み損なって拡張BPMが無視され、時刻が大きく変わる誤りを検出する。
    /// </summary>
    [TestMethod]
    public void ExponentExtendedBpmGivesTheSameStartInBothModes()
    {
        const string source = "#BPM 130\n#BPM02 1.3E+07\n#STOP01 400000\n#WAV01 note.wav\n#00008:02\n#00009:01\n#00111:01\n";
        PlaybackChart standard = Load(source, lr2: false);
        Assert.AreEqual(384800L, standard.Bms?.Measures[1].Note1PVis01.Single().AbsoluteTime.Ticks);
        Assert.AreEqual(0.03848d, AudioStarts(standard).Single(), 1e-6);
        Assert.AreEqual(0.03848d, AudioStarts(Load(source)).Single(), 1e-6);
    }

    private static PlaybackChart Load(string text, bool lr2 = true)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = Path.Combine(workspace.RootDirectory, "timing.bms");
        File.WriteAllText(path, text);
        return lr2 ? PlaybackChart.Load(path, BmsPlaybackTimingMode.Lr2) : PlaybackChart.Load(path);
    }

    private static double[] AudioStarts(PlaybackChart chart) =>
        chart.AudioEvents.Select(audio => audio.Start.ToTimeSpan().TotalSeconds).ToArray();
}
