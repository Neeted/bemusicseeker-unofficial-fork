using System.Configuration;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using System.Xml.Linq;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using BeMusicSeeker.Views.Dialogs;
using Newtonsoft.Json.Linq;
using Ribbit.Media.Audio;
using static BeMusicSeeker.Tests.SettingsDialogHarness;

namespace BeMusicSeeker.Tests;

/// <summary>項目・record・BMSの確定値と局所候補を実媒体で検証します。</summary>
/// <remarks>実 XML／LR2 config の失敗と境界差替えを併用し、保存済み値と draft の分離を確認します。実 Window は presentation、実 mode 保存と終了の構成接続は Admission／Shell が分担します。取消・Reset・適用が共有 theme／culture を変更するケースは非並列です。</remarks>
[TestClass]
[TestCategory("Windows.Settings")]
[DoNotParallelize]
public sealed class SettingsDialogBehaviorTests
{
    private TestWorkspace? ownedWorkspace;

    /// <summary>初期化済みのケース専有媒体だけを返し、constructorでは領域を作りません。</summary>
    private TestWorkspace CaseWorkspace => ownedWorkspace
        ?? throw new InvalidOperationException("ケースの可変媒体はTestInitialize後に利用します。");

    /// <summary>ケースのconstructorと既存field準備が成功した後に可変媒体を所有します。</summary>
    [TestInitialize]
    public void InitializeWorkspace() => ownedWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

    /// <summary>ケース固有の処理と既存finallyが終わった後に、開始済みの所有媒体だけを回収します。</summary>
    [TestCleanup]
    public void CleanupWorkspace() => ownedWorkspace?.Dispose();

