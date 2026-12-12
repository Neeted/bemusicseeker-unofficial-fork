using System.IO;
using BeMusicSeeker.TestSupport.Components;
using ManagedBass;
using Ribbit.BMS;
using Ribbit.Media;
using Ribbit.Media.Audio;
using static BeMusicSeeker.TestSupport.Components.ScheduledAudioFixture;

namespace BeMusicSeeker.Tests;

public sealed partial class BmsRealtimeAudioSchedulerTests
{
    /// <summary>入力の速度と音程を別々に変え、二つの440 Hz音の周波数、持続時間、発音の間隔を実Tempo出力から測ります。</summary>
    /// <remarks>速度2で音程を保ちながら長さと間隔を半分にし、+12半音で長さと間隔を保ちながら音程を1オクターブ上げることを確認します。</remarks>
    [TestMethod]
    [DataRow(2f, 0, 440d, 0.5d, 0.2d)]
    [DataRow(1f, 12, 880d, 1d, 0.4d)]
    public void TempoOutput_ChangesSpeedAndPitchIndependently(
        float speed, int pitch, double expectedHertz, double expectedIntervalSeconds, double expectedDurationSeconds)
    {
        const int rate = 48000;
        using var directory = new TemporaryDirectory();
        string chartPath = directory.File("tuning.bms");
        WriteChart(chartPath, "#WAV01 tone.wav\n#00011:0101\n");
        float[] source = new float[rate * 2 * 2 / 5];
        for (int frame = 0; frame < source.Length / 2; frame++)
        {
            float sample = (float)(0.25 * Math.Sin(2 * Math.PI * 440 * frame / rate));
            source[frame * 2] = sample;
            source[frame * 2 + 1] = sample;
        }
        File.WriteAllBytes(directory.File("tone.wav"), BuildFloatWave(rate, source));

        using var player = new BMSAutoPlayer(new BMSFile(chartPath));
        player.LoadResources();
        BassAudioSession session = player.ResourceSession;
        session.SetCallbackOutputPaused(true);
        session.ObserveCallbackPullSize(1024);
        try
        {
            BassAudioPlayer.SetBmsTempoChange(speed, pitch);
            using var scheduler = new BmsRealtimeAudioScheduler(
                player.AudioSchedule, player.AudioResourcesByIndex, session,
                new BassMixerSourceNativeBoundary(), player.Duration, 0, speed, 1,
                directVoices: player.DirectVoices, pitch: pitch);
            var renderer = new AudioPcmRenderer(BassAudioPlayer.OutputMixerHandle, rate, 2);
            float[] pcm = new float[rate * 2 * 2];
            for (int frame = 0; frame < pcm.Length / 2;)
            {
                scheduler.TickWithoutNullOutputAdvance();
                int count = Math.Min(1024, pcm.Length / 2 - frame);
                renderer.ReadFramesExactly(pcm, frame, count);
                frame += count;
            }

            AssertTempoTonePair(pcm, rate, channel: 0, expectedHertz, expectedIntervalSeconds, expectedDurationSeconds);
        }
        finally
        {
            BassAudioPlayer.ResetTempoChange();
            session.SetCallbackOutputPaused(false);
        }
    }

