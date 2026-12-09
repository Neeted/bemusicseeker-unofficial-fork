using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using ManagedBass;
using Ribbit.BMS;
using Ribbit.Media;
using Ribbit.Media.Audio;
using static BeMusicSeeker.TestSupport.Components.ScheduledAudioFixture;
using AudioDriver = BeMusicSeeker.Models.AudioDriver;
using AudioPlaybackInitializationResult = BeMusicSeeker.Models.AudioPlaybackInitializationResult;
using IAudioPlaybackRuntime = BeMusicSeeker.Models.IAudioPlaybackRuntime;
using InternalBMSAutoPlayerSoundOnly = BeMusicSeeker.Models.InternalBMSAutoPlayerSoundOnly;
using IPlayerSettingsGateway = BeMusicSeeker.Models.IPlayerSettingsGateway;
using PlaybackStartOperation = BeMusicSeeker.Models.PlaybackStartOperation;
using PlayerResolution = BeMusicSeeker.Models.PlayerResolution;
using PlayerSettingsSnapshot = BeMusicSeeker.Models.PlayerSettingsSnapshot;
using WindowPlacement = BeMusicSeeker.Models.Utils.WindowPlacement;

namespace BeMusicSeeker.Tests;

[TestClass]
[DoNotParallelize]
public sealed partial class BmsRealtimeAudioSchedulerTests
{
    public TestContext TestContext { get; set; } = null!;

    private SampleRate previousFrequency;
    private SampleFormat previousFormat;
    private float previousDefaultVolume;
    private float previousDeviceVolume;
    private bool previousDeviceMuted;
    private BassAudioSession? ownedSession;

    [TestInitialize]
    public void InitializeAudioRuntime()
    {
        previousFrequency = BassAudioPlayer.Frequency;
        previousFormat = BassAudioPlayer.Format;
        previousDefaultVolume = BassAudioPlayer.DefaultVolume;
        previousDeviceVolume = BassAudioPlayer.DeviceVolume;
        previousDeviceMuted = BassAudioPlayer.IsDeviceMuted;

        BassAudioPlayer.Free();
        BassAudioRuntime.Shutdown();
        BassAudioPlayer.Frequency = SampleRate.SAMPLE_RATE_48000Hz;
        BassAudioPlayer.Format = SampleFormat.SAMPLE_FLOAT_32BIT;
        BassAudioWriter.InitializeOwnedSession(out ownedSession);
        BassAudioPlayer.DefaultVolume = 1f;
        BassAudioPlayer.IsDeviceMuted = false;
        BassAudioPlayer.DeviceVolume = 1f;
    }

    [TestCleanup]
    public void ShutdownAudioRuntime()
    {
        ExceptionDispatchInfo? failure = null;
        CaptureCleanup(ref failure, () =>
        {
            if (!BassAudioWriter.TryReleaseEncoder())
            {
                throw new InvalidOperationException("The writer encoder owner did not release.");
            }
        });
        CaptureCleanup(ref failure, () =>
        {
            if (ownedSession == null)
            {
                BassAudioPlayer.Free();
            }
            else if (!BassAudioPlayer.Free(ownedSession))
            {
                throw new InvalidOperationException("The scheduled audio session did not release.");
            }
        });
        CaptureCleanup(ref failure, BassAudioRuntime.Shutdown);
        CaptureCleanup(ref failure, () => BassAudioPlayer.IsDeviceMuted = previousDeviceMuted);
        CaptureCleanup(ref failure, () => BassAudioPlayer.DeviceVolume = previousDeviceVolume);
        CaptureCleanup(ref failure, () => BassAudioPlayer.DefaultVolume = previousDefaultVolume);
        CaptureCleanup(ref failure, () => BassAudioPlayer.Frequency = previousFrequency);
        CaptureCleanup(ref failure, () => BassAudioPlayer.Format = previousFormat);
        ownedSession = null;
        failure?.Throw();
    }

    /// <summary>同じ譜面を異なるpull区切りで再生してもwriterと全フレームのPCMが一致し、予約境界で音の欠落・重複が生じないことを検出します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    public void RealtimeMixer_PreservesWriterFramesAcrossDifferentPullDeadlines()
    {
        using var directory = new TemporaryDirectory();
        float[] sourceSamples = BuildSourceSamples();
        File.WriteAllBytes(directory.File("audio.wav"), BuildFloatWave(48000, sourceSamples));
        string chartPath = directory.File("chart.bms");
        WriteChart(chartPath,
            "#WAV01 audio.wav\n"
            + "#00001:01\n"
            + "#00101:01\n");
        string outputPath = directory.File("writer-output");

        using var writer = new BMSAutoPlayWriter(new BMSFile(chartPath));
        writer.LoadResources();
        writer.Write(EncoderType.WAVE, 0.4f, outputPath, BMSAutoPlayWriter.Normalization.NONE);
        AudioTestWaveFile writerWave = AudioTestWaveFileReader.Read(File.ReadAllBytes(outputPath + ".wav"));
        Assert.AreEqual((ushort)3, writerWave.Format);
        Assert.AreEqual((ushort)2, writerWave.Channels);
        Assert.AreEqual(48000, writerWave.SampleRate);

        BassAudioPlayer.SetBmsTempoChange(1f);
        BassAudioSession session = writer.ResourceSession;
        session.SetCallbackOutputPaused(true);
        session.ObserveCallbackPullSize(2048);
        var mixer = new AudioPcmRenderer(session.MixerHandle, 48000, 2);
        int totalFrames = writerWave.DataLength / (writerWave.Channels * sizeof(float));
        float[] realtimeSamples = new float[checked(totalFrames * writerWave.Channels)];
        int channelCount = Bass.ChannelGetInfo(session.MixerHandle).Channels;
        long mixerFrameAtStart = GetMixerFrame(session, channelCount);

        using (var scheduler = new BmsRealtimeAudioScheduler(
                   writer.AudioSchedule,
                   writer.AudioResourcesByIndex,
                   session,
                   new BassMixerSourceNativeBoundary(),
                   writer.Duration,
                   segmentStartSongFrame: 0,
                   playbackRate: 1f,
                   generation: 7))
        {
            Assert.AreEqual(mixerFrameAtStart, scheduler.OriginMixerFrame,
                "開始時のsong frame 0は、停止中のinput mixer位置へ対応します。");

            int[] pullPattern = [127, 1009, 73, 2048, 399, 1531];
            int patternIndex = 0;

            long renderedFrames = 0;
            while (renderedFrames < totalFrames)
            {
                scheduler.TickWithoutNullOutputAdvance();
                int frames = checked((int)Math.Min(
                    pullPattern[patternIndex++ % pullPattern.Length],
                    totalFrames - renderedFrames));
                AudioPcmReadResult result = mixer.ReadFrames(
                    realtimeSamples.AsSpan(checked((int)renderedFrames * channelCount), checked(frames * channelCount)),
                    frames);
                Assert.AreEqual(frames, result.FramesRead);
                Assert.IsFalse(result.ReachedEnd);
                renderedFrames += frames;
            }
            scheduler.TickWithoutNullOutputAdvance();
        }

        const int secondEventFrame = 96000;
        int sourceFrames = sourceSamples.Length / 2;
        for (int frame = 0; frame < totalFrames; frame++)
        {
            for (int channel = 0; channel < writerWave.Channels; channel++)
            {
                float actual = realtimeSamples[frame * writerWave.Channels + channel];
                float writerValue = ReadFloatSample(writerWave, frame, channel);
                Assert.AreEqual(writerValue, (float)(actual * 0.16d), 1e-8f,
                    $"Realtime and NONE-normalized Writer differ at frame {frame}, channel {channel}.");

                float source = frame < sourceFrames
                    ? sourceSamples[frame * 2 + channel]
                    : frame >= secondEventFrame && frame < secondEventFrame + sourceFrames
                        ? sourceSamples[(frame - secondEventFrame) * 2 + channel]
                        : 0f;
                Assert.AreEqual(source, actual, 0f, $"Independent frame expectation failed at frame {frame}, channel {channel}.");
            }
        }

        Assert.AreEqual(0f, realtimeSamples[(secondEventFrame - 1) * 2]);
        Assert.AreEqual(sourceSamples[0], realtimeSamples[secondEventFrame * 2]);
        writer.DisposeAudioSourcesAfterUse();
    }

    /// <summary>実Tempoの初回と設定変更直後に消費した入力位置まで、本番の先行予約が確定済みであることを確認します。</summary>
    /// <remarks>48/96 kHzの代表設定と速度の互換範囲で、無音の実取得で測った入力端の直前に発音を置きます。</remarks>
    [TestMethod]
    [DataRow(48000, 0.05f, 0, false)]
    [DataRow(48000, 1f, 0, false)]
    [DataRow(48000, 2f, 0, false)]
    [DataRow(48000, 50f, 0, false)]
    [DataRow(48000, 1.9f, 2, false)]
    [DataRow(96000, 1f, 12, false)]
    [DataRow(48000, 1.9f, 2, true)]
    [DataRow(96000, 1f, 12, true)]
    public void TempoOutputPullLookAhead_IsMeasuredAtSupportedRatesAndObservedBlockSizes(
        int sampleRate, float speed, int pitch, bool changeAfterFirstPull)
    {
        const int callbackFrames = 4096;
        const int bytesPerFrame = 2 * sizeof(float);
        int[][] pullScenarios = changeAfterFirstPull
            ? [[callbackFrames, callbackFrames, callbackFrames, callbackFrames]]
            : [[128, callbackFrames], [callbackFrames, callbackFrames]];
        float initialSpeed = changeAfterFirstPull ? 1f : speed;
        int initialPitch = changeAfterFirstPull ? 0 : pitch;
        BassAudioSession session = ReinitializeTuningSession(sampleRate, NullOutputProcessing.Raw);
        session.SetCallbackOutputPaused(true);
        try
        {
            long[][] measuredEnds = pullScenarios.Select(MeasureInputEnds).ToArray();
            long farEvent = 32L * sampleRate;
            long[] eventFrames = measuredEnds.SelectMany(ends => ends)
                .Where(end => end > 0)
                .Select(end => end - 1)
                .Append(0)
                .Append(farEvent)
                .Distinct()
                .Order()
                .ToArray();
            Assert.AreEqual(farEvent, eventFrames[^1]);

            using var directory = new TemporaryDirectory();
            string chartPath = directory.File("tempo-lookahead.bmson");
            File.WriteAllBytes(directory.File("silent.wav"), BuildFloatWave(sampleRate, new float[1024]));
            string notes = string.Join(',', eventFrames.Select(frame => "{\"y\":" + frame + ",\"x\":1,\"c\":false}"));
            // BPM 60、分解能と実効rateを同じ値にすると、yと入力frameが一致する。
            File.WriteAllText(chartPath,
                "{\"info\":{\"init_bpm\":60,\"resolution\":" + sampleRate + "},\"sound_channels\":["
                + "{\"name\":\"silent.wav\",\"notes\":[" + notes + "]}]}");
            using var player = new BMSAutoPlayer(PlaybackChart.Load(chartPath));
            player.LoadResources();
            CollectionAssert.AreEqual(eventFrames, player.AudioSchedule.Events.Select(item => item.StartFrame).ToArray());

            for (int scenario = 0; scenario < pullScenarios.Length; scenario++)
            {
                int[] pulls = pullScenarios[scenario];
                session.ObserveCallbackPullSize(pulls[0]);
                BassAudioPlayer.SetBmsTempoChange(initialSpeed, initialPitch);
                int tempoHandle = BassAudioPlayer.OutputMixerHandle;
                long origin = GetMixerFrame(session, 2);
                var native = new RecordingScheduledNativeBoundary();
                // 無音の発音も実際のnative予約位置が観測できるよう個別に予約する。
                using (var scheduler = new BmsRealtimeAudioScheduler(
                           player.AudioSchedule, player.AudioResourcesByIndex, session, native, player.Duration,
                           0, initialSpeed, scenario + 1, getTimestamp: static () => 0, pitch: initialPitch))
                {
                    Assert.AreEqual(origin, scheduler.OriginMixerFrame, "予約余裕を曲の原点へ加えません。");
                    var renderer = new AudioPcmRenderer(tempoHandle, sampleRate, 2);
                    float[] pcm = new float[callbackFrames * 2];

                    HashSet<long> SnapshotReservedFrames() => native.SnapshotReservations()
                        .Where(reservation => reservation.Resumed)
                        .Select(reservation => reservation.StartBytes / bytesPerFrame)
                        .ToHashSet();

                    void PullAndAssertReserved(int i, float rate, int semitones, long? oldReservedThrough = null)
                    {
                        int frames = pulls[i];
                        Assert.IsFalse(scheduler.ScheduledMixerDiagnostics.AllEventsReserved,
                            "曲末までの一括予約による上限で先行余裕を隠しません。");
                        HashSet<long> reserved = SnapshotReservedFrames();
                        long before = GetMixerFrame(session, 2);
                        AudioPcmReadResult read = renderer.ReadFrames(pcm, frames);
                        long after = GetMixerFrame(session, 2);
                        Assert.AreEqual(frames, read.FramesRead);
                        Assert.IsFalse(read.ReachedEnd);
                        Assert.AreEqual(measuredEnds[scenario][i], after - origin,
                            "境界の無音発音を含めても実Tempoの入力位置は変わりません。");
                        Assert.IsLessThanOrEqualTo(reserved.Max() + 1, after,
                            $"実Tempoの入力端 {after} を予約が覆います。{sampleRate} Hz、速度{rate:G}、半音差{semitones}。");
                        foreach (long eventFrame in eventFrames)
                        {
                            long absoluteFrame = origin + eventFrame;
                            if (absoluteFrame >= before && absoluteFrame < after)
                            {
                                Assert.Contains(absoluteFrame, reserved, $"取得前に曲内frame {eventFrame}を予約します。");
                            }
                        }
                        if (oldReservedThrough is long oldEnd)
                        {
                            Assert.IsGreaterThan(oldEnd, after, "設定変更後の最初の取得が、更新前の予約を越えます。");
                        }

                        long extra = Math.Max(0, after - before - (long)Math.Ceiling(frames * (double)rate));
                        TestContext.WriteLine(
                            $"tempoPull: sampleRate={sampleRate}, rate={rate:G}, pitch={semitones}, requestedOutputFrames={frames}, inputFramesConsumed={after - before}, extraInputFrames={extra}");
                    }

                    for (int i = 0; i < pulls.Length; i++)
                    {
                        if (changeAfterFirstPull && i == pulls.Length - 1)
                        {
                            long oldReservedThrough = SnapshotReservedFrames().Max() + 1;
                            scheduler.ApplyPlaybackTuning(speed, pitch);
                            Assert.AreEqual(tempoHandle, BassAudioPlayer.OutputMixerHandle);
                            AssertTempoAttributes(tempoHandle, speed, pitch);
                            // 次の制御周期が補充する前に、新設定で初めて取得する。
                            PullAndAssertReserved(i, speed, pitch, oldReservedThrough);
                        }
                        else
                        {
                            if (i != 0 && !changeAfterFirstPull)
                            {
                                session.ObserveCallbackPullSize(pulls[i]);
                                scheduler.TickWithoutNullOutputAdvance();
                            }
                            PullAndAssertReserved(i, initialSpeed, initialPitch);
                        }
                    }
                }
                BassAudioPlayer.ResetTempoChange();
            }
        }
        finally
        {
            BassAudioPlayer.ResetTempoChange();
            session.SetCallbackOutputPaused(false);
        }

        long[] MeasureInputEnds(int[] pulls)
        {
            BassAudioPlayer.SetBmsTempoChange(initialSpeed, initialPitch);
            try
            {
                long origin = GetMixerFrame(session, 2);
                var renderer = new AudioPcmRenderer(BassAudioPlayer.OutputMixerHandle, sampleRate, 2);
                float[] pcm = new float[callbackFrames * 2];
                long[] ends = new long[pulls.Length];
                for (int i = 0; i < pulls.Length; i++)
                {
                    if (changeAfterFirstPull && i == pulls.Length - 1)
                    {
                        BassAudioPlayer.SetBmsTempoChange(speed, pitch);
                    }
                    renderer.ReadFramesExactly(pcm, 0, pulls[i]);
                    ends[i] = GetMixerFrame(session, 2) - origin;
                }
                return ends;
            }
            finally
            {
                BassAudioPlayer.ResetTempoChange();
            }
        }
    }

    /// <summary>物理出力のcallbackサイズが未観測の場合、scheduler構築とplayer開始の双方が失敗し未準備の予約で再生しないことを確認します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PhysicalSessionWithoutCallback_RejectsSchedulerConstructionAndPlaybackStart(bool startPlayer)
    {
        using var directory = new TemporaryDirectory();
        string path = directory.File("unobserved.bms");
        WriteChart(path, "#00111:00\n");
        using var player = new BMSAutoPlayer(new BMSFile(path));
        player.LoadResources();
        BassAudioSession session = player.ResourceSession;
        Assert.AreEqual(0, session.MaximumCallbackFrames);
        BassAudioPlayer.DeviceDriver originalBackend = session.ActualBackend;
        try
        {
            session.ActualBackend = BassAudioPlayer.DeviceDriver.WASAPI_SHARED;
            if (startPlayer)
            {
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(player.Start);
                Assert.IsNull(player.RealtimeScheduler);
            }
            else
            {
                Assert.ThrowsExactly<InvalidOperationException>(() => new BmsRealtimeAudioScheduler(
                    player.AudioSchedule, player.AudioResourcesByIndex, session, new BassMixerSourceNativeBoundary(),
                    player.Duration, 0, 1f, 0));
            }
            Assert.AreEqual(-1, session.RealtimeReservedCallbackFrames);
        }
        finally { session.ActualBackend = originalBackend; }
    }

    /// <summary>callbackブロックが準備した先行幅を超えて増えた場合、tempo入力を進めず失敗を保持し出力を無音にすることを確認します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    public void CallbackBlockGrowthBeyondPreparedLeadFailsBeforeTempoPull()
    {
        const int reservedCallbackFrames = 128;
        const int grownCallbackFrames = 4096;
        using var directory = new TemporaryDirectory();
        using var source = AudioMixerSignalFixture.TemporaryFloatWave.Create(
            48000,
            48000L * 4,
            _ => 0.125f);
        File.Copy(source.Path, directory.File("growth.wav"));
        string chartPath = directory.File("callback-growth.bms");
        WriteChart(chartPath, "#WAV01 growth.wav\n#00011:01\n");

        BMSAutoPlayer? player = null;
        BmsRealtimeAudioScheduler? scheduler = null;
        BassAudioSession? session = null;
        int previousCallbackOutputHandle = 0;
        AudioPcmRenderer? previousCallbackPcmRenderer = null;
        AudioOutputProcessor? previousOutputProcessor = null;
        IntPtr callbackBuffer = IntPtr.Zero;
        ExceptionDispatchInfo? cleanupFailure = null;
        try
        {
            player = new BMSAutoPlayer(new BMSFile(chartPath));
            player.LoadResources();
            BassAudioSession activeSession = player.ResourceSession;
            session = activeSession;
            previousCallbackOutputHandle = activeSession.CallbackOutputHandle;
            previousCallbackPcmRenderer = activeSession.CallbackPcmRenderer;
            previousOutputProcessor = activeSession.OutputProcessor;
            activeSession.SetCallbackOutputPaused(true);
            BassAudioPlayer.SetBmsTempoChange(1f);
            activeSession.PublishCallbackOutputHandle(BassAudioPlayer.OutputMixerHandle);
            activeSession.CallbackPcmRenderer = new AudioPcmRenderer(BassAudioPlayer.OutputMixerHandle, 48000, 2);
            activeSession.OutputProcessor = new AudioOutputProcessor(48000, 1d);
            int initialPullBytes = checked(reservedCallbackFrames * 2 * sizeof(float));
            callbackBuffer = Marshal.AllocHGlobal(checked(grownCallbackFrames * 2 * sizeof(float)));
            Assert.AreEqual(
                initialPullBytes,
                BassAudioPlayer.ReadPublishedCallbackOutput(activeSession, callbackBuffer, initialPullBytes));
            Assert.AreEqual(reservedCallbackFrames, activeSession.MaximumCallbackFrames);
            Assert.AreEqual(-1, activeSession.RealtimeReservedCallbackFrames);

            scheduler = new BmsRealtimeAudioScheduler(
                player.AudioSchedule,
                player.AudioResourcesByIndex,
                activeSession,
                new BassMixerSourceNativeBoundary(),
                player.Duration,
                segmentStartSongFrame: 0,
                playbackRate: 1f,
                generation: 41);
            Assert.AreEqual(reservedCallbackFrames, activeSession.RealtimeReservedCallbackFrames);

            activeSession.SetCallbackOutputPaused(false);
            Assert.AreEqual(
                initialPullBytes,
                BassAudioPlayer.ReadPublishedCallbackOutput(activeSession, callbackBuffer, initialPullBytes));
            Assert.IsFalse(activeSession.HasCallbackOutputFailure);

            long mixerFrameBeforeGrowthPull = GetMixerFrame(activeSession, 2);
            int grownPullBytes = checked(grownCallbackFrames * 2 * sizeof(float));
            byte[] sentinel = Enumerable.Repeat((byte)0xA5, grownPullBytes).ToArray();
            Marshal.Copy(sentinel, 0, callbackBuffer, sentinel.Length);
            Assert.AreEqual(
                grownPullBytes,
                BassAudioPlayer.ReadPublishedCallbackOutput(activeSession, callbackBuffer, grownPullBytes));
            long mixerFrameAfterGrowthPull = GetMixerFrame(activeSession, 2);
            byte[] returned = new byte[grownPullBytes];
            Marshal.Copy(callbackBuffer, returned, 0, returned.Length);

            Assert.AreEqual(mixerFrameBeforeGrowthPull, mixerFrameAfterGrowthPull);
            Assert.IsTrue(returned.All(value => value == 0));
            Assert.IsTrue(activeSession.HasCallbackOutputFailure);
            Assert.AreEqual(grownCallbackFrames, activeSession.MaximumCallbackFrames);
            Assert.AreEqual(reservedCallbackFrames, activeSession.RealtimeReservedCallbackFrames);
        }
        finally
        {
            if (player != null && session is BassAudioSession activeSession)
            {
                CaptureCleanup(ref cleanupFailure, () => activeSession.SetCallbackOutputPaused(true));
                if (scheduler != null)
                {
                    CaptureCleanup(ref cleanupFailure, scheduler.Dispose);
                }
                CaptureCleanup(ref cleanupFailure, BassAudioPlayer.ResetTempoChange);
                CaptureCleanup(ref cleanupFailure, () => activeSession.PublishCallbackOutputHandle(previousCallbackOutputHandle));
                CaptureCleanup(ref cleanupFailure, () => activeSession.CallbackPcmRenderer = previousCallbackPcmRenderer);
                CaptureCleanup(ref cleanupFailure, () => activeSession.OutputProcessor = previousOutputProcessor);
                CaptureCleanup(ref cleanupFailure, player.DisposeAudioSourcesAfterUse);
                CaptureCleanup(ref cleanupFailure, () => activeSession.SetCallbackOutputPaused(false));
            }
            if (callbackBuffer != IntPtr.Zero)
            {
                CaptureCleanup(ref cleanupFailure, () => Marshal.FreeHGlobal(callbackBuffer));
            }
        }
        cleanupFailure?.Throw();
    }