    /// <summary>未設定・不正な確定LR2パスでもモードだけを保存し、有効な詳細候補を便乗させません。実保存失敗後も次の明示入力を受け付け、別wrapperの確定値と未知キーを保ちます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [DoNotParallelize]
    public void OperationModeWithoutActiveProfile_PreservesRawPathsAndAllowsExplicitSaveAfterFailure(bool malformedConfig)
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "mode-without-profile");
            Settings values = OpenPersistedSettings(directory.Path);
            string path = Path.Combine(directory.Path, "user.config");
            values.LR2RootPath = malformedConfig ? Path.Combine(directory.Path, "missing-root") : string.Empty;
            values.LR2SongDBPath = malformedConfig ? Path.Combine(directory.Path, "missing-song.db") : string.Empty;
            values.LR2ConfigXmlPath = malformedConfig ? Path.Combine(directory.Path, "malformed.xml") : string.Empty;
            if (malformedConfig) { File.WriteAllText(values.LR2ConfigXmlPath, "<config>"); }
            values.Save();
            var document = XDocument.Load(path);
            document.Descendants("setting").First().Parent!.Add(new XElement("setting",
                new XAttribute("name", "FutureModeKey"), new XAttribute("serializeAs", "String"), new XElement("value", "retain")));
            document.Save(path);
            var confirmed = EnvironmentSettingsChange.Capture(values);
            var failures = new List<Exception>();
            var dialogs = new RecordingDialogService
            {
                ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK)
            };
            using var harness = SettingsDialogHarness.Create(values, reportApplyFailure: failures.Add, dialogs: dialogs);
            (string SongDbPath, string ConfigPath, string BmsRoot) draft = CreateValidLr2Layout(Path.Combine(directory.Path, "draft"));
            await harness.Dialog.SelectLr2DetailPathAsync(nameof(SettingsDialogViewModel.LR2SongDBPath), draft.SongDbPath);
            await harness.Dialog.SelectLr2DetailPathAsync(nameof(SettingsDialogViewModel.LR2ConfigXmlPath), draft.ConfigPath);
            harness.Dialog.EnableBeatorajaBmtOutput = true;
            Settings other = TestSettingsFactory.OpenSettings(path);
            other.Commit((nameof(Settings.PlayerMixerThreadCount), 3));
            byte[] before = File.ReadAllBytes(path);
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            { await harness.Dialog.SelectOperationModeAsync(true); }
            Assert.AreEqual(1, failures.Count);
            Assert.IsInstanceOfType<PortableSettingsException>(failures[0]);
            Assert.AreEqual(confirmed, EnvironmentSettingsChange.Capture(values));
            Assert.IsTrue(harness.Dialog.OperationModeLR2DB, "実保存失敗は今回選択を画面に残します。");
            CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
            TestUiDispatcherHost.ProcessQueuedPresentation();
            Assert.AreEqual(confirmed, EnvironmentSettingsChange.Capture(TestSettingsFactory.OpenSettings(path)), "保存先解放だけでは再実行しません。");
            await harness.Dialog.SelectOperationModeAsync(true);
            Settings saved = TestSettingsFactory.OpenSettings(path);
            Assert.AreEqual(confirmed with { OperationModeLR2DB = true }, EnvironmentSettingsChange.Capture(saved));
            Assert.AreEqual(3, saved.PlayerMixerThreadCount);
            Assert.IsFalse(saved.EnableBeatorajaBmtOutput);
            Assert.IsTrue(harness.Dialog.EnableBeatorajaBmtOutput, "無関係なBMT候補は保持します。");
            Assert.AreEqual("retain", XDocument.Load(path).Descendants("setting").Single(element => (string?)element.Attribute("name") == "FutureModeKey").Element("value")!.Value);
            Assert.AreEqual(1, dialogs.ConfirmationCount, "最初の詳細候補破棄だけを確認し、非稼働時に再起動確認は要求しません。");
            Assert.AreEqual(0, dialogs.MessageCount);
            Assert.AreEqual(0, harness.State.InitializeCount);
            Assert.AreEqual(0, harness.State.FileDiffReloadCount);
            Assert.AreEqual(0, harness.State.ScoreReloadCount);
            Assert.IsTrue(harness.Dialog.IsInitialEnvironment);
            Assert.IsTrue(harness.Dialog.IsEnvironmentSelectionEnabled);
            Assert.AreEqual(1, failures.Count);
            if (malformedConfig) { Assert.AreEqual("<config>", File.ReadAllText(confirmed.LR2ConfigXmlPath)); }
        }, nameof(OperationModeWithoutActiveProfile_PreservesRawPathsAndAllowsExplicitSaveAfterFailure));
    }

    /// <summary>最初の待機前から実処理・後片付け・失敗通知まで単一受付を保ち、競合delegateを開始・予約せず、独立同期保存と失敗後の明示再操作を許可します。Window接続はcompiled系列が分担します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public void SettingsOperation_RejectsCompetingRequestsUntilCleanupAndFailureNotificationTerminate()
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "settings-operation-admission");
            Settings values = OpenPersistedSettings(directory.Path);
            using var harness = SettingsDialogHarness.Create(values);
            SettingsDialogViewModel dialog = harness.Dialog;
            var work = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cleanupEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var notice = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var noticeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var expected = new IOException("operation failure");
            int started = 0;
            int competing = 0;
            int notifications = 0;
            Task operation = dialog.RunSettingsOperationAsync(async () =>
            {
                started++;
                Assert.IsFalse(dialog.IsSettingsOperationAvailable, "最初の非同期待機より先に受付を閉じます。");
                try { await work.Task; throw expected; }
                finally { cleanupEntered.TrySetResult(); await cleanup.Task; }
            }, async failure =>
            {
                Assert.AreSame(expected, failure);
                notifications++;
                noticeEntered.TrySetResult();
                await notice.Task;
            });
            Task terminal = dialog.SettingsOperationCompletionTask;
            async Task AssertRejected()
            {
                await dialog.RunSettingsOperationAsync(() => { competing++; return Task.CompletedTask; });
                Assert.IsFalse(dialog.IsSettingsOperationAvailable);
                Assert.IsFalse(dialog.IsEditCompletionEnabled);
                Assert.AreSame(terminal, dialog.SettingsOperationCompletionTask);
                Assert.IsFalse(terminal.IsCompleted);
                Assert.AreEqual(0, competing);
            }
            Exception? primaryFailure = null;
            try
            {
                await AssertRejected();
                float quality = values.EncoderQuality == 0.5f ? 0.6f : 0.5f;
                dialog.EncoderQuality = quality;
                Assert.AreEqual(quality, values.EncoderQuality);
                Assert.IsTrue(await values.Deferred.FlushAsync());
                Assert.AreEqual(quality, TestSettingsFactory.OpenSettings(Path.Combine(directory.Path, "user.config")).EncoderQuality);
                work.TrySetResult();
                await cleanupEntered.Task;
                await AssertRejected();
                cleanup.TrySetResult();
                await noticeEntered.Task;
                await AssertRejected();
            }
            catch (Exception failure) { primaryFailure = failure; throw; }
            finally
            {
                work.TrySetResult(); cleanup.TrySetResult(); notice.TrySetResult();
                // 本体の失敗時も両Taskの終端を待ち、意図した操作失敗で元の表明失敗を置き換えません。
                try { await Task.WhenAll(operation, terminal); }
                catch when (primaryFailure != null) { }
                catch (IOException failure) when (ReferenceEquals(expected, failure)) { }
            }
            IOException actual = await Assert.ThrowsExactlyAsync<IOException>(() => operation);
            Assert.AreSame(expected, actual);
            await terminal;
            Assert.IsTrue(dialog.IsSettingsOperationAvailable);
            await dialog.RunSettingsOperationAsync(() => { competing++; return Task.CompletedTask; });
            Assert.AreEqual(1, competing, "拒否した要求は予約せず、新しい明示要求だけ一回受け付けます。");
            Assert.AreEqual(1, started);
            Assert.AreEqual(1, notifications);
        }, nameof(SettingsOperation_RejectsCompetingRequestsUntilCleanupAndFailureNotificationTerminate));
    }

    /// <summary>root確定は保存済みBMTとscore使用方針で両取得先を反映し、別BMT・score候補を採用せず破棄します。OFFのroot変更はscoreを再読込みせず、ONのroot/player変更は各一回です。物理出力・所有権は実媒体系列が分担します。</summary>
    [TestMethod]
    [DataRow(true, false, true, false, false)]
    [DataRow(false, true, true, true, false)]
    [DataRow(false, false, true, false, true)]
    [DataRow(true, false, false, true, true)]
    [DoNotParallelize]
    public void BeatorajaRootConfirmation_PassesSavedBmtPolicyWithoutDraftOptions(bool enabled, bool keepFiles, bool registerUrls, bool oldUseScore, bool draftUseScore)
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "beatoraja-saved-policy");
            string oldRoot = Path.Combine(directory.Path, "old");
            string newRoot = Path.Combine(directory.Path, "new");
            foreach (string root in new[] { oldRoot, newRoot })
            {
                Directory.CreateDirectory(root);
                File.WriteAllText(Path.Combine(root, "beatoraja.jar"), string.Empty);
                string player = root == oldRoot ? "old-player" : "new-player";
                File.WriteAllText(Path.Combine(root, BeatorajaConfigService.ConfigFileName), System.Text.Json.JsonSerializer.Serialize(
                    new { tablepath = "tables", playerpath = "player", playername = player }));
                string playerPath = Directory.CreateDirectory(Path.Combine(root, "player", player)).FullName;
                File.WriteAllBytes(Path.Combine(playerPath, "score.db"), []);
            }
            Settings values = OpenPersistedSettings(directory.Path);
            values.BeatorajaRootPath = oldRoot;
            values.ScoreSource = oldUseScore ? ActiveScoreSource.Beatoraja : ActiveScoreSource.Lr2;
            values.BeatorajaPlayerId = "old-player";
            values.BeatorajaScoreDbPath = Path.Combine(oldRoot, "player", "old-player", "score.db");
            values.BeatorajaBmtTablePath = Path.Combine(oldRoot, "tables");
            values.EnableBeatorajaBmtOutput = enabled;
            values.KeepBeatorajaBmtFilesWhenOutputDisabled = keepFiles;
            values.RegisterBeatorajaBmtUrls = registerUrls;
            values.BeatorajaBmtHashOutputMode = "Original";
            values.Save();
            using var harness = SettingsDialogHarness.Create(values, activeLibraryProfile: true,
                reportApplyFailure: failure => Assert.Fail(failure.ToString()),
                dialogs: new RecordingDialogService { ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK) });
            int saves = 0;
            System.Configuration.SettingsSavingEventHandler saving = (_, _) => saves++;
            values.SettingsSaving += saving;
            try
            {
                harness.Dialog.BeatorajaRootPath = oldRoot.ToUpperInvariant();
                await harness.Dialog.CommitScoreSettingsAsync();
                Assert.AreEqual(oldRoot, harness.Dialog.BeatorajaRootPath);
                Assert.AreEqual(values.BeatorajaScoreDbPath, harness.Dialog.BeatorajaScoreDbPath);
                Assert.IsFalse(harness.Dialog.HasScoreSelectionChanges);
                Assert.AreEqual(0, saves);
                Assert.AreEqual(0, harness.State.ScoreReloadCount);
                Assert.AreEqual(0, harness.Workspace.BmtRequests.Count);
            }
            finally { values.SettingsSaving -= saving; }
            harness.Dialog.EnableBeatorajaBmtOutput = !enabled;
            harness.Dialog.KeepBeatorajaBmtFilesWhenOutputDisabled = !keepFiles;
            harness.Dialog.RegisterBeatorajaBmtUrls = !registerUrls;
            harness.Dialog.BeatorajaBmtHashOutputMode = "PreferSha256Only";
            harness.Dialog.ScoreSource = draftUseScore ? ActiveScoreSource.Beatoraja : ActiveScoreSource.Lr2;
            harness.Dialog.BeatorajaRootPath = newRoot;
            await harness.Dialog.CommitBeatorajaRootSettingsAsync();
            Assert.AreEqual(1, harness.Workspace.BmtRequests.Count);
            (BeatorajaBmtOptionsSnapshot Previous, BeatorajaBmtOptionsSnapshot Target) request = harness.Workspace.BmtRequests.Single();
            Assert.AreEqual(Path.Combine(oldRoot, "tables"), request.Previous.BeatorajaBmtTablePath);
            Assert.AreEqual(newRoot, request.Target.BeatorajaRootPath);
            Assert.AreEqual(Path.Combine(newRoot, "tables"), request.Target.BeatorajaBmtTablePath);
            Assert.AreEqual(enabled, request.Target.EnableBeatorajaBmtOutput);
            Assert.AreEqual(keepFiles, request.Target.KeepBeatorajaBmtFilesWhenOutputDisabled);
            Assert.AreEqual(registerUrls, request.Target.RegisterBeatorajaBmtUrls);
            Assert.AreEqual("Original", request.Target.BeatorajaBmtHashOutputMode);
            Settings saved = TestSettingsFactory.OpenSettings(Path.Combine(directory.Path, "user.config"));
            Assert.AreEqual(newRoot, saved.BeatorajaRootPath);
            Assert.AreEqual(enabled, saved.EnableBeatorajaBmtOutput);
            Assert.AreEqual(keepFiles, saved.KeepBeatorajaBmtFilesWhenOutputDisabled);
            Assert.AreEqual(registerUrls, saved.RegisterBeatorajaBmtUrls);
            Assert.AreEqual("new-player", saved.BeatorajaPlayerId);
            Assert.AreEqual(oldUseScore ? ActiveScoreSource.Beatoraja : ActiveScoreSource.Lr2, saved.ScoreSource);
            Assert.AreEqual(oldUseScore ? ActiveScoreSource.Beatoraja : ActiveScoreSource.Lr2, harness.Dialog.ScoreSource);
            Assert.IsFalse(harness.Dialog.CanCancelBmtSettings);
            Assert.AreEqual(0, harness.State.InitializeCount);
            Assert.AreEqual(oldUseScore ? 1 : 0, harness.State.ScoreReloadCount);
            if (oldUseScore)
            {
                string alternate = Directory.CreateDirectory(Path.Combine(newRoot, "player", "alternate")).FullName;
                File.WriteAllBytes(Path.Combine(alternate, "score.db"), []);
                harness.Dialog.BeatorajaPlayerId = "alternate";
                await harness.Dialog.CommitScoreSettingsAsync();
                Assert.AreEqual(2, harness.State.ScoreReloadCount, "ONの同root内player変更も追加のscore-only一回だけです。");
                Assert.AreEqual(1, harness.Workspace.BmtRequests.Count);
                Assert.AreEqual(0, harness.State.InitializeCount);
            }
        }, nameof(BeatorajaRootConfirmation_PassesSavedBmtPolicyWithoutDraftOptions));
    }

    /// <summary>score確定は確定rootのDBだけを保存し、別root・BMT候補を保持します。過去BMT失敗があってもscore失敗後の別入力を保存・読込みでき、BMT要求を再開しません。BMT確定は不正なscore候補に依存しません。</summary>
    [TestMethod]
    [DoNotParallelize]
    public void ScoreConfirmation_KeepsRootAndBmtCandidatesAndNeverRestartsBmt()
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "score-independent");
            Settings values = OpenPersistedSettings(directory.Path);
            string root = CreateBeatorajaRoot(directory.Path, "saved");
            string otherRoot = CreateBeatorajaRoot(directory.Path, "draft");
            values.BeatorajaRootPath = root;
            values.BeatorajaPlayerId = "player";
            values.BeatorajaScoreDbPath = Path.Combine(root, "player", "player", "score.db");
            values.BeatorajaBmtTablePath = Path.Combine(root, "table");
            values.Save();
            var failures = new List<Exception>();
            var dialogs = new RecordingDialogService();
            using var harness = SettingsDialogHarness.Create(values, activeLibraryProfile: true, reportApplyFailure: failures.Add, dialogs: dialogs);
            harness.Dialog.BeatorajaRootPath = otherRoot;
            harness.Dialog.EnableBeatorajaBmtOutput = true;
            harness.Workspace.ThrowOnBmt = true;
            await harness.Dialog.CommitBmtSettingsAsync();
            Assert.AreEqual(1, harness.Workspace.BmtRequests.Count);
            harness.Dialog.KeepBeatorajaBmtFilesWhenOutputDisabled = !values.KeepBeatorajaBmtFilesWhenOutputDisabled;
            harness.Dialog.ScoreSource = ActiveScoreSource.Beatoraja;
            harness.State.ThrowOnScoreReload = true;
            await harness.Dialog.CommitScoreSettingsAsync();
            Assert.IsTrue(harness.Dialog.IsScoreSelectionEnabled);
            Assert.AreEqual(root, values.BeatorajaRootPath);
            Assert.AreEqual(Path.Combine(root, "player", "player", "score.db"), values.BeatorajaScoreDbPath);
            Assert.AreEqual(otherRoot, harness.Dialog.BeatorajaRootPath);
            Assert.IsTrue(values.EnableBeatorajaBmtOutput);
            Assert.IsTrue(harness.Dialog.EnableBeatorajaBmtOutput);
            Assert.AreEqual(1, harness.Workspace.BmtRequests.Count);
            Assert.AreEqual(0, dialogs.ConfirmationCount);
            harness.State.ThrowOnScoreReload = false;
            harness.Dialog.BeatorajaPlayerId = "missing-score";
            Assert.IsFalse(harness.Dialog.IsScoreSelectionValid);
            string settingsPath = Path.Combine(directory.Path, "user.config");
            byte[] beforeInvalidPlayer = File.ReadAllBytes(settingsPath);
            await harness.Dialog.CommitScoreSettingsAsync();
            CollectionAssert.AreEqual(beforeInvalidPlayer, File.ReadAllBytes(settingsPath));
            Assert.AreEqual(1, harness.State.ScoreReloadCount);
            Assert.AreEqual(ActiveScoreSource.Beatoraja, values.ScoreSource);

            harness.Dialog.ScoreSource = ActiveScoreSource.Lr2;
            await harness.Dialog.CommitScoreSettingsAsync();
            Settings fresh = TestSettingsFactory.OpenSettings(Path.Combine(directory.Path, "user.config"));
            Assert.AreEqual(ActiveScoreSource.Lr2, fresh.ScoreSource);
            Assert.AreEqual("player", fresh.BeatorajaPlayerId);
            Assert.AreEqual(Path.Combine(root, "player", "player", "score.db"), fresh.BeatorajaScoreDbPath);
            Assert.AreEqual("missing-score", harness.Dialog.BeatorajaPlayerId);
            Assert.AreEqual(root, fresh.BeatorajaRootPath);
            Assert.IsTrue(harness.Dialog.CanCancelBmtSettings);
            Assert.AreEqual(2, harness.State.ScoreReloadCount);
            byte[] savedScoreSettings = File.ReadAllBytes(Path.Combine(directory.Path, "user.config"));
            await harness.Dialog.CommitScoreSettingsAsync();
            Assert.AreEqual(2, harness.State.ScoreReloadCount, "同値score確定では再取得しません。");
            CollectionAssert.AreEqual(savedScoreSettings, File.ReadAllBytes(Path.Combine(directory.Path, "user.config")));
            Assert.AreEqual(1, harness.Workspace.BmtRequests.Count);
            harness.Workspace.ThrowOnBmt = false;
            harness.Dialog.ScoreSource = ActiveScoreSource.Beatoraja;
            harness.Dialog.BeatorajaPlayerId = "missing-score";
            Assert.IsFalse(harness.Dialog.IsScoreSelectionValid);
            await harness.Dialog.CommitBmtSettingsAsync();
            Assert.AreEqual(root, harness.Workspace.BmtRequests.Last().Target.BeatorajaRootPath);
            Assert.AreEqual("missing-score", harness.Dialog.BeatorajaPlayerId);
            Assert.AreEqual("player", values.BeatorajaPlayerId);
            Assert.AreEqual(otherRoot, harness.Dialog.BeatorajaRootPath);
            Assert.AreEqual(0, dialogs.ConfirmationCount);
            Assert.AreEqual(2, failures.Count);
            // 確定済みscoreが外部操作で不備となった場合も、BMTだけの明示更新を受け付けます。
            values.ScoreSource = ActiveScoreSource.Beatoraja;
            values.Save();
            File.Delete(values.BeatorajaScoreDbPath);
            int scoreCalls = harness.State.ScoreReloadCount;
            await harness.Dialog.CommitBmtSettingsAsync();
            Assert.AreEqual(scoreCalls, harness.State.ScoreReloadCount);
            Assert.AreEqual(3, harness.Workspace.BmtRequests.Count);
            Assert.AreEqual("missing-score", harness.Dialog.BeatorajaPlayerId);
            Assert.AreEqual(otherRoot, harness.Dialog.BeatorajaRootPath);
            Assert.AreEqual(ActiveScoreSource.Beatoraja, TestSettingsFactory.OpenSettings(Path.Combine(directory.Path, "user.config")).ScoreSource);
            Assert.AreEqual(2, failures.Count);
        }, nameof(ScoreConfirmation_KeepsRootAndBmtCandidatesAndNeverRestartsBmt));
    }

    /// <summary>取得元の両方向の切替でuser.configの置換に失敗した場合、稼働中と再読込みの確定値が保たれ、再取得せず、未確定の入力を残して次の明示操作を受け付けます。</summary>
    /// <remarks>実providerと設定の局所確定を接続します。成績処理は呼出し回数で観測し、画面の入力経路と成功時の保存範囲は別ケースが確認します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ScoreSourceCommit_SaveFailureKeepsConfirmedSettingsAndCandidate(bool selectBeatoraja)
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "score-source-save-failure");
            Settings values = OpenPersistedSettings(directory.Path);
            string settingsPath = Path.Combine(directory.Path, "user.config");
            string root = CreateBeatorajaRoot(directory.Path, "saved");
            ActiveScoreSource confirmedSource = selectBeatoraja ? ActiveScoreSource.Lr2 : ActiveScoreSource.Beatoraja;
            ActiveScoreSource requestedSource = selectBeatoraja ? ActiveScoreSource.Beatoraja : ActiveScoreSource.Lr2;
            const string confirmedPlayer = "player";
            string confirmedScoreDb = Path.Combine(root, "player", confirmedPlayer, "score.db");
            const string otherPlayer = "next-player";
            string requestedPlayer = selectBeatoraja ? otherPlayer : confirmedPlayer;
            string requestedScoreDb = confirmedScoreDb;
            if (selectBeatoraja)
            {
                File.Delete(confirmedScoreDb);
                string playerDirectory = Directory.CreateDirectory(Path.Combine(root, "player", otherPlayer)).FullName;
                requestedScoreDb = Path.Combine(playerDirectory, "score.db");
                File.WriteAllBytes(requestedScoreDb, []);
            }
            values.ScoreSource = confirmedSource;
            values.BeatorajaRootPath = root;
            values.BeatorajaPlayerId = confirmedPlayer;
            values.BeatorajaScoreDbPath = confirmedScoreDb;
            values.Save();

            var failures = new List<Exception>();
            using var harness = SettingsDialogHarness.Create(values, activeLibraryProfile: true, reportApplyFailure: failures.Add);
            SettingsDialogViewModel dialog = harness.Dialog;
            dialog.EnableBeatorajaBmtOutput = true;
            dialog.ScoreSource = requestedSource;
            if (selectBeatoraja)
            {
                // 旧プレイヤーでは選択が成立しないため、候補を保持した画面から別のプレイヤーを選べます。
                Assert.IsFalse(dialog.IsScoreSelectionValid);
                dialog.BeatorajaPlayerId = requestedPlayer;
            }
            Assert.IsTrue(dialog.IsScoreSelectionValid);
            Assert.IsTrue(dialog.HasScoreSelectionChanges);

            byte[] before = File.ReadAllBytes(settingsPath);
            using (File.Open(settingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await dialog.CommitScoreSettingsAsync();

                Assert.AreEqual(1, failures.Count);
                Assert.IsInstanceOfType<PortableSettingsException>(failures[0]);
                var failure = (PortableSettingsException)failures[0];
                Assert.AreEqual("Save", failure.Operation);
                Assert.AreEqual(settingsPath, failure.FilePath);
                foreach (Settings confirmed in new[] { values, TestSettingsFactory.OpenSettings(settingsPath) })
                {
                    Assert.AreEqual(confirmedSource, confirmed.ScoreSource);
                    Assert.AreEqual(confirmedPlayer, confirmed.BeatorajaPlayerId);
                    Assert.AreEqual(confirmedScoreDb, confirmed.BeatorajaScoreDbPath);
                    Assert.IsFalse(confirmed.EnableBeatorajaBmtOutput);
                }
                CollectionAssert.AreEqual(before, File.ReadAllBytes(settingsPath));
            }

            Assert.AreEqual(requestedSource, dialog.ScoreSource);
            Assert.AreEqual(requestedPlayer, dialog.BeatorajaPlayerId);
            Assert.AreEqual(requestedScoreDb, dialog.BeatorajaScoreDbPath);
            Assert.IsTrue(dialog.EnableBeatorajaBmtOutput);
            Assert.IsTrue(dialog.IsScoreSelectionEnabled);
            Assert.IsTrue(dialog.HasScoreSelectionChanges);
            TestUiDispatcherHost.ProcessQueuedPresentation();
            Assert.AreEqual(0, harness.State.ScoreReloadCount);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(settingsPath), "ロック解除だけでは再試行しません。");

            dialog.ScoreSource = confirmedSource;
            dialog.ScoreSource = requestedSource;
            await dialog.CommitScoreSettingsAsync();
            Assert.AreEqual(1, failures.Count);
            Assert.AreEqual(1, harness.State.ScoreReloadCount);
            Assert.AreEqual(requestedSource, TestSettingsFactory.OpenSettings(settingsPath).ScoreSource);
        }, nameof(ScoreSourceCommit_SaveFailureKeepsConfirmedSettingsAndCandidate));
    }

    /// <summary>BMT/scoreの過去失敗後も通常LR2確定へ進み、確認中に要求した別の設定実操作だけを拒否します。独立score保存と無関係な同期保存も維持します。</summary>
    [TestMethod]
    [DataRow("mode", true, false)]
    [DataRow("root", true, true)]
    [DataRow("details", false, false)]
    [DataRow("mode", false, true)]
    [DoNotParallelize]
    public void EnvironmentRestart_AllowsPreviousBeatorajaFailureAndRejectsConcurrentSettings(string route, bool bmtFails, bool duringConfirmation)
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "restart-repair-lifetime");
            Settings values = OpenPersistedSettings(directory.Path);
            string oldRoot = CreateBeatorajaRoot(directory.Path, "old");
            string next = CreateBeatorajaRoot(directory.Path, "next");
            (string SongDbPath, string ConfigPath, string BmsRoot) lr2 = CreateValidLr2Layout(Path.Combine(directory.Path, "lr2"));
            (string SongDbPath, string ConfigPath, string BmsRoot) otherLr2 = CreateValidLr2Layout(Path.Combine(directory.Path, "other-lr2"));
            File.WriteAllBytes(Path.Combine(directory.Path, "other-lr2", "LR2body.exe"), []);
            values.LR2RootPath = Path.Combine(directory.Path, "lr2");
            values.LR2SongDBPath = lr2.SongDbPath;
            values.LR2ConfigXmlPath = lr2.ConfigPath;
            values.BeatorajaRootPath = oldRoot;
            values.BeatorajaPlayerId = "player";
            values.BeatorajaScoreDbPath = Path.Combine(oldRoot, "player", "player", "score.db");
            values.BeatorajaBmtTablePath = Path.Combine(oldRoot, "table");
            values.ScoreSource = ActiveScoreSource.Beatoraja;
            values.Save();
            int restarts = 0;
            var failures = new List<Exception>();
            var dialogs = new RecordingDialogService
            {
                ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK),
                MessageResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK)
            };
            using var harness = SettingsDialogHarness.Create(values, activeLibraryProfile: true, dialogs: dialogs,
                reportApplyFailure: failures.Add, restart: request =>
                {
                    request.BeforeSave?.Invoke();
                    request.Environment.Commit(values);
                    restarts++;
                    return Task.FromResult(true);
                });
            string draft = Directory.CreateDirectory(Path.Combine(directory.Path, "draft-bms")).FullName;
            if (route == "details") { await harness.Dialog.SelectLr2DetailPathAsync(nameof(SettingsDialogViewModel.LR2SongDBPath), otherLr2.SongDbPath); }
            else { await harness.Dialog.AddBmsSearchRootPathsAsync([draft]); }
            async Task CreateRepair()
            {
                harness.Workspace.ThrowOnBmt = bmtFails;
                harness.State.ThrowOnScoreReload = !bmtFails;
                await harness.Dialog.CommitBeatorajaRootSettingsAsync(next);
                if (bmtFails)
                {
                    await harness.Dialog.CommitScoreSettingsAsync();
                    harness.Dialog.ScoreSource = ActiveScoreSource.Lr2;
                    await harness.Dialog.CommitScoreSettingsAsync();
                    Assert.AreEqual(ActiveScoreSource.Lr2, values.ScoreSource, "BMT未了でも独立したscore使用切替は保存できます。");
                    Assert.AreEqual(1, harness.Workspace.BmtRequests.Count);
                }
                else { Assert.IsTrue(harness.Dialog.IsScoreSelectionEnabled); }
            }
            Task ChangeEnvironment() => route switch
            {
                "mode" => harness.Dialog.SelectOperationModeAsync(true),
                "root" => harness.Dialog.SelectLr2RootAsync(Path.Combine(directory.Path, "other-lr2")),
                _ => harness.Dialog.CommitEnvironmentAsync()
            };
            if (duringConfirmation)
            {
                dialogs.ConfirmationObservedAsync = async () =>
                {
                    Task original = harness.Dialog.SettingsOperationCompletionTask;
                    await harness.Dialog.CommitBeatorajaRootSettingsAsync(next);
                    await harness.Dialog.CommitScoreSettingsAsync();
                    Assert.AreEqual(oldRoot, values.BeatorajaRootPath);
                    Assert.AreEqual(0, harness.Workspace.BmtRequests.Count);
                    Assert.AreEqual(0, harness.State.ScoreReloadCount);
                    Assert.AreSame(original, harness.Dialog.SettingsOperationCompletionTask);
                    Assert.IsFalse(original.IsCompleted);
                };
            }
            else { await CreateRepair(); }
            await ChangeEnvironment();
            dialogs.ConfirmationObservedAsync = null;
            if (duringConfirmation)
            {
                Assert.AreEqual(1, restarts, "競合操作を予約せず、先に受理した環境変更だけを完了します。");
                Assert.AreEqual(oldRoot, values.BeatorajaRootPath);
                Assert.AreEqual(0, failures.Count);
                return;
            }
            Assert.AreEqual(next, values.BeatorajaRootPath);
            Assert.AreEqual(1, restarts, "過去のBMT/score失敗だけでは通常の環境確定を拒否しません。");
            Assert.AreEqual(route == "mode" ? lr2.SongDbPath : otherLr2.SongDbPath, values.LR2SongDBPath);
            Assert.AreEqual(1, failures.Count, string.Join(Environment.NewLine, failures));
            bool ordinaryValue = !values.ShowNewPackageInstallConfirmMsg;
            harness.Dialog.ShowNewPackageInstallConfirmMsg = ordinaryValue;
            Assert.AreEqual(ordinaryValue, TestSettingsFactory.OpenSettings(Path.Combine(directory.Path, "user.config")).ShowNewPackageInstallConfirmMsg);
        }, nameof(EnvironmentRestart_AllowsPreviousBeatorajaFailureAndRejectsConcurrentSettings));
    }

    /// <summary>root採用後のURL/整理失敗でも同じ受理Taskでscoreと必要表示を回収します。score/必須UIの二次失敗がBMT元原因を消す誤りと、親受付の早期解放を検出します。</summary>
    [TestMethod]
    [DataRow("URL", "success")]
    [DataRow("cleanup", "success")]
    [DataRow("URL", "score-failure")]
    [DataRow("URL", "ui-failure")]
    [DoNotParallelize]
    public void BeatorajaRootConfirmation_BmtFailureStillAwaitsScoresAndRequiredUi(string bmtStage, string secondary)
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "root-bmt-score-terminal");
            Settings values = OpenPersistedSettings(directory.Path);
            string oldRoot = CreateBeatorajaRoot(directory.Path, "old");
            string newRoot = CreateBeatorajaRoot(directory.Path, "next");
            values.BeatorajaRootPath = oldRoot;
            values.BeatorajaBmtTablePath = Path.Combine(oldRoot, "table");
            values.BeatorajaPlayerId = "player";
            values.BeatorajaScoreDbPath = Path.Combine(oldRoot, "player", "player", "score.db");
            values.ScoreSource = ActiveScoreSource.Beatoraja;
            values.Save();
            var failures = new List<Exception>();
            var composition = new ApplicationComposition(runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(), settingsEditSession: new SettingsEditSession(values),
                reportSettingsApplyFailure: failures.Add, uiScheduler: new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                applicationLifetime: TestApplicationContext.CreateLifetime(), cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                dialogService: UndeclaredDialogs.Create());
            using var harness = SettingsDialogHarness.Create(values, activeLibraryProfile: true, composition: composition);
            harness.Workspace.CompletionFailure = new IOException("BMT " + bmtStage + " target-A");
            var scoreEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var scoreRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var uiEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var uiRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            harness.State.ScoreReloadHandler = async () =>
            {
                scoreEntered.TrySetResult();
                await scoreRelease.Task;
                if (secondary == "score-failure") { throw new IOException("score secondary failure"); }
            };
            harness.State.CompletionHandler = async result =>
            {
                uiEntered.TrySetResult();
                await uiRelease.Task;
                if (secondary == "ui-failure") { throw new IOException("UI secondary failure"); }
                return result with { CompletionPublished = true };
            };
            Task operation = harness.Dialog.CommitBeatorajaRootSettingsAsync(newRoot);
            try
            {
                await TestUiDispatcherHost.AwaitNotificationAsync(scoreEntered.Task, operation, "root score after BMT failure");
                Assert.AreEqual(newRoot, TestSettingsFactory.OpenSettings(Path.Combine(directory.Path, "user.config")).BeatorajaRootPath);
                Assert.IsFalse(operation.IsCompleted);
                Assert.IsTrue(composition.OperationAdmission.IsActive);
                Assert.IsFalse(harness.Output.CanBeginOutputOperation, "設定操作が実際に借用するPを保持します。");
                await harness.Dialog.CommitBmtSettingsAsync();
                Assert.AreEqual(1, harness.Workspace.BmtRequests.Count);
                scoreRelease.TrySetResult();
                if (secondary != "score-failure")
                {
                    await TestUiDispatcherHost.AwaitNotificationAsync(uiEntered.Task, operation, "root required UI after BMT failure");
                    Assert.IsFalse(operation.IsCompleted);
                    Assert.IsFalse(composition.OperationAdmission.IsActive);
                    Assert.IsTrue(harness.Output.CanBeginOutputOperation);
                    Assert.IsFalse(harness.Dialog.IsSettingsOperationAvailable);
                }
            }
            finally { scoreRelease.TrySetResult(); uiRelease.TrySetResult(); await operation; }
            Assert.AreEqual(1, harness.State.ScoreReloadCount);
            Assert.AreEqual(1, failures.Count);
            StringAssert.Contains(failures[0].ToString(), "BMT " + bmtStage + " target-A");
            if (secondary != "success") { StringAssert.Contains(failures[0].ToString(), secondary == "score-failure" ? "score secondary failure" : "UI secondary failure"); }
            Assert.IsTrue(harness.Dialog.IsBeatorajaSelectionEnabled);
        }, nameof(BeatorajaRootConfirmation_BmtFailureStillAwaitsScoresAndRequiredUi));
    }

    /// <summary>条件：確定済みのBMSディレクトリ自身・配下・その子を登録し、同じフォルダを再び追加してから解除する。確定ボタンなしで都度保存し、親子の登録を許し、大小文字だけ違う再追加は重複しません。別スレッドの追従も一覧へ通知します。</summary>
    [TestMethod]
    public void SoundSetDirectories_AddRemoveAndRelocateSaveImmediately()
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "sound-set-success");
            Settings values = OpenPersistedSettings(directory.Path);
            string root = Path.Combine(directory.Path, "library");
            string parent = Path.Combine(root, "Music Box");
            string child = Directory.CreateDirectory(Path.Combine(parent, "Child")).FullName;
            ApplicationComposition composition = CreateSoundSetComposition(values, UndeclaredDialogs.Create(), []);
            using var harness = SettingsDialogHarness.Create(values, composition: composition);
            string[] Saved() => [.. StandaloneBmsRootPathSettings.Deserialize(TestSettingsFactory.OpenSettings(Path.Combine(directory.Path, "user.config")).SoundSetDirectories)];

            await harness.Dialog.AddSoundSetDirectoriesCoreAsync([root, parent, child]);
            await harness.Dialog.AddSoundSetDirectoriesCoreAsync([parent.ToUpperInvariant()]);
            CollectionAssert.AreEqual(new[] { root, parent, child }, harness.Dialog.SoundSetDirectories.ToArray());
            CollectionAssert.AreEqual(new[] { root, parent, child }, Saved());
            Assert.AreEqual(parent, harness.Dialog.SelectedSoundSetDirectory);

            await harness.Dialog.RemoveSoundSetDirectoryCoreAsync(root);
            CollectionAssert.AreEqual(new[] { parent, child }, Saved());
            Assert.IsTrue(Directory.Exists(root));

            int notifications = 0;
            harness.Dialog.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(SettingsDialogViewModel.SoundSetDirectories)) { Interlocked.Increment(ref notifications); } };
            string renamed = Path.Combine(root, "Renamed");
            await Task.Run(() => composition.BmsRootRegistrations.RelocateSoundSetDirectories([new() { SourceFolderPath = parent, DestinationFolderPath = renamed }]));
            Assert.AreEqual(1, notifications);
            CollectionAssert.AreEqual(new[] { renamed, Path.Combine(renamed, "Child") }, harness.Dialog.SoundSetDirectories.ToArray());
        }, nameof(SoundSetDirectories_AddRemoveAndRelocateSaveImmediately));
    }

    /// <summary>条件：受け付けられるフォルダと一緒に、ルート外・存在しない配下・同名で始まる兄弟・未確定で追加しただけのルートの配下を選ぶ。全件を保存せず、外れたパスだけをエラーに示します。</summary>
    [TestMethod]
    [DataRow("outside")]
    [DataRow("missing")]
    [DataRow("sibling")]
    [DataRow("staged")]
    public void SoundSetDirectories_OneInvalidFolderRejectsWholeSelection(string invalidKind)
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "sound-set-reject");
            Settings values = OpenPersistedSettings(directory.Path);
            string valid = Directory.CreateDirectory(Path.Combine(directory.Path, "library", "Valid")).FullName;
            string staged = Directory.CreateDirectory(Path.Combine(directory.Path, "staged")).FullName;
            string invalid = invalidKind switch
            {
                "missing" => Path.Combine(directory.Path, "library", "Missing"),
                "sibling" => Path.Combine(directory.Path, "library2"),
                "staged" => Path.Combine(staged, "Child"),
                _ => Path.Combine(directory.Path, "outside")
            };
            if (invalidKind != "missing") { Directory.CreateDirectory(invalid); }
            var dialogs = new SettingsDialogHarness.RecordingDialogService { MessageResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK) };
            using var harness = SettingsDialogHarness.Create(values, composition: CreateSoundSetComposition(values, dialogs, []));
            if (invalidKind == "staged")
            {
                await harness.Dialog.AddBmsSearchRootPathsAsync([staged]);
                CollectionAssert.Contains(harness.Dialog.AvailableBMSDirectories, staged);
            }
            byte[] saved = File.ReadAllBytes(Path.Combine(directory.Path, "user.config"));

            await harness.Dialog.AddSoundSetDirectoriesCoreAsync([valid, invalid]);

            Assert.AreEqual(1, dialogs.MessageCount);
            Assert.AreEqual(Resources.Error_SoundSetDirectoryNotInBmsDirectories + Environment.NewLine + invalid, dialogs.LastMessageText);
            Assert.AreEqual(0, harness.Dialog.SoundSetDirectories.Count);
            CollectionAssert.AreEqual(saved, File.ReadAllBytes(Path.Combine(directory.Path, "user.config")));
        }, nameof(SoundSetDirectories_OneInvalidFolderRejectsWholeSelection));
    }

    /// <summary>条件：設定ファイルを保存できない状態で追加・解除する。設定の保存失敗として一回ずつ報告し、一覧は変更前の値を保ちます。</summary>
    [TestMethod]
    public void SoundSetDirectories_SaveFailureReportsAndKeepsList()
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "sound-set-save-failure");
            Settings values = OpenPersistedSettings(directory.Path);
            string root = Path.Combine(directory.Path, "library");
            string added = Directory.CreateDirectory(Path.Combine(root, "Added")).FullName;
            values.SoundSetDirectories = root;
            values.Save();
            var failures = new List<Exception>();
            using var harness = SettingsDialogHarness.Create(values, composition: CreateSoundSetComposition(values, UndeclaredDialogs.Create(), failures));
            using (File.Open(Path.Combine(directory.Path, "user.config"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await harness.Dialog.AddSoundSetDirectoriesCoreAsync([added]);
                await harness.Dialog.RemoveSoundSetDirectoryCoreAsync(root);
            }
            Assert.AreEqual(2, failures.Count);
            Assert.IsTrue(failures.All(failure => failure is PortableSettingsException));
            CollectionAssert.AreEqual(new[] { root }, harness.Dialog.SoundSetDirectories.ToArray());
        }, nameof(SoundSetDirectories_SaveFailureReportsAndKeepsList));
    }

    private static ApplicationComposition CreateSoundSetComposition(Settings values, IUiDialogService dialogs, List<Exception> failures)
        => new(runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(), settingsEditSession: new SettingsEditSession(values),
            reportSettingsApplyFailure: failures.Add, uiScheduler: new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
            applicationLifetime: TestApplicationContext.CreateLifetime(), cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
            dialogService: dialogs);

    private static string CreateBeatorajaRoot(string parent, string name)
    {
        string root = Directory.CreateDirectory(Path.Combine(parent, name)).FullName;
        File.WriteAllText(Path.Combine(root, "beatoraja.jar"), string.Empty);
        File.WriteAllText(Path.Combine(root, BeatorajaConfigService.ConfigFileName), "{}");
        string player = Directory.CreateDirectory(Path.Combine(root, "player", "player")).FullName;
        File.WriteAllBytes(Path.Combine(player, "score.db"), []);
        return root;
    }

    /// <summary>再生中の有効な音声変更は次回の出力設定へ即時に反映され、保存完了後に再読込みできます。現再生Task・曲・playerと別セクションの候補を維持します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public void AudioConfirmationKeepsCurrentPlaybackAndPublishesOnlyNextOutputRequest()
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "audio-confirmation");
            Settings values = OpenPersistedSettings(directory.Path);
            string path = Path.Combine(directory.Path, "song.bms");
            File.WriteAllText(path, "#TITLE test");
            var playing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var player = new PreloadBmsPlayer { Completion = playing.Task };
            var composition = new ApplicationComposition(runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(), settingsEditSession: new SettingsEditSession(values),
                defaultBmsPlayerFactory: () => player, audioDeviceCatalog: new TestAudioDeviceCatalog(),
                reportSettingsApplyFailure: exception => Assert.Fail(exception.ToString()),
                uiScheduler: new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                applicationLifetime: TestApplicationContext.CreateLifetime(), cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                dialogService: UndeclaredDialogs.Create());
            MainWindowViewModel owner = composition.CreateMainWindowViewModelForTest();
            try
            {
                owner.MainChartList.Rows = new List<object> { ChartTestValues.Empty() with { Path = path } };
                await owner.PlaybackPanel.StartAtIndex(0);
                ChartFile? current = owner.PlaybackPanel.NowPlayingChart;
                Assert.IsNotNull(current);
                owner.SettingDialog.PlayerSampleRate = SampleRate.SAMPLE_RATE_48000Hz;
                owner.SettingDialog.PlayerFormat = SampleFormat.SAMPLE_FLOAT_32BIT;
                owner.SettingDialog.PlayerBufferSize = 25;
                owner.SettingDialog.UseExternalPanelImage = true;
                PlayerSettingsSnapshot next = new SettingsPlayerSettingsGateway(() => values).CaptureSnapshot();
                Assert.AreEqual(SampleRate.SAMPLE_RATE_48000Hz, next.PlayerSampleRate);
                Assert.AreEqual(SampleFormat.SAMPLE_FLOAT_32BIT, next.PlayerFormat);
                Assert.AreEqual(25, next.PlayerBufferSize);
                Assert.IsTrue(await values.Deferred.FlushAsync());
                Settings fresh = TestSettingsFactory.OpenSettings(Path.Combine(directory.Path, "user.config"));
                Assert.AreEqual(next.PlayerSampleRate, fresh.PlayerSampleRate);
                Assert.AreEqual(next.PlayerFormat, fresh.PlayerFormat);
                Assert.AreEqual(next.PlayerBufferSize, fresh.PlayerBufferSize);
                Assert.IsFalse(fresh.UseExternalPanelImage);
                Assert.IsTrue(owner.SettingDialog.UseExternalPanelImage, "画像の未成立候補は設定画面に残します。");
                Assert.AreSame(current, owner.PlaybackPanel.NowPlayingChart);
                Assert.IsTrue(owner.PlaybackPanel.IsPlaying);
                Assert.IsFalse(playing.Task.IsCompleted);
                Assert.AreEqual(0, player.CloseProcessCount);
                Assert.AreEqual(1, player.Starts.Count);
            }
            finally
            {
                playing.TrySetResult();
                await owner.ShellShutdownWorkflow.RequestWindowCloseAsync();
                owner.SettingDialog.Dispose();
            }
        }, nameof(AudioConfirmationKeepsCurrentPlaybackAndPublishesOnlyNextOutputRequest));
    }

    /// <summary>
    /// 設定画面の「パネル拡大時の表示」と「自動でパネルを開閉する」は現在値に即時反映し、再生パネル側での切替も設定画面へ届きます。
    /// 保存に失敗しても両画面は新しい値を使い続け、再試行の完了後に両項目を再読込みできます。
    /// </summary>
    /// <remarks>実の設定ファイルと実の再生パネルを接続し、読取り専用の媒体で保存失敗を再現します。</remarks>
    [TestMethod]
    public async Task PlayerPanelExpandedViewAndAutoToggleReachThePanelAndPersistOnRetry()
    {
        string root = CaseWorkspace.RootDirectory;
        Settings values = OpenPersistedSettings(root);
        string path = Path.Combine(root, "user.config");
        PlaybackPanelViewModel panel = PlaybackPanelTestSupport.CreatePanel(values, new FakeBmsPlayer());
        var panelChanges = new List<string?>();
        panel.PropertyChanged += (_, e) => panelChanges.Add(e.PropertyName);
        var failures = new List<Exception>();
        using var harness = SettingsDialogHarness.Create(values, reportApplyFailure: failures.Add, playbackRuntime: panel);
        SettingsDialogViewModel dialog = harness.Dialog;
        Assert.IsTrue(dialog.UseBmsPlayerExpandedView);
        Assert.IsFalse(dialog.UseSoundOnlyExpandedView);
        Assert.IsTrue(dialog.AutoTogglePlayerPanel);

        dialog.UseSoundOnlyExpandedView = true;
        Assert.AreEqual(PlayerPanelExpandedView.BMS_PLAYER, TestSettingsFactory.OpenSettings(path).PlayerPanelExpandedView);
        Assert.AreEqual(PlayerPanelExpandedView.SOUND_ONLY, panel.PlayerPanelExpandedView);
        Assert.IsTrue(panelChanges.Contains(nameof(PlaybackPanelViewModel.PlayerPanelExpandedView)));
        Assert.IsTrue(dialog.UseSoundOnlyExpandedView && !dialog.UseBmsPlayerExpandedView);

        panel.ToggleExpandedView();
        Assert.IsTrue(dialog.UseBmsPlayerExpandedView && !dialog.UseSoundOnlyExpandedView, "パネル側で切り替えた後の値を設定画面が表示します。");

        dialog.AutoTogglePlayerPanel = false;
        Assert.IsFalse(dialog.AutoTogglePlayerPanel);
        Assert.IsTrue(await values.Deferred.FlushAsync());
        Assert.IsFalse(TestSettingsFactory.OpenSettings(path).AutoTogglePlayerPanel);

        panelChanges.Clear();
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            dialog.UseSoundOnlyExpandedView = true;
            dialog.AutoTogglePlayerPanel = true;
            Assert.IsFalse(await values.Deferred.FlushAsync());
        }
        finally { File.SetAttributes(path, FileAttributes.Normal); }
        Assert.IsEmpty(failures);
        Assert.IsTrue(values.Deferred.HasFailure);
        Assert.AreEqual(PlayerPanelExpandedView.SOUND_ONLY, panel.PlayerPanelExpandedView);
        Assert.Contains(nameof(PlaybackPanelViewModel.PlayerPanelExpandedView), panelChanges);
        Assert.IsTrue(dialog.UseSoundOnlyExpandedView && !dialog.UseBmsPlayerExpandedView);
        Assert.IsTrue(dialog.AutoTogglePlayerPanel);
        Settings beforeRetry = TestSettingsFactory.OpenSettings(path);
        Assert.AreEqual(PlayerPanelExpandedView.BMS_PLAYER, beforeRetry.PlayerPanelExpandedView);
        Assert.IsFalse(beforeRetry.AutoTogglePlayerPanel);

        Assert.IsTrue(await values.Deferred.FlushAsync());
        Assert.IsFalse(values.Deferred.HasFailure);
        Settings saved = TestSettingsFactory.OpenSettings(path);
        Assert.AreEqual(PlayerPanelExpandedView.SOUND_ONLY, saved.PlayerPanelExpandedView);
        Assert.IsTrue(saved.AutoTogglePlayerPanel);
    }

    /// <summary>
    /// 設定画面の描画方式は、再生パネルと同じ確定値を表示し、選択を即時にパネルへ届けます。
    /// 外部プレイヤー選択中に再生パネル側の変更が拒否される場合も、設定画面から確定できます。
    /// 保存失敗後も両画面の新しい値を保ち、再試行の完了後に再読込みできます。
    /// </summary>
    /// <remarks>
    /// 実の設定ファイルと実の再生パネルを接続し、読取り専用の媒体で保存失敗を再現します。
    /// 再生パネルが古い値で上書きする誤り、外部プレイヤー選択中の確定拒否、保存失敗後に両画面の値が分かれる誤りを検出します。
    /// </remarks>
    [TestMethod]
    public async Task InternalViewerDrawStyleReachesThePanelRegardlessOfPlayerAndPersistsOnRetry()
    {
        string root = CaseWorkspace.RootDirectory;
        Settings values = OpenPersistedSettings(root);
        string path = Path.Combine(root, "user.config");
        var store = new SettingsPlaybackSettingsStore(() => values);
        PlaybackViewerPreferences initial = PlaybackViewerPreferences.Default with
        {
            Chart = PlaybackViewerPreferences.Default.Chart with { DrawStyle = PlaybackChartViewerDrawStyle.Bmz },
        };
        store.CommitViewerPreferences(initial);
        Assert.IsTrue(await values.Deferred.FlushAsync());
        var panel = new PlaybackPanelViewModel(new FakeBmsPlayer(), new PlaybackPanelTestSupport.ImmediatePlaybackUiDispatcher(),
            new MainChartListPlaybackQueue(new MainChartListViewModel()), store, new PlaybackPanelTestSupport.FakePlaybackDialogService(), _ => { },
            new ChartFileOperationSynchronizer());
        Assert.IsTrue(ExternalProgramArgumentTemplate.TryParse("--play {filePath}", out ExternalProgramArgumentTemplate arguments, out _));
        panel.UseExternalProgramForNextPlayback(new ExternalPlaybackProgram(PlaybackPlayerKind.Mbmplay, Path.Combine(root, "mBMplay.exe"), arguments));
        Assert.IsFalse(panel.SupportsAbsoluteSeek, "前提: 外部プレイヤーの選択中は、再生パネルの設定欄から保存できません。");
        PlaybackViewerPreferences rejected = initial with { Chart = initial.Chart with { DrawStyle = PlaybackChartViewerDrawStyle.Standard } };
        panel.CommitViewerPreferences(rejected);
        Assert.AreEqual(initial, panel.ViewerPreferences, "前提: 再生パネルの設定欄の経路は拒否します。");

        var panelChanges = new List<string?>();
        panel.PropertyChanged += (_, e) => panelChanges.Add(e.PropertyName);
        var dialogFailures = new List<Exception>();
        using var harness = SettingsDialogHarness.Create(values, reportApplyFailure: dialogFailures.Add, playbackRuntime: panel);
        SettingsDialogViewModel dialog = harness.Dialog;
        var dialogChanges = new List<string?>();
        dialog.PropertyChanged += (_, e) => dialogChanges.Add(e.PropertyName);
        Assert.AreEqual(2, dialog.InternalViewerDrawStyleIndex, "開いた時点で確定値（BMZ）を表示します。");

        dialog.InternalViewerDrawStyleIndex = 1;
        Assert.AreEqual(PlaybackChartViewerDrawStyle.OpenLr2, panel.ViewerPreferences.Chart.DrawStyle);
        Assert.AreEqual(initial.Chart with { DrawStyle = PlaybackChartViewerDrawStyle.OpenLr2 }, panel.ViewerPreferences.Chart, "描画方式以外は変えません。");
        Assert.Contains(nameof(PlaybackPanelViewModel.ViewerPreferences), panelChanges);
        Assert.AreEqual(1, dialog.InternalViewerDrawStyleIndex);
        Assert.Contains(nameof(SettingsDialogViewModel.InternalViewerDrawStyleIndex), dialogChanges);
        Assert.IsTrue(await values.Deferred.FlushAsync());
        var persistedStore = new SettingsPlaybackSettingsStore(() => TestSettingsFactory.OpenSettings(path));
        Assert.AreEqual(PlaybackChartViewerDrawStyle.OpenLr2, persistedStore.LoadViewerPreferences().Chart.DrawStyle);

        panelChanges.Clear();
        dialogChanges.Clear();
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            dialog.InternalViewerDrawStyleIndex = 0;
            Assert.IsFalse(await values.Deferred.FlushAsync());
        }
        finally { File.SetAttributes(path, FileAttributes.Normal); }
        Assert.IsTrue(values.Deferred.HasFailure);
        Assert.IsEmpty(dialogFailures);
        Assert.AreEqual(PlaybackChartViewerDrawStyle.Standard, panel.ViewerPreferences.Chart.DrawStyle);
        Assert.Contains(nameof(PlaybackPanelViewModel.ViewerPreferences), panelChanges);
        Assert.AreEqual(0, dialog.InternalViewerDrawStyleIndex);
        Assert.Contains(nameof(SettingsDialogViewModel.InternalViewerDrawStyleIndex), dialogChanges);
        Assert.AreEqual(PlaybackChartViewerDrawStyle.OpenLr2, persistedStore.LoadViewerPreferences().Chart.DrawStyle);

        Assert.IsTrue(await values.Deferred.FlushAsync());
        Assert.IsFalse(values.Deferred.HasFailure);
        Assert.AreEqual(PlaybackChartViewerDrawStyle.Standard, persistedStore.LoadViewerPreferences().Chart.DrawStyle);
    }

    /// <summary>プレイヤー選択を自動保存しても現在曲の再生と早巻きを保ち、停止中は次回方式のHSを無効にします。次の曲をBMIIDXViewで起動し、HS操作を届けます。</summary>
    /// <remarks>設定と再生パネル双方のcompiled controlを操作します。実BMIIDXViewの起動・キー送信を既存のprocessとwindowのgatewayで観測します。</remarks>
    [TestMethod]
    [DoNotParallelize]
    public void CompiledPlayerSelection_AutomaticallySavesAndDefersFactoryUntilNextPlayback()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "player-auto-confirmation");
            Settings values = OpenPersistedSettings(directory.Path);
            values.BMIIDXViewPath = Path.Combine(directory.Path, "BMIIDXView2015.exe");
            File.WriteAllBytes(values.BMIIDXViewPath, []);
            values.PlayerPanelState = PlayerPanelState.TITLE_LARGE;
            values.PlayerPanelExpandedView = PlayerPanelExpandedView.BMS_PLAYER;
            values.UseExternalPanelImage = false;
            values.Save();
            string[] paths =
            [
                AudioContractFixture.WritePlaybackChart(directory.Path, "first.bms", 120, 4),
                AudioContractFixture.WritePlaybackChart(directory.Path, "next.bms", 120, 4)
            ];
            List<string> audioEvents = [];
            (InternalBMSAutoPlayerSoundOnly? currentPlayer, PlaybackPracticeTestSupport.SeekClockPlayer? clock) = PlaybackPracticeTestSupport.CreateSeekPlayer(paths[0], audioEvents: audioEvents);
            var composition = new ApplicationComposition(runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(), settingsEditSession: new SettingsEditSession(values),
                defaultBmsPlayerFactory: () => currentPlayer, audioDeviceCatalog: new TestAudioDeviceCatalog(),
                reportSettingsApplyFailure: exception => Assert.Fail(exception.ToString()),
                uiScheduler: new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                applicationLifetime: TestApplicationContext.CreateLifetime(), cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                dialogService: UndeclaredDialogs.Create());
            MainWindowViewModel owner = composition.CreateMainWindowViewModelForTest();
            var processGateway = new RecordingExternalPlayerProcessGateway();
            processGateway.Session.KeepRunning = true;
            processGateway.Session.MainWindowHandle = new ExternalWindowHandle(new IntPtr(21));
            var windowHost = new RecordingExternalPlayerWindowHost(default)
            {
                ForegroundWindow = new ExternalWindowHandle(new IntPtr(22))
            };
            var highSpeedKeys = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var wait = new ExternalPlayerWaitPolicy(TimeSpan.FromSeconds(10), wait: _ =>
            {
                // フォーカスを元の窓へ戻す経路で、キーの押下と解放が両方届いた時点を観測します。
                if (windowHost.KeyEvents.Count == 2) { highSpeedKeys.TrySetResult(windowHost.KeyEvents.ToArray()); }
            });
            var factory = new TestSettingsDialogPlayerFactoryPort
            {
                ConfiguredPlayerFactory = snapshot => new BMIIDXView2015(snapshot.BMIIDXViewPath,
                    new RecordingPlayerSettingsGateway(), processGateway, wait)
            };
            using var harness = SettingsDialogHarness.Create(values, activeLibraryProfile: true, composition: composition,
                playerFactory: factory, playbackRuntime: owner.PlaybackPanel);
            SettingsWindow? window = null;
            var playbackView = new PlaybackPanelView { DataContext = owner.PlaybackPanel };
            var playbackWindow = new Window { Content = playbackView, Width = 640d, Height = 360d, ShowInTaskbar = false };
            var gear = (Button)playbackView.FindName("playerSettingsButton");
            var menu = (Popup)playbackView.FindName("playerSettingsPopup");
            var highSpeed = (Button)playbackView.FindName("playerHighSpeedUpButton");
            var forward = (Button)playbackView.FindName("buttonBMSPlayerControlsFastForwardButton");
            Dispatcher priorDispatcher = Livet.DispatcherHelper.UIDispatcher;
            void ShowPlaybackSettings()
            {
                if (!menu.IsOpen)
                {
                    gear.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, gear));
                }
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(menu.IsOpen);
            }
            void ChangePlaybackAndObserveHighSpeed(Func<Task> changePlayback, bool enabled, string observation)
            {
                var availabilityChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                DependencyPropertyChangedEventHandler onAvailabilityChanged = (_, change) =>
                {
                    if (change.NewValue is bool value && value == enabled) { availabilityChanged.TrySetResult(); }
                };
                highSpeed.IsEnabledChanged += onAvailabilityChanged;
                try
                {
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(changePlayback(), observation);
                    ShowPlaybackSettings();
                    Assert.IsTrue(highSpeed.IsVisible, "次回のBMIIDXViewが使用するHS操作を表示します。");
                    if (highSpeed.IsEnabled != enabled)
                    {
                        TestUiDispatcherHost.AwaitPresentationOnDispatcher(availabilityChanged.Task, observation + "-hs");
                    }
                    Assert.AreEqual(enabled, highSpeed.IsEnabled);
                }
                finally { highSpeed.IsEnabledChanged -= onAvailabilityChanged; }
            }
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                var rows = paths.Select(path => (object)(ChartTestValues.Empty() with { Path = path })).ToList();
                owner.MainChartList.Rows = new List<object> { rows[0] };
                TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.PlaybackPanel.StartAtIndex(0), "player-auto-initial-playback");
                owner.MainChartList.Rows = rows;
                ChartFile? current = owner.PlaybackPanel.NowPlayingChart;
                int initialFreeCount = audioEvents.Count(value => value == "free");
                scope.ShowAndWaitForContentRendered(playbackWindow);
                window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = harness.Dialog };
                scope.ShowAndWaitForContentRendered(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationPlayback");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var page = (BeMusicSeeker.Views.Settings.Pages.PlaybackSettingsPage)SettingsTabs.SelectedPage(window);
                ((RadioButton)page.FindName("radioButtonPlayBMIIDXView")).SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                Assert.IsTrue(TestSettingsFactory.OpenSettings(Path.Combine(directory.Path, "user.config")).UsePlayerBMIIDXView);
                Assert.AreSame(current, owner.PlaybackPanel.NowPlayingChart);
                Assert.IsTrue(owner.PlaybackPanel.IsPlaying);
                Assert.AreEqual(initialFreeCount, audioEvents.Count(value => value == "free"));
                Assert.IsNull(factory.LastConfiguredSettings);
                window.CloseForOwnerShutdown();
                window = null;
                ShowPlaybackSettings();
                Assert.IsFalse(highSpeed.IsVisible, "保存時点では現在曲の操作項目を維持します。");
                if (!forward.IsEnabled)
                {
                    var windingAvailable = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    DependencyPropertyChangedEventHandler onWindingAvailable = (_, change) =>
                    {
                        if (change.NewValue is true) { windingAvailable.TrySetResult(); }
                    };
                    forward.IsEnabledChanged += onWindingAvailable;
                    try { TestUiDispatcherHost.AwaitPresentationOnDispatcher(windingAvailable.Task, "player-auto-internal-winding"); }
                    finally { forward.IsEnabledChanged -= onWindingAvailable; }
                }
                Assert.IsTrue(forward.IsEnabled);
                TimeSpan oldPosition = clock.CurrentTime;
                Assert.IsGreaterThanOrEqualTo(oldPosition + TimeSpan.FromSeconds(1),
                    ChangeWinding(UIElement.PreviewMouseLeftButtonDownEvent, enabled: true, "player-auto-wind-start"));
                ChangeWinding(UIElement.PreviewMouseLeftButtonUpEvent, enabled: false, "player-auto-wind-end");

                TimeSpan ChangeWinding(RoutedEvent input, bool enabled, string observation)
                {
                    var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    void ObserveStatus()
                    {
                        if (((ChartFileStatus)owner.PlaybackPanel.PlaybackStatusValue).HasFlag(ChartFileStatus.FORWARD) == enabled)
                        {
                            changed.TrySetResult();
                        }
                    }

                    owner.PlaybackPanel.PlaybackStatusChanged += ObserveStatus;
                    try
                    {
                        forward.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = input });
                        TestUiDispatcherHost.AwaitPresentationOnDispatcher(changed.Task, observation);
                        // 状態通知を出す操作と同じ排他の時計を読み、実プレイヤーへ操作が届いた後の値を採ります。
                        return owner.PlaybackPanel.CurrentlyPlayingTime;
                    }
                    finally { owner.PlaybackPanel.PlaybackStatusChanged -= ObserveStatus; }
                }

                ChangePlaybackAndObserveHighSpeed(() => owner.PlaybackPanel.StopPlayback(), enabled: false, "player-auto-stop");
                Assert.IsNull(factory.LastConfiguredSettings, "停止中の設定表示に次回の生成は不要です。");
                Assert.AreEqual(initialFreeCount + 1, audioEvents.Count(value => value == "free"));
                owner.PlaybackPanel.AttachWindowHost(windowHost);
                ChangePlaybackAndObserveHighSpeed(() => owner.PlaybackPanel.StartAtIndex(1), enabled: true, "player-auto-next-playback");
                Assert.IsTrue(owner.PlaybackPanel.IsPlaying);
                Assert.IsNotNull(factory.LastConfiguredSettings);
                Assert.AreEqual(PlaybackPlayerKind.BmiIdxView, factory.LastConfiguredSettings.PlaybackPlayer);
                Assert.IsTrue(processGateway.Session.Started);
                StringAssert.Contains(processGateway.LaunchRequest.Arguments, paths[1]);
                Assert.AreEqual(paths[1], owner.PlaybackPanel.NowPlayingChart?.Path);
                ((IInvokeProvider)new ButtonAutomationPeer(highSpeed).GetPattern(PatternInterface.Invoke)).Invoke();
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(highSpeedKeys.Task, "player-auto-bmi-high-speed");
                CollectionAssert.AreEqual(new[] { "78:False:True", "78:False:False" },
                    highSpeedKeys.Task.GetAwaiter().GetResult());
            }
            finally
            {
                try
                {
                    processGateway.Session.KeepRunning = false;
                    menu.IsOpen = false;
                    window?.CloseForOwnerShutdown();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.ShellShutdownWorkflow.RequestWindowCloseAsync(), "player-auto-owner-terminal");
                    owner.SettingDialog.Dispose();
                    playbackView.DisposePlayerHost();
                    playbackWindow.Content = null;
                    playbackWindow.Close();
                }
                finally { Livet.DispatcherHelper.UIDispatcher = priorDispatcher; }
            }
        });
    }

    /// <summary>再生ページの実コントロールで二群の排他選択と案内を確認します。独立したexe・引数を検証し、自動保存失敗からの再試行、再読込みと次の起動への反映を確認します。</summary>
    [TestMethod]
    public void CompiledExternalPlayerSettings_EditValidateRetryAndLaunchSavedCommand()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "external-playback");
            string configPath = Path.Combine(directory.Path, "user.config");
            Settings values = OpenPersistedSettings(directory.Path);
            values.Save();
            string executable = Path.Combine(directory.Path, "custom player.exe");
            string chart = Path.Combine(directory.Path, "preview song.bms");
            File.WriteAllBytes(executable, []);
            File.WriteAllText(chart, "#TITLE preview");
            var failures = new List<Exception>();
            var starter = new PlaybackPanelTestSupport.RecordingExternalProgramStarter();
            var composition = new ApplicationComposition(MainWindowViewModelTestFactory.CreateRuntimeOptions(),
                settingsEditSession: new SettingsEditSession(values), defaultBmsPlayerFactory: () => new FakeBmsPlayer(),
                externalProgramLaunchGateway: starter.Gateway, audioDeviceCatalog: new TestAudioDeviceCatalog(),
                reportSettingsApplyFailure: failures.Add,
                uiScheduler: new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                applicationLifetime: TestApplicationContext.CreateLifetime(), cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                dialogService: UndeclaredDialogs.Create());
            MainWindowViewModel owner = composition.CreateMainWindowViewModelForTest();
            using var harness = SettingsDialogHarness.Create(values, activeLibraryProfile: true, composition: composition,
                playbackRuntime: owner.PlaybackPanel);
            var window = new SettingsWindow(UndeclaredDialogs.Create()) { DataContext = harness.Dialog };
            try
            {
                scope.ShowAndWaitForContentRendered(window);
                ((TabControl)window.FindName("settingsNavigation")).SelectedItem = window.FindName("navigationPlayback");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var page = (BeMusicSeeker.Views.Settings.Pages.PlaybackSettingsPage)SettingsTabs.SelectedPage(window);
                var normal = (BeMusicSeeker.Views.Settings.SettingsSection)page.FindName("standardPlayerSection");
                var legacy = (BeMusicSeeker.Views.Settings.SettingsSection)page.FindName("legacyPlayerSection");
                Assert.AreEqual(Resources.Player, normal.Header);
                Assert.AreEqual(Resources.Settings_playback_legacy_players, legacy.Header);
                Assert.AreEqual(Resources.Settings_playback_legacy_players_description, legacy.Description);
                Assert.AreEqual(Resources.Settings_playback_install_notice, ((TextBlock)page.FindName("temporaryPreviewNotice")).Text);
                var internalPlayer = (RadioButton)page.FindName("radioButtonInternalPlayer");
                var mbmplay = (RadioButton)page.FindName("radioButtonMbmplay");
                var custom = (RadioButton)page.FindName("radioButtonCustomPlayback");
                var legacyPlayer = (RadioButton)page.FindName("radioButtonPlayBMIIDXView");
                Assert.AreEqual(internalPlayer.GroupName, legacyPlayer.GroupName);
                legacyPlayer.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                Assert.IsFalse(internalPlayer.IsChecked == true);
                mbmplay.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                Assert.IsFalse(legacyPlayer.IsChecked == true);
                var mbmplayArguments = (TextBox)page.FindName("MbmplayArgumentsEditor");
                Assert.AreEqual("{filePath}", mbmplayArguments.Text);
                var bmsonCheck = (CheckBox)page.FindName("MbmplayPlaysBmsonCheckBox");
                Assert.AreEqual(false, bmsonCheck.IsChecked);
                bmsonCheck.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                EditField(mbmplayArguments, "--mBMplay {filePath}");
                custom.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(mbmplay.IsChecked == true);
                Assert.IsTrue(custom.IsChecked == true);
                var picker = (BeMusicSeeker.Views.Settings.SettingsPathPicker)page.FindName("CustomPlaybackExecutablePicker");
                var arguments = (TextBox)page.FindName("CustomPlaybackArgumentsEditor");
                picker.ApplyTemplate();
                var executableEditor = (TextBox)picker.Template.FindName("PART_PathEditor", picker);
                Assert.IsFalse(executableEditor.IsReadOnly);
                Assert.AreEqual("{filePath}", arguments.Text);
                EditField(arguments, "--missing-path");
                EditField(executableEditor, "relative.exe");
                Assert.AreEqual("relative.exe", harness.Dialog.CustomPlaybackExecutablePath);
                Assert.AreEqual(Resources.RightClick_executable_absolute_required, harness.Dialog.FieldReasons[nameof(SettingsDeficiencyField.CustomPlaybackExecutable)]);
                Assert.IsFalse(string.IsNullOrEmpty(harness.Dialog.FieldReasons[nameof(SettingsDeficiencyField.CustomPlaybackArguments)]));
                EditField(executableEditor, executable);
                Assert.AreEqual(PlaybackPlayerKind.Internal, PlaybackPlayerSelection.Read(TestSettingsFactory.OpenSettings(configPath)));

                const string validArguments = "--preview {filePath}";
                using (File.Open(configPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    EditField(arguments, validArguments);
                    Assert.AreEqual(1, failures.Count);
                    Assert.AreEqual(PlaybackPlayerKind.Internal, PlaybackPlayerSelection.Read(values));
                    Assert.AreEqual(validArguments, harness.Dialog.CustomPlaybackArguments);
                }
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var retry = (Button)page.FindName("retryPlayerSettings");
                Assert.IsTrue(retry.IsVisible);
                retry.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, retry));

                Settings reloaded = TestSettingsFactory.OpenSettings(configPath);
                Assert.AreEqual(PlaybackPlayerKind.Custom, PlaybackPlayerSelection.Read(reloaded));
                Assert.AreEqual("{filePath}", reloaded.MbmplayArguments, "別方式に入力した候補は便乗保存しません。");
                Assert.IsFalse(reloaded.MbmplayPlaysBmson);
                using var restored = SettingsDialogHarness.Create(reloaded);
                Assert.IsTrue(restored.Dialog.UseCustomPlaybackPlayer);
                Assert.AreEqual(executable, restored.Dialog.CustomPlaybackExecutablePath);
                Assert.AreEqual(validArguments, restored.Dialog.CustomPlaybackArguments);
                var startup = StartupSettingsSnapshot.CreateCurrent(reloaded);
                Assert.AreEqual(executable, startup.ExternalPlaybackProgram.ExecutablePath);
                CollectionAssert.AreEqual(new[] { "--preview", chart }, startup.ExternalPlaybackProgram.Arguments.Expand(chart).ToArray());

                owner.MainChartList.Rows = new List<object> { ChartTestValues.Empty() with { Path = chart } };
                owner.MainChartList.SelectedIndex = 0;
                TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.PlaybackPanel.HandlePlayButton(null), "saved external playback");
                ProcessStartInfo started = starter.Starts.Single();
                Assert.AreEqual(executable, started.FileName);
                CollectionAssert.AreEqual(new[] { "--preview", chart }, started.ArgumentList.ToArray());
                Assert.IsNull(owner.PlaybackPanel.NowPlayingChart);

                mbmplay.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(true, bmsonCheck.IsChecked);
                var mbmplayPicker = (BeMusicSeeker.Views.Settings.SettingsPathPicker)page.FindName("MbmplayExecutablePicker");
                mbmplayPicker.ApplyTemplate();
                EditField((TextBox)mbmplayPicker.Template.FindName("PART_PathEditor", mbmplayPicker), executable);
                string bmsonPath = Path.Combine(directory.Path, "preview song.bmson");
                File.WriteAllText(bmsonPath, "{}");
                ChartFile bmsonChart = ChartTestValues.Empty() with { Path = bmsonPath, Kind = ChartFileKind.Bmson };
                owner.MainChartList.Rows = new List<object> { bmsonChart };
                owner.MainChartList.SelectedIndex = 0;
                int expectedStarts = starter.Starts.Length;
                foreach (bool enabled in new[] { true, false })
                {
                    bmsonCheck.SetCurrentValue(ToggleButton.IsCheckedProperty, enabled);
                    Settings saved = TestSettingsFactory.OpenSettings(configPath);
                    using var reopened = SettingsDialogHarness.Create(saved);
                    Assert.IsTrue(reopened.Dialog.UsePlayerMbmplay);
                    Assert.AreEqual(enabled, reopened.Dialog.MbmplayPlaysBmson);
                    Assert.AreEqual(enabled, StartupSettingsSnapshot.CreateCurrent(saved).ExternalPlaybackProgram.CanOpen(bmsonChart));
                    Assert.AreEqual(expectedStarts, starter.Starts.Length);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.PlaybackPanel.HandlePlayButton(null), "bmson playback after settings change");
                    if (enabled)
                    {
                        expectedStarts++;
                        CollectionAssert.AreEqual(new[] { "--mBMplay", bmsonPath }, starter.Starts.Last().ArgumentList.ToArray());
                    }
                    Assert.AreEqual(expectedStarts, starter.Starts.Length);
                }
            }
            finally
            {
                window.CloseForOwnerShutdown();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(owner.ShellShutdownWorkflow.RequestWindowCloseAsync(), "external playback settings shutdown");
                owner.SettingDialog.Dispose();
            }
        });

        static void EditField(TextBox editor, string text)
        {
            editor.SetCurrentValue(TextBox.TextProperty, text);
            BindingExpression binding = editor.GetBindingExpression(TextBox.TextProperty)
                ?? throw new AssertFailedException("編集欄に入力バインディングがありません。");
            binding.UpdateSource();
            TestUiDispatcherHost.ProcessQueuedPresentation();
        }
    }

    /// <summary>bmson再生設定がない既存のmBMplay設定は、プレイヤーの選択を保ってbmsonを無効にします。</summary>
    [TestMethod]
    public void ExternalPlayerSettings_MbmplayWithoutBmsonSettingDefaultsToOff()
    {
        using var directory = new TemporaryDirectory(CaseWorkspace, "old-mbmplay");
        string configPath = Path.Combine(directory.Path, "user.config");
        Settings values = OpenPersistedSettings(directory.Path);
        values.ExternalPlaybackPlayer = nameof(PlaybackPlayerKind.Mbmplay);
        values.MbmplayExecutablePath = Path.Combine(directory.Path, "mBMplay.exe");
        values.MbmplayPlaysBmson = true;
        values.Save();
        var document = XDocument.Load(configPath);
        document.Descendants("setting").Single(setting => (string?)setting.Attribute("name") == nameof(Settings.MbmplayPlaysBmson)).Remove();
        document.Save(configPath);

        var startup = StartupSettingsSnapshot.CreateCurrent(TestSettingsFactory.OpenSettings(configPath));
        Assert.AreEqual(PlaybackPlayerKind.Mbmplay, startup.PlaybackPlayer);
        Assert.AreEqual(values.MbmplayExecutablePath, startup.ExternalPlaybackProgram.ExecutablePath);
        Assert.IsFalse(startup.ExternalPlaybackProgram.SupportsBmson);
    }

    /// <summary>追加設定の存在しない旧XMLから、四つの選択とそれぞれの実行ファイル設定を実際の設定画面と起動用設定へ復元します。</summary>
    [TestMethod]
    [DataRow("Internal")]
    [DataRow("Ubmplay")]
    [DataRow("BmiIdxView")]
    [DataRow("Lr2")]
    public void ExternalPlayerSettings_RestoresLegacySelectionFromOldXml(string kindName)
    {
        RunOnUiDispatcher(() =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "old-playback");
            string configPath = Path.Combine(directory.Path, "user.config");
            Settings values = OpenPersistedSettings(directory.Path);
            PlaybackPlayerKind kind = Enum.Parse<PlaybackPlayerKind>(kindName);
            values.UsePlayeruBMplay = kind == PlaybackPlayerKind.Ubmplay;
            values.UsePlayerBMIIDXView = kind == PlaybackPlayerKind.BmiIdxView;
            values.UsePlayerLR2body = kind == PlaybackPlayerKind.Lr2;
            values.uBMplayPath = Path.Combine(directory.Path, "uBMplay.exe");
            values.BMIIDXViewPath = Path.Combine(directory.Path, "BMIIDXView2015.exe");
            values.LR2RootPath = directory.Path;
            values.Save();
            var document = XDocument.Load(configPath);
            document.Descendants("setting").Where(setting => (string?)setting.Attribute("name")
                is nameof(Settings.ExternalPlaybackPlayer) or nameof(Settings.MbmplayExecutablePath) or nameof(Settings.MbmplayArguments)
                or nameof(Settings.MbmplayPlaysBmson) or nameof(Settings.CustomPlaybackExecutablePath) or nameof(Settings.CustomPlaybackArguments)).Remove();
            document.Save(configPath);

            Settings reloaded = TestSettingsFactory.OpenSettings(configPath);
            using var harness = SettingsDialogHarness.Create(reloaded);
            Assert.AreEqual(kind == PlaybackPlayerKind.Internal, harness.Dialog.UseInternalPlayer);
            Assert.AreEqual(kind == PlaybackPlayerKind.Ubmplay, harness.Dialog.UsePlayeruBMplay);
            Assert.AreEqual(kind == PlaybackPlayerKind.BmiIdxView, harness.Dialog.UsePlayerBMIIDXView);
            Assert.AreEqual(kind == PlaybackPlayerKind.Lr2, harness.Dialog.UsePlayerLR2body);
            Assert.IsFalse(harness.Dialog.UsePlayerMbmplay);
            Assert.IsFalse(harness.Dialog.UseCustomPlaybackPlayer);
            Assert.AreEqual(values.uBMplayPath, harness.Dialog.uBMplayPath);
            Assert.AreEqual(values.BMIIDXViewPath, harness.Dialog.BMIIDXViewPath);
            Assert.AreEqual(kind, StartupSettingsSnapshot.CreateCurrent(reloaded).PlaybackPlayer);
            return Task.CompletedTask;
        }, nameof(ExternalPlayerSettings_RestoresLegacySelectionFromOldXml));
    }

    /// <summary>複数カテゴリの未確定候補を持った通常項目保存から、実XML・標準composition・次回音声要求へ候補が漏れないことを確認します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public void OrdinaryConfirmationDoesNotPublishOtherSectionCandidates()
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "confirmed-settings");
            Settings values = OpenPersistedSettings(directory.Path);
            values.PlayerDevice = "missing-device"; values.PlayerDeviceName = "Missing device"; values.Save();
            string configPath = Path.Combine(directory.Path, "user.config");
            var failures = new List<Exception>();
            var composition = new ApplicationComposition(runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(), settingsEditSession: new SettingsEditSession(values),
                reportSettingsApplyFailure: failures.Add, audioDeviceCatalog: new TestAudioDeviceCatalog(),
                uiScheduler: new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                applicationLifetime: TestApplicationContext.CreateLifetime(), cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                dialogService: UndeclaredDialogs.Create());
            using var harness = SettingsDialogHarness.Create(values, composition: composition);
            SampleRate oldRate = values.PlayerSampleRate;
            // 利用不能な出力先の組は、通常保存から確定しません。
            harness.Dialog.PlayerBufferSize = float.NaN;
            harness.Dialog.PlayerSampleRate = SampleRate.SAMPLE_RATE_48000Hz;
            harness.Dialog.EnableBeatorajaBmtOutput = true;
            harness.Dialog.UseExternalPanelImage = true;
            harness.Dialog.UsePlayeruBMplay = true;
            harness.Dialog.BeatorajaRootPath = Path.Combine(directory.Path, "unconfirmed");
            harness.Dialog.StartupSortCachePrewarmPriority = 3;
            harness.Dialog.RequireCompleteUsedResourcesForAutoInstall = true;
            Assert.AreEqual(oldRate, new SettingsPlayerSettingsGateway(() => values).CaptureSnapshot().PlayerSampleRate);
            Assert.IsTrue(await values.Deferred.FlushAsync());
            Settings fresh = TestSettingsFactory.OpenSettings(configPath);
            Assert.AreEqual(3, fresh.StartupSortCachePrewarmPriority);
            Assert.IsTrue(fresh.RequireCompleteUsedResourcesForAutoInstall);
            Assert.IsFalse(fresh.EnableBeatorajaBmtOutput);
            Assert.IsFalse(fresh.UseExternalPanelImage);
            Assert.IsFalse(fresh.UsePlayeruBMplay);
            Assert.AreEqual(string.Empty, composition.StartupSettingsProvider().BeatorajaRootPath);
            Assert.IsFalse(composition.BeatorajaBmtOptionsProvider().EnableBeatorajaBmtOutput);
            Assert.IsTrue(composition.BmsLibraryOptionsProvider().RequireCompleteUsedResourcesForAutoInstall);
            Assert.AreEqual(0, harness.State.InitializeCount);
            Assert.AreEqual(0, harness.State.FileDiffReloadCount);
            Assert.AreEqual(0, failures.Count);
        }, nameof(OrdinaryConfirmationDoesNotPublishOtherSectionCandidates));
    }

    /// <summary>
    /// 自動新規インストールの最低音源充足率は、範囲外の保存値を丸めず警告し、null・範囲外の入力では保存値を変えません。
    /// 有効値(90～100の1%刻み)を選ぶと実ファイルへ保存して警告が消え、導入先の自動設定の閾値には影響しません。
    /// </summary>
    [TestMethod]
    [DoNotParallelize]
    public void AutoNewInstallMinAudioHealth_KeepsSavedValueForInvalidInputAndClearsWarningOnValidSelection()
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "auto-new-install-min-audio");
            Settings values = OpenPersistedSettings(directory.Path);
            values.AutoNewInstallMinAudioHealth = 101;
            values.Save();
            string configPath = Path.Combine(directory.Path, "user.config");
            using var harness = SettingsDialogHarness.Create(values);
            CollectionAssert.AreEqual(Enumerable.Range(90, 11).ToArray(), harness.Dialog.InstallDestinationAutoApplyMinAudioHealthOptions.Select(option => option.Key).ToArray());
            string warning = string.Format(Resources.Details_auto_new_install_min_audio_health_invalid, 101);
            Assert.AreEqual(warning, harness.Dialog.AutoNewInstallMinAudioHealthWarning);
            int destinationThreshold = values.InstallDestinationAutoApplyMinAudioHealth;

            harness.Dialog.AutoNewInstallMinAudioHealth = null;
            harness.Dialog.AutoNewInstallMinAudioHealth = 89;
            harness.Dialog.AutoNewInstallMinAudioHealth = 101;
            Assert.AreEqual(101, values.AutoNewInstallMinAudioHealth);
            Assert.AreEqual(101, TestSettingsFactory.OpenSettings(configPath).AutoNewInstallMinAudioHealth);
            Assert.AreEqual(warning, harness.Dialog.AutoNewInstallMinAudioHealthWarning);

            harness.Dialog.AutoNewInstallMinAudioHealth = 95;
            Assert.AreEqual(95, values.AutoNewInstallMinAudioHealth);
            Assert.AreEqual(95, TestSettingsFactory.OpenSettings(configPath).AutoNewInstallMinAudioHealth);
            Assert.AreEqual(string.Empty, harness.Dialog.AutoNewInstallMinAudioHealthWarning);
            Assert.AreEqual(destinationThreshold, TestSettingsFactory.OpenSettings(configPath).InstallDestinationAutoApplyMinAudioHealth);
            await Task.CompletedTask;
        }, nameof(AutoNewInstallMinAudioHealth_KeepsSavedValueForInvalidInputAndClearsWarningOnValidSelection));
    }

    /// <summary>外部encoderが利用不能でも保存済みMP3を表示し、別形式の拒否では確定値を保ち、明示WAVEだけを保存して他カテゴリの候補を保持します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public void RecordingEncoderSelection_PreservesUnavailableSavedFormatAndCommitsExplicitWaveOnly()
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "recording-encoder");
            Settings values = OpenPersistedSettings(directory.Path);
            values.Encoder = EncoderType.MP3_LAME;
            values.Save();
            string configPath = Path.Combine(directory.Path, "user.config");
            byte[] savedMp3 = File.ReadAllBytes(configPath);
            var dialogs = new RecordingDialogService { MessageResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK) };
            using var harness = SettingsDialogHarness.Create(values, dialogs: dialogs, audioDeviceCatalog: new WaveOnlyAudioDeviceCatalog());
            var gateway = new SettingsAudioGateway(() => values);
            harness.Dialog.EnableBeatorajaBmtOutput = true;

            Assert.AreEqual((int)EncoderType.MP3_LAME, harness.Dialog.EncoderIndex, "利用不能でも表示は保存済み形式です。");
            Assert.AreEqual(EncoderType.MP3_LAME, SelectedChartAudioConversionSettingsSnapshot.CreateCurrent(gateway.CaptureEncodingSettings()).Encoder);
            CollectionAssert.AreEqual(savedMp3, File.ReadAllBytes(configPath), "初期化と読取りは保存しません。");

            harness.Dialog.EncoderIndex = (int)EncoderType.AAC_NERO;
            Assert.AreEqual(1, dialogs.MessageCount);
            Assert.AreEqual(string.Format(CultureInfo.CurrentCulture, Resources.Warn_EncoderExecutableNotFoundFormat, EncoderType.AAC_NERO.GetEncoderFileName()), dialogs.LastMessageText);
            Assert.AreEqual((int)EncoderType.MP3_LAME, harness.Dialog.EncoderIndex);
            Assert.AreEqual(EncoderType.MP3_LAME, values.Encoder);
            Assert.AreEqual(EncoderType.MP3_LAME, TestSettingsFactory.OpenSettings(configPath).Encoder);
            Assert.AreEqual(EncoderType.MP3_LAME, SelectedChartAudioConversionSettingsSnapshot.CreateCurrent(gateway.CaptureEncodingSettings()).Encoder);
            CollectionAssert.AreEqual(savedMp3, File.ReadAllBytes(configPath), "拒否した形式と暗黙のWAVEを保存しません。");

            harness.Dialog.EncoderIndex = (int)EncoderType.WAVE;
            Assert.AreEqual(EncoderType.WAVE, values.Encoder);
            Assert.AreEqual((int)EncoderType.WAVE, harness.Dialog.EncoderIndex);
            Assert.AreEqual(EncoderType.WAVE, SelectedChartAudioConversionSettingsSnapshot.CreateCurrent(gateway.CaptureEncodingSettings()).Encoder);
            Assert.AreEqual(EncoderType.MP3_LAME, TestSettingsFactory.OpenSettings(configPath).Encoder);
            Assert.IsTrue(await values.Deferred.FlushAsync());
            Settings fresh = TestSettingsFactory.OpenSettings(configPath);
            Assert.AreEqual(EncoderType.WAVE, fresh.Encoder);
            Assert.IsFalse(fresh.EnableBeatorajaBmtOutput, "録音形式の保存へ別カテゴリの候補を便乗させません。");
            Assert.IsTrue(harness.Dialog.EnableBeatorajaBmtOutput, "別カテゴリの候補は画面で保持します。");
            Assert.AreEqual(1, dialogs.MessageCount);
        }, nameof(RecordingEncoderSelection_PreservesUnavailableSavedFormatAndCommitsExplicitWaveOnly));
    }

    /// <summary>重要な確認設定の保存に失敗すると旧値を保ち、別の重要設定の確定や通常設定の遅延保存に失敗候補を含めません。</summary>
    [TestMethod]
    [DoNotParallelize]
    public void ImportantSaveFailureKeepsPreviousValueAndDoesNotAffectDeferredSave()
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "ordinary-save-failure");
            Settings values = OpenPersistedSettings(directory.Path);
            string configPath = Path.Combine(directory.Path, "user.config");
            var failures = new List<Exception>();
            using var harness = SettingsDialogHarness.Create(values, reportApplyFailure: failures.Add);
            harness.Dialog.StartupSortCachePrewarmPriority = 3;
            bool previous = values.ShowDiffBMSInstallConfirmMsg;
            using (File.Open(configPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            { harness.Dialog.ShowDiffBMSInstallConfirmMsg = !previous; }
            Assert.AreEqual(1, failures.Count);
            Assert.AreEqual(previous, harness.Dialog.ShowDiffBMSInstallConfirmMsg);
            Assert.AreEqual(previous, values.ShowDiffBMSInstallConfirmMsg);
            harness.Dialog.ShowNewPackageInstallConfirmMsg = false;
            Settings fresh = TestSettingsFactory.OpenSettings(configPath);
            Assert.AreNotEqual(3, fresh.StartupSortCachePrewarmPriority, "重要設定の確定へ未保存の通常設定を含めません。");
            Assert.AreEqual(previous, fresh.ShowDiffBMSInstallConfirmMsg);
            Assert.IsFalse(fresh.ShowNewPackageInstallConfirmMsg);
            Assert.IsTrue(await values.Deferred.FlushAsync());
            fresh = TestSettingsFactory.OpenSettings(configPath);
            Assert.AreEqual(3, fresh.StartupSortCachePrewarmPriority);
            Assert.AreEqual(previous, fresh.ShowDiffBMSInstallConfirmMsg);
            Assert.IsFalse(fresh.ShowNewPackageInstallConfirmMsg);
            harness.Dialog.ShowDiffBMSInstallConfirmMsg = !previous;
            Assert.AreEqual(!previous, TestSettingsFactory.OpenSettings(configPath).ShowDiffBMSInstallConfirmMsg);
        }, nameof(ImportantSaveFailureKeepsPreviousValueAndDoesNotAffectDeferredSave));
    }

    /// <summary>保存後の差分失敗を通知して終端し、次の別入力は保存から処理します。configロック下で旧保存を流用する再試行を検出します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public void BmsConfirmation_FileDiffFailureAllowsLatestInputResave()
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "bms-runtime-resave");
            Settings values = OpenPersistedSettings(directory.Path);
            string configPath = Path.Combine(directory.Path, "user.config");
            var failures = new List<Exception>();
            using var harness = SettingsDialogHarness.Create(values, activeLibraryProfile: true, reportApplyFailure: failures.Add);
            string added = Directory.CreateDirectory(Path.Combine(directory.Path, "added")).FullName;
            string latest = Directory.CreateDirectory(Path.Combine(directory.Path, "latest")).FullName;
            var failure = new IOException("controlled settings continuation failure");
            harness.State.ReloadFileDiffHandler = () => Task.FromException(failure);
            await harness.Dialog.AddBmsSearchRootPathsAsync([added]);
            await harness.Dialog.CommitBmsRootsAsync();
            Assert.AreSame(failure, failures.Single());
            CollectionAssert.Contains(StandaloneBmsRootPathSettings.Deserialize(TestSettingsFactory.OpenSettings(configPath).StandaloneBmsRootPaths).ToArray(), added);
            CollectionAssert.Contains(harness.Dialog.ConfirmedBMSDirectories.ToArray(), added);
            harness.Dialog.ShowNewPackageInstallConfirmMsg = false;
            harness.State.ReloadFileDiffHandler = null;
            await harness.Dialog.AddBmsSearchRootPathsAsync([latest]);
            foreach (string root in harness.Dialog.AvailableBMSDirectories.Where(root => root != latest).ToArray())
            { await harness.Dialog.RemoveBmsSearchRootPathAsync(root); }
            harness.Dialog.ReplacementBmsInstallDir = latest;
            using (File.Open(configPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            { await harness.Dialog.CommitBmsRootsAsync(); }
            Assert.AreEqual(2, failures.Count, "前回の保存成立を流用せず、今回のconfig保存失敗を通知します。");
            Assert.AreEqual(1, harness.State.FileDiffReloadCount);
            CollectionAssert.DoesNotContain(harness.Dialog.ConfirmedBMSDirectories.ToArray(), latest);
            await harness.Dialog.CommitBmsRootsAsync();
            Assert.AreEqual(2, failures.Count, string.Join(Environment.NewLine, failures));
            Assert.AreEqual(2, harness.State.FileDiffReloadCount);
            CollectionAssert.AreEqual(new[] { latest }, harness.Dialog.ConfirmedBMSDirectories.ToArray());
            Assert.AreEqual(latest, TestSettingsFactory.OpenSettings(configPath).BMSInstallDir);
            Assert.IsFalse(TestSettingsFactory.OpenSettings(configPath).ShowNewPackageInstallConfirmMsg);
        }, nameof(BmsConfirmation_FileDiffFailureAllowsLatestInputResave));
    }

    /// <summary>無関係なライブラリ処理中も既存の画面編集可否に従ってBMS候補を追加・削除できます。実確定の拒否と、解放だけでは保存しない境界を確認します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public void BmsCandidateEditing_DuringLibraryProcessingDoesNotAcquireOrSave()
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "bms-candidate-library-processing");
            Settings values = OpenPersistedSettings(directory.Path);
            string oldRoot = values.BMSInstallDir;
            string added = Directory.CreateDirectory(Path.Combine(directory.Path, "Added")).FullName;
            using var harness = SettingsDialogHarness.Create(values, activeLibraryProfile: true);
            byte[] before = File.ReadAllBytes(Path.Combine(directory.Path, "user.config"));
            harness.State.IsLibraryOperationInProgress = true;
            Assert.IsTrue(harness.Dialog.IsBmsSearchRootEditorEnabled);
            await harness.Dialog.AddBmsSearchRootPathsAsync([added]);
            await harness.Dialog.RemoveBmsSearchRootPathAsync(oldRoot);
            CollectionAssert.AreEqual(new[] { added }, harness.Dialog.AvailableBMSDirectories);
            harness.Dialog.ReplacementBmsInstallDir = added;
            await harness.Dialog.CommitBmsRootsAsync();
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Path.Combine(directory.Path, "user.config")));
            Assert.AreEqual(0, harness.State.FileDiffReloadCount);
            harness.State.IsLibraryOperationInProgress = false;
            await Task.CompletedTask;
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Path.Combine(directory.Path, "user.config")));
            Assert.AreEqual(0, harness.State.FileDiffReloadCount);
        }, nameof(BmsCandidateEditing_DuringLibraryProcessingDoesNotAcquireOrSave));
    }

    /// <summary>
    /// 確定導入先が未設定または確定BMS一覧にない（新規）状態で、BMS候補が確定BMS一覧と同じ間は導入先の欄を出さず、異なる間だけ出し、
    /// 候補がちょうど1件なら保存せずに事前選択し、2件同時の追加では事前選択せず選ぶまで確定できず、選択した値は2件以上でも候補に残る間は保持し、
    /// 選んだ候補を削除すると残った1件を事前選択し、取消で候補と選択を確定値へ戻し、確定で選んだ値を保存して欄が消えることを確認します。
    /// 確定BMS一覧にない導入先と同じ場所を候補へ追加した場合は「不要」で欄を出さず確定できます。スタンドアロンとLR2（解決可能・登録なし）の両方で確認します。
    /// </summary>
    /// <remarks>事前選択の保存、2件以上での誤った事前選択・上書き、取消後の選択の残留、候補が同じ間の欄の表示、「不要」で欄を出す誤り、選ぶまでの確定可否の誤りを検出します。</remarks>
    [TestMethod]
    [DataRow("standalone", "empty")]
    [DataRow("standalone", "outside")]
    [DataRow("lr2", "outside")]
    public void NewInstallDestination_FollowsCandidateStatePreselectsSingleCandidateAndSavesOnlyOnConfirmation(string mode, string installKind)
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "new-install-destination");
            bool lr2 = mode == "lr2";
            string settingsPath = Path.Combine(directory.Path, "user.config");
            string outside = Directory.CreateDirectory(Path.Combine(directory.Path, "Outside")).FullName;
            Settings values;
            string oldRoot = string.Empty;
            if (lr2)
            {
                values = SettingsMediaTestFixture.CreateValidCustomFolderSettings(Path.Combine(directory.Path, "lr2"), [], TestSettingsFactory.OpenSettings(settingsPath));
                var document = XDocument.Load(values.LR2ConfigXmlPath);
                document.Root!.Element("jukebox")!.Elements("path").Remove();
                document.Save(values.LR2ConfigXmlPath);
            }
            else
            {
                values = OpenPersistedSettings(directory.Path);
                oldRoot = values.StandaloneBmsRootPaths;
            }
            values.BMSInstallDir = installKind == "empty" ? string.Empty : outside;
            values.Save();
            string a = Directory.CreateDirectory(Path.Combine(directory.Path, "A")).FullName;
            string b = Directory.CreateDirectory(Path.Combine(directory.Path, "B")).FullName;
            using var harness = SettingsDialogHarness.Create(values);
            SettingsDialogViewModel dialog = harness.Dialog;
            Assert.IsTrue(dialog.RequiresReplacementBmsInstallDir);
            Assert.IsFalse(dialog.IsBmsInstallDirReplacement, "確定BMS一覧にない導入先は削除対象にしません。");
            Assert.IsFalse(dialog.IsBmsInstallDirFieldVisible, "候補が確定BMS一覧と同じ間は導入先の欄を出しません。");
            byte[] before = File.ReadAllBytes(settingsPath);

            if (!lr2)
            {
                await dialog.RemoveBmsSearchRootPathAsync(oldRoot);
                Assert.IsTrue(dialog.IsNewBmsInstallDir);
                Assert.IsNull(dialog.ReplacementBmsInstallDir);
                Assert.AreEqual(Resources.Settings_replacement_install_empty, dialog.ReplacementBmsInstallDirValidationMessage, "候補が0件ならBMSディレクトリの追加または取消を案内します。");
                Assert.AreEqual("Warning", dialog.ReplacementBmsInstallDirValidationStatus);
                Assert.IsFalse(dialog.CanConfirmBmsRoots);
                dialog.CancelBmsRoots();
            }

            // 候補がちょうど1件なら、保存せずに表示上だけ事前選択します。
            if (!lr2) { await dialog.RemoveBmsSearchRootPathAsync(oldRoot); }
            await dialog.AddBmsSearchRootPathsAsync([a]);
            Assert.IsTrue(dialog.IsNewBmsInstallDir);
            Assert.IsTrue(dialog.IsBmsInstallDirFieldVisible);
            Assert.AreEqual(a, dialog.ReplacementBmsInstallDir);
            Assert.AreEqual(string.Empty, dialog.ReplacementBmsInstallDirValidationMessage);
            Assert.IsTrue(dialog.CanConfirmBmsRoots);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(settingsPath), "事前選択は確定ボタンまで保存しません。");

            // 2件になっても、選択が候補に残る間は保持します。
            await dialog.AddBmsSearchRootPathsAsync([b]);
            Assert.AreEqual(a, dialog.ReplacementBmsInstallDir);

            // 取消で候補と選択が確定値へ戻り、欄が消えます。
            dialog.CancelBmsRoots();
            Assert.IsNull(dialog.ReplacementBmsInstallDir);
            Assert.IsFalse(dialog.IsBmsInstallDirFieldVisible);
            CollectionAssert.AreEqual(lr2 ? Array.Empty<string>() : [oldRoot], dialog.AvailableBMSDirectories);

            // 2件同時の追加では事前選択せず、選ぶまで確定できません。
            if (!lr2) { await dialog.RemoveBmsSearchRootPathAsync(oldRoot); }
            await dialog.AddBmsSearchRootPathsAsync([a, b]);
            Assert.IsNull(dialog.ReplacementBmsInstallDir);
            Assert.AreEqual(Resources.Error_InstallDirNotSelected, dialog.ReplacementBmsInstallDirValidationMessage);
            Assert.AreEqual("Warning", dialog.ReplacementBmsInstallDirValidationStatus);
            Assert.IsFalse(dialog.CanConfirmBmsRoots);
            dialog.ReplacementBmsInstallDir = a;
            Assert.IsTrue(dialog.CanConfirmBmsRoots);

            // 選んだ候補を削除すると、残った1件を事前選択します。
            await dialog.RemoveBmsSearchRootPathAsync(a);
            Assert.AreEqual(b, dialog.ReplacementBmsInstallDir);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(settingsPath));

            // 確定で選んだ値を保存し、欄が消えます。
            await dialog.CommitBmsRootsAsync();
            Assert.AreEqual(b, TestSettingsFactory.OpenSettings(settingsPath).BMSInstallDir);
            Assert.IsFalse(dialog.IsBmsInstallDirFieldVisible);
            Assert.IsNull(dialog.ReplacementBmsInstallDir);

            if (installKind == "outside" && !lr2)
            {
                // 確定BMS一覧にない導入先と同じ場所を候補へ追加した場合は、導入先が候補に含まれるため「不要」です。
                values.BMSInstallDir = outside;
                dialog.CancelBmsRoots();
                await dialog.AddBmsSearchRootPathsAsync([outside]);
                Assert.IsFalse(dialog.RequiresReplacementBmsInstallDir);
                Assert.IsFalse(dialog.IsBmsInstallDirFieldVisible);
                Assert.IsTrue(dialog.CanConfirmBmsRoots);
            }
        }, nameof(NewInstallDestination_FollowsCandidateStatePreselectsSingleCandidateAndSavesOnlyOnConfirmation));
    }

    /// <summary>
    /// 追加と解除の最終一覧を一度保存し、導入先を外す場合は明示代替を必要とします。成功後は候補を解消し、同値の明示確定でも再保存・必要再読込みを行います。明示代替なしの確定の拒否では通知がちょうど一件（導入先の選択を求める文言と見出し）出て、成功した確定では通知も確認も増えません。
    /// 選んだ明示代替をBMS候補から削除すると選択なしになり、候補を確定BMS一覧へ戻した状態では取消の可否も候補の破棄確認も成立せず、再び置換にしても外れた選択は復活しません。
    /// 外した導入先を候補へ戻して選び直しが不要になった場合も選択を捨て、もう一度外しても以前の選択を再表示しません。
    /// </summary>
    /// <remarks>候補に無い古い選択や、選び直しが不要になった後の選択が内部に残り、確定値と同じ状態を未確定の変更として扱う誤りや、以前の選択を再表示する誤りを検出します。</remarks>
    [TestMethod]
    [DoNotParallelize]
    public void BmsRootConfirmationUsesFinalListAndExplicitInstallReplacement()
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "bms-root-final");
            Settings values = OpenPersistedSettings(directory.Path);
            string oldRoot = values.BMSInstallDir;
            string newRoot = Directory.CreateDirectory(Path.Combine(directory.Path, "new-library")).FullName;
            string transient = Directory.CreateDirectory(Path.Combine(directory.Path, "transient")).FullName;
            var dialogs = new RecordingDialogService();
            using var harness = SettingsDialogHarness.Create(values, activeLibraryProfile: true, dialogs: dialogs);
            harness.Dialog.AddBmsSearchRootPathsAsync([newRoot, transient]).GetAwaiter().GetResult();
            harness.Dialog.RemoveBmsSearchRootPathAsync(transient).GetAwaiter().GetResult();
            await harness.Dialog.CommitBmsRootsAsync();
            int initialReloads = harness.State.FileDiffReloadCount;
            byte[] confirmed = File.ReadAllBytes(Path.Combine(directory.Path, "user.config"));
            string[] confirmedRoots = harness.Dialog.AvailableBMSDirectories.ToArray();
            Assert.IsFalse(harness.Dialog.CanCancelBmsRoots);
            harness.Dialog.RemoveBmsSearchRootPathAsync(oldRoot).GetAwaiter().GetResult();
            byte[] before = File.ReadAllBytes(Path.Combine(directory.Path, "user.config"));
            Assert.AreEqual(0, dialogs.MessageCount, "ここまでの確定と候補の編集は通知を出しません。");
            await harness.Dialog.CommitBmsRootsAsync();
            CollectionAssert.AreEqual(before, File.ReadAllBytes(Path.Combine(directory.Path, "user.config")));
            Assert.AreEqual(initialReloads, harness.State.FileDiffReloadCount);
            // 導入先を外した一覧は明示代替がないため、保存せず導入先の選択を求める通知を一件だけ出します。
            Assert.AreEqual(1, dialogs.MessageCount);
            Assert.AreEqual(Resources.Error_InvalidBmsInstallDir, dialogs.LastMessageText);
            Assert.AreEqual(Resources.Error, dialogs.LastMessageCaption);
            // 置換（確定導入先が確定BMS一覧にある）では、候補が1件でも事前選択しません。
            Assert.IsTrue(harness.Dialog.IsBmsInstallDirReplacement);
            Assert.IsFalse(harness.Dialog.IsNewBmsInstallDir);
            CollectionAssert.AreEqual(new[] { newRoot }, harness.Dialog.AvailableBMSDirectories);
            Assert.IsNull(harness.Dialog.ReplacementBmsInstallDir);
            harness.Dialog.ReplacementBmsInstallDir = newRoot;
            CollectionAssert.AreEqual(confirmed, File.ReadAllBytes(Path.Combine(directory.Path, "user.config")));
            Assert.AreEqual(oldRoot, values.BMSInstallDir);
            Assert.AreEqual(string.Empty, harness.Dialog.ReplacementBmsInstallDirValidationMessage);
            await harness.Dialog.RemoveBmsSearchRootPathAsync(newRoot);
            Assert.AreEqual(Resources.Settings_replacement_install_empty, harness.Dialog.ReplacementBmsInstallDirValidationMessage);
            Assert.IsFalse(harness.Dialog.CanConfirmBmsRoots);
            // 選んだ導入先がBMS候補から外れたら選択なしとして扱い、候補に無い古い値を内部に残しません。
            Assert.IsNull(harness.Dialog.ReplacementBmsInstallDir);
            // 候補を確定BMS一覧と同じ並びへ戻すと、取消できる変更も候補の破棄確認もありません。
            await harness.Dialog.AddBmsSearchRootPathsAsync(confirmedRoots);
            CollectionAssert.AreEqual(confirmedRoots, harness.Dialog.AvailableBMSDirectories);
            Assert.IsFalse(harness.Dialog.RequiresReplacementBmsInstallDir);
            Assert.IsNull(harness.Dialog.ReplacementBmsInstallDir);
            Assert.IsFalse(harness.Dialog.CanCancelBmsRoots, "BMS候補も導入先の選択も確定値と同じなら取消できる変更はありません。");
            Assert.IsFalse(harness.Dialog.RequiresBmsInstallDirectoryConfirmation, "BMS候補も導入先の選択も確定値と同じなら破棄を確認する候補はありません。");
            // 再び置換の状態にしても、外れた候補の選択は復活しません。
            await harness.Dialog.RemoveBmsSearchRootPathAsync(oldRoot);
            Assert.IsTrue(harness.Dialog.IsBmsInstallDirReplacement);
            Assert.IsNull(harness.Dialog.ReplacementBmsInstallDir);
            Assert.AreEqual(Resources.Settings_replacement_install_required, harness.Dialog.ReplacementBmsInstallDirValidationMessage);
            harness.Dialog.CancelBmsRoots();
            CollectionAssert.AreEquivalent(new[] { oldRoot, newRoot }, harness.Dialog.AvailableBMSDirectories.ToArray());
            Assert.IsFalse(harness.Dialog.RequiresReplacementBmsInstallDir);
            await harness.Dialog.RemoveBmsSearchRootPathAsync(newRoot);
            Assert.IsFalse(harness.Dialog.RequiresReplacementBmsInstallDir);
            harness.Dialog.CancelBmsRoots();
            await harness.Dialog.RemoveBmsSearchRootPathAsync(oldRoot);
            harness.Dialog.ReplacementBmsInstallDir = newRoot;
            // 外した導入先を候補へ戻して選び直しが不要になったら、置換で選んだ値を捨て、もう一度外しても以前の選択を再表示しません。
            await harness.Dialog.AddBmsSearchRootPathsAsync([oldRoot]);
            Assert.IsFalse(harness.Dialog.RequiresReplacementBmsInstallDir);
            Assert.IsNull(harness.Dialog.ReplacementBmsInstallDir);
            await harness.Dialog.RemoveBmsSearchRootPathAsync(oldRoot);
            Assert.IsTrue(harness.Dialog.IsBmsInstallDirReplacement);
            Assert.IsNull(harness.Dialog.ReplacementBmsInstallDir, "選び直しが不要になった時点の選択を再表示しません。");
            Assert.IsFalse(harness.Dialog.CanConfirmBmsRoots);
            harness.Dialog.ReplacementBmsInstallDir = newRoot;
            await harness.Dialog.CommitBmsRootsAsync();
            Settings fresh = TestSettingsFactory.OpenSettings(Path.Combine(directory.Path, "user.config"));
            Assert.AreEqual(newRoot, fresh.BMSInstallDir);
            CollectionAssert.AreEqual(new[] { newRoot }, StandaloneBmsRootPathSettings.Deserialize(fresh.StandaloneBmsRootPaths).ToArray());
            Assert.AreEqual(initialReloads + 1, harness.State.FileDiffReloadCount);
            // 差分要求へ渡す最終範囲は確定後の一覧だけです。旧rootと途中で外した候補を含めません。
            CollectionAssert.AreEqual(new[] { newRoot }, harness.State.LastSearchRoots!.Roots.ToArray());
            Assert.IsTrue(harness.Dialog.CanConfirmBmsRoots);
            Assert.IsFalse(harness.Dialog.CanCancelBmsRoots);
            await harness.Dialog.CommitBmsRootsAsync();
            Assert.AreEqual(initialReloads + 2, harness.State.FileDiffReloadCount);
            Assert.AreEqual(1, dialogs.MessageCount, "成功した確定は追加の通知を出しません。");
            Assert.AreEqual(0, dialogs.ConfirmationCount);
            InstallServiceComponentTestSupport.WithTemporarySongDb((songDbPath, installScope) =>
            {
                string source = Directory.CreateDirectory(Path.Combine(installScope, "Package")).FullName;
                string chartPath = Path.Combine(source, "chart.bms");
                File.WriteAllText(chartPath, "#TITLE ReplacementDestination\n");
                var package = ChartPackage.FromChartEntries([PackageChartEntry.FromPath(chartPath)]); package.path = source;
                var library = new TestBmsLibrary(new ApplicationDatabaseScope(), songDbPath, null, null, new InstallServiceComponentTestSupport.RealFileMutationService(),
                    new FileDbReportRecordingDialogs(), new TestUiScheduler(() => null), () => BmsLibraryOptionsSnapshot.CreateCurrent(fresh), settings: fresh)
                { BmsCharts = [], BmsonCharts = [], ChartPackagesPending = [package], ChartPackagesInstalled = [] };
                try
                {
                    library.ForceInstallPendingPackages([package], approveNormalInstallOverride: true, notices: new LibraryOperationNotices());
                    ChartFile installed = library.BmsCharts.Single();
                    Assert.IsTrue(installed.Path.StartsWith(newRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
                    Assert.IsTrue(File.Exists(installed.Path));
                    Assert.IsFalse(installed.Path.StartsWith(oldRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
                }
                finally { library.RequestShutdown("settings-replacement-install"); }
            });
        }, nameof(BmsRootConfirmationUsesFinalListAndExplicitInstallReplacement));
    }

    /// <summary>既存workspace準備待ち中の閉鎖・再表示が今回のBMS一覧と明示代替導入先を失わせず、捕捉入力だけを保存します。成功後の同値明示確定も新要求として再保存し、無関係な候補を保ちます。</summary>
    [TestMethod]
    [DoNotParallelize]
    public void BmsConfirmation_CapturesRootsAndReplacementBeforeCloseDuringPreparation()
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "bms-close-confirmation");
            Settings values = OpenPersistedSettings(directory.Path);
            string original = values.BMSInstallDir;
            string target = Directory.CreateDirectory(Path.Combine(directory.Path, "target")).FullName;
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var failures = new List<Exception>();
            using var harness = SettingsDialogHarness.Create(values, activeLibraryProfile: true, reportApplyFailure: failures.Add);
            harness.Workspace.BeforeOperationAsync = () => { entered.TrySetResult(); return release.Task; };
            SettingsDialogViewModel dialog = harness.Dialog;
            dialog.SetPresentationActive(true);
            await dialog.AddBmsSearchRootPathsAsync([target]);
            await dialog.RemoveBmsSearchRootPathAsync(original);
            dialog.ReplacementBmsInstallDir = target;
            dialog.EnableBeatorajaBmtOutput = true;
            Task operation = dialog.CommitBmsRootsAsync();
            try
            {
                await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, operation, "settings preparation entered");
                Task terminal = dialog.SettingsOperationCompletionTask;
                Assert.IsTrue(dialog.IsEditCancellationEnabled);
                dialog.CloseCommand.Execute();
                dialog.SetPresentationActive(false);
                dialog.SetPresentationActive(true);
                CollectionAssert.AreEqual(new[] { original }, dialog.AvailableBMSDirectories.ToArray());
                Assert.IsNull(dialog.ReplacementBmsInstallDir);
                Assert.IsFalse(dialog.EnableBeatorajaBmtOutput);
                Assert.AreSame(terminal, dialog.SettingsOperationCompletionTask);
                Assert.IsFalse(terminal.IsCompleted);
                dialog.StartupSortCachePrewarmPriority = 3;
                dialog.UseExternalPanelImage = true;
                Assert.AreEqual(0, harness.State.FileDiffReloadCount);
                release.TrySetResult();
                await operation;
                Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
                Assert.AreEqual(target, values.BMSInstallDir);
                CollectionAssert.AreEqual(new[] { target }, StandaloneBmsRootPathSettings.Deserialize(values.StandaloneBmsRootPaths).ToArray());
                Assert.AreEqual(1, harness.State.FileDiffReloadCount);
                Assert.IsTrue(await values.Deferred.FlushAsync());
                Assert.AreEqual(3, TestSettingsFactory.OpenSettings(Path.Combine(directory.Path, "user.config")).StartupSortCachePrewarmPriority);
                CollectionAssert.AreEqual(new[] { target }, dialog.AvailableBMSDirectories.ToArray(), "保存前に再表示しても、保存成功後の候補は最新確定一覧に揃います。");
                Assert.IsFalse(dialog.CanCancelBmsRoots);
                Assert.IsTrue(dialog.CanConfirmBmsRoots);
                Assert.IsTrue(dialog.UseExternalPanelImage, "保存対象外の未成立画像候補を全初期化しません。");
                await dialog.CommitBmsRootsAsync();
                Assert.AreEqual(2, harness.State.FileDiffReloadCount, "明示再確定は最新の捕捉一覧で再保存し、旧候補へ戻しません。");
            }
            finally { release.TrySetResult(); await operation; }
        }, nameof(BmsConfirmation_CapturesRootsAndReplacementBeforeCloseDuringPreparation));
    }

    /// <summary>保存前の準備中に通常閉鎖・再表示した各欄は、捕捉入力の保存採用時に自分の候補だけを確定値へ揃えます。後段失敗でも旧候補へ戻さず、無関係な未成立画像候補を保持します。</summary>
    [TestMethod]
    [DataRow("score", false)]
    [DataRow("score", true)]
    [DataRow("bmt", false)]
    [DataRow("bmt", true)]
    [DataRow("root", false)]
    [DataRow("output", false)]
    [DoNotParallelize]
    public void SectionConfirmation_PreparationReopenAdoptsOnlySavedSection(string section, bool failContinuation)
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "section-preparation-reopen");
            Settings values = OpenPersistedSettings(directory.Path);
            string root = CreateBeatorajaRoot(directory.Path, "saved");
            string nextRoot = CreateBeatorajaRoot(directory.Path, "next");
            string nextScore = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "player", "next-player")).FullName, "score.db");
            File.WriteAllBytes(nextScore, []);
            values.BeatorajaRootPath = root;
            values.BeatorajaPlayerId = "player";
            values.BeatorajaScoreDbPath = Path.Combine(root, "player", "player", "score.db");
            values.BeatorajaBmtTablePath = Path.Combine(root, "table");
            values.KeepBeatorajaBmtFilesWhenOutputDisabled = false;
            values.LR2CustomFolderOutputBaseDir = Directory.CreateDirectory(Path.Combine(directory.Path, "output")).FullName;
            values.LR2CustomFolderOutputBaseDirRootType = Directory.CreateDirectory(Path.Combine(directory.Path, "root-output")).FullName;
            values.LR2CustomFolderAdditionalOutputBaseDirs = string.Empty;
            values.Save();
            string nextOutput = Directory.CreateDirectory(Path.Combine(directory.Path, "next-output")).FullName;
            var failures = new List<Exception>();
            using var harness = SettingsDialogHarness.Create(values, activeLibraryProfile: true, reportApplyFailure: failures.Add);
            SettingsDialogViewModel dialog = harness.Dialog;
            dialog.SetPresentationActive(true);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            harness.Workspace.BeforeOperationAsync = () => { entered.TrySetResult(); return release.Task; };
            harness.State.ThrowOnScoreReload = failContinuation && section == "score";
            harness.Workspace.ThrowOnBmt = failContinuation && section == "bmt";
            System.Globalization.CultureInfo? previousLanguage = Resources.Culture;
            Task operation;
            switch (section)
            {
                case "score": dialog.BeatorajaPlayerId = "next-player"; dialog.ScoreSource = ActiveScoreSource.Beatoraja; operation = dialog.CommitScoreSettingsAsync(); break;
                case "bmt": dialog.KeepBeatorajaBmtFilesWhenOutputDisabled = true; operation = dialog.CommitBmtSettingsAsync(); break;
                case "root": dialog.BeatorajaRootPath = nextRoot; operation = dialog.CommitBeatorajaRootSettingsAsync(); break;
                default: dialog.LR2CustomFolderOutputDir = nextOutput; operation = dialog.CommitOutputSettingsAsync("normal"); break;
            }
            try
            {
                await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, operation, "settings preparation entered");
                dialog.CloseCommand.Execute();
                dialog.SetPresentationActive(false);
                dialog.SetPresentationActive(true);
                Assert.AreEqual(root, dialog.BeatorajaRootPath);
                Assert.AreEqual("player", dialog.BeatorajaPlayerId);
                Assert.IsFalse(dialog.KeepBeatorajaBmtFilesWhenOutputDisabled);
                Assert.AreEqual(values.LR2CustomFolderOutputBaseDir, dialog.LR2CustomFolderOutputDir);
                dialog.UseExternalPanelImage = true;
                ResourceService.Current.ChangeCulture("ja-JP");
                Assert.IsTrue(dialog.UseExternalPanelImage);
                release.TrySetResult();
                await operation;
                Assert.AreEqual(failContinuation ? 1 : 0, failures.Count, string.Join(Environment.NewLine, failures));
                ResourceService.Current.ChangeCulture("en-US");
                Assert.IsTrue(dialog.UseExternalPanelImage);
                Assert.IsFalse(values.UseExternalPanelImage);
                Assert.AreEqual(values.BeatorajaRootPath, dialog.BeatorajaRootPath);
                Assert.AreEqual(values.ScoreSource, dialog.ScoreSource);
                Assert.AreEqual(values.BeatorajaPlayerId, dialog.BeatorajaPlayerId);
                Assert.AreEqual(values.BeatorajaScoreDbPath, dialog.BeatorajaScoreDbPath);
                Assert.IsFalse(dialog.HasScoreSelectionChanges);
                Assert.IsFalse(dialog.CanCancelBmtSettings);
                Assert.AreEqual(values.LR2CustomFolderOutputBaseDir, dialog.LR2CustomFolderOutputDir);
                if (section == "score")
                {
                    Assert.AreEqual(ActiveScoreSource.Beatoraja, values.ScoreSource); Assert.AreEqual(nextScore, values.BeatorajaScoreDbPath); Assert.IsTrue(dialog.IsScoreSelectionEnabled);
                    harness.State.ThrowOnScoreReload = false;
                    dialog.ScoreSource = ActiveScoreSource.Lr2;
                    await dialog.CommitScoreSettingsAsync();
                    Assert.AreEqual(ActiveScoreSource.Lr2, TestSettingsFactory.OpenSettings(Path.Combine(directory.Path, "user.config")).ScoreSource);
                }
                if (section == "bmt") { Assert.IsTrue(values.KeepBeatorajaBmtFilesWhenOutputDisabled); }
                if (section == "root") { Assert.AreEqual(nextRoot, values.BeatorajaRootPath); }
                if (section == "output") { Assert.AreEqual(nextOutput, values.LR2CustomFolderOutputBaseDir); }
            }
            finally
            {
                release.TrySetResult(); try { await operation; }
                finally
                {
                    if (previousLanguage == null) { Resources.Culture = null; }
                    else { ResourceService.Current.ChangeCulture(previousLanguage.Name); }
                }
            }
        }, nameof(SectionConfirmation_PreparationReopenAdoptsOnlySavedSection));
    }

    /// <summary>部分保存後の通常Close/reopenは候補だけを戻し、共有reader・実媒体を再保存せず、次の明示候補を保存して差分を完了します。媒体条件表はBmsRootRegistrationTestsへ分担します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public void Lr2BmsConfirmation_PartialSaveCloseKeepsPublishedInputsUntilExplicitSave()
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "lr2-partial-close");
            (string SongDbPath, string ConfigPath, string BmsRoot) layout = CreateValidLr2Layout(directory.Path);
            string first = Directory.CreateDirectory(Path.Combine(directory.Path, "first")).FullName;
            string latest = Directory.CreateDirectory(Path.Combine(directory.Path, "latest")).FullName;
            string configPath = Path.Combine(directory.Path, "user.config");
            Settings values = OpenPersistedSettings(directory.Path);
            values.OperationModeLR2DB = true;
            values.LR2RootPath = directory.Path; values.LR2ConfigXmlPath = layout.ConfigPath; values.LR2SongDBPath = layout.SongDbPath;
            values.BMSInstallDir = layout.BmsRoot; values.Save();
            var failures = new List<Exception>();
            using var harness = SettingsDialogHarness.Create(values, activeLibraryProfile: true, reportApplyFailure: failures.Add);
            SettingsDialogViewModel dialog = harness.Dialog;
            async Task Select(string target)
            {
                await dialog.AddBmsSearchRootPathsAsync([target]);
                foreach (string root in dialog.AvailableBMSDirectories.Where(root => root != target).ToArray())
                { await dialog.RemoveBmsSearchRootPathAsync(root); }
                dialog.ReplacementBmsInstallDir = target;
            }
            await Select(first);
            using (File.Open(configPath, FileMode.Open, FileAccess.Read, FileShare.Read)) { await dialog.CommitBmsRootsAsync(); }
            Assert.AreEqual(1, failures.Count);
            byte[] partialConfig = File.ReadAllBytes(configPath);
            byte[] partialXml = File.ReadAllBytes(layout.ConfigPath);
            dialog.CloseCommand.Execute(); dialog.SetPresentationActive(false); dialog.SetPresentationActive(true);
            CollectionAssert.AreEqual(new[] { layout.BmsRoot }, dialog.AvailableBMSDirectories.ToArray());
            CollectionAssert.AreEqual(new[] { layout.BmsRoot }, dialog.ConfirmedBMSDirectories.ToArray());
            Assert.IsNull(dialog.ReplacementBmsInstallDir);
            Assert.IsFalse(dialog.CanCancelBmsRoots);
            Assert.IsTrue(dialog.CanConfirmBmsRoots);
            Assert.AreEqual(0, harness.State.FileDiffReloadCount);
            CollectionAssert.AreEqual(partialConfig, File.ReadAllBytes(configPath));
            CollectionAssert.AreEqual(partialXml, File.ReadAllBytes(layout.ConfigPath));
            await Select(latest);
            await dialog.CommitBmsRootsAsync();
            CollectionAssert.AreEqual(new[] { latest }, dialog.ConfirmedBMSDirectories.ToArray());
            Assert.AreEqual(latest, TestSettingsFactory.OpenSettings(configPath).BMSInstallDir);
            Assert.AreEqual(1, harness.State.FileDiffReloadCount);
            Assert.AreEqual(1, failures.Count);
        }, nameof(Lr2BmsConfirmation_PartialSaveCloseKeepsPublishedInputsUntilExplicitSave));
    }

    /// <summary>右クリックrecordの確定が別recordの不正候補を保存せず、実JSONの他recordを保持することを確認します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public void RightClickRecordConfirmationPreservesOtherSavedRecords()
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "rightclick-record");
            Settings values = OpenPersistedSettings(directory.Path);
            using var harness = SettingsDialogHarness.Create(values);
            RightClickActionSettings before = RightClickActionSettingsSerializer.Parse(values.RightClickActionsJson).Settings;
            RightClickActionSettingsEditor editor = harness.Dialog.RightClickActionSettingsEditor;
            editor.SelectedWebAction = editor.WebActions[0];
            editor.SelectedWebAction.Name = "saved record";
            editor.AddProgramAction();
            editor.SelectedProgramAction!.ArgumentTemplate = "invalid candidate";
            harness.Dialog.CommitRightClickRecord(true);
            RightClickActionSettings saved = RightClickActionSettingsSerializer.Parse(TestSettingsFactory.OpenSettings(Path.Combine(directory.Path, "user.config")).RightClickActionsJson).Settings;
            Assert.AreEqual("saved record", saved.WebActions[0].Name);
            Assert.AreEqual(before.ProgramActions.Count, saved.ProgramActions.Count);
            Assert.AreEqual("invalid candidate", editor.SelectedProgramAction.ArgumentTemplate);
            await Task.CompletedTask;
        }, nameof(RightClickRecordConfirmationPreservesOtherSavedRecords));
    }

    /// <summary>Web/Programとも未確定Cを含む表示順から確定IDだけを保存し、Cの確定位置とBの明示移動を保ちます。実保存失敗では画面順・媒体を保持し、他行の入力は保存せず削除も明示対象だけへ適用します。</summary>
    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, false)]
    [DataRow(true, true)]
    [DataRow(false, true)]
    [DoNotParallelize]
    public void RightClickRecordOrderProjectsDisplayedPositionsWithoutSavingOtherCandidates(bool web, bool moveSavedB)
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "rightclick-record-order");
            Settings values = OpenPersistedSettings(directory.Path);
            string path = Path.Combine(directory.Path, "user.config");
            Assert.IsTrue(ExternalProgramArgumentTemplate.TryParse("{filePath}", out ExternalProgramArgumentTemplate? template, out string error), error);
            var initial = new RightClickActionSettings(
                [new RightClickWebActionDefinition("web-a", "A", "https://example.com/a/{sha256}", true, ExternalChartKind.All),
                 new RightClickWebActionDefinition("web-b", "B", "https://example.com/b/{sha256}", true, ExternalChartKind.All)],
                [new RightClickProgramActionDefinition("program-a", "A", Path.Combine(directory.Path, "tool.exe"), template, true),
                 new RightClickProgramActionDefinition("program-b", "B", Path.Combine(directory.Path, "tool.exe"), template, true)]);
            Assert.IsTrue(RightClickActionSettingsSerializer.TrySerialize(initial, out string json, out RightClickActionSettingsParseError parseError), parseError?.ToString());
            values.RightClickActionsJson = json;
            values.Save();
            var failures = new List<Exception>();
            var dialogs = new RecordingRootDialogService { ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK) };
            using var harness = SettingsDialogHarness.Create(values, reportApplyFailure: failures.Add, dialogs: dialogs);
            RightClickActionSettingsEditor editor = harness.Dialog.RightClickActionSettingsEditor;
            string addedId;
            if (web)
            {
                editor.WebActions[0].Name = "unsaved A";
                editor.AddWebAction();
                editor.SelectedWebAction!.Name = "C";
                editor.SelectedWebAction.UrlTemplate = "https://example.com/c/{sha256}";
                addedId = editor.SelectedWebAction.Id;
            }
            else
            {
                editor.ProgramActions[0].Name = "unsaved A";
                editor.AddProgramAction();
                editor.SelectedProgramAction!.Name = "C";
                editor.SelectedProgramAction.ExecutablePath = Path.Combine(directory.Path, "tool.exe");
                addedId = editor.SelectedProgramAction.Id;
            }
            string prefix = web ? "web-" : "program-";
            string[] DisplayedIds() => web ? editor.WebActions.Select(row => row.Id).ToArray() : editor.ProgramActions.Select(row => row.Id).ToArray();
            string[] SavedIds() => web
                ? RightClickActionSettingsSerializer.Parse(TestSettingsFactory.OpenSettings(path).RightClickActionsJson).Settings.WebActions.Select(row => row.Id).ToArray()
                : RightClickActionSettingsSerializer.Parse(TestSettingsFactory.OpenSettings(path).RightClickActionsJson).Settings.ProgramActions.Select(row => row.Id).ToArray();
            harness.Dialog.CommitRightClickRecord(web, "up");
            CollectionAssert.AreEqual(new[] { prefix + "a", addedId, prefix + "b" }, DisplayedIds());
            CollectionAssert.AreEqual(new[] { prefix + "a", prefix + "b" }, SavedIds());
            if (moveSavedB)
            {
                if (web) { editor.SelectedWebAction = editor.WebActions.Single(row => row.Id == prefix + "b"); }
                else { editor.SelectedProgramAction = editor.ProgramActions.Single(row => row.Id == prefix + "b"); }
            }
            string operation = moveSavedB ? "up" : "save";
            if (!moveSavedB)
            {
                byte[] previousMedia = File.ReadAllBytes(path);
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                { harness.Dialog.CommitRightClickRecord(web, operation); }
                Assert.AreEqual(1, failures.Count);
                CollectionAssert.AreEqual(previousMedia, File.ReadAllBytes(path));
                CollectionAssert.AreEqual(new[] { prefix + "a", addedId, prefix + "b" }, DisplayedIds());
            }
            harness.Dialog.CommitRightClickRecord(web, operation);
            string[] expected = moveSavedB ? new[] { prefix + "a", prefix + "b" } : new[] { prefix + "a", addedId, prefix + "b" };
            CollectionAssert.AreEqual(expected, SavedIds());
            CollectionAssert.AreEqual(moveSavedB ? new[] { prefix + "a", prefix + "b", addedId } : expected, DisplayedIds());
            RightClickActionSettings saved = RightClickActionSettingsSerializer.Parse(TestSettingsFactory.OpenSettings(path).RightClickActionsJson).Settings;
            Assert.AreEqual("A", web ? saved.WebActions[0].Name : saved.ProgramActions[0].Name);
            Assert.AreEqual("unsaved A", web ? editor.WebActions[0].Name : editor.ProgramActions[0].Name);
            CollectionAssert.AreEqual(new[] { "A", "B" }, web ? saved.ProgramActions.Select(row => row.Name).ToArray() : saved.WebActions.Select(row => row.Name).ToArray());
            if (moveSavedB)
            {
                if (web) { editor.SelectedWebAction = editor.WebActions.Single(row => row.Id == addedId); }
                else { editor.SelectedProgramAction = editor.ProgramActions.Single(row => row.Id == addedId); }
                harness.Dialog.CommitRightClickRecord(web);
                CollectionAssert.AreEqual(new[] { prefix + "a", prefix + "b", addedId }, SavedIds());
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                { harness.Dialog.CommitRightClickRecord(web, "up"); }
                Assert.AreEqual(1, failures.Count);
                CollectionAssert.AreEqual(new[] { prefix + "a", prefix + "b", addedId }, SavedIds());
                CollectionAssert.AreEqual(new[] { prefix + "a", prefix + "b", addedId }, DisplayedIds());
                harness.Dialog.CommitRightClickRecord(web, "up");
                CollectionAssert.AreEqual(new[] { prefix + "a", addedId, prefix + "b" }, SavedIds());
                CollectionAssert.AreEqual(new[] { prefix + "a", addedId, prefix + "b" }, DisplayedIds());
            }
            Assert.AreEqual(0, dialogs.ConfirmationCount, "並べ替えと項目の確定には確認を加えません。");
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            { harness.Dialog.CommitRightClickRecord(web, "delete"); }
            Assert.AreEqual(1, dialogs.ConfirmationCount, "削除は保存失敗の回も保存の前に確認します。");
            Assert.AreEqual(2, failures.Count);
            CollectionAssert.AreEqual(new[] { prefix + "a", addedId, prefix + "b" }, SavedIds());
            CollectionAssert.AreEqual(new[] { prefix + "a", addedId, prefix + "b" }, DisplayedIds());
            harness.Dialog.CommitRightClickRecord(web, "delete");
            Assert.AreEqual(2, dialogs.ConfirmationCount, "成功する削除もちょうど一回確認します。");
            CollectionAssert.AreEqual(new[] { prefix + "a", prefix + "b" }, SavedIds());
            CollectionAssert.AreEqual(new[] { prefix + "a", prefix + "b" }, DisplayedIds());
            await Task.CompletedTask;
        }, nameof(RightClickRecordOrderProjectsDisplayedPositionsWithoutSavingOtherCandidates));
    }

    /// <summary>前後空白を含むプリセット名の確定後、再表示せず同じeditorで対象変更・改名・削除しても保存済みの一件へ作用し、取消した別recordとBMT候補を保存・破棄しません。</summary>
    /// <remarks>実編集sessionとproviderを通し、生JSONを正規化せず照合します。拒否条件・検索・実履歴への配送とWindow接続は既存系列が分担します。</remarks>
    [TestMethod]
    [DoNotParallelize]
    public void PlayHistoryPreset_ConfirmedNameKeepsSavedRecordAcrossEditsAndRemoval()
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "history-preset-confirmed-name");
            Settings values = OpenPersistedSettings(directory.Path);
            const string retainedJson = """[{"Name":"保持","Targets":[{"PlaylistId":101}]}]""";
            values.PlayHistoryDisplayTargetSetsJson = retainedJson;
            values.Save();
            var dialogs = new RecordingRootDialogService { ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK) };
            using var harness = SettingsDialogHarness.Create(values, dialogs: dialogs, playlistSnapshots:
            [
                PlaylistTablePresentationSnapshot.From(new BMSTable { playlist_id = 101, name = "表A" }),
                PlaylistTablePresentationSnapshot.From(new BMSTable { playlist_id = 202, name = "表B" })
            ]);
            SettingsDialogViewModel dialog = harness.Dialog;
            PlayHistoryFolderDisplayPresetEditor retained = dialog.PlayHistoryFolderDisplayPresets.Single();
            PlayHistoryFolderDisplayPresetEditSession canceled = dialog.CreatePlayHistoryFolderDisplayPresetEditSession(retained);
            canceled.Name = "取消";
            foreach (PlayHistoryFolderPresetPlaylistOption option in canceled.PlaylistOptions)
            {
                option.IsSelected = option.Table.PlaylistId == 202;
            }
            Assert.AreEqual("保持", retained.Name);
            Assert.AreEqual<int?>(101, retained.Targets.Single().PlaylistId);
            Assert.AreEqual(retainedJson, TestSettingsFactory.OpenSettings(Path.Combine(directory.Path, "user.config")).PlayHistoryDisplayTargetSetsJson);
            dialog.EnableBeatorajaBmtOutput = true;

            void AssertConfirmed(string? name, int? playlistId)
            {
                Settings saved = TestSettingsFactory.OpenSettings(Path.Combine(directory.Path, "user.config"));
                var records = JArray.Parse(saved.PlayHistoryDisplayTargetSetsJson);
                Assert.AreEqual(name == null ? 1 : 2, records.Count);
                JToken savedRetained = records.Single(record => record.Value<string>("Name") == "保持");
                Assert.IsTrue(JToken.DeepEquals(JArray.Parse(retainedJson).Single(), savedRetained), "取消した別record候補を混入させません。");
                Assert.AreSame(retained, dialog.PlayHistoryFolderDisplayPresets.Single(preset => preset.Name == "保持"));
                Assert.AreEqual("保持", retained.Name);
                Assert.AreEqual<int?>(101, retained.Targets.Single().PlaylistId);
                string[] expectedNames = name == null ? ["保持"] : ["保持", name];
                CollectionAssert.AreEquivalent(expectedNames, records.Select(record => record.Value<string>("Name")).ToArray());
                CollectionAssert.AreEquivalent(expectedNames, dialog.PlayHistoryFolderDisplayPresets.Select(preset => preset.Name).ToArray());
                if (name != null)
                {
                    JToken record = records.Single(item => item.Value<string>("Name") == name);
                    JArray targets = record.Value<JArray>("Targets") ?? throw new AssertFailedException("保存済み対象がありません。");
                    Assert.AreEqual(1, targets.Count);
                    Assert.AreEqual(playlistId, targets.Single().Value<int?>("PlaylistId"));
                    PlayHistoryFolderDisplayPresetEditor editor = dialog.SelectedPlayHistoryFolderDisplayPreset;
                    Assert.AreEqual(name, editor.Name);
                    Assert.AreEqual(playlistId, editor.Targets.Single().PlaylistId);
                }
                Assert.IsFalse(saved.EnableBeatorajaBmtOutput, "プリセット保存に別BMT候補を便乗させません。");
                Assert.IsTrue(dialog.EnableBeatorajaBmtOutput, "別BMT候補を破棄しません。");
                Assert.AreEqual("取消", canceled.Name);
                Assert.AreEqual<int?>(202, canceled.PlaylistOptions.Single(option => option.IsSelected).Table.PlaylistId);
            }

            AssertConfirmed(null, null);
            PlayHistoryFolderDisplayPresetEditSession added = dialog.CreatePlayHistoryFolderDisplayPresetEditSession(null);
            added.Name = " 練習 ";
            added.PlaylistOptions.Single(option => option.Table.PlaylistId == 101).IsSelected = true;
            Assert.IsTrue(dialog.TryApplyPlayHistoryFolderDisplayPresetEditSession(added, out string addError), addError);
            PlayHistoryFolderDisplayPresetEditor preset = dialog.SelectedPlayHistoryFolderDisplayPreset;
            AssertConfirmed("練習", 101);

            PlayHistoryFolderDisplayPresetEditSession changed = dialog.CreatePlayHistoryFolderDisplayPresetEditSession(preset);
            foreach (PlayHistoryFolderPresetPlaylistOption option in changed.PlaylistOptions)
            {
                option.IsSelected = option.Table.PlaylistId == 202;
            }
            Assert.IsTrue(dialog.TryApplyPlayHistoryFolderDisplayPresetEditSession(changed, out string changeError), changeError);
            Assert.AreSame(preset, dialog.SelectedPlayHistoryFolderDisplayPreset);
            AssertConfirmed("練習", 202);

            PlayHistoryFolderDisplayPresetEditSession renamed = dialog.CreatePlayHistoryFolderDisplayPresetEditSession(preset);
            renamed.Name = " 集中 ";
            Assert.IsTrue(dialog.TryApplyPlayHistoryFolderDisplayPresetEditSession(renamed, out string renameError), renameError);
            Assert.AreSame(preset, dialog.SelectedPlayHistoryFolderDisplayPreset);
            AssertConfirmed("集中", 202);
            Assert.AreEqual(0, dialogs.ConfirmationCount, "確定・対象変更・改名には確認を加えません。");

            dialog.RemoveSelectedPlayHistoryFolderDisplayPreset();
            Assert.AreEqual(1, dialogs.ConfirmationCount, "削除だけを一回確認します。");
            AssertConfirmed(null, null);
            Assert.AreSame(retained, dialog.SelectedPlayHistoryFolderDisplayPreset);
            await Task.CompletedTask;
        }, nameof(PlayHistoryPreset_ConfirmedNameKeepsSavedRecordAcrossEditsAndRemoval));
    }

    /// <summary>
    /// 条件：確定済みのBMSディレクトリ [R1, R2, R3] に R4 を候補として追加し、R2 を選択して明示確定します。単独モードとLR2モードの両方で行います。
    /// 期待結果：確定後の一覧に R4 が加わり、選択は R2 のままで先頭の R1 へ移りません。
    /// 検出する誤り：確定後の再同期が、確定前の選択が新しい一覧に残っていても先頭へ移す。
    /// </summary>
    /// <remarks>実 ListBox の Binding による選択解除は CompiledAdditionalOutputOperations_KeepOperatedItemSelectedInList が追加出力先で代表します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [DoNotParallelize]
    public void BmsRootConfirmation_KeepsSelectionWhileItRemains(bool lr2)
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "bms-root-selection");
            string[] roots = [.. new[] { "r1", "r2", "r3", "r4" }.Select(name => Directory.CreateDirectory(Path.Combine(directory.Path, "roots", name)).FullName)];
            Settings values = OpenPersistedSettings(directory.Path);
            if (lr2)
            {
                (string SongDbPath, string ConfigPath, string BmsRoot) layout = CreateValidLr2Layout(directory.Path, roots[..3]);
                values.OperationModeLR2DB = true;
                values.LR2RootPath = directory.Path; values.LR2ConfigXmlPath = layout.ConfigPath; values.LR2SongDBPath = layout.SongDbPath;
            }
            else { values.StandaloneBmsRootPaths = StandaloneBmsRootPathSettings.Serialize(roots[..3]); values.BMSRootPath = roots[0]; }
            values.BMSInstallDir = roots[0];
            values.Save();
            using var harness = SettingsDialogHarness.Create(values, activeLibraryProfile: true);
            SettingsDialogViewModel dialog = harness.Dialog;
            CollectionAssert.AreEqual(roots[..3], dialog.ConfirmedBMSDirectories.ToArray());
            await dialog.AddBmsSearchRootPathsAsync([roots[3]]);
            dialog.SelectedBmsSearchRootPath = roots[1];
            await dialog.CommitBmsRootsAsync();
            CollectionAssert.AreEqual(roots, dialog.ConfirmedBMSDirectories.ToArray());
            Assert.AreEqual(roots[1], dialog.SelectedBmsSearchRootPath, "確定前の選択が残っていれば先頭へ移しません。");
        }, nameof(BmsRootConfirmation_KeepsSelectionWhileItRemains));
    }

    /// <summary>
    /// 条件：右クリック設定ページで、保存済みのWeb項目・プログラム項目の削除、未保存の新規行の削除を、確認がOK・キャンセルの各結果のときに実行します。
    /// 期待結果：確認は一回で本文は行の現在の入力名を含みます。OKのときだけ保存し（保存は一回、他行の未確定入力は保存しない）、キャンセルでは保存0回でファイル・両一覧の内容と順序・各行の未確定入力・選択が変わりません。
    /// 検出する誤り：確認なしの即時保存、キャンセルでの保存や下書きの破棄、確認本文に別の項目名を入れる、他行の未確定入力を保存へ混ぜる。
    /// </summary>
    [TestMethod]
    [DataRow("delete-web", "ok")]
    [DataRow("delete-web", "cancel")]
    [DataRow("delete-program", "ok")]
    [DataRow("delete-program", "cancel")]
    [DataRow("delete-unsaved", "ok")]
    [DataRow("delete-unsaved", "cancel")]
    [DoNotParallelize]
    public void RightClickRecordDelete_ConfirmBeforeSaving(string operation, string outcome)
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "rightclick-confirm");
            Settings values = OpenPersistedSettings(directory.Path);
            string path = Path.Combine(directory.Path, "user.config");
            string tool = Path.Combine(directory.Path, "tool.exe");
            Assert.IsTrue(ExternalProgramArgumentTemplate.TryParse("{filePath}", out ExternalProgramArgumentTemplate? template, out string error), error);
            var initial = new RightClickActionSettings(
                [new RightClickWebActionDefinition("web-a", "A", "https://example.com/a/{sha256}", true, ExternalChartKind.All),
                 new RightClickWebActionDefinition("web-b", "B", "https://example.com/b/{sha256}", true, ExternalChartKind.All)],
                [new RightClickProgramActionDefinition("program-a", "PA", tool, template, true),
                 new RightClickProgramActionDefinition("program-b", "PB", tool, template, true)]);
            Assert.IsTrue(RightClickActionSettingsSerializer.TrySerialize(initial, out string json, out RightClickActionSettingsParseError parseError), parseError?.ToString());
            values.RightClickActionsJson = json;
            values.Save();
            string savedJsonBefore = values.RightClickActionsJson;
            var dialogs = new RecordingRootDialogService { ConfirmationResult = ConfirmationFor(outcome) };
            SettingsProperty property = values.Properties[nameof(Settings.RightClickActionsJson)];
            SettingsProvider originalProvider = property.Provider;
            var provider = new InstallAdmissionObservingSettingsProvider(originalProvider, () => { });
            property.Provider = provider;
            try
            {
                using var harness = SettingsDialogHarness.Create(values, dialogs: dialogs);
                RightClickActionSettingsEditor editor = harness.Dialog.RightClickActionSettingsEditor;
                bool web = operation is not "delete-program";
                editor.WebActions[0].Name = "unsaved A";
                editor.ProgramActions[0].Name = "unsaved PA";
                if (operation == "delete-web") { editor.SelectedWebAction = editor.WebActions.Single(row => row.Id == "web-b"); }
                else if (operation == "delete-program") { editor.SelectedProgramAction = editor.ProgramActions.Single(row => row.Id == "program-b"); }
                else
                {
                    editor.AddWebAction();
                    editor.SelectedWebAction!.Name = "C";
                    editor.SelectedWebAction.UrlTemplate = "https://example.com/c/{sha256}";
                }
                string expectedMessage = operation switch
                {
                    "delete-web" => string.Format(Resources.Confirm_RightClickDeleteActionFormat, "B"),
                    "delete-program" => string.Format(Resources.Confirm_RightClickDeleteActionFormat, "PB"),
                    _ => string.Format(Resources.Confirm_RightClickDeleteActionFormat, "C")
                };
                string Snapshot() => string.Join("|", editor.WebActions.Select(row => $"{row.Id}:{row.Name}:{row.UrlTemplate}"))
                    + "||" + string.Join("|", editor.ProgramActions.Select(row => $"{row.Id}:{row.Name}:{row.ExecutablePath}"));
                string snapshotBefore = Snapshot();
                RightClickWebActionEditorRow? selectedWeb = editor.SelectedWebAction;
                RightClickProgramActionEditorRow? selectedProgram = editor.SelectedProgramAction;
                byte[] fileBefore = File.ReadAllBytes(path);

                harness.Dialog.CommitRightClickRecord(web, "delete");

                UiConfirmationRequest request = dialogs.ConfirmationRequests.Single();
                Assert.AreEqual(expectedMessage, request.MessageBoxText);
                Assert.AreEqual(MessageBoxButton.OKCancel, request.Button);
                Assert.AreEqual(0, dialogs.MessageCount);
                if (outcome != "ok")
                {
                    Assert.AreEqual(0, provider.SaveCount, "取消では保存要求を出しません。");
                    CollectionAssert.AreEqual(fileBefore, File.ReadAllBytes(path));
                    Assert.AreEqual(snapshotBefore, Snapshot(), "両一覧の順序と各行の未確定入力を変えません。");
                    Assert.AreSame(selectedWeb, editor.SelectedWebAction);
                    Assert.AreSame(selectedProgram, editor.SelectedProgramAction);
                    Assert.AreEqual(savedJsonBefore, values.RightClickActionsJson);
                    return;
                }
                RightClickActionSettings saved = RightClickActionSettingsSerializer.Parse(TestSettingsFactory.OpenSettings(path).RightClickActionsJson).Settings!;
                switch (operation)
                {
                    case "delete-web":
                        Assert.AreEqual(1, provider.SaveCount);
                        CollectionAssert.AreEqual(new[] { "web-a" }, saved.WebActions.Select(row => row.Id).ToArray());
                        Assert.AreEqual("A", saved.WebActions.Single().Name, "他行の未確定入力を保存へ混ぜません。");
                        Assert.AreEqual("PA", saved.ProgramActions[0].Name, "他行の未確定入力を保存へ混ぜません。");
                        break;
                    case "delete-program":
                        Assert.AreEqual(1, provider.SaveCount);
                        CollectionAssert.AreEqual(new[] { "program-a" }, saved.ProgramActions.Select(row => row.Id).ToArray());
                        Assert.AreEqual("PA", saved.ProgramActions.Single().Name, "他行の未確定入力を保存へ混ぜません。");
                        Assert.AreEqual("A", saved.WebActions[0].Name, "他行の未確定入力を保存へ混ぜません。");
                        break;
                    default:
                        Assert.IsTrue(provider.SaveCount <= 1);
                        CollectionAssert.AreEqual(new[] { "web-a", "web-b" }, saved.WebActions.Select(row => row.Id).ToArray());
                        Assert.AreEqual("A", saved.WebActions[0].Name);
                        CollectionAssert.AreEqual(new[] { "web-a", "web-b" }, editor.WebActions.Select(row => row.Id).ToArray(), "未保存の新規行だけが消えます。");
                        break;
                }
                await Task.CompletedTask;
            }
            finally { property.Provider = originalProvider; }
        }, nameof(RightClickRecordDelete_ConfirmBeforeSaving));
    }

    /// <summary>
    /// 条件：保存値が有効・既定値と同じ・不正の各場合に、両側の未確定入力と未保存の追加行がある状態で、Web側またはプログラム側の一覧を既定値へ戻します。
    /// 期待結果：確認は一回で、本文は対象の側（不正な保存値では両側の復旧）を示します。OKでは対象の側だけを既定値にし、他方の保存済み項目・未確定入力・選択を保ちます。不正な保存値では両側を既定値へ復旧します。キャンセル・表示失敗では何も変えず、表示失敗は呼出し元へ伝えます。
    /// 検出する誤り：側の取違え、両側の置換や再読込み、他方の未確定入力の保存への混入、同値による確認の省略、不正な保存値の片側だけの復旧や確認前の修復。
    /// </summary>
    [TestMethod]
    [DataRow(true, "custom", "ok")]
    [DataRow(false, "custom", "ok")]
    [DataRow(true, "custom", "cancel")]
    [DataRow(true, "custom", "display-failed")]
    [DataRow(true, "default", "ok")]
    [DataRow(true, "invalid", "ok")]
    [DataRow(false, "invalid", "ok")]
    [DataRow(false, "invalid", "cancel")]
    [DoNotParallelize]
    public void RightClickRestoreDefaults_ReplacesOnlyRequestedSideAfterConfirmation(bool web, string saved, string outcome)
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "rightclick-defaults");
            Settings values = OpenPersistedSettings(directory.Path);
            string path = Path.Combine(directory.Path, "user.config");
            string tool = Path.Combine(directory.Path, "tool.exe");
            if (saved == "custom")
            {
                Assert.IsTrue(ExternalProgramArgumentTemplate.TryParse("{filePath}", out ExternalProgramArgumentTemplate? template, out string error), error);
                var initial = new RightClickActionSettings(
                    [new RightClickWebActionDefinition("web-a", "A", "https://example.com/a/{sha256}", true, ExternalChartKind.All),
                     new RightClickWebActionDefinition("web-b", "B", "https://example.com/b/{sha256}", false, ExternalChartKind.BmsOnly)],
                    [new RightClickProgramActionDefinition("program-a", "PA", tool, template, true),
                     new RightClickProgramActionDefinition("program-b", "PB", tool, template, false)]);
                Assert.IsTrue(RightClickActionSettingsSerializer.TrySerialize(initial, out string json, out RightClickActionSettingsParseError parseError), parseError?.ToString());
                values.RightClickActionsJson = json;
                values.Save();
            }
            else if (saved == "invalid")
            {
                values.RightClickActionsJson = "{broken JSON";
                values.Save();
            }
            string savedJsonBefore = values.RightClickActionsJson;
            var dialogs = new RecordingRootDialogService { ConfirmationResult = ConfirmationFor(outcome) };
            SettingsProperty property = values.Properties[nameof(Settings.RightClickActionsJson)];
            SettingsProvider originalProvider = property.Provider;
            var provider = new InstallAdmissionObservingSettingsProvider(originalProvider, () => { });
            property.Provider = provider;
            try
            {
                using var harness = SettingsDialogHarness.Create(values, dialogs: dialogs);
                RightClickActionSettingsEditor editor = harness.Dialog.RightClickActionSettingsEditor;
                editor.AddWebAction();
                editor.SelectedWebAction!.Name = "unsaved web";
                editor.AddProgramAction();
                editor.SelectedProgramAction!.Name = "unsaved program";
                if (saved == "custom")
                {
                    editor.WebActions[0].Name = "unsaved A";
                    editor.ProgramActions[0].Name = "unsaved PA";
                    editor.SelectedWebAction = editor.WebActions.Single(row => row.Id == "web-b");
                    editor.SelectedProgramAction = editor.ProgramActions.Single(row => row.Id == "program-b");
                }
                string WebSnapshot() => string.Join("|", editor.WebActions.Select(row => $"{row.Id}:{row.Name}:{row.UrlTemplate}:{row.Enabled}:{row.ChartKind}"));
                string ProgramSnapshot() => string.Join("|", editor.ProgramActions.Select(row => $"{row.Id}:{row.Name}:{row.ExecutablePath}:{row.ArgumentTemplate}:{row.Enabled}"));
                string webBefore = WebSnapshot();
                string programBefore = ProgramSnapshot();
                RightClickWebActionEditorRow[] webRows = [.. editor.WebActions];
                RightClickProgramActionEditorRow[] programRows = [.. editor.ProgramActions];
                RightClickWebActionEditorRow? selectedWeb = editor.SelectedWebAction;
                RightClickProgramActionEditorRow? selectedProgram = editor.SelectedProgramAction;
                byte[] fileBefore = File.ReadAllBytes(path);
                Assert.AreEqual(0, provider.SaveCount);
                Assert.AreEqual(0, dialogs.ConfirmationRequests.Count);
                Assert.AreEqual(saved == "invalid", editor.IsInvalidPersistedSettings);

                Exception? thrown = null;
                try { harness.Dialog.CommitRightClickRecord(web, "defaults"); }
                catch (Exception failure) { thrown = failure; }
                if (outcome == "display-failed") { Assert.IsNotNull(thrown, "確認の表示失敗を取消へ置き換えず、呼出し元へ伝えます。"); }
                else { Assert.IsNull(thrown); }

                UiConfirmationRequest request = dialogs.ConfirmationRequests.Single();
                Assert.AreEqual(saved == "invalid" ? Resources.Confirm_RightClickRestoreInvalidDefaults
                    : web ? Resources.Confirm_RightClickRestoreWebDefaults : Resources.Confirm_RightClickRestoreProgramDefaults, request.MessageBoxText);
                Assert.AreEqual(MessageBoxButton.OKCancel, request.Button);
                Assert.AreEqual(0, dialogs.MessageCount);

                void AssertWebKept()
                {
                    CollectionAssert.AreEqual(webRows, editor.WebActions.ToArray());
                    Assert.AreEqual(webBefore, WebSnapshot());
                    Assert.AreSame(selectedWeb, editor.SelectedWebAction);
                }
                void AssertProgramsKept()
                {
                    CollectionAssert.AreEqual(programRows, editor.ProgramActions.ToArray());
                    Assert.AreEqual(programBefore, ProgramSnapshot());
                    Assert.AreSame(selectedProgram, editor.SelectedProgramAction);
                }
                if (outcome != "ok")
                {
                    Assert.AreEqual(0, provider.SaveCount, "取消・表示失敗では保存要求を出しません。");
                    CollectionAssert.AreEqual(fileBefore, File.ReadAllBytes(path));
                    Assert.AreEqual(savedJsonBefore, values.RightClickActionsJson);
                    AssertWebKept();
                    AssertProgramsKept();
                    Assert.AreEqual(saved == "invalid", editor.IsInvalidPersistedSettings);
                    return;
                }

                // 既定値と同じ保存値では、書込みの省略を許容します。
                if (saved == "default") { Assert.IsTrue(provider.SaveCount <= 1); }
                else { Assert.AreEqual(1, provider.SaveCount); }
                RightClickActionSettings defaults = RightClickActionSettingsDefaults.Create();
                var defaultJson = JObject.Parse(RightClickActionSettingsDefaults.SerializedJson);
                var after = JObject.Parse(TestSettingsFactory.OpenSettings(path).RightClickActionsJson);
                JObject keptJson = saved == "invalid" ? defaultJson : JObject.Parse(savedJsonBefore);
                Assert.IsTrue(JToken.DeepEquals((web ? defaultJson : keptJson)["webActions"], after["webActions"]), after.ToString());
                Assert.IsTrue(JToken.DeepEquals((web ? keptJson : defaultJson)["programActions"], after["programActions"]), after.ToString());
                if (web || saved == "invalid")
                {
                    CollectionAssert.AreEqual(defaults.WebActions.Select(row => $"{row.Id}:{row.Name}").ToArray(), editor.WebActions.Select(row => $"{row.Id}:{row.Name}").ToArray());
                    Assert.AreSame(editor.WebActions.First(), editor.SelectedWebAction);
                    Assert.IsFalse(editor.CanCancelWebRecord);
                }
                else { AssertWebKept(); }
                if (!web || saved == "invalid")
                {
                    Assert.AreEqual(0, editor.ProgramActions.Count);
                    Assert.IsNull(editor.SelectedProgramAction);
                    Assert.IsFalse(editor.CanCancelProgramRecord);
                }
                else { AssertProgramsKept(); }
                Assert.IsFalse(editor.IsInvalidPersistedSettings);
                Assert.AreEqual(string.Empty, editor.PersistedSettingsError);
                if (saved == "custom")
                {
                    if (web) { editor.SelectedProgramAction = editor.ProgramActions[0]; Assert.IsTrue(editor.CanCancelProgramRecord, "他方の入力は未確定のまま残します。"); }
                    else { editor.SelectedWebAction = editor.WebActions[0]; Assert.IsTrue(editor.CanCancelWebRecord, "他方の入力は未確定のまま残します。"); }
                }
                await Task.CompletedTask;
            }
            finally { property.Provider = originalProvider; }
        }, nameof(RightClickRestoreDefaults_ReplacesOnlyRequestedSideAfterConfirmation));
    }

    /// <summary>
    /// 条件：保存済みの履歴表示プリセット2件のうち選択中の1件を、確認がOK・キャンセル・表示失敗の各結果のときに削除します。
    /// 期待結果：表示失敗は取消へ置き換えず例外として呼出し元へ伝わり、確認は一回で本文は新しいリソースにプリセット名を入れたものです。OKのときだけ保存し、保存JSONから消え、プレイ履歴側の反映を保存JSONで一回呼びます。キャンセル・表示失敗では保存0回でファイル・一覧・選択が変わらず、プレイ履歴側へ反映しません。
    /// 検出する誤り：確認なしの即時削除、キャンセルや表示失敗での削除、表示失敗を取消へ置き換えて呼出し元へ伝えない、プレイ履歴側への余分・不足の反映、確認本文の名前の取り違え。
    /// </summary>
    [TestMethod]
    [DataRow("ok")]
    [DataRow("cancel")]
    [DataRow("display-failed")]
    [DoNotParallelize]
    public void PlayHistoryPresetRemoval_ConfirmsBeforeSavingAndCancelKeepsHistory(string outcome)
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "history-preset-removal-confirm");
            Settings values = OpenPersistedSettings(directory.Path);
            string path = Path.Combine(directory.Path, "user.config");
            values.PlayHistoryDisplayTargetSetsJson = """[{"Name":"保持","Targets":[{"PlaylistId":101}]},{"Name":"削除","Targets":[{"PlaylistId":202}]}]""";
            values.Save();
            var dialogs = new RecordingRootDialogService { ConfirmationResult = ConfirmationFor(outcome) };
            SettingsProperty property = values.Properties[nameof(Settings.PlayHistoryDisplayTargetSetsJson)];
            SettingsProvider originalProvider = property.Provider;
            var provider = new InstallAdmissionObservingSettingsProvider(originalProvider, () => { });
            property.Provider = provider;
            try
            {
                using var harness = SettingsDialogHarness.Create(values, dialogs: dialogs, playlistSnapshots:
                [
                    PlaylistTablePresentationSnapshot.From(new BMSTable { playlist_id = 101, name = "表A" }),
                    PlaylistTablePresentationSnapshot.From(new BMSTable { playlist_id = 202, name = "表B" })
                ]);
                SettingsDialogViewModel dialog = harness.Dialog;
                PlayHistoryFolderDisplayPresetEditor retained = dialog.PlayHistoryFolderDisplayPresets.Single(preset => preset.Name == "保持");
                PlayHistoryFolderDisplayPresetEditor target = dialog.PlayHistoryFolderDisplayPresets.Single(preset => preset.Name == "削除");
                dialog.SelectedPlayHistoryFolderDisplayPreset = target;
                int refreshesBefore = harness.PlayHistory.RefreshCount;
                byte[] fileBefore = File.ReadAllBytes(path);

                Exception? thrown = null;
                try { dialog.RemoveSelectedPlayHistoryFolderDisplayPreset(); }
                catch (Exception failure) { thrown = failure; }
                if (outcome == "display-failed") { Assert.IsNotNull(thrown, "確認の表示失敗を取消へ置き換えず、呼出し元へ伝えます。"); }
                else { Assert.IsNull(thrown); }

                UiConfirmationRequest request = dialogs.ConfirmationRequests.Single();
                Assert.AreEqual(string.Format(Resources.Confirm_RemovePlayHistoryFolderDisplayPresetFormat, "削除"), request.MessageBoxText);
                Assert.AreEqual(MessageBoxButton.OKCancel, request.Button);
                if (outcome != "ok")
                {
                    Assert.AreEqual(0, provider.SaveCount);
                    CollectionAssert.AreEqual(fileBefore, File.ReadAllBytes(path));
                    CollectionAssert.AreEqual(new[] { retained, target }, dialog.PlayHistoryFolderDisplayPresets.ToArray());
                    Assert.AreSame(target, dialog.SelectedPlayHistoryFolderDisplayPreset);
                    Assert.AreEqual(refreshesBefore, harness.PlayHistory.RefreshCount, "取消・表示失敗ではプレイ履歴側へ反映しません。");
                    return;
                }
                Assert.AreEqual(1, provider.SaveCount);
                string savedJson = TestSettingsFactory.OpenSettings(path).PlayHistoryDisplayTargetSetsJson;
                CollectionAssert.AreEqual(new[] { "保持" }, JArray.Parse(savedJson).Select(record => record.Value<string>("Name")).ToArray());
                CollectionAssert.AreEqual(new[] { retained }, dialog.PlayHistoryFolderDisplayPresets.ToArray());
                Assert.AreEqual(refreshesBefore + 1, harness.PlayHistory.RefreshCount);
                Assert.AreEqual(savedJson, harness.PlayHistory.LastSerializedDisplayTargetSets);
                await Task.CompletedTask;
            }
            finally { property.Provider = originalProvider; }
        }, nameof(PlayHistoryPresetRemoval_ConfirmsBeforeSavingAndCancelKeepsHistory));
    }

    private static UiDialogResult ConfirmationFor(string outcome) => outcome switch
    {
        "ok" => UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK),
        "cancel" => UiDialogResult.FromMessageBoxResult(MessageBoxResult.Cancel),
        _ => UiDialogResult.Failed(new InvalidOperationException("controlled confirmation display failure"))
    };

    /// <summary>閉じる操作で局所候補を破棄し、再表示で確定した通常設定を保持します。保存完了後も候補は再読込みされません。</summary>
    [TestMethod]
    [DoNotParallelize]
    public void ClosingDiscardsCandidatesAndKeepsConfirmedOrdinaryItems()
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "settings-close");
            Settings values = OpenPersistedSettings(directory.Path);
            var session = new CountingSettingsEditSession(values);
            using var harness = SettingsDialogHarness.Create(values, settingsEditSession: session);
            harness.Dialog.SetPresentationActive(true);
            IReadOnlyList<SettingsDialogViewModel.BeatorajaBmtHashOutputModeOption> optionIdentity = harness.Dialog.BeatorajaBmtHashOutputModeOptions;
            int scoreInputs = 0;
            harness.Dialog.ScoreSelectionChanged += (_, _) => scoreInputs++;
            var presentation = new RecordingSettingsDialogPresentationPort();
            harness.Dialog.AttachPresentationPort(presentation);
            harness.Dialog.EnableBeatorajaBmtOutput = true;
            harness.Dialog.KeepBeatorajaBmtFilesWhenOutputDisabled = !values.KeepBeatorajaBmtFilesWhenOutputDisabled;
            harness.Dialog.RegisterBeatorajaBmtUrls = !values.RegisterBeatorajaBmtUrls;
            harness.Dialog.BeatorajaBmtHashOutputMode = "PreferSha256Only";
            harness.Dialog.UseExternalPanelImage = true;
            harness.Dialog.BeatorajaRootPath = Path.Combine(directory.Path, "candidate");
            harness.Dialog.StartupSortCachePrewarmPriority = 3;
            int saves = session.SaveCount;
            var notifications = new List<string>();
            harness.Dialog.PropertyChanged += (_, args) => notifications.Add(args.PropertyName ?? string.Empty);
            harness.Dialog.CloseCommand.Execute();
            harness.Dialog.SetPresentationActive(false);
            harness.Dialog.RequestOpen();
            harness.Dialog.SetPresentationActive(true);
            Assert.IsFalse(harness.Dialog.EnableBeatorajaBmtOutput);
            Assert.AreEqual(values.KeepBeatorajaBmtFilesWhenOutputDisabled, harness.Dialog.KeepBeatorajaBmtFilesWhenOutputDisabled);
            Assert.AreEqual(values.RegisterBeatorajaBmtUrls, harness.Dialog.RegisterBeatorajaBmtUrls);
            Assert.AreEqual(values.BeatorajaBmtHashOutputMode, harness.Dialog.BeatorajaBmtHashOutputMode);
            Assert.AreEqual(values.UseExternalPanelImage, harness.Dialog.UseExternalPanelImage);
            Assert.AreEqual(values.BeatorajaRootPath, harness.Dialog.BeatorajaRootPath);
            Assert.AreSame(optionIdentity, harness.Dialog.BeatorajaBmtHashOutputModeOptions);
            foreach (string property in new[] { nameof(harness.Dialog.EnableBeatorajaBmtOutput), nameof(harness.Dialog.KeepBeatorajaBmtFilesWhenOutputDisabled),
                nameof(harness.Dialog.RegisterBeatorajaBmtUrls), nameof(harness.Dialog.BeatorajaBmtHashOutputMode), nameof(harness.Dialog.BeatorajaRootPath),
                nameof(harness.Dialog.UseExternalPanelImage) }) { CollectionAssert.Contains(notifications, property); }
            CollectionAssert.DoesNotContain(notifications, string.Empty);
            Assert.AreEqual(saves, session.SaveCount);
            Assert.AreEqual(0, scoreInputs);
            Assert.AreEqual(0, harness.State.ScoreReloadCount);
            Assert.AreEqual(0, harness.Workspace.BmtRequests.Count);
            Assert.AreEqual(3, harness.Dialog.StartupSortCachePrewarmPriority);
            Assert.IsTrue(await values.Deferred.FlushAsync());
            Settings saved = TestSettingsFactory.OpenSettings(Path.Combine(directory.Path, "user.config"));
            Assert.AreEqual(3, saved.StartupSortCachePrewarmPriority);
            Assert.IsFalse(saved.EnableBeatorajaBmtOutput);
        }, nameof(ClosingDiscardsCandidatesAndKeepsConfirmedOrdinaryItems));
    }

    /// <summary>standaloneの実file diffで登録・配置を観測表記へ揃え、候補とscoreを保持します。LR2の管理階層と同じ公開保証は実Shellの通常出力代表へ分担します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public void FileDiffRootSpelling_PublishesConfirmedSettingsAndKeepsNextOutputPlacement()
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "scan-root-publication");
            Settings values = OpenPersistedSettings(directory.Path);
            string root = Directory.CreateDirectory(Path.Combine(directory.Path, "Music")).FullName;
            string chart = Path.Combine(root, "chart.bms");
            File.WriteAllText(chart, BmsLibraryInitializationTestSupport.CreateValidBmsText("Confirmed root"));
            string observedRoot = char.ToLowerInvariant(root[0]) + root[1..];
            string observedChart = Path.Combine(observedRoot, "chart.bms");
            (string SongDbPath, string ConfigPath, string BmsRoot) layout = CreateValidLr2Layout(directory.Path, [root]);
            values.OperationModeLR2DB = false;
            values.LR2RootPath = directory.Path;
            values.LR2SongDBPath = layout.SongDbPath;
            values.LR2ConfigXmlPath = layout.ConfigPath;
            values.BMSRootPath = root;
            values.StandaloneBmsRootPaths = StandaloneBmsRootPathSettings.Serialize([root]);
            values.BMSInstallDir = root;
            values.LR2CustomFolderOutputBaseDir = Directory.CreateDirectory(Path.Combine(root, "Output")).FullName;
            values.LR2CustomFolderOutputBaseDirRootType = Directory.CreateDirectory(Path.Combine(root, "RootOutput")).FullName;
            values.LR2CustomFolderAdditionalOutputBaseDirs = CustomFolderOutputBaseRegistry.SerializeBaseDirectories(
                [Directory.CreateDirectory(Path.Combine(root, "Additional")).FullName]);
            values.Save();
            var scanner = CapturedChartFileScanner.FromFixture([observedChart],
                new Dictionary<string, IEnumerable<string>> { [observedRoot] = [] }, [observedRoot]);
            var composition = new ApplicationComposition(settingsEditSession: new SettingsEditSession(values),
                uiScheduler: new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                applicationLifetime: TestApplicationContext.CreateLifetime(), cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(ApplicationPathSnapshot.FromExecutablePath(Path.Combine(directory.Path, "BeMusicSeeker.exe"))),
                rootFileEnumerator: new FastRootFileEnumerator(), chartFileScanner: scanner,
                dialogService: UndeclaredDialogs.Create());
            string database = composition.ApplicationPathSnapshot.StandaloneSongDbPath;
            Directory.CreateDirectory(Path.GetDirectoryName(database) ?? throw new InvalidOperationException());
            if (!File.Exists(database)) { File.WriteAllBytes(database, []); }
            var profile = new LibraryProfile(false, database, [root], null, null, false, false, false);
            BMSLibrary library = composition.CreateBmsLibrary(profile);
            using var harness = SettingsDialogHarness.Create(values, activeLibraryProfile: true, composition: composition);
            string candidate = Path.Combine(directory.Path, "Unconfirmed");
            harness.Dialog.BmsRootPathList.Add(candidate);
            var publications = new List<(long Version, long ScoreGeneration, string[] Roots, string Install)>();
            int confirmedNotifications = 0;
            harness.Dialog.PropertyChanged += (_, args) =>
            { if (args.PropertyName == nameof(SettingsDialogViewModel.ConfirmedBMSDirectories)) { Interlocked.Increment(ref confirmedNotifications); } };
            try
            {
                await Task.Run(() => library.InitializeScoresOnly([]));
                BMSLibrary.ScoreSnapshot beforeScore = library.CaptureScoreSnapshotForView();
                long version = library.BMSParentFolderListCacheVersion;
                composition.BmsRootRegistrations.Published += (_, _) => publications.Add((library.BMSParentFolderListCacheVersion,
                    library.GetScoreRuntimeStateForDiagnostics().SourceGeneration,
                    harness.Dialog.ConfirmedBMSDirectories.ToArray(), harness.Dialog.BMSInstallDir));
                LibraryFileInitializationResult result = await Task.Run(() => library.ReloadFileDiff(null));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(1, publications.Count);
                Assert.IsTrue(publications[0].Version > version);
                Assert.AreEqual(beforeScore.SourceGeneration, publications[0].ScoreGeneration);
                CollectionAssert.Contains(publications[0].Roots, observedRoot);
                Assert.AreEqual(observedRoot, publications[0].Install, false);
                Assert.IsTrue(Volatile.Read(ref confirmedNotifications) > 0);
                Assert.AreSame(beforeScore.PlayHistorySnapshot, library.CaptureScoreSnapshotForView().PlayHistorySnapshot);
                CollectionAssert.Contains(harness.Dialog.BmsRootPathList.ToArray(), candidate);
                CollectionAssert.Contains(harness.Dialog.ConfirmedBMSDirectories.ToArray(), observedRoot);
                Assert.AreEqual(observedRoot, harness.Dialog.BMSInstallDir);
                Settings fresh = TestSettingsFactory.OpenSettings(Path.Combine(directory.Path, "user.config"));
                Assert.AreEqual(observedRoot, fresh.BMSInstallDir, false);
                Assert.AreEqual(Path.Combine(observedRoot, "Output"), fresh.LR2CustomFolderOutputBaseDir, false);
                Assert.AreEqual(Path.Combine(observedRoot, "Output"), composition.CustomFolderOutputSettingsProvider().LR2CustomFolderOutputBaseDir, false);
                Assert.AreEqual(Path.Combine(observedRoot, "RootOutput"), composition.BmsLibraryOptionsProvider().LR2CustomFolderOutputBaseDirRootType, false);
                Assert.AreEqual(Path.Combine(observedRoot, "Additional"), composition.BmsLibraryOptionsProvider().LR2CustomFolderAdditionalOutputBaseDirs.Single(), false);
                Assert.AreEqual(observedRoot, result.Options.BMSInstallDir, false);
                LibraryFileInitializationResult next = await Task.Run(() => library.ReloadFileDiff(null));
                Assert.AreEqual(observedRoot, next.Options.BMSInstallDir, false);
                Assert.AreEqual(Path.Combine(observedRoot, "Output"), composition.CustomFolderOutputSettingsProvider().LR2CustomFolderOutputBaseDir, false);
                Assert.AreEqual(beforeScore.SourceGeneration, library.GetScoreRuntimeStateForDiagnostics().SourceGeneration);
                Assert.AreEqual(1, publications.Count, "二回目の同じ実返却で登録を再公開しません。");
            }
            finally { library.RequestStop("root-spelling-test"); }
        }, nameof(FileDiffRootSpelling_PublishesConfirmedSettingsAndKeepsNextOutputPlacement));
    }

    /// <summary>設定受理の予約拒否は三sectionとも保存・XML登録・後続準備より前で止まり、候補setterだけでは予約検査を行わない。</summary>
    [TestMethod]
    [DataRow("normal")]
    [DataRow("additional")]
    [DataRow("root")]
    [DoNotParallelize]
    public void OutputConfirmation_ReservedBaseKeepsAllMediaAndBackendUnchanged(string section)
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "reserved-output-acceptance");
            Settings values = OpenPersistedSettings(directory.Path);
            string lr2 = Path.Combine(directory.Path, "LR2");
            string manual = values.BMSRootPath;
            (string SongDbPath, string ConfigPath, string BmsRoot) layout = CreateValidLr2Layout(lr2, [manual]);
            string builtin = Directory.CreateDirectory(Path.Combine(lr2, "LR2files", "CustomFolder")).FullName;
            string sentinel = Path.Combine(builtin, "sentinel.lr2folder");
            File.WriteAllText(sentinel, "builtin");
            values.OperationModeLR2DB = true; values.LR2RootPath = lr2;
            values.LR2SongDBPath = layout.SongDbPath; values.LR2ConfigXmlPath = layout.ConfigPath;
            values.LR2CustomFolderOutputBaseDir = Directory.CreateDirectory(Path.Combine(directory.Path, "Normal")).FullName;
            values.LR2CustomFolderOutputBaseDirRootType = Directory.CreateDirectory(Path.Combine(directory.Path, "Root")).FullName;
            values.LR2CustomFolderAdditionalOutputBaseDirs = "[]"; values.Save();
            var dialogs = new RecordingDialogService { MessageResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK) };
            var failures = new List<Exception>();
            var composition = new ApplicationComposition(runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(), settingsEditSession: new SettingsEditSession(values), settingsDialogService: dialogs,
                reportSettingsApplyFailure: failures.Add, uiScheduler: new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                applicationLifetime: TestApplicationContext.CreateLifetime(), cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                dialogService: UndeclaredDialogs.Create());
            using var harness = SettingsDialogHarness.Create(values, activeLibraryProfile: true, composition: composition);
            byte[] settingsBefore = File.ReadAllBytes(Path.Combine(directory.Path, "user.config"));
            byte[] xmlBefore = File.ReadAllBytes(layout.ConfigPath);
            if (section == "normal") { harness.Dialog.LR2CustomFolderOutputDir = builtin; }
            else if (section == "root") { harness.Dialog.LR2CustomFolderAsRootOutputDir = builtin; }
            else { harness.Dialog.AddCustomFolderAdditionalOutputBaseDirs([builtin]); }
            Assert.AreEqual(0, dialogs.MessageCount, "候補では形式と従来衝突だけを検査します。");
            await harness.Dialog.CommitOutputSettingsAsync(section);
            Assert.AreEqual(1, dialogs.MessageCount);
            Assert.IsNotNull(dialogs.LastMessageText);
            StringAssert.Contains(dialogs.LastMessageText, builtin);
            Assert.AreEqual(0, failures.Count);
            Assert.IsFalse(harness.Output.BackendCalled);
            CollectionAssert.AreEqual(settingsBefore, File.ReadAllBytes(Path.Combine(directory.Path, "user.config")));
            CollectionAssert.AreEqual(xmlBefore, File.ReadAllBytes(layout.ConfigPath));
            Assert.AreEqual("builtin", File.ReadAllText(sentinel));
        }, nameof(OutputConfirmation_ReservedBaseKeepsAllMediaAndBackendUnchanged));
    }

    /// <summary>実section入口で旧禁止設定を順に訂正する。未訂正区分と候補を巻き込まず、追加集合を一件ずつ縮小し、ROOTは現在XMLの禁止exactだけを外して旧物理を保つ。</summary>
    [TestMethod]
    [DoNotParallelize]
    public void OutputCorrection_SectionsAndAdditionalShrinkKeepBuiltinFilesWithoutStartingBackend()
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "output-section-correction");
            Settings values = OpenPersistedSettings(directory.Path);
            string manual = values.BMSRootPath;
            string lr2 = Path.Combine(directory.Path, "LR2");
            string oldNormal = Path.Combine(lr2, "LR2files");
            string builtin = Path.Combine(oldNormal, "CustomFolder");
            string one = Path.Combine(builtin, "One"), two = Path.Combine(builtin, "Two"), unknown = Path.Combine(builtin, "Unclassified");
            (string SongDbPath, string ConfigPath, string BmsRoot) layout = CreateValidLr2Layout(lr2, [manual, lr2, oldNormal, builtin, one, two, unknown]);
            string[] sentinels = new[] { builtin, one, two, unknown }.Select(path => Path.Combine(path, "sentinel.lr2folder")).ToArray();
            foreach (string path in sentinels) { File.WriteAllText(path, "preserve-old-physical"); }
            values.OperationModeLR2DB = true; values.LR2RootPath = lr2;
            values.LR2SongDBPath = layout.SongDbPath; values.LR2ConfigXmlPath = layout.ConfigPath;
            values.LR2CustomFolderOutputBaseDir = oldNormal; values.LR2CustomFolderOutputBaseDirRootType = builtin;
            values.LR2CustomFolderAdditionalOutputBaseDirs = CustomFolderOutputBaseRegistry.SerializeBaseDirectories([one, two]); values.Save();
            var failures = new List<Exception>();
            var dialogs = new RecordingDialogService { MessageResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK), ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK) };
            var composition = new ApplicationComposition(runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(), settingsEditSession: new SettingsEditSession(values), settingsDialogService: dialogs,
                reportSettingsApplyFailure: failures.Add, uiScheduler: new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
                applicationLifetime: TestApplicationContext.CreateLifetime(), cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
                dialogService: UndeclaredDialogs.Create());
            using var harness = SettingsDialogHarness.Create(values, composition: composition);
            Lr2ConfigOwner xml = composition.ResolveLr2Config(layout.ConfigPath);
            string normal = Directory.CreateDirectory(Path.Combine(directory.Path, "SafeNormal")).FullName;
            harness.Dialog.LR2CustomFolderOutputDir = normal;
            await harness.Dialog.CommitOutputSettingsAsync("normal");
            Settings Fresh() => TestSettingsFactory.OpenSettings(Path.Combine(directory.Path, "user.config"));
            Assert.AreEqual(normal, Fresh().LR2CustomFolderOutputBaseDir);
            Assert.AreEqual(builtin, Fresh().LR2CustomFolderOutputBaseDirRootType);
            CollectionAssert.AreEqual(new[] { one, two }, CustomFolderOutputBaseRegistry.DeserializeBaseDirectories(Fresh().LR2CustomFolderAdditionalOutputBaseDirs).ToArray());
            string unselected = Path.Combine(directory.Path, "UnselectedNormal");
            harness.Dialog.LR2CustomFolderOutputDir = unselected;
            foreach (string removed in new[] { one, two })
            {
                harness.Dialog.SelectedCustomFolderAdditionalOutputBaseDir = removed;
                harness.Dialog.RemoveSelectedCustomFolderAdditionalOutputBaseDir();
                await harness.Dialog.CommitOutputSettingsAsync("additional");
                CollectionAssert.DoesNotContain(xml.Capture().RegisteredRoots.ToArray(), removed);
                Assert.AreEqual(normal, Fresh().LR2CustomFolderOutputBaseDir);
                Assert.AreEqual(unselected, harness.Dialog.LR2CustomFolderOutputDir);
            }
            string extra = Directory.CreateDirectory(Path.Combine(directory.Path, "SafeExtra")).FullName;
            harness.Dialog.AddCustomFolderAdditionalOutputBaseDirs([extra]);
            await harness.Dialog.CommitOutputSettingsAsync("additional");
            string root = Directory.CreateDirectory(Path.Combine(directory.Path, "SafeRoot")).FullName;
            harness.Dialog.LR2CustomFolderAsRootOutputDir = root;
            await harness.Dialog.CommitOutputSettingsAsync("root");
            Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
            Assert.AreEqual(0, dialogs.MessageCount);
            Assert.IsFalse(harness.Output.BackendCalled);
            Assert.AreEqual(0, harness.State.InitializeCount);
            Assert.IsTrue(harness.Dialog.IsInitialEnvironment);
            Assert.AreEqual(root, Fresh().LR2CustomFolderOutputBaseDirRootType);
            CollectionAssert.AreEqual(new[] { extra }, CustomFolderOutputBaseRegistry.DeserializeBaseDirectories(Fresh().LR2CustomFolderAdditionalOutputBaseDirs).ToArray());
            CollectionAssert.AreEquivalent(new[] { manual, lr2, normal, extra }, xml.Capture().RegisteredRoots.ToArray());
            CollectionAssert.AreEquivalent(xml.Capture().RegisteredRoots.ToArray(), TestLr2ConfigFactory.Load(layout.ConfigPath).GetBMSSearchDirectoriesForChangeTracking().ToArray());
            Assert.AreEqual(root, composition.CustomFolderOutputSettingsProvider().LR2CustomFolderOutputBaseDirRootType);
            foreach (string path in sentinels) { Assert.AreEqual("preserve-old-physical", File.ReadAllText(path)); }
        }, nameof(OutputCorrection_SectionsAndAdditionalShrinkKeepBuiltinFilesWithoutStartingBackend));
    }

    private static Settings OpenPersistedSettings(string root)
    {
        Settings values = TestSettingsFactory.OpenSettings(Path.Combine(root, "user.config"));
        string bms = Directory.CreateDirectory(Path.Combine(root, "library")).FullName;
        values.OperationModeLR2DB = false; values.StandaloneBmsRootPaths = bms; values.BMSRootPath = bms; values.BMSInstallDir = bms;
        values.BeatorajaRootPath = string.Empty; values.ScoreSource = ActiveScoreSource.Lr2; values.EnableBeatorajaBmtOutput = false;
        values.UseExternalPanelImage = false; values.UsePlayeruBMplay = false; values.UsePlayerLR2body = false; values.UsePlayerBMIIDXView = false;
        values.ScanBmsFilesOnStartup = false; values.RightClickActionsJson = RightClickActionSettingsDefaults.SerializedJson;
        values.Save(); return values;
    }

    /// <summary>
    /// 条件：確定済みの登録がある単独モード・LR2連携モードで、BMSディレクトリを追加する。追加の組合せは、候補の子・候補の親・大文字化して末尾に区切りを付けた同一パス・同じ追加内の親子・確定前に追加した候補の子（以上は拒否）と、名前の先頭だけが同じ兄弟・候補から外した確定登録の子（以上は受理）です。
    /// 期待結果：拒否では候補の並びが変わらず、エラー通知（重なりの文言・エラー見出し）がちょうど一件で確認ダイアログはなく、user.config（LR2連携ではXMLも）のバイト列が変わりません。受理では候補へ加わり、通知がなく、保存もしません。
    /// 検出する誤り：文字列の前方一致で判定する、片方向だけ判定する、同じ追加内の組を見ない、確定一覧と比べる、大小文字・末尾の区切りの違いを見落とす、単独モードだけ素通しにする、拒否で一部だけ候補へ加える。
    /// </summary>
    [TestMethod]
    [DataRow("standalone", "child-of-candidate")]
    [DataRow("standalone", "parent-of-candidate")]
    [DataRow("standalone", "same-case-separator")]
    [DataRow("standalone", "batch-parent-child")]
    [DataRow("standalone", "child-of-unconfirmed-candidate")]
    [DataRow("standalone", "prefix-sibling")]
    [DataRow("standalone", "child-of-removed-confirmed")]
    [DataRow("lr2", "child-of-candidate")]
    [DataRow("lr2", "parent-of-candidate")]
    [DataRow("lr2", "same-case-separator")]
    [DataRow("lr2", "batch-parent-child")]
    [DataRow("lr2", "child-of-unconfirmed-candidate")]
    [DataRow("lr2", "prefix-sibling")]
    [DataRow("lr2", "child-of-removed-confirmed")]
    [DoNotParallelize]
    public void BmsRootAddition_RejectsSameOrNestedRootsAndAcceptsPrefixSibling(string mode, string relation)
    {
        RunOnUiDispatcher(async () =>
        {
            bool lr2 = mode == "lr2";
            using var directory = new TemporaryDirectory(CaseWorkspace, "bms-root-add");
            string library = Path.Combine(directory.Path, "roots");
            string parent = Directory.CreateDirectory(Path.Combine(library, "p")).FullName;
            string child = Directory.CreateDirectory(Path.Combine(parent, "c")).FullName;
            string other = Directory.CreateDirectory(Path.Combine(library, "q")).FullName;
            string otherChild = Directory.CreateDirectory(Path.Combine(other, "c")).FullName;
            string prefixSibling = Directory.CreateDirectory(Path.Combine(library, "p2")).FullName;
            string unrelated = Directory.CreateDirectory(Path.Combine(library, "x")).FullName;
            string[] confirmed = relation switch
            {
                "parent-of-candidate" => [child],
                "child-of-removed-confirmed" => [parent, unrelated],
                _ => [parent],
            };
            (Settings values, string? xmlPath) = PrepareBmsRegistration(directory.Path, lr2, confirmed, confirmed[0]);
            string configPath = Path.Combine(directory.Path, "user.config");
            var dialogs = new RecordingDialogService();
            using var harness = SettingsDialogHarness.Create(values, activeLibraryProfile: true, dialogs: dialogs);
            SettingsDialogViewModel dialog = harness.Dialog;
            if (relation == "child-of-removed-confirmed") { await dialog.RemoveBmsSearchRootPathAsync(parent); }
            if (relation == "child-of-unconfirmed-candidate")
            {
                await dialog.AddBmsSearchRootPathsAsync([other]);
                Assert.AreEqual(0, dialogs.MessageCount);
            }
            string[] toAdd = relation switch
            {
                "child-of-candidate" => [child],
                "parent-of-candidate" => [parent],
                "same-case-separator" => [parent.ToUpperInvariant() + Path.DirectorySeparatorChar],
                "batch-parent-child" => [other, otherChild],
                "child-of-unconfirmed-candidate" => [otherChild],
                "prefix-sibling" => [prefixSibling],
                "child-of-removed-confirmed" => [child],
                _ => throw new ArgumentOutOfRangeException(nameof(relation)),
            };
            bool rejected = relation is not ("prefix-sibling" or "child-of-removed-confirmed");
            string[] candidatesBefore = dialog.AvailableBMSDirectories.ToArray();
            byte[] configBefore = File.ReadAllBytes(configPath);
            byte[]? xmlBefore = xmlPath is null ? null : File.ReadAllBytes(xmlPath);
            int messagesBefore = dialogs.MessageCount;

            await dialog.AddBmsSearchRootPathsAsync(toAdd);

            CollectionAssert.AreEqual(configBefore, File.ReadAllBytes(configPath));
            if (xmlPath is not null) { CollectionAssert.AreEqual(xmlBefore, File.ReadAllBytes(xmlPath)); }
            Assert.AreEqual(0, dialogs.ConfirmationCount);
            if (rejected)
            {
                CollectionAssert.AreEqual(candidatesBefore, dialog.AvailableBMSDirectories.ToArray());
                Assert.AreEqual(messagesBefore + 1, dialogs.MessageCount);
                Assert.AreEqual(Resources.Error_BmsSearchDirectoriesOverlap, dialogs.LastMessageText);
                Assert.AreEqual(Resources.Error, dialogs.LastMessageCaption);
            }
            else
            {
                Assert.AreEqual(messagesBefore, dialogs.MessageCount);
                foreach (string added in toAdd)
                {
                    Assert.IsTrue(dialog.AvailableBMSDirectories.Contains(added, StringComparer.OrdinalIgnoreCase), added);
                }
            }
        }, nameof(BmsRootAddition_RejectsSameOrNestedRootsAndAcceptsPrefixSibling));
    }

    /// <summary>
    /// 条件：旧版で保存された確定登録 {P, P\C} を追加検査を通さずに書き込み、無関係な D を追加してから確定し、次に C を外して確定する。単独モードとLR2連携モードの両方で行う。
    /// 期待結果：D の追加は受理される。そのままの確定は両モードで拒否され、通知は親 P と子 P\C の書式どおり一件で、媒体のバイト列・確定一覧・差分再読込みが変わらず候補 {P, C, D} も保たれる。C を外した確定は {P, D} を保存・公開し、通知は増えず、不備の一覧からBMSディレクトリの行が消える。
    /// 検出する誤り：保存前の親子検査に単独モードの分岐が残る、確定済みの親子が無関係な追加を妨げる、拒否時に媒体や確定一覧を変える、片方を外しても保存できない。
    /// </summary>
    [TestMethod]
    [DataRow("standalone")]
    [DataRow("lr2")]
    [DoNotParallelize]
    public void BmsRootConfirmation_RejectsNestedFinalListInBothModesUntilOneIsRemoved(string mode)
    {
        RunOnUiDispatcher(async () =>
        {
            bool lr2 = mode == "lr2";
            using var directory = new TemporaryDirectory(CaseWorkspace, "bms-root-nested-confirm");
            string library = Path.Combine(directory.Path, "roots");
            string parent = Directory.CreateDirectory(Path.Combine(library, "p")).FullName;
            string child = Directory.CreateDirectory(Path.Combine(parent, "c")).FullName;
            string unrelated = Directory.CreateDirectory(Path.Combine(library, "d")).FullName;
            (Settings values, string? xmlPath) = PrepareBmsRegistration(directory.Path, lr2, [parent, child], parent);
            string configPath = Path.Combine(directory.Path, "user.config");
            var dialogs = new RecordingDialogService();
            using var harness = SettingsDialogHarness.Create(values, activeLibraryProfile: true, dialogs: dialogs);
            SettingsDialogViewModel dialog = harness.Dialog;
            string[] confirmedBefore = dialog.ConfirmedBMSDirectories.ToArray();
            CollectionAssert.AreEquivalent(new[] { parent, child }, confirmedBefore);

            await dialog.AddBmsSearchRootPathsAsync([unrelated]);

            Assert.AreEqual(0, dialogs.MessageCount, "確定済みの親子は、無関係な追加を妨げません。");
            CollectionAssert.AreEquivalent(new[] { parent, child, unrelated }, dialog.AvailableBMSDirectories.ToArray());
            byte[] configBefore = File.ReadAllBytes(configPath);
            byte[]? xmlBefore = xmlPath is null ? null : File.ReadAllBytes(xmlPath);
            int reloads = harness.State.FileDiffReloadCount;

            await dialog.CommitBmsRootsAsync();

            Assert.AreEqual(1, dialogs.MessageCount);
            Assert.AreEqual(
                string.Format(lr2 ? Resources.Validation_NestedBmsSearchRootPathsFormat : Resources.Validation_NestedStandaloneBmsRootPathsFormat,
                    string.Format(Resources.Validation_NestedBmsSearchRootPathLineFormat, parent, child)),
                dialogs.LastMessageText);
            CollectionAssert.AreEqual(configBefore, File.ReadAllBytes(configPath));
            if (xmlPath is not null) { CollectionAssert.AreEqual(xmlBefore, File.ReadAllBytes(xmlPath)); }
            CollectionAssert.AreEqual(confirmedBefore, dialog.ConfirmedBMSDirectories.ToArray());
            Assert.AreEqual(reloads, harness.State.FileDiffReloadCount);
            CollectionAssert.AreEquivalent(new[] { parent, child, unrelated }, dialog.AvailableBMSDirectories.ToArray());

            await dialog.RemoveBmsSearchRootPathAsync(child);
            await dialog.CommitBmsRootsAsync();

            Assert.AreEqual(1, dialogs.MessageCount, "一方を外した確定は通知を出しません。");
            CollectionAssert.AreEquivalent(new[] { parent, unrelated }, dialog.ConfirmedBMSDirectories.ToArray());
            Assert.AreEqual(reloads + 1, harness.State.FileDiffReloadCount);
            Assert.IsFalse(dialog.Deficiencies.Any(item => item.Field == SettingsDeficiencyField.BmsDirectories),
                SettingsDeficiency.FormatDiagnostic(dialog.Deficiencies));
        }, nameof(BmsRootConfirmation_RejectsNestedFinalListInBothModesUntilOneIsRemoved));
    }

    /// <summary>確定登録を追加検査を通さずに直接書き込み、導入先を指定して保存します。LR2連携では設定XMLの検索ルートへ直接書きます。</summary>
    private static (Settings Values, string? XmlPath) PrepareBmsRegistration(string directory, bool lr2, IReadOnlyList<string> roots, string install)
    {
        Settings values = OpenPersistedSettings(directory);
        string? xmlPath = null;
        if (lr2)
        {
            (string SongDbPath, string ConfigPath, string BmsRoot) layout = CreateValidLr2Layout(directory, roots);
            xmlPath = layout.ConfigPath;
            values.OperationModeLR2DB = true;
            values.LR2RootPath = directory; values.LR2ConfigXmlPath = layout.ConfigPath; values.LR2SongDBPath = layout.SongDbPath;
        }
        else
        {
            values.StandaloneBmsRootPaths = StandaloneBmsRootPathSettings.Serialize(roots);
            values.BMSRootPath = roots[0];
        }
        values.BMSInstallDir = install;
        values.Save();
        return (values, xmlPath);
    }

    private static void RunOnUiDispatcher(Func<Task> operation, string operationName)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            string previousTheme = Settings.Default.AppearanceTheme;
            CultureInfo? previousCulture = Resources.Culture;
            try
            {
                TestUiDispatcherHost.AwaitTaskOnDispatcher(operation(), operationName);
            }
            finally
            {
                Settings.Default.AppearanceTheme = previousTheme;
                AppThemeService.ApplyTheme(previousTheme);
                if (previousCulture is null)
                {
                    Resources.Culture = null;
                }
                else
                {
                    ResourceService.Current.ChangeCulture(previousCulture.Name);
                }
            }
        });
    }

    private static (string SongDbPath, string ConfigPath, string BmsRoot) CreateValidLr2Layout(
        string root,
        IReadOnlyList<string>? bmsRoots = null)
    {
        string songDbPath = Path.Combine(root, "LR2files", "Database", "song.db");
        string configPath = Path.Combine(root, "LR2files", "Config", "config.xml");
        string bmsRoot = Path.Combine(root, "BMS");
        IReadOnlyList<string> searchRoots = bmsRoots ?? [bmsRoot];
        Directory.CreateDirectory(Path.GetDirectoryName(songDbPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
        foreach (string searchRoot in searchRoots)
        {
            Directory.CreateDirectory(searchRoot);
        }
        File.WriteAllBytes(songDbPath, []);
        File.WriteAllText(configPath, "<config><system /><jukebox /></config>");

        LR2Config config = BeMusicSeeker.TestSupport.Components.TestLr2ConfigFactory.Load(configPath);
        config.SetBMSSearchDirectories(searchRoots);
        config.Save(config.ConfigFilePath);
        return (songDbPath, configPath, bmsRoot);
    }

    private static SettingsIntegerField GetNetworkField(SettingsDialogViewModel dialog, string name)
        => (SettingsIntegerField)typeof(SettingsDialogViewModel).GetProperty(name + "Field")!.GetValue(dialog)!;

    private static int ReadNetworkSetting(Settings settings, string name)
        => (int)typeof(Settings).GetProperty(name)!.GetValue(settings)!;

    /// <summary>
    /// 条件：通信設定の各整数欄で、下限・上限ちょうど・前後に空白を付けた値と、空・空白だけ・整数以外・範囲外（下限-1・上限+1・負数。下限が1以上の欄では0）・int64を超える桁を入力する。最後に、無効な入力を残したまま設定画面を表示し直す。
    /// 期待結果：有効な値は即時に確定し、保存完了後は新しい読取り口から復元できます。無効な値は確定も保存もせず、入力文字列と下限・上限を含むエラーを表示します。再表示すると直前の確定値を表示します。
    /// 検出する誤り：範囲外の丸め、空・整数以外の保存、無効入力による保存値の巻き戻し、入力文字列の消去、上限・下限の取り違え、欄ごとの範囲の混同。
    /// </summary>
    [TestMethod]
    [DataRow("ExternalTableSyncMaxConcurrency", 32, 1, 64)]
    [DataRow("UrlDownloadMaxFileSizeMiB", 512, 1, 16384)]
    [DataRow("UrlDownloadPageLimitMiB", 10, 1, 512)]
    [DataRow("UrlDownloadIdleTimeoutSeconds", 30, 5, 600)]
    [DataRow("PlaylistUrlImportConcurrency", 5, 1, 16)]
    [DataRow("ExternalTableRequestTimeoutSeconds", 300, 10, 3600)]
    [DataRow("ExternalTableHtmlLimitMiB", 10, 1, 512)]
    [DataRow("ExternalTableJsonLimitMiB", 100, 1, 512)]
    [DataRow("BmsCollectionConcurrency", 5, 1, 16)]
    [DataRow("UrlDownloadHostConcurrency", 5, 1, 16)]
    [DataRow("BmsSearchRequestIntervalMilliseconds", 600, 0, 10000)]
    [DoNotParallelize]
    public void NetworkField_SavesValidIntegersAndKeepsSavedValueOnInvalidInput(string name, int defaultValue, int minimum, int maximum)
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "network-field-" + name);
            Settings values = OpenPersistedSettings(directory.Path);
            string path = Path.Combine(directory.Path, "user.config");
            var failures = new List<Exception>();
            using var harness = SettingsDialogHarness.Create(values, reportApplyFailure: failures.Add);
            SettingsIntegerField field = GetNetworkField(harness.Dialog, name);
            void AssertAccepted(int expected, string condition)
            {
                Assert.AreEqual(expected, ReadNetworkSetting(values, name), condition + "（確定値）");
                Assert.AreEqual(expected.ToString(CultureInfo.InvariantCulture), field.Text.Trim(), condition + "（表示）");
            }

            AssertAccepted(defaultValue, "既定値");
            Assert.AreEqual(string.Empty, field.ValidationStatus);
            foreach (int accepted in new[] { minimum, maximum })
            {
                field.Text = accepted.ToString(CultureInfo.InvariantCulture);
                AssertAccepted(accepted, "上限・下限ちょうど");
            }
            int good = minimum + 1;
            field.Text = "  " + good.ToString(CultureInfo.InvariantCulture) + "  ";
            AssertAccepted(good, "前後の空白付き");
            Assert.AreEqual(defaultValue, ReadNetworkSetting(TestSettingsFactory.OpenSettings(path), name));
            Assert.IsTrue(await values.Deferred.FlushAsync());
            Assert.AreEqual(good, ReadNetworkSetting(TestSettingsFactory.OpenSettings(path), name));
            // 照会間隔の0は有効値なので、範囲内の整数は無効値から外します。
            string[] invalidInputs = new[] { "", "   ", "abc", "1.5", (minimum - 1).ToString(CultureInfo.InvariantCulture), (maximum + 1).ToString(CultureInfo.InvariantCulture), "0", "-1", "99999999999999999999" }
                .Where(text => !(int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) && number >= minimum && number <= maximum))
                .Distinct().ToArray();
            foreach (string invalid in invalidInputs)
            {
                field.Text = invalid;
                Assert.AreEqual(invalid, field.Text, "入力した文字列は残します。");
                Assert.AreEqual("Error", field.ValidationStatus);
                StringAssert.Contains(field.ValidationMessage, minimum.ToString(CultureInfo.InvariantCulture));
                StringAssert.Contains(field.ValidationMessage, maximum.ToString(CultureInfo.InvariantCulture));
                Assert.AreEqual(good, ReadNetworkSetting(values, name), "'" + invalid + "' は確定値を変えません。");
                Assert.IsFalse(values.Deferred.HasPending, "'" + invalid + "' は保存を要求しません。");
            }
            int recoveredValue = name == nameof(Settings.BmsCollectionConcurrency) ? defaultValue : maximum;
            field.Text = recoveredValue.ToString(CultureInfo.InvariantCulture);
            Assert.AreEqual(string.Empty, field.ValidationStatus, "有効な値の確定でエラーが消えます。");
            Assert.AreEqual(string.Empty, field.ValidationMessage);
            field.Text = "abc";
            harness.Dialog.SetPresentationActive(false);
            harness.Dialog.SetPresentationActive(true);
            Assert.AreEqual(recoveredValue.ToString(CultureInfo.InvariantCulture), field.Text, "表示し直すと直前の確定値を表示します。");
            Assert.AreEqual(string.Empty, field.ValidationStatus, "表示し直すと入力エラーが消えます。");
            harness.Dialog.SetPresentationActive(false);
            Assert.AreEqual(0, failures.Count);
            Assert.IsTrue(await values.Deferred.FlushAsync());
            Assert.AreEqual(recoveredValue, ReadNetworkSetting(TestSettingsFactory.OpenSettings(path), name));
        }, nameof(NetworkField_SavesValidIntegersAndKeepsSavedValueOnInvalidInput) + "." + name);
    }

    /// <summary>
    /// 条件：BMS SEARCH への照会間隔の確定値を599・0・600・10000にし、無効な入力もする。確定値が599の画面を開き直す。同時取得数は1と16にする。
    /// 期待結果：599と0では警告文言（リソースの値）とWarning、600と10000では何も出さない。無効入力では範囲のError。確定値が599なら開き直してもWarning。同時取得数は警告を出さない。
    /// 検出する誤り：警告の閾値の取り違え、0の拒否、開き直しでの警告の消失、同時取得数への警告の付与。
    /// </summary>
    [TestMethod]
    [DoNotParallelize]
    public void NetworkField_BmsSearchIntervalWarnsBelowSixHundredAndHostConcurrencyNeverWarns()
    {
        RunOnUiDispatcher(() =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "network-field-interval-warning");
            Settings values = OpenPersistedSettings(directory.Path);
            using var harness = SettingsDialogHarness.Create(values);
            SettingsIntegerField interval = harness.Dialog.BmsSearchRequestIntervalMillisecondsField;
            foreach ((string text, bool warns) in new[] { ("599", true), ("0", true), ("600", false), ("10000", false) })
            {
                interval.Text = text;
                Assert.AreEqual(warns ? "Warning" : string.Empty, interval.ValidationStatus, text);
                Assert.AreEqual(warns ? Resources.Network_bmssearch_interval_warning : string.Empty, interval.ValidationMessage, text);
            }
            interval.Text = "10001";
            Assert.AreEqual("Error", interval.ValidationStatus);
            interval.Text = "599";
            harness.Dialog.SetPresentationActive(false);
            harness.Dialog.SetPresentationActive(true);
            Assert.AreEqual("Warning", interval.ValidationStatus, "確定値が599なら開き直しても警告します。");
            Assert.AreEqual(Resources.Network_bmssearch_interval_warning, interval.ValidationMessage);

            SettingsIntegerField host = harness.Dialog.UrlDownloadHostConcurrencyField;
            foreach (string text in new[] { "1", "16" })
            {
                host.Text = text;
                Assert.AreEqual(string.Empty, host.ValidationStatus, text);
                Assert.AreEqual(string.Empty, host.ValidationMessage, text);
            }
            harness.Dialog.SetPresentationActive(false);
            return Task.CompletedTask;
        }, nameof(NetworkField_BmsSearchIntervalWarnsBelowSixHundredAndHostConcurrencyNeverWarns));
    }

    /// <summary>
    /// 条件：外部表のHTML上限512とJSON上限1を保存し、ファイル取得の待ち時間と配布ページ上限に無効な値を入力してから別の欄を保存する。続けて設定画面を表示し直す。
    /// 期待結果：大小関係は制約されず両方保存できる。ある欄の入力エラーは別の欄の保存を妨げず、表示し直すと全欄が保存値を表示してエラーが消える。
    /// 検出する誤り：HTML上限とJSON上限の大小関係の検査、欄をまたぐエラーの波及、表示し直しでのエラーの残存。
    /// </summary>
    [TestMethod]
    [DoNotParallelize]
    public void NetworkFields_AreIndependentAndReopenShowsSavedValues()
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "network-field-independent");
            Settings values = OpenPersistedSettings(directory.Path);
            string path = Path.Combine(directory.Path, "user.config");
            using var harness = SettingsDialogHarness.Create(values);
            SettingsDialogViewModel dialog = harness.Dialog;
            dialog.ExternalTableHtmlLimitMiBField.Text = "512";
            dialog.ExternalTableJsonLimitMiBField.Text = "1";
            Assert.AreEqual(512, values.ExternalTableHtmlLimitMiB);
            Assert.AreEqual(1, values.ExternalTableJsonLimitMiB);

            dialog.UrlDownloadIdleTimeoutSecondsField.Text = "4";
            dialog.UrlDownloadPageLimitMiBField.Text = "513";
            Assert.AreEqual("Error", dialog.UrlDownloadIdleTimeoutSecondsField.ValidationStatus);
            dialog.ExternalTableRequestTimeoutSecondsField.Text = "3600";
            Assert.AreEqual(3600, values.ExternalTableRequestTimeoutSeconds, "別の欄の入力エラーは確定を妨げません。");
            Assert.AreEqual(string.Empty, dialog.ExternalTableRequestTimeoutSecondsField.ValidationStatus);
            Assert.AreEqual("Error", dialog.UrlDownloadIdleTimeoutSecondsField.ValidationStatus, "エラーは別の欄の確定で消えません。");
            Assert.AreEqual("Error", dialog.UrlDownloadPageLimitMiBField.ValidationStatus);

            dialog.SetPresentationActive(false);
            dialog.SetPresentationActive(true);
            Assert.AreEqual("30", dialog.UrlDownloadIdleTimeoutSecondsField.Text, "表示し直すと確定値を表示します。");
            Assert.AreEqual(string.Empty, dialog.UrlDownloadIdleTimeoutSecondsField.ValidationStatus);
            Assert.AreEqual(string.Empty, dialog.UrlDownloadIdleTimeoutSecondsField.ValidationMessage);
            Assert.AreEqual("10", dialog.UrlDownloadPageLimitMiBField.Text);
            Assert.AreEqual(string.Empty, dialog.UrlDownloadPageLimitMiBField.ValidationStatus);
            dialog.SetPresentationActive(false);
            Assert.IsTrue(await values.Deferred.FlushAsync());
            Settings saved = TestSettingsFactory.OpenSettings(path);
            Assert.AreEqual(512, saved.ExternalTableHtmlLimitMiB);
            Assert.AreEqual(1, saved.ExternalTableJsonLimitMiB);
            Assert.AreEqual(3600, saved.ExternalTableRequestTimeoutSeconds);
            Assert.AreEqual(30, saved.UrlDownloadIdleTimeoutSeconds);
            Assert.AreEqual(10, saved.UrlDownloadPageLimitMiB);
        }, nameof(NetworkFields_AreIndependentAndReopenShowsSavedValues));
    }

    /// <summary>自動整理の切替えは項目だけを即時に保存し、手動削除はOFFかつほかの設定操作がない間だけ始められます。保存に失敗した切替えは保存済みの値と可否を保ちます。</summary>
    [TestMethod]
    [DoNotParallelize]
    public void AutoCleanTempDirectory_SavesImmediatelyAndGatesManualCleanup()
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "auto-clean-temp");
            Settings values = OpenPersistedSettings(directory.Path);
            string configPath = Path.Combine(directory.Path, "user.config");
            var failures = new List<Exception>();
            using var harness = SettingsDialogHarness.Create(values, reportApplyFailure: failures.Add);
            SettingsDialogViewModel dialog = harness.Dialog;
            var changes = new List<string?>();
            dialog.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
            Assert.IsTrue(dialog.AutoCleanTempDirectory);
            Assert.IsFalse(dialog.CanCleanUpTemporaryFiles);
            await dialog.CleanUpTemporaryFilesCoreAsync();
            Assert.AreEqual(0, harness.State.CleanUpCount);

            dialog.AutoCleanTempDirectory = false;
            Assert.IsFalse(TestSettingsFactory.OpenSettings(configPath).AutoCleanTempDirectory);
            Assert.IsTrue(dialog.CanCleanUpTemporaryFiles);
            CollectionAssert.Contains(changes, nameof(SettingsDialogViewModel.CanCleanUpTemporaryFiles));

            changes.Clear();
            var other = new TaskCompletionSource();
            Task operation = dialog.RunSettingsOperationAsync(() => other.Task);
            Assert.IsFalse(dialog.CanCleanUpTemporaryFiles, "ほかの設定操作の間は始められません。");
            CollectionAssert.Contains(changes, nameof(SettingsDialogViewModel.CanCleanUpTemporaryFiles));
            other.SetResult();
            await operation;
            Assert.IsTrue(dialog.CanCleanUpTemporaryFiles);
            await dialog.CleanUpTemporaryFilesCoreAsync();
            Assert.AreEqual(1, harness.State.CleanUpCount);

            using (File.Open(configPath, FileMode.Open, FileAccess.Read, FileShare.Read)) { dialog.AutoCleanTempDirectory = true; }
            Assert.AreEqual(1, failures.Count);
            Assert.IsFalse(dialog.AutoCleanTempDirectory);
            Assert.IsTrue(dialog.CanCleanUpTemporaryFiles);
            dialog.AutoCleanTempDirectory = true;
            Assert.IsTrue(TestSettingsFactory.OpenSettings(configPath).AutoCleanTempDirectory);
            Assert.IsFalse(dialog.CanCleanUpTemporaryFiles);
        }, nameof(AutoCleanTempDirectory_SavesImmediatelyAndGatesManualCleanup));
    }

    /// <summary>
    /// 条件：一時フォルダ欄へ、空・空白だけ・前後に空白を付けた既存フォルダー・相対パス・存在しないフォルダー・`BeMusicSeeker` の位置にファイルがあるフォルダー・登録BMSルート自身と配下（末尾区切り・大文字小文字違いを含む）・名前の先頭だけが同じ兄弟・登録ルートが管理ルートと一致する指定・登録ルートが管理ルートの配下にある指定を入力する。
    /// 期待結果：受理は空（既定）と、完全修飾・存在・使い捨ての確立に成功・管理ルートが登録ルートの中でないものだけで、その項目だけを前後の空白を除いて保存する。拒否は保存せず、Errorと理由の種類ごとの文言を出し、保存済みの値を表示と保存の両方で保つ。検査が作ったファイル・フォルダーは成功・失敗とも残さず、検査の前から存在した `BeMusicSeeker` とその中身は変えない。画面を表示し直すと拒否が消える。
    /// 検出する誤り：検査の取りこぼしと過剰拒否、拒否時の保存、他の項目の巻込み、検査の残骸、既存の管理フォルダーの破壊、包含判定の末尾区切り・大文字小文字・接頭辞の誤り。
    /// </summary>
    [TestMethod]
    [DoNotParallelize]
    public void TempDirectoryField_AcceptsOnlyUsableFoldersOutsideBmsRootsAndKeepsSavedValueOnRejection()
    {
        RunOnUiDispatcher(() =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "temp-directory-field");
            string baseDir = directory.Path;
            Settings values = OpenPersistedSettings(baseDir);
            string configPath = Path.Combine(baseDir, "user.config");
            var failures = new List<Exception>();
            using var harness = SettingsDialogHarness.Create(values, reportApplyFailure: failures.Add);
            SettingsDialogViewModel dialog = harness.Dialog;
            string work = Directory.CreateDirectory(Path.Combine(baseDir, "work")).FullName;
            string bms = Directory.CreateDirectory(Path.Combine(baseDir, "bms")).FullName;
            string bmsInner = Directory.CreateDirectory(Path.Combine(bms, "inner")).FullName;
            string bmsSibling = Directory.CreateDirectory(Path.Combine(baseDir, "bms2")).FullName;
            string blocked = Directory.CreateDirectory(Path.Combine(baseDir, "blocked")).FullName;
            File.WriteAllText(Path.Combine(blocked, "BeMusicSeeker"), "blocker");
            void SetRoots(params string[] roots)
            {
                values.StandaloneBmsRootPaths = StandaloneBmsRootPathSettings.Serialize(roots);
                values.BMSRootPath = roots[0];
            }
            SetRoots(bms);
            string encoderBefore = values.EncoderExeDir;
            string[] ListEntries(string folder) => [.. Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal)!];

            void AssertAccepted(string input, string expectedSaved, string condition)
            {
                dialog.TempDirectoryPath = input;
                Assert.AreEqual(string.Empty, dialog.TempDirectoryValidationStatus, condition);
                Assert.AreEqual(string.Empty, dialog.TempDirectoryValidationMessage, condition);
                Assert.AreEqual(expectedSaved, values.TempDirectoryPath, condition + "（確定値）");
                Assert.AreEqual(expectedSaved, TestSettingsFactory.OpenSettings(configPath).TempDirectoryPath, condition + "（新しい読取り口）");
                Assert.AreEqual(expectedSaved, dialog.TempDirectoryPath, condition + "（表示）");
                Assert.AreEqual(encoderBefore, values.EncoderExeDir, condition + "（他の項目は変えない）");
            }
            void AssertRejected(string input, string expectedMessage, string condition)
            {
                string before = values.TempDirectoryPath;
                dialog.TempDirectoryPath = input;
                Assert.AreEqual("Error", dialog.TempDirectoryValidationStatus, condition);
                Assert.AreEqual(expectedMessage, dialog.TempDirectoryValidationMessage, condition);
                Assert.AreEqual(before, values.TempDirectoryPath, condition + "（確定値）");
                Assert.AreEqual(before, TestSettingsFactory.OpenSettings(configPath).TempDirectoryPath, condition + "（新しい読取り口）");
                Assert.AreEqual(before, dialog.TempDirectoryPath, condition + "（表示は保存済みの値）");
            }

            // 受理：前後の空白を除き、検査が作った管理フォルダーとセッションを残さない。
            AssertAccepted("  " + work + "  ", work, "前後に空白を付けた既存フォルダー");
            Assert.AreEqual(0, ListEntries(work).Length, "検査が作ったファイル・フォルダーを残さない。");
            AssertAccepted("", string.Empty, "空");
            AssertAccepted(work, work, "既存フォルダー");
            AssertAccepted("   ", string.Empty, "空白だけ");

            // 検査の前から存在した管理フォルダーとその中身は変えない。
            string managed = Directory.CreateDirectory(Path.Combine(work, "BeMusicSeeker")).FullName;
            File.WriteAllText(Path.Combine(managed, "keep.txt"), "keep");
            Directory.CreateDirectory(Path.Combine(managed, "session-manual"));
            AssertAccepted(work, work, "既存の管理フォルダーがある指定");
            CollectionAssert.AreEqual(new[] { "keep.txt", "session-manual" }, ListEntries(managed));
            Assert.AreEqual("keep", File.ReadAllText(Path.Combine(managed, "keep.txt")));

            // 拒否：理由の種類ごとの文言を出し、保存済みの値を保つ。
            AssertRejected("temp", Resources.TempDirectory_error_not_absolute, "相対パス");
            AssertRejected(Path.Combine(baseDir, "missing"), Resources.TempDirectory_error_not_found, "存在しないフォルダー");
            AssertRejected(blocked, Resources.TempDirectory_error_not_usable, "BeMusicSeeker の位置にファイルがあるフォルダー");
            Assert.AreEqual("blocker", File.ReadAllText(Path.Combine(blocked, "BeMusicSeeker")));
            Assert.AreEqual(1, ListEntries(blocked).Length, "失敗した検査も残骸を残さない。");
            foreach ((string input, string condition) in new[]
            {
                (bms, "登録ルート自身"), (bmsInner, "登録ルートの配下"), (bms + Path.DirectorySeparatorChar, "末尾区切り付きの登録ルート"),
                (bms.ToUpperInvariant(), "大文字小文字違いの登録ルート")
            })
            {
                AssertRejected(input, Resources.TempDirectory_error_in_bms_root, condition);
            }
            Assert.IsFalse(Directory.Exists(Path.Combine(bms, "BeMusicSeeker")));
            AssertAccepted(bmsSibling, bmsSibling, "名前の先頭だけが同じ兄弟");

            // 管理ルートとの関係：一致は拒否し、登録ルートが管理ルートの配下にある場合は許可する。
            SetRoots(managed);
            AssertRejected(work, Resources.TempDirectory_error_in_bms_root, "登録ルートが管理ルートと一致");
            string underManaged = Directory.CreateDirectory(Path.Combine(managed, "bms")).FullName;
            SetRoots(underManaged);
            AssertAccepted(work, work, "登録ルートが管理ルートの配下");

            // 表示し直すと拒否は消え、保存値を表示する。
            dialog.TempDirectoryPath = "temp";
            Assert.AreEqual("Error", dialog.TempDirectoryValidationStatus);
            dialog.SetPresentationActive(false);
            dialog.SetPresentationActive(true);
            Assert.AreEqual(string.Empty, dialog.TempDirectoryValidationStatus);
            Assert.AreEqual(string.Empty, dialog.TempDirectoryValidationMessage);
            Assert.AreEqual(work, dialog.TempDirectoryPath);
            dialog.SetPresentationActive(false);
            Assert.AreEqual(0, failures.Count);
            return Task.CompletedTask;
        }, nameof(TempDirectoryField_AcceptsOnlyUsableFoldersOutsideBmsRootsAndKeepsSavedValueOnRejection));
    }

    /// <summary>
    /// 条件：管理一時領域の確定結果が未完了の設定画面で、確定を完了（フォールバックなし・あり）させ、その後に一時フォルダの指定を保存する。
    /// 期待結果：確定前は「現在使用中の場所」も警告も出さない。確定後は実効ルートを表示し、フォールバックなら指定フォルダーと原因を含む警告を出す。保存しても表示中の場所は変わらない。
    /// 検出する誤り：確定前の誤表示、完了後に更新しない（構築時の一度読み）、フォールバックの警告の欠落、保存による現在の場所の書換え。
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [DoNotParallelize]
    public void TempDirectoryField_ShowsCurrentLocationOnlyAfterResolutionAndNeverFollowsSaves(bool fallback)
    {
        RunOnUiDispatcher(async () =>
        {
            using var directory = new TemporaryDirectory(CaseWorkspace, "temp-directory-resolution");
            Settings values = OpenPersistedSettings(directory.Path);
            string work = Directory.CreateDirectory(Path.Combine(directory.Path, "work")).FullName;
            var pending = new TaskCompletionSource<BeMusicSeeker.Runtime.TemporaryDirectoryResolution>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var harness = SettingsDialogHarness.Create(values, applicationLifetime: TestApplicationContext.CreateLifetime(resolution: pending.Task));
            try
            {
                SettingsDialogViewModel dialog = harness.Dialog;
                Assert.AreEqual(string.Empty, dialog.TempDirectoryCurrentLocationText, "確定前は表示しない。");
                Assert.AreEqual(string.Empty, dialog.TempDirectoryFallbackWarningText);

                var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                dialog.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(SettingsDialogViewModel.TempDirectoryCurrentLocationText)) { shown.TrySetResult(); }
                };
                var cause = new IOException("fallback-cause-" + Guid.NewGuid().ToString("N"));
                string effective = Path.Combine(directory.Path, "effective");
                pending.SetResult(new BeMusicSeeker.Runtime.TemporaryDirectoryResolution(fallback ? @"Z:\Configured" : null, effective, fallback ? cause : null));
                await shown.Task.WaitAsync(TimeSpan.FromSeconds(10));

                string expectedLocation = string.Format(Resources.TempDirectory_current_location_format, effective);
                Assert.AreEqual(expectedLocation, dialog.TempDirectoryCurrentLocationText);
                if (fallback)
                {
                    StringAssert.Contains(dialog.TempDirectoryFallbackWarningText, @"Z:\Configured");
                    StringAssert.Contains(dialog.TempDirectoryFallbackWarningText, cause.Message);
                }
                else { Assert.AreEqual(string.Empty, dialog.TempDirectoryFallbackWarningText); }

                dialog.TempDirectoryPath = work;
                Assert.AreEqual(work, values.TempDirectoryPath);
                Assert.AreEqual(expectedLocation, dialog.TempDirectoryCurrentLocationText, "保存しても実行中の場所は変わらない。");
            }
            finally
            {
                // 失敗しても保留中の確定を完了させ、VMの購読継続を残さない。
                pending.TrySetResult(new BeMusicSeeker.Runtime.TemporaryDirectoryResolution(null, work, null));
            }
            return;
        }, nameof(TempDirectoryField_ShowsCurrentLocationOnlyAfterResolutionAndNeverFollowsSaves));
    }

    private static void TryDeleteDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        Directory.Delete(path, recursive: true);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        internal TemporaryDirectory(TestWorkspace workspace, string prefix)
        {
            Path = Directory.CreateDirectory(System.IO.Path.Combine(workspace.RootDirectory, "BmsSettings-" + prefix + "-" + Guid.NewGuid().ToString("N"))).FullName;
        }

        internal string Path { get; }

        public void Dispose()
        {
            TryDeleteDirectory(Path);
        }
    }

}
