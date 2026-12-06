using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.Tests;

public sealed partial class ScoreViewerRegistrationWorkflowOwnerTests
{
    /// <summary>
    /// 異なる場所の同名譜面を、元のファイル名とバイト列のまま別々に送ります。コピー後は照会開始時から元を移動できます。
    /// 同じMD5の2行も照会・確認・送信に2件を残し、結果は固定した元の行を指します。
    /// </summary>
    [TestMethod]
    [DataRow(false, DisplayName = "同名・異なるMD5")]
    [DataRow(true, DisplayName = "同名・同じMD5")]
    public async Task Register_SendsIndependentCopiesAfterReleasingLibraryAdmission(bool duplicateHash)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        const string fileName = "譜面 01.bms";
        byte[] firstBytes = "#PLAYER 1\r\n#TITLE 最初\r\n"u8.ToArray();
        byte[] secondBytes = duplicateHash ? firstBytes : "#PLAYER 1\n#TITLE 別の譜面\n"u8.ToArray();
        ScoreViewerCandidate first = CreateOwned(workspace, "First", Path.Combine("first", fileName), firstBytes);
        ScoreViewerCandidate second = CreateOwned(workspace, "Second", Path.Combine("second", fileName), secondBytes);
        ScoreViewerCandidate[] expected = new[] { first, second };
        var calls = new List<string>();
        var sentBytes = new List<byte[]>();
        var synchronizer = new ChartFileOperationSynchronizer();
        var gateway = new RecordingGateway
        {
            RegistrationStatus = hash =>
            {
                if (calls.Count == 0 && synchronizer.TryEnter(out IDisposable lease))
                {
                    using (lease)
                    {
                        File.Move(first.Path, workspace.GetPath("first-moved.bms"));
                        File.Move(second.Path, workspace.GetPath("second-moved.bms"));
                    }
                }
                calls.Add("query " + hash);
                return false;
            },
            UploadResult = path =>
            {
                calls.Add("upload " + Path.GetFileName(path));
                sentBytes.Add(File.ReadAllBytes(path));
                return ScoreViewerUploadResponse.Success(string.Empty);
            },
        };
        var interaction = new RecordingInteraction { OnConfirm = _ => calls.Add("confirm") };
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, gateway, interaction, synchronizer: synchronizer);
        bool? libraryRequestAcceptedDuringCopy = null;
        owner.ProgressChanged += () =>
        {
            if (owner.Progress is { Phase: ScoreViewerRegistrationPhase.Copy, Processed: 0 })
            {
                libraryRequestAcceptedDuringCopy = synchronizer.TryEnter(out IDisposable lease);
                lease?.Dispose();
            }
        };

        ScoreViewerRegistrationResult? result = await owner.RunAsync(ScoreViewerMenuDecision.Resolve(expected), "test");

        Assert.IsNotNull(result);
        Assert.AreEqual(false, libraryRequestAcceptedDuringCopy);
        Assert.IsTrue(File.Exists(workspace.GetPath("first-moved.bms")));
        Assert.IsTrue(File.Exists(workspace.GetPath("second-moved.bms")));
        Assert.AreEqual(2, result.UploadedCount);
        CollectionAssert.AreEqual(new[] { "query " + first.Md5, "query " + second.Md5, "confirm", "upload " + fileName, "upload " + fileName }, calls);
        Assert.IsNotNull(interaction.ConfirmedPlan);
        Assert.AreEqual(2, interaction.ConfirmedPlan.UploadCandidateCount);
        CollectionAssert.AreEqual(new[] { first.Path, second.Path }, result.Items.Select(item => item.Target.Path).ToArray());
        CollectionAssert.AreEqual(new[] { first.Md5, second.Md5 }, result.Items.Select(item => item.Target.Hash).ToArray());
        CollectionAssert.AreEqual(new[] { first.Title, second.Title }, result.Items.Select(item => item.Target.Title).ToArray());
        Assert.AreNotEqual(gateway.UploadPaths[0], gateway.UploadPaths[1]);
        CollectionAssert.AreEqual(firstBytes, sentBytes[0]);
        CollectionAssert.AreEqual(secondBytes, sentBytes[1]);
        AssertUploadCopiesReclaimed(gateway.UploadPaths);
        await AssertIdleAsync(owner, synchronizer);
    }

    /// <summary>ライブラリ変更中のパス付き操作は即座に一度だけ拒否し、パスのない単一行は独立にMD5で開きます。</summary>
    [TestMethod]
    public async Task Open_WhenLibraryAdmissionIsHeld_RejectsPathRequestWithoutInspectingIt()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate missing = new(ChartFileKind.Bms, Md5A, workspace.GetPath("missing.bms"), "Missing");
        ScoreViewerCandidate noPath = new(ChartFileKind.Bms, Md5B, null, "No path");
        var gateway = new RecordingGateway();
        var interaction = new RecordingInteraction();
        var synchronizer = new ChartFileOperationSynchronizer();
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, gateway, interaction, synchronizer: synchronizer);
        Assert.IsTrue(synchronizer.TryEnter(out IDisposable lease));
        Task<ScoreViewerRegistrationResult?>? rejected = null;
        Task<ScoreViewerRegistrationResult?>? hashOnly = null;
        try
        {
            rejected = Task.Run(() => owner.RunAsync(ScoreViewerMenuDecision.Resolve([missing]), "test"));
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(rejected, "共通受付を保持中のパス付き操作");
            Assert.IsNull(await rejected);
            Assert.IsNull(interaction.OpenedUrl, "パス付きの要求は実体がなくても共通受付の取得が先。");
            CollectionAssert.AreEqual(new[] { true }, interaction.BusyWarnings);

            hashOnly = Task.Run(() => owner.RunAsync(ScoreViewerMenuDecision.Resolve([noPath]), "test"));
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(hashOnly, "共通受付を保持中のパスなし操作");
            ScoreViewerRegistrationResult? opened = await hashOnly;
            Assert.IsNotNull(opened);
            Assert.AreEqual(ScoreViewerRegistrationItemStatus.HashOnly, opened.Items.Single().Status);
            Assert.IsNotNull(interaction.OpenedUrl);
            StringAssert.EndsWith(interaction.OpenedUrl, "?md5=" + noPath.Md5);
        }
        finally
        {
            lease.Dispose();
            if (rejected != null)
            {
                await rejected;
            }
            if (hashOnly != null)
            {
                await hashOnly;
            }
        }

        Assert.AreEqual(0, gateway.StatusHashes.Count);
        Assert.AreEqual(0, gateway.UploadPaths.Count);
        Assert.AreEqual(0, interaction.ConfirmationCount);
        CollectionAssert.AreEqual(new[] { true }, interaction.BusyWarnings);
        await AssertIdleAsync(owner, synchronizer);
    }

    /// <summary>単一行で実在する譜面の内容が確定済みMD5と異なる場合と実体を読めない場合は、MD5で開かず個別失敗にします。</summary>
    [TestMethod]
    [DataRow(false, DisplayName = "内容が別譜面に差し替わっている")]
    [DataRow(true, DisplayName = "File.Existsで実在するが読み取れない")]
    public async Task Open_WhenExistingSourceCannotBeVerified_DoesNotOpenOrContactGateway(bool unreadable)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate source = CreateOwned(workspace, "Source");
        if (!unreadable)
        {
            File.WriteAllBytes(source.Path, "#PLAYER 1\n#TITLE Replaced\n"u8.ToArray());
        }

        using FileStream? exclusive = unreadable
            ? File.Open(source.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)
            : null;
        Assert.IsTrue(File.Exists(source.Path));

        var gateway = new RecordingGateway();
        var interaction = new RecordingInteraction();
        var synchronizer = new ChartFileOperationSynchronizer();
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, gateway, interaction, synchronizer: synchronizer);

        ScoreViewerRegistrationResult? result = await owner.RunAsync(ScoreViewerMenuDecision.Resolve([source]), "test");

        Assert.IsNotNull(result);
        Assert.AreEqual(ScoreViewerRegistrationItemStatus.CopyFailed, result.Items.Single().Status);
        Assert.AreEqual(source.Path, result.Items.Single().Target.Path);
        Assert.IsNull(interaction.OpenedUrl);
        Assert.AreEqual(0, interaction.ConfirmationCount);
        Assert.AreEqual(0, gateway.StatusHashes.Count);
        Assert.AreEqual(0, gateway.UploadPaths.Count);
        await AssertIdleAsync(owner, synchronizer);
    }

    /// <summary>コピー・照会・送信は各段階の実対象を分母にし、個別失敗も処理済みに数えて後続を処理します。</summary>
    [TestMethod]
    public async Task Register_ProgressCountsEachPhaseAndItsFailures()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate missing = new(ChartFileKind.Bms, Md5A, workspace.GetPath("missing.bms"), "Missing");
        ScoreViewerCandidate noPath = new(ChartFileKind.Bms, Md5B, null, "No path");
        ScoreViewerCandidate queryFailure = CreateOwned(workspace, "Query failure");
        ScoreViewerCandidate registered = CreateOwned(workspace, "Registered");
        ScoreViewerCandidate uploadFailure = CreateOwned(workspace, "Upload failure");
        ScoreViewerCandidate uploaded = CreateOwned(workspace, "Uploaded");
        var gateway = new RecordingGateway
        {
            RegistrationStatus = hash => hash == queryFailure.Md5
                ? throw new IOException("query failure")
                : hash == registered.Md5,
            UploadResult = path => Path.GetFileName(path) == Path.GetFileName(uploadFailure.Path)
                ? ScoreViewerUploadResponse.Rejected("rejected")
                : ScoreViewerUploadResponse.Success(string.Empty),
        };
        var synchronizer = new ChartFileOperationSynchronizer();
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, gateway, new RecordingInteraction(), synchronizer: synchronizer);
        var progress = new List<(ScoreViewerRegistrationPhase Phase, int Processed, int Total)>();
        owner.ProgressChanged += () =>
        {
            if (owner.Progress is { } current)
            {
                (ScoreViewerRegistrationPhase Phase, int Processed, int Total) snapshot = (current.Phase, current.Processed, current.Total);
                if (progress.Count == 0 || progress[^1] != snapshot)
                {
                    progress.Add(snapshot);
                }
            }
        };

        ScoreViewerRegistrationResult? result = await owner.RunAsync(
            ScoreViewerMenuDecision.Resolve([missing, noPath, queryFailure, registered, uploadFailure, uploaded]), "test");

        Assert.IsNotNull(result);
        CollectionAssert.AreEqual(new[]
        {
            ScoreViewerRegistrationItemStatus.CopyFailed,
            ScoreViewerRegistrationItemStatus.StatusCheckFailed,
            ScoreViewerRegistrationItemStatus.AlreadyRegistered,
            ScoreViewerRegistrationItemStatus.UploadFailed,
            ScoreViewerRegistrationItemStatus.Uploaded,
        }, result.Items.Select(item => item.Status).ToArray());
        (ScoreViewerRegistrationPhase Phase, int Processed, int Total)[] expected =
        [
            .. Enumerable.Range(0, 6).Select(processed => (ScoreViewerRegistrationPhase.Copy, processed, 5)),
            .. Enumerable.Range(0, 5).Select(processed => (ScoreViewerRegistrationPhase.Query, processed, 4)),
            .. Enumerable.Range(0, 3).Select(processed => (ScoreViewerRegistrationPhase.Upload, processed, 2)),
        ];
        CollectionAssert.AreEqual(expected, progress);
        AssertUploadCopiesReclaimed(gateway.UploadPaths);
        await AssertIdleAsync(owner, synchronizer);
    }

    /// <summary>
    /// コピーまたは照会が1件進んだところで中断すると、次の対象・次の段階を開始せず、確保済みの一時領域と受付を回収します。
    /// </summary>
    [TestMethod]
    [DoNotParallelize]
    [DataRow(true, DisplayName = "コピー1件の直後で中断")]
    [DataRow(false, DisplayName = "照会1件の実行中に中断")]
    public async Task Register_CancelDuringCopyOrQuery_StopsBeforeTheNextItem(bool cancelDuringCopy)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate first = CreateOwned(workspace, "First");
        ScoreViewerCandidate second = CreateOwned(workspace, "Second");
        var synchronizer = new ChartFileOperationSynchronizer();
        var interaction = new RecordingInteraction();
        var gateway = new RecordingGateway();
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, gateway, interaction, synchronizer: synchronizer);
        (string session, string[] initialDirectories) = ObserveManagedDirectory();
        string[] copiedBeforeCancel = [];
        string[] copiedAtRelease = [];
        var seen = new List<ScoreViewerRegistrationPhase>();
        owner.ProgressChanged += () =>
        {
            if (owner.Progress is not { } current)
            {
                return;
            }
            seen.Add(current.Phase);
            if (cancelDuringCopy && current is { Phase: ScoreViewerRegistrationPhase.Copy, Processed: 1, CanCancel: true })
            {
                copiedBeforeCancel = NewManagedFiles(session, initialDirectories);
                owner.Cancel();
            }
        };
        gateway.RegistrationStatus = hash =>
        {
            if (!cancelDuringCopy && hash == first.Md5)
            {
                copiedBeforeCancel = NewManagedFiles(session, initialDirectories);
                owner.Cancel();
            }
            return false;
        };
        synchronizer.AvailabilityChanged += (_, _) =>
        {
            if (!synchronizer.IsActive)
            {
                copiedAtRelease = NewManagedFiles(session, initialDirectories);
            }
        };

        ScoreViewerRegistrationResult? result = await owner.RunAsync(ScoreViewerMenuDecision.Resolve([first, second]), "test");

        Assert.IsNotNull(result);
        Assert.IsTrue(result.WasCancelled);
        ScoreViewerRegistrationPhase[] expectedPhases = cancelDuringCopy
            ? [ScoreViewerRegistrationPhase.Copy]
            : [ScoreViewerRegistrationPhase.Copy, ScoreViewerRegistrationPhase.Query];
        CollectionAssert.AreEqual(expectedPhases, seen.Distinct().ToArray());
        string[] expectedFiles = cancelDuringCopy
            ? [Path.GetFileName(first.Path)]
            : [Path.GetFileName(first.Path), Path.GetFileName(second.Path)];
        CollectionAssert.AreEquivalent(expectedFiles, copiedBeforeCancel);
        if (cancelDuringCopy)
        {
            CollectionAssert.DoesNotContain(copiedAtRelease, Path.GetFileName(second.Path), "後続譜面のコピーが作られた。");
        }
        CollectionAssert.AreEqual(cancelDuringCopy ? Array.Empty<string>() : new[] { first.Md5 }, gateway.StatusHashes);
        Assert.AreEqual(0, gateway.UploadPaths.Count);
        Assert.AreEqual(0, interaction.ConfirmationCount);
        CollectionAssert.AreEquivalent(initialDirectories, Directory.GetDirectories(session));
        await AssertIdleAsync(owner, synchronizer);
    }

    /// <summary>
    /// 送信の応答待ち中は追加登録を一度だけ拒否し、パスなしの単一行は開けます。中断・閉鎖後も開始済みの送信を結果に残し、
    /// 後続を開始せず、一時領域を回収してからアイドル待ちが終わります。
    /// </summary>
    [TestMethod]
    [DataRow(false, DisplayName = "送信中断")]
    [DataRow(true, DisplayName = "送信中に受付閉鎖")]
    public async Task Register_CancelOrCloseDuringUpload_SettlesOnlyTheStartedRequest(bool close)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate first = CreateOwned(workspace, "First");
        ScoreViewerCandidate second = CreateOwned(workspace, "Second");
        ScoreViewerCandidate competing = CreateOwned(workspace, "Competing");
        ScoreViewerCandidate noPath = new(ChartFileKind.Bms, Md5B, null, "No path");
        var uploadStarted = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseUpload = new ManualResetEventSlim(false);
        var gateway = new RecordingGateway
        {
            UploadResult = path =>
            {
                uploadStarted.TrySetResult(path);
                releaseUpload.Wait();
                return ScoreViewerUploadResponse.Success("started-response");
            },
        };
        var interaction = new RecordingInteraction();
        var synchronizer = new ChartFileOperationSynchronizer();
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, gateway, interaction, synchronizer: synchronizer);
        var waitingDecision = ScoreViewerMenuDecision.Resolve([competing]);
        Task<ScoreViewerRegistrationResult?> registration = owner.RunAsync(ScoreViewerMenuDecision.Resolve([first, second]), "test");
        Task<ScoreViewerRegistrationResult?>? competingRun = null;
        Task<ScoreViewerRegistrationResult?>? hashOnlyRun = null;
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(uploadStarted.Task, registration, "最初の送信開始");
            Assert.IsFalse(synchronizer.IsActive);
            Assert.IsTrue(File.Exists(await uploadStarted.Task));
            competingRun = Task.Run(() => owner.RunAsync(waitingDecision, "competing"));
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(competingRun, "送信中の追加登録", registration);
            Assert.IsNull(await competingRun);
            CollectionAssert.AreEqual(new[] { false }, interaction.BusyWarnings);

            hashOnlyRun = Task.Run(() => owner.RunAsync(ScoreViewerMenuDecision.Resolve([noPath]), "hash-only"));
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(hashOnlyRun, "送信中のパスなし操作", registration);
            ScoreViewerRegistrationResult? hashOnly = await hashOnlyRun;
            Assert.IsNotNull(hashOnly);
            Assert.AreEqual(ScoreViewerRegistrationItemStatus.HashOnly, hashOnly.Items.Single().Status);
            Assert.IsNotNull(interaction.OpenedUrl);
            StringAssert.EndsWith(interaction.OpenedUrl, "?md5=" + noPath.Md5);

            if (close)
            {
                owner.CloseAdmission();
            }
            else
            {
                owner.Cancel();
            }

            Task idle = owner.WaitForIdleAsync();
            Assert.IsFalse(idle.IsCompleted, "開始済み送信が終わる前に待機が終わった。");
            Assert.IsTrue(owner.Progress is { Phase: ScoreViewerRegistrationPhase.Upload, CanCancel: false });

            releaseUpload.Set();
            await idle;
            AssertUploadCopiesReclaimed([await uploadStarted.Task]);
            Assert.IsNull(owner.Progress);
        }
        finally
        {
            releaseUpload.Set();
            await registration;
            if (competingRun != null)
            {
                await competingRun;
            }
            if (hashOnlyRun != null)
            {
                await hashOnlyRun;
            }
        }

        ScoreViewerRegistrationResult? result = await registration;
        Assert.IsNotNull(result);
        Assert.IsTrue(result.WasCancelled);
        Assert.AreEqual(1, result.UploadedCount);
        ScoreViewerRegistrationItem uploaded = result.Items.Single(item => item.IsUploaded);
        Assert.AreEqual("started-response", uploaded.Hash);
        Assert.AreEqual(first.Path, uploaded.Target.Path);
        CollectionAssert.AreEqual(new[] { first.Md5, second.Md5 }, gateway.StatusHashes);
        CollectionAssert.AreEqual(new[] { await uploadStarted.Task }, gateway.UploadPaths);
        await AssertIdleAsync(owner, synchronizer);

        ScoreViewerRegistrationResult? fresh = await owner.RunAsync(waitingDecision, "explicit-new-request");

        if (close)
        {
            Assert.IsNull(fresh);
            Assert.AreEqual(1, gateway.UploadPaths.Count);
        }
        else
        {
            Assert.IsNotNull(fresh);
            Assert.AreEqual(1, fresh.UploadedCount);
            Assert.AreEqual(2, gateway.UploadPaths.Count);
            AssertUploadCopiesReclaimed(gateway.UploadPaths);
        }
    }

    private static (string Session, string[] InitialDirectories) ObserveManagedDirectory()
    {
        // 実セッションのディレクトリを別テストが増減しないケースだけで、送信前に終わる操作の回収を調べる。
        string probe = TempDirectoryPublisher.Get("test");
        string session = Path.GetDirectoryName(probe) ?? throw new InvalidOperationException(probe);
        Assert.IsTrue(TempDirectoryPublisher.TryDeleteManagedPath(probe));
        return (session, Directory.GetDirectories(session));
    }

    private static string[] NewManagedFiles(string session, string[] initialDirectories)
        => Directory.GetDirectories(session).Except(initialDirectories)
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            .Select(Path.GetFileName)
            .OfType<string>()
            .ToArray();

    private static void AssertUploadCopiesReclaimed(IEnumerable<string> paths)
    {
        foreach (string path in paths)
        {
            Assert.IsTrue(TempDirectoryPublisher.IsManagedPath(path));
            Assert.IsFalse(File.Exists(path));
            DirectoryInfo operationDirectory = new FileInfo(path).Directory?.Parent
                ?? throw new InvalidOperationException(path);
            Assert.IsFalse(operationDirectory.Exists);
        }
    }

    private static async Task AssertIdleAsync(ScoreViewerRegistrationWorkflowOwner owner, ChartFileOperationSynchronizer synchronizer)
    {
        await owner.WaitForIdleAsync();
        Assert.IsNull(owner.Progress);
        Assert.IsTrue(synchronizer.TryEnter(out IDisposable lease));
        lease.Dispose();
    }
}