    /// <summary>KEYとBGMを同じテンポ出力で取得し、独立・連動・独立の順で周波数、持続時間、発音間隔を測ります。</summary>
    /// <remarks>連動へ切り替える際の旧テンポ・音程の残留と、独立へ戻る際の周波数倍率の残留や半音の丸めを検出します。</remarks>
    [TestMethod]
    public void TempoOutput_ChangesBothBusesWhenSwitchingBetweenIndependentAndLinked()
    {
        const int rate = 48000;
        const int blockFrames = 1024;
        const double sourceDuration = 0.4d;
        const double keyHertz = 440d;
        const double bgmHertz = 660d;
        using var directory = new TemporaryDirectory();
        string path = directory.File("mode-switch.bms");
        WriteChart(path, """
            #WAV01 key.wav
            #WAV02 bgm.wav
            #00011:0101
            #00001:0202
            #00311:0101
            #00301:0202
            #00611:0101
            #00601:0202
            #02011:01
            """);
        WriteTone("key.wav", channel: 0, keyHertz);
        WriteTone("bgm.wav", channel: 1, bgmHertz);

        BassAudioSession session = ReinitializeTuningSession(rate, NullOutputProcessing.Processed);
        using var player = new BMSAutoPlayer(new BMSFile(path));
        player.LoadResources();
        session.SetCallbackOutputPaused(true);
        session.ObserveCallbackPullSize(blockFrames);
        try
        {
            BassAudioPlayer.SetBmsTempoChange(1.25d, -5d);
            using var scheduler = new BmsRealtimeAudioScheduler(
                player.AudioSchedule, player.AudioResourcesByIndex, session,
                new BassMixerSourceNativeBoundary(), player.Duration, 0, 1.25d, 1,
                directVoices: player.DirectVoices, pitch: -5d, busVolumes: (100, 100));
            session.SetCallbackOutputPaused(false);

            // 各組の前後には速度変更の過渡区間を避ける無音があります。
            AssertBothBuses(Render(2), 1.25d, Math.Pow(2d, -5d / 12d));
            scheduler.ApplyPlaybackTuning(1.5d, 12d * Math.Log2(1.5d), linkSpeedAndPitch: true);
            AssertBothBuses(Render(4), 1.5d, 1.5d);
            scheduler.ApplyPlaybackTuning(0.8d, 7.5d);
            AssertBothBuses(Render(8), 0.8d, Math.Pow(2d, 7.5d / 12d));

            float[] Render(int seconds)
            {
                float[] pcm = new float[rate * seconds * 2];
                float[] block = new float[blockFrames * 2];
                for (int frame = 0; frame < pcm.Length / 2;)
                {
                    scheduler.TickWithoutNullOutputAdvance();
                    int count = Math.Min(blockFrames, pcm.Length / 2 - frame);
                    Assert.AreEqual(count, BassAudioPlayer.ReadNullOutputFrames(session, block, count));
                    block.AsSpan(0, count * 2).CopyTo(pcm.AsSpan(frame * 2));
                    frame += count;
                }
                return pcm;
            }
        }
        finally
        {
            session.SetCallbackOutputPaused(true);
            BassAudioPlayer.ResetTempoChange();
            session.SetCallbackOutputPaused(false);
        }

        void WriteTone(string name, int channel, double hertz)
        {
            float[] pcm = new float[(int)(rate * sourceDuration) * 2];
            for (int frame = 0; frame < pcm.Length / 2; frame++)
            {
                pcm[frame * 2 + channel] = (float)(0.25d * Math.Sin(2d * Math.PI * hertz * frame / rate));
            }
            File.WriteAllBytes(directory.File(name), BuildFloatWave(rate, pcm));
        }

        void AssertBothBuses(float[] pcm, double speed, double pitchRatio)
        {
            AssertTempoTonePair(pcm, rate, channel: 0, keyHertz * pitchRatio, 1d / speed, sourceDuration / speed);
            AssertTempoTonePair(pcm, rate, channel: 1, bgmHertz * pitchRatio, 1d / speed, sourceDuration / speed);
        }
    }

