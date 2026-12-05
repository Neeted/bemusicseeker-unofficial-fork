using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using BeMusicSeeker.TestSupport.Components.Update;
using BeMusicSeeker.TestSupport.Files;
using static BeMusicSeeker.TestSupport.Components.Update.UpdaterPackageTestSupport;

namespace BeMusicSeeker.Tests;

/// <summary>
/// 親アプリの終了確認後に更新が失敗し、本体が更新前の構成と確定した場合に、更新ツールが旧アプリを一度だけ再起動する契約を検証する。
/// 同一プロセスの<c>ApplyUpdate</c>へ起動の受け口を渡し、呼出し内容とその時点の状態を記録する。永続的な保持は仮想時計で待たずに扱う。
/// </summary>
[TestClass]
[TestCategory("Windows.Library")]
public sealed class UpdaterFailureRestartTests
{
    private const string LaunchFailureMessage = "Injected restart launch failure.";

    /// <summary>起動の受け口が呼ばれた時点の起動情報と、その時点の更新領域の状態です。</summary>
    private sealed record LaunchSnapshot(
        string FileName,
        string[] Arguments,
        bool UseShellExecute,
        string WorkingDirectory,
        string AppContent,
        string? ReceiptText,
        bool JournalExists,
        bool ExtractExists,
        bool PackageExists,
        bool BackupExists,
        bool PreviousGenerationExists);

    private static LaunchSnapshot Snapshot(ManagedUpdate update, ProcessStartInfo info) => new(
        info.FileName,
        info.ArgumentList.ToArray(),
        info.UseShellExecute,
        info.WorkingDirectory,
        File.ReadAllText(update.AppExe),
        File.Exists(update.ReceiptPath) ? File.ReadAllText(update.ReceiptPath) : null,
        File.Exists(update.JournalPath),
        Directory.Exists(update.ExtractDirectory),
        File.Exists(update.Package),
        Directory.Exists(update.Backup),
        File.Exists(Path.Combine(update.Backup, "previous", "retained.txt")));

    /// <summary>
    /// 事前確認の失敗（本体変更前）では、失敗記録の保存を試み、ジャーナルと展開領域を片付けた後に、成功時と同じ起動情報で旧アプリを一度だけ起動する。
    /// ZIPと既存の退避世代は保持し、ApplyUpdateの失敗は従来のまま送出する。起動しない・二重に起動する・片付け前に起動する誤りと、起動情報の欠落を検出する。
    /// </summary>
    [TestMethod]
    public void PreflightFailureRestartsPreviousApplicationOnceAfterCleanup()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string restartArguments = JsonSerializer.Serialize(HardRestartArguments);
        ManagedUpdate update = ManagedUpdaterHarness.CreateUpdate(workspace, restartArguments);
        WriteTextFile(update.Backup, "previous/retained.txt", "previous-generation");
        using var hold = new FileStream(update.AppExe, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var clock = new VirtualRetryClock(ManagedUpdaterHarness.Program);
        var launches = new List<LaunchSnapshot>();

        Exception? failure = ManagedUpdaterHarness.ApplyUpdate(update, info =>
        {
            launches.Add(Snapshot(update, info));
            return ManagedUpdaterHarness.CurrentProcess();
        });

        Assert.IsNotNull(failure);
        StringAssert.Contains(failure.Message, "exclusive access");
        LaunchSnapshot launch = Assert.ContainsSingle(launches);
        Assert.AreEqual(update.RestartExe, launch.FileName);
        CollectionAssert.AreEqual(HardRestartArguments, launch.Arguments);
        Assert.IsTrue(launch.UseShellExecute);
        Assert.AreEqual(update.App, launch.WorkingDirectory);
        Assert.AreEqual(ManagedUpdaterHarness.OldApp, launch.AppContent);
        Assert.IsNotNull(launch.ReceiptText, "起動の時点で失敗記録が保存済みです。");
        StringAssert.Contains(launch.ReceiptText, "exclusive access");
        Assert.IsFalse(launch.JournalExists);
        Assert.IsFalse(launch.ExtractExists);
        Assert.IsTrue(launch.PackageExists);
        Assert.IsTrue(launch.PreviousGenerationExists);
    }

