using System.IO;
using BeMusicSeeker.TestSupport.Components;
using Ribbit.BMS;
using Ribbit.Media;
using Ribbit.Media.Audio;
using static BeMusicSeeker.TestSupport.Components.ScheduledAudioFixture;

namespace BeMusicSeeker.Tests;

public sealed partial class BmsRealtimeAudioSchedulerTests
{
    /// <summary>
    /// 明示RawのStartでは、開始前と発音中にKEY・BGMを変更しても、同時の短音二つを音源ゲインのまま一つのブロックに合成します。
    /// </summary>
    /// <remarks>Startの初回予約を実行し、実時計でRawを取得する再生tickの開始前に、入力ミキサーを手動で読みます。</remarks>
    [TestMethod]
    public async Task RawStartKeepsOneShortVoiceBlockAndOriginalPcmWithDifferentBusVolumes()
    {
        using var directory = new TemporaryDirectory();
        const int sourceFrames = 960;
        File.WriteAllBytes(directory.File("key.wav"), BuildFloatWave(48000, BuildConstantSamples(sourceFrames, 0.125f)));
        File.WriteAllBytes(directory.File("bgm.wav"), BuildFloatWave(48000, BuildConstantSamples(sourceFrames, 0.25f)));
        string path = directory.File("raw.bms");
        WriteChart(path, "#WAV01 key.wav\n#WAV02 bgm.wav\n#00011:01\n#00001:02\n");

        BassAudioSession session = ReinitializeTuningSession(48000, NullOutputProcessing.Raw);
        BassAudioPlayer.DefaultVolume = 0.5f;
        int ownedBefore = session.OwnedStreamCount;
        int voicesBefore = BassAudioPlayer.CurrentVoices;
        var native = new CommitCountingScheduledNativeBoundary();
        using var player = new TickObservedBmsAutoPlayer(new BMSFile(path), native);
        player.LoadResources();
        player.SetBusVolumes(0, 25);
        using var dispatcher = new QueuedPlaybackTaskScheduler();
        Task<Task> startDispatch = Task.Factory.StartNew(
            player.Start, CancellationToken.None, TaskCreationOptions.None, dispatcher);
        dispatcher.ExecuteNext();
        Task playback = await startDispatch;
        try
        {
            if (playback.IsCompleted)
            {
                await playback;
            }
            Assert.AreEqual(1, dispatcher.PendingCount);
            BmsRealtimeAudioScheduler scheduler = player.RealtimeScheduler
                ?? throw new AssertFailedException("Rawの再生区間が開始していません。");
            Assert.AreEqual(0L, scheduler.CurrentSongFrame);
            Assert.AreEqual(1, native.VoicesCommitted);
            Assert.AreEqual(2L, scheduler.ScheduledMixerDiagnostics.ReservedLogicalVoiceCount);
            Assert.AreEqual(2, scheduler.ScheduledMixerDiagnostics.ActiveVoiceCount);
            Assert.AreEqual(voicesBefore + 2, BassAudioPlayer.CurrentVoices);

            var renderer = new AudioPcmRenderer(session.MixerHandle, 48000, 2);
            float[] pcm = new float[(sourceFrames + 1) * 2];
            const int changeFrame = sourceFrames / 2;
            renderer.ReadFramesExactly(pcm, 0, changeFrame);
            player.SetBusVolumes(75, 0);
            renderer.ReadFramesExactly(pcm, changeFrame, sourceFrames + 1 - changeFrame);
            for (int frame = 0; frame < sourceFrames; frame++)
            {
                AssertBusStereo(pcm, frame, 0.1875f, -0.1875f);
            }
            AssertBusStereo(pcm, sourceFrames, 0f, 0f);
            Assert.AreEqual(1, native.VoicesCommitted);
        }
        finally
        {
            if (player.PlayState != PlayState.Stopped)
            {
                var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using CancellationTokenRegistration registration = player.PlaybackCancellationToken.Register(
                    () => cancelled.TrySetResult());
                var stop = Task.Run(player.Stop);
                await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
                dispatcher.ExecuteAll();
                await stop.WaitAsync(TimeSpan.FromSeconds(5));
                await Assert.ThrowsAsync<OperationCanceledException>(() => playback);
            }
        }
        Assert.AreEqual(ownedBefore, session.OwnedStreamCount);
        Assert.AreEqual(voicesBefore, BassAudioPlayer.CurrentVoices);
    }

