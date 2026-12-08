using System.Diagnostics;
using System.IO;
using BeMusicSeeker.Models;
using BeMusicSeeker.Runtime;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Processes;
using BeMusicSeeker.TestSupport.Scenarios;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.Scenarios.Tests.Playback;

/// <summary>実Appの通常選曲・制御・一時試聴を、実Readyと受動PCM、実停止解放まで接続します。</summary>
[TestClass]
public sealed class PlaybackScenarioTests
{
    /// <summary>
    /// 保証: 大型PLAYER面で実BMSを選曲すると配布FFmpegがロードされ、破損層の復号失敗後に同じ曲の実PCMが出力されます。
    /// 通常Nextで別曲へ進み、その自然完了・明示停止解放・再開始も確認します。
    /// </summary>
    [TestMethod(DisplayName = "[SC-12] 実BMSの通常選曲・BGAと発音・自然完了・明示停止と再開始")]
    [TestCategory("Full")]
    public async Task SC12_NativePlayback_NextCompletionStopAndStart()
    {
        await RunAsync(async (app, fixture, deadline) =>
        {
            ScenarioLibrarySnapshot library = (await app.SnapshotAsync(deadline)).Snapshot;
            Assert.IsTrue(library.Visible.Any(chart => chart.Path == fixture.Bms));
            Assert.IsTrue(library.Visible.Any(chart => chart.Path == fixture.NextBms));
            ScenarioPlaybackReceipt started = await ActivateWithBgaAsync(app, fixture, deadline);
            ScenarioPlaybackReceipt next = await app.PlaybackAsync(ScenarioPlaybackAction.Next, fixture.NextBms, deadline, waitForCompletion: true);
            Assert.AreEqual(fixture.NextBms, next.ChartPath);
            Assert.AreEqual(fixture.NextBms, next.PlaybackPath);
            Assert.IsTrue(next.ReadySucceeded);
            Assert.AreNotEqual(started.Generation, next.Generation);
            Assert.AreEqual("RanToCompletion", next.CompletionStatus);
            AssertPcm(next, second: true);
            // 動画のある最初の譜面から切り替えた後に調べます。アプリはロード済みの動画APIをプロセス内に保持します。
            AssertBundledVideoModules(app.ProcessId);
            AssertStopped(await app.PlaybackAsync(ScenarioPlaybackAction.Stop, fixture.NextBms, deadline), next);
            ScenarioPlaybackReceipt again = await app.PlaybackAsync(ScenarioPlaybackAction.Start, fixture.NextBms, deadline);
            AssertStarted(again, fixture.NextBms, temporary: false);
            Assert.AreNotEqual(next.Generation, again.Generation);
            AssertPcm(again, second: true);
            AssertStopped(await app.PlaybackAsync(ScenarioPlaybackAction.Stop, fixture.NextBms, deadline), again);
        });
    }

