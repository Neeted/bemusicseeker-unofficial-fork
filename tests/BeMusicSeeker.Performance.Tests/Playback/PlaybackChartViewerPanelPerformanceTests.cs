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

/// <summary>実パネルと実PCMを接続し、同じ譜面の描画設定による違いを測ります。</summary>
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
    /// <remarks>音声の実取得とWPFの間隔、シーク、自然終了、次曲、停止、作業セットを記録します。</remarks>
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
            PlayerPanelState = enabled ? PlayerPanelState.BMS_PLAYER : PlayerPanelState.TITLE_LARGE,
            PlayerVolume = 50,
            SinglePlay = true,
        };
        settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with
        {
            UseDensity = false,
            ShowBga = showBga,
            Chart = PlaybackChartViewerSettings.Default with
            {
                Mode = workload.UsesGameAxis ? PlaybackChartViewerMode.Game : PlaybackChartViewerMode.Time,
                // 表示条件をそろえて性能を比較します。
                KeyWidth = 15,
                BlackKeyWidth = 15,
                ScratchWidth = 30,
                LaneLineThickness = 1,
                ViewHeight = 256,
                JudgmentPercent = 75,
                JudgmentLineThickness = 2,
                HighlightHeldLong = false,
                ShowHitExplosion = false,
                ShowKeyBeam = false,
                ShowJudgmentText = false,
                ShowHitGlow = false,
                TimePixelsPerSecond = 80,
                GameTravelMilliseconds = 500,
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
            var bga = (PlaybackBgaSurface)view.FindName("viewerBgaSurface");
            var slider = (Slider)view.FindName("sliderPlayer");
            var frames = new FrameObservation(surface, enabled, token);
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
                        audioPulls = MeasureAudioPulls(first, () =>
                        {
                            frames.Until(() => panel.ViewerPlayback is { } playback && IsCurrentRun(playback, first)
                                && playback.CurrentTime >= TimeSpan.FromSeconds(5)
                                && (!showBga || ReadVideoFrameNumber(bga) is >= 100), "曲末付近までの通常再生");
                            Wait(first.Start.Completion, "自然終了", token);
                        });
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
            frames.Until(() => ShowsExpectedViewer(old, PlaybackLaneMode.Popn9)
                && (!showBga || ReadVideoFrameNumber(bga) is null), "交換前の曲と譜面面");
            rows.SelectedIndex = 0;
            long nextAt = Stopwatch.GetTimestamp();
            PlaybackRun next = Start(view.RequestNextPlayback, workload.Chart, negative: false);
            TimeSpan nextPcm = Stopwatch.GetElapsedTime(nextAt, next.IdentifiedPcmObservedAt);
            AwaitInterrupted(old.Start, token);
            long nextAdopted = frames.Until(() => ShowsExpectedViewer(next, workload.Mode), "次曲と譜面面");
            TimeSpan? nextViewerData = enabled ? Stopwatch.GetElapsedTime(nextAt, nextAdopted) : null;
            if (showBga)
            {
                frames.Until(() => ShowsExpectedViewer(next, workload.Mode) && ReadVideoFrameNumber(bga) is > 0,
                    "次曲の動画フレーム");
            }

            long stopAt = Stopwatch.GetTimestamp();
            Send(view.RequestStopPlayback);
            AwaitInterrupted(next.Start, token);
            frames.Until(() => IsCleared(next), "明示停止後の画面と音声の回収");
            TimeSpan stop = Stopwatch.GetElapsedTime(stopAt);
            Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount, dialogs.LastPlaybackFailure?.ToString());
            Assert.IsFalse(frames.ViewerDataShownWhileOff, "標準画像面で譜面面が表示されるか索引が渡されました。");
            FrameSummary frameSummary = frames.Summarize();
            string seekEndpoint = showBga ? "songPositionWithViewerDataAndVideoFrame"
                : enabled ? "songPositionWithViewerData" : "songPosition";
            TestContext.WriteLine(string.Join(", ", new[]
            {
                $"{workload.Name}, chart={(enabled ? "on" : "off")}, bga={(showBga ? "on" : "off")}, sampleRate={SampleRateHz}, playbackRate=1",
                $"audioEvents={adoptedChart.AudioEvents.Count}, playableJudgments={adoptedChart.TotalNoteCount}",
                FormattableString.Invariant($"startToIdentifiedPcmObservedMs={Stopwatch.GetElapsedTime(startedAt, firstPcmObservedAt).TotalMilliseconds:F2}, startToNaturalCleanupMs={natural.TotalMilliseconds:F2}"),
                FormattableString.Invariant($"wpfFrameIntervals={frameSummary.Count}, wpfFrameP95Ms={frameSummary.P95:F2}, wpfFrameP99Ms={frameSummary.P99:F2}, wpfFrameMaxMs={frameSummary.Max:F2}"),
                $"forwardSeekMs={Metric(forward.Elapsed)}, backwardSeekMs={Metric(backward.Elapsed)}, seekEndpoint={seekEndpoint}",
                $"forwardResumeToIdentifiedPcmObservedMs={Metric(forward.ResumeToPcm)}, backwardResumeToIdentifiedPcmObservedMs={Metric(backward.ResumeToPcm)}",
                $"sampledProcessWorkingSetMaxBytes={peakWorkingSet}, workingSetCadenceMs=100",
                FormattableString.Invariant($"nextToIdentifiedPcmObservedMs={nextPcm.TotalMilliseconds:F2}, nextToViewerDataObservedMs={Metric(nextViewerData)}, stopToCleanupMs={stop.TotalMilliseconds:F2}"),
            }));
            if (audioPulls is { } pulls)
            {
                TestContext.WriteLine(FormattableString.Invariant($"{workload.Name}, bga={(showBga ? "on" : "off")}, audioPullIntervalCount={pulls.Count}, audioPullIntervalP95Ms={pulls.P95:F2}, audioPullIntervalP99Ms={pulls.P99:F2}, audioPullIntervalMaxMs={pulls.Max:F2}, audioPullWindow=backwardSeekResumeToNaturalEnd"));
            }

            bool IsCleared(PlaybackRun run) => panel.ViewerPlayback is null && !panel.HasNowPlayingChart
                && !surface.IsVisible && surface.Data is null && run.Session.IsReleased && run.Session.OwnedStreamCount == 0
                && !bga.IsVisible && (videoPath is null || CanOpenVideoExclusively(videoPath));

            bool ShowsExpectedViewer(PlaybackRun run, PlaybackLaneMode mode) =>
                panel.ViewerPlayback is { } playback && IsCurrentRun(playback, run)
                && (enabled ? surface.IsVisible && surface.Data is { IsSupported: true } data && data.LaneMode == mode
                    : !surface.IsVisible && surface.Data is null);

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
                try
                {
                    view.SeekDragFromPoint(point);
                    long positionObservedAt = frames.Until(HasRequestedPosition, $"{direction}シーク {target:F3}s の結果");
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
                        && ShowsExpectedViewer(run, workload.Mode)
                        && (showBga ? ReadVideoFrameNumber(bga) == videoFrame
                            : !bga.IsVisible && (videoPath is null || CanOpenVideoExclusively(videoPath)));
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

    private static FrameSummary MeasureAudioPulls(PlaybackRun run, Action playToEnd)
    {
        var intervals = new List<double>();
        long previousTimestamp = 0;
        PlaybackPcmCallback capture = (_, _, _, _) =>
        {
            long now = Stopwatch.GetTimestamp();
            if (previousTimestamp != 0) { intervals.Add(Stopwatch.GetElapsedTime(previousTimestamp, now).TotalMilliseconds); }
            previousTimestamp = now;
        };

        // シーク再開のPCM識別が解除された後、同じ受動観測窓口で再生側の実取得間隔を調べます。
        Assert.IsNull(Interlocked.CompareExchange(ref run.Session.PcmObservation, capture, null));
        try { playToEnd(); }
        finally { Interlocked.CompareExchange(ref run.Session.PcmObservation, null, capture); }
        return SummarizeIntervals(intervals, "完了した実PCM取得の間隔を取得できませんでした。");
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

    private static IEnumerable<Drawing> Drawings(Drawing? drawing)
    {
        if (drawing is DrawingGroup group)
        {
            foreach (Drawing child in group.Children)
            {
                foreach (Drawing item in Drawings(child)) { yield return item; }
            }
        }
        else if (drawing is not null) { yield return drawing; }
    }

    private static int? ReadVideoFrameNumber(PlaybackBgaSurface surface)
    {
        if (!surface.IsVisible || Drawings(VisualTreeHelper.GetDrawing(surface)).OfType<ImageDrawing>().FirstOrDefault()
                ?.ImageSource is not BitmapSource { PixelWidth: 64, PixelHeight: 32 } image
            || image.Format != PixelFormats.Bgra32)
        {
            return null;
        }

        // 実表示面に渡った画像の白黒8帯を読み、背景の黒や古いフレームと区別します。
        byte[] row = new byte[64 * 4];
        image.CopyPixels(new Int32Rect(0, 16, 64, 1), row, row.Length, 0);
        int number = 0;
        for (int bit = 0; bit < 8; bit++)
        {
            if (row[(bit * 8 + 4) * 4] >= 128) { number |= 1 << bit; }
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
        private readonly PlaybackChartViewerSurface surface;
        private readonly bool enabled;
        private readonly CancellationToken token;
        private readonly List<double> intervals = [];
        private Func<bool>? predicate;
        private TaskCompletionSource<long>? matched;
        private TimeSpan? previousRenderingTime;
        private long previousTimestamp;

        public bool Measuring { get; set; }
        public bool ViewerDataShownWhileOff { get; private set; }

        public FrameObservation(PlaybackChartViewerSurface surface, bool enabled, CancellationToken token)
        {
            this.surface = surface;
            this.enabled = enabled;
            this.token = token;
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
                return Wait(completion.Task, phase, token);
            }
            finally
            {
                predicate = null;
                matched = null;
            }
        }

        private void OnRendering(object? sender, EventArgs args)
        {
            if (!enabled && !ViewerDataShownWhileOff)
            {
                ViewerDataShownWhileOff = surface.IsVisible || surface.Data is not null;
            }
            if (Measuring && args is RenderingEventArgs rendering && rendering.RenderingTime != previousRenderingTime)
            {
                long now = Stopwatch.GetTimestamp();
                if (previousTimestamp != 0) { intervals.Add(Stopwatch.GetElapsedTime(previousTimestamp, now).TotalMilliseconds); }
                previousTimestamp = now;
                previousRenderingTime = rendering.RenderingTime;
            }
            try
            {
                if (predicate?.Invoke() == true) { matched?.TrySetResult(Stopwatch.GetTimestamp()); }
            }
            catch (Exception failure) { matched?.TrySetException(failure); }
        }

        public FrameSummary Summarize() => SummarizeIntervals(intervals, "WPFのフレーム間隔を取得できませんでした。");

        public void Dispose() => CompositionTarget.Rendering -= OnRendering;
    }
}
