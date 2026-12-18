using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Processes;
using BeMusicSeeker.TestSupport.Verification;

namespace BeMusicSeeker.Core.Tests.Verification;

/// <summary>実native故障を注入せず、同じ音声終了処理の非成功exit・診断・媒体・後続到達を実子processで検査します。</summary>
[TestClass]
public sealed class AudioEncoderTestTerminationTests
{
    /// <summary>子processの元出力を表明前に記録し、最初の失敗でも終端診断をTRXへ残します。</summary>
    public TestContext? TestContext { get; set; }

    /// <summary>未解放の条件だけが診断を保全して専用の終了値で直ちに終端し、次初期化・finally・終了通知を実行しません。</summary>
    [TestMethod]
    [DataRow("stop-unconfirmed", AudioEncoderTestTermination.UnreleasedOwnerExitCode)]
    [DataRow("exit-unconfirmed", AudioEncoderTestTermination.UnreleasedOwnerExitCode)]
    [DataRow("writer-unreleased", AudioEncoderTestTermination.UnreleasedOwnerExitCode)]
    [DataRow("diagnostic-write-failed", AudioEncoderTestTermination.UnreleasedOwnerExitCode)]
    [DataRow("not-started", 0)]
    [DataRow("initialization-failed", 7)]
    [DataRow("assertion", 7)]
    [DataRow("fault", 7)]
    [DataRow("cancel", 7)]
    [DataRow("released", 0)]
    [DataRow("handle-dispose-failed", 7)]
    public async Task UnconfirmedOwnerStopsNextInitializationAndPreservesDiagnostics(string mode, int expectedExit)
    {
        bool terminated = expectedExit == AudioEncoderTestTermination.UnreleasedOwnerExitCode;
        await RunProbeAsync(workspace => ["audio-owner-cleanup", mode, workspace.RootDirectory], async (process, workspace, deadline) =>
        {
            ProcessCompletion result = await process.WaitForExitAsync(deadline);
            TestContext?.WriteLine("ProcessFixture stdout:" + Environment.NewLine + result.StandardOutput);
            TestContext?.WriteLine("ProcessFixture stderr:" + Environment.NewLine + result.StandardError);
            Assert.IsTrue(process.RootExit.IsCompletedSuccessfully);
            Assert.IsTrue(process.StandardOutput.IsCompletedSuccessfully);
            Assert.IsTrue(process.StandardError.IsCompletedSuccessfully);
            Assert.IsTrue(process.Completion.IsCompletedSuccessfully, "root・Job・両pipeを回収した結果で判定します。");
            Assert.AreEqual(expectedExit, result.ExitCode);
            string media = File.ReadAllText(workspace.GetPath("audio-owner-reached"));
            Assert.AreEqual(!terminated, File.Exists(workspace.GetPath("audio-next-initialization")));
            Assert.AreEqual(!terminated, File.Exists(workspace.GetPath("audio-finally")));
            Assert.AreEqual(!terminated, File.Exists(workspace.GetPath("audio-process-exit")));
            if (terminated)
            {
                StringAssert.Contains(result.StandardError, "audio-primary-" + mode);
                StringAssert.Contains(result.StandardError, "audio-secondary-first");
                StringAssert.Contains(result.StandardError, "audio-secondary-second");
                StringAssert.Contains(result.StandardError, "suite-cutoff=" + deadline.Export());
                StringAssert.Contains(result.StandardError, "workspace=" + media);
                StringAssert.Contains(result.StandardError, "managed cleanup observation: " + mode);
                Assert.AreEqual("owned input", File.ReadAllText(Path.Combine(media, "source-retained")));
                if (mode == "diagnostic-write-failed")
                {
                    StringAssert.Contains(result.StandardError, "audio-owner-unreleased.txt");
                    StringAssert.Contains(result.StandardError, nameof(UnauthorizedAccessException));
                }
                else
                {
                    string diagnostic = File.ReadAllText(Path.Combine(media, "audio-owner-unreleased.txt"));
                    StringAssert.Contains(diagnostic, "audio-primary-" + mode);
                    StringAssert.Contains(diagnostic, "audio-secondary-first");
                    StringAssert.Contains(diagnostic, "audio-secondary-second");
                }
            }
            else
            {
                Assert.AreEqual(string.Empty, result.StandardOutput);
                Assert.AreEqual(string.Empty, result.StandardError);
                Assert.IsFalse(Directory.Exists(media), "通常終端の媒体はfixtureのusingで回収します。");
            }
        });
    }

