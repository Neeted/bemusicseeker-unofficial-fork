using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using ManagedBass;
using ManagedBass.Mix;
using Ribbit.BMS;
using Ribbit.Media;
using Ribbit.Media.Audio;

namespace BeMusicSeeker.Tests;

/// <summary>共有BASS null-device graphの音声負荷を一定仕事量で測定します。</summary>
[TestClass]
[DoNotParallelize]
public sealed class AudioMixerPerformanceTests
{
    private const ChannelAttribute MixerThreadsAttribute = (ChannelAttribute)0x15001;

    public TestContext TestContext { get; set; } = null!;

    /// <summary>
    /// 短曲・多数keysound・長音の一定frame数を実native graphで処理し、音源読込みからplayer解放までの時間とmanaged割当を同じ条件で記録する。
    /// </summary>
    /// <remarks>本番の実BASS/BASSmix・無音機器graphを使う明示性能測定。共有native sessionと静的音声設定の所有のため非並列とし、生成・初期化を測定外へ保つ。固定時間の合否は設けない。</remarks>
    [TestMethod]
    [TestCategory("Suite.audio")]
    public void SyntheticAudioWorkloads_ReportLoadRenderWallTimeAndManagedAllocation()
    {
        PerformanceWorkload[] workloads =
        [
            new("short-song", 8, 12000),
            new("many-keysounds", 128, 4800),
            new("long-track", 1, 48000L * 120)
        ];

        foreach (PerformanceWorkload workload in workloads)
        {
            var waves = new List<AudioMixerSignalFixture.TemporaryFloatWave>(workload.SourceCount);
            try
            {
                for (int sourceIndex = 0; sourceIndex < workload.SourceCount; sourceIndex++)
                {
                    float value = 0.0625f + (sourceIndex % 4) * 0.0078125f;
                    waves.Add(AudioMixerSignalFixture.TemporaryFloatWave.Create(
                        48000,
                        workload.FramesPerSource,
                        _ => value));
                }

                using var graph = AudioMixerSignalFixture.NativeAudioGraph.Start(48000);
                float actualNativeMixerThreads = ReadNativeMixerThreadCount(graph);
                Assert.AreEqual(1f, actualNativeMixerThreads);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                long allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
                var stopwatch = Stopwatch.StartNew();
                foreach (AudioMixerSignalFixture.TemporaryFloatWave wave in waves)
                {
                    graph.CreatePlayer(wave.Path).Play();
                }
                graph.DiscardFramesExactly(workload.FramesPerSource);
                graph.DisposePlayers();
                stopwatch.Stop();
                long allocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;

                TestContext.WriteLine(
                    $"{workload.Name}: sources={workload.SourceCount}, sourceRate=48000, framesPerSource={workload.FramesPerSource}, outputRate=48000, renderedFrames={workload.FramesPerSource}, actualNativeMixerThreads={actualNativeMixerThreads}, threadCountSource=Renderer.Channel native readback, readbackIncludedInMeasurement=false, elapsedMs={stopwatch.Elapsed.TotalMilliseconds:F3}, managedAllocatedBytes={allocatedBytes}, playerCleanupIncluded=true, waveGenerationIncluded=false, nullDeviceStartupIncluded=false, baselineRecorded=false, compareOnSameMachineAndConfiguration=true.");
            }
            finally
            {
                foreach (AudioMixerSignalFixture.TemporaryFloatWave wave in waves)
                {
                    wave.Dispose();
                }
            }
        }
    }

