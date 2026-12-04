using System.IO;
using BeMusicSeeker.TestSupport.Components.Update;
using BeMusicSeeker.TestSupport.Files;
using static BeMusicSeeker.TestSupport.Components.Update.UpdaterPackageTestSupport;

namespace BeMusicSeeker.Tests;

/// <summary>
/// 更新ツールがウイルス対策などによる短時間のファイル保持を、待機して同じ操作をやり直すことで吸収する契約を検証する。
/// 実ファイル・実ハンドルを使い、時刻と待機だけを仮想時計へ代替する。
/// </summary>
[TestClass]
[TestCategory("Windows.Library")]
public sealed class UpdaterTransientFileRetryTests
{
    /// <summary>再試行の対象外のWin32エラーを表す、HRESULTだけを持つ例外です。</summary>
    private sealed class Win32UnauthorizedAccessException : UnauthorizedAccessException
    {
        internal Win32UnauthorizedAccessException(int code) : base("synthetic " + code) => HResult = ToHResult(code);
    }

    private static int ToHResult(int code) => unchecked((int)(0x80070000u | (uint)code));

    private static Exception CreateFailure(int code, bool unauthorized)
        => unauthorized ? new Win32UnauthorizedAccessException(code) : new IOException("synthetic " + code, ToHResult(code));

    /// <summary>操作の種類と失敗コードの全組合せです。第4項は、その組合せを再試行する期待です。</summary>
    public static IEnumerable<object[]> ClassificationCases()
    {
        foreach (string scope in new[] { "Common", "DirectoryDelete", "FileReplace" })
        {
            yield return [scope, 32, false, true];
            yield return [scope, 33, false, true];
            yield return [scope, 5, true, true];
            yield return [scope, 5, false, true];
            yield return [scope, 145, false, scope == "DirectoryDelete"];
            yield return [scope, 1175, false, scope == "FileReplace"];
            yield return [scope, 1176, false, scope == "FileReplace"];
            foreach (int other in new[] { 2, 3, 80, 183, 1224 })
            {
                yield return [scope, other, false, false];
            }
        }
    }

    /// <summary>
    /// 対象のWin32エラーだけを、その操作の種類に応じて待ってやり直し、対象外やほかの操作のコードは待機0回・試行1回で元の例外にする。
    /// 共通のエラーを操作ごとに外す誤りと、145・1175・1176を全操作で再試行して本来の失敗を遅らせる誤りを検出する。
    /// </summary>
    [TestMethod]
    [DynamicData(nameof(ClassificationCases))]
    public void RetryDecisionFollowsErrorCodeAndOperationKind(string scope, int code, bool unauthorized, bool expectedRetry)
    {
        using var clock = new VirtualRetryClock(ManagedUpdaterHarness.Program);
        int attempts = 0;
        var failures = new List<Exception>();

        Func<int> operation = () =>
        {
            attempts++;
            if (!expectedRetry || attempts <= 2)
            {
                Exception failure = CreateFailure(code, unauthorized);
                failures.Add(failure);
                throw failure;
            }
            return 7;
        };

        if (expectedRetry)
        {
            Assert.AreEqual(7, ManagedUpdaterHarness.Run(scope, operation));
            Assert.AreEqual(3, attempts);
            CollectionAssert.AreEqual(new[] { 50, 100 }, clock.Sleeps);
            return;
        }

        Exception thrown = Assert.Throws<Exception>(() => ManagedUpdaterHarness.Run(scope, operation));
        Assert.AreSame(failures[0], thrown, "対象外の失敗は包まず、元の例外を送出します。");
        Assert.AreEqual(1, attempts);
        Assert.AreEqual(0, clock.Sleeps.Count);
    }