    /// <summary>
    /// 発音中にKEYの消音を解除すると再生位置を保ったまま短いランプで復音し、BGMの変更は発音中と予約済みの両方に届きます。
    /// 更新後に新規予約した発音にも、先頭から現行のバス音量と音源ゲインが適用されます。
    /// </summary>
    /// <remarks>実NullDeviceの入力ミキサーをフレーム単位で進め、バッファ後段の経過時間に依存せずPCMを確認します。</remarks>
    [TestMethod]
    public void BusVolumesChangeActiveAndReservedVoicesWithoutRestartingTheSource()
    {
        using var directory = new TemporaryDirectory();
        float[] key = new float[12000 * 2];
        float[] bgm = new float[12000 * 2];
        float[] reservedBgm = new float[12000 * 2];
        float[] newKey = new float[4800 * 2];
        for (int frame = 0; frame < 12000; frame++)
        {
            key[frame * 2] = frame < 4800 ? 0.25f : 0.5f;
            bgm[frame * 2 + 1] = 0.125f;
            reservedBgm[frame * 2 + 1] = 0.25f;
        }
        for (int frame = 0; frame < 4800; frame++)
        {
            newKey[frame * 2] = 0.125f;
        }
        File.WriteAllBytes(directory.File("key.wav"), BuildFloatWave(48000, key));
        File.WriteAllBytes(directory.File("bgm.wav"), BuildFloatWave(48000, bgm));
        File.WriteAllBytes(directory.File("reserved.wav"), BuildFloatWave(48000, reservedBgm));
        File.WriteAllBytes(directory.File("new.wav"), BuildFloatWave(48000, newKey));
        string path = directory.File("buses.bms");
        WriteChart(path,
            "#WAV01 key.wav\n#WAV02 bgm.wav\n#WAV03 reserved.wav\n#WAV04 new.wav\n"
            + "#00002:0.1\n#00011:01\n#00001:02\n#00001:0003\n#00111:04\n");
        BassAudioPlayer.DefaultVolume = 0.5f;
        using var player = new BMSAutoPlayer(PlaybackChart.Load(path));
        player.LoadResources();
        BassAudioSession session = player.ResourceSession;
        int ownedBefore = session.OwnedStreamCount;
        int voicesBefore = BassAudioPlayer.CurrentVoices;
        using (var mixer = new BmsScheduledAudioMixer(
                   player.AudioSchedule, player.AudioResourcesByIndex, session, new BassMixerSourceNativeBoundary(),
                   directVoices: player.DirectVoices, busVolumes: (0, 50)))
        {
            var renderer = new AudioPcmRenderer(session.MixerHandle, 48000, 2);
            mixer.ReserveSegmentBeforeFrame(0, 4801);
            Assert.AreEqual(3, mixer.ReservedVoiceCount);
            Assert.AreEqual(2, mixer.ActiveVoiceCount, "消音中も音源の発音区間を維持します。");
            const int mutedFrames = 3600;
            float[] muted = ReadBusFrames(renderer, mutedFrames);
            for (int frame = 0; frame < mutedFrames; frame++)
            {
                AssertBusStereo(muted, frame, 0f, 0.03125f);
            }

            mixer.SetBusVolumes(75, 25);
            float[] transition = ReadBusFrames(renderer, 360);
            Assert.IsTrue(transition[0] < 0.09375f && transition[1] > 0.015625f,
                "更新直後に目標値へ飛びません。");
            Assert.IsTrue(transition[120 * 2] is > 0f and < 0.09375f);
            Assert.IsTrue(transition[120 * 2 + 1] is > 0.015625f and < 0.03125f);
            AssertBusStereo(transition, 359, 0.09375f, 0.015625f);

            float[] beforeReserved = ReadBusFrames(renderer, 4800 - mutedFrames - 360);
            AssertBusStereo(beforeReserved, beforeReserved.Length / 2 - 1, 0.09375f, 0.015625f);
            AssertBusStereo(ReadBusFrames(renderer, 1), 0, 0.1875f, 0.046875f);

            mixer.ReserveBeforeFrame(9601, 4801);
            ReadBusFrames(renderer, 9600 - 4801);
            AssertBusStereo(ReadBusFrames(renderer, 1), 0, 0.234375f, 0.046875f);
        }
        Assert.AreEqual(ownedBefore, session.OwnedStreamCount);
        Assert.AreEqual(voicesBefore, BassAudioPlayer.CurrentVoices);
    }

