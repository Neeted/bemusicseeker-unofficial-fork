using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using Ribbit.BMS;
using Ribbit.Media;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class BMSPlayerControlTests
{
    /// <summary>実BMSの通常前進・前後シークで、DP同時打点・LN両端・密度窓・BPMとSTOP・終端小節を時刻の手計算と照合します。</summary>
    [TestMethod]
    public async Task BmsDisplayRestoresStatisticsAndControlsDuringPlaybackAndSeek()
    {
        using var directory = new TemporaryDirectory();
        string path = directory.File("display-chart.bms");
        File.WriteAllText(path, """
            #PLAYER 3
            #BPM 120
            #BPM01 60
            #STOP01 24
            #WAV01 key.wav
            #00011:0001000000000100
            #00021:0001000000000000
            #00052:00010001
            #00031:0100
            #000D1:0100
            #00008:00000100
            #00009:00000100
            #00111:01
            #00103:7800
            #00202:0.00000001
            #00211:01
            #00208:01
            """, Encoding.ASCII);
        // 1小節目の半分で60 BPMに変化し、STOP24が0.5秒続きます。
        // 次の小節の始点は3.5秒で120 BPM、最後の微小小節は丸めにより全体が5.5秒の同一tickです。
        var expected = new (long Ticks, int Combo, int Density, int Measure, double Bpm, long StopTicks)[]
        {
            (0, 0, 0, 0, 120, 0),
            (2_499_999, 0, 0, 0, 120, 0),
            (2_500_000, 2, 2, 0, 120, 0),
            (5_000_000, 3, 3, 0, 120, 0),
            (9_999_999, 3, 3, 0, 120, 0),
            (10_000_000, 3, 3, 0, 60, 5_000_000),
            (12_500_000, 3, 3, 0, 60, 2_500_000),
            (12_500_001, 3, 1, 0, 60, 2_499_999),
            (14_999_999, 3, 1, 0, 60, 1),
            (15_000_000, 3, 1, 0, 60, 0),
            (15_000_001, 3, 0, 0, 60, 0),
            (25_000_000, 5, 2, 0, 60, 0),
            (35_000_000, 6, 3, 1, 120, 0),
            (35_000_001, 6, 1, 1, 120, 0),
            (54_999_999, 6, 0, 1, 120, 0),
            (55_000_000, 7, 1, 2, 60, 0)
        };
        var chart = PlaybackChart.Load(path);
        Assert.AreEqual(TimeSpan.FromTicks(expected[^1].Ticks), chart.Duration);
        using var player = new PlaybackProbe(chart, playbackDuration: chart.Duration, initialClockTime: TimeSpan.Zero);
        int expectedPeak = 0;

        void AssertDisplay(int row)
        {
            (long ticks, int combo, int density, int measure, double bpm, long stopTicks) = expected[row];
            string context = $"曲内時刻 {ticks} ticks";
            expectedPeak = Math.Max(expectedPeak, density);
            Assert.AreEqual(TimeSpan.FromTicks(ticks), player.CurrentTime, context);
            Assert.AreEqual(combo, player.Combo, context);
            Assert.AreEqual((double)density, player.NoteDensity, context);
            Assert.AreEqual((double)expectedPeak, player.NoteDensityMax, context);
            Assert.AreEqual(measure, player.CurrentMeasure, context);
            Assert.AreEqual(bpm, player.CurrentBpm, context);
            Assert.AreEqual(TimeSpan.FromTicks(stopTicks), player.StopTime, context);
        }

        Task<TimeSpan> initial = player.ArmNextTimeApplication();
        Task playback = player.Start();

        Task AwaitClockApplicationAsync(long ticks)
        {
            Task application = player.SetClockAndArmNextTimeApplication(TimeSpan.FromTicks(ticks));
            return TestUiDispatcherHost.AwaitNotificationAsync(application, playback, $"曲内時刻 {ticks} ticks の反映");
        }

        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(initial, playback, "曲内時刻 0 ticks の初回反映");
            AssertDisplay(0);
            for (int i = 1; i < expected.Length - 1; i++)
            {
                await AwaitClockApplicationAsync(expected[i].Ticks);
                AssertDisplay(i);
            }

            foreach (int i in new[] { 6, 2, 12, 7 })
            {
                player.CurrentTime = TimeSpan.FromTicks(expected[i].Ticks);
                AssertDisplay(i);
            }
            await AwaitClockApplicationAsync(expected[9].Ticks);
            AssertDisplay(9);

            await AwaitClockApplicationAsync(chart.Duration.Ticks);
            await playback;
            AssertDisplay(expected.Length - 1);

            player.CurrentTime = TimeSpan.Zero;
            AssertDisplay(0);
            player.CurrentTime = chart.Duration + TimeSpan.FromTicks(1);
            AssertDisplay(expected.Length - 1);
        }
        finally
        {
            player.Stop();
            try
            {
                await playback;
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    /// <summary>bmsonの通常／LN衝突を登録順で数え、時刻境界の前後と後退seekでもcomboを二重加算・欠落させない。</summary>
    [TestMethod]
    [DataRow("normal-ln", new long[] { 4800000 })]
    [DataRow("ln-normal", new long[] { 4800000, 9600000 })]
    [DataRow("short-long", new long[] { 4800000, 9600000 })]
    [DataRow("long-short", new long[] { 4800000, 14400000 })]
    [DataRow("stable-channel-order", new long[] { 4800000, 4800000, 4800000, 9600000, 9600000, 14400000, 14400000, 14420000 })]
    [DataRow("later-channel-earlier-head", new long[] { 4800000, 9600000, 12000000, 14400000, 14400000, 14400000 })]
    public void BmsonPlayableConflictsPreserveRegistrationOrderForProgressAndBackwardSeek(string scenario, long[] expectedTicks)
    {
        PlaybackChart chart = BmsonPlaybackFixture.Parse(BmsonPlaybackFixture.ConflictingPlayableInput(scenario));
        using var player = new PlaybackProbe(chart);
        player.LoadResources(); // probeの表示長だけを設定し、音声資源とnative出力は使いません。
        Assert.AreEqual(expectedTicks.Length, player.Chart.TotalNoteCount);
        long[] boundaries = expectedTicks.Distinct().Order().ToArray();
        foreach (long boundary in boundaries.Concat(boundaries.Reverse()))
        {
            player.CurrentTime = TimeSpan.FromTicks(boundary - 1);
            Assert.AreEqual(expectedTicks.Count(tick => tick < boundary), player.Combo, "境界直前と戻りseekの進行");
            player.CurrentTime = TimeSpan.FromTicks(boundary);
            Assert.AreEqual(expectedTicks.Count(tick => tick <= boundary), player.Combo, "境界の進行");
        }
    }

    /// <summary>bmsonの半tickの打点を表示上の偶数tickへ丸め、曲末の同tick打点を漏らさず巻き戻します。</summary>
    [TestMethod]
    public void BmsonDisplayRoundsCountTimesToEvenTicksBeforeSeek()
    {
        PlaybackChart chart = BmsonPlaybackFixture.Parse("""
            {"info":{"init_bpm":5000000},"sound_channels":[{"notes":[{"x":1,"y":1},{"x":1,"y":3},{"x":1,"y":5}]}]}
            """);
        // 1pulseが0.5 tickなので、打点の実時刻0.5、1.5、2.5 tickは表示上の0、2、2 tickになります。
        using var player = new PlaybackProbe(chart, playbackDuration: chart.Duration);
        player.LoadResources();
        foreach ((long ticks, int combo) in new[] { (0L, 1), (1L, 1), (2L, 3), (0L, 1) })
        {
            player.CurrentTime = TimeSpan.FromTicks(ticks);
            Assert.AreEqual(combo, player.Combo, $"曲内時刻 {ticks} ticks");
            Assert.AreEqual((double)combo, player.NoteDensity, $"曲内時刻 {ticks} ticks");
        }
    }

    /// <summary>初期位置の重複lineはmeasureを進めず正位置lineを進行へ反映し、ゼロ量子化と戻りseekでも最終measureを保つ。</summary>
    [TestMethod]
    [DataRow(0, false)]
    [DataRow(1, false)]
    [DataRow(2, false)]
    [DataRow(0, true)]
    [DataRow(1, true)]
    [DataRow(2, true)]
    public async Task BmsonInitialLinesDoNotAdvanceMeasureButQuantizedPositiveLinesDo(int initialLines, bool quantizedToZero)
    {
        string lines = "[" + string.Concat(Enumerable.Repeat("{\"y\":0},", initialLines)) + "{\"y\":240},{\"y\":480}]";
        PlaybackChart chart = BmsonPlaybackFixture.Parse("{\"info\":{\"init_bpm\":" + (quantizedToZero ? "1e1000" : "120")
            + "},\"lines\":" + lines + ",\"sound_channels\":[]}");
        Assert.AreEqual(2, chart.LastMeasure);
        using var player = new PlaybackProbe(chart, initialClockTime: TimeSpan.Zero);
        Task<TimeSpan> initial = player.ArmNextTimeApplication();
        Task playback = player.Start();
        try
        {
            Assert.AreEqual(TimeSpan.Zero, await initial);
            Assert.AreEqual(quantizedToZero ? 2 : 0, player.CurrentMeasure);
            if (!quantizedToZero)
            {
                Assert.AreEqual(TimeSpan.FromSeconds(0.5), await player.SetClockAndArmNextTimeApplication(TimeSpan.FromSeconds(0.5)));
                Assert.AreEqual(1, player.CurrentMeasure);
                Assert.AreEqual(TimeSpan.FromSeconds(1), await player.SetClockAndArmNextTimeApplication(TimeSpan.FromSeconds(1)));
                Assert.AreEqual(2, player.CurrentMeasure);
            }
        }
        finally
        {
            player.Stop();
            try { await playback; } catch (OperationCanceledException) { }
        }
        using var seeker = new PlaybackProbe(chart);
        seeker.LoadResources();
        foreach ((double seconds, int measure) in new[] { (1d, 2), (0.5d, 1), (0d, 0), (1d, 2) })
        {
            seeker.CurrentTime = TimeSpan.FromSeconds(seconds);
            Assert.AreEqual(quantizedToZero ? 2 : measure, seeker.CurrentMeasure);
        }
    }
    /// <summary>再生とcleanupがともに失敗しても両元例外を順序付きで返し、一回cleanup後に停止状態へ終端する。</summary>
    [TestMethod]
    public async Task Start_PreservesPlaybackFailureWhenCleanupAlsoFails()
    {
        using var directory = new TemporaryDirectory();
        Exception playbackFailure = new InvalidOperationException("playback failed");
        Exception cleanupFailure = new InvalidOperationException("cleanup failed");
        var player = new PlaybackProbe(
            new BMSFile(WriteChart(directory)),
            playbackFailure: playbackFailure,
            cleanupFailure: cleanupFailure);

        try
        {
            AggregateException exception = await Assert.ThrowsExactlyAsync<AggregateException>(() => player.Start());

            Assert.AreSame(playbackFailure, exception.InnerExceptions[0]);
            Assert.AreSame(cleanupFailure, exception.InnerExceptions[1]);
            Assert.AreEqual(1, player.CleanupCount);
            Assert.AreEqual(PlayState.Stopped, player.PlayState);
        }
        finally
        {
            try { player.Dispose(); }
            catch (AggregateException failure) when (failure.InnerExceptions.Count == 2
                && ReferenceEquals(playbackFailure, failure.InnerExceptions[0])
                && ReferenceEquals(cleanupFailure, failure.InnerExceptions[1]))
            { }
        }
    }

    /// <summary>自然終了後のcleanup失敗を元例外で返し、演奏終了だけを成功と扱わず一回cleanupする。</summary>
    [TestMethod]
    public async Task Start_PropagatesCleanupFailureAfterNaturalCompletion()
    {
        using var directory = new TemporaryDirectory();
        Exception cleanupFailure = new InvalidOperationException("cleanup failed");
        var player = new PlaybackProbe(
            new BMSFile(WriteChart(directory)),
            playbackDuration: TimeSpan.Zero,
            initialClockTime: TimeSpan.Zero,
            cleanupFailure: cleanupFailure);
        try
        {

            InvalidOperationException actual = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => player.Start());

            Assert.AreSame(cleanupFailure, actual);
            Assert.AreEqual(1, player.CleanupCount);
            Assert.AreEqual(PlayState.Stopped, player.PlayState);
        }
        finally
        {
            try { player.Dispose(); }
            catch (InvalidOperationException failure) when (ReferenceEquals(cleanupFailure, failure)) { }
        }
    }

    /// <summary>bmsonの論理ノートと、同時刻のBPM・STOP・小節線を巻き戻しでも復元し、自然終了は表示終端を保ったまま実cleanup完了まで待ちます。</summary>
    [TestMethod]
    public async Task BmsonDisplayCountsLogicalPositionsAndNaturalCompletionWaitsForCleanup()
    {
        PlaybackChart chart = BmsonPlaybackFixture.Parse("{\"info\":{\"init_bpm\":120},\"sound_channels\":[{\"notes\":[{\"x\":1,\"y\":0,\"l\":240},{\"x\":2,\"y\":120}]}],\"bpm_events\":[{\"y\":240,\"bpm\":60}],\"stop_events\":[{\"y\":240,\"duration\":240}],\"lines\":[{\"y\":240}]}");
        using var cleanupGate = new ManualResetEventSlim(initialState: false);
        using var player = new PlaybackProbe(chart, playbackDuration: chart.Duration, initialClockTime: chart.Duration,
            cleanupGate: cleanupGate);
        player.LoadResources();
        player.CurrentTime = TimeSpan.FromSeconds(0.25);
        Assert.AreEqual(2, player.Combo);
        player.CurrentTime = TimeSpan.FromSeconds(0.5);
        Assert.AreEqual(3, player.Combo);
        Assert.AreEqual(60d, player.CurrentBpm);
        Assert.AreEqual(TimeSpan.FromSeconds(1), player.StopTime);
        Assert.AreEqual(1, player.CurrentMeasure);
        player.CurrentTime = TimeSpan.FromSeconds(0.25);
        Assert.AreEqual(2, player.Combo);
        Assert.AreEqual(120d, player.CurrentBpm);
        Assert.AreEqual(TimeSpan.Zero, player.StopTime);
        Assert.AreEqual(0, player.CurrentMeasure);
        Task playback = player.Start();
        try
        {
            await player.CleanupEntered;
            Assert.IsFalse(playback.IsCompleted, "Startは自然終了の後処理が完了する前に戻ってはいけません。");
            Assert.AreEqual(chart.Duration, player.CurrentTime);
            Assert.AreEqual(3, player.Combo);
        }
        finally
        {
            cleanupGate.Set();
            await playback;
        }

        Assert.AreEqual(chart.Duration, player.CurrentTime);
        Assert.AreEqual(3, player.Combo);
        Assert.AreEqual(1, player.CurrentMeasure);
        Assert.AreEqual(TimeSpan.Zero, player.StopTime);
        Assert.AreEqual(1, player.CleanupCount);
        Assert.AreEqual(PlayState.Stopped, player.PlayState);
    }

    /// <summary>音声frame格子外の再生長でも表示時計がDuration未満なら継続し、到達・超過時だけDurationに揃えて一回終端する。</summary>
    [TestMethod]
    [DataRow(0L)]
    [DataRow(1L)]
    public async Task Start_UsesDurationClockForNonFrameAlignedNaturalCompletion(long overshootTicks)
    {
        using var directory = new TemporaryDirectory();
        var duration = TimeSpan.FromTicks(TimeSpan.TicksPerSecond + 1);
        using var player = new PlaybackProbe(
            new BMSFile(WriteChart(directory)),
            playbackDuration: duration,
            initialClockTime: duration - TimeSpan.FromTicks(1));
        Task<TimeSpan> belowDuration = player.ArmNextTimeApplication();

        Task playback = player.Start();
        Assert.AreEqual(duration - TimeSpan.FromTicks(1), await belowDuration);
        Assert.IsFalse(playback.IsCompleted,
            "The playback clock below Duration must continue even when Duration is off the audio frame grid.");

        Task<TimeSpan> atDuration = player.SetClockAndArmNextTimeApplication(duration + TimeSpan.FromTicks(overshootTicks));
        Assert.AreEqual(duration, await atDuration);
        await playback;

        Assert.AreEqual(duration, player.CurrentTime);
        Assert.AreEqual(duration, player.GetPlaybackPosition().Position);
        Assert.AreEqual(1, player.CleanupCount);
        Assert.AreEqual(PlayState.Stopped, player.PlayState);
    }

    /// <summary>制御tickを保持したまま120/240Hz相当の位置と長時間の経過を照合し、停止・倍率・前後シークの連続性を確認します。</summary>
    [TestMethod]
    [DataRow(120)]
    [DataRow(240)]
    public async Task FrameClockUsesTotalMonotonicElapsedDuringBusyTick(int framesPerSecond)
    {
        using var directory = new TemporaryDirectory();
        var clock = new ManualPlaybackTimestamp();
        var tickEntered = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var tickRelease = new ManualResetEventSlim();
        using var player = new PlaybackProbe(new BMSFile(WriteChart(directory)), clock: clock, onTick: time =>
        {
            if (tickEntered.TrySetResult(time)) { tickRelease.Wait(); }
        });
        player.PlaybackRate = 1.25f;
        Task<(TimeSpan Position, long Revision)>? samples = null;
        Task playback = player.Start();
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(tickEntered.Task, playback, "最初の制御tick");
            Assert.AreEqual(TimeSpan.Zero, await tickEntered.Task);
            samples = ConcurrencyProbe.StartDedicated(() =>
            {
                (TimeSpan Position, long Revision) first = player.GetPlaybackPosition();
                TimeSpan elapsed = TimeSpan.Zero;
                for (int frame = 1; frame <= framesPerSecond; frame++)
                {
                    var next = TimeSpan.FromTicks((long)frame * TimeSpan.TicksPerSecond / framesPerSecond);
                    clock.Advance(next - elapsed);
                    elapsed = next;
                    AssertSample(first.Revision);
                }
                clock.Advance(TimeSpan.FromMinutes(12) + TimeSpan.FromMilliseconds(312.345));
                Assert.AreEqual(TimeSpan.Zero, player.CurrentTime, "描画時計の進行中も保留中の譜面統計は更新しません。");
                return AssertSample(first.Revision);

                (TimeSpan Position, long Revision) AssertSample(long expectedRevision)
                {
                    PlaybackClockFrame sample = player.GetPlaybackFrame();
                    long expectedTicks = (long)(clock.Read() * (decimal)TimeSpan.TicksPerSecond / Stopwatch.Frequency * 1.25m);
                    Assert.AreEqual(expectedRevision, sample.Revision);
                    Assert.AreEqual(1.25, sample.Rate);
                    Assert.IsTrue(Math.Abs(expectedTicks - sample.Position.Ticks) <= 1,
                        $"expected {expectedTicks} ticks, actual {sample.Position.Ticks}");
                    return (sample.Position, sample.Revision);
                }
            });
            ConcurrencyProbe.AssertCompletesWhileHeld(samples, "制御tick保留中の長時間の表示時計", playback);
            (TimeSpan position, long revision) = await samples;
            tickRelease.Set();

            player.PlaybackRate = 2f;
            Assert.AreEqual((position, revision), player.GetPlaybackPosition());
            clock.Advance(TimeSpan.FromMilliseconds(250));
            position += TimeSpan.FromMilliseconds(500);
            Assert.AreEqual((position, revision), player.GetPlaybackPosition());
            player.Pause();
            player.PlaybackRate = 1.25f;
            clock.Advance(TimeSpan.FromSeconds(8));
            Assert.AreEqual((position, revision), player.GetPlaybackPosition());

            player.CurrentTime = TimeSpan.FromMinutes(20);
            Assert.AreEqual((TimeSpan.FromMinutes(20), ++revision), player.GetPlaybackPosition());
            player.CurrentTime = TimeSpan.FromSeconds(3);
            Assert.AreEqual((TimeSpan.FromSeconds(3), ++revision), player.GetPlaybackPosition());
            player.Pause();
            clock.Advance(TimeSpan.FromMilliseconds(400));
            Assert.AreEqual((TimeSpan.FromMilliseconds(3500), revision), player.GetPlaybackPosition());
        }
        finally
        {
            tickRelease.Set();
            try
            {
                if (samples != null) { await samples; }
            }
            finally
            {
                player.Stop();
                await Assert.ThrowsAsync<OperationCanceledException>(() => playback);
            }
        }

        (TimeSpan Position, long Revision) stopped = player.GetPlaybackPosition();
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.AreEqual(stopped, player.GetPlaybackPosition());
    }

    /// <summary>短音と長いLNの実経過を倍率切替・一時停止・シークで照合し、停止位置の拍グローを保ちます。</summary>
    [TestMethod]
    public async Task ViewerEffectsUseElapsedPlaybackAcrossRateChangesPauseAndSeek()
    {
        using var directory = new TemporaryDirectory();
        string path = directory.File("effect-clock.bmson");
        File.WriteAllText(path, """
            {"info":{"init_bpm":120,"resolution":1000},
             "sound_channels":[{"name":"key.wav","notes":[
               {"x":1,"y":200},{"x":2,"y":0,"l":8000,"t":1},{"x":3,"y":340}]}]}
            """);
        var clock = new ManualPlaybackTimestamp();
        using var player = new PlaybackProbe(PlaybackChart.Load(path), clock: clock);
        var data = new PlaybackChartViewerData(player.Chart.CreateDisplayData());
        PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default with
        {
            Mode = PlaybackChartViewerMode.Game,
            Skin = PlaybackViewerSkin.Default with
            {
                ShowKeyBeam = true,
                ShowHitGlow = true,
                ShowHitExplosion = true,
                HitExplosionSkin = PlaybackChartViewerHitExplosionSkin.Standard,
                HeldLongExplosionSkin = PlaybackChartViewerHeldLongExplosionSkin.SmogStar,
                ShowJudgmentText = true,
            },
        };
        var layout = new PlaybackChartViewerLanes(new PlaybackChartViewerPlacement(data.LaneMode, settings), settings);
        var frame = new PlaybackChartViewerFrame();
        Task playback = player.Start();
        try
        {
            clock.Advance(TimeSpan.FromMilliseconds(150));
            player.PlaybackRate = 2;
            clock.Advance(TimeSpan.FromMilliseconds(30));
            PlaybackClockFrame beforePause = player.GetPlaybackFrame();
            Assert.AreEqual(2d, beforePause.Rate);
            Assert.AreEqual(0.21, beforePause.Position.TotalSeconds, 1e-6);
            Read(beforePause);
            AssertPmsAnimation(beforePause);
            AssertEffects(0.08, 0.08, 0.18, 0.02);
            Assert.AreEqual(0.42, frame.GlowPhase.GetValueOrDefault(), 1e-6);

            player.Pause();
            player.PlaybackRate = 0.75f;
            player.PlaybackRate = 0.5f;
            clock.Advance(TimeSpan.FromSeconds(8));
            PlaybackClockFrame paused = player.GetPlaybackFrame();
            Assert.AreEqual(beforePause.Position, paused.Position);
            Assert.AreEqual(beforePause.Revision, paused.Revision);
            Assert.AreEqual(0.5, paused.Rate);
            Read(paused);
            AssertPmsAnimation(paused);
            AssertEffects(0.08, 0.08, 0.18, 0.02);
            Assert.AreEqual(0.42, frame.GlowPhase.GetValueOrDefault(), 1e-6);

            player.Pause();
            clock.Advance(TimeSpan.FromMilliseconds(80));
            Read(player.GetPlaybackFrame());
            AssertEffects(double.PositiveInfinity, 0.16, 0.26, 0.10);

            clock.Advance(TimeSpan.FromMilliseconds(420));
            Read(player.GetPlaybackFrame());
            Assert.IsEmpty(frame.Judgments);
            Assert.AreEqual(0.68, Held().PressAge, 1e-6);
            Assert.HasCount(1, frame.Effects);

            player.CurrentTime = TimeSpan.FromMilliseconds(210);
            PlaybackClockFrame sought = player.GetPlaybackFrame();
            Assert.AreEqual(paused.Revision + 1, sought.Revision);
            Read(sought);
            AssertPmsAnimation(sought);
            AssertEffects(double.PositiveInfinity, 0.22, 0.42, 0.08);

            Read(beforePause);
            AssertPmsAnimation(beforePause);
            AssertEffects(0.08, 0.08, 0.18, 0.02);
        }
        finally
        {
            player.Stop();
            await Assert.ThrowsAsync<OperationCanceledException>(() => playback);
        }

        void Read(PlaybackClockFrame sample) => data.Collect(sample, 256, 1, settings, frame, layout);

        // 一時停止・シーク後も同じ210msの曲内位置では、実時間の打鍵演出とは独立して同じ拍拡大と表情です。
        static void AssertPmsAnimation(PlaybackClockFrame sample)
        {
            var pms = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Popn9, 120, 120, [], [], []));
            var animation = new PlaybackChartViewerFrame();
            pms.Collect(sample, 256, 1, PlaybackViewerPreferences.Default.Resolve(PlaybackSkinMode.Keys9), animation);
            Assert.AreEqual(0.061846659978068, animation.Pulse, 1e-6);
            Assert.IsFalse(animation.ClosedEyes);
        }

        PlaybackChartViewerEffectAt Held()
        {
            PlaybackChartViewerEffectAt held = frame.Effects.Single(effect => effect.Lane == 2);
            Assert.IsTrue(held.IsHeld);
            return held;
        }

        void AssertEffects(double pressAge, double hitAge, double holdAge, double judgmentAge)
        {
            PlaybackChartViewerEffectAt tap = frame.Effects.Single(effect => effect.Lane == 1);
            if (double.IsPositiveInfinity(pressAge))
            {
                Assert.IsTrue(double.IsPositiveInfinity(tap.PressAge));
            }
            else
            {
                Assert.AreEqual(pressAge, tap.PressAge, 1e-6);
            }
            Assert.AreEqual(hitAge, tap.HitAge, 1e-6);
            PlaybackChartViewerEffectAt held = Held();
            Assert.AreEqual(holdAge, held.PressAge, 1e-6);
            Assert.AreEqual(holdAge, held.HeldBombAge, 1e-6);
            Assert.AreEqual(judgmentAge, frame.Judgments.Single().Age, 1e-6);
        }
    }

    /// <summary>開始準備に失敗した場合はtickを始めず元失敗を返し、一回cleanupして停止する。</summary>
    [TestMethod]
    public async Task Start_CleansUpOnceWhenPreparationFails()
    {
        using var directory = new TemporaryDirectory();
        Exception preparationFailure = new InvalidOperationException("preparation failed");
        using var player = new PlaybackProbe(
            new BMSFile(WriteChart(directory)),
            preparationFailure: preparationFailure);

        InvalidOperationException actual = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => player.Start());

        Assert.AreSame(preparationFailure, actual);
        Assert.AreEqual(0, player.TickCount);
        Assert.AreEqual(1, player.CleanupCount);
        Assert.AreEqual(PlayState.Stopped, player.PlayState);
    }

    /// <summary>Stopは取消後のcleanup実終端まで戻らず、その後に停止状態と時刻ゼロを公開する。</summary>
    [TestMethod]
    public async Task Stop_WaitsForCleanupBeforeResettingPlaybackState()
    {
        using var directory = new TemporaryDirectory();
        using var cleanupGate = new ManualResetEventSlim(initialState: false);
        using var player = new PlaybackProbe(
            new BMSFile(WriteChart(directory)),
            cleanupGate: cleanupGate);

        Task playback = player.Start();
        player.CurrentTime = TimeSpan.FromSeconds(2);
        (TimeSpan Position, long Revision) beforeStop = player.GetPlaybackPosition();
        var stop = Task.Run(player.Stop);
        Task<(TimeSpan Position, long Revision)>? sample = null;

        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(player.CleanupEntered, playback, "Stopからの再生後処理");
            Assert.IsFalse(stop.IsCompleted, "Stopは再生後処理の完了前に戻ってはいけません。");
            sample = ConcurrencyProbe.StartDedicated(player.GetPlaybackPosition);
            ConcurrencyProbe.AssertCompletesWhileHeld(sample, "再生後処理中の表示時計", playback);
            Assert.AreEqual(beforeStop, await sample, "後処理中は停止した位置と世代を維持します。");
        }
        finally
        {
            cleanupGate.Set();
            try
            {
                if (sample != null) { await sample; }
            }
            finally
            {
                await Task.WhenAll(stop, Assert.ThrowsExactlyAsync<OperationCanceledException>(() => playback));
            }
        }

        Assert.AreEqual(1, player.CleanupCount);
        Assert.AreEqual(PlayState.Stopped, player.PlayState);
        Assert.AreEqual(TimeSpan.Zero, player.CurrentTime);
        Assert.AreEqual((TimeSpan.Zero, beforeStop.Revision + 1), player.GetPlaybackPosition());
    }

    /// <summary>worker開始前のStopでも取消済みworkerのcleanupを待ち、tickなしで一回終端して開始Taskへ取消を返す。</summary>
    [TestMethod]
    public async Task Stop_CancelsBeforeWorkerStartsAndJoinsItsCleanup()
    {
        using var directory = new TemporaryDirectory();
        using var scheduler = new QueuedTaskScheduler();
        using var player = new PlaybackProbe(new BMSFile(WriteChart(directory)));
        Task<Task> startDispatch = Task.Factory.StartNew(
            player.Start,
            CancellationToken.None,
            TaskCreationOptions.None,
            scheduler);
        scheduler.ExecuteNext();
        Task playback = await startDispatch;
        var cancellationRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenRegistration registration = player.PlaybackCancellationToken.Register(
            () => cancellationRequested.TrySetResult());

        var stop = Task.Run(player.Stop);
        await cancellationRequested.Task;
        Assert.IsFalse(stop.IsCompleted, "Stopは未開始の再生Taskをcleanup完了まで待つ必要があります。");
        Assert.AreEqual(1, scheduler.PendingCount);

        var worker = Task.Run(scheduler.ExecuteNext);
        await worker;
        await stop;
        scheduler.ExecuteAll();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => playback);

        Assert.AreEqual(0, player.TickCount);
        Assert.AreEqual(1, player.CleanupCount);
        Assert.AreEqual(PlayState.Stopped, player.PlayState);
    }

    private static string WriteChart(TemporaryDirectory directory)
    {
        string path = directory.File("control-chart.bms");
        File.WriteAllText(
            path,
            "#PLAYER 1\n#TITLE control boundary\n#BPM 120\n#00011:00\n",
            Encoding.ASCII);
        return path;
    }

    /// <summary>BMSの小節頭へ厳密に前後移動し、#000を含め、同時刻の二つの頭を越えます。曲長に余裕があっても最終小節末を移動先に含めません。</summary>
    [TestMethod]
    public async Task BmsMeasureJumpsUseHeadsAndSkipCoincidentTimes()
    {
        using var directory = new TemporaryDirectory();
        string path = directory.File("measure-heads.bms");
        File.WriteAllText(path, """
            #PLAYER 1
            #BPM 120
            #00011:01
            #00102:0.00000001
            #00111:01
            #00211:01
            #00311:01
            """, Encoding.ASCII);

        await CheckMeasureJumps(PlaybackChart.Load(path), hasLines: true);
    }

    /// <summary>bmsonの欠落・nullの初期線と4拍間隔を実パーサー経由で確認し、明示空は線を追加せず、明示線が同時刻なら一操作で越えます。</summary>
    [TestMethod]
    [DataRow("", true)]
    [DataRow(",\"lines\":null", true)]
    [DataRow(",\"lines\":[]", false)]
    [DataRow(",\"lines\":[{\"y\":0},{\"y\":960},{\"y\":960},{\"y\":1920}]", true)]
    public async Task BmsonMeasureJumpsDistinguishMissingAndExplicitLines(string lines, bool hasLines)
    {
        PlaybackChart chart = BmsonPlaybackFixture.Parse(
            "{\"info\":{\"init_bpm\":120,\"resolution\":240},\"sound_channels\":[{\"notes\":[{\"x\":1,\"y\":2160}]}]"
            + lines + "}");
        await CheckMeasureJumps(chart, hasLines);
    }

    private static async Task CheckMeasureJumps(PlaybackChart chart, bool hasLines)
    {
        using var player = new PlaybackProbe(chart, playbackDuration: TimeSpan.FromSeconds(7), initialClockTime: TimeSpan.Zero);
        Assert.AreEqual(BMSPlaybackPracticeState.Empty, player.GetPracticeState());
        Task playback = player.Start();
        try
        {
            Assert.IsFalse(player.GetPracticeState().CanSeekNextMeasure, "Playingのときは小節移動を無効にします。");
            player.SeekAdjacentMeasure(forward: true);
            Assert.AreEqual(TimeSpan.Zero, player.CurrentTime);
            player.Pause();
            player.CurrentTime = TimeSpan.Zero;
            Assert.IsFalse(player.GetPracticeState().CanSeekPreviousMeasure);
            Assert.AreEqual(hasLines, player.GetPracticeState().CanSeekNextMeasure);
            if (hasLines)
            {
                player.SeekAdjacentMeasure(forward: true);
                Assert.AreEqual(TimeSpan.FromSeconds(2), player.CurrentTime);
                player.SeekAdjacentMeasure(forward: true);
                Assert.AreEqual(TimeSpan.FromSeconds(4), player.CurrentTime, "同時刻の線を全部越えます。");
                Assert.IsFalse(player.GetPracticeState().CanSeekNextMeasure, "末尾には次の小節頭がありません。");
                player.SeekAdjacentMeasure(forward: true);
                Assert.AreEqual(TimeSpan.FromSeconds(4), player.CurrentTime);
                player.SeekAdjacentMeasure(forward: false);
                Assert.AreEqual(TimeSpan.FromSeconds(2), player.CurrentTime);
                player.SeekAdjacentMeasure(forward: false);
                Assert.AreEqual(TimeSpan.Zero, player.CurrentTime, "前方から初期線へ戻れます。");
                player.CurrentTime = TimeSpan.FromSeconds(3);
                player.SeekAdjacentMeasure(forward: false);
                Assert.AreEqual(TimeSpan.FromSeconds(2), player.CurrentTime, "小節途中からは現在小節の頭です。");
            }
            else
            {
                player.CurrentTime = TimeSpan.FromSeconds(3);
                Assert.IsFalse(player.GetPracticeState().CanSeekPreviousMeasure);
                Assert.IsFalse(player.GetPracticeState().CanSeekNextMeasure);
                player.SeekAdjacentMeasure(forward: false);
                player.SeekAdjacentMeasure(forward: true);
                Assert.AreEqual(TimeSpan.FromSeconds(3), player.CurrentTime);
            }
            Assert.AreEqual(PlayState.Paused, player.PlayState);
        }
        finally
        {
            player.Stop();
            await Assert.ThrowsAsync<OperationCanceledException>(() => playback);
        }
    }

    /// <summary>正曲長のPlay/Pauseで採った候補は片端ずつ表示でき、区間の両境界・反転・区間外シーク・明示停止・同一譜面の再開始で契約どおりに変わります。</summary>
    [TestMethod]
    public async Task LoopCandidatesAndManualSeekFollowTheClosedInterval()
    {
        using var directory = new TemporaryDirectory();
        using var player = new PlaybackProbe(new BMSFile(WriteChart(directory)),
            playbackDuration: TimeSpan.FromSeconds(10), initialClockTime: TimeSpan.Zero);
        player.SetLoopPoint(isStart: true);
        Assert.AreEqual(BMSPlaybackPracticeState.Empty, player.GetPracticeState());
        Task playback = player.Start();
        var a = TimeSpan.FromSeconds(2);
        var b = TimeSpan.FromSeconds(4);
        try
        {
            player.CurrentTime = a;
            player.SetLoopPoint(isStart: true);
            Assert.AreEqual(a, player.GetPracticeState().LoopStart);
            Assert.IsNull(player.GetPracticeState().LoopEnd);
            player.SetLoopEnabled(true);
            Assert.IsFalse(player.GetPracticeState().IsLoopEnabled);

            player.Pause();
            player.CurrentTime = b;
            player.SetLoopPoint(isStart: false);
            player.SetLoopEnabled(true);
            Assert.AreEqual(b, player.CurrentTime, "閉区間のBからONにしても、一時停止中は時刻を変えません。");
            player.CurrentTime = a;
            Assert.IsTrue(player.GetPracticeState().IsLoopEnabled);
            player.CurrentTime = b;
            Assert.IsTrue(player.GetPracticeState().IsLoopEnabled);
            player.CurrentTime = TimeSpan.FromSeconds(3);
            player.SetLoopPoint(isStart: true);
            Assert.IsTrue(player.GetPracticeState().IsLoopEnabled, "正順の再設定で反復を維持します。");
            player.CurrentTime = b;
            player.SetLoopPoint(isStart: true);
            Assert.IsFalse(player.GetPracticeState().IsLoopEnabled, "同値の候補は保持して反復を解除します。");
            Assert.AreEqual(b, player.GetPracticeState().LoopStart);
            player.CurrentTime = TimeSpan.FromSeconds(5);
            player.SetLoopPoint(isStart: true);
            Assert.AreEqual(TimeSpan.FromSeconds(5), player.GetPracticeState().LoopStart);
            Assert.AreEqual(b, player.GetPracticeState().LoopEnd);
            Assert.IsFalse(player.GetPracticeState().HasLoopRange, "逆順の候補は保持します。");

            player.CurrentTime = a;
            player.SetLoopPoint(isStart: true);
            Assert.IsFalse(player.GetPracticeState().IsLoopEnabled, "正順に戻しても再度ONにする操作が必要です。");
            player.SetLoopEnabled(true);
            player.SeekBy(TimeSpan.FromSeconds(-1));
            Assert.AreEqual(TimeSpan.FromSeconds(1), player.CurrentTime);
            Assert.IsFalse(player.GetPracticeState().IsLoopEnabled);
            Assert.AreEqual(a, player.GetPracticeState().LoopStart);
            Assert.AreEqual(b, player.GetPracticeState().LoopEnd);
            player.SetLoopEnabled(true);
            Assert.AreEqual(a, player.CurrentTime, "範囲外からONにした時だけ直ちにAへ移動します。");
            Assert.AreEqual(PlayState.Paused, player.PlayState);
            player.SetLoopEnabled(false);
            Assert.IsFalse(player.GetPracticeState().IsLoopEnabled);
            Assert.AreEqual(a, player.CurrentTime);

            player.Pause();
            player.CurrentTime = TimeSpan.FromSeconds(5);
            player.SetLoopEnabled(true);
            Assert.AreEqual(a, player.CurrentTime);
            Assert.AreEqual(PlayState.Playing, player.PlayState, "区間外からの有効化でも再生中の状態を保ちます。");
        }
        finally
        {
            player.Stop();
            await Assert.ThrowsAsync<OperationCanceledException>(() => playback);
        }

        Assert.AreEqual(BMSPlaybackPracticeState.Empty, player.GetPracticeState());
        playback = player.Start();
        try
        {
            BMSPlaybackPracticeState restarted = player.GetPracticeState();
            Assert.IsTrue(restarted.CanSetLoopPoint);
            Assert.IsNull(restarted.LoopStart);
            Assert.IsNull(restarted.LoopEnd);
            Assert.IsFalse(restarted.IsLoopEnabled);
        }
        finally
        {
            player.Stop();
            await Assert.ThrowsAsync<OperationCanceledException>(() => playback);
        }
    }

    /// <summary>描画が指定した先の時刻を既存区間で評価してBに収め、音声制御がAに折り返すまでは旧世代を保ちます。</summary>
    [TestMethod]
    public async Task FrameClockHoldsLoopEndUntilControlTickFoldsToStart()
    {
        using var directory = new TemporaryDirectory();
        var clock = new ManualPlaybackTimestamp();
        var tickEntered = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        var foldedTick = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var tickRelease = new ManualResetEventSlim();
        bool holdTick = false;
        using var player = new PlaybackProbe(new BMSFile(WriteChart(directory)), playbackDuration: TimeSpan.FromSeconds(10),
            clock: clock, onTick: time =>
            {
                if (!Volatile.Read(ref holdTick)) { return; }
                if (tickEntered.TrySetResult(time)) { tickRelease.Wait(); }
                else { foldedTick.TrySetResult(time); }
            });
        var loopStart = TimeSpan.FromSeconds(2);
        var loopEnd = TimeSpan.FromSeconds(4);
        Task<PlaybackClockFrame>? sample = null;
        Task playback = player.Start();
        try
        {
            player.Pause();
            player.CurrentTime = loopStart;
            player.SetLoopPoint(isStart: true);
            player.CurrentTime = loopEnd;
            player.SetLoopPoint(isStart: false);
            player.SetLoopEnabled(true);
            player.CurrentTime = loopStart;
            long revision = player.GetPlaybackPosition().Revision;
            player.PlaybackRate = 2;

            Volatile.Write(ref holdTick, true);
            player.Pause();
            await TestUiDispatcherHost.AwaitNotificationAsync(tickEntered.Task, playback, "反復区間での制御tick");
            Assert.AreEqual(loopStart, await tickEntered.Task);

            sample = ConcurrencyProbe.StartDedicated(() =>
            {
                long now = clock.Read();
                PlaybackClockFrame inRange = player.GetPlaybackFrame(now + Stopwatch.Frequency / 2);
                Assert.AreEqual(3d, inRange.Position.TotalSeconds, 1e-6);
                Assert.AreEqual(revision, inRange.Revision);
                Assert.AreEqual(2d, inRange.Rate);
                Assert.AreEqual(loopStart, player.GetPlaybackFrameAtSystemTimestamp(Stopwatch.GetTimestamp() + 30 * Stopwatch.Frequency).Position,
                    "注入した時刻と実QPCの原点を混ぜません。");

                // 注入時計自体は動かさず、曲末には届かない5秒の評価だけを制御lockの外から要求します。
                PlaybackClockFrame predicted = player.GetPlaybackFrame(now + Stopwatch.Frequency * 3 / 2);
                Assert.AreEqual((loopStart, revision), player.GetPlaybackPosition());
                clock.Advance(TimeSpan.FromSeconds(1.5));
                Assert.AreEqual(predicted, player.GetPlaybackFrame());
                return predicted;
            });
            ConcurrencyProbe.AssertCompletesWhileHeld(sample, "制御tick保留中の反復区間の表示時計", playback);
            PlaybackClockFrame atEnd = await sample;
            Assert.AreEqual((loopEnd, revision), (atEnd.Position, atEnd.Revision));
            Assert.AreEqual(2d, atEnd.AgeSince(TimeSpan.FromSeconds(1)), 1e-6);
            tickRelease.Set();
            await TestUiDispatcherHost.AwaitNotificationAsync(foldedTick.Task, playback, "反復区間の折返し");
            Assert.AreEqual(loopStart, await foldedTick.Task);
            PlaybackClockFrame folded = player.GetPlaybackFrame();
            Assert.AreEqual((loopStart, revision + 1), (folded.Position, folded.Revision));
            Assert.AreEqual(0.5, folded.AgeSince(TimeSpan.FromSeconds(1)), 1e-6);
            Assert.IsFalse(playback.IsCompleted);
        }
        finally
        {
            tickRelease.Set();
            try
            {
                if (sample != null) { await sample; }
            }
            finally
            {
                player.Stop();
                try { await playback; }
                catch (OperationCanceledException) { }
            }
        }
    }

    /// <summary>演奏時計が動作中でも曲長0なら端点設定と小節移動を受け付けません。</summary>
    [TestMethod]
    public async Task PracticeActionsRequirePositiveDuration()
    {
        using var directory = new TemporaryDirectory();
        using var scheduler = new QueuedTaskScheduler();
        using var player = new PlaybackProbe(new BMSFile(WriteChart(directory)), playbackDuration: TimeSpan.Zero);
        Task<Task> dispatch = Task.Factory.StartNew(player.Start, CancellationToken.None, TaskCreationOptions.None, scheduler);
        scheduler.ExecuteNext();
        Task playback = await dispatch;
        try
        {
            Assert.AreEqual(PlayState.Playing, player.PlayState);
            player.SetLoopPoint(isStart: true);
            player.SetLoopPoint(isStart: false);
            player.SetLoopEnabled(true);
            Assert.AreEqual(BMSPlaybackPracticeState.Empty, player.GetPracticeState());
            player.Pause();
            player.SeekAdjacentMeasure(forward: true);
            Assert.AreEqual(TimeSpan.Zero, player.CurrentTime);
            Assert.AreEqual(TimeSpan.Zero, player.GetPlaybackPosition().Position);
            Assert.AreEqual(BMSPlaybackPracticeState.Empty, player.GetPracticeState());
        }
        finally
        {
            if (player.PlayState == PlayState.Paused) { player.Pause(); }
            scheduler.ExecuteAll();
            await playback;
        }
    }

    private sealed class PlaybackProbe : BMSPlayer<NullImageLoader>
    {
        private readonly ManualPlaybackTimestamp clock;
        private readonly Exception? playbackFailure;
        private readonly Exception? preparationFailure;
        private readonly Exception? cleanupFailure;
        private readonly TimeSpan? playbackDuration;
        private readonly TimeSpan? initialClockTime;
        private readonly ManualResetEventSlim? cleanupGate;
        private readonly Action<TimeSpan>? onTick;

        internal PlaybackProbe(PlaybackChart chart, Exception? playbackFailure = null, Exception? preparationFailure = null,
            Exception? cleanupFailure = null, TimeSpan? playbackDuration = null, TimeSpan? initialClockTime = null,
            ManualResetEventSlim? cleanupGate = null, ManualPlaybackTimestamp? clock = null, Action<TimeSpan>? onTick = null)
            : base(chart, (clock ??= new()).Read)
        {
            this.clock = clock;
            this.playbackFailure = playbackFailure;
            this.preparationFailure = preparationFailure;
            this.cleanupFailure = cleanupFailure;
            this.playbackDuration = playbackDuration;
            this.initialClockTime = initialClockTime;
            this.cleanupGate = cleanupGate;
            this.onTick = onTick;
        }

        internal PlaybackProbe(BMSFile bms, Exception? playbackFailure = null, Exception? preparationFailure = null,
            Exception? cleanupFailure = null, TimeSpan? playbackDuration = null, TimeSpan? initialClockTime = null,
            ManualResetEventSlim? cleanupGate = null, ManualPlaybackTimestamp? clock = null, Action<TimeSpan>? onTick = null)
            : this(PlaybackChart.FromBms(bms), playbackFailure, preparationFailure, cleanupFailure,
                playbackDuration, initialClockTime, cleanupGate, clock, onTick)
        { }

        private readonly TaskCompletionSource cleanupEntered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource<TimeSpan>? nextTimeApplication;
        private int tickCount;
        private int cleanupCount;

        internal Task CleanupEntered => cleanupEntered.Task;

        internal int TickCount => Volatile.Read(ref tickCount);

        internal int CleanupCount => Volatile.Read(ref cleanupCount);

        internal CancellationToken PlaybackCancellationToken =>
            taskTokenSource?.Token ?? throw new InvalidOperationException("Playback has not started.");

        internal Task<TimeSpan> ArmNextTimeApplication()
        {
            lock (playbackControlSync)
            {
                return CreateNextTimeApplication();
            }
        }

        internal Task<TimeSpan> SetClockAndArmNextTimeApplication(TimeSpan time)
        {
            lock (playbackControlSync)
            {
                Task<TimeSpan> application = CreateNextTimeApplication();
                clock.Advance(time - GetPlaybackPosition().Position);
                return application;
            }
        }

        private Task<TimeSpan> CreateNextTimeApplication()
        {
            var source = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<TimeSpan> task = source.Task;
            _ = Interlocked.Exchange(ref nextTimeApplication, source);
            return task;
        }

        /// <summary>音源を使わないテスト用の再生長を準備します。</summary>
        public override void LoadResources()
        {
            Duration = playbackDuration ?? TimeSpan.FromHours(1);
        }

        protected override void OnPlaybackStarting()
        {
            LoadResources();
            if (initialClockTime is TimeSpan time)
            {
                CurrentTime = time;
            }
            if (preparationFailure != null)
            {
                throw preparationFailure;
            }
        }

        protected override void OnPlaybackTick(TimeSpan playbackTime)
        {
            Interlocked.Increment(ref tickCount);
            onTick?.Invoke(playbackTime);
            if (playbackFailure != null)
            {
                throw playbackFailure;
            }
        }

        protected override void ForwardTo(TimeSpan time)
        {
            base.ForwardTo(time);
            Interlocked.Exchange(ref nextTimeApplication, null)?.TrySetResult(CurrentTime);
        }

        protected override void OnPlaybackStopping()
        {
            Interlocked.Increment(ref cleanupCount);
            cleanupEntered.TrySetResult();
            cleanupGate?.Wait();
            if (cleanupFailure != null)
            {
                throw cleanupFailure;
            }
        }
    }

    private sealed class QueuedTaskScheduler : TaskScheduler, IDisposable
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
                throw new InvalidOperationException("再生Taskが制御schedulerへ登録されていません。");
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

        public void Dispose()
        {
            ExecuteAll();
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