    /// <summary>
    /// 44.1/48kHz各64音源を既定SRCで192kHzへ実取得し、無音warmup後の読込み・発音・全frame取得・player解放を各反復で記録する。
    /// </summary>
    /// <remarks>本番の実BASS/BASSmix・無音機器graphを使う明示性能測定。共有native sessionと静的音声設定の所有のため非並列とし、生成・初期化を測定外へ保つ。固定時間の合否は設けない。</remarks>
    [TestMethod]
    [TestCategory("Suite.audio")]
    public void MixedRateManyVoiceDefaultSrcWorkload_ReportsColdLoadPlayRenderAndCleanup()
    {
        const int sourcesPerRate = 64;
        const int sourceDurationSeconds = 2;
        const int outputRate = 192000;
        const int pullFrames = 256;
        const int repetitions = 3;
        const int sampleRateConversionQuality = AudioResamplingQuality.Default;
#if DEBUG
        const string buildConfiguration = "Debug";
#else
        const string buildConfiguration = "Release";
#endif
        long renderedFramesPerRepetition = checked((long)outputRate * sourceDurationSeconds);
        var waves = new List<AudioMixerSignalFixture.TemporaryFloatWave>(sourcesPerRate * 2);
        double[] loadMilliseconds = new double[repetitions];
        double[] playMilliseconds = new double[repetitions];
        double[] renderMilliseconds = new double[repetitions];
        double[] cleanupMilliseconds = new double[repetitions];
        double[] totalMilliseconds = new double[repetitions];
        long[] managedAllocatedBytes = new long[repetitions];

        try
        {
            for (int sourceIndex = 0; sourceIndex < sourcesPerRate * 2; sourceIndex++)
            {
                int sourceRate = sourceIndex < sourcesPerRate ? 44100 : 48000;
                int toneIndex = sourceIndex % sourcesPerRate;
                int frequency = 440 + (toneIndex % 12) * 110;
                long sourceFrames = checked((long)sourceRate * sourceDurationSeconds);
                waves.Add(AudioMixerSignalFixture.TemporaryFloatWave.Create(
                    sourceRate,
                    sourceFrames,
                    frame => (float)(0.125d * Math.Sin(2d * Math.PI * frequency * frame / sourceRate))));
            }

            TestContext.WriteLine(
                $"condition: machine={Environment.MachineName}, os={Environment.OSVersion.VersionString}, runtime={RuntimeInformation.FrameworkDescription}, configuration={buildConfiguration}, processors={Environment.ProcessorCount}, bass={Bass.Version}, bassmix={BassMix.Version}, sourceRates=44100,48000, outputRate={outputRate}, sourcesPerRate={sourcesPerRate}, sourceDurationSeconds={sourceDurationSeconds}, voices={waves.Count}, pullFrames={pullFrames}, srcQuality={sampleRateConversionQuality}, renderedFramesPerRepetition={renderedFramesPerRepetition}, repetitions={repetitions}, threadCountObservation=actual native Renderer.Channel readback per repetition, warmupPulls=1, warmupFrames={pullFrames}, warmupSignal=silence, warmupSourcesActive=false, srcWarmup=false, waveGenerationIncluded=false, nativeStartupIncluded=false, bufferAllocationIncluded=false, sessionCleanupIncluded=false.");

            for (int repetition = 0; repetition < repetitions; repetition++)
            {
                using var graph = AudioMixerSignalFixture.NativeAudioGraph.Start(outputRate);
                Assert.AreEqual(sampleRateConversionQuality, graph.SampleRateConversionQuality);
                float actualNativeMixerThreads = ReadNativeMixerThreadCount(graph);
                Assert.AreEqual(1f, actualNativeMixerThreads);
                TestContext.WriteLine(
                    $"repetition={repetition + 1}: actualNativeMixerThreads={actualNativeMixerThreads}, source=Renderer.Channel native readback, readbackIncludedInMeasurement=false.");
                float[] warmupPcm = graph.ReadFrames(pullFrames);
                foreach (float sample in warmupPcm)
                {
                    Assert.AreEqual(0f, sample, "The one pre-measurement pull must be silent with no sources active.");
                }

                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                var players = new List<BassAudioPlayer>(waves.Count);
                long allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
                var totalStopwatch = Stopwatch.StartNew();
                var phaseStopwatch = Stopwatch.StartNew();
                foreach (AudioMixerSignalFixture.TemporaryFloatWave wave in waves)
                {
                    players.Add(graph.CreatePlayer(wave.Path));
                }
                phaseStopwatch.Stop();
                loadMilliseconds[repetition] = phaseStopwatch.Elapsed.TotalMilliseconds;

                phaseStopwatch.Restart();
                foreach (BassAudioPlayer player in players)
                {
                    player.Play();
                }
                phaseStopwatch.Stop();
                playMilliseconds[repetition] = phaseStopwatch.Elapsed.TotalMilliseconds;

                phaseStopwatch.Restart();
                graph.DiscardFramesExactly(renderedFramesPerRepetition, pullFrames);
                phaseStopwatch.Stop();
                renderMilliseconds[repetition] = phaseStopwatch.Elapsed.TotalMilliseconds;

                phaseStopwatch.Restart();
                graph.DisposePlayers();
                phaseStopwatch.Stop();
                cleanupMilliseconds[repetition] = phaseStopwatch.Elapsed.TotalMilliseconds;
                totalStopwatch.Stop();
                long allocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
                totalMilliseconds[repetition] = totalStopwatch.Elapsed.TotalMilliseconds;
                managedAllocatedBytes[repetition] = allocatedBytes;
                TestContext.WriteLine(
                    $"repetition={repetition + 1}: loadMs={loadMilliseconds[repetition]:F3}, playMs={playMilliseconds[repetition]:F3}, renderMs={renderMilliseconds[repetition]:F3}, cleanupMs={cleanupMilliseconds[repetition]:F3}, totalMs={totalMilliseconds[repetition]:F3}, managedAllocatedBytes={managedAllocatedBytes[repetition]}, loadedSources={waves.Count}, playedVoices={waves.Count}, renderedFrames={renderedFramesPerRepetition}, playerCleanupIncluded=true.");
            }
        }
        finally
        {
            foreach (AudioMixerSignalFixture.TemporaryFloatWave wave in waves)
            {
                wave.Dispose();
            }
        }
    }

