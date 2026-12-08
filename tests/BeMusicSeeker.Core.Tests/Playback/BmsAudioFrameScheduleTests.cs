using System.Text;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using Ribbit.BMS;
using Ribbit.Media.Audio;

namespace BeMusicSeeker.Tests;

/// <summary>譜面の五群選択、snapshot、安定順、同frame正規化を検証します。</summary>
[TestClass]
public sealed class BmsAudioFrameScheduleTests
{
    /// <summary>
    /// bmsonの連続音の出力frameが別channelと衝突しても、channelごとの音声区間を混同せず同じ物理EOFまで独立して再生する。
    /// </summary>
    [TestMethod]
    public void BmsonContinuationRunsKeepIndependentChannelsAtCollidingOutputFrames()
    {
        PlaybackChart chart = BmsonPlaybackFixture.Parse("{\"info\":{\"init_bpm\":16000},\"sound_channels\":[{\"name\":\"same.wav\",\"notes\":[{\"y\":0},{\"y\":1,\"c\":true},{\"y\":3,\"c\":true}]},{\"name\":\"same.wav\",\"notes\":[{\"y\":1}]}]}");
        var resource = new BmsAudioResource("same.wav", new DecodedAudio(32000, AudioChannelLayout.CreateBassOutput(1), new float[10]), 1);
        var schedule = BmsAudioFrameSchedule.Create(chart, 32000, new[] { resource, resource });
        CollectionAssert.AreEqual(new long[] { 0, 0, 1 }, chart.AudioEvents.Where(item => item.ResourceIndex == 0)
            .Select(item => item.SourceStart.ToSourceFrame(32000)).ToArray());
        Assert.AreEqual(2, schedule.Events.Count);
        CollectionAssert.AreEqual(new[] { 0, 1 }, schedule.Events.Select(item => item.WavIndex).ToArray());
        CollectionAssert.AreEqual(new long[] { 0, 0 }, schedule.Events.Select(item => item.StartFrame).ToArray());
        Assert.IsTrue(schedule.Events.All(item => item.SourceStartFrame == 0 && item.SourceEndFrame == 10 && item.EndFrame == 10));
        Assert.IsTrue(schedule.Events.All(item => item.NextSameIndexStartFrame == null));
    }

    /// <summary>
    /// 44.1kHzと48kHzの相互変換では連続音を物理EOFまでの一イベントへ統合し、後続の論理noteや欠落音源で音を延長しない。
    /// </summary>
    [TestMethod]
    [DataRow(44100, 48000, 91L, 100L, 101L)]
    [DataRow(48000, 44100, 99L, 92L, 92L)]
    public void BmsonContinuationRunResolvesPhysicalEofWithoutExtendingAtLaterLogicalNotes(int sourceRate, int outputRate, long sourceStart, long start, long end)
    {
        PlaybackChart chart = BmsonPlaybackFixture.Parse("{\"info\":{\"init_bpm\":120},\"sound_channels\":[{\"notes\":[{\"y\":0},{\"y\":1,\"c\":true},{\"y\":2,\"c\":true}]}]}");
        var resource = new BmsAudioResource("test.wav", new DecodedAudio(sourceRate, AudioChannelLayout.CreateBassOutput(1), new float[checked((int)sourceStart + 1)]), 1);
        var schedule = BmsAudioFrameSchedule.Create(chart, outputRate, new[] { resource });
        Assert.AreEqual(3, chart.AudioEvents.Count);
        Assert.AreEqual(sourceStart, chart.AudioEvents[1].SourceStart.ToSourceFrame(sourceRate));
        Assert.AreEqual(start, chart.AudioEvents[1].Start.ToOutputFrame(outputRate));
        Assert.AreEqual(1, schedule.Events.Count);
        Assert.AreEqual(0L, schedule.Events[0].SourceStartFrame);
        Assert.AreEqual(0L, schedule.Events[0].StartFrame);
        Assert.AreEqual(sourceStart + 1, schedule.Events[0].SourceEndFrame);
        Assert.AreEqual(end, schedule.Events[0].EndFrame);
        var missing = BmsAudioFrameSchedule.Create(chart, outputRate, new BmsAudioResource?[] { null });
        Assert.AreEqual(0, missing.Events.Count);
    }

