using System.IO;
using BeMusicSeeker.Runtime;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Processes;
using BeMusicSeeker.TestSupport.Scenarios;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.Scenarios.Tests.SettingsScenarios;

/// <summary>設定の節確定・取消・即時保存を、独立した二つの実App profileで確認します。</summary>
[TestClass]
public sealed class SettingsScenarioTests
{
    /// <summary>保証: SC10A。root候補取消と同Taskの差分確定、フォントの即時反映と閉鎖時保存、環境候補の取消、全終了後の一回の明示起動へ接続します。</summary>
    /// <remarks>保存失敗・競合・再表示中の同owner保持の条件表は既存Settings Componentへ分担します。</remarks>
    [TestMethod(DisplayName = "[SC-10A] BMS節確定と即時保存を取消・通常終了・次回起動へ接続する")]
    [TestCategory("Full")]
    public async Task StandaloneRoots_SectionCommitAndImmediateSettingPersistAcrossNewProcess()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        try
        {
            await using var fixture = new SettingsScenarioFixture(workspace, lr2: false);
            var deadline = ProcessDeadline.FromTimeout(TimeSpan.FromMinutes(3));
            await RunAsync(workspace, fixture, deadline, async app =>
            {
                AssertStartup(await app.WaitForStartupAsync(deadline));
                ScenarioSettingsSectionCompleted canceled = await app.SettingsSectionAsync(ScenarioSettingsSectionAction.AddRootsCancel, fixture.Root1, "", deadline);
                CollectionAssert.AreEquivalent(new[] { fixture.Root0, fixture.Root1 }, canceled.Settings.CandidateRoots.ToArray());
                CollectionAssert.AreEquivalent(new[] { fixture.Root0 }, canceled.Settings.Roots.ToArray());
                SettingsScenarioOracle.Roots(fixture, [fixture.Root0]);
                SettingsScenarioOracle.Library(fixture.SongDb, canceled.Library, fixture.A);
                ScenarioSettingsSectionCompleted committed = await app.SettingsSectionAsync(ScenarioSettingsSectionAction.AddRootsCommit, fixture.Root1, "", deadline);
                CollectionAssert.AreEquivalent(new[] { fixture.Root0, fixture.Root1 }, committed.Settings.Roots.ToArray());
                SettingsScenarioOracle.Roots(fixture, [fixture.Root0, fixture.Root1]);
                SettingsScenarioOracle.Library(fixture.SongDb, committed.Library, fixture.A, fixture.B);
                ScenarioPlaylistCompleted edited = await app.EditSettingsAsync(SettingsScenarioFixture.Font, fixture.Candidate, deadline);
                Assert.IsNotNull(edited.SettingsEdit);
                Assert.AreEqual(fixture.Candidate, edited.SettingsEdit.CandidateBeforeClose);
                Assert.AreEqual("", edited.SettingsEdit.CandidateAfterClose);
                Assert.AreEqual(SettingsScenarioFixture.Font, edited.SettingsEdit.ProviderFont);
                Assert.AreEqual(SettingsScenarioFixture.Font, edited.Snapshot.MainFontSize);
                Assert.AreEqual(SettingsScenarioFixture.Font, edited.Snapshot.SummaryFontSize);
                SettingsScenarioOracle.Font(fixture);
                await app.CloseAsync(deadline);
            });
            await RunAsync(workspace, fixture, deadline, async app =>
            {
                AssertStartup(await app.WaitForStartupAsync(deadline));
                ScenarioSettingsSectionCompleted restored = await app.SettingsSectionAsync(ScenarioSettingsSectionAction.Inspect, "", "", deadline);
                Assert.AreEqual(SettingsScenarioFixture.Font, restored.Settings.FontSize);
                CollectionAssert.AreEquivalent(new[] { fixture.Root0, fixture.Root1 }, restored.Settings.Roots.ToArray());
                SettingsScenarioOracle.Roots(fixture, [fixture.Root0, fixture.Root1]);
                SettingsScenarioOracle.Font(fixture);
                SettingsScenarioOracle.Library(fixture.SongDb, restored.Library, fixture.A, fixture.B);
                await app.CloseAsync(deadline);
            });
        }
        catch { workspace.PreserveArtifacts(); throw; }
    }

    /// <summary>保証: SC10B。出力候補取消と実出力・外部folder同期、LR2詳細候補取消と承認後の同Job後継ready・全所有回収を確認します。</summary>
    /// <remarks>テスト起動は一回、製品後継とpeer再束縛は一回です。保存と出力の条件網羅は既存Componentへ分担します。</remarks>
    [TestMethod(DisplayName = "[SC-10B] LR2出力節と詳細環境確定を一回の製品再起動へ接続する")]
    [TestCategory("Full")]
    public async Task Lr2OutputAndDetails_CommitReachesSingleOwnedSuccessor()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        try
        {
            await using var fixture = new SettingsScenarioFixture(workspace, lr2: true);
            var deadline = ProcessDeadline.FromTimeout(TimeSpan.FromMinutes(3));
            await RunAsync(workspace, fixture, deadline, async app =>
            {
                AssertStartup(await app.WaitForStartupAsync(deadline));
                int initialPid = app.ProcessId;
                ScenarioPlaylistCompleted created = await app.CreatePlaylistAsync(SettingsScenarioFixture.PlaylistName, "S", deadline);
                int tableId = created.Snapshot.Tables.Single(table => table.Name == SettingsScenarioFixture.PlaylistName).Id;
                await app.AddPlaylistRowsAsync(tableId, [fixture.A.Md5], null, deadline);
                ScenarioSettingsSectionCompleted canceled = await app.SettingsSectionAsync(ScenarioSettingsSectionAction.OutputCancel, fixture.Output1, "", deadline);
                Assert.AreEqual(fixture.Output1, canceled.Settings.CandidateOutput);
                Assert.AreEqual(fixture.Output0, canceled.Settings.Output);
                Assert.AreEqual(fixture.Output0, canceled.Settings.SavedOutput);
                SettingsScenarioOracle.Output(fixture, fixture.Output0);
                ScenarioSettingsSectionCompleted committed = await app.SettingsSectionAsync(ScenarioSettingsSectionAction.OutputCommit, fixture.Output1, "", deadline);
                Assert.AreEqual(fixture.Output1, committed.Settings.Output);
                Assert.AreEqual(fixture.Output1, committed.Settings.SavedOutput);
                SettingsScenarioOracle.Output(fixture, fixture.Output1);
                ScenarioSettingsSectionCompleted details = await app.SettingsSectionAsync(ScenarioSettingsSectionAction.DetailsCancel, fixture.NextSongDb, fixture.NextConfig, deadline);
                Assert.AreEqual(fixture.NextSongDb, details.Settings.CandidateSongDb);
                Assert.AreEqual(fixture.NextConfig, details.Settings.CandidateConfig);
                Assert.AreEqual(fixture.SongDb, details.Settings.SongDb);
                Assert.AreEqual(fixture.Config, details.Settings.Config);
                Assert.AreEqual(fixture.SongDb, details.Settings.SavedSongDb);
                Assert.AreEqual(fixture.Config, details.Settings.SavedConfig);
                SettingsScenarioOracle.Library(fixture.SongDb, details.Library, fixture.A);
                await app.RestartEnvironmentAsync(fixture.NextSongDb, fixture.NextConfig, deadline);
                Assert.AreEqual(0, await app.RootExit);
                Assert.AreNotEqual(initialPid, app.ProcessId);
                Assert.IsNotNull(app.SuccessorStartTime);
                AssertStartup(await app.WaitForStartupAsync(deadline));
                ScenarioSettingsSectionCompleted restored = await app.SettingsSectionAsync(ScenarioSettingsSectionAction.Inspect, "", "", deadline);
                Assert.AreEqual(fixture.NextSongDb, restored.Settings.SongDb);
                Assert.AreEqual(fixture.NextConfig, restored.Settings.Config);
                Assert.AreEqual(fixture.NextSongDb, SettingsScenarioOracle.Setting(fixture, "LR2SongDBPath"));
                Assert.AreEqual(fixture.NextConfig, SettingsScenarioOracle.Setting(fixture, "LR2ConfigXmlPath"));
                SettingsScenarioOracle.Library(fixture.NextSongDb, restored.Library, fixture.A, fixture.B);
                await app.CloseAsync(deadline);
            });
        }
        catch { workspace.PreserveArtifacts(); throw; }
    }

    /// <summary>保証: 一時フォルダの設定。起動前に宣言した一時フォルダの直下へ、実Appが管理セッションを作って実行中は保持し、通常終了後に回収します。</summary>
    /// <remarks>退避の警告の表示と条件の網羅は既存のComponentへ分担します。この場面は退避を含めません。</remarks>
    [TestMethod(DisplayName = "[SC-10C] 指定した一時フォルダへ管理セッションを作り通常終了で回収する")]
    [TestCategory("Full")]
    public async Task ConfiguredTempFolder_HostsManagedSessionWhileRunningAndIsReclaimedOnExit()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        try
        {
            string tempFolder = Directory.CreateDirectory(workspace.GetPath("configured-temp")).FullName;
            string managedRoot = Path.Combine(tempFolder, "BeMusicSeeker");
            await using var fixture = new SettingsScenarioFixture(workspace, lr2: false, tempFolder);
            var deadline = ProcessDeadline.FromTimeout(TimeSpan.FromMinutes(3));
            await RunAsync(workspace, fixture, deadline, async app =>
            {
                AssertStartup(await app.WaitForStartupAsync(deadline));
                string[] sessions = await WaitForSessionsAsync(managedRoot, deadline);
                Assert.AreEqual(1, sessions.Length, "指定した一時フォルダ直下の管理ルートに、実行中のセッションが一つあります。");
                string marker = Path.Combine(sessions[0], ".bemusicseeker-temp-session");
                Assert.IsTrue(File.Exists(marker), "セッションの作成印があります。");
                Assert.ThrowsExactly<IOException>(() =>
                {
                    using var _ = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.None);
                }, "実行中のAppが作成印を排他的に保持しています。");
                await app.CloseAsync(deadline);
            });
            Assert.AreEqual(0, Directory.Exists(managedRoot) ? Directory.GetDirectories(managedRoot, "session-*").Length : 0,
                "通常終了後に現在のセッションを回収します。");
        }
        catch { workspace.PreserveArtifacts(); throw; }
    }

    /// <summary>保証: 自動整理OFFでは、展開した保留が通常終了と再起動の後も同じ場所から復元されます。ONへ戻した次回起動では、整理の後に復元するため、消えた入力を一覧へ残しません。</summary>
    [TestMethod(DisplayName = "[SC-10D] 自動整理OFFの保留は再起動後も残りONへ戻すと次回起動で消える")]
    [TestCategory("Full")]
    public async Task AutoCleanDisabled_ManagedPendingSurvivesRestart()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        try
        {
            string tempFolder = Directory.CreateDirectory(workspace.GetPath("configured-temp")).FullName;
            string managedRoot = Path.Combine(tempFolder, "BeMusicSeeker");
            await using var fixture = new SettingsScenarioFixture(workspace, lr2: false, tempFolder, autoCleanTemp: false);
            string archive = SettingsScenarioFixture.WriteArchive(workspace.GetPath("pending.zip"));
            var deadline = ProcessDeadline.FromTimeout(TimeSpan.FromMinutes(3));
            string chart = "";
            await RunAsync(workspace, fixture, deadline, async app =>
            {
                AssertStartup(await app.WaitForStartupAsync(deadline));
                await app.DropAsync([archive], deadline);
                chart = (await app.NavigatePackagesAsync(true, deadline)).Rows.Single().Chart.Path;
                await app.CloseAsync(deadline);
            });
            Assert.IsTrue(chart.StartsWith(managedRoot, StringComparison.OrdinalIgnoreCase), chart);
            Assert.IsTrue(File.Exists(chart), "通常終了後も展開した保留を残します。");

            await RunAsync(workspace, fixture, deadline, async app =>
            {
                AssertStartup(await app.WaitForStartupAsync(deadline));
                Assert.AreEqual(chart, (await app.NavigatePackagesAsync(true, deadline)).Rows.Single().Chart.Path);
                await app.CloseAsync(deadline);
            });
            Assert.IsTrue(File.Exists(chart));
            Assert.AreEqual(1, Directory.GetDirectories(managedRoot, "session-*").Length, "ファイルのないセッションは溜めません。");

            fixture.SetAutoCleanTemp(true);
            await RunAsync(workspace, fixture, deadline, async app =>
            {
                AssertStartup(await app.WaitForStartupAsync(deadline));
                Assert.AreEqual(0, (await app.NavigatePackagesAsync(true, deadline)).Rows.Count());
                await app.CloseAsync(deadline);
            });
            Assert.AreEqual(0, Directory.GetDirectories(managedRoot, "session-*").Length);
        }
        catch { workspace.PreserveArtifacts(); throw; }
    }

    private static async Task<string[]> WaitForSessionsAsync(string managedRoot, ProcessDeadline deadline)
    {
        // 管理ルートの確定は起動の背景Taskが行うため、起動の完了通知との前後を共有の期限まで待って吸収します。
        static string[] Sessions(string root) => Directory.Exists(root) ? Directory.GetDirectories(root, "session-*") : [];
        while (true)
        {
            string[] sessions = Sessions(managedRoot);
            if ((sessions.Length > 0 && File.Exists(Path.Combine(sessions[0], ".bemusicseeker-temp-session"))) || deadline.Remaining == TimeSpan.Zero)
            {
                return sessions;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(100, deadline.Remaining.TotalMilliseconds)));
        }
    }

    private static async Task RunAsync(TestWorkspace workspace, SettingsScenarioFixture fixture, ProcessDeadline deadline, Func<ApplicationScenarioDriver, Task> body)
    {
        ApplicationScenarioDriver app = await ApplicationScenarioDriver.StartAsync(
            ScenarioApplicationPaths.ExecutablePath, fixture.Profile,
            workspace.GetPath("session.json"), workspace.CaseId, fixture.UpdateUrl, deadline);
        Exception? primary = null;
        try { await body(app); }
        catch (Exception failure) { primary = failure; throw; }
        finally
        {
            try { await app.DisposeAsync(); }
            catch (Exception cleanup) when (primary is not null) { primary.Data["ScenarioCleanupFailure"] = cleanup; }
        }
    }

    private static void AssertStartup(ScenarioInitializationResult result)
    {
        Assert.AreEqual(StartupInitializationOutcome.Succeeded, result.Outcome);
        Assert.IsTrue(result.CompletionPublished);
        Assert.IsTrue(result.IsInitializationCompleted);
        Assert.IsTrue(result.OperationToken > 0);
        Assert.IsNull(result.Failure, result.Failure?.StackTrace);
    }
}