    /// <summary>
    /// 高密度の短長音・再発音・同一音源aliasを速度50の予約と、ピッチ・2系統音量を有効にした実tempo出力へ通し、aliasの音源共有・予約失敗なし・handle回収を確認しつつ処理分布を記録する。
    /// </summary>
    /// <remarks>本番の実BASS/BASSmix・無音機器graphを使う明示性能測定。共有native sessionと静的音声設定の所有のため非並列とし、生成・初期化を測定外へ保つ。固定時間の合否は設けない。</remarks>
    [TestMethod]
    [TestCategory("Suite.audio")]
    public void BmsRealtimeLookAheadWorkload_ReportsMarginTimingVoiceAndSharedPcmMetrics()
    {
        const int pullFrames = 1024;
        const int tempoPitch = -3;
        const int keyVolume = 75;
        const int bgmVolume = 65;
        SampleRate previousFrequency = BassAudioPlayer.Frequency;
        SampleFormat previousFormat = BassAudioPlayer.Format;
        float previousDefaultVolume = BassAudioPlayer.DefaultVolume;
        float previousDeviceVolume = BassAudioPlayer.DeviceVolume;
        bool previousDeviceMuted = BassAudioPlayer.IsDeviceMuted;
        BassAudioSession? ownedSession = null;
        BMSAutoPlayer? player = null;
        BmsRealtimeAudioScheduler? scheduler = null;
        BmsRealtimeAudioScheduler? tempoScheduler = null;
        int customMixer = 0;
        int originalMixer = 0;
        bool tempoChangeRequested = false;
        ExceptionDispatchInfo? failure = null;
        var directory = TestWorkspace.Create(TestRunDirectory.RootDirectory);

        try
        {
            BassAudioPlayer.Free();
            BassAudioRuntime.Shutdown();
            BassAudioPlayer.Frequency = SampleRate.SAMPLE_RATE_48000Hz;
            BassAudioPlayer.Format = SampleFormat.SAMPLE_FLOAT_32BIT;
            BassAudioWriter.InitializeOwnedSession(out BassAudioSession activeSession);
            ownedSession = activeSession;
            BassAudioPlayer.DefaultVolume = 1f;
            BassAudioPlayer.IsDeviceMuted = false;
            BassAudioPlayer.DeviceVolume = 1f;

            originalMixer = ownedSession.MixerHandle;
            using var shortWave = AudioMixerSignalFixture.TemporaryFloatWave.Create(48000, 240, _ => 0.0625f);
            using var longWave = AudioMixerSignalFixture.TemporaryFloatWave.Create(44100, 44100L * 2, _ => 0.03125f);
            using var mediumWave = AudioMixerSignalFixture.TemporaryFloatWave.Create(48000, 4800, _ => 0.125f);
            using var retriggerWave = AudioMixerSignalFixture.TemporaryFloatWave.Create(48000, 48000, _ => 0.015625f);
            File.Copy(shortWave.Path, directory.GetPath("short.wav"));
            File.Copy(longWave.Path, directory.GetPath("long.wav"));
            File.Copy(mediumWave.Path, directory.GetPath("medium.wav"));
            File.Copy(retriggerWave.Path, directory.GetPath("retrigger.wav"));

            string chartPath = directory.GetPath("performance-chart.bms");
            var chart = new StringBuilder(
                "#PLAYER 1\n#TITLE realtime schedule performance\n#BPM 120\n"
                + "#WAV01 short.wav\n#WAV02 long.wav\n#WAV03 medium.wav\n"
                + "#WAV04 retrigger.wav\n#WAV05 short.wav\n#WAV06 long.wav\n");
            string[] channels = ["01", "11", "12", "13", "21", "22"];
            int[][] patterns =
            [
                [1, 2, 3, 4, 5, 6],
                [4],
                [1, 5],
                [2, 6],
                [3, 4],
                // #01との重複を一部除き、元の発音数と時刻を保ったままBGMを作る。
                [1, 0, 3, 4, 0, 6]
            ];
            const int measureCount = 3;
            const int objectCount = 96;
            for (int measure = 0; measure < measureCount; measure++)
            {
                for (int channelIndex = 0; channelIndex < channels.Length; channelIndex++)
                {
                    chart.Append('#')
                        .Append(measure.ToString("D3"))
                        .Append(channels[channelIndex])
                        .Append(':')
                        .Append(BuildObjectLine(objectCount, patterns[channelIndex]))
                        .Append('\n');
                }
            }
            File.WriteAllText(chartPath, chart.ToString(), Encoding.ASCII);

            using (BassAudioOperationLease operation = BassAudioRuntime.EnterAudioOperation())
            {
                if (ownedSession.CoreDeviceIndex >= 0)
                {
                    Bass.CurrentDevice = ownedSession.CoreDeviceIndex;
                }
                customMixer = BassMix.CreateMixerStream(
                    48000,
                    8,
                    BassFlags.Float | BassFlags.Decode | BassFlags.MixerNonStop);
                if (customMixer == 0)
                {
                    Errors error = Bass.LastError;
                    Assert.Fail("Creating an eight-channel NullDevice decode mixer failed: " + error);
                }
            }

            const int realtimeMixerThreadCount = 1;
            float actualScheduledMixerThreadCount;
            var mixerThreadNative = new BassMixerThreadNativeBoundary();
            using (BassAudioOperationLease operation = BassAudioRuntime.EnterAudioOperation())
            {
                if (ownedSession.CoreDeviceIndex >= 0)
                {
                    Bass.CurrentDevice = ownedSession.CoreDeviceIndex;
                }
                BassMixerThreadConfigurator.SetAndConfirm(
                    customMixer,
                    mixerThreadNative,
                    realtimeMixerThreadCount);
                if (!mixerThreadNative.GetMixerThreadCount(customMixer, out actualScheduledMixerThreadCount))
                {
                    Errors error = mixerThreadNative.GetMixerThreadError();
                    Assert.Fail("Reading the scheduled NullDevice mixer thread count failed: " + error);
                }
            }
            Assert.AreEqual((float)realtimeMixerThreadCount, actualScheduledMixerThreadCount);

            ownedSession.MixerHandle = customMixer;
            player = new BMSAutoPlayer(new BMSFile(chartPath));
            player.LoadResources();
            Assert.AreEqual(48000, player.AudioSchedule.SampleRate);
            Assert.IsTrue(player.AudioSchedule.Events.Count > 1000);
            Assert.AreEqual(2, player.AudioSchedule.Events.Select(item => item.Role).Distinct().Count());
            Assert.AreSame(player.AudioResourcesByIndex[1]!.Audio, player.AudioResourcesByIndex[5]!.Audio);
            Assert.AreSame(player.AudioResourcesByIndex[2]!.Audio, player.AudioResourcesByIndex[6]!.Audio);

            BassAudioSession session = player.ResourceSession;
            int baselineOwnedHandleCount = session.OwnedStreamCount;
            session.ObserveCallbackPullSize(pullFrames);
            long sharedDecodedPcmBytes = player.AudioResourcesByIndex
                .Where(resource => resource != null)
                .GroupBy(resource => resource!.Path, StringComparer.OrdinalIgnoreCase)
                .Sum(group => group.First()!.Audio.PcmByteCount);
            long allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
            scheduler = new BmsRealtimeAudioScheduler(
                player.AudioSchedule,
                player.AudioResourcesByIndex,
                session,
                new BassMixerSourceNativeBoundary(),
                player.Duration,
                segmentStartSongFrame: 0,
                playbackRate: 50f,
                generation: 23,
                directVoices: player.DirectVoices);
            BmsScheduledAudioMixer scheduledMixer = scheduler.ScheduledMixerDiagnostics;

            var prepareDistribution = new List<long>();
            var commitDistribution = new List<long>();
            var nativeLockDistribution = new List<long>();
            long preparationTotal = scheduledMixer.PreparationTicks;
            long commitTotal = scheduledMixer.CommitTicks;
            long nativeLockTotal = scheduledMixer.NativeLockTicks;
            if (preparationTotal > 0)
            {
                prepareDistribution.Add(preparationTotal);
            }
            if (commitTotal > 0)
            {
                commitDistribution.Add(commitTotal);
            }
            if (nativeLockTotal > 0)
            {
                nativeLockDistribution.Add(nativeLockTotal);
            }

            int scheduledMixerHandle = session.MixerHandle;
            var renderer = new AudioPcmRenderer(scheduledMixerHandle, 48000, 8);
            int[] scheduledInputPullPattern = [31, 509, 97, 1703, 251, 2048];
            float[] pcm = new float[scheduledInputPullPattern.Max() * 8];
            int scheduledInputPullIndex = 0;
            int maximumTrackedHandleCount = baselineOwnedHandleCount;
            long durationSongFrames = AudioFrameMath.TimeToFrame(player.Duration, player.AudioSchedule.SampleRate);
            long renderedFrames = 0;
            long outerReservationTicks = 0;
            while (renderedFrames < durationSongFrames)
            {
                long before = Stopwatch.GetTimestamp();
                scheduler.TickWithoutNullOutputAdvance();
                outerReservationTicks += Stopwatch.GetTimestamp() - before;

                long preparationAfter = scheduledMixer.PreparationTicks;
                long commitAfter = scheduledMixer.CommitTicks;
                long nativeLockAfter = scheduledMixer.NativeLockTicks;
                if (preparationAfter > preparationTotal)
                {
                    prepareDistribution.Add(preparationAfter - preparationTotal);
                }
                if (commitAfter > commitTotal)
                {
                    commitDistribution.Add(commitAfter - commitTotal);
                }
                if (nativeLockAfter > nativeLockTotal)
                {
                    nativeLockDistribution.Add(nativeLockAfter - nativeLockTotal);
                }
                preparationTotal = preparationAfter;
                commitTotal = commitAfter;
                nativeLockTotal = nativeLockAfter;
                maximumTrackedHandleCount = Math.Max(maximumTrackedHandleCount, session.OwnedStreamCount);

                int requestedInputFrames = (int)Math.Min(
                    scheduledInputPullPattern[scheduledInputPullIndex++ % scheduledInputPullPattern.Length],
                    durationSongFrames - renderedFrames);
                AudioPcmReadResult read = renderer.ReadFrames(pcm, requestedInputFrames);
                renderedFrames += read.FramesRead;
                Assert.AreEqual(requestedInputFrames, read.FramesRead);
            }

            scheduler.TickWithoutNullOutputAdvance();

            long minimumMarginFrames = scheduledMixer.MinimumReservationMarginFrames;
            int maximumReservedVoices = scheduledMixer.MaximumReservedVoiceCount;
            int maximumActiveVoices = scheduledMixer.MaximumActiveVoiceCount;
            long preparedVoices = scheduledMixer.PreparedVoiceCount;
            int retiredVoices = scheduledMixer.RetiredVoiceCount;
            int preparationFailures = scheduledMixer.PreparationFailureCount;
            int commitFailures = scheduledMixer.CommitFailureCount;
            long maximumCommitTicks = scheduledMixer.MaxCommitTicks;
            long maximumNativeLockTicks = scheduledMixer.MaximumNativeLockTicks;
            long maximumTickIntervalTicks = scheduler.MaximumTickIntervalTicks;
            long maximumReservationTicks = scheduler.MaximumReservationTicks;
            int afterPlaybackHandleCount = session.OwnedStreamCount;

            Assert.IsTrue(minimumMarginFrames >= 0);
            Assert.IsTrue(scheduledMixer.ReservedLogicalVoiceCount > 1000);
            Assert.AreEqual(0, preparationFailures);
            Assert.AreEqual(0, commitFailures);
            Assert.IsFalse(session.HasCallbackOutputFailure);
            scheduler.Dispose();
            scheduler = null;
            long managedAllocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;

            ownedSession.MixerHandle = originalMixer;
            tempoChangeRequested = true;
            BassAudioPlayer.SetBmsTempoChange(50f, tempoPitch);
            int tempoOutputHandle = BassAudioPlayer.OutputMixerHandle;
            Assert.AreNotEqual(0, tempoOutputHandle);
            // 入力mixerを8channelから2channelへ戻したため、直接合成の表も同じ形式で作り直す。
            var tempoVoices = BmsDirectVoiceTable.Create(
                player.AudioSchedule, player.AudioResourcesByIndex, session);
            tempoScheduler = new BmsRealtimeAudioScheduler(
                player.AudioSchedule,
                player.AudioResourcesByIndex,
                session,
                new BassMixerSourceNativeBoundary(),
                player.Duration,
                segmentStartSongFrame: 0,
                playbackRate: 50f,
                generation: 24,
                directVoices: tempoVoices,
                pitch: tempoPitch,
                busVolumes: (keyVolume, bgmVolume));
            var tempoRenderer = new AudioPcmRenderer(tempoOutputHandle, 48000, 2);
            float[] tempoPcm = new float[pullFrames * 2];
            long tempoRenderedFrames = 0;
            long tempoInputFramesConsumed = 0;
            long maximumTempoExtraInputFrames = 0;
            var tempoTickTicks = new List<long>();
            var tempoWallWatch = Stopwatch.StartNew();
            long tempoFramesForDuration = checked((long)Math.Ceiling(durationSongFrames / 50d));
            long tempoAllocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
            while (tempoRenderedFrames < tempoFramesForDuration)
            {
                long tickStarted = Stopwatch.GetTimestamp();
                tempoScheduler.TickWithoutNullOutputAdvance();
                tempoTickTicks.Add(Stopwatch.GetTimestamp() - tickStarted);
                maximumTrackedHandleCount = Math.Max(maximumTrackedHandleCount, session.OwnedStreamCount);

                long mixerPositionBefore = GetMixerFrame(session, 2);
                int requestedTempoFrames = (int)Math.Min(pullFrames, tempoFramesForDuration - tempoRenderedFrames);
                AudioPcmReadResult read = tempoRenderer.ReadFrames(tempoPcm, requestedTempoFrames);
                long mixerPositionAfter = GetMixerFrame(session, 2);
                long consumed = mixerPositionAfter - mixerPositionBefore;
                tempoInputFramesConsumed += consumed;
                maximumTempoExtraInputFrames = Math.Max(maximumTempoExtraInputFrames, consumed - requestedTempoFrames * 50L);
                tempoRenderedFrames += read.FramesRead;
                Assert.AreEqual(requestedTempoFrames, read.FramesRead);
            }
            tempoScheduler.TickWithoutNullOutputAdvance();
            tempoWallWatch.Stop();
            long tempoManagedAllocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - tempoAllocatedBefore;
            tempoScheduler.Dispose();
            tempoScheduler = null;
            BassAudioPlayer.ResetTempoChange();
            tempoChangeRequested = false;
            int afterCleanupHandleCount = session.OwnedStreamCount;
            Assert.AreEqual(baselineOwnedHandleCount, afterCleanupHandleCount);

            TestContext.WriteLine(
                $"condition: workload=high-density-short-long-retrigger-alias, events={player.AudioSchedule.Events.Count}, measures={measureCount}, objectSlotsPerChannel={objectCount}, sourceRates=44100,48000, outputRate=48000, scheduledSongFrames={durationSongFrames}, scheduledInputChannels=8, actualScheduledMixerThreads={actualScheduledMixerThreadCount}, requestedRealtimeMixerThreads={realtimeMixerThreadCount}, actualTempoOutputChannels=2, playbackRateForLookAhead=50, tempoPhase=production-stereo-scheduler, tempoPitchSemitones={tempoPitch}, keyVolume={keyVolume}, bgmVolume={bgmVolume}, tempoOutputRendered=true, tempoOutputHandle={tempoOutputHandle}, tempoFramesForDuration={tempoFramesForDuration}, maximumTempoExtraInputFrames={maximumTempoExtraInputFrames}, tempoWallMs={tempoWallWatch.Elapsed.TotalMilliseconds:F3}, tempoReservationPerTick={DescribeDistribution(tempoTickTicks)}, tempoRenderedFrames={tempoRenderedFrames}, tempoInputFramesConsumed={tempoInputFramesConsumed}, tempoManagedAllocatedBytes={tempoManagedAllocatedBytes}, callbackPullFrames={pullFrames}, scheduledInputPullPattern={string.Join('+', scheduledInputPullPattern)}, sharedDecodedPcmBytes={sharedDecodedPcmBytes}, pcmCopiedPerVoiceBytes=0, FloatWaveSourceBackingPayloadPerMonoVoiceBytes={80 + sizeof(int)}, managedAllocatedBytes={managedAllocatedBytes}, managedAllocatedBytesPerPreparedVoice={(double)managedAllocatedBytes / preparedVoices:F2}, minimumReservationMarginFrames={minimumMarginFrames}, preparationCount={scheduledMixer.PreparationOperationCount}, preparationTicks={scheduledMixer.PreparationTicks}, preparationDistribution={DescribeDistribution(prepareDistribution)}, commitCount={scheduledMixer.CommitOperationCount}, commitTicks={scheduledMixer.CommitTicks}, commitDistribution={DescribeDistribution(commitDistribution)}, maximumCommitTicks={maximumCommitTicks}, nativeLockTicks={scheduledMixer.NativeLockTicks}, nativeLockDistribution={DescribeDistribution(nativeLockDistribution)}, maximumNativeLockTicks={maximumNativeLockTicks}, maximumReservationTickTicks={maximumReservationTicks}, maximumControlIntervalTicks={maximumTickIntervalTicks}, preparedNativeVoices={preparedVoices}, reservedLogicalVoices={scheduledMixer.ReservedLogicalVoiceCount}, directVoiceWaves={player.DirectVoices!.WaveCount}, retiredVoices={retiredVoices}, maximumReservedVoices={maximumReservedVoices}, maximumActiveVoices={maximumActiveVoices}, sessionTrackedHandlesBaseline={baselineOwnedHandleCount}, sessionTrackedHandlesPeak={maximumTrackedHandleCount}, sessionTrackedHandlesAfterPlayback={afterPlaybackHandleCount}, sessionTrackedHandlesAfterCleanup={afterCleanupHandleCount}, renderedFrames={renderedFrames}, preparationFailures={preparationFailures}, commitFailures={commitFailures}, callbackFailure={session.HasCallbackOutputFailure}, underruns=0 (reservation failures abort this measurement), timingSource=Stopwatch ticks, noFixedPerformanceThreshold=true.");
        }
        catch (Exception exception)
        {
            failure = ExceptionDispatchInfo.Capture(exception);
        }
        finally
        {
            if (tempoScheduler != null)
            {
                CaptureCleanup(ref failure, tempoScheduler.Dispose);
            }
            if (scheduler != null)
            {
                CaptureCleanup(ref failure, scheduler.Dispose);
            }
            if (tempoChangeRequested)
            {
                CaptureCleanup(ref failure, BassAudioPlayer.ResetTempoChange);
            }
            if (player != null)
            {
                CaptureCleanup(ref failure, player.DisposeAudioSourcesAfterUse);
            }
            if (ownedSession != null)
            {
                ownedSession.MixerHandle = originalMixer;
                if (customMixer != 0)
                {
                    CaptureCleanup(ref failure, () =>
                    {
                        using BassAudioOperationLease operation = BassAudioRuntime.EnterAudioOperation();
                        if (ownedSession.CoreDeviceIndex >= 0)
                        {
                            Bass.CurrentDevice = ownedSession.CoreDeviceIndex;
                        }
                        if (!Bass.StreamFree(customMixer))
                        {
                            Errors error = Bass.LastError;
                            throw new InvalidOperationException("Releasing the benchmark mixer failed: " + error);
                        }
                    });
                }
            }
            CaptureCleanup(ref failure, () =>
            {
                if (!BassAudioWriter.TryReleaseEncoder())
                {
                    throw new InvalidOperationException("The benchmark encoder did not release.");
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
                    throw new InvalidOperationException("The benchmark audio session did not release.");
                }
            });
            CaptureCleanup(ref failure, BassAudioRuntime.Shutdown);
            CaptureCleanup(ref failure, () => BassAudioPlayer.IsDeviceMuted = previousDeviceMuted);
            CaptureCleanup(ref failure, () => BassAudioPlayer.DeviceVolume = previousDeviceVolume);
            CaptureCleanup(ref failure, () => BassAudioPlayer.DefaultVolume = previousDefaultVolume);
            CaptureCleanup(ref failure, () => BassAudioPlayer.Frequency = previousFrequency);
            CaptureCleanup(ref failure, () => BassAudioPlayer.Format = previousFormat);
            // native回収に失敗したときは入力領域を成功回収として消さず、診断に残します。
            if (failure != null) { directory.PreserveArtifacts(); }
            CaptureCleanup(ref failure, directory.Dispose);
        }

        failure?.Throw();
    }