    /// <summary>
    /// 保持が続くと、待機を50・100・200・400・500…ミリ秒で伸ばし、最初の失敗から10秒の時点まで諦めず、
    /// それを過ぎて新しい試行を始めず、最後の例外を包まず送出する。早すぎる断念、期限超過、例外の包みを検出する。
    /// </summary>
    [TestMethod]
    public void PersistentFailureBacksOffUntilTenSecondsAndRethrowsLastFailure()
    {
        using var clock = new VirtualRetryClock(ManagedUpdaterHarness.Program);
        var attemptTimes = new List<long>();
        var failures = new List<Exception>();

        Exception thrown = Assert.Throws<IOException>(() => ManagedUpdaterHarness.Run<int>("Common", () =>
        {
            attemptTimes.Add(clock.Now);
            var failure = new IOException("held", ToHResult(32));
            failures.Add(failure);
            throw failure;
        }));

        Assert.AreSame(failures[^1], thrown);
        CollectionAssert.AreEqual(new[] { 50, 100, 200, 400, 500 }, clock.Sleeps.Take(5).ToArray());
        Assert.IsTrue(clock.Sleeps.All(sleep => sleep is > 0 and <= 500));
        Assert.AreEqual(10000, clock.Sleeps.Sum(), "待機の合計は、最初の失敗から10秒にちょうど届きます。");
        Assert.AreEqual(0, attemptTimes[0]);
        Assert.AreEqual(10000, attemptTimes[^1], "期限の時点の試行まで行います。");
        Assert.IsTrue(attemptTimes.All(time => time <= 10000), "期限を過ぎて新しい試行を始めません。");
        Assert.AreEqual(attemptTimes.Count, failures.Count);
    }