    /// <summary>
    /// 再起動先の起動失敗（新版）または適用の失敗の後に復元が成功すると、片付けの後に旧アプリを一度だけ起動する。
    /// 起動の時点で本体は更新前、元の原因の失敗記録があり、ジャーナル・退避・展開領域・ZIPがない。
    /// 復元後の片付け前の起動、復元後に起動しない誤りを検出する。回復登録の解除は日常検証で扱えないため、Scenarios/Update の実CLIのケースが担う。
    /// </summary>
    /// <param name="cause">launchは新版の起動失敗、applyは適用途中の失敗（読取り専用ファイルの置換が期限まで失敗）です。</param>
    [TestMethod]
    [DataRow("launch")]
    [DataRow("apply")]
    public void RestoredApplicationIsRestartedOnceAfterCleanup(string cause)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        bool apply = cause == "apply";
        ManagedUpdate update = apply
            ? ManagedUpdaterHarness.CreateUpdate(
                workspace,
                manifest: "BeMusicSeeker.exe\nrestart.exe\nzz.txt",
                customize: (app, source) =>
                {
                    WriteTextFile(app, "zz.txt", "old-file");
                    File.SetAttributes(Path.Combine(app, "zz.txt"), FileAttributes.ReadOnly);
                    WriteTextFile(source, "zz.txt", "new-file");
                })
            : ManagedUpdaterHarness.CreateUpdate(workspace);
        var launches = new List<LaunchSnapshot>();
        var startFailure = new Win32Exception(5, LaunchFailureMessage);
        string readOnlyFile = Path.Combine(update.App, "zz.txt");
        using var clock = new VirtualRetryClock(ManagedUpdaterHarness.Program);
        // 適用の置換が読取り専用で10秒の期限まで失敗し続けた後、巻き戻しの置換の最初の待機で属性を外す。
        clock.OnSleep = observed =>
        {
            if (apply && observed.Now > 10000 && File.Exists(readOnlyFile))
            {
                File.SetAttributes(readOnlyFile, FileAttributes.Normal);
            }
        };

        Exception? failure = ManagedUpdaterHarness.ApplyUpdate(update, info =>
        {
            launches.Add(Snapshot(update, info));
            if (!apply && launches.Count == 1)
            {
                throw startFailure;
            }
            return ManagedUpdaterHarness.CurrentProcess();
        });