    /// <summary>
    /// 1フレーム音源に16個の64フレーム音源が重なる高密度譜面で、論理発音の総数と同時数、予約一回の最大ブロック数を照合し、合成時間と予約時間を記録する。
    /// </summary>
    /// <remarks>本番の実BASS/BASSmix・無音機器graphを使う明示性能測定。譜面は小節ごとに1920frame・1 slot 1frameで構成する。共有native sessionと静的音声設定の所有のため非並列とし、固定時間の合否は設けない。</remarks>
    [TestMethod]
    [TestCategory("Suite.audio")]
    public void DenseShortVoiceWorkload_ReportsWriterSynthesisReservationAndVoiceCounts()
    {
        const int measureFrames = 1920;
        const int measureCount = 100;
        const int blockVoices = 16;
        const int blockFrames = 64;
        const int expectedEventCount = measureCount * (measureFrames + blockVoices * (measureFrames / blockFrames));
        const int pullFrames = 1024;
        SampleRate previousFrequency = BassAudioPlayer.Frequency;
        SampleFormat previousFormat = BassAudioPlayer.Format;
        float previousDefaultVolume = BassAudioPlayer.DefaultVolume;
        float previousDeviceVolume = BassAudioPlayer.DeviceVolume;
        bool previousDeviceMuted = BassAudioPlayer.IsDeviceMuted;
        BassAudioSession? ownedSession = null;
        ExceptionDispatchInfo? failure = null;
        var directory = TestWorkspace.Create(TestRunDirectory.RootDirectory);

        try
        {
            BassAudioPlayer.Free();
            BassAudioRuntime.Shutdown();
            BassAudioPlayer.Frequency = SampleRate.SAMPLE_RATE_48000Hz;
            BassAudioPlayer.Format = SampleFormat.SAMPLE_FLOAT_32BIT;
            BassAudioWriter.InitializeOwnedSession(out BassAudioSession activeSession);
            ownedSession = activeSession;
            BassAudioPlayer.DefaultVolume = 1f;
            BassAudioPlayer.IsDeviceMuted = false;
            BassAudioPlayer.DeviceVolume = 1f;

            using var oneWave = AudioMixerSignalFixture.TemporaryFloatWave.Create(48000, 1, _ => 0.0625f);
            using var blockWave = AudioMixerSignalFixture.TemporaryFloatWave.Create(48000, blockFrames, frame => (frame + 1) / 4096f);
            File.Copy(oneWave.Path, directory.GetPath("one.wav"));
            File.Copy(blockWave.Path, directory.GetPath("block.wav"));
            const string digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
            string Index(int value) => new([digits[value / 36], digits[value % 36]]);
            var chart = new StringBuilder("#PLAYER 1\n#TITLE dense short voices\n#BPM 120\n#WAV01 one.wav\n");
            for (int voice = 0; voice < blockVoices; voice++)
            {
                chart.Append("#WAV").Append(Index(voice + 2)).Append(" block.wav\n");
            }
            string[] keyChannels = ["11", "12", "13", "14", "15", "16", "18", "19"];
            string oneLine = string.Concat(Enumerable.Repeat("01", measureFrames));
            for (int measure = 0; measure < measureCount; measure++)
            {
                string number = measure.ToString("D3");
                chart.Append('#').Append(number).Append("02:0.02\n");
                chart.Append('#').Append(number).Append("01:").Append(oneLine).Append('\n');
                for (int voice = 0; voice < blockVoices; voice++)
                {
                    string[] slots = new string[measureFrames];
                    Array.Fill(slots, "00");
                    for (int frame = voice * 4; frame < measureFrames; frame += blockFrames)
                    {
                        slots[frame] = Index(voice + 2);
                    }
                    string channel = voice < keyChannels.Length ? keyChannels[voice] : "01";
                    chart.Append('#').Append(number).Append(channel).Append(':').Append(string.Concat(slots)).Append('\n');
                }
            }
            string chartPath = directory.GetPath("dense.bms");
            File.WriteAllText(chartPath, chart.ToString(), Encoding.ASCII);

            var loadWatch = Stopwatch.StartNew();
            using var writer = new BMSAutoPlayWriter(new BMSFile(chartPath));
            writer.LoadResources();
            loadWatch.Stop();
            int eventCount = writer.AudioSchedule.Events.Count;
            Assert.AreEqual(expectedEventCount, eventCount);
            int waveCount = writer.DirectVoices!.WaveCount;
            var writeWatch = Stopwatch.StartNew();
            writer.Write(EncoderType.WAVE, 0.4f, directory.GetPath("dense-output"), BMSAutoPlayWriter.Normalization.NONE);
            writeWatch.Stop();
            writer.DisposeAudioSourcesAfterUse();

            using var player = new BMSAutoPlayer(new BMSFile(chartPath));
            player.LoadResources();
            BassAudioSession session = player.ResourceSession;
            int baselineHandles = session.OwnedStreamCount;
            session.SetCallbackOutputPaused(true);
            session.ObserveCallbackPullSize(pullFrames);
            BassAudioPlayer.SetBmsTempoChange(1f);
            var renderer = new AudioPcmRenderer(session.MixerHandle, 48000, 2);
            float[] pcm = new float[pullFrames * 2];
            long durationFrames = AudioFrameMath.TimeToFrame(player.Duration, 48000);
            Assert.AreEqual(2, player.AudioSchedule.Events.Select(item => item.Role).Distinct().Count());
            var tickTicks = new List<long>();
            int maximumReserved;
            int maximumBlocksPerReservation;
            int maximumActive;
            long reservedLogical;
            using (var scheduler = new BmsRealtimeAudioScheduler(
                       player.AudioSchedule, player.AudioResourcesByIndex, session, new BassMixerSourceNativeBoundary(),
                       player.Duration, segmentStartSongFrame: 0, playbackRate: 1f, generation: 31,
                       directVoices: player.DirectVoices, busVolumes: (75, 65)))
            {
                long rendered = 0;
                while (rendered < durationFrames)
                {
                    long before = Stopwatch.GetTimestamp();
                    scheduler.TickWithoutNullOutputAdvance();
                    tickTicks.Add(Stopwatch.GetTimestamp() - before);
                    int frames = (int)Math.Min(pullFrames, durationFrames - rendered);
                    Assert.AreEqual(frames, renderer.ReadFrames(pcm, frames).FramesRead);
                    rendered += frames;
                }
                BmsScheduledAudioMixer mixer = scheduler.ScheduledMixerDiagnostics;
                maximumReserved = mixer.MaximumReservedVoiceCount;
                maximumBlocksPerReservation = mixer.MaximumPreparedVoiceCount;
                maximumActive = mixer.MaximumActiveVoiceCount;
                reservedLogical = mixer.ReservedLogicalVoiceCount;
                Assert.AreEqual(0, mixer.PreparationFailureCount);
                Assert.AreEqual(0, mixer.CommitFailureCount);
            }
            Assert.IsFalse(session.HasCallbackOutputFailure);
            Assert.AreEqual(baselineHandles, session.OwnedStreamCount);
            Assert.AreEqual((long)expectedEventCount, reservedLogical, "各短音を論理発音として一回ずつ予約します。");
            Assert.AreEqual(blockVoices + 1, maximumActive,
                "各64フレーム音源が途切れず一つずつ続き、同じ位置に1フレーム音源が重なります。");
            Assert.AreEqual(2, maximumBlocksPerReservation,
                "この短音だけの譜面で一回に準備するブロックは各バス一つまでです。");

            TestContext.WriteLine(
                $"condition: workload=dense-short-voice-direct-mix, events={eventCount}, songFrames={durationFrames}, measures={measureCount}, measureFrames={measureFrames}, oneFrameSourceEveryFrame=true, keyBlockSources={keyChannels.Length}, bgmBlockSources={blockVoices - keyChannels.Length}, keyVolume=75, bgmVolume=65, overlappingBlockSources={blockVoices}x{blockFrames}frames, outputRate=48000, directVoiceWaves={waveCount}, tableBuildAndLoadMs={loadWatch.Elapsed.TotalMilliseconds:F3}, writerSynthesisAndWriteMs={writeWatch.Elapsed.TotalMilliseconds:F3}, tickCount={tickTicks.Count}, reservationPerTick={DescribeDistribution(tickTicks)}, maximumNativeVoices={maximumReserved}, maximumBlocksPerReservation={maximumBlocksPerReservation}, maximumLogicalVoices={maximumActive}, reservedLogicalVoices={reservedLogical}, pullFrames={pullFrames}, timingSource=Stopwatch ticks, noFixedPerformanceThreshold=true.");
        }
        catch (Exception exception)
        {
            failure = ExceptionDispatchInfo.Capture(exception);
        }
        finally
        {
            CaptureCleanup(ref failure, BassAudioPlayer.ResetTempoChange);
            CaptureCleanup(ref failure, () =>
            {
                if (!BassAudioWriter.TryReleaseEncoder())
                {
                    throw new InvalidOperationException("The benchmark encoder did not release.");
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
                    throw new InvalidOperationException("The benchmark audio session did not release.");
                }
            });
            CaptureCleanup(ref failure, BassAudioRuntime.Shutdown);
            CaptureCleanup(ref failure, () => BassAudioPlayer.IsDeviceMuted = previousDeviceMuted);
            CaptureCleanup(ref failure, () => BassAudioPlayer.DeviceVolume = previousDeviceVolume);
            CaptureCleanup(ref failure, () => BassAudioPlayer.DefaultVolume = previousDefaultVolume);
            CaptureCleanup(ref failure, () => BassAudioPlayer.Frequency = previousFrequency);
            CaptureCleanup(ref failure, () => BassAudioPlayer.Format = previousFormat);
            if (failure != null) { directory.PreserveArtifacts(); }
            CaptureCleanup(ref failure, directory.Dispose);
        }

        failure?.Throw();
    }

