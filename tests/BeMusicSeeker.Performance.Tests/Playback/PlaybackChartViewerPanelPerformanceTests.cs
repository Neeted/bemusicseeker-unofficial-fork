#nullable enable
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Processes;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using Ribbit.BMS;
using Ribbit.Media.Audio;
using static BeMusicSeeker.TestSupport.Components.PlaybackPanelTestSupport;

namespace BeMusicSeeker.Tests;

/// <summary>実パネルと実PCMを接続し、画像面のWPF更新と、大型譜面面のDXGI提示をそれぞれ測ります。</summary>
[TestClass]
[DoNotParallelize]
public sealed class PlaybackChartViewerPanelPerformanceTests
{
    private const int SampleRateHz = 48000;
    private const string NumberedVideo = "index-mpeg2.mpg";
    private const double VideoStartSeconds = 0.25;
    private const int VideoFramesPerSecond = 25;

    /// <summary>各入力条件の性能観測と構造的な検査結果を記録します。</summary>
    public TestContext TestContext { get; set; } = null!;

    /// <summary>通常の4配置、短音BGMと可視集中で、譜面の採用、前後シークでの曲位置と実音、自然終了、次曲と停止の回収を比較します。</summary>
    /// <remarks>共有STAとsuiteの専有実行を使います。時刻は固定1倍の音声時計で進め、機器に依存する性能閾値を設けません。</remarks>
    [TestMethod]
    [TestCategory("Suite.audio")]
    public void EmbeddedPanel_ReportsImageAndChartPlayback()
    {
        var deadline = ProcessDeadline.FromSuiteEnvironment(TimeSpan.FromSeconds(300));
        using var cancellation = new CancellationTokenSource(deadline.Remaining);
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = workspace.RootDirectory;
        WriteAudio(directory);
        Workload[] workloads =
        [
            WriteNormal(directory, "SP", "beat-7k", PlaybackLaneMode.Beat7, 8),
            WriteNormal(directory, "DP", "beat-14k", PlaybackLaneMode.Beat14, 16),
            WriteNormal(directory, "24鍵", "keyboard-24k", PlaybackLaneMode.Keyboard24, 25),
            WriteNormal(directory, "48鍵", "keyboard-24k-double", PlaybackLaneMode.Keyboard48, 51),
            WriteBgm(directory),
            WriteVisible(directory, 512),
            WriteVisible(directory, 65536),
        ];
        ChartFile replacement = WriteBmson(directory, "交換用", "popn-9k", "negative.wav",
            Enumerable.Range(1, 24).Select(i => (Lane: 3, Pulse: 120 * i)));
        Settings audioSettings = CreateAudioSettings();

        for (int index = 0; index < workloads.Length; index++)
        {
            Workload workload = workloads[index];
            // 一方に毎回ウォームアップの負担が偏らないよう、入力ごとに比較順を交替します。
            foreach (bool enabled in new[] { index % 2 != 0, index % 2 == 0 })
            {
                cancellation.Token.ThrowIfCancellationRequested();
                TestUiDispatcherHost.RunWindowTest(scope => Measure(scope, workload, replacement, enabled, audioSettings, cancellation.Token));
            }
        }
    }