        Assert.IsNotNull(failure);
        if (!apply)
        {
            Assert.AreSame(startFailure, failure);
        }
        Assert.AreEqual(apply ? 1 : 2, launches.Count, "新版の起動試行（launchの場合）と旧アプリの起動で、受け口は決まった回数だけ呼ばれます。");
        LaunchSnapshot oldApplication = launches[^1];
        Assert.AreEqual(update.RestartExe, oldApplication.FileName);
        if (!apply)
        {
            Assert.AreEqual(update.RestartExe, launches[0].FileName);
            CollectionAssert.AreEqual(launches[0].Arguments, oldApplication.Arguments);
        }
        Assert.AreEqual(ManagedUpdaterHarness.OldApp, oldApplication.AppContent);
        Assert.IsNotNull(oldApplication.ReceiptText);
        StringAssert.Contains(oldApplication.ReceiptText, apply ? failure.Message : LaunchFailureMessage);
        Assert.IsFalse(oldApplication.JournalExists);
        Assert.IsFalse(oldApplication.BackupExists);
        Assert.IsFalse(oldApplication.ExtractExists);
        Assert.IsFalse(oldApplication.PackageExists);
    }

    /// <summary>
    /// 失敗記録の保存に失敗しても、片付けを済ませて旧アプリを起動する。
    /// 失敗記録の保存失敗で再起動まで止める誤りを検出する。
    /// </summary>
    [TestMethod]
    public void ReceiptSaveFailureStillCleansUpAndRestartsPreviousApplication()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ManagedUpdate update = ManagedUpdaterHarness.CreateUpdate(workspace);
        // 一時の失敗記録の位置をディレクトリにして、書込み用のオープンを失敗させる。
        Directory.CreateDirectory(Path.Combine(update.App, "update_work", "update-failure.txt.tmp"));
        using var hold = new FileStream(update.AppExe, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var clock = new VirtualRetryClock(ManagedUpdaterHarness.Program);
        var launches = new List<LaunchSnapshot>();

        Exception? failure = ManagedUpdaterHarness.ApplyUpdate(update, info =>
        {
            launches.Add(Snapshot(update, info));
            return ManagedUpdaterHarness.CurrentProcess();
        });

        Assert.IsNotNull(failure);
        LaunchSnapshot launch = Assert.ContainsSingle(launches);
        Assert.IsNull(launch.ReceiptText);
        Assert.IsFalse(launch.JournalExists);
        Assert.IsFalse(launch.ExtractExists);
    }

    /// <summary>
    /// 復元に失敗した場合は旧アプリを起動せず、退避・ジャーナル・失敗記録を保持する。
    /// 本体が更新前の構成と確定していないのに起動する誤りを検出する。
    /// </summary>
    [TestMethod]
    public void RollbackFailureDoesNotRestartAndKeepsRecoveryMaterial()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ManagedUpdate update = ManagedUpdaterHarness.CreateUpdate(workspace);
        int launches = 0;
        Exception? failure = ManagedUpdaterHarness.ApplyUpdate(update, _ =>
        {
            launches++;
            // 退避世代を消して復元を失敗させる。
            Directory.Delete(Path.Combine(update.Backup, "previous"), recursive: true);
            throw new Win32Exception(5, LaunchFailureMessage);
        });

        Assert.IsNotNull(failure);
        Assert.AreEqual("RollbackFailureException", failure.GetType().Name);
        Assert.AreEqual(1, launches, "新版の起動試行だけで、旧アプリは起動しません。");
        Assert.IsTrue(File.Exists(update.JournalPath));
        Assert.IsTrue(Directory.Exists(update.Backup));
        Assert.IsTrue(File.Exists(update.ReceiptPath));
    }

    /// <summary>
    /// 復元は成功したが片付けに失敗してジャーナルが残ると、更新ツール自身は旧アプリを起動せず、
    /// rolled-backのジャーナルを監視プロセスの回復経路へ残す。二重起動を作る誤りを検出する。
    /// </summary>
    [TestMethod]
    public void CleanupFailureLeavesJournalForRecoveryWithoutRestarting()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ManagedUpdate update = ManagedUpdaterHarness.CreateUpdate(workspace);
        FileStream? hold = null;
        using var clock = new VirtualRetryClock(ManagedUpdaterHarness.Program);
        int launches = 0;
        try
        {
            Exception? failure = ManagedUpdaterHarness.ApplyUpdate(update, _ =>
            {
                launches++;
                // 退避ディレクトリの削除だけを失敗させる（復元に使う previous は読めたままにする）。
                WriteTextFile(update.Backup, "hold.txt", "held");
                hold = new FileStream(Path.Combine(update.Backup, "hold.txt"), FileMode.Open, FileAccess.Read, FileShare.Read);
                throw new Win32Exception(5, LaunchFailureMessage);
            });

            Assert.IsNotNull(failure);
            Assert.AreEqual("RollbackFailureException", failure.GetType().Name);
            Assert.AreEqual(1, launches);
            Assert.AreEqual(ManagedUpdaterHarness.OldApp, File.ReadAllText(update.AppExe), "復元自体は成功しています。");
            using var journal = JsonDocument.Parse(File.ReadAllText(update.JournalPath));
            Assert.AreEqual("rolled-back", journal.RootElement.GetProperty("Phase").GetString());
        }
        finally
        {
            hold?.Dispose();
        }
    }

    /// <summary>
    /// 旧アプリの起動に失敗しても再試行せず、送出する例外・失敗記録の内容・片付け済みの状態は起動成功時と同じである。
    /// 起動失敗を失敗記録や例外へ混ぜる誤りと、起動の再試行を検出する。
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void PreviousApplicationLaunchFailureDoesNotChangeOutcome(bool oldApplicationLaunchFails)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ManagedUpdate update = ManagedUpdaterHarness.CreateUpdate(workspace);
        var startFailure = new Win32Exception(5, LaunchFailureMessage);
        int launches = 0;

        Exception? failure = ManagedUpdaterHarness.ApplyUpdate(update, _ =>
        {
            launches++;
            if (launches == 1)
            {
                throw startFailure;
            }
            if (oldApplicationLaunchFails)
            {
                throw new IOException("Injected old application launch failure.");
            }
            return ManagedUpdaterHarness.CurrentProcess();
        });

        Assert.AreSame(startFailure, failure);
        Assert.AreEqual(2, launches, "旧アプリの起動は再試行しません。");
        string receipt = File.ReadAllText(update.ReceiptPath);
        StringAssert.Contains(receipt, LaunchFailureMessage);
        Assert.IsFalse(receipt.Contains("old application launch", StringComparison.Ordinal));
        Assert.IsFalse(File.Exists(update.JournalPath));
        Assert.IsFalse(Directory.Exists(update.Backup));
        Assert.IsFalse(Directory.Exists(update.ExtractDirectory));
        Assert.IsFalse(File.Exists(update.Package));
        Assert.AreEqual(ManagedUpdaterHarness.OldApp, File.ReadAllText(update.AppExe));
    }
}