    /// <summary>
    /// 既定SRCの全rate・正弦・alias条件で有限PCMと有限の投影値を記録し、測定の欠落や非有限出力を検出する。品質の大小を新たな合否基準にしない。
    /// </summary>
    /// <remarks>本番の実BASS/BASSmix・無音機器graphを使う明示性能測定。共有native sessionと静的音声設定の所有のため非並列とし、生成・初期化を測定外へ保つ。固定時間の合否は設けない。</remarks>
    [TestMethod]
    [TestCategory("Suite.audio")]
    public void DefaultSrcFrequencyResponse_RecordsAllThirtyFiveConditions()
    {
        const int quality = AudioResamplingQuality.Default;
        const double inputAmplitude = 0.5d;
        (int SourceRate, int OutputRate)[] ratePairs =
        [
            (44100, 48000),
            (48000, 44100),
            (48000, 96000),
            (96000, 48000),
            (44100, 192000),
            (48000, 192000),
            (44100, 384000),
            (48000, 384000)
        ];
        int[] toneFrequencies = [1000, 5000, 10000, 18000];
        int conditionCount = 0;

        foreach ((int sourceRate, int outputRate) in ratePairs)
        {
            using var graph = AudioMixerSignalFixture.NativeAudioGraph.Start(outputRate, quality);
            Assert.AreEqual(quality, graph.SampleRateConversionQuality);
            float actualNativeMixerThreads = ReadNativeMixerThreadCount(graph);
            Assert.AreEqual(1f, actualNativeMixerThreads);
            foreach (int frequency in toneFrequencies)
            {
                RecordDefaultSrcFrequencyResponse(
                    graph,
                    sourceRate,
                    outputRate,
                    frequency,
                    frequency,
                    actualNativeMixerThreads,
                    inputAmplitude);
                conditionCount++;
            }
        }

        using (var graph = AudioMixerSignalFixture.NativeAudioGraph.Start(48000, quality))
        {
            Assert.AreEqual(quality, graph.SampleRateConversionQuality);
            float actualNativeMixerThreads = ReadNativeMixerThreadCount(graph);
            Assert.AreEqual(1f, actualNativeMixerThreads);
            (int InputFrequency, int AliasFrequency)[] aliases =
            [
                (30000, 18000),
                (36000, 12000),
                (42000, 6000)
            ];
            foreach ((int inputFrequency, int aliasFrequency) in aliases)
            {
                RecordDefaultSrcFrequencyResponse(
                    graph,
                    sourceRate: 96000,
                    outputRate: 48000,
                    inputFrequency,
                    aliasFrequency,
                    actualNativeMixerThreads,
                    inputAmplitude);
                conditionCount++;
            }
        }

        Assert.AreEqual(35, conditionCount, "Every SRC2 frequency condition must produce a diagnostic record.");
    }