    /// <summary>通常SPと可視打点が集中する譜面の各々でBGA表示を比較し、前後シークで該当する番号の動画フレームが表示されることを確認します。</summary>
    /// <remarks>音声の実取得とDXGI提示成功間隔、シーク、自然終了、次曲、停止、作業セットを記録します。動画の番号は実バッファーから確認します。</remarks>
    [TestMethod]
    [TestCategory("Suite.audio")]
    public void EmbeddedPanel_ReportsChartPlaybackWithAndWithoutVideoBga()
    {
        var deadline = ProcessDeadline.FromSuiteEnvironment(TimeSpan.FromSeconds(300));
        using var cancellation = new CancellationTokenSource(deadline.Remaining);
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = workspace.RootDirectory;
        string videoPath = workspace.GetPath(NumberedVideo);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "video", NumberedVideo), videoPath);
        WriteAudio(directory);
        Workload[] workloads =
        [
            WriteNormal(directory, "SP-MPEG2", "beat-7k", PlaybackLaneMode.Beat7, 8, NumberedVideo),
            WriteVisible(directory, 65536, NumberedVideo),
        ];
        ChartFile replacement = WriteBmson(directory, "交換用", "popn-9k", "negative.wav",
            Enumerable.Range(1, 24).Select(i => (Lane: 3, Pulse: 120 * i)));
        Settings audioSettings = CreateAudioSettings();

        for (int index = 0; index < workloads.Length; index++)
        {
            Workload workload = workloads[index];
            foreach (bool showBga in new[] { index % 2 != 0, index % 2 == 0 })
            {
                cancellation.Token.ThrowIfCancellationRequested();
                TestUiDispatcherHost.RunWindowTest(scope => Measure(scope, workload, replacement, enabled: true,
                    audioSettings, cancellation.Token, showBga, videoPath));
            }
        }
    }

    private static Settings CreateAudioSettings()
    {
        Settings audioSettings = TestSettingsFactory.CreateIsolatedSettings();
        audioSettings.PlayerSampleRate = SampleRate.SAMPLE_RATE_48000Hz;
        audioSettings.PlayerResamplingQuality = 5;
        audioSettings.uBMplayVolume = 50;
        return audioSettings;
    }

    private void Measure(TestWindowPresentationScope scope, Workload workload, ChartFile replacement, bool enabled,
        Settings audioSettings, CancellationToken token, bool showBga = false, string? videoPath = null)
    {
        var settings = new InMemoryPlaybackSettingsStore
        {
            PlayerPanelState = PlayerPanelState.TITLE_LARGE,
            PlayerPanelExpandedView = enabled ? PlayerPanelExpandedView.BMS_PLAYER : PlayerPanelExpandedView.SOUND_ONLY,
            PlayerVolume = 50,
            SinglePlay = true,
        };
        // 全測定譜面と交換用譜面の寸法・実際の判定位置（高さ256のうち192 DIP）を揃えます。
        var skin = new PlaybackViewerSkin
        {
            KeyWidth = 15,
            BlackKeyWidth = 15,
            ScratchWidth = 30,
            LaneLineThickness = 1,
            ViewHeight = 256,
            LiftDip = 64,
            JudgmentLineThickness = 2,
            HighlightHeldLong = false,
            ShowHitExplosion = false,
            ShowKeyBeam = false,
            ShowJudgmentText = false,
            ShowHitGlow = false,
        };
        settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with
        {
            SeekDisplay = PlaybackViewerSeekDisplay.Standard,
            ShowBga = showBga,
            Chart = new()
            {
                Mode = workload.UsesGameAxis ? PlaybackChartViewerMode.Game : PlaybackChartViewerMode.Time,
                TimePixelsPerSecond = 80,
                GameTravelMilliseconds = 500,
            },
            Skins = new()
            {
                Keys5 = skin,
                Keys7 = skin,
                Keys9 = skin with { NoteSkin = PlaybackChartViewerNoteSkin.Pop },
                Keys14 = skin,
                Keys24 = skin,
                Keys48 = skin,
            },
        });
        var rows = new MainChartListViewModel { Rows = new List<object> { replacement, workload.Chart }, SelectedIndex = 1 };
        var runtime = new NullOutputPlaybackRuntime();
        var player = new InternalBMSAutoPlayerSoundOnly(new SettingsPlayerSettingsGateway(() => audioSettings), runtime);
        var dialogs = new FakePlaybackDialogService();
        var panel = new PlaybackPanelViewModel(player,
            new WpfPlaybackUiDispatcher(new WpfUiScheduler(() => TestUiDispatcherHost.Dispatcher)),
            new MainChartListPlaybackQueue(rows), settings, dialogs,
            failure => Assert.Fail($"試聴入力不良 {failure}"), new ChartFileOperationSynchronizer());
        var view = new PlaybackPanelView { DataContext = panel };
        var window = new Window { Content = view, Width = 1100, Height = 460, ShowInTaskbar = false };
        var starts = new List<PlaybackInputReceipt>();
        ExceptionDispatchInfo? primary = null;
        var cleanupFailures = new List<Exception>();
        FrameObservation? observation = null;
        try
        {
            scope.ShowAndWaitForContentRendered(window);
            var surface = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
            var bga = (FrameworkElement)view.FindName("viewerBgaSurface");
            var slider = (Slider)view.FindName("sliderPlayer");
            var frames = new FrameObservation(view, surface, enabled, token);
            observation = frames;
            long startedAt = Stopwatch.GetTimestamp();
            long firstPcmObservedAt;
            TimeSpan natural;
            PlaybackChart adoptedChart;
            SeekObservation forward;
            SeekObservation backward;
            FrameSummary? audioPulls = null;
            long peakWorkingSet;
            using (var sampling = new CancellationTokenSource())
            {
                Task<long> memory = Task.Run(() => SampleWorkingSetAsync(sampling.Token));
                frames.Measuring = true;
                try
                {
                    PlaybackRun first = Start(view.RequestPlaybackFromPlayButton, workload.Chart, negative: false);
                    firstPcmObservedAt = first.IdentifiedPcmObservedAt;
                    adoptedChart = CheckWorkload(first, workload);
                    forward = Seek(first, workload.Forward, "前進");
                    backward = Seek(first, workload.Backward, "後退");
                    if (videoPath is null)
                    {
                        Wait(first.Start.Completion, "自然終了", token);
                    }
                    else
                    {
                        audioPulls = MeasureAudioPulls(first,
                            () => frames.Until(() => panel.ViewerPlayback is { } playback && IsCurrentRun(playback, first)
                                && playback.CurrentTime >= TimeSpan.FromSeconds(5), "曲末付近までの通常再生"),
                            () =>
                            {
                                if (showBga) { AwaitBga(first, number => number >= 100, "曲末付近の動画フレーム"); }
                            },
                            () => Wait(first.Start.Completion, "自然終了", token));
                    }
                    frames.Until(() => IsCleared(first), "自然終了後の画面と音声の回収");
                    natural = Stopwatch.GetElapsedTime(startedAt);
                }
                finally
                {
                    frames.Measuring = false;
                    sampling.Cancel();
                    peakWorkingSet = Wait(memory, "作業セット標本の回収", CancellationToken.None);
                }
            }

            rows.SelectedIndex = 0;
            PlaybackRun old = Start(view.RequestPlaybackFromPlayButton, replacement, negative: true);
            frames.Until(() => ShowsExpectedViewer(old, PlaybackLaneMode.Popn9), "交換前の曲と譜面面");
            if (showBga)
            {
                AwaitBga(old, number => number == 0, "動画なしの交換前の曲");
            }
            rows.SelectedIndex = 0;
            long nextAt = Stopwatch.GetTimestamp();
            PlaybackRun next = Start(view.RequestNextPlayback, workload.Chart, negative: false);
            TimeSpan nextPcm = Stopwatch.GetElapsedTime(nextAt, next.IdentifiedPcmObservedAt);
            AwaitInterrupted(old.Start, token);
            FrameObservation.PresentedFrame? nextFrame = null;
            frames.Until(() => TryGetExpectedViewer(next, workload.Mode, out nextFrame), "次曲と譜面面");
            TimeSpan? nextViewerData = nextFrame is { } presented ? Stopwatch.GetElapsedTime(nextAt, presented.Timestamp) : null;
            if (showBga)
            {
                AwaitBga(next, number => number > 0, "次曲の動画フレーム");
            }

            long stopAt = Stopwatch.GetTimestamp();
            Send(view.RequestStopPlayback);
            AwaitInterrupted(next.Start, token);
            frames.Until(() => IsCleared(next), "明示停止後の画面と音声の回収");
            TimeSpan stop = Stopwatch.GetElapsedTime(stopAt);
            Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount, dialogs.LastPlaybackFailure?.ToString());
            Assert.IsFalse(frames.ViewerDataShownWhileOff, "標準画像面で譜面面が表示されるか索引が渡されました。");
            string frameReport = frames.Describe();
            string seekEndpoint = showBga ? "dxgiPresentWithRequestedSongPositionAndVideoPixels"
                : enabled ? "dxgiPresentWithRequestedSongPosition" : "songPosition";
            TestContext.WriteLine(string.Join(", ", new[]
            {
                $"{workload.Name}, chart={(enabled ? "on" : "off")}, bga={(showBga ? "on" : "off")}, sampleRate={SampleRateHz}, playbackRate=1",
                $"audioEvents={adoptedChart.AudioEvents.Count}, playableJudgments={adoptedChart.TotalNoteCount}",
                FormattableString.Invariant($"startToIdentifiedPcmObservedMs={Stopwatch.GetElapsedTime(startedAt, firstPcmObservedAt).TotalMilliseconds:F2}, startToNaturalCleanupMs={natural.TotalMilliseconds:F2}"),
                frameReport,
                $"forwardSeekMs={Metric(forward.Elapsed)}, backwardSeekMs={Metric(backward.Elapsed)}, seekEndpoint={seekEndpoint}",
                $"forwardResumeToIdentifiedPcmObservedMs={Metric(forward.ResumeToPcm)}, backwardResumeToIdentifiedPcmObservedMs={Metric(backward.ResumeToPcm)}",
                $"sampledProcessWorkingSetMaxBytes={peakWorkingSet}, workingSetCadenceMs=100",
                FormattableString.Invariant($"nextToIdentifiedPcmObservedMs={nextPcm.TotalMilliseconds:F2}, nextToDxgiPresentObservedMs={Metric(nextViewerData)}, stopToCleanupMs={stop.TotalMilliseconds:F2}"),
            }));
            if (audioPulls is { } pulls)
            {
                TestContext.WriteLine(FormattableString.Invariant($"{workload.Name}, bga={(showBga ? "on" : "off")}, audioPullIntervalCount={pulls.Count}, audioPullIntervalP95Ms={pulls.P95:F2}, audioPullIntervalP99Ms={pulls.P99:F2}, audioPullIntervalMaxMs={pulls.Max:F2}, audioPullWindow=backwardSeekResumeToNaturalEndWithoutVideoReadback"));
            }

            bool IsCleared(PlaybackRun run) => panel.ViewerPlayback is null && !panel.HasNowPlayingChart
                && !surface.IsVisible && surface.Data is null && run.Session.IsReleased && run.Session.OwnedStreamCount == 0
                && !bga.IsVisible && (videoPath is null || CanOpenVideoExclusively(videoPath));

            bool ShowsExpectedViewer(PlaybackRun run, PlaybackLaneMode mode) => TryGetExpectedViewer(run, mode, out _);

            bool TryGetExpectedViewer(PlaybackRun run, PlaybackLaneMode mode, out FrameObservation.PresentedFrame? observed)
            {
                observed = null;
                if (panel.ViewerPlayback is not { } playback || !IsCurrentRun(playback, run)) { return false; }
                if (!enabled) { return !surface.IsVisible && surface.Data is null; }
                if (!surface.IsVisible || surface.Data is not { IsSupported: true } data || data.LaneMode != mode
                    || frames.Latest is not { } frame || !ReferenceEquals(frame.Scene.Playback, playback)
                    || !ReferenceEquals(frame.Scene.Data, data))
                {
                    return false;
                }

                observed = frame;
                return true;
            }

            void AwaitBga(PlaybackRun run, Func<int, bool> matches, string phase)
            {
                bool wasMeasuring = frames.Measuring;
                using var observationDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                observationDeadline.CancelAfter(TimeSpan.FromSeconds(15));
                // 読戻しを挟んだ前後で提示間隔を切り、測定対象にGPUからのコピーを含めません。
                frames.Measuring = false;
                try
                {
                    FrameObservation.PresentedFrame frame = frames.Latest
                        ?? throw new AssertFailedException("BGAの表示シーンがありません。");
                    Assert.IsTrue(frame.Scene.Playback is { } playback && IsCurrentRun(playback, run));
                    Assert.IsTrue(bga.IsVisible && !frame.Scene.BgaBounds.IsEmpty);
                    while (true)
                    {
                        BitmapSource image = PlaybackViewerPerformanceCapture.Read(view, phase, observationDeadline.Token, run.Start.Completion);
                        if (ReadVideoFrameNumber(image, frame.Scene) is int number && matches(number)) { return; }
                    }
                }
                finally { frames.Measuring = wasMeasuring; }
            }

            static bool IsCurrentRun(PlaybackViewerPlayback playback, PlaybackRun run) =>
                playback.Generation == run.Start.Generation && playback.Chart.Path == run.Start.PlaybackPath;

            PlaybackInputReceipt Send(Func<PlaybackInputReceipt, Task> request)
            {
                var input = new PlaybackInputReceipt();
                starts.Add(input);
                Wait(request(input), "入力経路の終端", token);
                Wait(input.ActionTask ?? throw new AssertFailedException("再生入力が受理されませんでした。"), "再生操作の終端", token);
                if (input.Failure is { } error) { ExceptionDispatchInfo.Capture(error).Throw(); }
                return input;
            }

            PlaybackRun Start(Func<PlaybackInputReceipt, Task> request, ChartFile chart, bool negative)
            {
                PlaybackStartReceipt start = Send(request).Start ?? throw new AssertFailedException("開始通知がありません。");
                Assert.AreEqual(chart.Path, start.ChartPath);
                Wait(start.Ready, "音声Ready", token);
                IPlaybackNativeObservation native = start.NativeObservation ?? throw new AssertFailedException("実PCMの観測窓口がありません。");
                BassAudioSession session = native.Session ?? throw new AssertFailedException("実音声のセッションがありません。");
                var run = new PlaybackRun(start, session, native, 0);
                long observedAt = CapturePcm(run, negative, "開始");
                frames.Until(() => panel.ViewerPlayback is { } playback && IsCurrentRun(playback, run), "同じ再生枝の公開");
                return run with { IdentifiedPcmObservedAt = observedAt };
            }

            long CapturePcm(PlaybackRun run, bool negative, string operation, Action? resume = null)
            {
                const float minimumSignal = 0.005f;
                using var observationDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                observationDeadline.CancelAfter(TimeSpan.FromSeconds(15));
                string phase = $"{operation}の実PCM {workload.Name} chart={(enabled ? "on" : "off")} {Path.GetFileName(run.Start.PlaybackPath)}";
                while (true)
                {
                    using IDisposable registration = run.Native.ObservePcm(run.Session, out Task<PlaybackPcmSnapshot> pending);
                    if (resume is not null)
                    {
                        Assert.IsFalse(pending.IsCompleted, $"{phase} 一時停止中にPCMを取得しました。");
                        resume();
                        resume = null;
                    }
                    Task observed = Wait(Task.WhenAny(pending, run.Start.Completion), phase, observationDeadline.Token);
                    if (observed == run.Start.Completion && !pending.IsCompleted)
                    {
                        Wait(run.Start.Completion, phase, observationDeadline.Token);
                        Assert.Fail($"{phase} 曲を識別できる信号を観測する前に演奏が終了しました。");
                    }
                    PlaybackPcmSnapshot pcm = Wait(pending, phase, observationDeadline.Token);
                    long observedAt = Stopwatch.GetTimestamp();
                    Assert.AreEqual(SampleRateHz, pcm.SampleRate);
                    // 最初の非zeroがnativeブロックの末尾なら、一つの完全なフレームで取得が終わります。
                    Assert.IsTrue(pcm.Channels > 0 && pcm.Samples.Length >= pcm.Channels
                        && pcm.Samples.Length % pcm.Channels == 0, $"{phase} channels={pcm.Channels}, samples={pcm.Samples.Length}");
                    Assert.IsTrue(pcm.Samples.All(float.IsFinite), phase);
                    run.Session.ThrowIfCallbackOutputFailed();
                    float min = pcm.Samples.Min();
                    float max = pcm.Samples.Max();
                    if (negative ? min < -minimumSignal : max > minimumSignal) { return observedAt; }

                    // 識別できる大きさの逆極性は失敗です。開始/再開の立上がりで微小な部分だけを取得した場合は、次の実pullを観測します。
                    Assert.IsFalse(negative ? max > minimumSignal : min < -minimumSignal,
                        $"{phase} 期待する極性と一致しません。min={min}, max={max}, frames={pcm.Samples.Length / pcm.Channels}");
                }
            }

            PlaybackChart CheckWorkload(PlaybackRun run, Workload data)
            {
                PlaybackChart chart = panel.ViewerPlayback?.Chart ?? throw new AssertFailedException("再生中の譜面がありません。");
                Assert.AreEqual(run.Start.PlaybackPath, chart.Path);
                Assert.AreEqual(data.Mode, chart.LaneMode);
                Assert.IsTrue(chart.AudioEvents.Count >= data.MinimumEvents, $"発音数 {chart.AudioEvents.Count}");
                Assert.IsTrue(chart.TotalNoteCount >= data.MinimumNotes, $"可視打点数 {chart.TotalNoteCount}");
                if (data.MinimumEvents > 500000 && !data.UsesGameAxis)
                {
                    Assert.AreEqual(2, chart.TotalNoteCount, "BGM集中を可視ノーツとして数えています。");
                }
                return chart;
            }

            SeekObservation Seek(PlaybackRun run, double target, string direction)
            {
                Track? track = null;
                frames.Until(() =>
                {
                    // 再生開始で操作可になってから、初期非表示だった軌道とつまみが配置されます。
                    track = slider.Template?.FindName("PART_Track", slider) as Track;
                    return slider.IsVisible && slider.IsEnabled && slider.IsArrangeValid && slider.Maximum > 0
                        && track is { IsArrangeValid: true, ActualHeight: > 0, Thumb.ActualWidth: > 0 }
                        && track.ActualWidth > track.Thumb.ActualWidth;
                }, "再生中シークの表示と配置");
                Assert.IsNotNull(track);
                PlaybackViewerPlayback playback = panel.ViewerPlayback ?? throw new AssertFailedException("シークする演奏がありません。");
                long revisionBeforeSeek = playback.GetPosition().Revision;
                double halfThumb = track.Thumb.ActualWidth / 2;
                double ratio = target / slider.Maximum;
                double x = halfThumb + (track.ActualWidth - 2 * halfThumb) * ratio;
                Point point = track.TranslatePoint(new Point(x, track.ActualHeight / 2), slider);
                long acceptedAt = Stopwatch.GetTimestamp();
                // 固定入力は曲の0.25秒で発火し、25fpsで表示順の番号を持ちます。
                int videoFrame = (int)Math.Floor((target - VideoStartSeconds) * VideoFramesPerSecond);
                long resumedAt = 0;
                bool dragEnded = false;
                FrameObservation.PresentedFrame? seekFrame = null;
                try
                {
                    view.SeekDragFromPoint(point);
                    long positionObservedAt = frames.Until(HasRequestedPosition, $"{direction}シーク {target:F3}s の結果");
                    if (showBga)
                    {
                        AwaitBga(run, number => number == videoFrame, $"{direction}シーク後の動画フレーム {videoFrame}");
                        positionObservedAt = Stopwatch.GetTimestamp();
                    }
                    else if (seekFrame is { } presented)
                    {
                        positionObservedAt = presented.Timestamp;
                    }
                    long pcmObservedAt = CapturePcm(run, negative: false, direction + "シーク再開", EndDragAndResume);
                    return new SeekObservation(Stopwatch.GetElapsedTime(acceptedAt, positionObservedAt),
                        Stopwatch.GetElapsedTime(resumedAt, pcmObservedAt));
                }
                finally
                {
                    if (!dragEnded) { view.EndSeekDrag(); }
                }

                void EndDragAndResume()
                {
                    // 可視集中の短音は前進目標の0.25秒後までです。停止中に最初の観測窓口を登録済みにして再開します。
                    resumedAt = Stopwatch.GetTimestamp();
                    view.EndSeekDrag();
                    dragEnded = true;
                    Assert.IsTrue(panel.IsPlaying, $"{direction}シークのドラッグ終了で演奏を再開できませんでした。");
                }

                bool HasRequestedPosition()
                {
                    (TimeSpan position, long revision) = playback.GetPosition();
                    return panel.IsPaused && revision != revisionBeforeSeek && Math.Abs(position.TotalSeconds - target) <= 0.001
                        && TryGetExpectedViewer(run, workload.Mode, out seekFrame)
                        && (!enabled || seekFrame is { } frame && frame.Clock.Revision == revision
                            && Math.Abs(frame.Clock.Position.TotalSeconds - target) <= 0.001)
                        && (showBga || !bga.IsVisible && (videoPath is null || CanOpenVideoExclusively(videoPath)));
                }
            }
        }
        catch (Exception failure) { primary = ExceptionDispatchInfo.Capture(failure); }
        finally
        {
            Recover(panel.BeginShutdown);
            Recover(() => TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.CloseForShutdown(), "性能試聴と譜面準備の回収"));
            foreach (PlaybackInputReceipt receipt in starts)
            {
                if (receipt.ActionTask is { } action)
                {
                    Recover(() => TestUiDispatcherHost.AwaitTaskOnDispatcher(action, "投入済み再生入力の回収"));
                }
                if (receipt.Start is { } start) { Recover(() => AwaitInterrupted(start, CancellationToken.None)); }
            }
            Recover(() => view.DataContext = null);
            if (observation is not null) { Recover(observation.Dispose); }
            Recover(() => TestUiDispatcherHost.AwaitTaskOnDispatcher(view.CloseNativeViewerAsync(), "大型再生面の回収"));
            Recover(view.DisposePlayerHost);
            Recover(runtime.Free);
        }
        if (primary is not null)
        {
            if (cleanupFailures.Count > 0) { primary.SourceException.Data["PlaybackCleanup"] = new AggregateException(cleanupFailures); }
            primary.Throw();
        }
        if (cleanupFailures.Count > 0) { throw new AggregateException(cleanupFailures); }

        void Recover(Action action)
        {
            try { action(); }
            catch (Exception failure) { cleanupFailures.Add(failure); }
        }
    }

    private static FrameSummary MeasureAudioPulls(PlaybackRun run, Action playToCheckpoint, Action verifyVideo, Action playToEnd)
    {
        var intervals = new List<double>();
        object gate = new object();

        // シーク再開のPCM識別が解除された後、同じ受動観測窓口で再生側の実取得間隔を調べます。
        Measure(playToCheckpoint);
        verifyVideo();
        Measure(playToEnd);
        return SummarizeIntervals(intervals, "完了した実PCM取得の間隔を取得できませんでした。");

        void Measure(Action play)
        {
            long previousTimestamp = 0;
            bool measuring = true;
            PlaybackPcmCallback capture = (_, _, _, _) =>
            {
                long now = Stopwatch.GetTimestamp();
                lock (gate)
                {
                    if (!measuring) { return; }
                    if (previousTimestamp != 0)
                    {
                        intervals.Add(Stopwatch.GetElapsedTime(previousTimestamp, now).TotalMilliseconds);
                    }
                    previousTimestamp = now;
                }
            };
            Assert.IsNull(Interlocked.CompareExchange(ref run.Session.PcmObservation, capture, null));
            try { play(); }
            finally
            {
                Interlocked.CompareExchange(ref run.Session.PcmObservation, null, capture);
                lock (gate) { measuring = false; }
            }
        }
    }

    private static string Metric(TimeSpan? elapsed) =>
        elapsed?.TotalMilliseconds.ToString("F2", CultureInfo.InvariantCulture) ?? "-";

    private static void Wait(Task task, string operation, CancellationToken token)
    {
        try { TestUiDispatcherHost.AwaitTaskOnDispatcher(task.WaitAsync(token), operation); }
        catch (OperationCanceledException failure) when (token.IsCancellationRequested && !task.IsCanceled)
        {
            throw new TimeoutException($"{operation} の観測期限を超えました。", failure);
        }
    }

    private static T Wait<T>(Task<T> task, string operation, CancellationToken token)
    {
        Wait((Task)task, operation, token);
        return task.GetAwaiter().GetResult();
    }

    private static void AwaitInterrupted(PlaybackStartReceipt start, CancellationToken token)
    {
        try { Wait(start.Completion, "演奏Taskの終端", token); }
        catch (OperationCanceledException) when (start.Completion.IsCanceled && !token.IsCancellationRequested) { }
    }

    private static async Task<long> SampleWorkingSetAsync(CancellationToken token)
    {
        using var process = Process.GetCurrentProcess();
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        long maximum = process.WorkingSet64;
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                process.Refresh();
                maximum = Math.Max(maximum, process.WorkingSet64);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        process.Refresh();
        return Math.Max(maximum, process.WorkingSet64);
    }

    private static int? ReadVideoFrameNumber(BitmapSource image, PlaybackViewerScene scene)
    {
        // 番号付き動画は64x32です。レターボックスを除いた中央行で8帯の白黒を読みます。
        Rect bounds = scene.BgaBounds;
        double width = Math.Min(bounds.Width, bounds.Height * 2);
        double left = bounds.Left + (bounds.Width - width) / 2;
        Int32Rect row = PlaybackViewerPerformanceCapture.ToPixels(new Rect(left, bounds.Top, width, bounds.Height), scene.Dpi);
        int stride = row.Width * 4;
        byte[] bgra = new byte[stride];
        image.CopyPixels(new Int32Rect(row.X, row.Y + row.Height / 2, row.Width, 1), bgra, stride, 0);
        int number = 0;
        for (int bit = 0; bit < 8; bit++)
        {
            int center = (int)((bit + 0.5) * row.Width / 8) * 4;
            ReadOnlySpan<byte> pixel = bgra.AsSpan(center, 3);
            if (pixel[0] >= 220 && pixel[1] >= 220 && pixel[2] >= 220) { number |= 1 << bit; }
            else if (pixel[0] > 35 || pixel[1] > 35 || pixel[2] > 35) { return null; }
        }
        return number;
    }

    private static bool CanOpenVideoExclusively(string path)
    {
        const int sharingViolation = unchecked((int)0x80070020);
        try
        {
            using FileStream stream = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException failure) when (failure.HResult == sharingViolation)
        {
            return false;
        }
    }

    private static void WriteAudio(string directory)
    {
        Copy("bed.wav", SampleRateHz * 6, _ => 0.0625f);
        // 高密度曲の正のPCMは短音が加算された場合だけ現れます。
        Copy("dense-bed.wav", SampleRateHz * 6, _ => -0.015625f);
        Copy("negative.wav", SampleRateHz * 12, _ => -0.125f);
        Copy("one.wav", 1, _ => 0.0625f);
        Copy("block.wav", 64, frame => (frame + 1) / 4096f);

        void Copy(string name, int frames, Func<long, float> sample)
        {
            using var wave = AudioMixerSignalFixture.TemporaryFloatWave.Create(SampleRateHz, frames, sample);
            File.Copy(wave.Path, Path.Combine(directory, name));
        }
    }

    private static Workload WriteNormal(string directory, string name, string hint, PlaybackLaneMode mode,
        int specialLane, string? videoFile = null)
    {
        // 一拍に2〜4入力を配し、鍵盤に加えて皿またはホイールを含めます。
        IEnumerable<(int Lane, int Pulse)> notes = Enumerable.Range(1, 16)
            .SelectMany(i => new[] { (3, i * 120), (5, i * 120 + 60) })
            .Append((1, 600)).Append((specialLane, 1320));
        return new Workload(name, WriteBmson(directory, name, hint, "bed.wav", notes, videoFile), mode, false, 33, 34, 2.5, 1);
    }

    private static ChartFile WriteBmson(string directory, string name, string hint, string bed,
        IEnumerable<(int Lane, int Pulse)> notes, string? videoFile = null)
    {
        string path = Path.Combine(directory, name + ".bmson");
        var chart = new
        {
            version = "1.0.0",
            info = new { title = name, mode_hint = hint, init_bpm = 120, resolution = 240 },
            lines = new[] { new { y = 0 }, new { y = 960 }, new { y = 1920 } },
            sound_channels = new[]
            {
                new { name = bed, notes = new[] { new { x = 0, y = 0 } } },
                new { name = "block.wav", notes = notes.Select(note => new { x = note.Lane, y = note.Pulse }).ToArray() },
            },
            bga = videoFile is null ? null : new
            {
                bga_header = new[] { new { id = 1, name = videoFile } },
                bga_events = new[] { new { y = 120, id = 1 } },
            },
        };
        File.WriteAllText(path, JsonSerializer.Serialize(chart));
        return ChartTestValues.Empty(ChartFileKind.Bmson) with { Path = path, RawTitle = name };
    }

    private static Workload WriteBgm(string directory)
    {
        const int measures = 91;
        const int slots = 4800;
        const int voices = 16;
        var chart = new StringBuilder("#PLAYER 1\n#TITLE dense BGM\n#BPM 120\n#WAV01 one.wav\n#WAV02 dense-bed.wav\n#00001:02\n");
        string ones = string.Concat(Enumerable.Repeat("01", slots));
        string[] block = new string[voices];
        for (int voice = 0; voice < voices; voice++)
        {
            // 既存短音負荷と同じく、1フレームごとの音に位相をずらした64フレーム音を重ねます。
            string id = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ"[voice + 3].ToString();
            chart.Append("#WAV0").Append(id).Append(" block.wav\n");
            string[] line = Enumerable.Repeat("00", slots).ToArray();
            for (int frame = voice * 4; frame < slots; frame += 64) { line[frame] = "0" + id; }
            block[voice] = string.Concat(line);
        }
        for (int measure = 0; measure < measures; measure++)
        {
            string prefix = "#" + measure.ToString("D3", CultureInfo.InvariantCulture);
            chart.Append(prefix).Append("02:0.05\n").Append(prefix).Append("01:").Append(ones).Append('\n');
            foreach (string line in block) { chart.Append(prefix).Append("01:").Append(line).Append('\n'); }
        }
        chart.Append("#01211:0001\n#02712:0001\n");
        const int events = measures * slots * 5 / 4 + 3;
        return new Workload("BGM集中", WriteBms(directory, "bgm-dense", chart), PlaybackLaneMode.Beat5, false, events, 2, 2.5, 1);
    }

    private static Workload WriteVisible(string directory, int notesPerMeasure, string? videoFile = null)
    {
        const int measures = 8;
        string bed = notesPerMeasure == 65536 ? "dense-bed.wav" : "bed.wav";
        var chart = new StringBuilder("#PLAYER 1\n#TITLE dense visible\n#BPM 120\n#WAV01 one.wav\n#WAV02 one.wav\n"
            + $"#WAV03 {bed}\n#WAV04 block.wav\n#LNTYPE 1\n#SCROLL01 0\n#SCROLL02 -1\n#SCROLL03 1\n#STOP01 48\n"
            + "#00001:03\n#00053:03\n#002SC:01\n#006SC:02\n#008SC:03\n#00909:01\n#00953:03\n"
            + "#00412:0004\n#00712:0004\n");
        if (videoFile is not null)
        {
            // 第0小節は2秒×0.125です。通常SPと同じ曲内時刻で発火させます。
            chart.Append("#BMP01 ").Append(videoFile).Append("\n#00104:01\n");
        }
        string line = string.Concat(Enumerable.Repeat("0102", notesPerMeasure / 2));
        for (int measure = 0; measure < measures; measure++)
        {
            string prefix = "#" + measure.ToString("D3", CultureInfo.InvariantCulture);
            chart.Append(prefix).Append("02:0.125\n").Append(prefix).Append("11:").Append(line).Append('\n');
        }
        string name = $"可視集中-{measures * notesPerMeasure}";
        return new Workload(name, WriteBms(directory, name, chart), PlaybackLaneMode.Beat5, true,
            measures * notesPerMeasure + 3, measures * notesPerMeasure, 1.75, 0.75);
    }

    private static ChartFile WriteBms(string directory, string name, StringBuilder contents)
    {
        string path = Path.Combine(directory, name + ".bms");
        File.WriteAllText(path, contents.ToString(), Encoding.ASCII);
        return ChartTestValues.Empty() with { Path = path, RawTitle = name };
    }

    private sealed record Workload(string Name, ChartFile Chart, PlaybackLaneMode Mode, bool UsesGameAxis,
        int MinimumEvents, int MinimumNotes, double Forward, double Backward);
    private readonly record struct SeekObservation(TimeSpan Elapsed, TimeSpan ResumeToPcm);
    private readonly record struct PlaybackRun(PlaybackStartReceipt Start, BassAudioSession Session, IPlaybackNativeObservation Native,
        long IdentifiedPcmObservedAt);
    private readonly record struct FrameSummary(int Count, double P95, double P99, double Max);

    private static FrameSummary SummarizeIntervals(List<double> intervals, string failure)
    {
        Assert.IsTrue(intervals.Count > 1, failure);
        intervals.Sort();
        double Percentile(double p) => intervals[(int)Math.Ceiling(intervals.Count * p) - 1];
        return new FrameSummary(intervals.Count, Percentile(0.95), Percentile(0.99), intervals[^1]);
    }

    private sealed class FrameObservation : IDisposable
    {
        private readonly PlaybackPanelView view;
        private readonly PlaybackChartViewerSurface surface;
        private readonly FrameworkElement failureNotice;
        private readonly bool enabled;
        private readonly CancellationToken token;
        private readonly object gate = new();
        private readonly List<double> intervals = [];
        private readonly List<double> drawToPresent = [];
        private Func<bool>? predicate;
        private TaskCompletionSource<long>? matched;
        private TimeSpan? previousRenderingTime;
        private long previousTimestamp;
        private bool measuring;
        private long measurementStarted;
        private bool nativePresentedWhileOff;
        private bool viewerFailed;
        private PresentedFrame? latest;

        public bool Measuring
        {
            get { lock (gate) { return measuring; } }
            set
            {
                lock (gate)
                {
                    if (measuring == value) { return; }
                    measuring = value;
                    if (measuring) { measurementStarted = Stopwatch.GetTimestamp(); }
                    previousTimestamp = 0;
                }
            }
        }

        public bool ViewerDataShownWhileOff { get; private set; }

        public PresentedFrame? Latest
        {
            get { lock (gate) { return latest; } }
        }

        public FrameObservation(PlaybackPanelView view, PlaybackChartViewerSurface surface, bool enabled, CancellationToken token)
        {
            this.view = view;
            this.surface = surface;
            this.enabled = enabled;
            this.token = token;
            failureNotice = (FrameworkElement)view.FindName("viewerFailureNotice");
            view.ViewerFramePresented += OnPresented;
            CompositionTarget.Rendering += OnRendering;
        }

        public long Until(Func<bool> condition, string phase)
        {
            if (condition()) { return Stopwatch.GetTimestamp(); }
            var completion = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
            matched = completion;
            predicate = condition;
            try
            {
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(completion.Task.WaitAsync(token), phase);
                return completion.Task.GetAwaiter().GetResult();
            }
            finally
            {
                predicate = null;
                matched = null;
            }
        }

        private void OnPresented(PlaybackViewerScene scene, PlaybackClockFrame clock, PlaybackViewerFrameTiming timing)
        {
            lock (gate)
            {
                if (!enabled)
                {
                    nativePresentedWhileOff = true;
                    return;
                }

                latest = new PresentedFrame(scene, clock, timing.PresentCompleted);
                if (measuring && timing.DrawStarted >= measurementStarted && scene.Playback is not null && scene.Data is { IsSupported: true })
                {
                    RecordInterval(timing.PresentCompleted);
                    drawToPresent.Add(Stopwatch.GetElapsedTime(timing.DrawStarted, timing.PresentCompleted).TotalMilliseconds);
                }
            }
        }

        private void OnRendering(object? sender, EventArgs args)
        {
            if (!enabled && !ViewerDataShownWhileOff)
            {
                ViewerDataShownWhileOff = surface.IsVisible || surface.Data is not null;
            }
            viewerFailed |= failureNotice.IsVisible;

            if (!enabled && args is RenderingEventArgs rendering && rendering.RenderingTime != previousRenderingTime)
            {
                previousRenderingTime = rendering.RenderingTime;
                lock (gate)
                {
                    if (measuring) { RecordInterval(Stopwatch.GetTimestamp()); }
                }
            }

            if (matched is not { Task.IsCompleted: false } completion) { return; }
            try
            {
                Assert.IsFalse(viewerFailed, "実パネルに譜面の描画失敗が表示されました。");
                if (predicate?.Invoke() == true) { completion.TrySetResult(Stopwatch.GetTimestamp()); }
            }
            catch (Exception failure) { completion.TrySetException(failure); }
        }

        private void RecordInterval(long timestamp)
        {
            if (previousTimestamp != 0) { intervals.Add(Stopwatch.GetElapsedTime(previousTimestamp, timestamp).TotalMilliseconds); }
            previousTimestamp = timestamp;
        }

        public string Describe()
        {
            lock (gate)
            {
                Assert.IsFalse(viewerFailed, "実パネルに譜面の描画失敗が表示されました。");
                Assert.IsFalse(nativePresentedWhileOff, "標準画像面でDXGIの提示が発生しました。");
                if (!enabled)
                {
                    FrameSummary wpf = SummarizeIntervals(intervals, "WPFの描画イベント間隔を取得できませんでした。");
                    return FormattableString.Invariant($"wpfFrameIntervals={wpf.Count}, wpfFrameP95Ms={wpf.P95:F2}, wpfFrameP99Ms={wpf.P99:F2}, wpfFrameMaxMs={wpf.Max:F2}");
                }

                Assert.IsTrue(intervals.All(interval => interval > 0), "DXGI提示成功時刻が単調増加しませんでした。");
                Assert.IsTrue(drawToPresent.All(elapsed => elapsed >= 0), "提示時刻が描画開始より前です。");
                FrameSummary present = SummarizeIntervals(intervals, "DXGIの提示成功間隔を取得できませんでした。");
                FrameSummary draw = SummarizeIntervals(drawToPresent, "DXGIの描画開始から提示成功までの時間を取得できませんでした。");
                return FormattableString.Invariant($"dxgiPresentIntervals={present.Count}, dxgiPresentIntervalP95Ms={present.P95:F2}, dxgiPresentIntervalP99Ms={present.P99:F2}, dxgiPresentIntervalMaxMs={present.Max:F2}, drawToDxgiPresentP95Ms={draw.P95:F2}, drawToDxgiPresentP99Ms={draw.P99:F2}, drawToDxgiPresentMaxMs={draw.Max:F2}, presentation=offscreenHwnd");
            }
        }

        public void Dispose()
        {
            view.ViewerFramePresented -= OnPresented;
            CompositionTarget.Rendering -= OnRendering;
        }

        public readonly record struct PresentedFrame(PlaybackViewerScene Scene, PlaybackClockFrame Clock, long Timestamp);
    }
}