    /// <summary>
    /// 32kHzモノ音源を48kHzで継続・再開し、独立した無加工の各発音に役割別ゲインを掛けた和と、境界直前・直後を含む全PCMが一致します。
    /// 重なった位置からのseekでも両方の起点と出力終端を保ち、役割変更で音源やSRCの再始動、欠落、重複を生じません。
    /// </summary>
    [TestMethod]
    [DataRow(0, 1)]
    [DataRow(4200, 2)]
    public void BmsonLongBusBoundariesKeepContinuousResamplingAndOverlappingRestarts(int seek, int activeVoices)
    {
        using var directory = new TemporaryDirectory();
        const int sourceRate = 32000;
        const int sourceFrames = 6400;
        float[] samples = Enumerable.Range(0, sourceFrames)
            .Select(frame => 0.16f + 0.08f * (float)Math.Sin(2d * Math.PI * 1403d * frame / sourceRate))
            .ToArray();
        DuplicateMergeAudioTestFiles.WriteWave(directory.File("mono.wav"), sourceRate, 1, samples);
        // 120 BPM、resolution 240なので、1 pulseは100出力frameです。
        using var first = new BMSAutoPlayer(WriteBusChart(directory, "first",
            """{"name":"mono.wav","notes":[{"y":0}]}"""));
        using var second = new BMSAutoPlayer(WriteBusChart(directory, "second",
            """{"name":"mono.wav","notes":[{"y":36}]}"""));
        using var mixed = new BMSAutoPlayer(WriteBusChart(directory, "mixed",
            """
            {"name":"mono.wav","notes":[{"y":0,"x":1},{"y":12,"c":true},{"y":24,"x":1,"c":true},
                                        {"y":36},{"y":48,"x":2,"c":true}]}
            """));
        first.LoadResources();
        second.LoadResources();
        mixed.LoadResources();
        BassAudioSession session = mixed.ResourceSession;
        int ownedBefore = session.OwnedStreamCount;
        int voicesBefore = BassAudioPlayer.CurrentVoices;
        const int firstEnd = 9600;
        const int secondEnd = 3600 + firstEnd;
        int frames = secondEnd + 1 - seek;
        float[] firstRun = RenderBusSegment(first, seek, frames, null, out _);
        float[] secondRun = RenderBusSegment(second, seek, frames, null, out _);
        float[] output = RenderBusSegment(mixed, seek, frames, (25, 75), out int observedVoices);
        Assert.AreEqual(activeVoices, observedVoices);
        for (int frame = 0; frame < frames; frame++)
        {
            int songFrame = seek + frame;
            float firstGain = songFrame is >= 1200 and < 2400 ? 0.75f : 0.25f;
            float secondGain = songFrame < 4800 ? 0.75f : 0.25f;
            for (int channel = 0; channel < 2; channel++)
            {
                int sample = frame * 2 + channel;
                float expected = firstRun[sample] * firstGain + secondRun[sample] * secondGain;
                // BASSmixはenvelope境界でSRCの入力チャンクを分割するため、別に読み出した無加工PCMとは丸めが異なります。
                Assert.AreEqual(expected, output[sample], 0.0005f, $"song frame {songFrame}, channel {channel}");
            }
        }
        Assert.IsTrue(output[(frames - 2) * 2] > 0.01f);
        AssertBusStereo(output, frames - 1, 0f, 0f);
        Assert.AreEqual(ownedBefore, session.OwnedStreamCount);
        Assert.AreEqual(voicesBefore, BassAudioPlayer.CurrentVoices);
    }