    /// <summary>拡張BPM・STOP・小節長変更を含む譜面について独立に求めた開始フレームとPCMをwriter・realtime双方へ照合し、時刻変換の共通誤りも検出します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    public void ParsedTempoStopAndMeasureChangesMatchIndependentWriterAndRealtimeFrames()
    {
        using var directory = new TemporaryDirectory();
        const int sourceFrameCount = 144000;
        float[] sourceSamples = BuildTimingPatternSamples(sourceFrameCount);
        File.WriteAllBytes(directory.File("audio.wav"), BuildFloatWave(48000, sourceSamples));
        string chartPath = directory.File("timing-chart.bms");
        WriteChart(chartPath,
            "#BPM01 240\n"
            + "#STOP01 192\n"
            + "#WAV01 audio.wav\n"
            + "#WAV02 audio.wav\n"
            + "#00001:01\n"
            + "#00011:01\n"
            + "#00012:0202\n"
            + "#00008:0001\n"
            + "#00009:00000001\n"
            + "#00102:0.5\n"
            + "#00111:0100\n"
            + "#00112:0002\n");
        string outputPath = directory.File("writer-output");

        using var writer = new BMSAutoPlayWriter(new BMSFile(chartPath));
        writer.LoadResources();

        // 120 BPMで小節前半が1秒、EXBPM後の四分小節と192刻みSTOPが各0.25秒・1秒、
        // 残り四分小節が0.25秒。次小節は長さ0.5なので0.5秒、その中点は2.75秒です。
        Assert.IsNotNull(writer.Bms);
        Assert.AreEqual(TimeSpan.FromSeconds(1), writer.Bms.Measures[0].ExBpm.Single().AbsoluteTime);
        Assert.AreEqual(TimeSpan.FromMilliseconds(1250), writer.Bms.Measures[0].Stop.Single().AbsoluteTime);
        Assert.AreEqual(TimeSpan.FromSeconds(3), writer.Bms.Duration);
        long[][] independentExpectedEvents =
        [
            [1, 0],
            [2, 0],
            [2, 48000],
            [1, 120000],
            [2, 132000]
        ];
        long[][] scheduledEvents = writer.AudioSchedule.Events
            .Select(audioEvent => new[] { (long)audioEvent.WavIndex, audioEvent.StartFrame })
            .ToArray();
        CollectionAssert.AreEqual(independentExpectedEvents, scheduledEvents);

        writer.Write(
            EncoderType.WAVE,
            quality: 0.4f,
            outputPath,
            BMSAutoPlayWriter.Normalization.NONE);
        AudioTestWaveFile writerWave = AudioTestWaveFileReader.Read(File.ReadAllBytes(outputPath + ".wav"));
        int totalFrames = writerWave.DataLength / (writerWave.Channels * sizeof(float));
        Assert.AreEqual(276000, totalFrames);

        BassAudioPlayer.SetBmsTempoChange(1f);
        BassAudioSession session = writer.ResourceSession;
        session.SetCallbackOutputPaused(true);
        session.ObserveCallbackPullSize(2048);
        var renderer = new AudioPcmRenderer(session.MixerHandle, 48000, 2);
        float[] realtimeSamples = new float[checked(totalFrames * 2)];
        long mixerFrameAtStart = GetMixerFrame(session, channelCount: 2);
        using (var scheduler = new BmsRealtimeAudioScheduler(
                   writer.AudioSchedule,
                   writer.AudioResourcesByIndex,
                   session,
                   new BassMixerSourceNativeBoundary(),
                   writer.Duration,
                   segmentStartSongFrame: 0,
                   playbackRate: 1f,
                   generation: 11))
        {
            Assert.AreEqual(mixerFrameAtStart, scheduler.OriginMixerFrame,
                "開始時のsong frame 0は、停止中のinput mixer位置へ対応します。");
            int[] pullPattern = [31, 509, 97, 1703, 251, 2048];
            int patternIndex = 0;

            long renderedFrames = 0;
            while (renderedFrames < totalFrames)
            {
                scheduler.TickWithoutNullOutputAdvance();
                int frames = checked((int)Math.Min(
                    pullPattern[patternIndex++ % pullPattern.Length],
                    totalFrames - renderedFrames));
                AudioPcmReadResult result = renderer.ReadFrames(
                    realtimeSamples.AsSpan(checked((int)renderedFrames * 2), frames * 2),
                    frames);
                Assert.AreEqual(frames, result.FramesRead);
                Assert.IsFalse(result.ReachedEnd);
                renderedFrames += frames;
            }
            scheduler.TickWithoutNullOutputAdvance();
        }

        for (int frame = 0; frame < totalFrames; frame++)
        {
            for (int channel = 0; channel < 2; channel++)
            {
                float expected = GetIndependentTimingSample(sourceSamples, frame, channel);
                float actual = realtimeSamples[frame * 2 + channel];
                float fromWriter = ReadFloatSample(writerWave, frame, channel) / 0.16f;
                Assert.AreEqual(expected, actual, 1e-7f,
                    $"Independent parsed-event expectation failed at frame {frame}, channel {channel}.");
                Assert.AreEqual(expected, fromWriter, 1e-6f,
                    $"Writer and realtime differ at frame {frame}, channel {channel}.");
            }
        }

        BmsAudioResource indexOneResource = writer.AudioResourcesByIndex[1]
            ?? throw new AssertFailedException("The first aliased WAV resource was not loaded.");
        BmsAudioResource indexTwoResource = writer.AudioResourcesByIndex[2]
            ?? throw new AssertFailedException("The second aliased WAV resource was not loaded.");
        Assert.AreSame(indexOneResource, indexTwoResource);
        Assert.AreSame(indexOneResource.Audio, indexTwoResource.Audio);
        writer.DisposeAudioSourcesAfterUse();
    }

    /// <summary>自然終了の回収をgateで止めた間は終了通知とCompletionを完了させず、回収後に一回だけ通知して停止状態へ戻ることを確認します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    public async Task InternalPlayer_NotifiesExitOnceAfterNaturalPlaybackCleanupCompletes()
    {
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(
            directory.File("audio.wav"),
            BuildFloatWave(48000, BuildConstantSamples(4800, 0.125f)));
        string chartPath = directory.File("natural-exit-chart.bms");
        WriteChart(chartPath,
            "#WAV01 audio.wav\n"
            + "#00002:0.001\n"
            + "#00011:01\n");
        var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseStopping = new ManualResetEventSlim(initialState: false);
        var player = new GatedStoppingBmsAutoPlayer(
            new BMSFile(chartPath),
            new BassMixerSourceNativeBoundary(),
            stopping,
            releaseStopping);
        var wrapper = new InternalBMSAutoPlayerSoundOnly(
            new RealtimeTestPlayerSettingsGateway(),
            new RealtimeTestPlaybackRuntime(),
            autoPlayerFactory: _ => player);
        var exitNotified = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int exitCount = 0;
        bool cleanupWasCompleteAtNotification = false;
        Task playback = Task.CompletedTask;

        try
        {
            playback = wrapper.PlayStart(chartPath, (_, _) =>
            {
                Interlocked.Increment(ref exitCount);
                BassAudioSession session = player.ResourceSession;
                cleanupWasCompleteAtNotification = player.RealtimeScheduler == null
                    && player.PlayState == PlayState.Stopped
                    && player.CurrentTime == player.Duration
                    && BassAudioPlayer.OutputMixerHandle == session.MixerHandle
                    && session.GetPlayerStreams().Count == 0;
                exitNotified.TrySetResult();
            });

            Task boundary = await Task.WhenAny(stopping.Task, playback);
            if (!ReferenceEquals(boundary, stopping.Task))
            {
                await playback;
            }
            await stopping.Task;
            Assert.IsFalse(playback.IsCompleted,
                "曲長到達後も再生Taskは音声cleanupの完了まで保留されます。");
            Assert.IsFalse(exitNotified.Task.IsCompleted,
                "終了通知は再生Taskのcleanup完了前に進みません。");

            releaseStopping.Set();
            Task completionBoundary = await Task.WhenAny(exitNotified.Task, playback);
            if (ReferenceEquals(completionBoundary, playback))
            {
                await playback;
            }
            await exitNotified.Task;
            await playback;

            Assert.AreEqual(1, Volatile.Read(ref exitCount));
            Assert.IsTrue(cleanupWasCompleteAtNotification,
                "通知時点でscheduler、tempo出力、voiceのcleanupが完了している必要があります。");
        }
        finally
        {
            releaseStopping.Set();
            try
            {
                await playback;
            }
            catch
            {
            }
            wrapper.CloseProcess();
        }
    }
    /// <summary>一時停止中のseekと速度変更では実音声時計と出力を凍結し、再開後は指定位置から進んで自然終了することを確認します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    public async Task PauseSeekAndRateChangesKeepTheRealtimeGraphFrozenUntilResume()
    {
        using var directory = new TemporaryDirectory();
        const int sourceFrameCount = 48000 * 4;
        File.WriteAllBytes(
            directory.File("audio.wav"),
            BuildFloatWave(48000, BuildConstantSamples(sourceFrameCount, 0.05f)));
        string chartPath = directory.File("chart.bms");
        WriteChart(chartPath,
            "#WAV01 audio.wav\n"
            + "#00011:01\n"
            + "#00111:01\n");
        var player = new TickObservedBmsAutoPlayer(new BMSFile(chartPath));
        player.LoadResources();
        BassAudioSession session = player.ResourceSession;
        int capturedResamplingQuality = session.SampleRateConversionQuality;
        Assert.IsTrue(Bass.ChannelGetAttribute(
            session.MixerHandle,
            (ChannelAttribute)0x15001,
            out float capturedMixerThreadCount));
        int originalCallbackOutputHandle = session.CallbackOutputHandle;
        AudioPcmRenderer? originalCallbackRenderer = session.CallbackPcmRenderer;
        AudioOutputProcessor? originalOutputProcessor = session.OutputProcessor;
        session.CallbackPcmRenderer = new AudioPcmRenderer(BassAudioPlayer.OutputMixerHandle, 48000, 2);
        session.OutputProcessor = new AudioOutputProcessor(48000, 1d);
        session.PublishCallbackOutputHandle(BassAudioPlayer.OutputMixerHandle);
        long[] eventFramesBefore = player.AudioSchedule.Events.Select(item => item.StartFrame).ToArray();

        void AssertCapturedAudioSettingsRemain()
        {
            Assert.AreEqual(capturedResamplingQuality, session.SampleRateConversionQuality);
            Assert.IsTrue(Bass.ChannelGetAttribute(
                session.MixerHandle,
                (ChannelAttribute)0x15001,
                out float currentMixerThreadCount));
            Assert.AreEqual(capturedMixerThreadCount, currentMixerThreadCount);
        }

        try
        {
            Task<PlaybackStateSnapshot> firstTick = player.ArmNextStateApplication();
            Task playback = player.Start();
            _ = await AwaitTickOrPlaybackCompletion(firstTick, playback);

            player.Pause();
            Assert.AreEqual(PlayState.Paused, player.PlayState);
            AssertCapturedAudioSettingsRemain();
            Assert.IsTrue(session.WithCallbackOutputPull(paused => paused));
            long mixerFrameBeforePausedPull = GetMixerFrame(session, channelCount: 2);
            const int callbackFrames = 32;
            int callbackBytes = callbackFrames * 2 * sizeof(float);
            IntPtr buffer = Marshal.AllocHGlobal(callbackBytes);
            try
            {
                for (int offset = 0; offset < callbackBytes; offset += sizeof(int))
                {
                    Marshal.WriteInt32(buffer, offset, unchecked((int)0x7fc00000));
                }

                Assert.AreEqual(
                    callbackBytes,
                    BassAudioPlayer.ReadPublishedCallbackOutput(session, buffer, callbackBytes));
                float[] callbackPcm = new float[callbackFrames * 2];
                Marshal.Copy(buffer, callbackPcm, 0, callbackPcm.Length);
                CollectionAssert.AreEqual(new float[callbackPcm.Length], callbackPcm);
                Assert.AreEqual(mixerFrameBeforePausedPull, GetMixerFrame(session, channelCount: 2));
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }

            foreach (float rate in new[] { 0.05f, 2f, 1f, 50f, 1f })
            {
                player.PlaybackRate = rate;
                Assert.AreEqual(rate, player.PlaybackRate);
                Assert.IsTrue(session.WithCallbackOutputPull(paused => paused));
            }
            CollectionAssert.AreEqual(eventFramesBefore, player.AudioSchedule.Events.Select(item => item.StartFrame).ToArray());
            AssertCapturedAudioSettingsRemain();

            var firstSeek = TimeSpan.FromMilliseconds(1500);
            player.CurrentTime = firstSeek;
            Assert.AreEqual(PlayState.Paused, player.PlayState);
            AssertCapturedAudioSettingsRemain();
            Assert.IsTrue(session.WithCallbackOutputPull(paused => paused));
            long firstSeekFrame = 72000;
            Assert.AreEqual(firstSeekFrame, player.RealtimeScheduler!.CurrentSongFrame);
            Assert.AreEqual(mixerFrameBeforePausedPull, GetMixerFrame(session, channelCount: 2));

            Task<PlaybackStateSnapshot> resumedTick = player.ArmNextStateApplication();
            player.Pause();
            long resumedMixerFrame = (await AwaitTickOrPlaybackCompletion(resumedTick, playback)).SongFrame;
            Assert.AreEqual(PlayState.Playing, player.PlayState);
            AssertCapturedAudioSettingsRemain();
            Assert.IsFalse(session.WithCallbackOutputPull(paused => paused));
            while (resumedMixerFrame <= firstSeekFrame)
            {
                Task<PlaybackStateSnapshot> nextTick = player.ArmNextStateApplication();
                resumedMixerFrame = (await AwaitTickOrPlaybackCompletion(nextTick, playback)).SongFrame;
            }
            Assert.IsTrue(resumedMixerFrame > firstSeekFrame);

            player.Pause();
            Assert.AreEqual(PlayState.Paused, player.PlayState);
            var finalSeek = TimeSpan.FromMilliseconds(3500);
            player.CurrentTime = finalSeek;
            AssertCapturedAudioSettingsRemain();
            Assert.IsTrue(session.WithCallbackOutputPull(paused => paused));
            Assert.AreEqual(168000L, player.RealtimeScheduler!.CurrentSongFrame);

            Task<PlaybackStateSnapshot> finalTick = player.ArmNextStateApplication();
            player.Pause();
            _ = await AwaitTickOrPlaybackCompletion(finalTick, playback);
            await playback;
            Assert.AreEqual(PlayState.Stopped, player.PlayState);
            AssertCapturedAudioSettingsRemain();
            Assert.IsFalse(session.HasCallbackOutputFailure);
        }
        finally
        {
            try
            {
                if (player.PlayState != PlayState.Stopped)
                {
                    player.Stop();
                }
                player.DisposeAudioSourcesAfterUse();
            }
            finally
            {
                session.SetCallbackOutputPaused(true);
                session.PublishCallbackOutputHandle(originalCallbackOutputHandle);
                session.CallbackPcmRenderer = originalCallbackRenderer;
                session.OutputProcessor = originalOutputProcessor;
            }
        }
    }