    private void RecordDefaultSrcFrequencyResponse(
        AudioMixerSignalFixture.NativeAudioGraph graph,
        int sourceRate,
        int outputRate,
        int inputFrequency,
        int observedFrequency,
        float actualNativeMixerThreads,
        double inputAmplitude)
    {
        long sourceFrames = sourceRate;
        int requestedOutputFrames = CeilingOutputFrames(sourceRate, outputRate, sourceFrames);
        int measuredStartFrame = outputRate / 4;
        int measuredFrameCount = outputRate / 2;
        using var wave = AudioMixerSignalFixture.TemporaryFloatWave.Create(
            sourceRate,
            sourceFrames,
            frame => (float)(inputAmplitude * Math.Sin(2d * Math.PI * inputFrequency * frame / sourceRate)));
        BassAudioPlayer player = graph.CreatePlayer(wave.Path);

        try
        {
            player.Play();
            float[] pcm = graph.ReadFrames(requestedOutputFrames);
            Assert.AreEqual(checked(requestedOutputFrames * 2), pcm.Length);
            foreach (float sample in pcm)
            {
                Assert.IsTrue(float.IsFinite(sample), "SRC output PCM must be finite.");
            }

            (double sineAmplitude, double cosineAmplitude) = AudioMixerSignalFixture.MeasureProjectedComponents(
                pcm,
                outputRate,
                observedFrequency,
                measuredStartFrame,
                measuredFrameCount);
            double measuredAmplitude = Math.Sqrt(
                sineAmplitude * sineAmplitude + cosineAmplitude * cosineAmplitude);
            double signedLevelDb = 20d * Math.Log10(measuredAmplitude / inputAmplitude);
            Assert.IsTrue(double.IsFinite(sineAmplitude));
            Assert.IsTrue(double.IsFinite(cosineAmplitude));
            Assert.IsTrue(double.IsFinite(measuredAmplitude));
            Assert.IsTrue(double.IsFinite(signedLevelDb));

            TestContext.WriteLine(
                $"srcQuality={graph.SampleRateConversionQuality}, sourceRate={sourceRate}, outputRate={outputRate}, inputFrequency={inputFrequency}, observedFrequency={observedFrequency}, inputAmplitude={inputAmplitude:G9}, sineProjection={sineAmplitude:G9}, cosineProjection={cosineAmplitude:G9}, measuredAmplitude={measuredAmplitude:G9}, signedLevelDb={signedLevelDb:F6}, requestedOutputFrames={requestedOutputFrames}, measuredStartFrame={measuredStartFrame}, measuredFrameCount={measuredFrameCount}, actualNativeMixerThreads={actualNativeMixerThreads}, threadCountSource=Renderer.Channel native readback, readbackIncludedInMeasurement=false, bass={Bass.Version}, bassmix={BassMix.Version}.");
        }
        finally
        {
            graph.DisposePlayer(player);
        }
    }