    /// <summary>自然終了の固定設定と、曲長到達後に先読みが縮む設定変更で、最終音を参照PCMと照合します。</summary>
    /// <remarks>参照は無音を足したWAVを譜面の予約・終了判定なしで長く取得し、実プレイヤーと同じ出力フレームで設定を変更します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task NaturalEnd_DrainsTheLastTempoSignalBeforeCompleting(bool shrinkWhileDraining)
    {
        const float markerThreshold = 0.01f;
        int rate = shrinkWhileDraining ? 96000 : 48000;
        int sourceFrames = shrinkWhileDraining ? 45600 : rate;
        float speed = shrinkWhileDraining ? 50f : 1.9f;
        int pitch = shrinkWhileDraining ? 12 : -12;
        TailTempoChange? change = shrinkWhileDraining ? new TailTempoChange(10, 0.05f, 0) : null;
        int[] pulls = shrinkWhileDraining
            ? [.. Enumerable.Repeat(96, 10), .. Enumerable.Repeat(960, 300)]
            : Enumerable.Repeat(240, 200).ToArray();
        int comparedFrom = change is { BeforeBlock: var changedAt }
            ? pulls.Take(changedAt + 1).Sum()
            : (int)Math.Ceiling(sourceFrames / (double)speed);

        using var directory = new TemporaryDirectory();
        string chartPath = directory.File("tail.bms");
        string paddedPath = directory.File("tail-padded.wav");
        float[] samples = new float[rate * 2 * 2];
        for (int frame = sourceFrames - rate / 50; frame < sourceFrames; frame++)
        {
            float value = shrinkWhileDraining ? (float)(0.25 * Math.Sin(2 * Math.PI * 440 * frame / rate)) : 0.25f;
            samples[frame * 2] = value;
            samples[frame * 2 + 1] = value;
        }
        File.WriteAllBytes(directory.File("tail.wav"), BuildFloatWave(rate, samples[..(sourceFrames * 2)]));
        File.WriteAllBytes(paddedPath, BuildFloatWave(rate, samples));
        WriteChart(chartPath, "#WAV01 tail.wav\n#00002:0.001\n#00011:01\n");

        BassAudioSession session = ReinitializeTuningSession(rate, NullOutputProcessing.Processed);
        int readyFrames = BassAudioSession.NullOutputBlockFrames;
        Assert.AreEqual(readyFrames, BassAudioPlayer.ReadNullOutputFrames(session, new float[readyFrames * 2], readyFrames));
        (float[] reference, long? referenceInputAtChange) =
            RenderPaddedTailReference(session, paddedPath, rate, speed, pitch, pulls, change);
        int expectedLastSample = Array.FindLastIndex(reference, sample => Math.Abs(sample) > markerThreshold);
        int expectedLastFrame = expectedLastSample / 2;
        Assert.IsGreaterThan(comparedFrom, expectedLastFrame,
            "参照PCMの最終音は名目末尾、または排出中の設定変更直後の最初の取得より後にも残ります。");
        Assert.IsLessThan(reference.Length / 2 - rate / 10, expectedLastFrame,
            "参照PCMは最終音の後の無音まで十分に取得します。");

        var observedPcm = new List<float>();
        TaskCompletionSource<int>? pendingPcm = null;
        session.PcmObservation = (_, _, channels, pcm) =>
        {
            observedPcm.AddRange(pcm);
            Interlocked.Exchange(ref pendingPcm, null)?.TrySetResult(pcm.Length / channels);
        };
        var clock = new ManualPlaybackTimestamp();
        using var player = new TickObservedBmsAutoPlayer(new BMSFile(chartPath), getTimestamp: clock.Read);
        Task? playback = null;
        var expectedDuration = TimeSpan.FromSeconds(sourceFrames / (double)rate);
        try
        {
            player.LoadResources();
            Assert.AreEqual(expectedDuration, player.Duration);
            player.SetPlaybackTuning(speed, pitch);
            Task<PlaybackStateSnapshot> firstTick = player.ArmNextStateApplication();
            playback = player.Start();
            await AwaitTickOrPlaybackCompletion(firstTick, playback).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsNotNull(player.RealtimeScheduler);
            long origin = player.RealtimeScheduler.OriginMixerFrame;
            bool changed = false;
            int completedPulls = 0;

            for (int i = 0; i < pulls.Length && !playback.IsCompleted; i++)
            {
                if (change is TailTempoChange tuning && i == tuning.BeforeBlock)
                {
                    long inputAtChange = GetMixerFrame(session, 2) - origin;
                    Assert.AreEqual(referenceInputAtChange, inputAtChange);
                    Assert.IsGreaterThan(sourceFrames, inputAtChange, "設定変更前に入力の先読みが曲末を越えています。");
                    player.SetPlaybackTuning(tuning.Speed, tuning.Pitch);
                    Assert.AreEqual(expectedDuration, player.CurrentTime);
                    TestContext.WriteLine($"tuningChange: outputFrames={observedPcm.Count / 2}, inputFrames={inputAtChange}");
                    changed = true;
                }

                // 同じ時刻に繰り返す制御tickの通知では、今回の実取得が終わったことを判別できない。
                var observedPull = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                Interlocked.Exchange(ref pendingPcm, observedPull);
                clock.Advance(TimeSpan.FromTicks(pulls[i] * TimeSpan.TicksPerSecond / rate));
                if (await Task.WhenAny(observedPull.Task, playback).WaitAsync(TimeSpan.FromSeconds(5)) == playback)
                {
                    break;
                }
                Assert.AreEqual(pulls[i], await observedPull.Task, $"出力取得 {i} は参照と同じフレーム数です。");
                completedPulls++;
            }
            TestContext.WriteLine($"tailPlayback: completedPulls={completedPulls}, maximumPullFrames={session.MaximumCallbackFrames}");
            await playback.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(shrinkWhileDraining, changed);

            int observedLastSample = observedPcm.FindLastIndex(sample => Math.Abs(sample) > markerThreshold);
            Assert.IsGreaterThanOrEqualTo(expectedLastSample, observedLastSample,
                $"最終音を含むframe {expectedLastFrame} まで取得します。実際の最終音はframe {observedLastSample / 2}。");
            Assert.IsGreaterThan(expectedLastSample, observedPcm.Count);
            for (int sample = comparedFrom * 2; sample <= expectedLastSample; sample++)
            {
                Assert.AreEqual(reference[sample], observedPcm[sample], 1e-4f,
                    $"自然終了までに得た末尾PCM sample {sample}");
            }
            Assert.AreEqual(expectedDuration, player.CurrentTime);
            Assert.AreEqual(PlayState.Stopped, player.PlayState);
            Assert.AreEqual(session.MixerHandle, BassAudioPlayer.OutputMixerHandle);
        }
        finally
        {
            session.PcmObservation = null;
            if (playback is { IsCompleted: false })
            {
                await Task.Run(player.Stop).WaitAsync(TimeSpan.FromSeconds(5));
                await Assert.ThrowsAsync<OperationCanceledException>(() => playback);
            }
        }
    }

