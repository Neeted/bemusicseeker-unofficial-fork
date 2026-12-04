using System.IO;
using System.IO.Compression;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;

namespace BeMusicSeeker.Tests;

public sealed partial class PackageInstallWorkflowOwnerTests
{
    /// <summary>未引渡し展開先の実削除失敗を、展開後取消または停止の元失敗とともに終端へ残します。Delete共有を許さない実handleを終端まで保持し、解放だけでは再試行しません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    [DoNotParallelize]
    public async Task ProductionImport_RetainsRealInputCleanupFailureAlongsideOriginalTerminal(bool failStop)
    {
        using var fixture = new ManagedArchiveInstallFixture();
        string archive = fixture.CreateInput("managed");
        FileStream? locked = null;
        string? marker = null;
        fixture.Files.BeforeTimestamp = path =>
        {
            if (locked != null) { return; }
            marker = Path.Combine(Path.GetDirectoryName(path) ?? throw new AssertFailedException("展開先がありません。"), "cleanup-lock.marker");
            locked = new FileStream(marker, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
        };
        var original = new IOException("original-playback-stop-before-input-cleanup");
        var owner = new PackageInstallWorkflowOwner(fixture.Dialogs, fixture.Library.OperationAdmission,
            new ChartMutationActivityOwner(), new BmsLibraryPackageInstallMutationPort(),
            new ArchiveTestPlaybackPort(() => failStop ? Task.FromException(original) : Task.CompletedTask), action => { action(); return true; });
        owner.AttachLibrary(fixture.Library);
        PackageInstallFailure? outcome = null;
        bool activeAtTerminal = true;
        owner.FailurePublished += failure =>
        {
            outcome = failure;
            activeAtTerminal = fixture.Library.OperationAdmission.IsActive;
        };
        int cancelled = 0;
        owner.StatusChanged += progress =>
        {
            if (!failStop && progress.IsActive && progress.CompletedPathCount == 1 && Interlocked.Exchange(ref cancelled, 1) == 0)
            { owner.CancelAll(); }
        };
        try
        {
            Assert.IsTrue(owner.Enqueue([archive]));
            await owner.WaitForIdleAsync();
            Assert.IsNotNull(locked);
            Assert.IsNotNull(marker);
            Assert.IsNotNull(outcome);
            Assert.IsFalse(activeAtTerminal);
            Assert.IsFalse(outcome.CommandResult.HasDurableCommit);
            PackageInstallInputCleanupFailure cleanup = outcome.CommandResult.InputCleanupFailures.Single();
            Assert.IsTrue(string.Equals(fixture.ExtractedRoots.Single(), cleanup.Path, StringComparison.OrdinalIgnoreCase));
            Assert.IsTrue(File.Exists(marker));
            Exception[] causes = outcome.Exception is AggregateException aggregate ? aggregate.Flatten().InnerExceptions.ToArray() : [outcome.Exception];
            Assert.IsTrue(causes.Any(cause => ReferenceEquals(cause, cleanup.Failure)));
            if (failStop) { Assert.IsTrue(causes.Any(cause => ReferenceEquals(cause, original))); }
            else { Assert.IsTrue(causes.Any(cause => cause is OperationCanceledException)); }
            Assert.IsTrue(outcome.CommandResult.RecoveryPaths.Contains(cleanup.Path));
            Assert.AreEqual(0, fixture.Library.ChartPackagesPending.Count);
            Assert.AreEqual(0, fixture.Library.ChartPackagesInstalled.Count);
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.SongDb).OpenSongDbReadOnly())
            {
                Assert.AreEqual(0, db.Table<LR2SongDB.song>().Count());
                Assert.AreEqual(0, db.Table<LR2SongDBExtended.install>().Count());
            }
            locked.Dispose();
            locked = null;
            await owner.WaitForIdleAsync();
            Assert.IsTrue(File.Exists(marker), "handle解放やidle観測は回収の再試行を開始しません。");
        }
        finally
        {
            await owner.WaitForIdleAsync();
            locked?.Dispose();
            foreach (string path in fixture.ExtractedRoots) { TempDirectoryPublisher.TryDeleteManagedPath(path); }
        }
    }

    /// <summary>
    /// 実owner・mutation portから展開直後取消、準備後停止失敗、譜面なし、実展開先消失へ到達します。
    /// 未引渡し管理入力の回収終端まで受付を保持し、利用者元ZIPと未変更DBを保全し、取消・元例外・準備診断を解放後へ一度渡します。
    /// モデルのTask.Runの中で生じた警告は、モデルの窓口へ直接出さず、受付の解放後に所有者の窓口へ届きます。
    /// </summary>
    /// <remarks>実アーカイブのnative展開、実FSとSQLiteへの確定を通す。管理入力の消費と借用元の保持は、展開portの成功応答だけでは確認できない。</remarks>
    [TestMethod]
    [DataRow("cancel")]
    [DataRow("stop_failure")]
    [DataRow("no_charts")]
    [DataRow("missing_expanded_input")]
    // 初回管理sessionのマーカーと実回収を共有するため、fixture生成から終端・回収まで非並列にします。
    [DoNotParallelize]
    public async Task ProductionImport_PreApplyTerminalReclaimsManagedInputsBeforeAdmissionRelease(string scenario)
    {
        using var fixture = new ManagedArchiveInstallFixture();
        string archive = fixture.CreateInput("managed", chart: scenario != "no_charts");
        string borrowed = fixture.CreateInput("borrowed", "Borrowed");
        string[] paths = [archive];
        string? unexpanded = null;
        if (scenario == "cancel")
        {
            unexpanded = fixture.CreateInput("managed", "NotExpanded");
            paths = [archive, unexpanded, borrowed];
        }
        if (scenario == "stop_failure")
        {
            File.WriteAllText(borrowed, "broken zip");
            paths = [borrowed, archive];
        }
        var expectedFailure = new IOException("playback stop failure marker");
        var prepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePreparation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var activity = new ChartMutationActivityOwner();
        var playback = new ArchiveTestPlaybackPort(() =>
        {
            if (scenario == "stop_failure") { return Task.FromException(expectedFailure); }
            if (scenario == "missing_expanded_input") { Directory.Delete(fixture.ExtractedRoots.Single(), recursive: true); }
            return Task.CompletedTask;
        });
        var owner = new PackageInstallWorkflowOwner(fixture.Dialogs, fixture.Library.OperationAdmission,
            activity, new BmsLibraryPackageInstallMutationPort(), playback, action => { action(); return true; });
        owner.AttachLibrary(fixture.Library);
        PackageInstallFailure? failure = null;
        int terminalCount = 0;
        int preparationHeld = 0;
        bool notifiedWhileActive = false;
        owner.FailurePublished += value =>
        {
            notifiedWhileActive |= fixture.Library.OperationAdmission.IsActive;
            failure = value;
            terminalCount++;
        };
        owner.StatusChanged += snapshot =>
        {
            if (scenario == "cancel" && snapshot.IsActive && snapshot.CompletedPathCount == 1
                && Interlocked.Exchange(ref preparationHeld, 1) == 0)
            {
                prepared.TrySetResult();
                releasePreparation.Task.GetAwaiter().GetResult();
            }
        };
        activity.ActivityChanged += (_, _) =>
        {
            if (!activity.IsActive)
            {
                cleanup.TrySetResult();
                releaseCleanup.Task.GetAwaiter().GetResult();
            }
        };
        fixture.Dialogs.OnMessage = () => notifiedWhileActive |= fixture.Library.OperationAdmission.IsActive;
        Task? idle = null;
        try
        {
            Assert.IsTrue(owner.Enqueue(paths));
            idle = owner.WaitForIdleAsync();
            if (scenario == "cancel")
            {
                await Task.WhenAny(prepared.Task, idle);
                Assert.IsTrue(prepared.Task.IsCompletedSuccessfully, "実終端が展開完了通知へ先行した場合は未到達として失敗します。");
                Assert.AreEqual(1, fixture.ExtractedRoots.Count);
                Assert.IsFalse(File.Exists(archive));
                Assert.IsTrue(File.Exists(unexpanded));
                owner.CancelAll();
                releasePreparation.TrySetResult();
            }
            await Task.WhenAny(cleanup.Task, idle);
            Assert.IsTrue(cleanup.Task.IsCompletedSuccessfully, "回収到達前に終端した場合は成功と扱いません。");
            Assert.IsTrue(fixture.Library.OperationAdmission.IsActive);
            Assert.IsFalse(idle.IsCompleted);
            Assert.AreEqual(0, terminalCount);
            Assert.AreEqual(0, fixture.Dialogs.Messages.Count);
            Assert.AreEqual(1, fixture.ExtractedRoots.Count);
            Assert.IsTrue(fixture.ExtractedRoots.All(path => !Directory.Exists(path)));
            Assert.IsFalse(File.Exists(archive));
            if (unexpanded != null) { Assert.IsFalse(File.Exists(unexpanded), "後続の未展開管理ZIPも終端で回収します。"); }
            Assert.IsTrue(File.Exists(borrowed), "借用元ZIPは取消・失敗でも保全します。");
            Assert.AreEqual(0, fixture.Library.ChartPackagesPending.Count);
            Assert.AreEqual(0, fixture.Library.ChartPackagesInstalled.Count);
            Assert.AreEqual(0, fixture.Library.BmsCharts.Count);
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.SongDb).OpenSongDbReadOnly())
            {
                Assert.AreEqual(0, db.Table<LR2SongDB.song>().Count());
                Assert.AreEqual(0, db.Table<LR2SongDBExtended.install>().Count());
            }
            releaseCleanup.TrySetResult();
            await idle;
            Assert.IsFalse(notifiedWhileActive, "任意案内と失敗通知は共通受付の解放後に配送します。");
            Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
            if (scenario is "cancel" or "stop_failure")
            {
                Assert.IsNotNull(failure);
                Assert.AreEqual(1, terminalCount);
                Assert.IsFalse(failure.CommandResult.HasDurableCommit);
                if (scenario == "cancel") { Assert.IsInstanceOfType<OperationCanceledException>(failure.Exception); }
                else
                {
                    Assert.AreSame(expectedFailure, failure.Exception);
                    StringAssert.Contains(fixture.Dialogs.Messages.Single().MessageBoxText, borrowed);
                }
            }
            else { Assert.IsNull(failure); }
            Assert.AreEqual(scenario is "stop_failure" or "missing_expanded_input" ? 1 : 0, fixture.Dialogs.Messages.Count);
            Assert.AreEqual(0, fixture.Dialogs.ModelMessages, "モデルのTask.Runの中で生じた警告も、モデルの窓口へ直接出さず、受付の解放後に所有者の窓口へだけ届きます。");
            if (scenario == "missing_expanded_input")
            {
                Assert.AreEqual(Resources.Warn_InstallAbortedFilesNotFound, fixture.Dialogs.Messages.Single().MessageBoxText);
            }
            Assert.AreEqual(scenario is "stop_failure" or "missing_expanded_input" ? 1 : 0, playback.StopCount);
            Assert.IsTrue(fixture.Library.OperationAdmission.TryEnter(out IDisposable next));
            next.Dispose();
        }
        finally
        {
            releasePreparation.TrySetResult();
            releaseCleanup.TrySetResult();
            if (idle != null) { await idle; }
            await owner.WaitForIdleAsync();
        }
    }

    /// <summary>全失敗の必須日時警告と壊れZIP混在の抽出警告を、実処理が生成して受付解放後に一度表示します。正常独立対象の確定と次の明示要求を妨げません。</summary>
    /// <remarks>実アーカイブのnative展開、実FSとSQLiteへの確定を通す。管理入力の消費と借用元の保持は、展開portの成功応答だけでは確認できない。</remarks>
    // trueは必須日時復元の全失敗、falseは壊れZIPと正常ZIPの混在による部分成功。
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    // 初回管理sessionのマーカーと実回収を共有するため、fixture生成から終端・回収まで非並列にします。
    [DoNotParallelize]
    public async Task ProductionImport_ArchiveWarningsAreDeliveredOnceAfterRelease(bool timestampFailure)
    {
        using var fixture = new ManagedArchiveInstallFixture();
        string rejected = fixture.CreateInput("managed", "Rejected");
        string marker = "required timestamp failure marker";
        if (timestampFailure) { fixture.Files.BeforeTimestamp = _ => throw new IOException(marker); }
        else { File.WriteAllText(rejected, "broken zip"); }
        string[] paths = timestampFailure ? [rejected] : [rejected, fixture.CreateInput("managed", "Normal")];
        bool notifiedWhileActive = false;
        fixture.Dialogs.OnMessage = () => notifiedWhileActive |= fixture.Library.OperationAdmission.IsActive;
        var owner = new PackageInstallWorkflowOwner(fixture.Dialogs, fixture.Library.OperationAdmission,
            new ChartMutationActivityOwner(), new BmsLibraryPackageInstallMutationPort(),
            new NoOpChartMutationPlaybackPort(), action => { action(); return true; });
        owner.AttachLibrary(fixture.Library);
        PackageInstallFailure? failure = null;
        PackageInstallCompletionReceipt? completion = null;
        owner.FailurePublished += value => failure = value;
        owner.CompletionPublished += value => completion = value;
        try
        {
            Assert.IsTrue(owner.Enqueue(paths));
            await owner.WaitForIdleAsync();
            Assert.IsFalse(notifiedWhileActive);
            Assert.IsNull(failure);
            Assert.AreEqual(0, fixture.Dialogs.ModelMessages);
            BeMusicSeeker.Views.Dialogs.UiMessageRequest message = fixture.Dialogs.Messages.Single();
            StringAssert.Contains(message.MessageBoxText, rejected);
            if (timestampFailure)
            {
                StringAssert.Contains(message.MessageBoxText, marker);
                StringAssert.Contains(message.MessageBoxText, "chart.bms");
                Assert.IsNull(completion);
            }
            else
            {
                Assert.IsNotNull(completion);
                Assert.IsTrue(completion.HasDurableCommit);
                Assert.AreEqual(1, completion.Packages.Count);
                Assert.AreNotEqual(string.Format(Resources.Warn_ArchiveExtractFailed, rejected, string.Empty), message.MessageBoxText,
                    "実配送でも抽出失敗の対象と原因を保持します。");
            }
            Assert.AreEqual(timestampFailure ? 0 : 1, fixture.Library.BmsCharts.Count);
            Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
            if (!timestampFailure)
            {
                completion = null;
                string next = fixture.CreateInput("managed", "Next");
                Assert.IsTrue(owner.Enqueue([next]));
                await owner.WaitForIdleAsync();
                Assert.IsNull(failure);
                Assert.IsNotNull(completion);
                Assert.IsTrue(completion.HasDurableCommit);
                Assert.AreEqual("Next", completion.Packages.Single().ChartEntries.Single().Chart.Title);
                Assert.AreEqual(2, fixture.Library.BmsCharts.Count);
                Assert.IsFalse(File.Exists(next));
                Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
                using LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), fixture.SongDb).OpenSongDbReadOnly();
                Assert.AreEqual(2, db.Table<LR2SongDB.song>().Count());
            }
        }
        finally { await owner.WaitForIdleAsync(); }
    }

    /// <summary>通常ドロップは暗号化、日時欠落、サイズ不一致、展開先の種別衝突の実エントリ名と理由、または容量不足の原因を一度通知し、独立入力だけを導入します。</summary>
    [TestMethod]
    [DataRow("collection-encrypted.zip")]
    [DataRow("collection-missing-mtime.7z")]
    [DataRow("collection-truncated-body.zip")]
    [DataRow("collection-insufficient-disk-space.zip")]
    [DataRow("conflicting-paths.zip")]
    [DoNotParallelize]
    public async Task ProductionDrop_ReportsArchiveFailureAndInstallsTheIndependentInput(string fileName)
    {
        using var fixture = new ManagedArchiveInstallFixture();
        await fixture.InitializeAsync();
        string rejected = Path.Combine(fixture.Root, fileName);
        if (fileName == "conflicting-paths.zip")
        {
            using ZipArchive archive = ZipFile.Open(rejected, ZipArchiveMode.Create);
            archive.CreateEntry("readme/credits.txt");
            archive.CreateEntry("README");
        }
        else { File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "archives", fileName), rejected); }
        byte[] original = File.ReadAllBytes(rejected);
        string normal = fixture.CreateInput("borrowed", "Normal");
        bool notifiedWhileActive = false;
        fixture.Dialogs.OnMessage = () => notifiedWhileActive |= fixture.Library.OperationAdmission.IsActive;
        var owner = new PackageInstallWorkflowOwner(fixture.Dialogs, fixture.Library.OperationAdmission,
            new ChartMutationActivityOwner(), new BmsLibraryPackageInstallMutationPort(),
            new NoOpChartMutationPlaybackPort(), action => { action(); return true; });
        owner.AttachLibrary(fixture.Library);
        PackageInstallFailure? failure = null;
        owner.FailurePublished += value => failure = value;
        try
        {
            Assert.IsTrue(owner.AcquireAndTryEnqueueDroppedPaths([rejected, normal]).Succeeded);
            await owner.WaitForIdleAsync();

            Assert.IsNull(failure);
            Assert.IsFalse(notifiedWhileActive);
            Assert.IsFalse(fixture.Library.OperationAdmission.IsActive);
            string detail = fileName switch
            {
                "collection-encrypted.zip" => string.Format(Resources.Warn_ArchiveDetailWithEntryName, Resources.Warn_ArchiveEncryptedDetail, "a.bms"),
                "collection-missing-mtime.7z" => string.Format(Resources.Warn_ArchiveDetailWithEntryName, Resources.Warn_ArchiveLastWriteTimeMissingDetail, "a.bms"),
                "collection-truncated-body.zip" => string.Format(Resources.Warn_ArchiveDetailWithEntryName, Resources.Warn_ArchiveEntrySizeMismatchDetail, "a.wav"),
                "collection-insufficient-disk-space.zip" => Resources.Warn_ArchiveExtractionDiskSpaceInsufficientDetail,
                "conflicting-paths.zip" => string.Format(Resources.Warn_ArchiveDetailWithEntryName, Resources.Warn_ArchivePathTypeConflictDetail, "README"),
                _ => throw new AssertFailedException(fileName)
            };
            Assert.AreEqual(0, fixture.Dialogs.ModelMessages);
            UiMessageRequest warning = fixture.Dialogs.Messages.Single();
            Assert.AreEqual(Resources.MessageBoxTitle_Warning, warning.Caption);
            Assert.AreEqual(System.Windows.MessageBoxImage.Exclamation, warning.Icon);
            Assert.AreEqual(string.Format(Resources.Warn_ArchiveExtractFailed, rejected, detail), warning.MessageBoxText);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(rejected));
            ChartFile chart = fixture.Library.BmsCharts.Single();
            Assert.AreEqual("Normal", chart.Title);
            Assert.IsFalse(Directory.EnumerateFiles(fixture.InstallRoot, "a.*", SearchOption.AllDirectories).Any());
            Assert.AreEqual(0, fixture.Library.ChartPackagesPending.Count);
            using LR2SongDBExtended db = new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true),
                fixture.SongDb).OpenSongDbReadOnly();
            Assert.AreEqual(chart.Path, db.Table<LR2SongDB.song>().Single().path);
            Assert.AreEqual(0, db.Table<LR2SongDBExtended.install>().Count());
        }
        finally { await owner.WaitForIdleAsync(); }
    }

    private sealed class ArchiveTestPlaybackPort(Func<Task> stop) : IChartMutationPlaybackPort
    {
        internal int StopCount { get; private set; }
        public Task StopPlaybackForMutationAsync() { StopCount++; return stop(); }
    }

}