    private static int CeilingOutputFrames(int sourceRate, int outputRate, long sourceFrames)
    {
        long scaledFrames = checked(sourceFrames * outputRate);
        return checked((int)(scaledFrames / sourceRate
            + (scaledFrames % sourceRate == 0 ? 0 : 1)));
    }

    private static float ReadNativeMixerThreadCount(AudioMixerSignalFixture.NativeAudioGraph graph)
    {
        if (!Bass.ChannelGetAttribute(
                graph.Renderer.Channel,
                MixerThreadsAttribute,
                out float actualNativeMixerThreads))
        {
            Errors error = Bass.LastError;
            Assert.Fail("Reading the NullDevice mixer thread count failed: " + error);
        }

        return actualNativeMixerThreads;
    }

    private static long GetMixerFrame(BassAudioSession session, int channelCount)
    {
        using BassAudioOperationLease operation = BassAudioRuntime.EnterAudioOperation();
        if (session.CoreDeviceIndex >= 0)
        {
            Bass.CurrentDevice = session.CoreDeviceIndex;
        }
        long positionBytes = Bass.ChannelGetPosition(session.MixerHandle, PositionFlags.Bytes);
        if (positionBytes < 0)
        {
            Errors error = Bass.LastError;
            throw new InvalidOperationException("Reading the BMS input mixer position failed: " + error);
        }
        int bytesPerFrame = checked(channelCount * sizeof(float));
        if (positionBytes % bytesPerFrame != 0)
        {
            throw new InvalidOperationException("The BMS input mixer position was not frame aligned.");
        }
        return positionBytes / bytesPerFrame;
    }

