using System.Diagnostics;
using System.IO;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using ManagedBass;
using Ribbit.BMS;
using Ribbit.Media;
using Ribbit.Media.Audio;

namespace BeMusicSeeker.Tests;

[TestClass]
[DoNotParallelize]
public sealed class NullOutputPlaybackRuntimeTests
{
    private readonly BeMusicSeeker.Properties.Settings settings = TestSettingsFactory.CreateIsolatedSettings();
    private TestWorkspace? workspace;
    private NullOutputPlaybackRuntime? runtime;
    private InternalBMSAutoPlayerSoundOnly? internalPlayer;
    private BassAudioSession? rawSession;
    private SampleRate previousRate;
    private SampleFormat previousFormat;
    private float previousGain;
    private float previousVolume;
    private bool previousMute;

    [TestInitialize]
    public void Initialize()
    {
        previousRate = BassAudioPlayer.Frequency;
        previousFormat = BassAudioPlayer.Format;
        previousGain = BassAudioPlayer.DefaultVolume;
        previousVolume = BassAudioPlayer.DeviceVolume;
        previousMute = BassAudioPlayer.IsDeviceMuted;
        workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        BassAudioPlayer.Free();
        BassAudioRuntime.Shutdown();
        BassAudioPlayer.DefaultVolume = 1f;
        BassAudioPlayer.Frequency = SampleRate.SAMPLE_RATE_44100Hz;
        settings.PlayerSampleRate = SampleRate.SAMPLE_RATE_48000Hz;
        settings.PlayerResamplingQuality = 5;
        settings.uBMplayVolume = 25;
        runtime = new NullOutputPlaybackRuntime();
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        var failures = new List<Exception>();
        if (internalPlayer != null)
        {
            try { await internalPlayer.CloseAsync(); }
            catch (Exception failure) { failures.Add(failure); }
        }
        void Attempt(Action action)
        {
            try { action(); }
            catch (Exception failure) { failures.Add(failure); }
        }
        Attempt(() => runtime?.Free());
        Attempt(() =>
        {
            if (rawSession != null && !BassAudioPlayer.Free(rawSession))
            {
                throw new InvalidOperationException("The raw fixture session was not released.");
            }
        });
        Attempt(BassAudioRuntime.Shutdown);
        Attempt(() => BassAudioPlayer.Frequency = previousRate);
        Attempt(() => BassAudioPlayer.Format = previousFormat);
        Attempt(() => BassAudioPlayer.DefaultVolume = previousGain);
        Attempt(() => BassAudioPlayer.DeviceVolume = previousVolume);
        Attempt(() => BassAudioPlayer.IsDeviceMuted = previousMute);
        Attempt(() => workspace?.Dispose());
        if (failures.Count != 0) { throw new AggregateException(failures); }
    }

    /// <summary>初回実readの未完了、正常無音の成功、同session一回取得、新sessionでの再観測を実DLLで確認します。</summary>
    [TestMethod]
    public async Task Ready_JoinsOneRealPullAndDoesNotReuseItAfterSessionReplacement()
    {
        NullOutputPlaybackRuntime output = Output;
        AudioPlaybackInitializationResult result = output.Initialize(Snapshot);
        Assert.AreEqual(settings.PlayerSampleRate, result.ActualRate);
        Assert.IsFalse(result.IsSilentFallback);
        Assert.IsFalse(result.FallbackOccurred);
        BassAudioSession first = Session;
        using var release = new ManualResetEventSlim();
        TaskCompletionSource entered = Signal();
        var native = new ObservedPcmNative(() => { entered.TrySetResult(); release.Wait(); });
        InstallRenderer(first, native);
        Task ready = output.WaitForOutputReadyAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsFalse(ready.IsCompleted);
            Assert.AreSame(ready, output.WaitForOutputReadyAsync());
        }
        finally { release.Set(); }
        await ready.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(4096L, native.FramesRead);
        Assert.IsTrue(native.Samples.All(value => value == 0f), "空mixerの正常無音はReadyになります。");
        await output.WaitForOutputReadyAsync();
        Assert.AreEqual(4096L, native.FramesRead, "Readyの再待機で二重取得しません。");

