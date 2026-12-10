#nullable enable
using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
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

/// <summary>実パネルの演奏中のフレーム受信間隔と、譜面面の描画命令の記録時間を測ります。</summary>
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

    /// <summary>通常と高密度の7鍵SPで、同じ演奏の曲位置が進む間のWPF受信間隔と、その位置での実描画処理時間を測ります。</summary>
    /// <remarks>共有の画面外HWNDで描画された譜面を確認し、欠測、曲やシーク世代の変化、描画の失敗を検出します。独立した譜面面では音声回収後に元と同じ表示条件で描画命令の記録時間を測ります。</remarks>
    [TestMethod]
    [TestCategory("Suite.audio")]
    public void EmbeddedPanel_ReportsFrameIntervalsAndChartDrawingTime()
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

        (Size Size, DpiScale Dpi, PlaybackChartViewerSettings Settings)? baseline = null;
        foreach ((string name, int notesPerSecond) in new[] { ("normal", 8), ("dense", 4096) })
        {
            cancellation.Token.ThrowIfCancellationRequested();
            ChartFile chart = WriteChart(workspace.GetPath(name + ".bmson"), name, notesPerSecond);
            FrameCapture? captured = null;
            TestUiDispatcherHost.RunWindowTest(scope => captured = CaptureFrames(scope, chart, notesPerSecond,
                audioSettings, cancellation.Token));
            FrameCapture capture = captured ?? throw new AssertFailedException("実パネルの測定結果がありません。");
            if (baseline is { } expected)
            {
                Assert.AreEqual(expected.Size, capture.Size);
                Assert.AreEqual(expected.Dpi.DpiScaleX, capture.Dpi.DpiScaleX);
                Assert.AreEqual(expected.Dpi.DpiScaleY, capture.Dpi.DpiScaleY);
                Assert.AreEqual(expected.Settings, capture.Settings);
            }
            baseline = (capture.Size, capture.Dpi, capture.Settings);

            TestUiDispatcherHost.Invoke(() =>
            {
                IReadOnlyList<FrameSample> samples = capture.Samples;
                var intervals = new List<double>(samples.Count - 1);
                for (int index = 1; index < samples.Count; index++)
                {
                    intervals.Add(Stopwatch.GetElapsedTime(samples[index - 1].Timestamp, samples[index].Timestamp).TotalMilliseconds);
                }

                TestContext.WriteLine(FormattableString.Invariant(
                    $"SP {name}, notesPerSecond={notesPerSecond}, chartDurationSec={capture.Duration.TotalSeconds:F3}, NULL_DEVICE {SampleRateHz}Hz, playbackRate=1, largePanel=true, bga=false, axis={capture.Settings.Mode}, gameTravelMs={capture.Settings.GameTravelMilliseconds:F0}, sizeDIP={capture.Size.Width:F2}x{capture.Size.Height:F2}, dpi={capture.Dpi.PixelsPerInchX:F2}x{capture.Dpi.PixelsPerInchY:F2}, sampleWindowSec=[3,7), sampledSongPositionSec={samples[0].Position.TotalSeconds:F6}..{samples[^1].Position.TotalSeconds:F6}"));
                TestContext.WriteLine(Describe("WPF CompositionTarget.Rendering受信間隔（画面外HWND）", intervals));
                ReportDrawing(capture.Settings, "judgmentAndGlow=False");
                PlaybackChartViewerSettings withJudgment = capture.Settings with { ShowJudgmentText = true, ShowHitGlow = true };
                ReportDrawing(withJudgment, "judgmentAndGlow=True");
                if (notesPerSecond == 4096)
                {
                    ReportDrawing(withJudgment with
                    {
                        NoteSkin = PlaybackChartViewerNoteSkin.Simple,
                        HitExplosionSkin = PlaybackChartViewerHitExplosionSkin.Standard,
                        HeldLongExplosionSkin = PlaybackChartViewerHeldLongExplosionSkin.None,
                        JudgmentSkin = PlaybackChartViewerJudgmentSkin.Standard,
                    }, "Solid, Original bomb and judgment");
                }

                void ReportDrawing(PlaybackChartViewerSettings settings, string condition)
                {
                    (List<double> drawingTimes, long[] allocated) = MeasureDrawing(capture, settings, cancellation.Token);
                    Array.Sort(allocated);
                    TestContext.WriteLine(Describe($"譜面面 SetPosition+Arrange の描画命令記録までの同期経過 ({condition})", drawingTimes)
                        + FormattableString.Invariant($", over8.33ms={ShareAbove(8.33):P2}, over4.17ms={ShareAbove(4.17):P2}")
                        + $", allocatedBytesPerFrame p50={allocated[(allocated.Length - 1) / 2]}, max={allocated[^1]}");

                    double ShareAbove(double milliseconds) => drawingTimes.Count(time => time > milliseconds) / (double)drawingTimes.Count;
                }
            });
        }
    }

    private static FrameCapture CaptureFrames(TestWindowPresentationScope scope, ChartFile chart, int notesPerSecond,
        Settings audioSettings, CancellationToken token)
    {
        var settings = new InMemoryPlaybackSettingsStore
        {
            PlayerPanelState = PlayerPanelState.BMS_PLAYER,
            PlayerVolume = 50,
            SinglePlay = true,
        };
        settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with
        {
            UseDensity = false,
            ShowBga = false,
            Chart = PlaybackChartViewerSettings.Default with
            {
                Mode = PlaybackChartViewerMode.Game,
                NoteThickness = 4,
                ShowJudgmentText = false,
                ShowHitGlow = false,
            },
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
        Exception? renderFailure = null;
        var surface = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
        var bga = (PlaybackBgaSurface)view.FindName("viewerBgaSurface");
        var cleanupFailures = new List<Exception>();
        ExceptionDispatchInfo? failure = null;
        FrameCapture? capture = null;

        void OnRenderFailed(Exception error) => renderFailure = error;
        surface.RenderFailed += OnRenderFailed;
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

            AwaitRendering((_, _) =>
            {
                ThrowIfRenderFailed();
                Assert.IsTrue(playback.GetPosition().Position < CaptureStart, "曲位置3秒までに譜面面の描画を確認できませんでした。");
                return surface.IsVisible && surface.Data is { IsSupported: true, LaneMode: PlaybackLaneMode.Beat7 }
                    && surface.RenderSize.Width > 0 && surface.RenderSize.Height > 0
                    && HasDrawing(surface);
            }, start, "測定前の譜面面の描画", token);

            PlaybackChartViewerData data = surface.Data ?? throw new AssertFailedException("描画確認した譜面データがありません。");
            Size size = surface.RenderSize;
            DpiScale dpi = VisualTreeHelper.GetDpi(surface);
            PlaybackChartViewerSettings chartSettings = surface.Settings;
            long revision = playback.GetPosition().Revision;
            var samples = new List<FrameSample>(1024);
            TimeSpan? lastRenderingTime = null;
            bool observedBeforeStart = false;
            AwaitRendering((renderingTime, timestamp) =>
            {
                if (renderingTime == lastRenderingTime) { return false; }
                lastRenderingTime = renderingTime;
                ThrowIfRenderFailed();
                (TimeSpan position, long currentRevision) = playback.GetPosition();
                DpiScale currentDpi = VisualTreeHelper.GetDpi(surface);
                if (!ReferenceEquals(panel.ViewerPlayback, playback) || currentRevision != revision
                    || !panel.IsPlaying || !surface.IsVisible || !ReferenceEquals(surface.Data, data)
                    || surface.RenderSize != size || currentDpi.DpiScaleX != dpi.DpiScaleX || currentDpi.DpiScaleY != dpi.DpiScaleY
                    || surface.Settings != chartSettings || bga.IsVisible)
                {
                    throw new AssertFailedException("採取中に再生・シークの世代、再生状態、または譜面面の表示条件が変わりました。");
                }
                if (position < CaptureStart)
                {
                    Assert.HasCount(0, samples, "採取を始めた後に曲位置が開始境界より前に戻りました。");
                    observedBeforeStart = true;
                    return false;
                }
                if (!observedBeforeStart)
                {
                    throw new AssertFailedException("計測開始境界を通過する前にWPFの受信を確認できませんでした。");
                }
                if (position >= CaptureEnd) { return true; }
                if (samples.Count > 0 && position < samples[^1].Position)
                {
                    throw new AssertFailedException("採取中に曲位置が戻りました。");
                }
                samples.Add(new FrameSample(position, timestamp));
                return false;
            }, start, "曲位置3秒から7秒までの描画イベント", token);

            Assert.IsTrue(samples.Count >= 2 && samples[0].Position < samples[^1].Position,
                "異なる描画イベントと進行する曲位置を採取できませんでした。");
            Assert.IsTrue(HasDrawing(surface), "採取後の譜面面の描画が空です。");
            audio.ThrowIfCallbackOutputFailed();
            capture = new FrameCapture(data, chartSettings, playback.Placement, size, dpi, playback.Duration, samples);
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
            surface.RenderFailed -= OnRenderFailed;
            Recover(() => view.DataContext = null);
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
        ThrowIfRenderFailed();
        return capture ?? throw new AssertFailedException("採取結果がありません。");

        void Recover(Action action)
        {
            try { action(); }
            catch (Exception error) { cleanupFailures.Add(error); }
        }

        void ThrowIfRenderFailed()
        {
            if (renderFailure is { } error) { throw new AssertFailedException("実パネルの譜面面で描画例外が発生しました。", error); }
        }
    }

    private static void AwaitRendering(Func<TimeSpan, long, bool> observed, PlaybackStartReceipt start,
        string phase, CancellationToken token)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnRendering(object? sender, EventArgs args)
        {
            if (completion.Task.IsCompleted || args is not RenderingEventArgs rendering) { return; }
            long timestamp = Stopwatch.GetTimestamp();
            try
            {
                if (start.Completion.IsCompleted)
                {
                    start.Completion.GetAwaiter().GetResult();
                    throw new AssertFailedException($"{phase}の前に演奏が終了しました。");
                }
                if (observed(rendering.RenderingTime, timestamp)) { completion.TrySetResult(); }
            }
            catch (Exception error) { completion.TrySetException(error); }
        }

        CompositionTarget.Rendering += OnRendering;
        try
        {
            TestUiDispatcherHost.AwaitPresentationOnDispatcher(
                TestUiDispatcherHost.AwaitNotificationAsync(completion.Task, start.Completion, phase).WaitAsync(token), phase);
        }
        finally
        {
            CompositionTarget.Rendering -= OnRendering;
            completion.TrySetCanceled();
        }
    }

    private static (List<double> Times, long[] Allocated) MeasureDrawing(FrameCapture capture, PlaybackChartViewerSettings settings,
        CancellationToken token)
    {
        var surface = new PlaybackChartViewerSurface
        {
            GreatLabel = BeMusicSeeker.Properties.Resources.Playback_viewer_great,
        };
        surface.SetPresentation(capture.Data, settings, capture.Placement);
        VisualTreeHelper.SetRootDpi(surface, capture.Dpi);
        surface.Measure(capture.Size);
        var bounds = new Rect(capture.Size);
        Exception? failure = null;
        surface.RenderFailed += error => failure = error;
        // 二つの曲位置で描画を暖機し、採取条件が成立していることを確認します。
        surface.SetPosition(TimeSpan.FromSeconds(1.625));
        surface.Arrange(bounds);
        surface.SetPosition(TimeSpan.FromSeconds(1.875));
        surface.Arrange(bounds);
        ThrowIfRenderFailed();
        Assert.AreEqual(capture.Size, surface.RenderSize);
        Assert.IsTrue(HasDrawing(surface), "独立した譜面面の描画が空です。");

        var times = new List<double>(capture.Samples.Count);
        var allocated = new List<long>(capture.Samples.Count);
        TimeSpan? previous = null;
        foreach (FrameSample sample in capture.Samples)
        {
            token.ThrowIfCancellationRequested();
            if (previous == sample.Position) { continue; }
            previous = sample.Position;
            long before = GC.GetAllocatedBytesForCurrentThread();
            long started = Stopwatch.GetTimestamp();
            surface.SetPosition(sample.Position);
            surface.Arrange(bounds);
            double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            allocated.Add(GC.GetAllocatedBytesForCurrentThread() - before);
            times.Add(elapsed);
            ThrowIfRenderFailed();
        }
        Assert.IsTrue(HasDrawing(surface), "同期測定後の譜面面の描画が空です。");
        return (times, allocated.ToArray());

        void ThrowIfRenderFailed()
        {
            if (failure is { } error) { throw new AssertFailedException("独立した譜面面で描画例外が発生しました。", error); }
        }
    }

    private static bool HasDrawing(PlaybackChartViewerSurface surface) =>
        VisualTreeHelper.GetDrawing(surface) is { Bounds.IsEmpty: false };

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

    private sealed record FrameCapture(PlaybackChartViewerData Data, PlaybackChartViewerSettings Settings, PlaybackChartViewerPlacement Placement,
        Size Size, DpiScale Dpi, TimeSpan Duration, IReadOnlyList<FrameSample> Samples);

    private readonly record struct FrameSample(TimeSpan Position, long Timestamp);
}