    /// <summary>
    /// BGM・両者の可視音・長押し音だけを必要音源へ含め、不可視・地雷・長押し終端を再生イベントへ混入させない。
    /// </summary>
    [TestMethod]
    public void RequiredIndicesComeOnlyFromTheFiveAudioGroups()
    {
        (TemporaryDirectory directory, BMSFile bms) = CreateChart();
        using TemporaryDirectory directoryCleanup = directory;
        BMSFile.Chart chart = bms.Measures[0];
        chart.Note1PVis01.Clear();
        Add(chart.Bgm, chart, 1, BMSFile.Chart.Note.NoteType.BGM, 0);
        Add(chart.Note1PVis01, chart, 2, BMSFile.Chart.Note.NoteType.NOTE_1P_VISIBLE_01, 0);
        Add(chart.Note2PVis01, chart, 3, BMSFile.Chart.Note.NoteType.NOTE_2P_VISIBLE_01, 0);
        Add(chart.Note1PLng01, chart, 4, BMSFile.Chart.Note.NoteType.NOTE_1P_LONG_01, 0);
        Add(chart.Note2PLng01, chart, 5, BMSFile.Chart.Note.NoteType.NOTE_2P_LONG_01, 0);
        Add(chart.Note1PInv01, chart, 6, BMSFile.Chart.Note.NoteType.NOTE_1P_INVISIBLE_01, 0);
        Add(chart.Note2PBom01, chart, 7, BMSFile.Chart.Note.NoteType.NOTE_2P_BOMB_01, 0);
        Add(chart.Note1PLng02, chart, 8, BMSFile.Chart.Note.NoteType.NOTE_1P_LONG_END_02, 0);

        CollectionAssert.AreEqual(
            new[] { 1, 2, 3, 4, 5 },
            BmsAudioFrameSchedule.GetRequiredAudioIndices(bms));
        Assert.AreEqual(5, BmsAudioFrameSchedule.Create(bms, 48000).Events.Count);
    }