    /// <summary>曲末BからAへの最初の再生tickで、実シークが長いBGMとLNを音源途中から予約し、同じ再生が続きます。再構築中は時計がBと旧世代を保ちます。折返し内の再入pullには無音を返し、明示停止を回収します。 速度と音程はseekと折返し後のnativeストリームにも反映されます。</summary>
    [TestMethod]
    public async Task LoopAtDurationRestoresLongVoicesThroughNativeSeek()
    {
        using var directory = new TemporaryDirectory();
        string path = directory.File("loop-at-end.bms");
        WriteChart(path, "#WAV01 bgm.wav\n#WAV02 long-note.wav\n#00001:01\n#00051:00020002\n");
        File.WriteAllBytes(directory.File("bgm.wav"), BuildFloatWave(48000, BuildConstantSamples(48000 * 6, 0.05f)));
        File.WriteAllBytes(directory.File("long-note.wav"), BuildFloatWave(48000, BuildConstantSamples(48000 * 4, 0.1f)));

        BassAudioSession session = ownedSession!;
        const int callbackBytes = 32 * 2 * sizeof(float);
        int originalOutputHandle = session.CallbackOutputHandle;
        AudioPcmRenderer? originalRenderer = session.CallbackPcmRenderer;
        AudioOutputProcessor? originalProcessor = session.OutputProcessor;
        IntPtr buffer = IntPtr.Zero;
        int pullCount = 0;
        bool observeFold = false;
        var clock = new ManualPlaybackTimestamp();
        (TimeSpan Position, long Revision) atB = default;
        TickObservedBmsAutoPlayer? observedPlayer = null;
        var native = new RecordingScheduledNativeBoundary(() =>
        {
            if (observeFold)
            {
                // 折返しの音声位置確定中に同じ出力境界へ再入し、新旧グラフともに聞こえないことを観測します。
                Assert.IsTrue(session.IsCallbackOutputPaused);
                Marshal.WriteInt32(buffer, unchecked((int)0x7fc00000));
                int bytes = BassAudioPlayer.ReadPublishedCallbackOutput(session, buffer, callbackBytes, out int processedFrames);
                Assert.AreEqual(callbackBytes, bytes);
                Assert.AreEqual(0, processedFrames, "折返しの位置確定は出力を止めたまま行います。");
                Assert.AreEqual(0, Marshal.ReadInt32(buffer));
                pullCount++;
                clock.Advance(TimeSpan.FromSeconds(2));
                Assert.IsNotNull(observedPlayer);
                Assert.AreEqual(atB, observedPlayer.GetPlaybackPosition(),
                    "再構築中は実時刻が進んでもBの位置と世代を維持します。");
            }
        });
        using var player = new TickObservedBmsAutoPlayer(new BMSFile(path), native, clock.Read);
        observedPlayer = player;
        Task? playback = null;
        PlaybackTickGate? gate = null;
        try
        {
            buffer = Marshal.AllocHGlobal(callbackBytes);
            player.LoadResources();
            Assert.AreEqual(TimeSpan.FromSeconds(6), player.Duration);
            session.CallbackPcmRenderer = new AudioPcmRenderer(session.MixerHandle, 48000, 2);
            session.OutputProcessor = new AudioOutputProcessor(48000, 1d);
            session.PublishCallbackOutputHandle(session.MixerHandle);
            player.SetPlaybackTuning(1f, -5);
            Task<PlaybackStateSnapshot> firstTick = player.ArmNextStateApplication();
            playback = player.Start();
            await AwaitTickOrPlaybackCompletion(firstTick, playback).WaitAsync(TimeSpan.FromSeconds(5));
            int tempoHandle = BassAudioPlayer.OutputMixerHandle;
            AssertTempoAttributes(tempoHandle, 1f, -5);
            player.Pause();
            player.SetPlaybackTuning(1.25f, 7);
            Assert.AreEqual(tempoHandle, BassAudioPlayer.OutputMixerHandle);
            AssertTempoAttributes(tempoHandle, 1.25f, 7);
            var a = TimeSpan.FromSeconds(1);
            player.CurrentTime = a;
            AssertTempoAttributes(BassAudioPlayer.OutputMixerHandle, 1.25f, 7);
            player.SetLoopPoint(isStart: true);
            player.CurrentTime = player.Duration;
            player.SetLoopPoint(isStart: false);
            player.SetLoopEnabled(true);
            Assert.AreEqual(player.Duration, player.CurrentTime);
            Assert.AreEqual(PlayState.Paused, player.PlayState);
            atB = player.GetPlaybackPosition();
            Assert.AreEqual(player.Duration, atB.Position);

            int priorPositions = native.SnapshotSourcePositions().Length;
            gate = player.BlockNextTickBeforeStateApplication();
            Task<PlaybackStateSnapshot> applied = player.ArmSeekStateApplication(a);
            observeFold = true;
            player.Pause();

            Task transition = await Task.WhenAny(gate.Entered, playback).WaitAsync(TimeSpan.FromSeconds(5));
            if (transition == playback) { await playback; }
            Assert.AreSame(gate.Entered, transition, "曲末の自然終了より先に同じ再生のtickで折り返します。");
            Assert.AreEqual(a, await gate.Entered, "音声の健康確認を折返し後の時刻で実行します。");
            Assert.AreEqual(a, player.CurrentTime);
            Assert.AreEqual(PlayState.Playing, player.PlayState);
            Assert.IsFalse(playback.IsCompleted);
            gate.Release();

            PlaybackStateSnapshot next = await AwaitStateApplicationOrPlaybackCompletion(applied, playback)
                .WaitAsync(TimeSpan.FromSeconds(5));
            AssertTempoAttributes(BassAudioPlayer.OutputMixerHandle, 1.25f, 7);
            Assert.AreEqual(a, next.CurrentTime, "折返し後に旧tickの曲末時刻を適用しません。");
            // 手動時計は折返し後に進めていないので、tickを解放してからAを確認できます。
            Assert.AreEqual((a, atB.Revision + 1), player.GetPlaybackPosition(),
                "Aの位置と新しい世代を同時に公開し、ネイティブ再構築中の実時間を含めません。");
            long[] positions = native.SnapshotSourcePositions().Skip(priorPositions).ToArray();
            // 48kHzのステレオfloat。BGMは0秒、LN始端は0.5秒なので、Aからの差は1秒と0.5秒です。
            CollectionAssert.AreEquivalent(new long[] { 48000 * 2 * sizeof(float), 24000 * 2 * sizeof(float) }, positions);
            Assert.AreEqual(2, pullCount, "折返し後に再入したpullと、二音源の位置設定が一回ずつ完了します。");
            Assert.IsFalse(session.HasCallbackOutputFailure);

            await Task.Run(player.Stop).WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.ThrowsAsync<OperationCanceledException>(() => playback);
            Assert.AreEqual(PlayState.Stopped, player.PlayState);
            Assert.IsNull(player.RealtimeScheduler);
        }
        finally
        {
            gate?.Release();
            try
            {
                if (playback != null && !playback.IsCompleted)
                {
                    await Task.Run(player.Stop).WaitAsync(TimeSpan.FromSeconds(5));
                }
            }
            finally
            {
                session.SetCallbackOutputPaused(true);
                session.PublishCallbackOutputHandle(originalOutputHandle);
                session.CallbackPcmRenderer = originalRenderer;
                session.OutputProcessor = originalProcessor;
                gate?.Dispose();
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    /// <summary>一時停止中のスライダーseekでnative位置変更が失敗すると、再生ownerが回収を終えるまで出力を凍結し元の予約失敗で終端することを確認します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    public async Task PausedSliderSeekFailureEndsPlaybackThroughItsOwnerAndKeepsOutputFrozen()
    {
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(
            directory.File("long.wav"),
            BuildFloatWave(48000, BuildConstantSamples(48000 * 4, 0.125f)));
        string chartPath = directory.File("paused-seek-failure.bms");
        WriteChart(chartPath, "#WAV01 long.wav\n#00011:01\n");

        var native = new FaultInjectingScheduledNativeBoundary(
            failResumeAt: 0,
            failNextUnlock: false,
            failSetPositionAt: 2);
        var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseStopping = new ManualResetEventSlim();
        GatedStoppingBmsAutoPlayer? activePlayer = null;
        var wrapper = new InternalBMSAutoPlayerSoundOnly(
            new RealtimeTestPlayerSettingsGateway(),
            new RealtimeTestPlaybackRuntime(),
            autoPlayerFactory: path => activePlayer = new GatedStoppingBmsAutoPlayer(
                new BMSFile(path),
                native,
                stopping,
                releaseStopping));
        Task? start = null;

        try
        {
            PlaybackStartOperation operation = wrapper.BeginStart(chartPath, null, allowPreload: true);
            start = operation.Completion;
            await operation.Ready;
            GatedStoppingBmsAutoPlayer player = activePlayer
                ?? throw new AssertFailedException("UI playback did not create its BMS player.");
            BassAudioSession session = player.ResourceSession;
            Assert.AreEqual(PlayState.Playing, player.PlayState);

            wrapper.PausePlayingBMSfileToggle();
            Assert.AreEqual(PlayState.Paused, player.PlayState);
            Assert.IsTrue(session.IsCallbackOutputPaused);
            long mixerFrameBeforeFailure = GetMixerFrame(session, channelCount: 2);

            // UIのslider setterは元のnative seek例外を吸収するため、再生Taskの終了を別に確認する。
            wrapper.CurrentTime = TimeSpan.FromMilliseconds(500);
            Assert.IsTrue(session.HasCallbackOutputFailure,
                "Pause中seekの失敗はcallback healthへ反映されます。");
            Assert.IsTrue(native.SetPositionCalls >= 2,
                "一回目のposition設定は旧voice停止、二回目はseek先voice準備です。");
            await stopping.Task;

            Assert.IsFalse(start.IsCompleted,
                "Startはcleanup所有者が完了するまで終了扱いになりません。");
            Assert.AreEqual(PlayState.Paused, player.PlayState,
                "cleanup ownerが解放されるまではpause状態を維持します。");
            Assert.IsTrue(session.IsCallbackOutputPaused,
                "失敗したpause seekはcallback出力を再開しません。");
            Assert.IsTrue(session.HasCallbackOutputFailure);
            Assert.IsNull(player.RealtimeScheduler,
                "失敗したseek区間はschedulerをpublishしません。");

            const int callbackFrames = 32;
            int callbackBytes = callbackFrames * 2 * sizeof(float);
            IntPtr callbackBuffer = Marshal.AllocHGlobal(callbackBytes);
            try
            {
                Assert.AreEqual(
                    callbackBytes,
                    BassAudioPlayer.ReadPublishedCallbackOutput(session, callbackBuffer, callbackBytes));
                float[] callbackPcm = new float[callbackFrames * 2];
                Marshal.Copy(callbackBuffer, callbackPcm, 0, callbackPcm.Length);
                CollectionAssert.AreEqual(new float[callbackPcm.Length], callbackPcm);
                Assert.AreEqual(mixerFrameBeforeFailure, GetMixerFrame(session, channelCount: 2));
            }
            finally
            {
                Marshal.FreeHGlobal(callbackBuffer);
            }

            Assert.IsTrue(native.SetPositionCalls > 0,
                "The injected failure must occur in the real active-voice seek path.");
            releaseStopping.Set();

            Exception? startFailure = null;
            try
            {
                await start;
            }
            catch (Exception exception)
            {
                startFailure = exception;
            }

            Assert.IsNotNull(startFailure, "The Start Task must report the seek failure.");
            Assert.IsTrue(GetExceptionChain(startFailure).Any(exception => exception is BmsScheduledAudioException),
                "The Start Task must retain the original scheduled seek failure.");
            Assert.AreEqual(PlayState.Stopped, player.PlayState);
            Assert.IsNull(player.RealtimeScheduler);
            Assert.AreEqual(session.MixerHandle, BassAudioPlayer.OutputMixerHandle);
            Assert.AreEqual(0, session.GetPlayerStreams().Count,
                "The playback owner releases every scheduled native voice before Start completes.");
            Assert.IsTrue(session.HasCallbackOutputFailure,
                "The session remains faulted after failed seek cleanup.");
            Assert.IsTrue(session.IsCallbackOutputPaused,
                "Faulted output remains paused after the owner completes cleanup.");
        }
        finally
        {
            releaseStopping.Set();
            if (start != null && !start.IsCompleted)
            {
                try
                {
                    await start;
                }
                catch
                {
                }
            }
            wrapper.CloseProcess();
        }
    }

    /// <summary>一時停止から再開する際の予約失敗では、ownerの回収完了まで旧音源を保持して無音を維持し、失敗を隠して再生を続けないことを確認します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    public Task PausedResumeReservationFailureEndsPlaybackThroughItsOwner() =>
        VerifyPausedReservationFailureEndsPlaybackThroughItsOwner(
            static (wrapper, _) => wrapper.PausePlayingBMSfileToggle());

    /// <summary>一時停止中の速度変更による予約失敗でも、ownerが失敗を受け取り回収後に終端し出力の凍結を維持することを確認します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    public Task PausedPlaybackRateReservationFailureEndsPlaybackThroughItsOwner() =>
        VerifyPausedReservationFailureEndsPlaybackThroughItsOwner(
            static (_, player) => player.PlaybackRate = 50f);

    private async Task VerifyPausedReservationFailureEndsPlaybackThroughItsOwner(
        Action<InternalBMSAutoPlayerSoundOnly, GatedStoppingBmsAutoPlayer> failPausedControl)
    {
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(
            directory.File("long.wav"),
            BuildFloatWave(48000, BuildConstantSamples(48000 * 4, 0.125f)));
        string chartPath = directory.File("paused-reservation-failure.bms");
        WriteChart(chartPath, "#WAV01 long.wav\n#00011:0101\n");

        var native = new FaultInjectingScheduledNativeBoundary(failResumeAt: 0, failNextUnlock: false);
        var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseStopping = new ManualResetEventSlim();
        GatedStoppingBmsAutoPlayer? activePlayer = null;
        var wrapper = new InternalBMSAutoPlayerSoundOnly(
            new RealtimeTestPlayerSettingsGateway(),
            new RealtimeTestPlaybackRuntime(),
            autoPlayerFactory: path => activePlayer = new GatedStoppingBmsAutoPlayer(
                new BMSFile(path),
                native,
                stopping,
                releaseStopping));
        Task? start = null;

        try
        {
            PlaybackStartOperation operation = wrapper.BeginStart(chartPath, null, allowPreload: true);
            start = operation.Completion;
            await operation.Ready;
            GatedStoppingBmsAutoPlayer player = activePlayer
                ?? throw new AssertFailedException("UI playback did not create its BMS player.");
            BassAudioSession session = player.ResourceSession;
            Assert.AreEqual(PlayState.Playing, player.PlayState);

            wrapper.PausePlayingBMSfileToggle();
            Assert.AreEqual(PlayState.Paused, player.PlayState);
            Assert.IsTrue(session.IsCallbackOutputPaused);
            Assert.AreEqual(1, session.GetPlayerStreams().Count,
                "開始時点のlook-aheadには先頭eventだけが予約されます。");

            // 1秒blockの実測を加え、Pause解除前のEnsureLeadだけが次eventを予約する条件を作る。
            session.ObserveCallbackPullSize(48000);
            native.FailNextResume();
            Exception? controlFailure = null;
            try
            {
                failPausedControl(wrapper, player);
            }
            catch (Exception exception)
            {
                controlFailure = exception;
            }

            Assert.IsNotNull(controlFailure, "先読み予約のnative失敗が制御入口へ返ります。");
            Assert.IsTrue(
                GetExceptionChain(controlFailure).Any(exception => exception is BmsScheduledAudioException),
                "Pause/PlaybackRateのnative失敗はscheduled voiceの主失敗を保ちます。");
            Assert.IsTrue(session.HasCallbackOutputFailure);
            Assert.IsTrue(session.IsCallbackOutputPaused,
                "予約失敗後にcallback outputを再開しません。");
            Assert.AreEqual(1, session.GetPlayerStreams().Count,
                "失敗した予約voiceはrollbackされ、既存voiceだけが終了ownerのcleanupまで残ります。");

            await stopping.Task;
            Assert.IsFalse(start.IsCompleted,
                "PlayStartはcleanup ownerが実際に解放するまで完了しません。");
            Assert.IsTrue(session.IsCallbackOutputPaused);

            releaseStopping.Set();
            Exception? startFailure = null;
            try
            {
                await start;
            }
            catch (Exception exception)
            {
                startFailure = exception;
            }

            Assert.IsNotNull(startFailure, "PlayStartは制御失敗を公開します。");
            Assert.IsFalse(startFailure is TimeoutException, "再生終了ownerがcleanup完了までに戻りませんでした。");
            Assert.IsTrue(
                GetExceptionChain(startFailure).Any(exception => exception is BmsScheduledAudioException),
                "PlayStartは予約時のnative主失敗を保持します。");
            Assert.AreEqual(PlayState.Stopped, player.PlayState);
            Assert.IsNull(player.RealtimeScheduler);
            Assert.AreEqual(session.MixerHandle, BassAudioPlayer.OutputMixerHandle);
            Assert.AreEqual(0, session.GetPlayerStreams().Count,
                "終了ownerがすべてのscheduled native voiceを解放します。");
            Assert.IsTrue(session.HasCallbackOutputFailure,
                "失敗したsessionは故障状態を維持します。");
            Assert.IsTrue(session.IsCallbackOutputPaused,
                "故障sessionの出力はcleanup後も停止状態を維持します。");
        }
        finally
        {
            releaseStopping.Set();
            if (start != null && !start.IsCompleted)
            {
                try
                {
                    await start;
                }
                catch
                {
                }
            }
            wrapper.CloseProcess();
        }
    }

    /// <summary>tickの時計取得後から譜面状態反映までpause・seek・速度変更を完了させず、callbackは進められることと、解放後の状態反映順を確認します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    public async Task RealtimeTickAndControlsAreSerializedThroughChartStateApplication()
    {
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(
            directory.File("audio.wav"),
            BuildFloatWave(48000, BuildConstantSamples(48000 * 4, 0.05f)));
        string chartPath = directory.File("control-race-chart.bms");
        WriteChart(chartPath,
            "#BPM01 240\n"
            + "#WAV01 audio.wav\n"
            + "#00008:01\n"
            + "#00011:0101\n"
            + "#00111:01\n");

        var player = new TickObservedBmsAutoPlayer(new BMSFile(chartPath));
        player.LoadResources();
        BassAudioSession session = player.ResourceSession;
        int originalCallbackOutputHandle = session.CallbackOutputHandle;
        AudioPcmRenderer? originalCallbackRenderer = session.CallbackPcmRenderer;
        AudioOutputProcessor? originalOutputProcessor = session.OutputProcessor;
        var callbackPull = new BlockingPcmNative(ManagedBassAudioPcmNative.Instance);
        session.CallbackPcmRenderer = new AudioPcmRenderer(
            BassAudioPlayer.OutputMixerHandle,
            48000,
            2,
            callbackPull);
        session.OutputProcessor = new AudioOutputProcessor(48000, 1d);
        session.PublishCallbackOutputHandle(BassAudioPlayer.OutputMixerHandle);

        var operationTasks = new List<Task>();
        IntPtr callbackBuffer = IntPtr.Zero;
        PlaybackTickGate? activeTickGate = null;
        Task<int>? callbackTask = null;
        Task? playback = null;
        try
        {
            const int callbackFrames = 64;
            int callbackBytes = callbackFrames * 2 * sizeof(float);
            callbackBuffer = Marshal.AllocHGlobal(callbackBytes);
            for (int offset = 0; offset < callbackBytes; offset += sizeof(int))
            {
                Marshal.WriteInt32(callbackBuffer, offset, unchecked((int)0x7fc00000));
            }

            activeTickGate = player.BlockNextTickBeforeStateApplication();
            Task<PlaybackStateSnapshot> firstState = player.ArmNextStateApplication();
            playback = player.Start();
            TimeSpan firstTickTime = await activeTickGate.Entered;

            callbackTask = ConcurrencyProbe.StartDedicated(() =>
                BassAudioPlayer.ReadPublishedCallbackOutput(session, callbackBuffer, callbackBytes));
            // callbackはtick保持中でもnative pullへ到達します。テストスレッドでの判定なので、その場で投げます。
            ConcurrencyProbe.AssertSignalsWhileHeld(
                callbackPull.PullCompleted,
                callbackTask,
                "tick保持中でもcallbackはnative pullへ到達します。");
            callbackPull.AllowCallbackReturn.Set();
            ConcurrencyProbe.AssertCompletesWhileHeld(callbackTask, "tick保持中でもcallbackは完了します。", playback);

            ControlOperationObservation pauseObservation = player.ArmPauseOperation();
            var pause = Task.Run(player.Pause);
            operationTasks.Add(pause);
            await pauseObservation.Entered;
            await AssertControlOperationBlocked(pauseObservation.Completed);
            activeTickGate.Release();

            PlaybackStateSnapshot initialState = await AwaitStateApplicationOrPlaybackCompletion(firstState, playback);
            long pauseSequence = await pauseObservation.Completed;
            await pause;
            Assert.IsTrue(initialState.Sequence < pauseSequence);
            Assert.AreEqual(firstTickTime, initialState.TickTime);
            Assert.AreEqual(initialState.TickTime, initialState.CurrentTime,
                "再生時刻の読み取りと譜面への反映は同じtick値を使います。");
            Assert.AreEqual(240d, initialState.CurrentBpm);
            Assert.AreEqual(1, initialState.Combo);
            Assert.IsTrue(initialState.NoteDensity > 0d);
            Assert.AreEqual(PlayState.Paused, player.PlayState);

            activeTickGate.Dispose();
            activeTickGate = player.BlockNextTickBeforeStateApplication();
            Task<PlaybackStateSnapshot> seekState = player.ArmNextStateApplication();
            player.Pause();
            TimeSpan seekTickTime = await activeTickGate.Entered;
            ControlOperationObservation seekObservation = player.ArmSeekOperation();
            var seekTime = TimeSpan.FromMilliseconds(1500);
            Task<PlaybackStateSnapshot> seekApplication = player.ArmSeekStateApplication(seekTime);
            Task seek = Task.Run(() => player.CurrentTime = seekTime);
            operationTasks.Add(seek);
            await seekObservation.Entered;
            await AssertControlOperationBlocked(seekObservation.Completed);
            activeTickGate.Release();

            PlaybackStateSnapshot seekTick = await AwaitStateApplicationOrPlaybackCompletion(seekState, playback);
            long seekSequence = await seekObservation.Completed;
            await seek;
            PlaybackStateSnapshot appliedSeek = await AwaitStateApplicationOrPlaybackCompletion(seekApplication, playback);
            Assert.IsTrue(seekTick.Sequence < seekSequence);
            Assert.AreEqual(seekTickTime, seekTick.TickTime);
            Assert.AreEqual(seekTick.TickTime, seekTick.CurrentTime,
                "seek操作との競合中も譜面状態反映は観測済みのtick時刻を使います。");
            Assert.AreEqual(PlayState.Playing, appliedSeek.PlayState);
            Assert.AreEqual(seekTime, appliedSeek.CurrentTime);
            Assert.AreEqual(240d, appliedSeek.CurrentBpm);
            Assert.AreEqual(3, appliedSeek.Combo);
            Assert.IsTrue(seekTick.Combo < appliedSeek.Combo);
            Assert.AreEqual(2d, appliedSeek.NoteDensity,
                "seek先1.5秒の直前1秒には、0.5秒と1秒の二つのノートが含まれます。");
            Assert.IsTrue(seekTick.NoteDensity < appliedSeek.NoteDensity);

            activeTickGate.Dispose();
            player.Pause();
            activeTickGate = player.BlockNextTickBeforeStateApplication();
            Task<PlaybackStateSnapshot> rateState = player.ArmNextStateApplication();
            player.Pause();
            TimeSpan rateTickTime = await activeTickGate.Entered;
            ControlOperationObservation rateObservation = player.ArmPlaybackRateOperation();
            Task rate = Task.Run(() => player.PlaybackRate = 2f);
            operationTasks.Add(rate);
            await rateObservation.Entered;
            await AssertControlOperationBlocked(rateObservation.Completed);
            activeTickGate.Release();

            PlaybackStateSnapshot rateTick = await AwaitStateApplicationOrPlaybackCompletion(rateState, playback);
            long rateSequence = await rateObservation.Completed;
            await rate;
            Assert.IsTrue(rateTick.Sequence < rateSequence);
            Assert.AreEqual(rateTickTime, rateTick.TickTime);
            Assert.AreEqual(rateTick.TickTime, rateTick.CurrentTime,
                "速度変更との競合中も譜面状態反映は観測済みのtick時刻を使います。");
            Assert.AreEqual(2f, player.PlaybackRate);
            Assert.IsTrue(player.CurrentTime >= seekTime,
                "速度変更後もinput mixer時計はseek先以降へ進みます。");
            Assert.AreEqual(240d, player.CurrentBpm);
            Assert.AreEqual(3, player.Combo);

            Assert.IsFalse(session.HasCallbackOutputFailure);
        }
        finally
        {
            activeTickGate?.Release();
            callbackPull.AllowCallbackReturn.Set();
            foreach (Task operation in operationTasks)
            {
                try
                {
                    await operation;
                }
                catch
                {
                }
            }
            if (callbackTask != null)
            {
                try
                {
                    _ = await callbackTask;
                }
                catch
                {
                }
            }
            if (playback != null && player.PlayState != PlayState.Stopped)
            {
                player.Stop();
            }
            player.DisposeAudioSourcesAfterUse();
            session.SetCallbackOutputPaused(true);
            session.PublishCallbackOutputHandle(originalCallbackOutputHandle);
            session.CallbackPcmRenderer = originalCallbackRenderer;
            session.OutputProcessor = originalOutputProcessor;
            if (callbackBuffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(callbackBuffer);
            }
            activeTickGate?.Dispose();
        }
    }

    /// <summary>自然終了の回収中に届いたseekは回収の後で停止位置だけを変え、新しい音声segmentを開始しないことを確認します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    public async Task SeekAfterNaturalCleanupChangesStoppedPositionWithoutStartingNewAudioSegment()
    {
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(directory.File("audio.wav"), BuildFloatWave(48000, BuildSourceSamples()));
        string chartPath = directory.File("natural-end-seek-chart.bms");
        WriteChart(chartPath,
            "#WAV01 audio.wav\n"
            + "#00011:01\n"
            + "#00111:01\n");
        var player = new TickObservedBmsAutoPlayer(new BMSFile(chartPath));
        player.LoadResources();

        PlaybackCleanupGate cleanupGate = player.BlockNextPlaybackCleanup();
        Task<PlaybackStateSnapshot> stateApplication = player.ArmNextCompletedStateApplication();
        Task playback = player.Start();
        try
        {
            await cleanupGate.Entered;
            Assert.IsFalse(playback.IsCompleted, "再生Taskは音声cleanupの完了前に完了してはいけません。");
            PlaybackStateSnapshot finalState = await stateApplication;
            Assert.IsTrue(finalState.TickCompleted);

            ControlOperationObservation seekObservation = player.ArmSeekOperation();
            var stoppedSeek = TimeSpan.FromMilliseconds(250);
            Task seek = Task.Run(() => player.CurrentTime = stoppedSeek);
            try
            {
                await seekObservation.Entered;
                await AssertControlOperationBlocked(seekObservation.Completed);
                Assert.IsFalse(playback.IsCompleted);
            }
            finally
            {
                cleanupGate.Release();
            }

            await playback;
            long seekSequence = await seekObservation.Completed;
            await seek;
            Assert.IsTrue(finalState.Sequence < seekSequence);
            Assert.AreEqual(PlayState.Stopped, player.PlayState);
            Assert.AreEqual(stoppedSeek, player.CurrentTime);
            Assert.IsNull(player.RealtimeScheduler);
        }
        finally
        {
            cleanupGate.Release();
            if (player.PlayState != PlayState.Stopped)
            {
                player.Stop();
            }
            player.DisposeAudioSourcesAfterUse();
            cleanupGate.Dispose();
        }
    }

    /// <summary>最初のtickが未実行でも先行したpause・seek・速度変更を受理し、tick開始時に最新の位置・BPM・comboを反映することを確認します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    public async Task ControlsCompletedBeforeTheFirstTickUseTheNewPausedSeekState()
    {
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(directory.File("audio.wav"), BuildFloatWave(48000, BuildSourceSamples()));
        string chartPath = directory.File("operation-first-chart.bms");
        WriteChart(chartPath,
            "#BPM01 240\n"
            + "#WAV01 audio.wav\n"
            + "#00008:01\n"
            + "#00011:0101\n"
            + "#00111:0001\n");
        var player = new TickObservedBmsAutoPlayer(new BMSFile(chartPath));
        player.LoadResources();
        using var scheduler = new QueuedPlaybackTaskScheduler();

        Task<Task> startDispatch = Task.Factory.StartNew(
            player.Start,
            CancellationToken.None,
            TaskCreationOptions.None,
            scheduler);
        scheduler.ExecuteNext();
        Task playback = await startDispatch;
        try
        {
            Assert.AreEqual(1, scheduler.PendingCount);
            Assert.AreEqual(PlayState.Playing, player.PlayState);

            player.Pause();
            var seekTime = TimeSpan.FromMilliseconds(1500);
            player.CurrentTime = seekTime;
            player.PlaybackRate = 2f;
            Assert.AreEqual(PlayState.Paused, player.PlayState);
            Assert.AreEqual(AudioFrameMath.TimeToFrame(seekTime, 48000), player.RealtimeScheduler!.CurrentSongFrame);
            Assert.IsTrue(player.ResourceSession.WithCallbackOutputPull(paused => paused));

            Task<PlaybackStateSnapshot> firstStateApplication = player.ArmNextStateApplication();
            player.Pause();
            var worker = Task.Run(scheduler.ExecuteNext);
            await worker;
            scheduler.ExecuteAll();
            PlaybackStateSnapshot state = await firstStateApplication;
            await playback;

            Assert.IsTrue(state.TickTime >= seekTime);
            Assert.IsTrue(state.CurrentTime >= seekTime);
            Assert.AreEqual(240d, state.CurrentBpm);
            Assert.AreEqual(3, state.Combo);
            Assert.IsTrue(state.NoteDensity > 0d);
            Assert.AreEqual(PlayState.Stopped, player.PlayState);
            Assert.IsNull(player.RealtimeScheduler);
            Assert.IsFalse(player.ResourceSession.HasCallbackOutputFailure);
        }
        finally
        {
            if (player.PlayState != PlayState.Stopped)
            {
                var cancellationRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using CancellationTokenRegistration registration = player.PlaybackCancellationToken.Register(
                    () => cancellationRequested.TrySetResult());
                var stop = Task.Run(player.Stop);
                await cancellationRequested.Task;
                scheduler.ExecuteAll();
                await stop;
            }
            else
            {
                scheduler.ExecuteAll();
            }
            player.DisposeAudioSourcesAfterUse();
        }
    }

    /// <summary>bmsonの重なるrestart runを各seek位置で復元し、それぞれの音源offsetと有効voice数が一致することで片方の音の欠落を検出します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    [DataRow(60000L, 2, 60000, 12000)]
    [DataRow(72000L, 2, 72000, 24000)]
    [DataRow(144000L, 1, 0, 96000)]
    public void BmsonSeekRestoresEveryOverlappingRestartRunAtItsSourceOffset(long seekFrame, int activeVoices, int oldSourceFrame, int newSourceFrame)
    {
        using var directory = new TemporaryDirectory();
        float[] samples = BuildRampSamples(144000, 1f / 1000000f);
        File.WriteAllBytes(directory.File("audio.wav"), BuildFloatWave(48000, samples));
        string path = directory.File("seek.bmson");
        File.WriteAllText(path, "{\"info\":{\"init_bpm\":120},\"sound_channels\":[{\"name\":\"audio.wav\",\"notes\":[{\"y\":0},{\"y\":240,\"c\":true},{\"y\":480},{\"y\":720,\"c\":true}]}]}");
        using var player = new BMSAutoPlayer(PlaybackChart.Load(path));
        player.LoadResources();
        Assert.AreEqual(TimeSpan.FromSeconds(4), player.MusicDuration);
        using var scheduler = new BmsRealtimeAudioScheduler(player.AudioSchedule, player.AudioResourcesByIndex,
            player.ResourceSession, new BassMixerSourceNativeBoundary(), player.Duration, seekFrame, 1f, 3);
        var renderer = new AudioPcmRenderer(player.ResourceSession.MixerHandle, 48000, 2);
        float[] output = new float[64 * 2];
        Assert.AreEqual(64, renderer.ReadFrames(output, 64).FramesRead);
        float expected = samples[newSourceFrame * 2] + (activeVoices == 2 ? samples[oldSourceFrame * 2] : 0f);
        Assert.AreEqual(expected * BassAudioPlayer.DefaultVolume, output[0], 1e-6f);
        Assert.AreEqual(activeVoices, scheduler.ScheduledMixerDiagnostics.ActiveVoiceCount);
    }

    /// <summary>bmsonの継続音をrunの起点から復元し、出力レートが異なる場合も物理EOFの半開区間でvoiceを終了することを確認します。</summary>
    /// <remarks>
    /// 短い発音は直接合成の対象で、復元は変換済みの波形の該当する出力frameから行うため、音源格子の位置ではなく、
    /// シーク後のPCMがシークなしの出力のシークframe以降と一致すること、論理発音数、終端での予約なしを確認します。
    /// </remarks>
    [TestMethod]
    [DataRow(93L, 1)]
    [DataRow(919L, 0)]
    public void BmsonSeekAfterContinuationUsesTheRunOriginAndHalfOpenPhysicalEof(long seekFrame, int activeVoices)
    {
        Assert.IsTrue(BassAudioPlayer.Free(ownedSession));
        ownedSession = null;
        BassAudioRuntime.Shutdown();
        BassAudioPlayer.Frequency = SampleRate.SAMPLE_RATE_44100Hz;
        BassAudioWriter.InitializeOwnedSession(out ownedSession);
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(directory.File("audio.wav"), BuildFloatWave(48000, BuildRampSamples(1000, 1f / 10000f)));
        string path = directory.File("fractional-seek.bmson");
        File.WriteAllText(path, "{\"info\":{\"init_bpm\":120},\"sound_channels\":[{\"name\":\"audio.wav\",\"notes\":[{\"y\":0},{\"y\":1,\"c\":true},{\"y\":2,\"c\":true}]}]}");
        using var player = new BMSAutoPlayer(PlaybackChart.Load(path));
        player.LoadResources();
        Assert.AreEqual(919L, player.AudioSchedule.Events.Single().EndFrame);
        const int frames = 920;
        float[] unseeked = RenderSegment(player, new RecordingScheduledNativeBoundary(), 0, frames, 44100, out _);
        var native = new RecordingScheduledNativeBoundary();
        float[] seeked = RenderSegment(player, native, seekFrame, frames - (int)seekFrame, 44100, out int active,
            songFrame => songFrame < 919 ? 1 : 0);
        Assert.AreEqual(activeVoices, active);
        Assert.AreEqual(0f, unseeked[919 * 2], "物理EOFの半開区間の終端frameは無音です。");
        Assert.AreNotEqual(0f, unseeked[918 * 2], "最終frameまで非零のPCMを残します。");
        if (activeVoices == 0)
        {
            Assert.AreEqual(0, native.SnapshotReservations().Length, "終端では予約しません。");
        }
        for (int frame = 0; frame < seeked.Length / 2; frame++)
        {
            for (int channel = 0; channel < 2; channel++)
            {
                Assert.AreEqual(unseeked[(seekFrame + frame) * 2 + channel], seeked[frame * 2 + channel], 1e-6f,
                    $"seek {seekFrame} frame {frame} channel {channel}");
            }
        }
    }

    /// <summary>bmsonで二つのrestart runが重なる位置へseekし、各起点に基づくnative位置と両音源のPCM加算を確認します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    public void BmsonSeekRestoresBothRestartRunsFromTheirOwnOrigins()
    {
        using var directory = new TemporaryDirectory();
        float[] samples = BuildRampSamples(48000, 1f / 1000000f);
        File.WriteAllBytes(directory.File("audio.wav"), BuildFloatWave(48000, samples));
        string path = directory.File("restart-seek.bmson");
        File.WriteAllText(path, "{\"info\":{\"init_bpm\":120},\"sound_channels\":[{\"name\":\"audio.wav\",\"notes\":[{\"y\":0},{\"y\":60,\"c\":true},{\"y\":120},{\"y\":180,\"c\":true}]}]}");
        using var player = new BMSAutoPlayer(PlaybackChart.Load(path));
        player.LoadResources();
        var native = new RecordingScheduledNativeBoundary();
        using var scheduler = new BmsRealtimeAudioScheduler(player.AudioSchedule, player.AudioResourcesByIndex,
            player.ResourceSession, native, player.Duration, 24000, 1f, 3);
        CollectionAssert.AreEqual(new long[] { 24000 * 2 * sizeof(float), 12000 * 2 * sizeof(float) }, native.SnapshotSourcePositions());
        var renderer = new AudioPcmRenderer(player.ResourceSession.MixerHandle, 48000, 2);
        float[] output = new float[64 * 2];
        Assert.AreEqual(64, renderer.ReadFrames(output, 64).FramesRead);
        Assert.AreEqual(2, scheduler.ScheduledMixerDiagnostics.ActiveVoiceCount);
        for (int frame = 0; frame < 64; frame++)
        {
            Assert.AreEqual((samples[(24000 + frame) * 2] + samples[(12000 + frame) * 2]) * BassAudioPlayer.DefaultVolume,
                output[frame * 2], 1e-6f);
        }
    }

    /// <summary>seek位置を含む半開区間の音源だけをsource側のフレームへ変換して復元し、終了済み音源や未来の開始音を混ぜないことを確認します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    public void SeekSegment_RestoresOnlyHalfOpenActiveVoicesAtTheirSourceGrid()
    {
        using var directory = new TemporaryDirectory();
        float[] longSource = BuildRampSamples(28665, scale: 1f / 100000f);
        float[] endedAtSeekSource = BuildConstantSamples(8820, 0.125f);
        float[] startsAtSeekSource = BuildConstantSamples(48, 0.0625f);
        File.WriteAllBytes(directory.File("long.wav"), BuildFloatWave(44100, longSource));
        File.WriteAllBytes(directory.File("ended.wav"), BuildFloatWave(44100, endedAtSeekSource));
        File.WriteAllBytes(directory.File("starts.wav"), BuildFloatWave(44100, startsAtSeekSource));
        string chartPath = directory.File("seek-chart.bms");
        WriteChart(chartPath,
            "#WAV01 long.wav\n"
            + "#WAV02 ended.wav\n"
            + "#WAV03 starts.wav\n"
            + "#00001:01000001000000000000\n"
            + "#00011:02030000000000000000\n");

        var player = new BMSAutoPlayer(new BMSFile(chartPath));
        player.LoadResources();
        BassAudioSession session = player.ResourceSession;
        BmsAudioFrameSchedule schedule = player.AudioSchedule;
        BmsAudioFrameEvent startsAtSeek = schedule.Events.Single(item => item.WavIndex == 3);
        const long seekSongFrame = 9600;
        Assert.AreEqual(seekSongFrame, startsAtSeek.StartFrame);
        const long expectedSourceFrame = 8820;
        Assert.AreEqual(expectedSourceFrame, AudioFrameMath.SourceFrameFromMixerFrames(seekSongFrame, 44100, 48000));
        long mixerFrameAtSeek = GetMixerFrame(session, channelCount: 2);

        using (var scheduler = new BmsRealtimeAudioScheduler(
                   schedule,
                   player.AudioResourcesByIndex,
                   session,
                   new BassMixerSourceNativeBoundary(),
                   player.Duration,
                   seekSongFrame,
                   playbackRate: 1f,
                   generation: 3,
                   directVoices: player.DirectVoices))
        {
            var renderer = new AudioPcmRenderer(session.MixerHandle, 48000, 2);
            Assert.AreEqual(mixerFrameAtSeek, scheduler.OriginMixerFrame + seekSongFrame,
                "seek先のsong frameは、停止中の現在input mixer位置へ対応します。");
            float[] atSeek = new float[200 * 2];
            AudioPcmReadResult firstPull = renderer.ReadFrames(atSeek.AsSpan(0, 100 * 2), 100);
            Assert.AreEqual(100, firstPull.FramesRead);
            Assert.AreEqual((float)(longSource[expectedSourceFrame * 2] + startsAtSeekSource[0]), atSeek[0], 1e-6f);
            Assert.AreEqual((float)(longSource[expectedSourceFrame * 2 + 1] + startsAtSeekSource[1]), atSeek[1], 1e-6f);

            scheduler.TickWithoutNullOutputAdvance();
            AudioPcmReadResult secondPull = renderer.ReadFrames(atSeek.AsSpan(100 * 2, 100 * 2), 100);
            Assert.AreEqual(100, secondPull.FramesRead);
            double secondSourcePosition = expectedSourceFrame + (100d * 44100d / 48000d);
            int secondSourceFrame = checked((int)Math.Floor(secondSourcePosition));
            double secondSourceFraction = secondSourcePosition - secondSourceFrame;
            for (int channel = 0; channel < 2; channel++)
            {
                double expected = longSource[secondSourceFrame * 2 + channel] * (1d - secondSourceFraction)
                    + longSource[(secondSourceFrame + 1) * 2 + channel] * secondSourceFraction;
                Assert.AreEqual((float)expected, atSeek[100 * 2 + channel], 1e-6f);
            }
        }

        player.DisposeAudioSourcesAfterUse();
    }

    /// <summary>特殊STOPの四つの予約と、1.05秒へのシークで復元する長音の実PCMを方式ごとに照合します。</summary>
    /// <remarks>実プレイヤーの一時停止中に入力mixerを取得し、1.025秒と0.975秒の発火差を波形の目印で区別します。</remarks>
    [TestMethod]
    [DataRow(false, 46800L, 48000L, 49200L, 0.375f)]
    [DataRow(true, 44400L, 45600L, 46800L, -0.375f)]
    public async Task Lr2SpecialStopReservationsAndSeekUseSelectedClock(bool lr2, long bFrame, long cFrame,
        long dFrame, float seekSample)
    {
        using var directory = new TemporaryDirectory();
        string path = directory.File("special-stop.bms");
        Lr2SpecialStopAudioFixture.Write(path);
        PlaybackChart chart = lr2 ? PlaybackChart.Load(path, BmsPlaybackTimingMode.Lr2) : PlaybackChart.Load(path);
        using var player = new BMSAutoPlayer(chart);
        player.LoadResources();
        Assert.AreEqual(0, player.OmittedAudioSources.Count);
        CollectionAssert.AreEquivalent(new[] { ("a.wav", 45600L), ("b.wav", bFrame), ("c.wav", cFrame), ("d.wav", dFrame) },
            player.AudioSchedule.Events.Select(item => (chart.ResourceNames[item.WavIndex], item.StartFrame)).ToArray());

        Task playback = player.Start();
        try
        {
            player.Pause();
            Assert.AreEqual(PlayState.Paused, player.PlayState);
            player.CurrentTime = TimeSpan.FromSeconds(1.05);
            Assert.AreEqual(PlayState.Paused, player.PlayState);
            var renderer = new AudioPcmRenderer(player.ResourceSession.MixerHandle, 48000, 2);
            float[] pcm = new float[4];
            Assert.AreEqual(2, renderer.ReadFrames(pcm, 2).FramesRead);
            CollectionAssert.AreEqual(new[] { seekSample, seekSample, 0.25f, 0.25f }, pcm);
        }
        finally
        {
            try { player.Stop(); }
            finally
            {
                try { await playback; }
                catch (OperationCanceledException) { }
            }
        }
    }

    /// <summary>負BPMの手前から入力mixerを進め、再生済み長音の継続と後続BGM・キー音の抑止をPCMで確認します。</summary>
    [TestMethod]
    public async Task Lr2ReverseKeepsAnAlreadyPlayingSource()
    {
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(directory.File("first.wav"), BuildFloatWave(48000, BuildConstantSamples(48000 * 2, 0.125f)));
        File.WriteAllBytes(directory.File("later.wav"), BuildFloatWave(48000, BuildConstantSamples(4800, 0.25f)));
        string path = directory.File("reverse.bms");
        WriteChart(path, "#BPM01 -120\n#WAV01 first.wav\n#WAV02 later.wav\n"
            + "#00001:01000002\n#00008:00010000\n#00011:00000200\n");
        using var player = new BMSAutoPlayer(PlaybackChart.Load(path, BmsPlaybackTimingMode.Lr2));
        player.LoadResources();
        Task playback = player.Start();
        try
        {
            player.Pause();
            Assert.AreEqual(PlayState.Paused, player.PlayState);
            player.CurrentTime = TimeSpan.FromMilliseconds(490);
            BmsRealtimeAudioScheduler scheduler = player.RealtimeScheduler
                ?? throw new AssertFailedException("再生開始時に予約が作られませんでした。");
            var renderer = new AudioPcmRenderer(player.ResourceSession.MixerHandle, 48000, 2);
            float[] pcm = new float[480 * 2];
            float[] expected = new float[pcm.Length];
            for (int frame = 0; frame < 480; frame++)
            {
                expected[frame * 2] = 0.125f;
                expected[frame * 2 + 1] = -0.125f;
            }
            // 490msから1600msまで進め、500msの反転と後続の発火候補（1秒、1.5秒）をまたぎます。
            for (int block = 0; block < 111; block++)
            {
                scheduler.TickWithoutNullOutputAdvance();
                Assert.AreEqual(480, renderer.ReadFrames(pcm, 480).FramesRead);
                CollectionAssert.AreEqual(expected, pcm, $"block {block} のPCM");
            }
        }
        finally
        {
            try { player.Stop(); }
            finally
            {
                try { await playback; }
                catch (OperationCanceledException) { }
            }
        }
    }

    /// <summary>一時停止中のrestartが現在のmixer時計を新しい起点にし、譜面先頭の音を人工的な無音なしで出力することを確認します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    public async Task InternalPlayerRestart_RebasesAtCurrentMixerFrameWithoutArtificialSilence()
    {
        using var directory = new TemporaryDirectory();
        float[] sourceSamples = BuildTimingPatternSamples(48000 * 2);
        File.WriteAllBytes(directory.File("audio.wav"), BuildFloatWave(48000, sourceSamples));
        string chartPath = directory.File("restart-chart.bms");
        WriteChart(chartPath, "#WAV01 audio.wav\n#00011:01\n");

        TickObservedBmsAutoPlayer? activePlayer = null;
        var wrapper = new InternalBMSAutoPlayerSoundOnly(
            new RealtimeTestPlayerSettingsGateway(),
            new RealtimeTestPlaybackRuntime(),
            autoPlayerFactory: path => activePlayer = new TickObservedBmsAutoPlayer(new BMSFile(path)));
        Task? start = null;

        try
        {
            PlaybackStartOperation operation = wrapper.BeginStart(chartPath, null, allowPreload: true);
            start = operation.Completion;
            await operation.Ready;
            TickObservedBmsAutoPlayer player = activePlayer
                ?? throw new AssertFailedException("UI playback did not create its BMS player.");
            Task<PlaybackStateSnapshot> firstState = player.ArmNextStateApplication();
            _ = await AwaitTickOrPlaybackCompletion(firstState, start);
            wrapper.PausePlayingBMSfileToggle();

            BassAudioSession session = player.ResourceSession;
            Assert.AreEqual(PlayState.Paused, player.PlayState);
            Assert.IsTrue(session.IsCallbackOutputPaused);
            wrapper.CurrentTime = TimeSpan.FromMilliseconds(250);
            Assert.AreEqual(
                12000L,
                player.RealtimeScheduler!.CurrentSongFrame);

            wrapper.RestartPlayingBMSfile();

            Assert.AreEqual(PlayState.Paused, player.PlayState);
            Assert.IsTrue(session.IsCallbackOutputPaused);
            Assert.AreEqual(0L, player.RealtimeScheduler!.CurrentSongFrame);
            long currentMixerFrame = GetMixerFrame(session, channelCount: 2);
            Assert.AreEqual(currentMixerFrame, player.RealtimeScheduler.OriginMixerFrame,
                "Restart入口は停止中のinput mixer位置をsong frame 0へ対応させます。");

            var renderer = new AudioPcmRenderer(session.MixerHandle, 48000, 2);
            float[] firstFrames = new float[64 * 2];
            AudioPcmReadResult result = renderer.ReadFrames(firstFrames, 64);
            Assert.AreEqual(64, result.FramesRead);
            Assert.IsFalse(result.ReachedEnd);
            for (int frame = 0; frame < result.FramesRead; frame++)
            {
                Assert.AreEqual(sourceSamples[frame * 2], firstFrames[frame * 2], 1e-7f,
                    $"Restart input PCM has artificial silence at frame {frame}, left channel.");
                Assert.AreEqual(sourceSamples[frame * 2 + 1], firstFrames[frame * 2 + 1], 1e-7f,
                    $"Restart input PCM has artificial silence at frame {frame}, right channel.");
            }
        }
        finally
        {
            wrapper.CloseProcess();
            if (start != null)
            {
                try
                {
                    await start;
                }
                catch (OperationCanceledException)
                {
                }
            }
        }
    }

    /// <summary>callbackが進行中に二つ目のvoice予約commitが失敗しても、その出力を無音へ置換し全準備voiceを回収して対象イベントの失敗を保持することを確認します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    public async Task ReservationCommitFailureHidesAnInFlightCallbackAndReleasesPreparedVoices()
    {
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(directory.File("first.wav"), BuildFloatWave(48000, BuildConstantSamples(48000, 0.125f)));
        File.WriteAllBytes(directory.File("second.wav"), BuildFloatWave(48000, BuildConstantSamples(48000, 0.25f)));
        string chartPath = directory.File("atomic-chart.bms");
        WriteChart(chartPath,
            "#WAV01 first.wav\n"
            + "#WAV02 second.wav\n"
            + "#00002:0.001\n"
            + "#00011:0100\n"
            + "#00012:0002\n");
        var player = new BMSAutoPlayer(new BMSFile(chartPath));
        player.LoadResources();
        BassAudioSession session = player.ResourceSession;
        BmsAudioFrameEvent secondEvent = player.AudioSchedule.Events.Single(item => item.WavIndex == 2);
        Assert.IsTrue(secondEvent.StartFrame > player.AudioSchedule.Events.Single(item => item.WavIndex == 1).StartFrame);
        var nativePull = new BlockingPcmNative(ManagedBassAudioPcmNative.Instance);
        session.PublishCallbackOutputHandle(session.MixerHandle);
        session.CallbackPcmRenderer = new AudioPcmRenderer(session.MixerHandle, 48000, 2, nativePull);
        session.OutputProcessor = new AudioOutputProcessor(48000, 1d);
        session.SetCallbackOutputPaused(false);
        var boundary = new FaultInjectingScheduledNativeBoundary(failResumeAt: 2, failNextUnlock: false);
        const int callbackFrames = 256;
        int callbackBytes = callbackFrames * 2 * sizeof(float);
        IntPtr callbackBuffer = Marshal.AllocHGlobal(callbackBytes);
        Task<int>? callback = null;

        try
        {
            for (int offset = 0; offset < callbackBytes; offset += sizeof(int))
            {
                Marshal.WriteInt32(callbackBuffer, offset, unchecked((int)0x7fc00000));
            }
            callback = Task.Run(() =>
                BassAudioPlayer.ReadPublishedCallbackOutput(session, callbackBuffer, callbackBytes));
            nativePull.PullCompleted.Wait();

            BmsScheduledAudioException failure = Assert.ThrowsExactly<BmsScheduledAudioException>(() =>
                new BmsRealtimeAudioScheduler(
                    player.AudioSchedule,
                    player.AudioResourcesByIndex,
                    session,
                    boundary,
                    player.Duration,
                    segmentStartSongFrame: 0,
                    playbackRate: 1f,
                    generation: 9));
            Assert.AreEqual(2, failure.Event.WavIndex,
                "The second resume failure must identify the voice whose flags failed.");
            Assert.AreEqual(
                failure.OriginMixerFrame + secondEvent.StartFrame,
                failure.ExpectedMixerFrame,
                "Failure diagnostics must use the failing event's absolute mixer frame.");

            nativePull.AllowCallbackReturn.Set();
            Assert.AreEqual(callbackBytes, await callback);
            float[] callbackPcm = new float[callbackFrames * 2];
            Marshal.Copy(callbackBuffer, callbackPcm, 0, callbackPcm.Length);
            CollectionAssert.AreEqual(new float[callbackPcm.Length], callbackPcm);
            Assert.IsTrue(session.HasCallbackOutputFailure);
            Assert.AreEqual(0, session.AdditionalStreamHandles.Count);
            Assert.ThrowsExactly<AudioCallbackOutputFailureException>(session.ThrowPendingOutputFailure);
        }
        finally
        {
            nativePull.AllowCallbackReturn.Set();
            try
            {
                if (callback != null)
                {
                    await callback;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(callbackBuffer);
                player.DisposeAudioSourcesAfterUse();
            }
        }
    }

    /// <summary>最初のvoiceのresume失敗では最初のイベントを診断に保持し、未実行分も含め準備voiceを回収することを確認します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    public void ReservationCommitFailureAtFirstResumeReportsTheFirstEvent()
    {
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(directory.File("first.wav"), BuildFloatWave(48000, BuildConstantSamples(48000, 0.125f)));
        File.WriteAllBytes(directory.File("second.wav"), BuildFloatWave(48000, BuildConstantSamples(48000, 0.25f)));
        string chartPath = directory.File("first-resume-failure.bms");
        WriteChart(chartPath,
            "#WAV01 first.wav\n"
            + "#WAV02 second.wav\n"
            + "#00002:0.001\n"
            + "#00011:0100\n"
            + "#00012:0002\n");
        var player = new BMSAutoPlayer(new BMSFile(chartPath));
        player.LoadResources();
        BmsAudioFrameEvent firstEvent = player.AudioSchedule.Events.Single(item => item.WavIndex == 1);
        var boundary = new FaultInjectingScheduledNativeBoundary(failResumeAt: 1, failNextUnlock: false);

        try
        {
            BmsScheduledAudioException failure = Assert.ThrowsExactly<BmsScheduledAudioException>(() =>
                new BmsRealtimeAudioScheduler(
                    player.AudioSchedule,
                    player.AudioResourcesByIndex,
                    player.ResourceSession,
                    boundary,
                    player.Duration,
                    segmentStartSongFrame: 0,
                    playbackRate: 1f,
                    generation: 10));
            Assert.AreEqual(1, failure.Event.WavIndex,
                "The first resume failure must not be attributed to the next prepared event.");
            Assert.AreEqual(
                failure.OriginMixerFrame + firstEvent.StartFrame,
                failure.ExpectedMixerFrame);
            Assert.IsTrue(player.ResourceSession.HasCallbackOutputFailure);
            Assert.AreEqual(0, player.ResourceSession.GetPlayerStreams().Count,
                "The failed commit releases both the failed and unattempted prepared voice.");
        }
        finally
        {
            player.DisposeAudioSourcesAfterUse();
        }
    }

    /// <summary>stopとdisposeの双方でvoice回収が失敗した場合、所有者と無音状態を保持して元の失敗を返し、同sessionへの再開始を拒否することを確認します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task StopOrDisposeRetainsVoiceOwnerAndKeepsOutputPausedWhenVoiceCleanupFails(bool dispose)
    {
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(
            directory.File("long.wav"),
            BuildFloatWave(48000, BuildConstantSamples(48000 * 8, 0.25f)));
        string chartPath = directory.File("cleanup-failure.bms");
        WriteChart(chartPath, "#WAV01 long.wav\n#00011:01\n");
        var native = new FaultInjectingScheduledNativeBoundary(
            failResumeAt: 0,
            failNextUnlock: false,
            failRemoveChannel: true,
            failStreamFree: true);
        var player = new BMSAutoPlayer(new BMSFile(chartPath), native);
        player.LoadResources();
        BassAudioSession session = player.ResourceSession;
        int baselinePlayerStreams = session.GetPlayerStreams().Count;

        Task playback = player.Start();
        Task? stop = null;
        try
        {
            BmsRealtimeAudioScheduler scheduler = player.RealtimeScheduler
                ?? throw new AssertFailedException("The active playback did not create its realtime scheduler.");
            Assert.IsTrue(session.GetPlayerStreams().Count > baselinePlayerStreams,
                "The active playback must own a scheduled voice before stopping or disposing begins.");

            stop = Task.Run(dispose ? (Action)player.Dispose : player.Stop);
            AggregateException stopFailure = await Assert.ThrowsExactlyAsync<AggregateException>(() => stop);
            AggregateException playbackFailure = await Assert.ThrowsExactlyAsync<AggregateException>(() => playback);
            Assert.AreSame(playbackFailure, stopFailure,
                "Stopping or disposing must return the original playback cleanup failure.");

            Assert.IsTrue(stopFailure.Flatten().InnerExceptions.Any(exception =>
                exception is BassAudioPlaybackException),
                "Stopping or disposing must retain the scheduled voice removal failure.");
            Assert.IsTrue(stopFailure.Flatten().InnerExceptions.Any(exception =>
                exception is OperationCanceledException),
                "Stopping or disposing must preserve the cancellation that initiated cleanup.");
            Assert.IsTrue(playbackFailure.Flatten().InnerExceptions.Any(exception =>
                exception is BassAudioPlaybackException),
                "The Start task must retain the scheduled voice cleanup failure too.");
            Assert.IsTrue(native.RemoveChannelCalls > 0,
                "Voice cleanup must still attempt native channel detachment.");
            Assert.IsTrue(native.StreamFreeCalls > 0,
                "Scheduled voice disposal must attempt native release even after mixer detachment fails.");
            Assert.IsTrue(session.HasCallbackOutputFailure,
                "Cleanup failure must fault the session before callback output can resume.");
            Assert.IsTrue(session.IsCallbackOutputPaused,
                "Stopping or disposing must leave callback output paused after cleanup failure.");
            Assert.AreSame(scheduler, player.RealtimeScheduler,
                "The BMS player must retain its failed scheduler owner.");
            Assert.AreSame(session, player.ResourceSession,
                "The failed audio session must remain attached to its BMS player.");
            Assert.IsTrue(session.GetPlayerStreams().Count > baselinePlayerStreams,
                "A source whose native cleanup is unconfirmed must remain session-owned.");

            session.PublishCallbackOutputHandle(session.MixerHandle);
            session.CallbackPcmRenderer = new AudioPcmRenderer(session.MixerHandle, 48000, 2);
            session.OutputProcessor = new AudioOutputProcessor(48000, 1d);
            const int callbackFrames = 64;
            int callbackBytes = callbackFrames * 2 * sizeof(float);
            IntPtr callbackBuffer = Marshal.AllocHGlobal(callbackBytes);
            try
            {
                for (int offset = 0; offset < callbackBytes; offset += sizeof(int))
                {
                    Marshal.WriteInt32(callbackBuffer, offset, unchecked((int)0x7fc00000));
                }

                Assert.AreEqual(callbackBytes,
                    BassAudioPlayer.ReadPublishedCallbackOutput(session, callbackBuffer, callbackBytes));
                float[] callbackPcm = new float[callbackFrames * 2];
                Marshal.Copy(callbackBuffer, callbackPcm, 0, callbackPcm.Length);
                CollectionAssert.AreEqual(new float[callbackPcm.Length], callbackPcm,
                    "A faulted, paused callback must overwrite its full output block with silence.");
            }
            finally
            {
                Marshal.FreeHGlobal(callbackBuffer);
            }

            using var nextPlayer = new BMSAutoPlayer(new BMSFile(chartPath));
            nextPlayer.LoadResources();
            await Assert.ThrowsExactlyAsync<AudioCallbackOutputFailureException>(() => nextPlayer.Start(),
                "A new BMS player must reject the session while old native cleanup is unconfirmed.");
        }
        finally
        {
            // Assertion failures must not leave the accepted playback task running.
            stop ??= Task.Run(player.Stop);
            try { await Task.WhenAll(stop, playback); }
            catch (Exception exception) when (exception is AggregateException or OperationCanceledException) { }
            // The fixture owns final native session release; the failed player retains its sources.
        }
    }

    /// <summary>最後の有効voiceの位置準備に失敗しても元のnative原因を保持し、先に作成したものを含め全playerを回収することを確認します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    public void PreparationFailureOnLastActiveVoiceKeepsPrimaryFailureAndReleasesEveryCreatedPlayer()
    {
        using var directory = new TemporaryDirectory();
        string chartPath = directory.File("prepare-failure.bms");
        WriteChart(chartPath,
            "#WAV01 first.wav\n"
            + "#WAV02 second.wav\n"
            + "#00011:01\n"
            + "#00012:02\n");
        var bms = new BMSFile(chartPath);
        var schedule = BmsAudioFrameSchedule.Create(bms, 48000);
        var layout = new AudioChannelLayout([AudioSpeakerPosition.FrontLeft, AudioSpeakerPosition.FrontRight]);
        var first = new BmsAudioResource(
            "first.wav",
            new DecodedAudio(48000, layout, BuildConstantSamples(48000, 0.125f)),
            1f);
        var second = new BmsAudioResource(
            "second.wav",
            new DecodedAudio(48000, layout, BuildConstantSamples(48000, 0.25f)),
            1f);
        BmsAudioResource?[] resources = [null, first, second];
        int baselineOwnedHandles = ownedSession!.AdditionalStreamHandles.Count;
        var native = new FaultInjectingScheduledNativeBoundary(
            failResumeAt: 0,
            failNextUnlock: false,
            failSetPositionAt: 2);

        BmsScheduledAudioException failure = Assert.ThrowsExactly<BmsScheduledAudioException>(() =>
            new BmsRealtimeAudioScheduler(
                schedule,
                resources,
                ownedSession,
                native,
                TimeSpan.FromSeconds(2),
                segmentStartSongFrame: 100,
                playbackRate: 1f,
                generation: 31));

        Assert.AreEqual("prepare source voice", failure.Stage);
        Assert.AreEqual(2, failure.Event.WavIndex);
        Assert.IsTrue(
            failure.InnerException is BassAudioPlaybackException
            || (failure.InnerException is AggregateException aggregate
                && aggregate.Flatten().InnerExceptions.Any(exception => exception is BassAudioPlaybackException)));
        Assert.AreEqual(baselineOwnedHandles, ownedSession.AdditionalStreamHandles.Count);
    }

    /// <summary>予約期限を過ぎた失敗は観測済みの譜面フレームを診断に用い、診断目的のmixer時計再取得や音源の即時解放を行わないことを確認します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    public void MissedDeadlineFailureUsesObservedSongFrameWithoutReadingMixerAgain()
    {
        using var directory = new TemporaryDirectory();
        string chartPath = directory.File("missed-deadline.bms");
        WriteChart(chartPath, "#WAV01 missing.wav\n#00011:01\n");
        var schedule = BmsAudioFrameSchedule.Create(new BMSFile(chartPath), 48000);
        var layout = new AudioChannelLayout([AudioSpeakerPosition.FrontLeft, AudioSpeakerPosition.FrontRight]);
        BmsAudioResource?[] resources =
        [
            null,
            new BmsAudioResource(
                "missing.wav",
                new DecodedAudio(48000, layout, BuildConstantSamples(48000, 0.125f)),
                1f)
        ];
        var native = new FaultInjectingScheduledNativeBoundary(
            failResumeAt: 0,
            failNextUnlock: false,
            failGetPositionAt: 2);

        using var mixer = new BmsScheduledAudioMixer(
            schedule,
            resources,
            ownedSession!,
            native,
            originMixerFrame: 500);
        BmsScheduledAudioException failure = Assert.ThrowsExactly<BmsScheduledAudioException>(() =>
            mixer.ReserveBeforeFrame(exclusiveSongFrame: 1, currentSongFrame: 1));

        Assert.AreEqual("missed look-ahead deadline", failure.Stage);
        Assert.AreEqual(500L, failure.ExpectedMixerFrame);
        Assert.AreEqual(501L, failure.CurrentMixerFrame);
        Assert.AreEqual(1, native.GetPositionCalls,
            "The failure diagnostic must use the already observed song frame, without another native read.");
        Assert.IsTrue(ownedSession!.HasCallbackOutputFailure,
            "The missed reservation deadline must still fault callback output.");
        Assert.AreEqual(0, native.StreamFreeCalls,
            "A voice that missed its deadline must not be created or released as an immediate fallback.");
    }

    /// <summary>commit前のnative時計取得が失敗した場合、元の原因を保持して全準備音源を回収し、診断のために失敗した時計を再取得しないことを確認します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    public void CommitPositionFailureKeepsNativeCauseAndDoesNotReadPositionAgainForDiagnostics()
    {
        using var directory = new TemporaryDirectory();
        string chartPath = directory.File("position-failure.bms");
        WriteChart(chartPath,
            "#WAV01 first.wav\n"
            + "#WAV02 second.wav\n"
            + "#00011:01\n"
            + "#00012:02\n");
        var schedule = BmsAudioFrameSchedule.Create(new BMSFile(chartPath), 48000);
        var layout = new AudioChannelLayout([AudioSpeakerPosition.FrontLeft, AudioSpeakerPosition.FrontRight]);
        BmsAudioResource?[] resources =
        [
            null,
            new BmsAudioResource(
                "first.wav",
                new DecodedAudio(48000, layout, BuildConstantSamples(48000, 0.125f)),
                1f),
            new BmsAudioResource(
                "second.wav",
                new DecodedAudio(48000, layout, BuildConstantSamples(48000, 0.25f)),
                1f)
        ];
        int baselineOwnedHandles = ownedSession!.AdditionalStreamHandles.Count;
        var native = new FaultInjectingScheduledNativeBoundary(
            failResumeAt: 0,
            failNextUnlock: false,
            failGetPositionAt: 2,
            failNextGetPositionAt: 3);

        using var mixer = new BmsScheduledAudioMixer(
            schedule,
            resources,
            ownedSession,
            native,
            originMixerFrame: 500,
            generation: 41);
        BmsScheduledAudioException failure = Assert.ThrowsExactly<BmsScheduledAudioException>(() =>
            mixer.ReserveSegmentBeforeFrame(segmentStartSongFrame: 100, exclusiveSongFrame: 200));
        mixer.Dispose();

        Assert.AreEqual("atomic mixer commit", failure.Stage);
        Assert.AreEqual(100L, failure.SegmentStartSongFrame);
        Assert.AreEqual(600L, failure.SegmentStartMixerFrame);
        Assert.AreEqual(500L, failure.OriginMixerFrame);
        Assert.IsNull(failure.CurrentMixerFrame,
            "A failed position observation must remain explicitly unknown in diagnostics.");
        Assert.IsTrue(failure.InnerException is BassAudioPlaybackException playbackFailure
            && playbackFailure.NativeErrorCode == Errors.Device,
            "The error captured immediately after the failed native position query must remain primary.");
        Assert.AreEqual(2, native.GetPositionCalls,
            "Only initialization and the failed commit observation should read the mixer position.");
        Assert.AreEqual(2, native.StreamFreeCalls,
            "Both prepared voices must be released after the failed position query.");
        Assert.AreEqual(baselineOwnedHandles, ownedSession.AdditionalStreamHandles.Count);
    }

    /// <summary>commit失敗後のrollbackも失敗した場合、commitとrollbackの両原因を保持し、全準備音源の解放を試みることを確認します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    public void RollbackFailureIsAddedAfterPrimaryCommitFailureAndAllPreparedSourcesAreReleased()
    {
        using var directory = new TemporaryDirectory();
        string chartPath = directory.File("rollback-failure.bms");
        WriteChart(chartPath,
            "#WAV01 first.wav\n"
            + "#WAV02 second.wav\n"
            + "#00011:01\n"
            + "#00012:02\n");
        var schedule = BmsAudioFrameSchedule.Create(new BMSFile(chartPath), 48000);
        var layout = new AudioChannelLayout([AudioSpeakerPosition.FrontLeft, AudioSpeakerPosition.FrontRight]);
        BmsAudioResource?[] resources =
        [
            null,
            new BmsAudioResource(
                "first.wav",
                new DecodedAudio(48000, layout, BuildConstantSamples(48000, 0.125f)),
                1f),
            new BmsAudioResource(
                "second.wav",
                new DecodedAudio(48000, layout, BuildConstantSamples(48000, 0.25f)),
                1f)
        ];
        int baselineOwnedHandles = ownedSession!.AdditionalStreamHandles.Count;
        var native = new FaultInjectingScheduledNativeBoundary(
            failResumeAt: 1,
            failNextUnlock: false,
            failRemoveChannelAt: 1);

        using var mixer = new BmsScheduledAudioMixer(
            schedule,
            resources,
            ownedSession,
            native,
            originMixerFrame: 500,
            generation: 42);
        BmsScheduledAudioException failure = Assert.ThrowsExactly<BmsScheduledAudioException>(() =>
            mixer.ReserveSegmentBeforeFrame(segmentStartSongFrame: 100, exclusiveSongFrame: 200));
        mixer.Dispose();

        Assert.AreEqual("atomic mixer commit", failure.Stage);
        AggregateException aggregate = failure.InnerException as AggregateException
            ?? throw new AssertFailedException("The primary and rollback failures were not aggregated.");
        IReadOnlyList<Exception> causes = aggregate
            .Flatten()
            .InnerExceptions;
        string causeDetails = string.Join(
            " | ",
            causes.Select(exception => exception.GetType().Name + ": " + exception.Message));
        Assert.IsTrue(causes.Any(exception => exception is BassAudioPlaybackException playbackFailure
            && playbackFailure.NativeErrorCode == Errors.Device
            && playbackFailure.Message.Contains("resume", StringComparison.OrdinalIgnoreCase)),
            "The original resume failure must remain in the aggregate.");
        Assert.IsTrue(causes.Any(exception => exception is BassAudioPlaybackException playbackFailure
            && playbackFailure.NativeErrorCode == Errors.Device
            && playbackFailure.Message.Contains("remov", StringComparison.OrdinalIgnoreCase)),
            "The rollback failure must be retained as a secondary cause. " + causeDetails);
        Assert.IsTrue(native.RemoveChannelCalls >= 2,
            "Cleanup must retry detaching the retained voice after the injected rollback failure.");
        Assert.AreEqual(2, native.StreamFreeCalls,
            "The retained and uncommitted voices must both reach source release.");
        Assert.AreEqual(baselineOwnedHandles, ownedSession.AdditionalStreamHandles.Count);
    }

    /// <summary>voice準備中にsessionが変わるとcommit前に拒否し、native時計の追加取得なしで未commit音源を回収することを確認します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    public void SessionMismatchAfterPreparingVoicesReleasesEveryUncommittedSourceWithoutPositionRead()
    {
        using var directory = new TemporaryDirectory();
        string chartPath = directory.File("session-mismatch.bms");
        WriteChart(chartPath,
            "#WAV01 first.wav\n"
            + "#WAV02 second.wav\n"
            + "#00011:01\n"
            + "#00012:02\n");
        var schedule = BmsAudioFrameSchedule.Create(new BMSFile(chartPath), 48000);
        var layout = new AudioChannelLayout([AudioSpeakerPosition.FrontLeft, AudioSpeakerPosition.FrontRight]);
        BmsAudioResource?[] resources =
        [
            null,
            new BmsAudioResource(
                "first.wav",
                new DecodedAudio(48000, layout, BuildConstantSamples(48000, 0.125f)),
                1f),
            new BmsAudioResource(
                "second.wav",
                new DecodedAudio(48000, layout, BuildConstantSamples(48000, 0.25f)),
                1f)
        ];
        BassAudioSession session = ownedSession!;
        int baselineOwnedHandles = session.AdditionalStreamHandles.Count;
        var native = new FaultInjectingScheduledNativeBoundary(
            failResumeAt: 0,
            failNextUnlock: false,
            failGetPositionAt: 2,
            afterSetPosition: call =>
            {
                if (call == 2)
                {
                    session.State = BassAudioSessionState.CleanupPending;
                }
            });

        BmsScheduledAudioException failure;
        using (var mixer = new BmsScheduledAudioMixer(
                   schedule,
                   resources,
                   session,
                   native,
                   originMixerFrame: 500,
                   generation: 43))
        {
            try
            {
                failure = Assert.ThrowsExactly<BmsScheduledAudioException>(() =>
                    mixer.ReserveSegmentBeforeFrame(segmentStartSongFrame: 100, exclusiveSongFrame: 200));
            }
            finally
            {
                session.State = BassAudioSessionState.Active;
            }
        }

        Assert.AreEqual("session changed before commit", failure.Stage);
        Assert.AreEqual(100L, failure.SegmentStartSongFrame);
        Assert.AreEqual(600L, failure.SegmentStartMixerFrame);
        Assert.AreEqual(500L, failure.OriginMixerFrame);
        Assert.IsNull(failure.CurrentMixerFrame);
        Assert.IsInstanceOfType(failure.InnerException, typeof(InvalidOperationException));
        Assert.AreEqual(1, native.GetPositionCalls,
            "The session mismatch path must not query native position before cleanup.");
        Assert.AreEqual(2, native.StreamFreeCalls,
            "Both voices prepared before the session transition must be released.");
        Assert.AreEqual(baselineOwnedHandles, session.AdditionalStreamHandles.Count);
    }

    /// <summary>対応しないchannel配置でmatrix準備が失敗しても、失敗voiceのために作成したplayerを回収し所有handleを増やさないことを確認します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    public void MatrixPreparationFailureReleasesThePlayerCreatedForTheFailingVoice()
    {
        using var directory = new TemporaryDirectory();
        string chartPath = directory.File("matrix-failure.bms");
        WriteChart(chartPath, "#WAV01 unsupported.wav\n#00011:01\n");
        var schedule = BmsAudioFrameSchedule.Create(new BMSFile(chartPath), 48000);
        var unsupportedLayout = new AudioChannelLayout([AudioSpeakerPosition.FrontLeftOfCenter]);
        float[] monoSamples = new float[48000];
        Array.Fill(monoSamples, 0.125f);
        var resource = new BmsAudioResource(
            "unsupported.wav",
            new DecodedAudio(48000, unsupportedLayout, monoSamples),
            1f);
        BmsAudioResource?[] resources = [null, resource];
        int baselineOwnedHandles = ownedSession!.AdditionalStreamHandles.Count;

        BmsScheduledAudioException failure = Assert.ThrowsExactly<BmsScheduledAudioException>(() =>
            new BmsRealtimeAudioScheduler(
                schedule,
                resources,
                ownedSession,
                new BassMixerSourceNativeBoundary(),
                TimeSpan.FromSeconds(2),
                segmentStartSongFrame: 0,
                playbackRate: 1f,
                generation: 32));

        Assert.AreEqual("prepare source voice", failure.Stage);
        Assert.AreEqual(1, failure.Event.WavIndex);
        Assert.AreEqual(baselineOwnedHandles, ownedSession.AdditionalStreamHandles.Count);
    }

    /// <summary>制御間隔が極端に長くても、先行予約幅の制御間隔・予約処理時間の項は実時間1秒(速度を掛けた曲内時間)で頭打ちになり、他の項は変わらないことを確認します。</summary>
    /// <remarks>偽の時計で制御間隔を5秒にし、別indexの長い音源を0.5秒間隔で置き、実NULL deviceのmixerへ予約された開始frameを観測します。</remarks>
    [TestMethod]
    [DataRow(1f)]
    [DataRow(2f)]
    public void ControlIntervalAndPreparationLeadIsCappedAtOneSecondOfWallClock(float rate)
    {
        using var directory = new TemporaryDirectory();
        (BmsAudioFrameSchedule schedule, BmsAudioResource?[] resources) = BuildBudgetFixture(directory);
        var clock = new BudgetClock();
        var native = new RecordingScheduledNativeBoundary();
        BassAudioSession session = ownedSession!;
        session.SetCallbackOutputPaused(true);
        try
        {
            double latencyFrames = Math.Ceiling(session.NegotiationResult.LatencyMilliseconds * 48000d / 1000d);
            double otherTermFrames = Math.Ceiling((latencyFrames + session.MaximumCallbackFrames) * rate)
                + Math.Ceiling((33d * rate + 10d) * 48000d / 1000d) + 8192d;
            Assert.IsTrue(otherTermFrames < 24000d,
                "The other look-ahead terms must stay below half a second of song time for this expectation.");

            using var scheduler = new BmsRealtimeAudioScheduler(
                schedule, resources, session, native, TimeSpan.FromSeconds(10),
                segmentStartSongFrame: 0, playbackRate: rate, generation: 51, getTimestamp: clock.GetTimestamp);
            scheduler.TickWithoutNullOutputAdvance();
            clock.Advance(5d);
            scheduler.TickWithoutNullOutputAdvance();

            long[] reservedSongFrames = native.SnapshotReservations()
                .Select(reservation => reservation.StartBytes / (2 * sizeof(float)) - scheduler.OriginMixerFrame)
                .Distinct()
                .Order()
                .ToArray();
            long[] expected = rate == 1f
                ? [0, 24000, 48000]
                : [0, 24000, 48000, 72000, 96000];
            CollectionAssert.AreEqual(expected, reservedSongFrames,
                "The 5 second control interval must reserve only one second of wall clock (times the rate).");
        }
        finally
        {
            session.SetCallbackOutputPaused(false);
        }
    }

    /// <summary>各予約入口で準備中に時間予算(実時間1秒)を超えると、準備の途中でBmsScheduledAudioExceptionとして失敗し、作成済み音源を回収して出力の故障を記録することを確認します。</summary>
    /// <remarks>偽の時計は、準備中に最初の音源が作成された(session所有handleが増えた)時点から読みを1.1秒進めます。準備にはnative境界を通る発音ごとの呼出しがないため、作成結果そのものに連動させます。入口は区間開始・シーク復元・制御周期の補充・速度変更・一時停止解除です。</remarks>
    [TestMethod]
    [DataRow("start", 2)]
    [DataRow("seek", 3)]
    [DataRow("tick", 2)]
    [DataRow("rate", 2)]
    [DataRow("resume", 2)]
    public void ReservationExceedingTheTimeBudgetFailsMidPreparationAndReleasesCreatedSources(string entry, int pendingVoices)
    {
        RunBudgetScenario(entry, pendingVoices, advanceSeconds: 1.1d, expectFailure: true);
    }

    /// <summary>準備中の時間の進みが予算内(0.9秒)なら、各予約入口が失敗せず全voiceを予約することを確認します。</summary>
    /// <remarks>時間予算の判定が閾値の手前で誤って失敗しないことを、失敗側と同じ入口・同じ偽の時計で観測します。</remarks>
    [TestMethod]
    [DataRow("start", 2)]
    [DataRow("seek", 3)]
    [DataRow("tick", 2)]
    [DataRow("rate", 2)]
    [DataRow("resume", 2)]
    public void ReservationWithinTheTimeBudgetSucceeds(string entry, int pendingVoices)
    {
        RunBudgetScenario(entry, pendingVoices, advanceSeconds: 0.9d, expectFailure: false);
    }

    private void RunBudgetScenario(string entry, int pendingVoices, double advanceSeconds, bool expectFailure)
    {
        using var directory = new TemporaryDirectory();
        (BmsAudioFrameSchedule schedule, BmsAudioResource?[] resources) = BuildBudgetFixture(directory);
        var clock = new BudgetClock();
        var native = new CommitCountingScheduledNativeBoundary();
        BassAudioSession session = ownedSession!;
        int baselineOwnedHandles = session.OwnedStreamCount;
        int baselineVoices = BassAudioPlayer.CurrentVoices;
        session.SetCallbackOutputPaused(true);
        BmsRealtimeAudioScheduler? scheduler = null;
        try
        {
            BmsRealtimeAudioScheduler Create(long startFrame) => new(
                schedule, resources, session, native, TimeSpan.FromSeconds(10),
                startFrame, playbackRate: 1f, generation: 52, getTimestamp: clock.GetTimestamp);

            Action act;
            if (entry == "start" || entry == "seek")
            {
                long startFrame = entry == "start" ? 0 : 36000;
                act = () => scheduler = Create(startFrame);
            }
            else
            {
                scheduler = Create(0);
                scheduler.TickWithoutNullOutputAdvance();
                clock.Advance(1d);
                if (entry != "tick")
                {
                    // 制御間隔1秒を記録し、次の入口が複数voiceを新たに予約する状態にする。
                    scheduler.TickWithoutNullOutputAdvance();
                }
                BmsRealtimeAudioScheduler active = scheduler;
                act = entry switch
                {
                    "tick" => active.TickWithoutNullOutputAdvance,
                    "rate" => () => active.ApplyPlaybackTuning(2f, 0),
                    "resume" => () => active.EnsureLeadForRate(2f),
                    _ => throw new ArgumentOutOfRangeException(nameof(entry))
                };
            }

            int handlesBeforeEntry = session.OwnedStreamCount;
            native.ResetCommittedVoices();
            // 準備中の最初の音源が作成された時点から、以後の時計の読みを指定秒だけ進める。
            clock.ArmAfterFirstSourceCreated(() => session.OwnedStreamCount, advanceSeconds);
            if (expectFailure)
            {
                BmsScheduledAudioException failure = Assert.ThrowsExactly<BmsScheduledAudioException>(act);
                Assert.AreEqual("reservation time budget", failure.Stage);
                Assert.IsTrue(clock.MaximumSourcesCreated >= 1 && clock.MaximumSourcesCreated < pendingVoices,
                    $"Preparation must stop midway: created {clock.MaximumSourcesCreated} of {pendingVoices}.");
                Assert.AreEqual(0, native.VoicesCommitted);
                Assert.AreEqual(handlesBeforeEntry, session.OwnedStreamCount,
                    "Every source created before the budget failure must be released.");
                Assert.IsTrue(session.HasCallbackOutputFailure);
                Assert.AreEqual(baselineVoices, BassAudioPlayer.CurrentVoices,
                    "予算超過の失敗の後に、論理的な発音数を残しません。");
            }
            else
            {
                act();
                Assert.AreEqual(pendingVoices, native.VoicesCommitted);
                Assert.IsFalse(session.HasCallbackOutputFailure);
            }
        }
        finally
        {
            scheduler?.Dispose();
            session.SetCallbackOutputPaused(false);
        }
        Assert.AreEqual(baselineOwnedHandles, session.OwnedStreamCount);
    }

    /// <summary>0, 0.5, 1.0, 1.5, 2.0, 2.5秒に別indexの長い音源を置き、0秒には同時にもう一つ置いた予約予算確認用の譜面を作ります。</summary>
    private static (BmsAudioFrameSchedule Schedule, BmsAudioResource?[] Resources) BuildBudgetFixture(TemporaryDirectory directory)
    {
        string chartPath = directory.File("budget.bms");
        WriteChart(chartPath,
            string.Concat(Enumerable.Range(1, 7).Select(index => $"#WAV0{index} s{index}.wav\n"))
            + "#00011:01020304\n"
            + "#00111:05060000\n"
            + "#00012:07000000\n");
        var schedule = BmsAudioFrameSchedule.Create(new BMSFile(chartPath), 48000);
        var layout = new AudioChannelLayout([AudioSpeakerPosition.FrontLeft, AudioSpeakerPosition.FrontRight]);
        float[] samples = BuildConstantSamples(48000 * 12, 0.0625f);
        var resources = new BmsAudioResource?[8];
        for (int index = 1; index <= 7; index++)
        {
            resources[index] = new BmsAudioResource($"s{index}.wav", new DecodedAudio(48000, layout, samples), 1f);
        }
        return (schedule, resources);
    }

    /// <summary>schedulerの時計の代わりに使う偽の時計です。準備中の音源作成に連動して読みを進められます。</summary>
    private sealed class BudgetClock
    {
        private long now = 1000;
        private Func<int>? sourceCount;
        private int baselineSources;
        private long jumpTicks;
        private int maximumSourcesCreated;

        /// <summary>武装後に観測した、準備中に作成済みの音源数の最大値です。</summary>
        internal int MaximumSourcesCreated => Volatile.Read(ref maximumSourcesCreated);

        internal long GetTimestamp()
        {
            long value = Interlocked.Read(ref now);
            if (sourceCount != null)
            {
                int created = sourceCount() - baselineSources;
                if (created > maximumSourcesCreated)
                {
                    maximumSourcesCreated = created;
                }
                if (created > 0)
                {
                    value += jumpTicks;
                }
            }
            return value;
        }

        internal void Advance(double seconds) =>
            Interlocked.Add(ref now, (long)(seconds * System.Diagnostics.Stopwatch.Frequency));

        /// <summary>この後に最初の音源が作成された時点から、時計の読みを指定秒だけ進めます。</summary>
        internal void ArmAfterFirstSourceCreated(Func<int> currentSourceCount, double seconds)
        {
            baselineSources = currentSourceCount();
            jumpTicks = (long)(seconds * System.Diagnostics.Stopwatch.Frequency);
            maximumSourcesCreated = 0;
            sourceCount = currentSourceCount;
        }
    }

    /// <summary>mixerへ確定したvoice数を数える、予約準備専用の境界です。</summary>
    private sealed class CommitCountingScheduledNativeBoundary : IBassScheduledMixerNativeBoundary
    {
        private readonly BassMixerSourceNativeBoundary inner = new();
        private int voicesCommitted;

        internal int VoicesCommitted => Volatile.Read(ref voicesCommitted);

        internal void ResetCommittedVoices() => Interlocked.Exchange(ref voicesCommitted, 0);

        public int GetMixer(int sourceHandle) => inner.GetMixer(sourceHandle);

        public bool AddChannel(int mixerHandle, int sourceHandle, BassFlags flags) =>
            inner.AddChannel(mixerHandle, sourceHandle, flags);

        public bool AddChannelAt(int mixerHandle, int sourceHandle, BassFlags flags, long startBytes, long lengthBytes)
        {
            bool added = inner.AddChannelAt(mixerHandle, sourceHandle, flags, startBytes, lengthBytes);
            if (added)
            {
                Interlocked.Increment(ref voicesCommitted);
            }
            return added;
        }

        public bool LockChannel(int mixerHandle, bool locked) => inner.LockChannel(mixerHandle, locked);

        public long GetPosition(int mixerHandle, PositionFlags mode) => inner.GetPosition(mixerHandle, mode);

        public BassFlags SetMixerChannelFlags(int sourceHandle, BassFlags flags, BassFlags mask) =>
            inner.SetMixerChannelFlags(sourceHandle, flags, mask);

        public BassMixerChannelInfo GetChannelInfo(int channelHandle) => inner.GetChannelInfo(channelHandle);

        public bool SetSampleRateConversion(int sourceHandle, float quality) =>
            inner.SetSampleRateConversion(sourceHandle, quality);

        public bool GetSampleRateConversion(int sourceHandle, out float quality) =>
            inner.GetSampleRateConversion(sourceHandle, out quality);

        public bool SetMatrix(int sourceHandle, float[,] matrix) => inner.SetMatrix(sourceHandle, matrix);

        public bool SetMatrixTransition(int sourceHandle, float[,] matrix, float seconds) =>
            inner.SetMatrixTransition(sourceHandle, matrix, seconds);

        public bool SetVolumeEnvelope(int sourceHandle, ManagedBass.Mix.MixerNode[] nodes) =>
            inner.SetVolumeEnvelope(sourceHandle, nodes);

        public bool RemoveChannel(int sourceHandle) => inner.RemoveChannel(sourceHandle);

        public bool FreeStream(int sourceHandle) => inner.FreeStream(sourceHandle);

        public bool SetPosition(int sourceHandle, long position, PositionFlags mode) =>
            inner.SetPosition(sourceHandle, position, mode);

        public Errors GetError() => inner.GetError();
    }

    /// <summary>予約のunlockが失敗した場合は出力失敗を保持し、所有者のないvoiceを残さずcallbackの全バッファを無音にすることを確認します。</summary>
    /// <remarks>実NULL deviceのmixer・tempo・音源所有を通すため、nativeの時計・PCM・回収まで観測します。</remarks>
    [TestMethod]
    public void ReservationUnlockFailureFaultsOutputAndRetainsNoUnownedVoice()
    {
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(directory.File("first.wav"), BuildFloatWave(48000, BuildConstantSamples(48000, 0.125f)));
        File.WriteAllBytes(directory.File("second.wav"), BuildFloatWave(48000, BuildConstantSamples(48000, 0.25f)));
        string chartPath = directory.File("atomic-chart.bms");
        WriteChart(chartPath,
            "#WAV01 first.wav\n"
            + "#WAV02 second.wav\n"
            + "#00011:01\n"
            + "#00012:02\n");
        var player = new BMSAutoPlayer(new BMSFile(chartPath));
        player.LoadResources();
        BassAudioSession session = player.ResourceSession;
        int ownedStreamCountBefore = session.AdditionalStreamHandles.Count;
        var boundary = new FaultInjectingScheduledNativeBoundary(failResumeAt: 0, failNextUnlock: true);
        session.PublishCallbackOutputHandle(session.MixerHandle);
        session.CallbackPcmRenderer = new AudioPcmRenderer(session.MixerHandle, 48000, 2);
        session.OutputProcessor = new AudioOutputProcessor(48000, 1d);
        session.SetCallbackOutputPaused(false);
        const int callbackFrames = 32;
        int callbackBytes = callbackFrames * 2 * sizeof(float);
        IntPtr buffer = Marshal.AllocHGlobal(callbackBytes);

        try
        {
            Assert.ThrowsExactly<BmsScheduledAudioException>(() =>
                new BmsRealtimeAudioScheduler(
                    player.AudioSchedule,
                    player.AudioResourcesByIndex,
                    session,
                    boundary,
                    player.Duration,
                    segmentStartSongFrame: 0,
                    playbackRate: 1f,
                    generation: 10));

            Assert.IsTrue(session.HasCallbackOutputFailure);
            Assert.AreEqual(ownedStreamCountBefore, session.AdditionalStreamHandles.Count);
            for (int offset = 0; offset < callbackBytes; offset += sizeof(int))
            {
                Marshal.WriteInt32(buffer, offset, unchecked((int)0x7fc00000));
            }
            Assert.AreEqual(callbackBytes, BassAudioPlayer.ReadPublishedCallbackOutput(session, buffer, callbackBytes));
            float[] callbackPcm = new float[callbackFrames * 2];
            Marshal.Copy(buffer, callbackPcm, 0, callbackPcm.Length);
            CollectionAssert.AreEqual(new float[callbackPcm.Length], callbackPcm);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            player.DisposeAudioSourcesAfterUse();
        }
    }

    /// <summary>1フレーム音源の連続、64フレーム音源の毎フレームの重なり、BGMの長い音源を混ぜた高密度な短音譜面について、Writerとリアルタイム出力が独立に直接加算したPCMと一致し、予約範囲の境界を跨ぐ尾部が欠けず二重にもならないことを確認します。</summary>
    /// <remarks>
    /// Writerは出力gain 0.16、リアルタイムは音源gain 0.5と不規則なpull区切りで読み、期待値は譜面の構成から二進で正確に表せる値の和として独立に求めます。
    /// 表の作成と再生の後に、一時的に作ったnative handleが残らないことも確認します。
    /// </remarks>
    [TestMethod]
    public void DenseShortVoices_MatchIndependentDirectSumInWriterAndRealtime()
    {
        using var directory = new TemporaryDirectory();
        DenseChart dense = BuildDenseChart(directory);
        BassAudioSession session = ownedSession!;
        int baselineHandles = session.OwnedStreamCount;

        string outputPath = directory.File("dense-output");
        using (var writer = new BMSAutoPlayWriter(new BMSFile(dense.ChartPath)))
        {
            writer.LoadResources();
            Assert.AreEqual(2, writer.DirectVoices!.WaveCount, "1フレーム音源と64フレーム音源の二つだけを直接合成の対象にします。");
            Assert.AreEqual(baselineHandles, session.OwnedStreamCount, "表の作成でnative handleを残しません。");
            writer.Write(EncoderType.WAVE, 0.4f, outputPath, BMSAutoPlayWriter.Normalization.NONE);
        }
        AudioTestWaveFile wave = AudioTestWaveFileReader.Read(File.ReadAllBytes(outputPath + ".wav"));
        int totalFrames = wave.DataLength / (wave.Channels * sizeof(float));
        Assert.IsTrue(totalFrames >= DenseChart.LongEnd);
        float[] expected = dense.Expected(totalFrames);
        for (int frame = 0; frame < totalFrames; frame++)
        {
            for (int channel = 0; channel < 2; channel++)
            {
                Assert.AreEqual((float)(expected[frame * 2 + channel] * 0.16d), ReadFloatSample(wave, frame, channel), 1e-6f,
                    $"Writer frame {frame} channel {channel}");
            }
        }
        Assert.AreEqual(baselineHandles, session.OwnedStreamCount);

        BassAudioPlayer.DefaultVolume = 0.5f;
        int baselineVoices = BassAudioPlayer.CurrentVoices;
        using var player = new BMSAutoPlayer(new BMSFile(dense.ChartPath));
        player.LoadResources();
        Assert.AreEqual(baselineHandles, session.OwnedStreamCount, "表の作成でnative handleを残しません。");
        BassAudioPlayer.SetBmsTempoChange(1f);
        session.SetCallbackOutputPaused(true);
        session.ObserveCallbackPullSize(2048);
        var renderer = new AudioPcmRenderer(session.MixerHandle, 48000, 2);
        float[] actual = new float[totalFrames * 2];
        using (var scheduler = new BmsRealtimeAudioScheduler(
                   player.AudioSchedule, player.AudioResourcesByIndex, session, new BassMixerSourceNativeBoundary(),
                   player.Duration, segmentStartSongFrame: 0, playbackRate: 1f, generation: 7,
                   directVoices: player.DirectVoices))
        {
            int[] pullPattern = [127, 1009, 73, 2048, 399, 1531];
            int patternIndex = 0;
            int rendered = 0;
            while (rendered < totalFrames)
            {
                scheduler.TickWithoutNullOutputAdvance();
                int frames = Math.Min(pullPattern[patternIndex++ % pullPattern.Length], totalFrames - rendered);
                Assert.AreEqual(frames, renderer.ReadFrames(actual.AsSpan(rendered * 2, frames * 2), frames).FramesRead);
                rendered += frames;
            }
        }
        for (int frame = 0; frame < totalFrames; frame++)
        {
            for (int channel = 0; channel < 2; channel++)
            {
                Assert.AreEqual(expected[frame * 2 + channel] * 0.5f, actual[frame * 2 + channel], 1e-6f,
                    $"Realtime frame {frame} channel {channel}");
            }
        }
        Assert.AreEqual(baselineVoices, BassAudioPlayer.CurrentVoices, "区間の破棄の後に論理的な発音数を残しません。");
        Assert.AreEqual(baselineHandles, session.OwnedStreamCount);
    }

    /// <summary>高密度な短音譜面を小さな区間ごとに予約し、一回の予約で直接合成のブロックを入れるnative voiceが高々一つであること、各tickの後の論理的な発音数が対象・対象外の両方の半開区間の数と一致することを確認します。</summary>
    /// <remarks>mixer位置をframe単位で進める決定的な読出しで、native境界のcommit数と、診断・UI表示用の現行発音数を比較します。</remarks>
    [TestMethod]
    public void DenseShortVoices_ReserveOneNativeVoicePerReservationAndCountLogicalVoices()
    {
        using var directory = new TemporaryDirectory();
        DenseChart dense = BuildDenseChart(directory);
        BassAudioSession session = ownedSession!;
        int baselineHandles = session.OwnedStreamCount;
        int baselineVoices = BassAudioPlayer.CurrentVoices;
        using var player = new BMSAutoPlayer(new BMSFile(dense.ChartPath));
        player.LoadResources();
        var native = new CommitCountingScheduledNativeBoundary();
        var renderer = new AudioPcmRenderer(session.MixerHandle, 48000, 2);
        const int step = 300;
        int expectedMaximum = 0;
        int maximumNativeVoices = 0;
        using (var mixer = new BmsScheduledAudioMixer(
                   player.AudioSchedule, player.AudioResourcesByIndex, session, native,
                   directVoices: player.DirectVoices))
        {
            float[] pcm = new float[step * 2];
            for (long position = 0; position < DenseChart.LongEnd + step; position += step)
            {
                int before = native.VoicesCommitted;
                mixer.ReserveBeforeFrame(position + step, position);
                int committed = native.VoicesCommitted - before;
                int allowed = position <= DenseChart.LongStart && DenseChart.LongStart < position + step ? 2 : 1;
                Assert.IsTrue(committed <= allowed, $"position {position}: {committed} native voices for one reservation.");
                mixer.AdvanceAndRetire();
                maximumNativeVoices = Math.Max(maximumNativeVoices, mixer.ReservedVoiceCount);

                int expectedCount = dense.CountAt(position);
                expectedMaximum = Math.Max(expectedMaximum, expectedCount);
                Assert.AreEqual(expectedCount, mixer.ActiveVoiceCount, $"position {position}");
                Assert.AreEqual(baselineVoices + expectedCount, BassAudioPlayer.CurrentVoices, $"position {position}");
                Assert.AreEqual(step, renderer.ReadFrames(pcm, step).FramesRead);
            }
            Assert.AreEqual(expectedMaximum, mixer.MaximumActiveVoiceCount);
            Assert.IsTrue(expectedMaximum > 64, "論理的な発音数はブロックの数ではなく、重なった発音の数です。");
            Assert.IsTrue(maximumNativeVoices < 8, $"native voices: {maximumNativeVoices}");
        }
        Assert.AreEqual(baselineVoices, BassAudioPlayer.CurrentVoices, "区間の破棄の後に論理的な発音数を残しません。");
        Assert.AreEqual(baselineHandles, session.OwnedStreamCount);
    }

    /// <summary>予約の失敗の後に、既に数えた論理的な発音数を残さないことを確認します。</summary>
    /// <remarks>予約済みの発音が発音中として数えられた状態から、予約期限切れの失敗を起こして観測します。</remarks>
    [TestMethod]
    public void DenseShortVoices_ClearLogicalVoicesAfterReservationFailure()
    {
        using var directory = new TemporaryDirectory();
        DenseChart dense = BuildDenseChart(directory);
        BassAudioSession session = ownedSession!;
        int baselineVoices = BassAudioPlayer.CurrentVoices;
        using var player = new BMSAutoPlayer(new BMSFile(dense.ChartPath));
        player.LoadResources();
        using var mixer = new BmsScheduledAudioMixer(
            player.AudioSchedule, player.AudioResourcesByIndex, session, new BassMixerSourceNativeBoundary(),
            directVoices: player.DirectVoices);
        mixer.ReserveSegmentBeforeFrame(0, 100);
        mixer.AdvanceAndRetire();
        Assert.AreEqual(dense.CountAt(0), mixer.ActiveVoiceCount);
        Assert.AreEqual(baselineVoices + dense.CountAt(0), BassAudioPlayer.CurrentVoices);

        BmsScheduledAudioException failure = Assert.ThrowsExactly<BmsScheduledAudioException>(
            () => mixer.ReserveBeforeFrame(exclusiveSongFrame: 200, currentSongFrame: 150));

        Assert.AreEqual("missed look-ahead deadline", failure.Stage);
        Assert.AreEqual(0, mixer.ActiveVoiceCount);
        Assert.AreEqual(baselineVoices, BassAudioPlayer.CurrentVoices);
    }

    /// <summary>44.1kHzの短い音源を密に置いた譜面で区間の開始frameへseekし、開始frameを跨ぐ・開始する・終わる発音が、シークなしの出力の開始frame以降のPCMと一致し、論理発音数が開始frameで区間内にある数になることを確認します。</summary>
    /// <remarks>SRCが入る音源を対象に、変換済みの波形の該当する出力frameから最初のブロックへ入れる復元を、シークなしの出力と比較して検出します。</remarks>
    [TestMethod]
    public void DenseShortVoices_SeekRestoresCrossingVoicesFromTheirOutputFrame()
    {
        const long seekFrame = 150;
        const int totalFrames = 400;
        using var directory = new TemporaryDirectory();
        float[] samples = new float[100 * 2];
        for (int frame = 0; frame < 100; frame++)
        {
            samples[frame * 2] = ((frame * 7 % 64) + 1) / 256f;
            samples[frame * 2 + 1] = -((frame * 5 % 64) + 1) / 512f;
        }
        File.WriteAllBytes(directory.File("short.wav"), BuildFloatWave(44100, samples));
        // 各発音は約109出力frameです。0: 終了済み、41: seek frameで終わる、100: seek frameを跨ぐ、150: seek frameで始まる、200: 未来。
        static string Line(string channel, int frame, string index) =>
            "#000" + channel + ":"
            + string.Concat(Enumerable.Range(0, DenseMeasureFrames).Select(slot => slot == frame ? index : "00")) + "\n";
        string chartPath = directory.File("seek-dense.bms");
        WriteChart(chartPath,
            string.Concat(Enumerable.Range(1, 5).Select(index => $"#WAV0{index} short.wav\n"))
            + "#00002:0.02\n"
            + Line("01", 0, "01") + Line("11", 41, "02") + Line("12", 100, "03")
            + Line("13", 150, "04") + Line("14", 200, "05"));
        using var player = new BMSAutoPlayer(new BMSFile(chartPath));
        player.LoadResources();
        Assert.AreEqual(1, player.DirectVoices!.WaveCount);
        long[] starts = player.AudioSchedule.Events.Select(item => item.StartFrame).Order().ToArray();
        CollectionAssert.AreEqual(new long[] { 0, 41, 100, 150, 200 }, starts);

        float[] unseeked = RenderSegment(player, new RecordingScheduledNativeBoundary(), 0, totalFrames, 48000, out _);
        float[] seeked = RenderSegment(
            player, new RecordingScheduledNativeBoundary(), seekFrame, totalFrames - (int)seekFrame, 48000, out int active,
            songFrame => starts.Count(start => start <= songFrame && songFrame < start + 109));

        Assert.AreEqual(2, active, "開始frameを跨ぐ発音と開始frameで始まる発音だけが区間内にあります。");
        Assert.IsTrue(unseeked.Any(value => value != 0f));
        for (int frame = 0; frame < seeked.Length / 2; frame++)
        {
            for (int channel = 0; channel < 2; channel++)
            {
                Assert.AreEqual(unseeked[(seekFrame + frame) * 2 + channel], seeked[frame * 2 + channel], 1e-6f,
                    $"frame {seekFrame + frame} channel {channel}");
            }
        }
    }

    private const int DenseMeasureFrames = 1920;

    private static string Base36Index(int value) =>
        new(["0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ"[value / 36], "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ"[value % 36]]);

    /// <summary>指定した曲内frameからschedulerを構成し、不規則なpull区切りでinput mixerのPCMを取り出します。</summary>
    private static float[] RenderSegment(
        BMSAutoPlayer player,
        IBassScheduledMixerNativeBoundary native,
        long startFrame,
        int frames,
        int sampleRate,
        out int activeVoices,
        Func<long, int>? expectedActiveVoicesAt = null)
    {
        BassAudioSession session = player.ResourceSession;
        using var scheduler = new BmsRealtimeAudioScheduler(
            player.AudioSchedule, player.AudioResourcesByIndex, session, native, player.Duration,
            startFrame, 1f, 3, directVoices: player.DirectVoices);
        activeVoices = scheduler.ScheduledMixerDiagnostics.ActiveVoiceCount;
        var renderer = new AudioPcmRenderer(session.MixerHandle, sampleRate, 2);
        float[] pcm = new float[frames * 2];
        int[] pulls = [37, 101, 64, 211, 17];
        int position = 0;
        int pullIndex = 0;
        while (position < frames)
        {
            scheduler.TickWithoutNullOutputAdvance();
            if (expectedActiveVoicesAt != null)
            {
                // 各Tickの後の論理発音数は、発音の半開区間から独立に求めた数と一致する。
                Assert.AreEqual(expectedActiveVoicesAt(startFrame + position), scheduler.ScheduledMixerDiagnostics.ActiveVoiceCount,
                    $"active voices at song frame {startFrame + position}");
            }
            int count = Math.Min(pulls[pullIndex++ % pulls.Length], frames - position);
            Assert.AreEqual(count, renderer.ReadFrames(pcm.AsSpan(position * 2, count * 2), count).FramesRead);
            position += count;
        }
        return pcm;
    }

    /// <summary>1フレーム音源・64フレーム音源・長い音源を高密度に置いた譜面と、各発音の独立した期待値です。</summary>
    private sealed class DenseChart
    {
        internal const int LongStart = 960;
        internal const int LongEnd = LongStart + 4800;

        private readonly List<(long Start, long End, float[] Source)> voices = [];

        internal string ChartPath { get; private init; } = string.Empty;

        /// <summary>曲内frameに <c>Start ≤ frame &lt; End</c> で含まれる発音の数を数えます。</summary>
        internal int CountAt(long frame) => voices.Count(voice => voice.Start <= frame && frame < voice.End);

        /// <summary>全発音を単位gainで直接加算したinterleaved PCMを返します。</summary>
        internal float[] Expected(int totalFrames)
        {
            float[] sum = new float[totalFrames * 2];
            foreach ((long start, long end, float[] source) in voices)
            {
                for (long frame = start; frame < end && frame < totalFrames; frame++)
                {
                    sum[frame * 2] += source[(frame - start) * 2];
                    sum[frame * 2 + 1] += source[(frame - start) * 2 + 1];
                }
            }
            return sum;
        }

        internal static DenseChart Create(string chartPath, string directoryPath)
        {
            float[] one = [0.125f, -0.0625f];
            float[] block = new float[64 * 2];
            for (int frame = 0; frame < 64; frame++)
            {
                block[frame * 2] = (frame + 1) / 1024f;
                block[frame * 2 + 1] = -(frame + 1) / 2048f;
            }
            float[] longSource = new float[4800 * 2];
            for (int frame = 0; frame < 4800; frame++)
            {
                longSource[frame * 2] = (frame % 251 + 1) / 2048f;
                longSource[frame * 2 + 1] = -(frame % 241 + 1) / 4096f;
            }
            File.WriteAllBytes(Path.Combine(directoryPath, "one.wav"), BuildFloatWave(48000, one));
            File.WriteAllBytes(Path.Combine(directoryPath, "block.wav"), BuildFloatWave(48000, block));
            File.WriteAllBytes(Path.Combine(directoryPath, "long.wav"), BuildFloatWave(48000, longSource));

            var chart = new DenseChart { ChartPath = chartPath };
            var text = new StringBuilder("#PLAYER 1\n#TITLE dense\n#ARTIST test\n#BPM 120\n#WAV01 one.wav\n");
            for (int k = 0; k < 64; k++)
            {
                text.Append("#WAV").Append(Base36Index(2 + k)).Append(" block.wav\n");
            }
            text.Append("#WAV").Append(Base36Index(66)).Append(" long.wav\n");
            // 1小節を1920フレームに縮め、1 slotを1フレームにする。
            text.Append("#00002:0.02\n");
            text.Append("#00001:").Append(string.Concat(Enumerable.Repeat("01", DenseMeasureFrames))).Append('\n');
            for (int frame = 0; frame < DenseMeasureFrames; frame++)
            {
                chart.voices.Add((frame, frame + 1, one));
            }
            for (int k = 0; k < 64; k++)
            {
                string[] slots = new string[DenseMeasureFrames];
                Array.Fill(slots, "00");
                for (int frame = k; frame < DenseMeasureFrames; frame += 64)
                {
                    slots[frame] = Base36Index(2 + k);
                    chart.voices.Add((frame, frame + 64, block));
                }
                text.Append("#00001:").Append(string.Concat(slots)).Append('\n');
            }
            string[] longSlots = new string[DenseMeasureFrames];
            Array.Fill(longSlots, "00");
            longSlots[LongStart] = Base36Index(66);
            chart.voices.Add((LongStart, LongEnd, longSource));
            text.Append("#00001:").Append(string.Concat(longSlots)).Append('\n');
            File.WriteAllText(chartPath, text.ToString(), Encoding.ASCII);
            return chart;
        }
    }

    private static DenseChart BuildDenseChart(TemporaryDirectory directory) =>
        DenseChart.Create(directory.File("dense.bms"), Path.GetDirectoryName(directory.File("dense.bms"))!);

    private static long GetMixerFrame(BassAudioSession session, int channelCount)
    {
        using BassAudioOperationLease operation = BassAudioRuntime.EnterAudioOperation();
        long positionBytes = Bass.ChannelGetPosition(session.MixerHandle, PositionFlags.Bytes);
        Assert.IsTrue(positionBytes >= 0L);
        long bytesPerFrame = checked((long)channelCount * sizeof(float));
        Assert.AreEqual(0L, positionBytes % bytesPerFrame);
        return positionBytes / bytesPerFrame;
    }

    private static float[] BuildSourceSamples()
    {
        const int frameCount = 24;
        float[] samples = new float[frameCount * 2];
        for (int frame = 0; frame < frameCount; frame++)
        {
            samples[frame * 2] = (frame + 1) / 64f;
            samples[frame * 2 + 1] = -(frame + 1) / 128f;
        }
        return samples;
    }

    private static float[] BuildRampSamples(int frameCount, float scale)
    {
        float[] samples = new float[checked(frameCount * 2)];
        for (int frame = 0; frame < frameCount; frame++)
        {
            samples[frame * 2] = frame * scale;
            samples[frame * 2 + 1] = -frame * scale;
        }
        return samples;
    }

    private static float[] BuildConstantSamples(int frameCount, float value)
    {
        float[] samples = new float[checked(frameCount * 2)];
        for (int frame = 0; frame < frameCount; frame++)
        {
            samples[frame * 2] = value;
            samples[frame * 2 + 1] = -value;
        }
        return samples;
    }

    private static float[] BuildTimingPatternSamples(int frameCount)
    {
        float[] samples = new float[checked(frameCount * 2)];
        for (int frame = 0; frame < frameCount; frame++)
        {
            samples[frame * 2] = ((frame * 17 % 101) - 50) / 8192f;
            samples[frame * 2 + 1] = ((frame * 29 % 113) - 56) / 16384f;
        }
        return samples;
    }

    private static float GetIndependentTimingSample(float[] sourceSamples, int outputFrame, int channel)
    {
        // Fixed fixture events: index 1 starts at 0 and 120000; index 2 aliases the same PCM
        // and starts at 0, 48000, 132000. Each starts until the next event for its own index
        // or the 144000-frame source end, whichever comes first.
        ReadOnlySpan<int> indexOneStarts = [0, 120000];
        ReadOnlySpan<int> indexTwoStarts = [0, 48000, 132000];
        float sample = 0f;
        for (int eventIndex = 0; eventIndex < indexOneStarts.Length; eventIndex++)
        {
            int start = indexOneStarts[eventIndex];
            int end = eventIndex + 1 < indexOneStarts.Length
                ? Math.Min(start + sourceSamples.Length / 2, indexOneStarts[eventIndex + 1])
                : start + sourceSamples.Length / 2;
            if (start <= outputFrame && outputFrame < end)
            {
                sample += sourceSamples[(outputFrame - start) * 2 + channel];
            }
        }
        for (int eventIndex = 0; eventIndex < indexTwoStarts.Length; eventIndex++)
        {
            int start = indexTwoStarts[eventIndex];
            int end = eventIndex + 1 < indexTwoStarts.Length
                ? Math.Min(start + sourceSamples.Length / 2, indexTwoStarts[eventIndex + 1])
                : start + sourceSamples.Length / 2;
            if (start <= outputFrame && outputFrame < end)
            {
                sample += sourceSamples[(outputFrame - start) * 2 + channel];
            }
        }
        return sample;
    }

    private static async Task<PlaybackStateSnapshot> AwaitTickOrPlaybackCompletion(
        Task<PlaybackStateSnapshot> stateApplication,
        Task playback)
    {
        if (!stateApplication.IsCompleted)
        {
            await Task.WhenAny(stateApplication, playback);
        }
        if (stateApplication.IsCompleted)
        {
            return await stateApplication;
        }

        await playback;
        throw new AssertFailedException("再生Taskが次のtick通知より先に完了しました。");
    }

    private static async Task<PlaybackStateSnapshot> AwaitStateApplicationOrPlaybackCompletion(
        Task<PlaybackStateSnapshot> stateApplication,
        Task playback)
    {
        if (!stateApplication.IsCompleted)
        {
            await Task.WhenAny(stateApplication, playback);
        }
        if (stateApplication.IsCompleted)
        {
            return await stateApplication;
        }

        await playback;
        throw new AssertFailedException("再生Taskが譜面状態の反映通知より先に完了しました。");
    }

    private static async Task AssertControlOperationBlocked(Task<long> operationCompleted)
    {
        Task observation = await Task.WhenAny(operationCompleted, Task.Delay(TimeSpan.FromMilliseconds(100)));
        Assert.AreNotSame(
            operationCompleted,
            observation,
            "tickの時計取得後から譜面状態反映まで、制御操作は完了してはいけません。");
    }

    private sealed class TickObservedBmsAutoPlayer(
        Ribbit.BMS.BMSFile bms, IBassScheduledMixerNativeBoundary? native = null, Func<long>? getTimestamp = null)
        : BMSAutoPlayer(PlaybackChart.FromBms(bms), native ?? new BassMixerSourceNativeBoundary(), getTimestamp)
    {
        public CancellationToken PlaybackCancellationToken =>
            taskTokenSource?.Token ?? throw new InvalidOperationException("Playback has not started.");

        private TaskCompletionSource<PlaybackStateSnapshot>? nextStateApplication;
        private TaskCompletionSource<PlaybackStateSnapshot>? nextCompletedStateApplication;
        private SeekStateObservation? nextSeekStateApplication;
        private PlaybackTickGate? nextTickGate;
        private ControlOperationObservation? nextPauseOperation;
        private ControlOperationObservation? nextSeekOperation;
        private ControlOperationObservation? nextRateOperation;
        private PlaybackCleanupGate? nextPlaybackCleanupGate;
        private TimeSpan lastTickTime;
        private bool lastTickCompleted;
        private long stateSequence;

        public Task<PlaybackStateSnapshot> ArmNextStateApplication()
        {
            var source = new TaskCompletionSource<PlaybackStateSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<PlaybackStateSnapshot> task = source.Task;
            _ = Interlocked.Exchange(ref nextStateApplication, source);
            return task;
        }

        public Task<PlaybackStateSnapshot> ArmNextCompletedStateApplication()
        {
            var source = new TaskCompletionSource<PlaybackStateSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<PlaybackStateSnapshot> task = source.Task;
            _ = Interlocked.Exchange(ref nextCompletedStateApplication, source);
            return task;
        }

        public Task<PlaybackStateSnapshot> ArmSeekStateApplication(TimeSpan time)
        {
            var source = new TaskCompletionSource<PlaybackStateSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = Interlocked.Exchange(ref nextSeekStateApplication, new SeekStateObservation(time, source));
            return source.Task;
        }

        public PlaybackTickGate BlockNextTickBeforeStateApplication()
        {
            var gate = new PlaybackTickGate();
            _ = Interlocked.Exchange(ref nextTickGate, gate);
            return gate;
        }

        public ControlOperationObservation ArmPauseOperation()
        {
            var observation = new ControlOperationObservation();
            _ = Interlocked.Exchange(ref nextPauseOperation, observation);
            return observation;
        }

        public ControlOperationObservation ArmSeekOperation()
        {
            var observation = new ControlOperationObservation();
            _ = Interlocked.Exchange(ref nextSeekOperation, observation);
            return observation;
        }

        public ControlOperationObservation ArmPlaybackRateOperation()
        {
            var observation = new ControlOperationObservation();
            _ = Interlocked.Exchange(ref nextRateOperation, observation);
            return observation;
        }

        public PlaybackCleanupGate BlockNextPlaybackCleanup()
        {
            var gate = new PlaybackCleanupGate();
            _ = Interlocked.Exchange(ref nextPlaybackCleanupGate, gate);
            return gate;
        }

        public override void Pause()
        {
            ControlOperationObservation? observation = Interlocked.Exchange(ref nextPauseOperation, null);
            observation?.NotifyEntered();
            base.Pause();
            observation?.NotifyCompleted(Interlocked.Increment(ref stateSequence));
        }

        protected override void MoveTo(TimeSpan time)
        {
            ControlOperationObservation? observation = Interlocked.Exchange(ref nextSeekOperation, null);
            observation?.NotifyEntered();
            base.MoveTo(time);
            observation?.NotifyCompleted(Interlocked.Increment(ref stateSequence));
        }

        public override float PlaybackRate
        {
            get => base.PlaybackRate;
            set
            {
                ControlOperationObservation? observation = Interlocked.Exchange(ref nextRateOperation, null);
                observation?.NotifyEntered();
                base.PlaybackRate = value;
                observation?.NotifyCompleted(Interlocked.Increment(ref stateSequence));
            }
        }

        protected override void OnPlaybackTick(TimeSpan playbackTime)
        {
            base.OnPlaybackTick(playbackTime);
            lastTickTime = playbackTime;
            lastTickCompleted = playbackTime >= Duration;
            Interlocked.Exchange(ref nextTickGate, null)?.WaitForRelease(playbackTime);
        }

        protected override void ForwardTo(TimeSpan time)
        {
            // seekが反映した状態は、次のtickが密度の集計窓を進める前に読む。
            // 再生側の既存lock内の境界を観測し、制御操作をfixtureのlockで直列化しない。
            SeekStateObservation? seek = Volatile.Read(ref nextSeekStateApplication);
            if (seek != null && CurrentTime == seek.Time)
            {
                Interlocked.Exchange(ref nextSeekStateApplication, null)?.Completion.TrySetResult(CaptureState());
            }
            base.ForwardTo(time);
            PlaybackStateSnapshot state = CaptureState();
            Interlocked.Exchange(ref nextStateApplication, null)?.TrySetResult(state);
            if (state.TickCompleted)
            {
                Interlocked.Exchange(ref nextCompletedStateApplication, null)?.TrySetResult(state);
            }
        }

        private PlaybackStateSnapshot CaptureState() =>
            new(
                lastTickTime,
                lastTickCompleted,
                CurrentTime,
                CurrentBpm,
                Combo,
                NoteDensity,
                PlayState,
                RealtimeScheduler?.CurrentSongFrame ?? 0,
                Interlocked.Increment(ref stateSequence));

        protected override void OnPlaybackStopping()
        {
            base.OnPlaybackStopping();
            Interlocked.Exchange(ref nextPlaybackCleanupGate, null)?.WaitForRelease();
        }
    }

    private readonly record struct PlaybackStateSnapshot(
        TimeSpan TickTime,
        bool TickCompleted,
        TimeSpan CurrentTime,
        double CurrentBpm,
        int Combo,
        double NoteDensity,
        PlayState PlayState,
        long SongFrame,
        long Sequence);

    private sealed record SeekStateObservation(
        TimeSpan Time,
        TaskCompletionSource<PlaybackStateSnapshot> Completion);

    private sealed class ControlOperationObservation
    {
        private readonly TaskCompletionSource entered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<long> completed =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task Entered => entered.Task;

        internal Task<long> Completed => completed.Task;

        internal void NotifyEntered() => entered.TrySetResult();

        internal void NotifyCompleted(long sequence) => completed.TrySetResult(sequence);
    }

    private sealed class PlaybackTickGate
    {
        private readonly TaskCompletionSource<TimeSpan> entered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim release = new(initialState: false);

        internal Task<TimeSpan> Entered => entered.Task;

        internal void WaitForRelease(TimeSpan time)
        {
            entered.TrySetResult(time);
            release.Wait();
        }

        internal void Release() => release.Set();

        internal void Dispose() => release.Dispose();
    }

    private sealed class PlaybackCleanupGate : IDisposable
    {
        private readonly TaskCompletionSource entered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim release = new(initialState: false);

        internal Task Entered => entered.Task;

        internal void WaitForRelease()
        {
            entered.TrySetResult();
            release.Wait();
        }

        internal void Release() => release.Set();

        public void Dispose() => release.Dispose();
    }

    private sealed class QueuedPlaybackTaskScheduler : TaskScheduler, IDisposable
    {
        private readonly ConcurrentQueue<Task> tasks = new();

        internal int PendingCount => tasks.Count;

        protected override IEnumerable<Task>? GetScheduledTasks() => tasks.ToArray();

        protected override void QueueTask(Task task) => tasks.Enqueue(task);

        protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;

        internal void ExecuteNext()
        {
            if (!tasks.TryDequeue(out Task? task))
            {
                throw new InvalidOperationException("制御schedulerに実行待ちTaskがありません。");
            }
            _ = TryExecuteTask(task);
        }

        internal void ExecuteAll()
        {
            while (tasks.TryDequeue(out Task? task))
            {
                _ = TryExecuteTask(task);
            }
        }

        public void Dispose() => ExecuteAll();
    }

    private sealed class BlockingPcmNative(IAudioPcmNative inner) : IAudioPcmNative
    {
        private int hasBlocked;

        internal ManualResetEventSlim PullCompleted { get; } = new(initialState: false);

        internal ManualResetEventSlim AllowCallbackReturn { get; } = new(initialState: false);

        public int ChannelGetData(int channel, float[] buffer, int lengthBytes)
        {
            int result = inner.ChannelGetData(channel, buffer, lengthBytes);
            if (Interlocked.Exchange(ref hasBlocked, 1) == 0)
            {
                PullCompleted.Set();
                AllowCallbackReturn.Wait();
            }
            return result;
        }

        public Errors LastError => inner.LastError;
    }

    private sealed class RecordingScheduledNativeBoundary(Action? afterSetPosition = null, Action? beforeMixerLock = null) : IBassScheduledMixerNativeBoundary
    {
        private readonly object sync = new();
        private readonly BassMixerSourceNativeBoundary inner = new();
        private readonly Dictionary<int, (long StartBytes, bool Resumed)> reservations = new();
        private readonly List<long> sourcePositions = new();

        internal long[] SnapshotSourcePositions()
        {
            lock (sync)
            {
                return sourcePositions.ToArray();
            }
        }

        internal ScheduledVoiceReservation[] SnapshotReservations()
        {
            lock (sync)
            {
                return reservations.Values
                    .Select(reservation => new ScheduledVoiceReservation(reservation.StartBytes, reservation.Resumed))
                    .ToArray();
            }
        }

        public int GetMixer(int sourceHandle) => inner.GetMixer(sourceHandle);

        public bool AddChannel(int mixerHandle, int sourceHandle, BassFlags flags) =>
            inner.AddChannel(mixerHandle, sourceHandle, flags);

        public bool AddChannelAt(int mixerHandle, int sourceHandle, BassFlags flags, long startBytes, long lengthBytes)
        {
            bool added = inner.AddChannelAt(mixerHandle, sourceHandle, flags, startBytes, lengthBytes);
            if (added)
            {
                lock (sync)
                {
                    reservations[sourceHandle] = (startBytes, false);
                }
            }
            return added;
        }

        public bool LockChannel(int mixerHandle, bool locked)
        {
            if (locked)
            {
                beforeMixerLock?.Invoke();
            }
            return inner.LockChannel(mixerHandle, locked);
        }

        public long GetPosition(int mixerHandle, PositionFlags mode) => inner.GetPosition(mixerHandle, mode);

        public BassFlags SetMixerChannelFlags(int sourceHandle, BassFlags flags, BassFlags mask)
        {
            BassFlags result = inner.SetMixerChannelFlags(sourceHandle, flags, mask);
            if (result != unchecked((BassFlags)(-1))
                && flags == BassFlags.Default
                && mask == BassFlags.MixerChanPause)
            {
                lock (sync)
                {
                    if (reservations.TryGetValue(sourceHandle, out (long StartBytes, bool Resumed) reservation))
                    {
                        reservations[sourceHandle] = (reservation.StartBytes, true);
                    }
                }
            }
            return result;
        }

        public BassMixerChannelInfo GetChannelInfo(int channelHandle) => inner.GetChannelInfo(channelHandle);

        public bool SetSampleRateConversion(int sourceHandle, float quality) =>
            inner.SetSampleRateConversion(sourceHandle, quality);

        public bool GetSampleRateConversion(int sourceHandle, out float quality) =>
            inner.GetSampleRateConversion(sourceHandle, out quality);

        public bool SetMatrix(int sourceHandle, float[,] matrix) => inner.SetMatrix(sourceHandle, matrix);

        public bool SetMatrixTransition(int sourceHandle, float[,] matrix, float seconds) =>
            inner.SetMatrixTransition(sourceHandle, matrix, seconds);

        public bool SetVolumeEnvelope(int sourceHandle, ManagedBass.Mix.MixerNode[] nodes) =>
            inner.SetVolumeEnvelope(sourceHandle, nodes);

        public bool RemoveChannel(int sourceHandle) => inner.RemoveChannel(sourceHandle);

        public bool FreeStream(int sourceHandle) => inner.FreeStream(sourceHandle);

        public bool SetPosition(int sourceHandle, long position, PositionFlags mode)
        {
            bool result = inner.SetPosition(sourceHandle, position, mode);
            if (result)
            {
                lock (sync)
                {
                    sourcePositions.Add(position);
                }
                afterSetPosition?.Invoke();
            }
            return result;
        }

        public Errors GetError() => inner.GetError();
    }

    private readonly record struct ScheduledVoiceReservation(long StartBytes, bool Resumed);

    private sealed class GatedStoppingBmsAutoPlayer(
        Ribbit.BMS.BMSFile bms,
        IBassScheduledMixerNativeBoundary native,
        TaskCompletionSource stopping,
        ManualResetEventSlim releaseStopping) : BMSAutoPlayer(bms, native)
    {
        protected override void OnPlaybackStopping()
        {
            stopping.TrySetResult();
            releaseStopping.Wait();
            base.OnPlaybackStopping();
        }
    }

    private sealed class RealtimeTestPlayerSettingsGateway : IPlayerSettingsGateway
    {
        public PlayerSettingsSnapshot CaptureSnapshot() => new(
            AudioDriver.NullDevice,
            string.Empty,
            string.Empty,
            SampleRate.AUTO,
            SampleFormat.AUTO,
            0f,
            false,
            50,
            new PlayerResolution(800, 600),
            false,
            default);

        public void UpdateWindowPlacement(WindowPlacement windowPlacement)
        {
        }
    }

    private sealed class RealtimeTestPlaybackRuntime : IAudioPlaybackRuntime
    {
        public Task WaitForOutputReadyAsync() => Task.CompletedTask;

        public AudioPlaybackInitializationResult Initialize(PlayerSettingsSnapshot settings) => new(
            settings.PlayerDriver,
            settings.PlayerDevice,
            settings.PlayerDeviceName,
            settings.PlayerSampleRate,
            settings.PlayerFormat,
            settings.PlayerBufferSize,
            settings.PlayerWASAPIParam,
            settings.PlayerVolume,
            AudioDriver.NullDevice,
            string.Empty,
            string.Empty,
            SampleRate.SAMPLE_RATE_48000Hz,
            SampleFormat.SAMPLE_FLOAT_32BIT,
            SampleFormat.UNKNOWN,
            2,
            0d,
            string.Empty,
            isSilentFallback: false);

        public int CurrentVoices => 0;

        public int MaxVoices => 0;

        public void ClearMaxVoices()
        {
        }

        public void SetVolume(int volume)
        {
        }

        public void Free()
        {
        }
    }

    private static IEnumerable<Exception> GetExceptionChain(Exception exception)
    {
        yield return exception;
        if (exception is AggregateException aggregate)
        {
            foreach (Exception inner in aggregate.InnerExceptions)
            {
                foreach (Exception nested in GetExceptionChain(inner))
                {
                    yield return nested;
                }
            }
        }
        else if (exception.InnerException is Exception inner)
        {
            foreach (Exception nested in GetExceptionChain(inner))
            {
                yield return nested;
            }
        }
    }

    private static float ReadFloatSample(AudioTestWaveFile wave, int frame, int channel)
    {
        int sampleIndex = checked(frame * wave.Channels + channel);
        int offset = checked(wave.DataOffset + sampleIndex * sizeof(float));
        int bits = BinaryPrimitives.ReadInt32LittleEndian(wave.Bytes.AsSpan(offset, sizeof(float)));
        return BitConverter.Int32BitsToSingle(bits);
    }

    private static void WriteChart(string path, string eventLines) =>
        File.WriteAllText(
            path,
            "#PLAYER 1\n#TITLE realtime frame fixture\n#ARTIST test\n#BPM 120\n"
                + eventLines,
            Encoding.ASCII);

    private static void CaptureCleanup(ref ExceptionDispatchInfo? primaryFailure, Action cleanup)
    {
        try
        {
            cleanup();
        }
        catch (Exception exception)
        {
            primaryFailure ??= ExceptionDispatchInfo.Capture(exception);
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly TestWorkspace workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        private string path => workspace.RootDirectory;


        internal string File(string name) => Path.Combine(path, name);

        public void Dispose() => workspace.Dispose();
    }
}