    private static string BuildObjectLine(int objectCount, IReadOnlyList<int> pattern)
    {
        var value = new StringBuilder(checked(objectCount * 2));
        for (int objectIndex = 0; objectIndex < objectCount; objectIndex++)
        {
            value.Append(pattern[objectIndex % pattern.Count].ToString("D2"));
        }
        return value.ToString();
    }

    private static string DescribeDistribution(IReadOnlyCollection<long> stopwatchTicks)
    {
        if (stopwatchTicks.Count == 0)
        {
            return "count=0";
        }

        long[] ordered = stopwatchTicks.Order().ToArray();
        int medianIndex = (ordered.Length - 1) / 2;
        int percentile95Index = Math.Max(0, checked((int)Math.Ceiling(ordered.Length * 0.95d) - 1));
        return "count=" + ordered.Length
            + ",minMs=" + TimeSpan.FromSeconds((double)ordered[0] / Stopwatch.Frequency).TotalMilliseconds.ToString("F3")
            + ",p50Ms=" + TimeSpan.FromSeconds((double)ordered[medianIndex] / Stopwatch.Frequency).TotalMilliseconds.ToString("F3")
            + ",p95Ms=" + TimeSpan.FromSeconds((double)ordered[percentile95Index] / Stopwatch.Frequency).TotalMilliseconds.ToString("F3")
            + ",maxMs=" + TimeSpan.FromSeconds((double)ordered[^1] / Stopwatch.Frequency).TotalMilliseconds.ToString("F3");
    }

    private static void CaptureCleanup(ref ExceptionDispatchInfo? primaryFailure, Action cleanup)
    {
        try
        {
            cleanup();
        }
        catch (Exception exception)
        {
            primaryFailure = primaryFailure == null
                ? ExceptionDispatchInfo.Capture(exception)
                : ExceptionDispatchInfo.Capture(new AggregateException(primaryFailure.SourceException, exception));
        }
    }

    private readonly record struct PerformanceWorkload(string Name, int SourceCount, long FramesPerSource);
}