    /// <summary>stderrを出して待機中の子で待機期限を失効させ、回収前の生存情報と回収後の出力を元の失敗に残します。</summary>
    [TestMethod]
    public async Task TimeoutPreservesBeforeCleanupStateAndRecoveredStderr()
    {
        const string stderr = "audio-timeout-stderr";
        TimeoutException failure = await Assert.ThrowsExactlyAsync<TimeoutException>(() => RunProbeAsync(workspace =>
        {
            string command = workspace.GetPath("command.bin");
            new RunnerFixtureCommand(StandardError: stderr,
                Ready: workspace.GetPath("ready"), Release: workspace.GetPath("never-release")).Write(command);
            return ["runner-command", command];
        }, async (process, workspace, deadline) =>
        {
            string ready = workspace.GetPath("ready");
            while (!File.Exists(ready))
            {
                Assert.IsFalse(process.Completion.IsCompleted, "準備通知なしで子が終端しました。");
                Assert.IsTrue(deadline.Remaining > TimeSpan.Zero, "子の準備通知を期限内に取得できません。");
                await Task.WhenAny(process.Completion, Task.Delay(10));
            }

            // 出力を書いて停止を待つところまで到達してから、直ちに期限超過する待機を行う。
            await process.WaitForExitAsync(ProcessDeadline.FromTimeout(TimeSpan.Zero));
        }));

        string state = failure.Data["AudioTerminationBeforeCleanup"] as string
            ?? throw new AssertFailedException("強制回収前の状態が記録されていません。");
        StringAssert.Contains(state, "root=pending");
        StringAssert.Contains(state, "stdout=pending");
        StringAssert.Contains(state, "stderr=pending");
        StringAssert.Contains(state, "completion=pending");
        StringAssert.Matches(state, new Regex(@"; job-active=[1-9]\d*$"));
        Assert.AreEqual(stderr, failure.Data["AudioTerminationStderr"] as string);
        Assert.IsNull(failure.Data["AudioTerminationProbeCleanup"]);
    }

    private async Task RunProbeAsync(Func<TestWorkspace, string[]> prepare,
        Func<OwnedProcess, TestWorkspace, ProcessDeadline, Task> observeAsync)
    {
        var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var deadline = ProcessDeadline.FromTimeout(TimeSpan.FromSeconds(30));
        var cleanup = new Lazy<ProcessDeadline>(() => deadline.AddGrace(TimeSpan.FromSeconds(10)).LimitRemaining(TimeSpan.FromSeconds(10)));
        OwnedProcess? process = null;
        ExceptionDispatchInfo? primary = null;
        var cleanupFailures = new List<Exception>();
        try
        {
            // 意図した子の終了はクラッシュではない。予期しない故障でも、親MTP用のダンプ設定は子へ継承しない。
            process = OwnedProcess.Start(new ProcessStartRequest(
                Path.Combine(AppContext.BaseDirectory, "ProcessFixture", "ProcessFixture.exe"),
                prepare(workspace), workspace.RootDirectory,
                new Dictionary<string, string?>
                {
                    [ProcessDeadline.SuiteDeadlineEnvironmentVariable] = deadline.Export(),
                    ["DOTNET_DbgEnableMiniDump"] = null,
                    ["COMPlus_DbgEnableMiniDump"] = null
                }), () => cleanup.Value);
            await observeAsync(process, workspace, deadline);
        }
        catch (Exception failure)
        {
            primary = ExceptionDispatchInfo.Capture(failure);
            if (failure is TimeoutException && process is not null)
            {
                static string Status(Task task) => task.IsCompleted ? task.Status.ToString() : "pending";

                string state = $"PID={process.ProcessId}; root={Status(process.RootExit)}; stdout={Status(process.StandardOutput)}; "
                    + $"stderr={Status(process.StandardError)}; completion={Status(process.Completion)}";
                try
                {
                    state += "; job-active=" + (process.GetActiveJobProcessCount()?.ToString(CultureInfo.InvariantCulture) ?? "none");
                }
                catch (Exception diagnosticFailure)
                {
                    state += "; job-active=unavailable: " + diagnosticFailure;
                }
                failure.Data["AudioTerminationBeforeCleanup"] = state;
                TestContext?.WriteLine("ProcessFixture timeout before cleanup: " + state);
            }
            if (failure is OwnedProcessStartException { CleanupFailure: not null }) { workspace.PreserveArtifacts(); }
        }
        finally
        {
            if (process is not null)
            {
                try
                {
                    await process.StopAsync(null, cleanup.Value);
                }
                catch (Exception failure) { workspace.PreserveArtifacts(); cleanupFailures.Add(failure); }
                try { await process.DisposeAsync(); }
                catch (Exception failure) { workspace.PreserveArtifacts(); cleanupFailures.Add(failure); }
                if (process.CleanupFailure is { } cleanupFailure && !cleanupFailures.Contains(cleanupFailure))
                {
                    workspace.PreserveArtifacts();
                    cleanupFailures.Add(cleanupFailure);
                }
                if (primary?.SourceException is TimeoutException timeout)
                {
                    string stderr = process.StandardError.IsCompletedSuccessfully
                        ? await process.StandardError
                        : $"取得不可 ({process.StandardError.Status})";
                    timeout.Data["AudioTerminationStderr"] = stderr;
                    TestContext?.WriteLine("ProcessFixture stderr after cleanup:" + Environment.NewLine + stderr);
                }
            }
            try { workspace.Dispose(); }
            catch (Exception failure) { cleanupFailures.Add(failure); }
        }
        if (primary is not null)
        {
            if (cleanupFailures.Count > 0) { primary.SourceException.Data["AudioTerminationProbeCleanup"] = new AggregateException(cleanupFailures); }
            primary.Throw();
        }
        if (cleanupFailures.Count > 0) { throw new AggregateException(cleanupFailures); }
    }
}