    /// <summary>
    /// 両役割が混在する短音を二回に分けて予約しても各回二つのブロックに収まり、切替と重なりのPCMが一致します。
    /// 予約中と発音中の論理数は、二つのバスに載る継続列を一つと数えます。
    /// </summary>
    [TestMethod]
    public void BusDirectVoicesUseTwoBlocksPerReservationAndCountLogicalRuns()
    {
        using var directory = new TemporaryDirectory();
        using var player = new BMSAutoPlayer(PrepareShortBusChart(directory));
        BassAudioPlayer.DefaultVolume = 0.5f;
        player.LoadResources();
        BassAudioSession session = player.ResourceSession;
        int ownedBefore = session.OwnedStreamCount;
        int voicesBefore = BassAudioPlayer.CurrentVoices;
        var native = new CommitCountingScheduledNativeBoundary();
        using (var mixer = new BmsScheduledAudioMixer(
                   player.AudioSchedule, player.AudioResourcesByIndex, session, native,
                   directVoices: player.DirectVoices, busVolumes: (25, 75)))
        {
            var renderer = new AudioPcmRenderer(session.MixerHandle, 48000, 2);
            float[] pcm = new float[1401 * 2];
            mixer.ReserveSegmentBeforeFrame(0, 100);
            Assert.AreEqual(2, native.VoicesCommitted);
            Assert.AreEqual(2L, mixer.ReservedLogicalVoiceCount);
            Assert.AreEqual(2, mixer.ActiveVoiceCount);
            renderer.ReadFramesExactly(pcm, 0, 100);

            mixer.ReserveBeforeFrame(201, 100);
            Assert.AreEqual(4, native.VoicesCommitted);
            Assert.AreEqual(3L, mixer.ReservedLogicalVoiceCount);
            renderer.ReadFramesExactly(pcm, 100, 100);
            mixer.AdvanceAndRetire();
            Assert.AreEqual(3, mixer.ActiveVoiceCount);
            Assert.AreEqual(voicesBefore + 3, BassAudioPlayer.CurrentVoices);

            renderer.ReadFramesExactly(pcm, 200, 1000);
            mixer.AdvanceAndRetire();
            Assert.AreEqual(1, mixer.ActiveVoiceCount);
            renderer.ReadFramesExactly(pcm, 1200, 200);
            mixer.AdvanceAndRetire();
            Assert.AreEqual(0, mixer.ActiveVoiceCount);
            Assert.AreEqual(3, mixer.MaximumActiveVoiceCount);
            renderer.ReadFramesExactly(pcm, 1400, 1);
            for (int frame = 0; frame <= 1400; frame++)
            {
                float gain = 0f;
                if (frame < 1200)
                {
                    gain += 0.75f;
                    gain += frame is >= 300 and < 500 ? 0.75f : 0.25f;
                }
                if (frame is >= 200 and < 1400)
                {
                    gain += frame < 600 ? 0.75f : 0.25f;
                }
                float expected = 0.125f * 0.5f * gain;
                AssertBusStereo(pcm, frame, expected, -expected);
            }
        }
        Assert.AreEqual(ownedBefore, session.OwnedStreamCount);
        Assert.AreEqual(voicesBefore, BassAudioPlayer.CurrentVoices);
    }