        settings.PlayerSampleRate = SampleRate.SAMPLE_RATE_44100Hz;
        output.Initialize(Snapshot);
        Assert.IsTrue(first.IsReleased);
        Assert.AreEqual(44100, Bass.ChannelGetInfo(Session.MixerHandle).Frequency);
        using var secondRelease = new ManualResetEventSlim();
        TaskCompletionSource secondEntered = Signal();
        var secondNative = new ObservedPcmNative(() => { secondEntered.TrySetResult(); secondRelease.Wait(); });
        InstallRenderer(Session, secondNative);
        Task nextReady = output.WaitForOutputReadyAsync();
        try
        {
            await secondEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsFalse(nextReady.IsCompleted);
            Assert.AreNotSame(ready, nextReady);
        }
        finally { secondRelease.Set(); }
        await nextReady.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(4096L, secondNative.FramesRead);
    }

    /// <summary>既定parser・preparation・playerのBMS/bmson開始を通し、Ready後に実音源PCMへ到達し、停止回収後に再開始できます。</summary>
    /// <remarks>出力gainの独立値はGainケース、App/Panel/一時コピーの接続は別境界で検査します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InternalPlayer_DefaultGraphReadsOwnedChartAndWaveThenReleases(bool bmson)
    {
        (string chart, byte[] chartBytes, byte[] waveBytes) = WriteFixture(bmson);
        AudioDriver savedDriver = Snapshot.PlayerDriver;
        NullOutputPlaybackRuntime output = Output;
        output.Initialize(Snapshot);
        BassAudioSession session = Session;
        using var release = new ManualResetEventSlim();
        TaskCompletionSource entered = Signal();
        var native = new ObservedPcmNative(() => { entered.TrySetResult(); release.Wait(); });
        InstallRenderer(session, native);
        internalPlayer = new InternalBMSAutoPlayerSoundOnly(new SettingsPlayerSettingsGateway(() => settings), output);
        PlaybackStartOperation operation = internalPlayer.BeginStart(chart, null, allowPreload: true);
        Assert.AreSame(output, operation.NativeObservation);
        PlaybackStartOperation? adopted = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsFalse(operation.Ready.IsCompleted);
            release.Set();
            await operation.Ready.WaitAsync(TimeSpan.FromSeconds(10));
            await native.NonZero.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsFalse(operation.Completion.IsCompleted, "Readyと演奏Completionは別の終端です。");
            Assert.AreEqual(48000, session.CallbackPcmRenderer?.SampleRate);
            Assert.AreEqual(5, session.SampleRateConversionQuality);
            Assert.AreEqual(savedDriver, Snapshot.PlayerDriver, "通常の保存deviceを無音deviceへ書き換えません。");
            CollectionAssert.AreEqual(chartBytes, File.ReadAllBytes(chart));
            CollectionAssert.AreEqual(waveBytes, File.ReadAllBytes(FilePath("sound.wav")));
            Exception? preparationFailure = null;
            await ((INextSongPreloadPlayer)internalPlayer).PrepareNextAsync(
                NextSongPreloadInput.Capture(chart), failure => preparationFailure = failure);
            // 既定の準備TaskへTakeAsyncで合流し、同じsessionへ採用してから次曲をStartします。
            adopted = internalPlayer.BeginStart(chart, null, allowPreload: true);
            await adopted.Ready.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsNull(preparationFailure);
            Assert.IsFalse(adopted.Completion.IsCompleted);
            Assert.AreSame(session, Session);
        }
        finally
        {
            release.Set();
            try { await internalPlayer.CloseAsync(); }
            finally
            {
                try { await ObserveStopped(operation.Completion); }
                finally { if (adopted != null) { await ObserveStopped(adopted.Completion); } }
            }
        }
        Assert.IsTrue(session.IsReleased);
        Assert.AreEqual(0, session.OwnedStreamCount);
        int readsAfterClose = native.ReadCalls;
        PlaybackStartOperation next = internalPlayer.BeginStart(chart, null, allowPreload: true);
        try { await next.Ready.WaitAsync(TimeSpan.FromSeconds(10)); }
        finally
        {
            await internalPlayer.CloseAsync();
            await ObserveStopped(next.Completion);
        }
        Assert.AreEqual(readsAfterClose, native.ReadCalls, "解放済みsessionのreaderへ戻りません。");
    }

    /// <summary>
    /// 音源の照合順の変更は再生中の曲へ及ばず、先読みの有無によらず次の開始から使います。先読み後に順序を変えた開始では読み直します。
    /// 開始時に順序を渡し忘れる誤り、再生中の差替え、古い順序の先読みの採用を検出します。
    /// </summary>
    /// <remarks>
    /// コンテナーは内容で判定するため、どの名前にもWAVEを使い、採用したパスで区別します。
    /// 同じ順序の先読みを読み直さず採用することは、パスでは区別できないため、NextSongPreloadOwnerTestsが確認します。
    /// </remarks>
    [TestMethod]
    public async Task InternalPlayer_AudioCandidateOrderAppliesFromNextStartAndRejectsStalePreload()
    {
        const string mp3First = "Mp3,Written,Ogg,Wav,Flac";
        const string flacFirst = "Flac,Written,Ogg,Wav,Mp3";
        string path = FilePath("order.bms");
        File.WriteAllText(path, "#PLAYER 1\n#BPM 120\n#WAV01 tone.wav\n#00111:01\n#02011:01\n");
        foreach (string name in new[] { "tone.wav", "tone.mp3", "tone.flac" })
        {
            WritePannedWave(FilePath(name), (int)settings.PlayerSampleRate, channel: 0);
        }
        var player = new InternalBMSAutoPlayerSoundOnly(new SettingsPlayerSettingsGateway(() => settings), Output);
        internalPlayer = player;
        var starts = new List<PlaybackStartOperation>();
        try
        {
            settings.AudioCandidateOrder = mp3First;
            await StartAsync();
            Assert.AreEqual(FilePath("tone.mp3"), UsedPath());

            settings.AudioCandidateOrder = flacFirst;
            Assert.AreEqual(FilePath("tone.mp3"), UsedPath(), "再生中の曲の音源は変わりません。");
            await PrepareAsync();
            await StartAsync();
            Assert.AreEqual(FilePath("tone.flac"), UsedPath());

            await PrepareAsync();
            settings.AudioCandidateOrder = mp3First;
            await StartAsync();
            Assert.AreEqual(FilePath("tone.mp3"), UsedPath(), "古い順序の先読みは使いません。");
        }
        finally
        {
            try { await player.CloseAsync(); }
            finally { foreach (PlaybackStartOperation start in starts) { await ObserveStopped(start.Completion); } }
        }

        async Task StartAsync()
        {
            PlaybackStartOperation start = player.BeginStart(path, null, allowPreload: true);
            starts.Add(start);
            await start.Ready.WaitAsync(TimeSpan.FromSeconds(10));
        }

        Task PrepareAsync() => ((INextSongPreloadPlayer)player).PrepareNextAsync(
            NextSongPreloadInput.Capture(path), failure => Assert.Fail(failure.ToString())).WaitAsync(TimeSpan.FromSeconds(10));

        string UsedPath() => player.ReadViewerPlayer()!.AudioResourcesByIndex.Single(resource => resource != null)!.Path;
    }

    /// <summary>実内蔵プレイヤーのINFOを等倍、休止中の速度変更、シーク後に読み、譜面の分数BPMを速度補正の後で切り捨てることを確認します。</summary>
    /// <remarks>両方式で1.05倍の最小BPM 140が147になり、拡張BPM 163.9が172になることを確認します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InternalPlayer_InfoAppliesSpeedBeforeTruncatingFractionalBpm(bool useLr2)
    {
        settings.InternalBmsPlaybackTimingMode = useLr2 ? BmsPlaybackTimingMode.Lr2 : BmsPlaybackTimingMode.Standard;
        string path = FilePath("fractional-bpm.bms");
        File.WriteAllText(path, """
            #PLAYER 1
            #BPM 143.9
            #BPM01 140
            #BPM02 163.9
            #WAV01 tone.wav
            #00011:01
            #00408:01
            #00808:02
            #02011:01
            """);
        WritePannedWave(FilePath("tone.wav"), (int)settings.PlayerSampleRate, channel: 0);
        var player = new InternalBMSAutoPlayerSoundOnly(new SettingsPlayerSettingsGateway(() => settings), Output);
        internalPlayer = player;
        PlaybackStartOperation playback = player.BeginStart(path, null, allowPreload: false);
        try
        {
            await playback.Ready.WaitAsync(TimeSpan.FromSeconds(10));
            AssertBpm(143, 140, 163);

            player.PausePlayingBMSfileToggle();
            player.SetPlaybackTuning(1.05d, 12d * Math.Log2(1.05d), linkSpeedAndPitch: true);
            AssertBpm(151, 147, 172);

            TaskCompletionSource seekBpm = Signal();
            player.PropertyChanged += ObserveSeekBpm;
            try
            {
                var afterExtendedBpm = TimeSpan.FromSeconds(14d);
                player.CurrentTime = afterExtendedBpm;
                Assert.AreEqual(afterExtendedBpm, player.CurrentTime);
                await seekBpm.Task.WaitAsync(TimeSpan.FromSeconds(10));
                AssertBpm(172, 147, 172);
            }
            finally
            {
                player.PropertyChanged -= ObserveSeekBpm;
            }

            player.SetPlaybackTuning(1.2d, 0d);
            AssertBpm(196, 168, 196);

            void ObserveSeekBpm(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(player.Bpm) && player.Bpm == 172)
                {
                    seekBpm.TrySetResult();
                }
            }
        }
        finally
        {
            try { await player.CloseAsync(); }
            finally { await ObserveStopped(playback.Completion); }
        }

        void AssertBpm(int current, int minimum, int maximum) =>
            Assert.AreEqual((current, minimum, maximum), (player.Bpm, player.MinBpm, player.MaxBpm), "INFOの現在・最小・最大BPM");
    }

    /// <summary>通常開始の準備中と先読み完了後のパネル操作を初音から反映し、媒体保存が失敗してもシーク・一時停止から最後に確定した音量で再開します。</summary>
    [TestMethod]
    public async Task PanelAudioControlsReachFirstPcmOnNormalAndPreparedStarts()
    {
        using var files = new SettingsFiles();
        Settings saved = TestSettingsFactory.OpenSettings(files.Path);
        const int keyVolume = 46;
        const int appliedKeyVolume = 31;
        const int bgmVolume = 73;
        saved.Commit((nameof(Settings.PlayerSampleRate), settings.PlayerSampleRate),
            (nameof(Settings.PlayerResamplingQuality), settings.PlayerResamplingQuality), (nameof(Settings.uBMplayVolume), 25),
            (nameof(Settings.InternalPlayerKeyVolume), keyVolume), (nameof(Settings.InternalPlayerBgmVolume), bgmVolume));
        const string contents = "#PLAYER 1\n#BPM 120\n#WAV01 key.wav\n#WAV02 bgm.wav\n#00011:0101\n#00001:0202\n#02011:01\n";
        string firstPath = FilePath("first.bms");
        string nextPath = FilePath("next.bms");
        File.WriteAllText(firstPath, contents);
        File.WriteAllText(nextPath, contents);
        int rate = (int)saved.PlayerSampleRate;
        WritePannedWave(FilePath("key.wav"), rate, channel: 0);
        WritePannedWave(FilePath("bgm.wav"), rate, channel: 1);

        var gateway = new SettingsPlayerSettingsGateway(() => saved);
        NullOutputPlaybackRuntime output = Output;
        output.Initialize(gateway.CaptureSnapshot());
        BassAudioSession session = Session;
        TaskCompletionSource entered = Signal();
        using var release = new ManualResetEventSlim();
        InstallRenderer(session, new ObservedPcmNative(() => { entered.TrySetResult(); release.Wait(); }));
        TaskCompletionSource prepared = Signal();
        int normalLoads = 0;
        var player = new InternalBMSAutoPlayerSoundOnly(gateway, output, autoPlayerFactory: path =>
        {
            Interlocked.Increment(ref normalLoads);
            return new BMSAutoPlayer(PlaybackChart.Load(path));
        }, songPreparation: (input, token) =>
        {
            var song = PreparedBmsSong.Prepare(PlaybackChart.Load(input.Path, input.TimingMode),
                BassAudioPlayer.DefaultVolume, input.CandidateOrder, token, session);
            prepared.TrySetResult();
            return song;
        });
        internalPlayer = player;
        // 一覧には開始する一曲だけを置き、次曲の先読みはテストが明示して行います。
        var rows = new MainChartListViewModel();
        var panel = new PlaybackPanelViewModel(player, new PlaybackPanelTestSupport.ImmediatePlaybackUiDispatcher(),
            new MainChartListPlaybackQueue(rows), new SettingsPlaybackSettingsStore(() => saved),
            new PlaybackPanelTestSupport.FakePlaybackDialogService(), _ => Assert.Fail("再生失敗"),
            new ChartFileOperationSynchronizer());
        Task? start = null;
        try
        {
            Task<float[]> firstPcm = CaptureTonePair();
            start = StartPanelChart(firstPath);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            panel.KeyVolume = 0;
            panel.PlaybackSpeed = 1.5d;
            panel.PlaybackPitch = 7;
            release.Set();

            await start.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsTrue(panel.IsPlaying);
            await AssertPlayback(firstPcm, speed: 1.5d, pitch: 7, key: 0, bgm: bgmVolume);

            panel.TogglePause();
            Assert.IsTrue(panel.IsPaused);
            panel.KeyVolume = appliedKeyVolume;
            File.SetAttributes(files.Path, FileAttributes.ReadOnly);
            panel.CompleteVolumeAdjustment();
            Assert.IsFalse(await saved.Deferred.FlushAsync());
            Assert.IsTrue(saved.Deferred.HasFailure);
            Assert.AreEqual(appliedKeyVolume, panel.KeyVolume);
            File.SetAttributes(files.Path, FileAttributes.Normal);
            Assert.IsTrue(await saved.Deferred.FlushAsync());
            Assert.AreEqual(appliedKeyVolume, TestSettingsFactory.OpenSettings(files.Path).InternalPlayerKeyVolume);
            panel.LinkSpeedAndPitch = true;
            Assert.IsTrue(panel.LinkSpeedAndPitch);
            panel.CurrentlyPlayingTime = TimeSpan.Zero;
            Assert.AreEqual(TimeSpan.Zero, panel.CurrentlyPlayingTime);
            Task<float[]> resumedPcm = CaptureTonePair();
            panel.TogglePause();
            await AssertPlayback(resumedPcm, speed: 1.5d, pitch: 12d * Math.Log2(1.5d), key: appliedKeyVolume, bgm: bgmVolume);

            await ((INextSongPreloadPlayer)player).PrepareNextAsync(NextSongPreloadInput.Capture(nextPath),
                failure => Assert.Fail(failure.ToString())).WaitAsync(TimeSpan.FromSeconds(10));
            await prepared.Task.WaitAsync(TimeSpan.FromSeconds(10));
            panel.BgmVolume = 0;
            panel.PlaybackSpeed = 0.75d;
            // 採用開始まで現曲の音が登録へ流れないよう、旧曲の取得をここで止めます。
            panel.TogglePause();
            Assert.IsTrue(panel.IsPaused);
            Task<float[]> nextPcm = CaptureTonePair();
            start = StartPanelChart(nextPath);
            await start.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsTrue(panel.IsPlaying);
            Assert.AreEqual(1, Volatile.Read(ref normalLoads), "先行準備した音源を採用します。");
            await AssertPlayback(nextPcm, speed: 0.75d, pitch: 12d * Math.Log2(0.75d), key: appliedKeyVolume, bgm: 0);
        }
        finally
        {
            release.Set();
            Volatile.Write(ref session.PcmObservation, null);
            if (File.Exists(files.Path)) { File.SetAttributes(files.Path, FileAttributes.Normal); }
            try
            {
                panel.BeginShutdown();
                await panel.CloseForShutdown();
            }
            finally
            {
                if (start != null) { await ObserveStopped(start); }
            }
        }
        Assert.IsTrue(session.IsReleased);

        Task StartPanelChart(string path)
        {
            rows.Rows = new List<object> { ChartTestValues.Empty() with { Path = path } };
            // 開始中の演奏機構の待機をテストの呼出し元で塞がないようにします。
            return Task.Run(() => panel.StartAtIndex(0));
        }

        Task<float[]> CaptureTonePair()
        {
            // 最長の発音間隔は1秒 / 0.75。初回の無音ReadyやDSPの先頭無音は間隔に含めません。
            float[] captured = new float[rate * 3];
            var completion = new TaskCompletionSource<float[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            int written = 0;
            Volatile.Write(ref session.PcmObservation, (_, _, channels, samples) =>
            {
                if (written == captured.Length) { return; }
                if (written == 0)
                {
                    int first = 0;
                    while (first < samples.Length && Math.Abs(samples[first]) < 1e-5f) { first++; }
                    if (first == samples.Length) { return; }
                    samples = samples[(first - first % channels)..];
                }
                int count = Math.Min(captured.Length - written, samples.Length);
                samples[..count].CopyTo(captured.AsSpan(written));
                written += count;
                if (written == captured.Length) { completion.TrySetResult(captured); }
            });
            return completion.Task;
        }

        async Task AssertPlayback(Task<float[]> capture, double speed, double pitch, int key, int bgm)
        {
            PlaybackViewerPlayback viewer = panel.ViewerPlayback ?? throw new AssertFailedException("再生中の譜面時計が必要です。");
            long before = Stopwatch.GetTimestamp();
            TimeSpan origin = viewer.CurrentTime;
            long after = Stopwatch.GetTimestamp();
            float[] samples = await capture.WaitAsync(TimeSpan.FromSeconds(10));
            long beforeEnd = Stopwatch.GetTimestamp();
            TimeSpan elapsed = viewer.CurrentTime - origin;
            long afterEnd = Stopwatch.GetTimestamp();
            // 読取りが中断された場合も、実際に時計を読んだ前後の単調時刻で曲の進行量を挟みます。
            Assert.IsGreaterThanOrEqualTo(Stopwatch.GetElapsedTime(after, beforeEnd) * speed - TimeSpan.FromTicks(2), elapsed);
            Assert.IsLessThanOrEqualTo(Stopwatch.GetElapsedTime(before, afterEnd) * speed + TimeSpan.FromTicks(2), elapsed);
            AssertTonePair(samples, rate, speed, pitch, key, bgm);
        }
    }

    private static void WritePannedWave(string path, int rate, int channel)
    {
        float[] samples = new float[rate / 3 * 2];
        for (int frame = 0; frame < samples.Length / 2; frame++)
        {
            samples[frame * 2 + channel] = 0.4f * (float)Math.Sin(2 * Math.PI * 440 * frame / rate);
        }
        DuplicateMergeAudioTestFiles.WriteWave(path, rate, 2, samples);
    }

    private static void AssertTonePair(float[] samples, int rate, double speed, double pitch, int key, int bgm)
    {
        int channel = key == 0 ? 1 : 0;
        // 120 BPMの2拍間隔。実際の発音開始間の差を測り、DSPの先頭遅延を許容します。
        int FindOnset(int fromFrame)
        {
            for (int frame = fromFrame; frame < samples.Length / 2; frame++)
            {
                if (Math.Abs(samples[2 * frame + channel]) > 0.005f) { return frame; }
            }
            throw new AssertFailedException($"出力frame {fromFrame} 以降に発音がありません。");
        }

        int first = FindOnset(0);
        // 先頭の音は譜面上で1/3秒。2音の間の無音にある位置から次の発音を探します。
        int second = FindOnset(first + (int)(rate * 0.6 / speed));
        Assert.AreEqual(1d / speed, (second - first) / (double)rate, 0.035d, "実出力上の発音間隔");

        // 最初の音の安定した100 msを使って440 Hzからの移調量と左右のゲインを測ります。
        int from = first + rate / 25;
        int frames = rate / 10;
        int crossings = 0;
        float leftPeak = 0;
        float rightPeak = 0;
        double leftEnergy = 0;
        double rightEnergy = 0;
        for (int frame = 0; frame < from + frames; frame++)
        {
            float left = samples[frame * 2];
            float right = samples[frame * 2 + 1];
            leftPeak = Math.Max(leftPeak, Math.Abs(left));
            rightPeak = Math.Max(rightPeak, Math.Abs(right));
            if (frame < from) { continue; }
            leftEnergy += left * left;
            rightEnergy += right * right;
            if (samples[(frame - 1) * 2 + channel] <= 0f && samples[frame * 2 + channel] > 0f) { crossings++; }
        }
        if (key == 0) { Assert.AreEqual(0f, leftPeak, 1e-6f, "最初のキー音から消音します。"); }
        if (bgm == 0) { Assert.AreEqual(0f, rightPeak, 1e-6f, "最初のBGMから消音します。"); }
        Assert.AreEqual(440 * Math.Pow(2, pitch / 12d), crossings * (double)rate / frames, 20d, "実出力の周波数");
        if (key > 0 && bgm > 0)
        {
            Assert.AreEqual(key / (double)bgm, Math.Sqrt(leftEnergy / rightEnergy), 0.02d, "採用済みのキー音量とBGM音量の比で再開します。");
        }
    }

    /// <summary>PCM16の独立波形とgain/ramp式を実callback出力と比較し、音量の未適用・二重適用を区別します。</summary>
    [TestMethod]
    public async Task Gain_IsAppliedOnceAndLiveVolumeUsesTheSameProcessor()
    {
        WriteFixture(false);
        NullOutputPlaybackRuntime output = Output;
        output.SetVolume(25);
        settings.uBMplayVolume = 80;
        output.Initialize(Snapshot);
        await output.WaitForOutputReadyAsync();
        BassAudioSession session = Session;
        using var source = new BassAudioPlayer(FilePath("sound.wav")) { Volume = 1f };
        float[] pcm = new float[4096 * 2];
        using IDisposable registration = output.ObservePcm(session, out Task<PlaybackPcmSnapshot> observed);
        source.Play();
        Assert.AreEqual(4096, BassAudioPlayer.ReadNullOutputFrames(session, pcm, 4096));
        PlaybackPcmSnapshot snapshot = await observed.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(48000, snapshot.SampleRate);
        Assert.AreEqual(2, snapshot.Channels);
        Assert.AreEqual(64 * 2, snapshot.Samples.Length);
        CollectionAssert.AreEqual(pcm.Take(snapshot.Samples.Length).ToArray(), snapshot.Samples.ToArray(),
            "受動観測は追加pullせず、成功した同一取得のPCMを返します。");
        AssertWave(pcm, frame => 0.25d);
        output.SetVolume(50);
        source.Play();
        Assert.AreEqual(4096, BassAudioPlayer.ReadNullOutputFrames(session, pcm, 4096));
        int rampFrames = (int)Math.Round((int)settings.PlayerSampleRate * 0.005d, MidpointRounding.ToEven);
        AssertWave(pcm, frame => 0.25d + 0.25d * Math.Min(frame + 1, rampFrames) / rampFrames);
    }

    /// <summary>
    /// 保証: 受動観測は、最初の非ゼロのフレームから連続する64フレームを、実取得の区切りに左右されず一件の窓で返します。
    /// 検出する誤り: 取得末尾での打切り、窓の途中のゼロの欠落、補充時の重複・欠落・超過、完成時の時刻の記録、途中で解除した窓の成功。
    /// </summary>
    [TestMethod]
    public async Task ObservePcm_CompletesSixtyFourFramesAcrossPullBoundaries()
    {
        const int firstFrame = 46;
        const int windowFrames = 64;
        NullOutputPlaybackRuntime output = Output;
        output.Initialize(Snapshot);
        await output.WaitForOutputReadyAsync();
        BassAudioSession session = Session;
        // 初回Readyの取得で波形を消費しないよう、完了後に差し替えます。
        var native = new FrameNumberedPcmNative(firstFrame);
        InstallRenderer(session, native);
        float[] pcm = new float[windowFrames * 2];
        void Pull(int frames) => Assert.AreEqual(frames, BassAudioPlayer.ReadNullOutputFrames(session, pcm, frames));

        using (output.ObservePcm(session, out Task<PlaybackPcmSnapshot> observed))
        {
            Assert.IsFalse(observed.IsCompleted);
            Pull(32);
            Assert.IsFalse(observed.IsCompleted, "無音だけの取得では窓を始めません。");
            long beforeFirst = Stopwatch.GetTimestamp();
            Pull(32);
            long afterFirst = Stopwatch.GetTimestamp();
            Assert.IsFalse(observed.IsCompleted, "取得の末尾18フレームだけでは窓を確定しません。");
            Pull(8);
            Assert.IsFalse(observed.IsCompleted, "窓の途中のゼロだけの取得でも確定しません。");
            Pull(64);
            PlaybackPcmSnapshot snapshot = await observed.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(48000, snapshot.SampleRate);
            Assert.AreEqual(2, snapshot.Channels);
            float[] expected = Enumerable.Range(firstFrame, windowFrames)
                .SelectMany(frame => new[] { native.Sample(frame, 0) * 0.25f, native.Sample(frame, 1) * 0.25f }).ToArray();
            CollectionAssert.AreEqual(expected, snapshot.Samples.ToArray());
            Assert.IsTrue(snapshot.CapturedAtTimestamp >= beforeFirst && snapshot.CapturedAtTimestamp <= afterFirst,
                "時刻は窓の先頭を捕捉した取得の時点です。");
            Assert.AreEqual(136, native.FramesRead, "観測は追加の取得をしません。");
        }

        Task<PlaybackPcmSnapshot> interrupted;
        using (output.ObservePcm(session, out interrupted))
        {
            Pull(8);
            Assert.IsFalse(interrupted.IsCompleted);
        }
        Assert.IsTrue(interrupted.IsCanceled, "揃う前の解除は、途中の窓を返さず取消で終わります。");
    }

    /// <summary>0秒/2秒の発音位置を入力定義から算出し、既定parser・decoder・予約・共通gain後の全frameを照合します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ScheduledPcm_MatchesIndependentWaveAndEventFrames(bool bmson)
    {
        (string chart, byte[] chartBytes, byte[] waveBytes) = WriteFixture(bmson);
        NullOutputPlaybackRuntime output = Output;
        output.Initialize(Snapshot);
        await output.WaitForOutputReadyAsync();
        BassAudioSession session = Session;
        using var player = new BMSAutoPlayer(PlaybackChart.Load(chart));
        player.LoadResources();
        int rate = (int)settings.PlayerSampleRate;
        Assert.AreEqual(rate, player.AudioSchedule.SampleRate);
        using var scheduler = new BmsRealtimeAudioScheduler(
            player.AudioSchedule, player.AudioResourcesByIndex, session,
            new BassMixerSourceNativeBoundary(), player.Duration, 0, 1f, 1);
        long total = rate * 2L + 4096;
        long position = 0;
        float[] pcm = new float[1024 * 2];
        while (position < total)
        {
            scheduler.TickWithoutNullOutputAdvance();
            int count = (int)Math.Min(1024, total - position);
            Assert.AreEqual(count, BassAudioPlayer.ReadNullOutputFrames(session, pcm, count));
            for (int frame = 0; frame < count; frame++)
            {
                long absolute = position + frame;
                long sourceFrame = absolute >= rate * 2L ? absolute - rate * 2L : absolute;
                float left = sourceFrame >= 4096 ? 0f : sourceFrame < 2048 ? 0.25f : -0.125f;
                float right = sourceFrame >= 4096 ? 0f : sourceFrame < 2048 ? -0.125f : 0.25f;
                Assert.AreEqual(left * 0.25f, pcm[frame * 2], 1e-7f, $"left song frame {absolute}");
                Assert.AreEqual(right * 0.25f, pcm[frame * 2 + 1], 1e-7f, $"right song frame {absolute}");
            }
            position += count;
        }
        Assert.AreEqual(total, scheduler.CurrentSongFrame);
        CollectionAssert.AreEqual(chartBytes, File.ReadAllBytes(chart));
        CollectionAssert.AreEqual(waveBytes, File.ReadAllBytes(FilePath("sound.wav")));
    }

    /// <summary>native取得が成功してもprocessorが失敗したゼロ埋めをReadyにせず、故障とcleanup失敗を両方残します。</summary>
    [TestMethod]
    public async Task Ready_RejectsProcessorFailureAndRetainsOwnershipUntilExplicitCleanup()
    {
        WriteFixture(false);
        var cleanupFailure = new IOException("injected release failure");
        bool failRelease = true;
        runtime = new NullOutputPlaybackRuntime(session => failRelease ? throw cleanupFailure : BassAudioPlayer.Free(session));
        NullOutputPlaybackRuntime output = Output;
        output.Initialize(Snapshot);
        BassAudioSession session = Session;
        using (var source = new BassAudioPlayer(FilePath("sound.wav")) { Volume = 1f })
        {
            source.Play();
            session.OutputProcessor = new AudioOutputProcessor(48000, double.MaxValue);
            AudioCallbackOutputFailureException failure = await Assert.ThrowsExactlyAsync<AudioCallbackOutputFailureException>(
                () => output.WaitForOutputReadyAsync());
            Assert.AreEqual(AudioOutputProcessFailure.NonFiniteOutput, failure.Failure.ProcessStage);
            AggregateException combined = Assert.ThrowsExactly<AggregateException>(output.Free);
            Assert.IsTrue(combined.Flatten().InnerExceptions.Contains(cleanupFailure));
            Assert.IsTrue(combined.Flatten().InnerExceptions.Contains(failure));
            Assert.IsFalse(session.IsReleased);
            Assert.ThrowsExactly<InvalidOperationException>(() => output.Initialize(Snapshot));
        }
        failRelease = false;
        await Assert.ThrowsExactlyAsync<AudioCallbackOutputFailureException>(() => Task.Run(output.Free));
        Assert.IsTrue(session.IsReleased);
        output.Initialize(Snapshot);
        await output.WaitForOutputReadyAsync();
    }

    /// <summary>初回native取得中のFreeは実Task終端を待って解放し、待機中の音量通知を妨げません。</summary>
    [TestMethod]
    public async Task Free_JoinsFirstPullOutsideNativeAndVolumeLocks()
    {
        bool released = false;
        runtime = new NullOutputPlaybackRuntime(session => { released = true; return BassAudioPlayer.Free(session); });
        NullOutputPlaybackRuntime output = Output;
        output.Initialize(Snapshot);
        BassAudioSession session = Session;
        using var release = new ManualResetEventSlim();
        TaskCompletionSource entered = Signal();
        InstallRenderer(session, new ObservedPcmNative(() => { entered.TrySetResult(); release.Wait(); }));
        Task ready = output.WaitForOutputReadyAsync();
        Task? free = null;
        Task? volumeProbe = null;
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, ready, "free-join native pull entered");
            TaskCompletionSource freeEntered = Signal();
            free = Task.Run(() => { freeEntered.TrySetResult(); output.Free(); });
            await TestUiDispatcherHost.AwaitNotificationAsync(freeEntered.Task, free, "free-join free entered");
            volumeProbe = ConcurrencyProbe.StartDedicated(() => output.SetVolume(40));
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(
                volumeProbe, "初回native取得中のFreeは音量通知を妨げません。", free);
            Assert.IsFalse(released);
            Assert.IsFalse(free.IsCompleted);
        }
        finally
        {
            release.Set();
            try { await ready; }
            finally
            {
                try { if (free != null) { await free; } }
                finally { if (volumeProbe != null) { await volumeProbe; } }
            }
        }
        Assert.IsTrue(released);
        Assert.IsTrue(session.IsReleased);
    }

    /// <summary>Processed schedulerだけが経過frameを一回取得し、pause/seek/resumeで停止期間を取り戻しません。Rawは従来のgain・時計を維持します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Scheduler_UsesOneDriveAndKeepsRawTimingIndependent(bool processed)
    {
        (string chart, _, _) = WriteFixture(false);
        NullOutputPlaybackRuntime output = Output;
        if (processed)
        {
            output.Initialize(Snapshot);
            await output.WaitForOutputReadyAsync();
        }
        else
        {
            output.SetVolume(0);
            output.Initialize(Snapshot);
            await output.WaitForOutputReadyAsync();
            output.Free();
            BassAudioPlayer.Frequency = settings.PlayerSampleRate;
            BassAudioWriter.InitializeOwnedSession(out rawSession);
        }
        BassAudioSession session = Session;
        var rawCallback = new ObservedPcmNative();
        if (!processed)
        {
            // 既存手動NULL fixtureはcallback部品を持てます。その有無をProcessedの代用にしません。
            session.PublishCallbackOutputHandle(session.MixerHandle);
            session.OutputProcessor = new AudioOutputProcessor((int)settings.PlayerSampleRate, 0d);
            InstallRenderer(session, rawCallback);
            await session.WaitForOutputReadyAsync();
        }
        using var player = new BMSAutoPlayer(PlaybackChart.Load(chart));
        player.LoadResources();
        int rate = (int)settings.PlayerSampleRate;
        long clock = Stopwatch.Frequency;
        using var scheduler = new BmsRealtimeAudioScheduler(
            player.AudioSchedule, player.AudioResourcesByIndex, session,
            new BassMixerSourceNativeBoundary(), player.Duration, 0, 1f, 1, () => clock);
        long origin = MixerFrame(session);
        clock += Stopwatch.Frequency / 100;
        scheduler.Tick();
        Assert.AreEqual(origin + rate / 100, MixerFrame(session));
        scheduler.Tick();
        Assert.AreEqual(origin + rate / 100, MixerFrame(session), "同時刻のtickで二重消費しません。");
        session.SetCallbackOutputPaused(true);
        scheduler.ResetControlInterval();
        clock += Stopwatch.Frequency * 5;
        long pausedFrame = MixerFrame(session);
        if (processed)
        {
            float[] paused = new float[64];
            Assert.AreEqual(0, BassAudioPlayer.ReadNullOutputFrames(session, paused, 32));
            Assert.AreEqual(pausedFrame, MixerFrame(session));
        }
        scheduler.ResetControlInterval();
        session.SetCallbackOutputPaused(false);
        scheduler.Tick();
        Assert.AreEqual(processed ? pausedFrame : pausedFrame + rate * 5, MixerFrame(session));
        session.SetCallbackOutputPaused(true);
        scheduler.Rebase(rate * 2L);
        Assert.AreEqual(rate * 2L, scheduler.CurrentSongFrame);
        clock += Stopwatch.Frequency * 5;
        scheduler.ResetControlInterval();
        session.SetCallbackOutputPaused(false);
        clock += Stopwatch.Frequency / 100;
        long resumedOrigin = MixerFrame(session);
        scheduler.Tick();
        Assert.AreEqual(resumedOrigin + (processed ? rate / 100 : rate * 5 + rate / 100), MixerFrame(session));
        if (!processed) { Assert.AreEqual(0, rawCallback.ReadCalls); }
    }

    /// <summary>pause・出力欠落・native故障のゼロ埋めを正frame取得と混同せず、故障後も実sessionを回収します。</summary>
    [TestMethod]
    [DataRow("paused")]
    [DataRow("missing")]
    [DataRow("native")]
    public async Task Ready_DoesNotAcceptZeroFilledOrFailedPull(string failureMode)
    {
        NullOutputPlaybackRuntime output = Output;
        output.Initialize(Snapshot);
        BassAudioSession session = Session;
        if (failureMode == "paused") { session.SetCallbackOutputPaused(true); }
        else if (failureMode == "missing") { session.PublishCallbackOutputHandle(0); }
        else { InstallRenderer(session, new FailedPcmNative()); }
        Task ready = output.WaitForOutputReadyAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => ready);
        Assert.AreSame(ready, output.WaitForOutputReadyAsync());
        Assert.Throws<InvalidOperationException>(output.Free);
        Assert.IsTrue(session.IsReleased, "取得故障でも解放は試みます。");
        output.Initialize(Snapshot);
        await output.WaitForOutputReadyAsync();
    }

    /// <summary>待機側の取消で実native readを打ち切らず、Freeはその実終端まで所有を保持します。</summary>
    [TestMethod]
    public async Task CancelledWait_DoesNotReleaseTheLiveFirstPull()
    {
        NullOutputPlaybackRuntime output = Output;
        output.Initialize(Snapshot);
        BassAudioSession session = Session;
        using var release = new ManualResetEventSlim();
        using var cancellation = new CancellationTokenSource();
        TaskCompletionSource entered = Signal();
        InstallRenderer(session, new ObservedPcmNative(() => { entered.TrySetResult(); release.Wait(); }));
        Task ready = output.WaitForOutputReadyAsync();
        Task? free = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => ready.WaitAsync(cancellation.Token));
            free = Task.Run(output.Free);
            Assert.IsFalse(ready.IsCompleted);
            Assert.IsFalse(session.IsReleased);
        }
        finally
        {
            release.Set();
            try { await ready.WaitAsync(TimeSpan.FromSeconds(10)); }
            finally { if (free != null) { await free.WaitAsync(TimeSpan.FromSeconds(10)); } }
        }
        Assert.IsTrue(session.IsReleased);
    }

    private sealed class FailedPcmNative : IAudioPcmNative
    {
        public Errors LastError => Errors.Device;
        public int ChannelGetData(int channel, float[] buffer, int lengthBytes) => -1;
    }

    /// <summary>1フレーム音源の連続、64フレーム音源の毎フレームの重なり、BGMの長い音源を混ぜた高密度な短音譜面を、本番の明示無音の実時間再生で最後まで流し、再生Taskが自然終了して出力の故障がなく、表示の発音数が譜面から求めた一定値になり終了後は0へ戻ることを確認します。</summary>
    /// <remarks>
    /// 譜面は約1秒で、1フレーム音源を毎フレーム(毎秒48000回)、64個のWAV indexの64フレーム音源を各64フレーム周期で位相をずらして鳴らします。
    /// 64フレーム音源は常に64個が重なり、1フレーム音源は標本時点で1個、BGMの長い音源(0.5秒)が加わる区間の論理的な発音数は一定の66です。
    /// 発音ごとにnative voiceを作る経路では期限内に予約できない密度です。値は表示の通知を再生Taskを生成元として待ち、時間のしきい値は置きません。
    /// </remarks>
    [TestMethod]
    public async Task DenseShortVoices_PlayToTheEndWithoutFailureAndShowTheLogicalVoiceCount()
    {
        const int measureFrames = 1920;
        const int measureCount = 25;
        const int blockVoices = 64;
        const int longFrames = 24000;
        const int expectedDenseCount = blockVoices + 1 + 1;
        int rate = (int)settings.PlayerSampleRate;
        Assert.AreEqual(48000, rate);
        void WritePcm16(string name, int frames, Func<int, short> sample)
        {
            byte[] wave = new byte[44 + frames * 4];
            using (var writer = new BinaryWriter(new MemoryStream(wave), Encoding.ASCII))
            {
                writer.Write(Encoding.ASCII.GetBytes("RIFF"));
                writer.Write(wave.Length - 8);
                writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                writer.Write(16);
                writer.Write((ushort)1);
                writer.Write((ushort)2);
                writer.Write(rate);
                writer.Write(rate * 4);
                writer.Write((ushort)4);
                writer.Write((ushort)16);
                writer.Write(Encoding.ASCII.GetBytes("data"));
                writer.Write(frames * 4);
                for (int frame = 0; frame < frames; frame++)
                {
                    writer.Write(sample(frame));
                    writer.Write((short)-sample(frame));
                }
            }
            File.WriteAllBytes(FilePath(name), wave);
        }
        WritePcm16("one.wav", 1, _ => 64);
        WritePcm16("block.wav", 64, frame => (short)(frame + 1));
        WritePcm16("long.wav", longFrames, frame => (short)(frame % 128 + 1));
        const string digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        string Index(int value) => new([digits[value / 36], digits[value % 36]]);
        var text = new StringBuilder("#PLAYER 1\n#TITLE dense null output\n#BPM 120\n#WAV01 one.wav\n");
        for (int voice = 0; voice < blockVoices; voice++)
        {
            text.Append("#WAV").Append(Index(voice + 2)).Append(" block.wav\n");
        }
        text.Append("#WAV").Append(Index(blockVoices + 2)).Append(" long.wav\n");
        string oneLine = string.Concat(Enumerable.Repeat("01", measureFrames));
        for (int measure = 0; measure < measureCount; measure++)
        {
            string number = measure.ToString("D3");
            // 1小節を1920フレームに縮め、1 slotを1フレームにする。
            text.Append('#').Append(number).Append("02:0.02\n");
            text.Append('#').Append(number).Append("01:").Append(oneLine).Append('\n');
            for (int voice = 0; voice < blockVoices; voice++)
            {
                string[] slots = new string[measureFrames];
                Array.Fill(slots, "00");
                for (int frame = voice; frame < measureFrames; frame += 64)
                {
                    slots[frame] = Index(voice + 2);
                }
                text.Append('#').Append(number).Append("01:").Append(string.Concat(slots)).Append('\n');
            }
            if (measure == 0)
            {
                string[] slots = new string[measureFrames];
                Array.Fill(slots, "00");
                slots[0] = Index(blockVoices + 2);
                text.Append('#').Append(number).Append("01:").Append(string.Concat(slots)).Append('\n');
            }
        }
        string chart = FilePath("dense.bms");
        File.WriteAllText(chart, text.ToString(), Encoding.ASCII);

        NullOutputPlaybackRuntime output = Output;
        output.Initialize(Snapshot);
        BassAudioSession session = Session;
        internalPlayer = new InternalBMSAutoPlayerSoundOnly(new SettingsPlayerSettingsGateway(() => settings), output);
        InternalBMSAutoPlayerSoundOnly player = internalPlayer;
        TaskCompletionSource dense = Signal();
        var observed = new List<int>();
        player.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(InternalBMSAutoPlayerSoundOnly.CurrentVoices))
            {
                return;
            }
            int value = player.CurrentVoices;
            lock (observed) { observed.Add(value); }
            if (value == expectedDenseCount) { dense.TrySetResult(); }
        };
        PlaybackStartOperation operation = player.BeginStart(chart, null, allowPreload: true);
        await operation.Ready.WaitAsync(TimeSpan.FromSeconds(30));
        await TestUiDispatcherHost.AwaitNotificationAsync(dense.Task, operation.Completion, "dense logical voice count");
        await operation.Completion.WaitAsync(TimeSpan.FromSeconds(60));

        Assert.IsFalse(session.HasCallbackOutputFailure, "再生の途中で出力の故障を記録しません。");
        int[] values;
        lock (observed) { values = observed.ToArray(); }
        Assert.AreEqual(expectedDenseCount, values.Max(), "密な区間の表示は譜面から求めた論理的な発音数です。");
        await player.CloseAsync();
        Assert.AreEqual(0, player.CurrentVoices, "終了後の表示は0です。");
        Assert.AreEqual(0, BassAudioPlayer.CurrentVoices);
    }

    private NullOutputPlaybackRuntime Output => runtime ?? throw new InvalidOperationException("runtime is not initialized");
    private PlayerSettingsSnapshot Snapshot => new SettingsPlayerSettingsGateway(() => settings).CaptureSnapshot();
    private static BassAudioSession Session => BassAudioPlayer.ActiveSession ?? throw new AssertFailedException("実sessionが必要です。");
    private string FilePath(string name) => Path.Combine((workspace ?? throw new InvalidOperationException()).RootDirectory, name);
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void InstallRenderer(BassAudioSession session, IAudioPcmNative native)
    {
        ChannelInfo info = Bass.ChannelGetInfo(session.MixerHandle);
        session.CallbackPcmRenderer = new AudioPcmRenderer(session.CallbackOutputHandle, info.Frequency, info.Channels, native);
    }

    private static long MixerFrame(BassAudioSession session)
    {
        using BassAudioOperationLease operation = BassAudioRuntime.EnterAudioOperation();
        Bass.CurrentDevice = session.CoreDeviceIndex;
        long bytes = Bass.ChannelGetPosition(session.MixerHandle, PositionFlags.Bytes);
        Assert.IsTrue(bytes >= 0);
        return bytes / (2 * sizeof(float));
    }

    private static async Task ObserveStopped(Task completion)
    {
        try { await completion.WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (OperationCanceledException) { }
    }

    private (string Chart, byte[] ChartBytes, byte[] WaveBytes) WriteFixture(bool bmson)
    {
        string chart = FilePath(bmson ? "chart.bmson" : "chart.bms");
        string text = bmson
            ? "{\"version\":\"1.0.0\",\"info\":{\"init_bpm\":120,\"resolution\":240},\"sound_channels\":[{\"name\":\"sound.wav\",\"notes\":[{\"x\":1,\"y\":0,\"l\":0,\"c\":false},{\"x\":1,\"y\":960,\"l\":0,\"c\":false}]}]}"
            : "#PLAYER 1\n#TITLE null output fixture\n#BPM 120\n#WAV01 sound.wav\n#00011:01\n#00111:01\n";
        byte[] chartBytes = Encoding.UTF8.GetBytes(text);
        File.WriteAllBytes(chart, chartBytes);
        byte[] wave = new byte[44 + 4096 * 2 * sizeof(short)];
        using (var writer = new BinaryWriter(new MemoryStream(wave), Encoding.ASCII))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(wave.Length - 8);
            writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            writer.Write(16);
            writer.Write((ushort)1);
            writer.Write((ushort)2);
            writer.Write((int)settings.PlayerSampleRate);
            writer.Write((int)settings.PlayerSampleRate * 4);
            writer.Write((ushort)4);
            writer.Write((ushort)16);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(4096 * 4);
            for (int frame = 0; frame < 4096; frame++)
            {
                writer.Write((short)(frame < 2048 ? 8192 : -4096));
                writer.Write((short)(frame < 2048 ? -4096 : 8192));
            }
        }
        File.WriteAllBytes(FilePath("sound.wav"), wave);
        return (chart, chartBytes, wave);
    }

    private static void AssertWave(float[] actual, Func<int, double> gain)
    {
        for (int frame = 0; frame < 4096; frame++)
        {
            double left = frame < 2048 ? 8192d / 32768 : -4096d / 32768;
            double right = frame < 2048 ? -4096d / 32768 : 8192d / 32768;
            Assert.AreEqual((float)(left * gain(frame)), actual[frame * 2], 1e-7f, $"left frame {frame}");
            Assert.AreEqual((float)(right * gain(frame)), actual[frame * 2 + 1], 1e-7f, $"right frame {frame}");
        }
    }

    /// <summary>通しフレーム番号から一意に決まる波形を供給し、供給したフレーム数を数えます。先頭の無音と64〜71フレームのゼロを含みます。</summary>
    private sealed class FrameNumberedPcmNative(int firstFrame) : IAudioPcmNative
    {
        internal int FramesRead { get; private set; }
        public Errors LastError => Errors.OK;

        internal float Sample(int frame, int channel)
        {
            if (frame < firstFrame || frame is >= 64 and < 72 || (frame == firstFrame && channel == 0)) { return 0f; }
            return channel == 0 ? frame / 1024f : -frame / 2048f;
        }

        public int ChannelGetData(int channel, float[] buffer, int lengthBytes)
        {
            int frames = lengthBytes / (2 * sizeof(float));
            for (int index = 0; index < frames; index++)
            {
                buffer[index * 2] = Sample(FramesRead + index, 0);
                buffer[index * 2 + 1] = Sample(FramesRead + index, 1);
            }
            FramesRead += frames;
            return lengthBytes;
        }
    }

    /// <summary>実native readへ委譲し、初回取得だけを保留して実PCMを観測します。</summary>
    private sealed class ObservedPcmNative(Action? beforeFirstRead = null) : IAudioPcmNative
    {
        private int readCalls;
        private long framesRead;
        private readonly List<float> samples = [];
        internal TaskCompletionSource NonZero { get; } = Signal();
        internal int ReadCalls => Volatile.Read(ref readCalls);
        internal long FramesRead => Interlocked.Read(ref framesRead);
        internal float[] Samples { get { lock (samples) { return samples.ToArray(); } } }
        public Errors LastError => Bass.LastError;
        public int ChannelGetData(int channel, float[] buffer, int lengthBytes)
        {
            if (Interlocked.Increment(ref readCalls) == 1) { beforeFirstRead?.Invoke(); }
            int bytes = Bass.ChannelGetData(channel, buffer, lengthBytes);
            if (bytes > 0)
            {
                Interlocked.Add(ref framesRead, bytes / (2 * sizeof(float)));
                lock (samples) { samples.AddRange(buffer.Take(bytes / sizeof(float))); }
                if (buffer.Take(bytes / sizeof(float)).Any(value => Math.Abs(value) > 0.01f)) { NonZero.TrySetResult(); }
            }
            return bytes;
        }
    }
}