    /// <summary>新設定の準備中も旧設定で取得し、進んだ入力位置から初回取得に必要になる右チャンネルの発音を確認します。</summary>
    /// <remarks>手動時計で準備と補充にそれぞれ0.45秒または0.55秒を割り当て、合計予算内だけ両属性と発音が有効になることを調べます。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task TuningDuringOutputPulls_ReservesTheFirstNewInputWithinOneBudget(bool exceedBudget)
    {
        const int rate = 48000;
        const int blockFrames = 4096;
        const int markerFrame = 21000;
        using var directory = new TemporaryDirectory();
        string path = directory.File("concurrent-tuning.bmson");
        File.WriteAllText(path, """
            {"info":{"init_bpm":60,"resolution":48000},"sound_channels":[
                {"name":"left.wav","notes":[{"y":0,"x":1}]},
                {"name":"rest.wav","notes":[{"y":19500,"x":2}]},
                {"name":"right.wav","notes":[{"y":21000,"x":3}]}]}
            """);
        float[] left = new float[rate * 2];
        float[] right = new float[rate * 2];
        for (int i = 0; i < rate; i++)
        {
            left[i * 2] = 0.2f;
            right[i * 2 + 1] = (float)(0.25 * Math.Sin(2 * Math.PI * 440 * i / rate));
        }
        File.WriteAllBytes(directory.File("left.wav"), BuildFloatWave(rate, left));
        File.WriteAllBytes(directory.File("rest.wav"), BuildFloatWave(rate, new float[512]));
        File.WriteAllBytes(directory.File("right.wav"), BuildFloatWave(rate, right));

        BassAudioSession session = ReinitializeTuningSession(rate, NullOutputProcessing.Processed);
        session.ObserveCallbackPullSize(blockFrames);
        using var player = new BMSAutoPlayer(PlaybackChart.Load(path));
        player.LoadResources();
        BassAudioPlayer.SetBmsTempoChange(1f);
        int tempoHandle = BassAudioPlayer.OutputMixerHandle;
        int baselineHandles = session.OwnedStreamCount;
        int baselineVoices = BassAudioPlayer.CurrentVoices;
        var clock = new BudgetClock();
        var prepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        bool changing = false;
        var native = new RecordingScheduledNativeBoundary(beforeMixerLock: () =>
        {
            if (changing)
            {
                clock.Advance(exceedBudget ? 0.55d : 0.45d);
                if (prepared.TrySetResult())
                {
                    Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(5)), "旧設定の出力が準備と独立して進みます。");
                }
            }
        });
        try
        {
            using var scheduler = new BmsRealtimeAudioScheduler(
                player.AudioSchedule, player.AudioResourcesByIndex, session, native, player.Duration,
                0, 1f, 1, clock.GetTimestamp);
            long origin = scheduler.OriginMixerFrame;
            float[] pcm = new float[blockFrames * 2];
            changing = true;
            var change = Task.Run(() => scheduler.ApplyPlaybackTuning(2f, 12));
            try
            {
                await prepared.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await Task.Run(() =>
                {
                    AssertTempoAttributes(tempoHandle, 1f, 0);
                    // 予約を始めた位置から進み、最初の準備に含まれる19500の発音よりは手前に止まる。
                    int pulls = 0;
                    while (GetMixerFrame(session, 2) - origin < 15500)
                    {
                        Assert.IsLessThan(40, pulls++);
                        Assert.AreEqual(512, BassAudioPlayer.ReadNullOutputFrames(session, pcm, 512));
                    }
                    Assert.IsGreaterThan(0.01f, pcm[510 * 2], "準備中にも左から旧設定の音が返ります。");
                    Assert.AreEqual(0f, pcm[510 * 2 + 1], 1e-6f);
                    Assert.IsLessThan(19500L, GetMixerFrame(session, 2) - origin);
                });
            }
            finally
            {
                release.Set();
                if (exceedBudget)
                {
                    await Assert.ThrowsExactlyAsync<TimeoutException>(() => change);
                }
                else
                {
                    await change;
                }
                changing = false;
            }

            if (exceedBudget)
            {
                Assert.IsTrue(session.HasCallbackOutputFailure);
                AssertTempoAttributes(tempoHandle, 1f, 0);
            }
            else
            {
                Assert.AreEqual(tempoHandle, BassAudioPlayer.OutputMixerHandle);
                AssertTempoAttributes(tempoHandle, 2f, 12);
                Assert.IsTrue(native.SnapshotReservations().Any(item =>
                    item.Resumed && item.StartBytes == (origin + markerFrame) * 2 * sizeof(float)),
                    "最初の新設定の取得に入る前に右チャンネルの発音を予約します。");
                Assert.AreEqual(blockFrames, BassAudioPlayer.ReadNullOutputFrames(session, pcm, blockFrames));
                Assert.IsGreaterThan((long)markerFrame, GetMixerFrame(session, 2) - origin,
                    "新設定での最初の取得は実際に右チャンネルの発音開始位置を通過します。");
                // 次の制御tickを挟まず、DSPの出力遅延分を読み進めて、右の440 Hz音が1オクターブ上がったことを確認する。
                for (int block = 0; block < 2; block++)
                {
                    Assert.AreEqual(blockFrames, BassAudioPlayer.ReadNullOutputFrames(session, pcm, blockFrames));
                }
                int crossings = 0;
                for (int frame = 1; frame < blockFrames; frame++)
                {
                    if (pcm[(frame - 1) * 2 + 1] <= 0f && pcm[frame * 2 + 1] > 0f)
                    {
                        crossings++;
                    }
                }
                Assert.AreEqual(880d, crossings * (double)rate / blockFrames, 25d);
                Assert.IsFalse(session.HasCallbackOutputFailure);
            }
        }
        finally
        {
            BassAudioPlayer.ResetTempoChange();
        }
        Assert.AreEqual(baselineHandles, session.OwnedStreamCount);
        Assert.AreEqual(baselineVoices, BassAudioPlayer.CurrentVoices);
    }

    private BassAudioSession ReinitializeTuningSession(int rate, NullOutputProcessing processing)
    {
        Assert.IsNotNull(ownedSession);
        Assert.IsTrue(BassAudioPlayer.Free(ownedSession));
        ownedSession = null;
        BassAudioPlayer.InitializeNullOwned(
            (SampleRate)rate, AudioResamplingQuality.Default, processing, 1f, out BassAudioSession session);
        ownedSession = session;
        return session;
    }

    private static void AssertTempoTonePair(float[] pcm, int rate, int channel, double expectedHertz,
        double expectedIntervalSeconds, double expectedDurationSeconds)
    {
        (int Start, int End)[] tones = FindToneIntervals(pcm, rate, channel);
        Assert.HasCount(2, tones, $"ch {channel} の発音数");
        double intervalSeconds = (tones[1].Start - tones[0].Start) / (double)rate;
        Assert.AreEqual(expectedIntervalSeconds, intervalSeconds, 0.035d, $"ch {channel} の発音間隔");

        foreach ((int start, int end) in tones)
        {
            double durationSeconds = (end - start) / (double)rate;
            Assert.AreEqual(expectedDurationSeconds, durationSeconds, 0.035d, $"ch {channel} の持続時間");

            // WSOLAの開始遷移を除いた一定音区間にある正方向の零交差を数える。
            int measurementStart = start + rate / 25;
            int measurementFrames = rate / 10;
            int crossings = 0;
            for (int frame = measurementStart + 1; frame < measurementStart + measurementFrames; frame++)
            {
                if (pcm[(frame - 1) * 2 + channel] <= 0f && pcm[frame * 2 + channel] > 0f)
                {
                    crossings++;
                }
            }
            Assert.AreEqual(expectedHertz, crossings * (double)rate / measurementFrames, 20d, $"ch {channel} の周波数");
        }
    }

    private static (int Start, int End)[] FindToneIntervals(float[] pcm, int rate, int channel)
    {
        var intervals = new List<(int Start, int End)>();
        int windowFrames = rate / 100;
        int? activeStart = null;
        for (int start = 0; start + windowFrames <= pcm.Length / 2; start += windowFrames)
        {
            double energy = 0;
            for (int frame = start; frame < start + windowFrames; frame++)
            {
                float sample = pcm[frame * 2 + channel];
                energy += sample * sample;
            }
            bool nextAudible = energy > windowFrames * 0.04 * 0.04;
            if (nextAudible)
            {
                activeStart ??= start;
            }
            else if (activeStart is int first)
            {
                intervals.Add((first, start));
                activeStart = null;
            }
        }
        Assert.IsNull(activeStart, "最後の発音が終わるまで出力を取得します。");
        return intervals.ToArray();
    }

    private readonly record struct TailTempoChange(int BeforeBlock, float Speed, int Pitch);

    private static (float[] Pcm, long? InputAtChange) RenderPaddedTailReference(
        BassAudioSession session, string paddedPath, int rate, float speed, int pitch,
        int[] pulls, TailTempoChange? change)
    {
        int source = Bass.CreateStream(paddedPath, 0L, 0L, BassFlags.Float | BassFlags.Decode);
        Assert.AreNotEqual(0, source, $"参照のWAVを開きます。BASS error {Bass.LastError}。");
        try
        {
            Assert.IsTrue(new BassMixerSourceNativeBoundary().AddChannel(session.MixerHandle, source, BassFlags.Default));
            BassAudioPlayer.SetBmsTempoChange(speed, pitch);
            var renderer = new AudioPcmRenderer(BassAudioPlayer.OutputMixerHandle, rate, 2);
            float[] pcm = new float[pulls.Sum() * 2];
            long origin = GetMixerFrame(session, 2);
            long? inputAtChange = null;
            int outputFrame = 0;
            for (int i = 0; i < pulls.Length; i++)
            {
                if (change is TailTempoChange tuning && i == tuning.BeforeBlock)
                {
                    inputAtChange = GetMixerFrame(session, 2) - origin;
                    BassAudioPlayer.SetBmsTempoChange(tuning.Speed, tuning.Pitch);
                }
                renderer.ReadFramesExactly(pcm, outputFrame, pulls[i]);
                outputFrame += pulls[i];
            }
            return (pcm, inputAtChange);
        }
        finally
        {
            try
            {
                BassAudioPlayer.ResetTempoChange();
            }
            finally
            {
                Assert.IsTrue(Bass.StreamFree(source), $"参照のWAVを解放します。BASS error {Bass.LastError}。");
            }
        }
    }

    private static void AssertTempoAttributes(int handle, float speed, int pitch)
    {
        Assert.IsTrue(Bass.ChannelGetAttribute(handle, ChannelAttribute.Tempo, out float actualTempo));
        Assert.IsTrue(Bass.ChannelGetAttribute(handle, ChannelAttribute.Pitch, out float actualPitch));
        Assert.AreEqual((speed - 1f) * 100f, actualTempo, 0.0001f);
        Assert.AreEqual((float)pitch, actualPitch, 0.0001f);
    }
}