    /// <summary>二回目の短音予約で第2バスの再開に失敗すると新しい両ブロックを解放し、以前の論理発音数も残しません。</summary>
    [TestMethod]
    public void BusDirectVoiceCommitFailureRollsBackBothNewBlocks()
    {
        using var directory = new TemporaryDirectory();
        using var player = new BMSAutoPlayer(PrepareShortBusChart(directory));
        player.LoadResources();
        BassAudioSession session = player.ResourceSession;
        int ownedBefore = session.OwnedStreamCount;
        int voicesBefore = BassAudioPlayer.CurrentVoices;
        var native = new FaultInjectingScheduledNativeBoundary(failResumeAt: 4, failNextUnlock: false);
        using (var mixer = new BmsScheduledAudioMixer(
                   player.AudioSchedule, player.AudioResourcesByIndex, session, native,
                   directVoices: player.DirectVoices, busVolumes: (25, 75)))
        {
            mixer.ReserveSegmentBeforeFrame(0, 100);
            Assert.AreEqual(2, mixer.ActiveVoiceCount);
            Assert.AreEqual(voicesBefore + 2, BassAudioPlayer.CurrentVoices);
            Assert.AreEqual(ownedBefore + 2, session.OwnedStreamCount);

            BmsScheduledAudioException failure = Assert.ThrowsExactly<BmsScheduledAudioException>(
                () => mixer.ReserveBeforeFrame(201, 0));
            Assert.AreEqual("atomic mixer commit", failure.Stage);
            Assert.AreEqual(2, native.StreamFreeCalls);
            Assert.AreEqual(ownedBefore + 2, session.OwnedStreamCount);
            Assert.AreEqual(0, mixer.ActiveVoiceCount);
            Assert.AreEqual(voicesBefore, BassAudioPlayer.CurrentVoices);
        }
        Assert.AreEqual(ownedBefore, session.OwnedStreamCount);
    }

    private static PlaybackChart PrepareShortBusChart(TemporaryDirectory directory)
    {
        File.WriteAllBytes(directory.File("short.wav"), BuildFloatWave(48000, BuildConstantSamples(1200, 0.125f)));
        return WriteBusChart(directory, "short",
            """
            {"name":"short.wav","notes":[{"y":0,"x":1},{"y":3,"c":true},{"y":5,"x":2,"c":true}]},
            {"name":"short.wav","notes":[{"y":0}]},
            {"name":"short.wav","notes":[{"y":2},{"y":6,"x":3,"c":true}]}
            """);
    }

    private static PlaybackChart WriteBusChart(TemporaryDirectory directory, string name, string channels)
    {
        string path = directory.File(name + ".bmson");
        File.WriteAllText(path, "{\"info\":{\"init_bpm\":120},\"sound_channels\":[" + channels + "]}");
        return PlaybackChart.Load(path);
    }

    private static float[] RenderBusSegment(
        BMSAutoPlayer player, int seek, int frames, (int KeyVolume, int BgmVolume)? volumes, out int activeVoices)
    {
        BassAudioSession session = player.ResourceSession;
        using var mixer = new BmsScheduledAudioMixer(
            player.AudioSchedule, player.AudioResourcesByIndex, session, new BassMixerSourceNativeBoundary(),
            originMixerFrame: GetMixerFrame(session, 2) - seek,
            directVoices: player.DirectVoices, busVolumes: volumes);
        mixer.ReserveSegmentBeforeFrame(seek, seek + frames);
        activeVoices = mixer.ActiveVoiceCount;
        var renderer = new AudioPcmRenderer(session.MixerHandle, 48000, 2);
        return ReadBusFrames(renderer, frames);
    }

    private static float[] ReadBusFrames(AudioPcmRenderer renderer, int count)
    {
        float[] pcm = new float[count * 2];
        renderer.ReadFramesExactly(pcm, 0, count);
        return pcm;
    }

    private static void AssertBusStereo(float[] pcm, int frame, float left, float right)
    {
        Assert.AreEqual(left, pcm[frame * 2], 1e-6f, $"left frame {frame}");
        Assert.AreEqual(right, pcm[frame * 2 + 1], 1e-6f, $"right frame {frame}");
    }
}
