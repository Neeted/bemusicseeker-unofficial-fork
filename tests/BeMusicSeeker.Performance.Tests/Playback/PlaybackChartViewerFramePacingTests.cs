#nullable enable
using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Processes;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using Ribbit.BMS;
using Ribbit.Media;
using Ribbit.Media.Audio;
using static BeMusicSeeker.TestSupport.Components.PlaybackPanelTestSupport;

namespace BeMusicSeeker.Tests;

/// <summary>大型内蔵再生面のDXGI提示成功時刻と、描画開始から提示成功までの経過時間を測ります。</summary>
[TestClass]
[DoNotParallelize]
public sealed class PlaybackChartViewerFramePacingTests
{
    private const int SampleRateHz = 48000;
    private const int ChartSeconds = 14;
    private const int Resolution = 4096;
    private static readonly TimeSpan CaptureStart = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan CaptureEnd = TimeSpan.FromSeconds(7);

    /// <summary>測定条件と集計値の報告先です。</summary>
    public TestContext TestContext { get; set; } = null!;

    /// <summary>通常と高密度の7鍵SPを同じ寸法・DPIで再生し、演出設定ごとの提示経過と次の描画機会の予測採用を比較します。</summary>
    /// <remarks>画面外の子HWNDの提示成功と、その描画が使った進行中の音声時計を観測します。測定後は実バッファーのノーツ画素の変化も確認し、通知だけを発行する退行を検出します。</remarks>
    [TestMethod]
    [TestCategory("Suite.audio")]
    public void EmbeddedPanel_ReportsFrameIntervalsAndDrawingToPresentTime()
    {
        var deadline = ProcessDeadline.FromSuiteEnvironment(TimeSpan.FromSeconds(300));
        using var cancellation = new CancellationTokenSource(deadline.Remaining);
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        WriteWave(workspace.GetPath("bed.wav"), SampleRateHz * ChartSeconds);
        WriteWave(workspace.GetPath("key.wav"), 1);
        Settings audioSettings = TestSettingsFactory.CreateIsolatedSettings();
        audioSettings.PlayerSampleRate = SampleRate.SAMPLE_RATE_48000Hz;
        audioSettings.PlayerResamplingQuality = 5;
        audioSettings.uBMplayVolume = 50;

        PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default with
        {
            Mode = PlaybackChartViewerMode.Game,
            Skin = PlaybackViewerSkin.Default with { NoteThickness = 4, ShowJudgmentText = false, ShowHitGlow = false },
        };
        PlaybackChartViewerSettings withJudgment = settings with { Skin = settings.Skin with { ShowJudgmentText = true, ShowHitGlow = true } };
        (Size Size, Rect ChartBounds, DpiScale Dpi)? baseline = null;
        foreach ((string name, int notesPerSecond) in new[] { ("normal", 8), ("dense", 4096) })
        {
            ChartFile chart = WriteChart(workspace.GetPath(name + ".bmson"), name, notesPerSecond);
            Measure(settings, "judgmentAndGlow=False", checkPixels: notesPerSecond == 8);
            Measure(withJudgment, "judgmentAndGlow=True");
            if (notesPerSecond == 4096)
            {
                Measure(withJudgment with
                {
                    Skin = withJudgment.Skin with
                    {
                        NoteSkin = PlaybackChartViewerNoteSkin.Simple,
                        HitExplosionSkin = PlaybackChartViewerHitExplosionSkin.Standard,
                        HeldLongExplosionSkin = PlaybackChartViewerHeldLongExplosionSkin.None,
                        JudgmentSkin = PlaybackChartViewerJudgmentSkin.Standard,
                    },
                }, "Solid, Original bomb and judgment");
            }

            void Measure(PlaybackChartViewerSettings chartSettings, string condition, bool checkPixels = false)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                FrameCapture? captured = null;
                TestUiDispatcherHost.RunWindowTest(scope => captured = CaptureFrames(scope, chart, notesPerSecond,
                    audioSettings, chartSettings, checkPixels, cancellation.Token));
                FrameCapture capture = captured ?? throw new AssertFailedException("実パネルの測定結果がありません。");
                (Size Size, Rect ChartBounds, DpiScale Dpi) layout = (capture.Scene.Size, capture.Scene.ChartBounds, capture.Scene.Dpi);
                if (baseline is { } expected)
                {
                    Assert.AreEqual(expected, layout);
                }
                baseline = layout;

                IReadOnlyList<FrameSample> samples = capture.Samples;
                var intervals = new List<double>(samples.Count - 1);
                var drawingTimes = new List<double>(samples.Count);
                var predictedClockOffsets = new List<double>(samples.Count);
                for (int index = 0; index < samples.Count; index++)
                {
                    PlaybackViewerFrameTiming timing = samples[index].Timing;
                    drawingTimes.Add(Stopwatch.GetElapsedTime(timing.DrawStarted, timing.PresentCompleted).TotalMilliseconds);
                    if (index > 0)
                    {
                        intervals.Add(Stopwatch.GetElapsedTime(samples[index - 1].Timing.PresentCompleted, timing.PresentCompleted).TotalMilliseconds);
                    }
                    if (timing.Predicted)
                    {
                        predictedClockOffsets.Add(Stopwatch.GetElapsedTime(timing.DrawStarted, timing.ClockQpc).TotalMilliseconds);
                    }
                }

                TestContext.WriteLine(FormattableString.Invariant(
                    $"SP {name}, notesPerSecond={notesPerSecond}, chartDurationSec={capture.Duration.TotalSeconds:F3}, NULL_DEVICE {SampleRateHz}Hz, playbackRate=1, largePanel=true, bga=false, axis={chartSettings.Mode}, gameTravelMs={chartSettings.GameTravelMilliseconds:F0}, surfaceSizeDIP={layout.Size.Width:F2}x{layout.Size.Height:F2}, chartSizeDIP={layout.ChartBounds.Width:F2}x{layout.ChartBounds.Height:F2}, dpi={layout.Dpi.PixelsPerInchX:F2}x{layout.Dpi.PixelsPerInchY:F2}, sampleWindowSec=[3,7), sampledSongPositionSec={samples[0].Position.TotalSeconds:F6}..{samples[^1].Position.TotalSeconds:F6}, condition={condition}"));
                TestContext.WriteLine(Describe("DXGI Present成功間隔（画面外HWND、物理表示時刻の測定なし）", intervals));
                TestContext.WriteLine(Describe("描画開始からDXGI Present成功まで", drawingTimes)
                    + FormattableString.Invariant($", over8.33ms={ShareAbove(8.33):P2}, over4.17ms={ShareAbove(4.17):P2}"));

                predictedClockOffsets.Sort();
                int predictedCount = predictedClockOffsets.Count;
                string medianOffset = predictedCount == 0
                    ? "n/a"
                    : FormattableString.Invariant($"{(predictedClockOffsets[(predictedCount - 1) / 2] + predictedClockOffsets[predictedCount / 2]) / 2:F3}");
                TestContext.WriteLine(FormattableString.Invariant(
                    $"predictedClockFrames={predictedCount}/{samples.Count}, predictedClockShare={predictedCount / (double)samples.Count:P2}, drawStartToPredictedClockMedianMs={medianOffset}"));

                double ShareAbove(double milliseconds) => drawingTimes.Count(time => time > milliseconds) / (double)drawingTimes.Count;
            }
        }
    }

    private static FrameCapture CaptureFrames(TestWindowPresentationScope scope, ChartFile chart, int notesPerSecond,
        Settings audioSettings, PlaybackChartViewerSettings chartSettings, bool checkPixels, CancellationToken token)
    {
        var settings = new InMemoryPlaybackSettingsStore
        {
            PlayerPanelState = PlayerPanelState.TITLE_LARGE,
            PlayerVolume = 50,
            SinglePlay = true,
        };
        settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with
        {
            SeekDisplay = PlaybackViewerSeekDisplay.Standard,
            ShowBga = false,
            Chart = new() { Mode = chartSettings.Mode, TimePixelsPerSecond = chartSettings.TimePixelsPerSecond, BeatPixelsPerBeat = chartSettings.BeatPixelsPerBeat },
            Skins = new() { Keys7 = chartSettings.Skin },
        });
        var rows = new MainChartListViewModel { Rows = new List<object> { chart }, SelectedIndex = 0 };
        var runtime = new NullOutputPlaybackRuntime();
        var player = new InternalBMSAutoPlayerSoundOnly(new SettingsPlayerSettingsGateway(() => audioSettings), runtime);
        var dialogs = new FakePlaybackDialogService();
        var panel = new PlaybackPanelViewModel(player,
            new WpfPlaybackUiDispatcher(new WpfUiScheduler(() => TestUiDispatcherHost.Dispatcher)),
            new MainChartListPlaybackQueue(rows), settings, dialogs,
            failure => Assert.Fail($"試聴入力不良 {failure}"), new ChartFileOperationSynchronizer());
        var view = new PlaybackPanelView();
        var window = new Window { Content = view, Width = 1100, Height = 460, ShowInTaskbar = false };
        var receipt = new PlaybackInputReceipt();
        Task? playRequest = null;
        BassAudioSession? audio = null;
        var surface = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
        var failureNotice = (FrameworkElement)view.FindName("viewerFailureNotice");
        var cleanupFailures = new List<Exception>();
        ExceptionDispatchInfo? failure = null;
        FrameCapture? capture = null;
        try
        {
            view.DataContext = panel;
            scope.ShowAndWaitForContentRendered(window);
            playRequest = view.RequestPlaybackFromPlayButton(receipt);
            TestUiDispatcherHost.AwaitTaskOnDispatcher(playRequest.WaitAsync(token), "演奏入力");
            if (receipt.Failure is { } rejected) { ExceptionDispatchInfo.Capture(rejected).Throw(); }
            PlaybackStartReceipt start = receipt.Start ?? throw new AssertFailedException("演奏入力から開始通知を得られませんでした。");
            Assert.AreEqual(chart.Path, start.ChartPath);
            TestUiDispatcherHost.AwaitTaskOnDispatcher(start.Ready.WaitAsync(token), "内蔵演奏Ready");
            audio = start.NativeObservation?.Session ?? throw new AssertFailedException("実音声セッションがありません。");
            Assert.AreSame(runtime.Session, audio);
            Assert.AreEqual(BassAudioPlayer.DeviceDriver.NULL_DEVICE, audio.ActualBackend);
            Assert.AreEqual(SampleRate.SAMPLE_RATE_48000Hz, audio.NegotiationResult?.ActualRate);
            Assert.AreEqual(1f, player.ReadViewerPlayer()?.PlaybackRate);

            PlaybackViewerPlayback playback = panel.ViewerPlayback ?? throw new AssertFailedException("Readyになった演奏の譜面と時計がありません。");
            Assert.AreEqual(start.Generation, playback.Generation);
            Assert.AreEqual(start.PlaybackPath, playback.Chart.Path);
            Assert.AreEqual(ChartSeconds * notesPerSecond, playback.Chart.TotalNoteCount);
            Assert.IsTrue(playback.Duration >= TimeSpan.FromSeconds(12), "測定用譜面の曲長が12秒に達していません。");

            capture = ObserveFrames(view, start, playback, chartSettings, token);
            Assert.IsTrue(panel.IsPlaying);
            Assert.AreSame(playback, panel.ViewerPlayback);
            Assert.AreSame(capture.Scene.Data, surface.Data);
            Assert.IsTrue(surface.IsVisible);
            Assert.IsFalse(failureNotice.IsVisible, "実パネルに譜面の描画失敗が表示されました。");
            if (checkPixels)
            {
                AssertMovingNotes(view, start, playback, capture.Scene, token);
            }
            audio.ThrowIfCallbackOutputFailed();
        }
        catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
        finally
        {
            Recover(panel.BeginShutdown);
            Recover(() => TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.CloseForShutdown(), "演奏と譜面準備の回収"));
            if (playRequest is not null)
            {
                Recover(() => TestUiDispatcherHost.AwaitTaskOnDispatcher(playRequest, "投入済み演奏入力の回収"));
            }
            if (receipt.Start is { } start)
            {
                Recover(() =>
                {
                    try { TestUiDispatcherHost.AwaitTaskOnDispatcher(start.Completion, "演奏の終端"); }
                    catch (OperationCanceledException) when (start.Completion.IsCanceled) { }
                });
            }
            Recover(() => view.DataContext = null);
            Recover(() => TestUiDispatcherHost.AwaitTaskOnDispatcher(view.CloseNativeViewerAsync(), "大型再生面の回収"));
            Recover(view.DisposePlayerHost);
            Recover(runtime.Free);
        }

        if (failure is not null)
        {
            if (cleanupFailures.Count > 0) { failure.SourceException.Data["PlaybackCleanup"] = new AggregateException(cleanupFailures); }
            failure.Throw();
        }
        if (cleanupFailures.Count > 0) { throw new AggregateException(cleanupFailures); }
        Assert.IsTrue(audio is { IsReleased: true, OwnedStreamCount: 0 }, "実音声セッションまたは音源が残っています。");
        Assert.AreEqual(0, dialogs.PlaybackFailureNotificationCount, dialogs.LastPlaybackFailure?.ToString());
        return capture ?? throw new AssertFailedException("採取結果がありません。");

        void Recover(Action action)
        {
            try { action(); }
            catch (Exception error) { cleanupFailures.Add(error); }
        }
    }

    private static FrameCapture ObserveFrames(PlaybackPanelView view, PlaybackStartReceipt start,
        PlaybackViewerPlayback playback, PlaybackChartViewerSettings chartSettings, CancellationToken token)
    {
        long revision = playback.GetPosition().Revision;
        PlaybackViewerScene? baseline = null;
        bool preparedBeforeStart = false;
        var samples = new List<FrameSample>(1024);
        var completion = new TaskCompletionSource<FrameCapture>(TaskCreationOptions.RunContinuationsAsynchronously);
        view.ViewerFramePresented += OnPresented;
        try
        {
            const string phase = "DXGIで曲位置3秒から7秒までの提示";
            TestUiDispatcherHost.AwaitPresentationOnDispatcher(
                TestUiDispatcherHost.AwaitNotificationAsync(completion.Task, start.Completion, phase).WaitAsync(token), phase);
            return completion.Task.GetAwaiter().GetResult();
        }
        finally
        {
            view.ViewerFramePresented -= OnPresented;
            completion.TrySetCanceled();
        }

        void OnPresented(PlaybackViewerScene scene, PlaybackClockFrame clock, PlaybackViewerFrameTiming timing)
        {
            if (completion.Task.IsCompleted) { return; }

            try
            {
                if (clock.Position < CaptureStart && baseline is null)
                {
                    preparedBeforeStart |= ReferenceEquals(scene.Playback, playback)
                        && scene.Data is { IsSupported: true, LaneMode: PlaybackLaneMode.Beat7 }
                        && scene.ChartBounds is { Width: > 0, Height: > 0 };
                    return;
                }

                if (baseline is null)
                {
                    Assert.IsTrue(preparedBeforeStart, "曲位置3秒までに準備済み譜面が提示されませんでした。");
                    Assert.AreSame(playback, scene.Playback);
                    Assert.IsTrue(scene.Data is { IsSupported: true, LaneMode: PlaybackLaneMode.Beat7 });
                    Assert.IsTrue(scene.ChartBounds is { Width: > 0, Height: > 0 });
                    baseline = scene;
                }

                if (!ReferenceEquals(scene, baseline))
                {
                    Assert.AreSame(playback, scene.Playback, "採取中に再生曲が変わりました。");
                    Assert.AreSame(baseline.Data, scene.Data, "採取中に譜面索引が変わりました。");
                    Assert.AreEqual(baseline.Size, scene.Size);
                    Assert.AreEqual(baseline.ChartBounds, scene.ChartBounds);
                    Assert.AreEqual(baseline.Dpi, scene.Dpi);
                }
                Assert.AreEqual(revision, clock.Revision, "採取中にシーク世代が変わりました。");
                Assert.AreEqual(1d, clock.Rate);
                Assert.AreEqual(chartSettings, scene.Settings);
                Assert.IsTrue(scene.BgaBounds.IsEmpty, "BGAオフの測定条件でBGAが表示されました。");
                Assert.IsTrue(timing.DrawStarted <= timing.PresentCompleted, "提示時刻が描画開始より前です。");

                if (samples.Count > 0)
                {
                    FrameSample previous = samples[^1];
                    Assert.IsTrue(previous.Position <= clock.Position && previous.Timing.PresentCompleted < timing.PresentCompleted,
                        "採取中に曲位置が戻るか、提示成功時刻が単調増加しませんでした。");
                }

                if (clock.Position >= CaptureEnd)
                {
                    Assert.IsTrue(samples.Count >= 2 && samples[0].Position < samples[^1].Position,
                        "異なる提示成功と進行した曲位置を採取できませんでした。");
                    completion.TrySetResult(new FrameCapture(baseline, playback.Duration, samples));
                }
                else if (clock.Position >= CaptureStart)
                {
                    samples.Add(new FrameSample(clock.Position, timing));
                }
            }
            catch (Exception error) { completion.TrySetException(error); }
        }
    }

    private static void AssertMovingNotes(PlaybackPanelView view, PlaybackStartReceipt start, PlaybackViewerPlayback playback,
        PlaybackViewerScene scene, CancellationToken token)
    {
        // 判定線と演出から離れた譜面上部では、濃い青は黒鍵のノーツ頭を示します。
        Rect chart = scene.ChartBounds;
        var bounds = new Rect(chart.Left + chart.Width * 0.25, chart.Top + chart.Height * 0.05,
            chart.Width * 0.5, chart.Height * 0.55);
        using var readDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        readDeadline.CancelAfter(TimeSpan.FromSeconds(5));
        Int32Rect pixels = PlaybackViewerPerformanceCapture.ToPixels(bounds, scene.Dpi);
        int stride = pixels.Width * 4;
        byte[] bgra = new byte[stride * pixels.Height];
        int[]? first = null;
        while (playback.CurrentTime < CaptureEnd + TimeSpan.FromSeconds(3))
        {
            BitmapSource image = PlaybackViewerPerformanceCapture.Read(view, "提示後のノーツ画素", readDeadline.Token, start.Completion);
            image.CopyPixels(pixels, bgra, stride, 0);
            var hits = new List<int>();
            for (int offset = 0; offset < bgra.Length; offset += 4)
            {
                if (bgra[offset] > 160 && bgra[offset] - bgra[offset + 1] > 80 && bgra[offset] - bgra[offset + 2] > 80)
                {
                    hits.Add(offset);
                }
            }

            if (hits.Count == 0) { continue; }
            if (first is not null && !hits.SequenceEqual(first)) { return; }
            first ??= hits.ToArray();
        }

        Assert.Fail("採取区間の後に曲位置が進んでも、DXGIバックバッファーの黒鍵ノーツ画素の移動を確認できませんでした。");
    }

    private static string Describe(string label, List<double> times)
    {
        times.Sort();
        return FormattableString.Invariant($"{label}, count={times.Count}, p50Ms={Percentile(0.50):F3}, p95Ms={Percentile(0.95):F3}, p99Ms={Percentile(0.99):F3}, maxMs={times[^1]:F3}");

        double Percentile(double fraction) => times[(int)Math.Ceiling(times.Count * fraction) - 1];
    }

    private static void WriteWave(string path, int frames)
    {
        using var wave = AudioMixerSignalFixture.TemporaryFloatWave.Create(SampleRateHz, frames, _ => 0.0625f);
        File.Copy(wave.Path, path);
    }

    private static ChartFile WriteChart(string path, string name, int notesPerSecond)
    {
        // BPM 120では一秒が2拍です。x=1〜7の打点を同時刻に重ねず、両条件を同じ小節で終えます。
        var contents = new
        {
            version = "1.0.0",
            info = new { title = name, mode_hint = "beat-7k", init_bpm = 120, resolution = Resolution },
            lines = Enumerable.Range(0, ChartSeconds / 2 + 1).Select(measure => new { y = measure * 4 * Resolution }).ToArray(),
            sound_channels = new[]
            {
                new { name = "bed.wav", notes = new[] { new { x = 0, y = 0 } } },
                new
                {
                    name = "key.wav",
                    notes = Enumerable.Range(0, ChartSeconds * notesPerSecond)
                        .Select(index => new { x = index % 7 + 1, y = index * (2 * Resolution / notesPerSecond) }).ToArray(),
                },
            },
        };
        using FileStream stream = File.Create(path);
        JsonSerializer.Serialize(stream, contents);
        return ChartTestValues.Empty(ChartFileKind.Bmson) with { Path = path, RawTitle = name };
    }

    private sealed record FrameCapture(PlaybackViewerScene Scene, TimeSpan Duration, IReadOnlyList<FrameSample> Samples);

    private readonly record struct FrameSample(TimeSpan Position, PlaybackViewerFrameTiming Timing);
}