    /// <summary>保証: 実Drop・保留・宛先指定から入れ子試聴へ到達し、元名とbytes・非所有物を保全して停止後に再試聴できます。</summary>
    [TestMethod(DisplayName = "[SC-12] 入れ子bmsonの一時試聴・停止解放と再開始")]
    [TestCategory("Full")]
    public async Task SC12_TemporaryBmson_PreservesNestedInputAndReleasesOwnedCopies()
    {
        await RunAsync(async (app, fixture, deadline) =>
        {
            Assert.IsTrue((await app.SnapshotAsync(deadline)).Snapshot.Catalog
                .Any(chart => Path.GetDirectoryName(chart.Path) == fixture.Destination), "宛先は起動時に読み込んだ所持譜面のdirectoryです。");
            ScenarioDropCompleted drop = await app.DropAsync([fixture.Package], deadline);
            Assert.IsNull(drop.Failure, drop.Failure?.StackTrace);
            Assert.IsNotNull(drop.Result);
            Assert.IsFalse(drop.Result.HasRequiredFailure);
            ScenarioPackageViewCompleted pending = await app.NavigatePackagesAsync(true, deadline);
            Assert.IsTrue(pending.Rows.Any(row => row.Chart.Path == fixture.Preview));
            ScenarioPendingCompleted selected = await app.ApplyPendingAsync(ScenarioPendingAction.Set, [fixture.Preview], deadline, fixture.Destination);
            Assert.AreEqual(fixture.Destination, selected.View.Rows.Single(row => row.Chart.Path == fixture.Preview).Destination);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                ScenarioPlaybackReceipt started = await app.PlaybackAsync(attempt == 0 ? ScenarioPlaybackAction.Activate : ScenarioPlaybackAction.Start, fixture.Preview, deadline);
                AssertStarted(started, fixture.Preview, temporary: true);
                Assert.AreEqual(Path.Combine(fixture.Destination, "nested"), Path.GetDirectoryName(started.PlaybackPath));
                AssertPcm(started, second: false);
                Assert.AreNotEqual("RanToCompletion", started.CompletionStatus, "演奏中の明示停止を確認します。");
                // Ready後の回収は許容し、Completionまで一時copyが存在し続けるとは要求しません。
                AssertStopped(await app.PlaybackAsync(ScenarioPlaybackAction.Stop, fixture.Preview, deadline), started);
                AssertFiles(fixture.Package, fixture.SourceBytes);
                AssertFiles(fixture.Destination, fixture.DestinationBytes);
            }
        }, temporaryPlayback: true);
    }

    private static async Task RunAsync(Func<ApplicationScenarioDriver, PlaybackScenarioFixture, ProcessDeadline, Task> body, bool temporaryPlayback = false)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        try
        {
            await using var fixture = new PlaybackScenarioFixture(workspace, temporaryPlayback);
            var deadline = ProcessDeadline.FromSuiteEnvironment(TimeSpan.FromMinutes(3));
            string executable = ScenarioApplicationPaths.ExecutablePath;
            ApplicationScenarioDriver app = await ApplicationScenarioDriver.StartAsync(executable, fixture.Profile,
                workspace.GetPath("session.json"), workspace.CaseId, fixture.UpdateUrl, deadline, nullOutputPlayback: true);
            Exception? primary = null;
            ProcessDeadline? failureCleanup = null;
            try
            {
                ScenarioInitializationResult startup = await app.WaitForStartupAsync(deadline);
                Assert.AreEqual(StartupInitializationOutcome.Succeeded, startup.Outcome);
                Assert.IsTrue(startup.IsInitializationCompleted && startup.CompletionPublished);
                Assert.IsNull(startup.Failure);
                await body(app, fixture, deadline);
                await app.CloseAsync(deadline);
                AssertFiles(fixture.Root, fixture.RootBytes);
            }
            catch (Exception failure)
            {
                primary = failure;
                failureCleanup = deadline.AddGrace(TimeSpan.FromSeconds(10)).LimitRemaining(TimeSpan.FromSeconds(10));
                throw;
            }
            finally
            {
                try { await app.DisposeAsync(failureCleanup ?? deadline); }
                catch (Exception cleanup) when (primary is not null) { primary.Data["ScenarioCleanupFailure"] = cleanup; }
            }
        }
        catch { workspace.PreserveArtifacts(); throw; }
    }

    private static void AssertStarted(ScenarioPlaybackReceipt value, string path, bool temporary)
    {
        Assert.IsTrue(value.Generation > 0 && value.ReadySucceeded);
        Assert.AreEqual(path, value.ChartPath);
        Assert.AreEqual(temporary, !string.Equals(path, value.PlaybackPath, StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(value.NativeReleased || value.StopCompleted);
        Assert.AreNotEqual("Faulted", value.CompletionStatus);
        Assert.AreNotEqual("Canceled", value.CompletionStatus);
    }

    private static async Task<ScenarioPlaybackReceipt> ActivateWithBgaAsync(
        ApplicationScenarioDriver app, PlaybackScenarioFixture fixture, ProcessDeadline deadline)
    {
        Assert.IsFalse(fixture.HasBrokenBgaDiagnostic(), "選曲前に同じ破損層の診断が記録されています。");
        Task<ScenarioPlaybackReceipt> activation = app.PlaybackAsync(ScenarioPlaybackAction.Activate, fixture.Bms,
            deadline.LimitRemaining(TimeSpan.FromSeconds(20)));
        long diagnosedAt;
        try
        {
            diagnosedAt = await WaitForBgaDiagnosticAsync(fixture, activation);
        }
        catch (Exception diagnosticFailure)
        {
            // 読取りの異常時にも、この選曲要求の応答または外部プロセス用の期限まで合流します。
            try { await activation; }
            catch (Exception playbackFailure)
            {
                if (!ReferenceEquals(playbackFailure, diagnosticFailure))
                {
                    diagnosticFailure.Data["PlaybackActivationFailure"] = playbackFailure;
                }
            }
            throw;
        }
        ScenarioPlaybackReceipt started = await activation;
        AssertStarted(started, fixture.Bms, temporary: false);
        PlaybackPcmSnapshot pcm = AssertPcm(started, second: false);
        // パイプ応答の受信時刻ではなく、同一Windows起動の単調時計で実PCMの捕捉時刻を照合します。
        Assert.IsTrue(pcm.CapturedAtTimestamp > diagnosedAt, "破損BGAの診断を観測する前に実PCMが捕捉されました。");
        return started;
    }

    private static async Task<long> WaitForBgaDiagnosticAsync(
        PlaybackScenarioFixture fixture, Task<ScenarioPlaybackReceipt> activation)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        while (!activation.IsCompleted)
        {
            if (fixture.HasBrokenBgaDiagnostic())
            {
                return Stopwatch.GetTimestamp();
            }
            await timer.WaitForNextTickAsync();
        }
        await activation;
        throw new AssertFailedException("実PCMの捕捉までに、この選曲の破損BGA診断を確認できませんでした。");
    }

    private static void AssertStopped(ScenarioPlaybackReceipt stopped, ScenarioPlaybackReceipt started)
    {
        Assert.AreEqual(started.Generation, stopped.Generation);
        Assert.AreEqual(started.ChartPath, stopped.ChartPath);
        Assert.AreEqual(started.PlaybackPath, stopped.PlaybackPath);
        Assert.IsTrue(stopped.StopCompleted && stopped.NativeReleased && stopped.ReadySucceeded);
        Assert.IsTrue(stopped.CompletionStatus is "RanToCompletion" or "Canceled", stopped.CompletionStatus);
    }

    private static PlaybackPcmSnapshot AssertPcm(ScenarioPlaybackReceipt receipt, bool second)
    {
        PlaybackPcmSnapshot pcm = receipt.Pcm ?? throw new AssertFailedException("開始後の実PCMがありません。");
        Assert.AreEqual(48000, pcm.SampleRate);
        Assert.AreEqual(2, pcm.Channels);
        Assert.IsTrue(pcm.Samples.Length is > 0 and <= 128);
        Assert.IsTrue(pcm.Samples.All(float.IsFinite));
        // WAVの整数振幅、製品の譜面gain 0.4、明示した出力gain 1から独立に算出します。
        float expectedLeft = (second ? 4096f : 8192f) / 32768f * 0.4f;
        float expectedRight = (second ? 12288f : -4096f) / 32768f * 0.4f;
        Assert.IsTrue(pcm.Samples.Where((_, index) => index % 2 == 0).Any(value => Math.Abs(value - expectedLeft) < 0.0001f));
        Assert.IsTrue(pcm.Samples.Where((_, index) => index % 2 == 1).Any(value => Math.Abs(value - expectedRight) < 0.0001f));
        return pcm;
    }

    private static void AssertBundledVideoModules(int processId)
    {
        string nativeDirectory = Path.Combine(ScenarioApplicationPaths.RootDirectory, "libs", "x64");
        using var process = Process.GetProcessById(processId);
        ProcessModule[] modules = process.Modules.Cast<ProcessModule>().ToArray();
        string[] names = ["bms_video.dll", "avformat-63.dll", "avcodec-63.dll", "avutil-61.dll", "swscale-10.dll"];
        foreach (string name in names)
        {
            ProcessModule[] matches = modules.Where(module => string.Equals(module.ModuleName, name, StringComparison.OrdinalIgnoreCase)).ToArray();
            Assert.HasCount(1, matches, $"実Appのロード済みモジュール: {name}");
            string expectedPath = Path.Combine(nativeDirectory, name);
            Assert.IsTrue(string.Equals(expectedPath, matches[0].FileName, StringComparison.OrdinalIgnoreCase),
                $"配布DLLの実ロード先: 期待 {expectedPath}、実際 {matches[0].FileName}");
        }
    }

    private static void AssertFiles(string root, IReadOnlyDictionary<string, byte[]> expected)
    {
        IReadOnlyDictionary<string, byte[]> actual = PlaybackScenarioFixture.CaptureFiles(root);
        CollectionAssert.AreEquivalent(expected.Keys.ToArray(), actual.Keys.ToArray());
        foreach (KeyValuePair<string, byte[]> entry in expected) { CollectionAssert.AreEqual(entry.Value, actual[entry.Key], entry.Key); }
    }
}