    /// <summary>
    /// 負時刻と同frame衝突を零frameへ揃えて群順を保ち、同音源の次開始と検索境界を正しく求め元noteの後変更を反映しない。
    /// </summary>
    [TestMethod]
    public void EventsUseSnapshotsClampingStableGroupOrderAndSameIndexCollisionRules()
    {
        (TemporaryDirectory directory, BMSFile bms) = CreateChart();
        using TemporaryDirectory directoryCleanup = directory;
        BMSFile.Chart chart = bms.Measures[0];
        chart.Note1PVis01.Clear();
        BMSFile.Chart.Note earliest = Add(
            chart.Bgm,
            chart,
            1,
            BMSFile.Chart.Note.NoteType.BGM,
            -20);
        Add(chart.Bgm, chart, 1, BMSFile.Chart.Note.NoteType.BGM, 80);
        Add(chart.Bgm, chart, 2, BMSFile.Chart.Note.NoteType.BGM, 100);
        BMSFile.Chart.Note sameIndexAtFrameOne = Add(
            chart.Note1PVis01,
            chart,
            2,
            BMSFile.Chart.Note.NoteType.NOTE_1P_VISIBLE_01,
            300);
        Add(chart.Note1PLng01, chart, 3, BMSFile.Chart.Note.NoteType.NOTE_1P_LONG_01, 100);
        Add(chart.Note2PLng01, chart, 4, BMSFile.Chart.Note.NoteType.NOTE_2P_LONG_01, 100);
        Add(chart.Note1PVis02, chart, 5, BMSFile.Chart.Note.NoteType.NOTE_1P_VISIBLE_02, 100);
        Add(chart.Note2PVis02, chart, 6, BMSFile.Chart.Note.NoteType.NOTE_2P_VISIBLE_02, 100);
        Add(chart.Note1PVis01, chart, 2, BMSFile.Chart.Note.NoteType.NOTE_1P_VISIBLE_01, 500);

        var schedule = BmsAudioFrameSchedule.Create(bms, 48000);
        BmsAudioFrameEvent[] atFrameZero = schedule.Events
            .Where(item => item.StartFrame == 0)
            .ToArray();

        CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5, 6 }, atFrameZero.Select(item => item.WavIndex).ToArray());
        Assert.AreEqual(TimeSpan.FromTicks(-20), atFrameZero[0].AbsoluteTime);
        Assert.AreEqual(0L, atFrameZero[0].StartFrame);

        BmsAudioFrameEvent[] wavTwo = schedule.Events.Where(item => item.WavIndex == 2).ToArray();
        Assert.AreEqual(3, wavTwo.Length);
        Assert.AreEqual(0L, wavTwo[0].StartFrame);
        Assert.AreEqual(1L, wavTwo[0].NextSameIndexStartFrame);
        Assert.AreEqual(1L, wavTwo[1].StartFrame);
        Assert.AreEqual(2L, wavTwo[1].NextSameIndexStartFrame);
        Assert.IsNull(wavTwo[2].NextSameIndexStartFrame);
        Assert.AreEqual(7, schedule.LowerBoundStartFrame(2));
        Assert.AreEqual(schedule.Events.Count, schedule.LowerBoundStartFrame(3));

        earliest.AbsoluteTime = TimeSpan.FromSeconds(3);
        sameIndexAtFrameOne.AbsoluteTime = TimeSpan.FromSeconds(4);
        Assert.AreEqual(TimeSpan.FromTicks(-20), schedule.Events[0].AbsoluteTime);
        Assert.AreEqual(300, wavTwo[1].AbsoluteTime.Ticks);
    }

    /// <summary>
    /// 過去の長音とシーク直前の別音を、途中に多数の終了済み短音があっても発音順に復元する。
    /// 物理EOFと同WAVの打切りがシーク位置に一致する音は除き、同位置から始まる複数の音は先行予約側だけに残す。
    /// </summary>
    [TestMethod]
    public void SeekCandidatesKeepStableOverlapsAcrossExpiredBlocksAndSplitAtTheSeekFrame()
    {
        const int rate = 10000;
        const int ticksPerFrame = 1000;
        (TemporaryDirectory directory, BMSFile bms) = CreateChart();
        using TemporaryDirectory directoryCleanup = directory;
        BMSFile.Chart chart = bms.Measures[0];
        chart.Note1PVis01.Clear();
        Add(chart.Bgm, chart, 2, BMSFile.Chart.Note.NoteType.BGM, 0);
        Add(chart.Bgm, chart, 1, BMSFile.Chart.Note.NoteType.BGM, 0);
        Add(chart.Bgm, chart, 4, BMSFile.Chart.Note.NoteType.BGM, 0);
        for (int frame = 1; frame <= 270; frame++)
        {
            Add(chart.Bgm, chart, 3, BMSFile.Chart.Note.NoteType.BGM, frame * ticksPerFrame);
        }
        Add(chart.Bgm, chart, 5, BMSFile.Chart.Note.NoteType.BGM, 280 * ticksPerFrame);
        Add(chart.Bgm, chart, 7, BMSFile.Chart.Note.NoteType.BGM, 290 * ticksPerFrame);
        Add(chart.Bgm, chart, 4, BMSFile.Chart.Note.NoteType.BGM, 300 * ticksPerFrame);
        Add(chart.Bgm, chart, 6, BMSFile.Chart.Note.NoteType.BGM, 300 * ticksPerFrame);

        BmsAudioResource sustain = CreateAudioResource(rate, 450);
        BmsAudioResource shortSound = CreateAudioResource(rate, 1);
        BmsAudioResource physicalEof = CreateAudioResource(rate * 2, 39); // 20出力frameなので、280からframe 300で終わる。
        BmsAudioResource recent = CreateAudioResource(rate, 20);
        var schedule = BmsAudioFrameSchedule.Create(PlaybackChart.FromBms(bms), rate,
            [null, sustain, sustain, shortSound, sustain, physicalEof, sustain, recent]);

        CollectionAssert.AreEqual(new[] { (2, 0L), (1, 0L), (4, 0L), (5, 280L), (7, 290L) },
            schedule.GetSeekCandidates(299).Select(item => (item.WavIndex, item.StartFrame)).ToArray());
        CollectionAssert.AreEqual(new[] { (2, 0L), (1, 0L), (7, 290L) },
            schedule.GetSeekCandidates(300).Select(item => (item.WavIndex, item.StartFrame)).ToArray());
        CollectionAssert.AreEqual(new[] { 4, 6 }, schedule.Events.Skip(schedule.LowerBoundStartFrame(300))
            .TakeWhile(item => item.StartFrame == 300).Select(item => item.WavIndex).ToArray());
        CollectionAssert.AreEqual(new[] { (2, 0L), (1, 0L), (7, 290L), (4, 300L), (6, 300L) },
            schedule.GetSeekCandidates(301).Select(item => (item.WavIndex, item.StartFrame)).ToArray());
    }

    private static BmsAudioResource CreateAudioResource(int rate, int frameCount) =>
        new("test.wav", new DecodedAudio(rate, AudioChannelLayout.CreateBassOutput(1), new float[frameCount]), 1);

    private static (TemporaryDirectory Directory, BMSFile Bms) CreateChart()
    {
        var directory = new TemporaryDirectory();
        string path = directory.File("schedule.bms");
        File.WriteAllText(
            path,
            "#PLAYER 1\n#TITLE schedule\n#BPM 120\n#WAV01 dummy.wav\n#00011:01\n",
            Encoding.ASCII);
        return (directory, new BMSFile(path));
    }

    private static BMSFile.Chart.Note Add(
        System.Collections.Generic.ICollection<BMSFile.Chart.Note> collection,
        BMSFile.Chart chart,
        int index,
        BMSFile.Chart.Note.NoteType type,
        long absoluteTicks)
    {
        var note = new BMSFile.Chart.Note(chart, type)
        {
            Index = index,
            AbsoluteTime = TimeSpan.FromTicks(absoluteTicks)
        };
        collection.Add(note);
        return note;
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly TestWorkspace workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        private string path => workspace.RootDirectory;


        internal string File(string name) => Path.Combine(path, name);

        public void Dispose() => workspace.Dispose();
    }
}