    /// <summary>
    /// 置換先が共有違反で保持されている間は失敗を観測して待ち、解けた後の置換で置換先が新内容・置換元がなくなる。
    /// 置換の失敗を再試行せず巻き戻しへ進める誤り（またはハンドルが残ったままの偽の成功）を検出する。
    /// </summary>
    [TestMethod]
    public void ReplaceFileWaitsForHeldDestinationThenReplacesIt()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string source = workspace.GetPath("source.txt");
        string destination = workspace.GetPath("destination.txt");
        File.WriteAllText(source, "new");
        File.WriteAllText(destination, "old");
        var hold = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read);
        string? contentAtFirstFailure = null;
        using var clock = new VirtualRetryClock(ManagedUpdaterHarness.Program);
        clock.OnSleep = observed =>
        {
            contentAtFirstFailure ??= File.ReadAllText(destination);
            hold.Dispose();
        };

        try
        {
            ManagedUpdaterHarness.Invoke(ManagedUpdaterHarness.FileSystem, "ReplaceFile", source, destination);
        }
        finally
        {
            hold.Dispose();
        }

        Assert.AreEqual("old", contentAtFirstFailure, "失敗を観測した時点では置換先は古い内容のままです。");
        Assert.AreEqual("new", File.ReadAllText(destination));
        Assert.IsFalse(File.Exists(source));
        Assert.AreEqual(1, clock.Sleeps.Count);
    }

    /// <summary>
    /// 置換先が消えて置換元が元の名前で残る状態（置換元を移動できない失敗の後）になった場合は、やり直しが置換先の有無を確認し直して移動として成功する。
    /// 置換先の有無を最初の一回だけ確認して、存在しない置換先へ置換を繰り返す誤りを検出する。
    /// </summary>
    /// <remarks>
    /// 実機ではERROR_UNABLE_TO_MOVE_REPLACEMENT（1176）を再現できなかったため、共有違反で失敗した後に、
    /// 置換先が消えて置換元が残った状態を保持の解除時に作る。1176そのものの観測ではない。
    /// </remarks>
    [TestMethod]
    public void ReplaceFileRetryMovesWhenDestinationVanishedAfterFailure()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string source = workspace.GetPath("source.txt");
        string destination = workspace.GetPath("destination.txt");
        File.WriteAllText(source, "new");
        File.WriteAllText(destination, "old");
        var hold = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var clock = new VirtualRetryClock(ManagedUpdaterHarness.Program);
        clock.OnSleep = observed =>
        {
            hold.Dispose();
            File.Delete(destination);
        };

        try
        {
            ManagedUpdaterHarness.Invoke(ManagedUpdaterHarness.FileSystem, "ReplaceFile", source, destination);
        }
        finally
        {
            hold.Dispose();
        }

        Assert.AreEqual("new", File.ReadAllText(destination));
        Assert.IsFalse(File.Exists(source));
        Assert.AreEqual(1, clock.Sleeps.Count);
    }

    /// <summary>
    /// 空でないディレクトリの非再帰削除（ERROR_DIR_NOT_EMPTY、145）は、子が消えるまで待って成功する。
    /// 削除の145を再試行しない誤りと、待機の前に諦める誤りを検出する。
    /// </summary>
    [TestMethod]
    public void DeleteDirectoryWaitsForNotEmptyDirectoryToBecomeEmpty()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = workspace.GetPath("directory");
        Directory.CreateDirectory(directory);
        string child = Path.Combine(directory, "child.txt");
        File.WriteAllText(child, "x");
        using var clock = new VirtualRetryClock(ManagedUpdaterHarness.Program);
        bool existedAtFirstFailure = false;
        clock.OnSleep = observed =>
        {
            existedAtFirstFailure |= Directory.Exists(directory) && File.Exists(child);
            File.Delete(child);
        };

        ManagedUpdaterHarness.Invoke(ManagedUpdaterHarness.FileSystem, "DeleteDirectory", directory, false);

        Assert.IsTrue(existedAtFirstFailure);
        Assert.IsFalse(Directory.Exists(directory));
        Assert.AreEqual(1, clock.Sleeps.Count);
    }

    /// <summary>
    /// 読取り専用ファイルの削除（アクセス拒否、5）は、属性が外れるまで待って成功する。
    /// アクセス拒否を再試行しない誤りを検出する。
    /// </summary>
    [TestMethod]
    public void DeleteFileWaitsForReadOnlyAttributeToClear()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("readonly.txt");
        File.WriteAllText(path, "x");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        using var clock = new VirtualRetryClock(ManagedUpdaterHarness.Program);
        clock.OnSleep = observed => File.SetAttributes(path, FileAttributes.Normal);

        ManagedUpdaterHarness.Invoke(ManagedUpdaterHarness.FileSystem, "DeleteFile", path);

        Assert.IsFalse(File.Exists(path));
        Assert.AreEqual(1, clock.Sleeps.Count);
    }

    /// <summary>
    /// 事前確認で管理ファイルが一時的に保持されても、解けた後は競合なしと同じ結果（新版の適用・一度の起動・確定）になる。
    /// 事前確認の一時保持を即失敗にする誤りを検出する。失敗の観測後に解除し、実際に待ったことも確認する。
    /// </summary>
    [TestMethod]
    public void PreflightWaitsForTemporarilyHeldManagedFileAndAppliesUpdate()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ManagedUpdate update = ManagedUpdaterHarness.CreateUpdate(workspace);
        var hold = new FileStream(update.AppExe, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var clock = new VirtualRetryClock(ManagedUpdaterHarness.Program);
        clock.OnSleep = observed => hold.Dispose();
        int launches = 0;

        try
        {
            Exception? failure = ManagedUpdaterHarness.ApplyUpdate(update, _ =>
            {
                launches++;
                return ManagedUpdaterHarness.CurrentProcess();
            });

            Assert.IsNull(failure, failure?.ToString());
        }
        finally
        {
            hold.Dispose();
        }

        Assert.AreEqual(1, launches);
        Assert.AreEqual(1, clock.Sleeps.Count);
        Assert.AreEqual(ManagedUpdaterHarness.NewApp, File.ReadAllText(update.AppExe));
        Assert.IsFalse(File.Exists(update.JournalPath), "確定後の片付けでジャーナルが退役します。");
        Assert.IsFalse(Directory.Exists(update.Backup));
        Assert.IsFalse(File.Exists(update.ReceiptPath));
    }

    /// <summary>
    /// 既存の退避世代の入替えで、退避内のファイルが一時的に保持されていても、解けた後は新版の適用に成功する。
    /// 退避入替えのディレクトリ削除を再試行しない誤りを検出する。
    /// </summary>
    [TestMethod]
    public void BackupRotationWaitsForTemporarilyHeldPreviousGeneration()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ManagedUpdate update = ManagedUpdaterHarness.CreateUpdate(workspace);
        WriteTextFile(update.Backup, "previous/held.txt", "previous-generation");
        var hold = new FileStream(Path.Combine(update.Backup, "previous", "held.txt"), FileMode.Open, FileAccess.Read, FileShare.Read);
        using var clock = new VirtualRetryClock(ManagedUpdaterHarness.Program);
        clock.OnSleep = observed => hold.Dispose();
        int launches = 0;

        try
        {
            Exception? failure = ManagedUpdaterHarness.ApplyUpdate(update, _ =>
            {
                launches++;
                return ManagedUpdaterHarness.CurrentProcess();
            });

            Assert.IsNull(failure, failure?.ToString());
        }
        finally
        {
            hold.Dispose();
        }

        Assert.AreEqual(1, launches);
        Assert.IsTrue(clock.Sleeps.Count >= 1);
        Assert.AreEqual(ManagedUpdaterHarness.NewApp, File.ReadAllText(update.AppExe));
    }

    /// <summary>
    /// 事前確認で一つ目の保持が15秒後に解ければ、事前確認全体の30秒の期限内として成功する。
    /// 期限をファイルごとの10秒にして、15秒の保持を失敗にする誤りを検出する。
    /// </summary>
    [TestMethod]
    public void PreflightSucceedsWhenHoldClearsAfterFifteenSeconds()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ManagedUpdate update = ManagedUpdaterHarness.CreateUpdate(workspace);
        var hold = new FileStream(update.AppExe, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var clock = new VirtualRetryClock(ManagedUpdaterHarness.Program);
        clock.OnSleep = observed =>
        {
            if (observed.Now >= 15000)
            {
                hold.Dispose();
            }
        };

        try
        {
            Exception? failure = ManagedUpdaterHarness.ApplyUpdate(update, _ => ManagedUpdaterHarness.CurrentProcess());

            Assert.IsNull(failure, failure?.ToString());
        }
        finally
        {
            hold.Dispose();
        }

        Assert.IsTrue(clock.Now is >= 15000 and < 15500, "解除した直後の試行で成功し、保持の解除前に諦めません。");
        Assert.AreEqual(ManagedUpdaterHarness.NewApp, File.ReadAllText(update.AppExe));
    }

    /// <summary>
    /// 事前確認で最初に滞留したファイルが25秒後に解け、次のファイルが保持され続けると、最初の失敗から30秒の時点で失敗する。
    /// 本体と既存の退避世代を変えず、排他確認の失敗と元のWin32原因を失敗記録へ残し、旧アプリの再起動へ進む。
    /// 期限をファイルごとに取り直して30秒を超える誤り（次のファイルは25秒時点で初めて失敗するため、取り直すと35秒まで続く）と、期限の前に諦める誤りを検出する。
    /// </summary>
    [TestMethod]
    public void PreflightFailsAtThirtySecondsFromFirstFailureAcrossFiles()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ManagedUpdate update = ManagedUpdaterHarness.CreateUpdate(workspace);
        WriteTextFile(update.Backup, "previous/retained.txt", "previous-generation");
        string canonicalBefore = ComputeCanonicalTreeHash(update.App);
        string backupBefore = ComputeTreeHash(update.Backup, includePreservedTopLevel: false);
        // 管理ファイル一覧の順に確認するため、BeMusicSeeker.exeが最初、restart.exeが次になります。
        var firstHold = new FileStream(update.AppExe, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var secondHold = new FileStream(update.RestartExe, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var clock = new VirtualRetryClock(ManagedUpdaterHarness.Program);
        bool firstReleased = false;
        clock.OnSleep = observed =>
        {
            if (!firstReleased && observed.Now >= 25000)
            {
                firstReleased = true;
                firstHold.Dispose();
            }
        };
        var launches = new List<string>();

        Exception? failure;
        try
        {
            failure = ManagedUpdaterHarness.ApplyUpdate(update, startInfo =>
            {
                launches.Add(startInfo.FileName);
                return ManagedUpdaterHarness.CurrentProcess();
            });
        }
        finally
        {
            firstHold.Dispose();
        }

        Assert.IsNotNull(failure);
        Assert.IsTrue(firstReleased, "最初の保持は25秒の時点まで待った後に解けます。");
        Assert.AreEqual(30000, clock.Now, "最初の失敗から30秒の時点で諦めます。");
        Assert.IsTrue(clock.Sleeps.All(sleep => sleep <= 500));
        StringAssert.Contains(failure.Message, "exclusive access");
        Assert.IsInstanceOfType<IOException>(failure.InnerException);
        Assert.AreEqual(32, failure.InnerException.HResult & 0xFFFF, "元のWin32原因（共有違反）を包んで残します。");
        string receipt = File.ReadAllText(update.ReceiptPath);
        StringAssert.Contains(receipt, "exclusive access");
        StringAssert.Contains(receipt, "restart.exe");
        Assert.AreEqual(canonicalBefore, ComputeCanonicalTreeHash(update.App));
        Assert.AreEqual(backupBefore, ComputeTreeHash(update.Backup, includePreservedTopLevel: false));
        Assert.AreEqual("previous-generation", File.ReadAllText(Path.Combine(update.Backup, "previous", "retained.txt")));
        CollectionAssert.AreEqual(new[] { update.RestartExe }, launches, "失敗後は旧アプリを一度だけ再起動します。");
    }
}
