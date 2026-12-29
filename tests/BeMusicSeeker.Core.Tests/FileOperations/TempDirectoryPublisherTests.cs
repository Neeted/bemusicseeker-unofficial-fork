using BeMusicSeeker.Runtime;
using BeMusicSeeker.TestSupport.Files;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class TempDirectoryPublisherTests
{
    private const string MarkerName = ".bemusicseeker-temp-session";
    private const string KnownMarker = "BeMusicSeeker managed temporary session v2";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>並列の初回取得でも各返却時に生存leaseが成立し、同一セッション内に独立した領域を作ることを確認する。</summary>
    /// <remarks>所有者を直接分離して実FSと排他Streamを観測する。異なるプロセスと強制終了後の回収はプロセス試験が分担する。</remarks>
    [TestMethod]
    public async Task ConcurrentFirstGetsReturnDistinctDirectoriesWithCompletedSessionMarker()
    {
        await using var scope = new SessionScope();
        TemporaryDirectorySession owner = scope.CreateOwner();
        using var ready = new CountdownEvent(2);
        using var start = new ManualResetEventSlim();
        var workers = new List<Task<string>>();
        try
        {
            for (int i = 0; i < 2; i++)
            {
                workers.Add(Task.Factory.StartNew(() =>
                {
                    ready.Signal();
                    Assert.IsTrue(start.Wait(Timeout), "並列取得の開始通知がありません。");
                    string path = owner.Get("parallel-first-get");
                    Assert.IsTrue(Directory.Exists(path));
                    Assert.IsTrue(owner.IsManagedPath(path));
                    AssertLeaseHeld(Path.GetDirectoryName(path) ?? throw new AssertFailedException());
                    return path;
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default));
            }
            Assert.IsTrue(ready.Wait(Timeout), "並列取得workerが準備されません。");
            start.Set();
            string[] paths = await Task.WhenAll(workers).WaitAsync(Timeout);
            Assert.AreEqual(2, paths.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.AreEqual(Path.GetDirectoryName(paths[0]), Path.GetDirectoryName(paths[1]));
        }
        finally
        {
            start.Set();
            await Task.WhenAll(workers).WaitAsync(Timeout);
        }
    }

    /// <summary>所有scopeにGUIDセッションを作り、実在と所有境界を確認する。地域依存の日時・整数書式は管理名に持ち込まない。</summary>
    [TestMethod]
    public async Task GetCreatesManagedDirectory()
    {
        await using var scope = new SessionScope();
        TemporaryDirectorySession owner = scope.CreateOwner();
        string path = owner.Get("unit-test");
        string session = Path.GetDirectoryName(path) ?? throw new AssertFailedException();
        string sessionName = Path.GetFileName(session);
        Assert.IsTrue(sessionName.StartsWith("session-", StringComparison.Ordinal));
        Assert.IsTrue(Guid.TryParseExact(sessionName[8..], "N", out _));
        Assert.AreEqual(scope.Root, Path.GetDirectoryName(session));
        Assert.IsTrue(Directory.Exists(path));
        Assert.IsTrue(owner.IsManagedPath(path));
    }

    /// <summary>自セッション内の実ファイルとleafだけを削除し、別ownerのleaf・scope直下の利用者データ・markerなしのsession風フォルダを保持する。</summary>
    [TestMethod]
    public async Task TryDeleteManagedPathDeletesOnlyManagedPaths()
    {
        await using var scope = new SessionScope();
        TemporaryDirectorySession owner = scope.CreateOwner();
        TemporaryDirectorySession otherOwner = scope.CreateOwner();
        string leaf = owner.Get("delete");
        string file = Path.Combine(leaf, "archive.zip");
        File.WriteAllText(file, "temporary archive");
        string otherLeaf = otherOwner.Get("other");
        string manualFile = Path.Combine(scope.Root, "manual.zip");
        File.WriteAllText(manualFile, "user owned");
        string manualSession = Path.Combine(scope.Root, "session-manual");
        Directory.CreateDirectory(manualSession);
        string manualArchive = Path.Combine(manualSession, "archive.zip");
        File.WriteAllText(manualArchive, "user owned archive");

        Assert.IsTrue(owner.TryDeleteManagedPath(file));
        Assert.IsTrue(owner.TryDeleteManagedPath(leaf));
        Assert.IsFalse(File.Exists(file));
        Assert.IsFalse(Directory.Exists(leaf));
        foreach (string unmanaged in new[] { otherLeaf, manualFile, manualSession })
        {
            Assert.IsFalse(owner.IsManagedPath(unmanaged));
            Assert.IsFalse(owner.TryDeleteManagedPath(unmanaged));
        }
        Assert.IsTrue(Directory.Exists(otherLeaf));
        Assert.AreEqual("user owned", File.ReadAllText(manualFile));
        Assert.AreEqual("user owned archive", File.ReadAllText(manualArchive));
    }

    /// <summary>起動時の回収は、作成印の版や有無によらず未使用の過去のセッションをすべて削除し、使用中のセッションと `session-*` 以外の項目を残す。</summary>
    [TestMethod]
    public async Task CleanupStaleDirectoriesDeletesEveryInactiveSession()
    {
        await using var scope = new SessionScope();
        TemporaryDirectorySession live = scope.CreateOwner();
        TemporaryDirectorySession cleaner = scope.CreateOwner();
        string liveLeaf = live.Get("live");
        string liveFile = Path.Combine(liveLeaf, "archive.zip");
        File.WriteAllText(liveFile, "live archive");
        string unmarked = Path.Combine(scope.Root, "session-manual");
        Directory.CreateDirectory(unmarked);
        File.WriteAllText(Path.Combine(unmarked, "file.bin"), "leftover");
        string[] stale =
        [
            scope.CreateMarkedSession(KnownMarker),
            scope.CreateMarkedSession("BeMusicSeeker managed temporary session v3"),
            scope.CreateMarkedSession("BeMusicSeeker managed temporary session"),
            unmarked
        ];
        string manual = Path.Combine(scope.Root, "manual.zip");
        File.WriteAllText(manual, "manual archive");
        string otherFolder = Path.Combine(scope.Root, "other");
        Directory.CreateDirectory(otherFolder);
        var warnings = new List<Exception>();

        await cleaner.StartAsync(null, logWarning: (path, error) => warnings.Add(new IOException(path, error))).WaitAsync(Timeout);

        Assert.AreEqual(0, warnings.Count);
        foreach (string session in stale) { Assert.IsFalse(Directory.Exists(session), session); }
        Assert.AreEqual("live archive", File.ReadAllText(liveFile));
        AssertLeaseHeld(Path.GetDirectoryName(liveLeaf) ?? throw new AssertFailedException());
        Assert.AreEqual("manual archive", File.ReadAllText(manual));
        Assert.IsTrue(Directory.Exists(otherFolder));
    }

    /// <summary>終了開始で新Getを止め、開始済み回収の実終端までは自leaseとleafを保持し、解放後に削除するか、残す指定ならファイルを残す。再終了は同じTaskで再起動しない。起動時整理の完了は回収の実終端で完了する。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RemoveAllStopsGetsAndDrainsCleanupBeforeReleasingLease(bool keepFiles)
    {
        await using var scope = new SessionScope();
        TemporaryDirectorySession owner = scope.CreateOwner();
        Assert.IsTrue(owner.StartupCompletion.IsCompletedSuccessfully, "入口を呼ぶ前は待たせません。");
        string leaf = owner.Get("terminal");
        string file = Path.Combine(leaf, "chart.bms");
        File.WriteAllText(file, "pending");
        string session = Path.GetDirectoryName(leaf) ?? throw new AssertFailedException();
        scope.CreateMarkedSession(KnownMarker);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var warnings = new List<Exception>();
        Task cleanup = owner.StartAsync(null, _ =>
        {
            entered.SetResult();
            if (!release.Wait(Timeout)) { throw new TimeoutException("回収終端の解放通知がありません。"); }
        }, (path, error) => warnings.Add(new IOException(path, error)));
        Task? terminal = null;
        try
        {
            await entered.Task.WaitAsync(Timeout);
            Assert.IsFalse(owner.StartupCompletion.IsCompleted);
            terminal = owner.RemoveAllAsync((path, error) => warnings.Add(new IOException(path, error)), keepFiles);
            Assert.AreSame(terminal, owner.RemoveAllAsync());
            Assert.ThrowsExactly<ObjectDisposedException>(() => owner.Get("after-stop"));
            Assert.IsFalse(terminal.IsCompleted);
            Assert.IsFalse(cleanup.IsCompleted);
            Assert.IsTrue(Directory.Exists(leaf));
            AssertLeaseHeld(session);
        }
        finally
        {
            release.Set();
            await cleanup.WaitAsync(Timeout);
            if (terminal != null) { await terminal.WaitAsync(Timeout); }
        }
        Assert.AreEqual(0, warnings.Count);
        Assert.IsTrue(owner.StartupCompletion.IsCompletedSuccessfully);
        Assert.AreEqual(keepFiles, Directory.Exists(session));
        if (keepFiles)
        {
            Assert.AreEqual("pending", File.ReadAllText(file));
            using var released = new FileStream(Path.Combine(session, MarkerName), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        Assert.ThrowsExactly<ObjectDisposedException>(() => owner.Get("after-complete"));
        Assert.AreSame(terminal, owner.RemoveAllAsync());
    }

    /// <summary>ファイルを残す終了でも、作成印以外のファイルが一つもないセッションは削除し、空のセッションを溜めない。</summary>
    [TestMethod]
    [DataRow("file", true)]
    [DataRow("nested-empty", false)]
    [DataRow("no-get", false)]
    public async Task RemoveAllKeepingFilesRemovesOnlySessionsWithoutFiles(string content, bool remains)
    {
        await using var scope = new SessionScope();
        TemporaryDirectorySession owner = scope.CreateOwner();
        await owner.StartAsync(scope.ConfiguredFolder, cleanUpStaleSessions: false).WaitAsync(Timeout);
        Assert.AreEqual(1, scope.SessionCount(scope.ManagedRoot));
        if (content != "no-get")
        {
            string nested = Path.Combine(owner.Get("work"), "nested", "deep");
            Directory.CreateDirectory(nested);
            if (content == "file") { File.WriteAllText(Path.Combine(nested, "chart.bms"), "pending"); }
        }

        await owner.RemoveAllAsync(keepSessionFiles: true).WaitAsync(Timeout);

        Assert.AreEqual(remains ? 1 : 0, scope.SessionCount(scope.ManagedRoot));
    }

    /// <summary>手動削除は両ルートの過去のセッションから、参照と重ならない作業フォルダだけを列挙・削除する。参照が作業フォルダ自身・配下・上位のどれでも作業フォルダ全体を残し、使用中の他所有者には触れない。</summary>
    [TestMethod]
    public async Task ManualCleanupKeepsWholeReferencedWorkFoldersInPastSessions()
    {
        await using var scope = new SessionScope();
        TemporaryDirectorySession live = scope.CreateOwner();
        string liveFile = CreateWork(live.Get("live"));
        TemporaryDirectorySession owner = scope.CreateOwner();
        await owner.StartAsync(scope.ConfiguredFolder, cleanUpStaleSessions: false).WaitAsync(Timeout);
        string mixed = scope.CreateMarkedSession(KnownMarker);
        string self = Path.Combine(mixed, "self"), child = Path.Combine(mixed, "child"), orphan = Path.Combine(mixed, "orphan");
        string[] kept = [CreateWork(self), CreateWork(child), CreateWork(Path.Combine(child, "shared"))];
        CreateWork(orphan);
        string looseFile = Path.Combine(mixed, "loose.bin");
        File.WriteAllText(looseFile, "loose");
        string wholeSession = scope.CreateMarkedSession(KnownMarker, scope.ManagedRoot);
        string wholeFile = CreateWork(Path.Combine(wholeSession, "work"));
        string unused = scope.CreateMarkedSession(KnownMarker, scope.ManagedRoot);
        string unusedWork = Path.Combine(unused, "work");
        CreateWork(unusedWork);
        string[] references = [self + Path.DirectorySeparatorChar, Path.Combine(child, "package", "chart.bms"), wholeSession, @"C:\elsewhere\pending"];

        IReadOnlyList<string> found = owner.FindUnreferencedWorkFolders(references);
        CollectionAssert.AreEquivalent(new[] { orphan, looseFile, Path.Combine(mixed, "archive.zip"), unusedWork, Path.Combine(unused, "archive.zip") }, found.ToArray());
        TemporaryFolderCleanupResult result = owner.DeleteWorkFolders(found);

        Assert.AreEqual(5, result.DeletedCount);
        Assert.AreEqual(0, result.Failures.Count);
        Assert.IsFalse(Directory.Exists(orphan));
        Assert.IsFalse(File.Exists(looseFile));
        Assert.IsFalse(Directory.Exists(unused), "作成印だけになったセッションも片付けます。");
        foreach (string file in kept.Append(wholeFile).Append(liveFile)) { Assert.AreEqual("work", File.ReadAllText(file)); }
        Assert.AreEqual(0, owner.FindUnreferencedWorkFolders([scope.Root]).Count, "ルートの上位が参照されていれば全体を残します。");
    }

    /// <summary>現在のセッションでは、保留から外したと記録した作業フォルダのうち参照のないものだけを対象にし、処理中かもしれない未記録のフォルダを残す。</summary>
    [TestMethod]
    public async Task ManualCleanupInCurrentSessionDeletesOnlyReleasedFolders()
    {
        await using var scope = new SessionScope();
        TemporaryDirectorySession owner = scope.CreateOwner();
        string released = owner.Get("released"), stillPending = owner.Get("pending"), active = owner.Get("active");
        foreach (string folder in new[] { released, stillPending, active }) { CreateWork(folder); }
        owner.ReleaseWorkFolder(Path.Combine(released, "package"));
        owner.ReleaseWorkFolder(Path.Combine(stillPending, "first"));
        owner.ReleaseWorkFolder(Path.GetDirectoryName(active)!);
        owner.ReleaseWorkFolder(Path.Combine(scope.Root, "outside"));

        IReadOnlyList<string> found = owner.FindUnreferencedWorkFolders([Path.Combine(stillPending, "second")]);
        CollectionAssert.AreEqual(new[] { released }, found.ToArray());
        Assert.AreEqual(1, owner.DeleteWorkFolders(found).DeletedCount);

        Assert.IsFalse(Directory.Exists(released));
        Assert.IsTrue(Directory.Exists(active));
        CollectionAssert.AreEqual(new[] { stillPending }, owner.FindUnreferencedWorkFolders([]).ToArray(), "保留から外れたら次回の対象になります。");
    }

    /// <summary>一つの作業フォルダを削除できなくても残りを削除し、失敗したパスと原因を返す。現在のセッションの失敗分は次の手動削除で再び対象になる。</summary>
    [TestMethod]
    public async Task ManualCleanupContinuesAfterOneFailureAndReportsIt()
    {
        await using var scope = new SessionScope();
        TemporaryDirectorySession owner = scope.CreateOwner();
        string blocked = owner.Get("blocked"), other = owner.Get("other");
        string blockedFile = CreateWork(blocked);
        CreateWork(other);
        owner.ReleaseWorkFolder(blocked);
        owner.ReleaseWorkFolder(other);

        TemporaryFolderCleanupResult result;
        using (new FileStream(blockedFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            result = owner.DeleteWorkFolders([blocked, other]);
        }

        Assert.AreEqual(1, result.DeletedCount);
        Assert.AreEqual(blocked, result.Failures.Single().Path);
        Assert.IsInstanceOfType<IOException>(result.Failures.Single().Failure);
        Assert.IsFalse(Directory.Exists(other));
        Assert.AreEqual("work", File.ReadAllText(blockedFile));
        Assert.AreEqual(1, owner.DeleteWorkFolders(owner.FindUnreferencedWorkFolders([])).DeletedCount);
        Assert.IsFalse(Directory.Exists(blocked));
    }

    /// <summary>指定フォルダーが空（空白だけを含む）なら、検査用のI/Oも指定側の作成もなく、既定ルートで確定する。最初の取得まで既定側にもセッションを作らない。</summary>
    /// <remarks>フォールバックではなく既定の確定であり、確定結果は指定フォルダーも原因も持たない。</remarks>
    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public async Task EmptyConfiguredFolderResolvesDefaultRootWithoutIo(string configured)
    {
        await using var scope = new SessionScope();
        TemporaryDirectorySession owner = scope.CreateOwner();

        await owner.StartAsync(configured).WaitAsync(Timeout);
        TemporaryDirectoryResolution resolution = await owner.Resolution.WaitAsync(Timeout);

        Assert.IsFalse(resolution.IsFallback);
        Assert.IsNull(resolution.ConfiguredFolder);
        Assert.IsNull(resolution.Failure);
        Assert.AreEqual(scope.Root, resolution.EffectiveRoot);
        Assert.AreEqual(0, scope.SessionCount(scope.Root));
        Assert.IsFalse(Directory.Exists(scope.ConfiguredFolder));
        string path = owner.Get("after-empty");
        Assert.AreEqual(scope.Root, Path.GetDirectoryName(Path.GetDirectoryName(path)));
    }

    /// <summary>完全修飾でない指定（相対・現在ドライブのルート相対・ドライブ相対）は、確立を試さずカレントディレクトリ基準にも解決せず、既定ルートへフォールバックする。</summary>
    /// <remarks>原因は設定画面の拒否理由と同じ文言を持つ。誤って作られた場合に備えて、GUID名のフォルダーをfinallyで削除する。</remarks>
    [TestMethod]
    [DataRow("relative")]
    [DataRow("rooted")]
    [DataRow("driverelative")]
    public async Task NonFullyQualifiedConfiguredFolderFallsBackWithoutEstablishing(string kind)
    {
        await using var scope = new SessionScope();
        string name = "bms-temp-" + Guid.NewGuid().ToString("N");
        string drive = Path.GetPathRoot(Directory.GetCurrentDirectory())![..2];
        string configured = kind switch { "relative" => name, "rooted" => Path.DirectorySeparatorChar + name, _ => drive + name };
        string wouldBe = Path.GetFullPath(configured);
        var warnings = new List<Exception>();
        TemporaryDirectorySession owner = scope.CreateOwner();
        try
        {
            await owner.StartAsync(configured, logWarning: (path, error) => warnings.Add(error)).WaitAsync(Timeout);
            TemporaryDirectoryResolution resolution = await owner.Resolution.WaitAsync(Timeout);

            Assert.IsTrue(resolution.IsFallback);
            Assert.AreEqual(configured, resolution.ConfiguredFolder);
            Assert.AreEqual(scope.Root, resolution.EffectiveRoot);
            Assert.AreEqual(BeMusicSeeker.Properties.Resources.TempDirectory_error_not_absolute, resolution.Failure!.Message);
            Assert.AreEqual(1, warnings.Count);
            Assert.IsFalse(Directory.Exists(wouldBe), "相対指定をカレントディレクトリ基準で作ってはならない。");
            Assert.AreEqual(0, scope.SessionCount(scope.Root));
        }
        finally
        {
            if (Directory.Exists(wouldBe)) { Directory.Delete(wouldBe, recursive: true); }
        }
    }

    /// <summary>絶対パスの指定は、起動時に作成印の書込みと排他保持まで確立して確定する。指定フォルダー自体が存在しなくても作成し、既定ルートにはセッションを作らない。取得先は指定側になる。</summary>
    [TestMethod]
    public async Task ConfiguredFolderEstablishesSessionAtStartupAndServesGets()
    {
        await using var scope = new SessionScope();
        TemporaryDirectorySession owner = scope.CreateOwner();

        await owner.StartAsync("  " + scope.ConfiguredFolder + "  ").WaitAsync(Timeout);
        TemporaryDirectoryResolution resolution = await owner.Resolution.WaitAsync(Timeout);

        Assert.IsFalse(resolution.IsFallback);
        Assert.AreEqual(scope.ConfiguredFolder, resolution.ConfiguredFolder);
        Assert.AreEqual(scope.ManagedRoot, resolution.EffectiveRoot);
        string session = Directory.EnumerateDirectories(scope.ManagedRoot, "session-*").Single();
        Assert.IsTrue(File.Exists(Path.Combine(session, MarkerName)));
        AssertLeaseHeld(session);
        Assert.AreEqual(0, scope.SessionCount(scope.Root));
        string path = owner.Get("configured");
        Assert.AreEqual(session, Path.GetDirectoryName(path));
        Assert.IsTrue(owner.IsManagedPath(path));
        Assert.AreEqual(0, scope.SessionCount(scope.Root));
    }

    /// <summary>指定側の確立に失敗したら既定ルートで確定し、指定フォルダー・実効ルート・原因を保持して警告を1回記録する。指定側に作りかけを残さず、障害を除いた後の取得も既定側のままで、保存設定は読み書きしない。</summary>
    /// <remarks>失敗は、指定フォルダー配下の `BeMusicSeeker` の位置にファイルを置いて誘発する。</remarks>
    [TestMethod]
    public async Task FailedEstablishmentFallsBackToDefaultRootWithCause()
    {
        await using var scope = new SessionScope();
        Directory.CreateDirectory(scope.ConfiguredFolder);
        File.WriteAllText(scope.ManagedRoot, "blocker");
        var warnings = new List<Exception>();
        TemporaryDirectorySession owner = scope.CreateOwner();

        await owner.StartAsync(scope.ConfiguredFolder, logWarning: (path, error) => warnings.Add(error)).WaitAsync(Timeout);
        TemporaryDirectoryResolution resolution = await owner.Resolution.WaitAsync(Timeout);

        Assert.IsTrue(resolution.IsFallback);
        Assert.AreEqual(scope.ConfiguredFolder, resolution.ConfiguredFolder);
        Assert.AreEqual(scope.Root, resolution.EffectiveRoot);
        Assert.IsNotNull(resolution.Failure);
        Assert.AreEqual(1, warnings.Count);
        Assert.AreEqual(0, scope.SessionCount(scope.Root), "既定側の確立は最初の取得まで行わない。");
        Assert.AreEqual("blocker", File.ReadAllText(scope.ManagedRoot));

        File.Delete(scope.ManagedRoot);
        string path = owner.Get("after-fallback");
        Assert.AreEqual(scope.Root, Path.GetDirectoryName(Path.GetDirectoryName(path)));
        Assert.IsFalse(Directory.Exists(scope.ManagedRoot), "確定後の取得は指定フォルダーを再び試さない。");
    }

    /// <summary>取得が起動時の入口と競っても確定は1回で同じ規則に従い、両ルート合わせてセッションは一つだけになる。入口より先の取得は既定ルートで確定し、後から入口が呼ばれても指定を適用しない。</summary>
    [TestMethod]
    public async Task ConcurrentGetAndStartupResolveOnceAcrossBothRoots()
    {
        await using var scope = new SessionScope();
        TemporaryDirectorySession racing = scope.CreateOwner();
        Task startup = racing.StartAsync(scope.ConfiguredFolder);
        string racingPath = racing.Get("racing");
        await startup.WaitAsync(Timeout);
        TemporaryDirectoryResolution racingResolution = await racing.Resolution.WaitAsync(Timeout);
        Assert.AreEqual(1, scope.SessionCount(scope.Root) + scope.SessionCount(scope.ManagedRoot));
        Assert.AreEqual(racingResolution.EffectiveRoot, Path.GetDirectoryName(Path.GetDirectoryName(racingPath)));
        Assert.IsFalse(racingResolution.IsFallback);

        string lateConfigured = Path.Combine(scope.Root, "late-configured");
        TemporaryDirectorySession getFirst = scope.CreateOwner();
        string firstPath = getFirst.Get("first");
        await getFirst.StartAsync(lateConfigured).WaitAsync(Timeout);
        TemporaryDirectoryResolution lateResolution = await getFirst.Resolution.WaitAsync(Timeout);
        Assert.IsFalse(lateResolution.IsFallback);
        Assert.AreEqual(scope.Root, lateResolution.EffectiveRoot);
        Assert.AreEqual(scope.Root, Path.GetDirectoryName(Path.GetDirectoryName(firstPath)));
        Assert.IsFalse(Directory.Exists(lateConfigured));
    }

    /// <summary>既定ルートで確定した後の取得のI/O失敗は取得元へ伝播し、繰り返しても別のルートへ置き換えて成功にしない。</summary>
    /// <remarks>既定ルートの位置にファイルを置いて誘発する。</remarks>
    [TestMethod]
    public async Task GetFailureAfterDefaultResolutionPropagates()
    {
        await using var scope = new SessionScope();
        string blocked = Path.Combine(scope.Root, "blocked-default");
        File.WriteAllText(blocked, "blocker");
        var owner = new TemporaryDirectorySession(blocked);

        await owner.StartAsync(null).WaitAsync(Timeout);
        TemporaryDirectoryResolution resolution = await owner.Resolution.WaitAsync(Timeout);

        Assert.IsFalse(resolution.IsFallback);
        Assert.ThrowsExactly<IOException>(() => owner.Get("first"));
        Assert.ThrowsExactly<IOException>(() => owner.Get("second"));
        Assert.AreEqual("blocker", File.ReadAllText(blocked));
    }

    /// <summary>起動時の回収は実効ルートと既定ルートの両方を対象にし、使用中の他所有者を残す。自動整理がOFFなら、確定だけを行って過去のセッションを両ルートに残す。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CleanupCoversEffectiveAndDefaultRoots(bool autoClean)
    {
        await using var scope = new SessionScope();
        TemporaryDirectorySession liveDefault = scope.CreateOwner();
        string liveDefaultFile = Path.Combine(liveDefault.Get("live"), "archive.zip");
        File.WriteAllText(liveDefaultFile, "live default");
        TemporaryDirectorySession liveConfigured = scope.CreateOwner();
        await liveConfigured.StartAsync(scope.ConfiguredFolder).WaitAsync(Timeout);
        string liveConfiguredFile = Path.Combine(liveConfigured.Get("live"), "archive.zip");
        File.WriteAllText(liveConfiguredFile, "live configured");
        string staleDefault = scope.CreateMarkedSession(KnownMarker);
        string staleConfigured = scope.CreateMarkedSession(KnownMarker, scope.ManagedRoot);
        TemporaryDirectorySession cleaner = scope.CreateOwner();

        await cleaner.StartAsync(scope.ConfiguredFolder, cleanUpStaleSessions: autoClean).WaitAsync(Timeout);

        Assert.AreEqual(!autoClean, Directory.Exists(staleDefault));
        Assert.AreEqual(!autoClean, Directory.Exists(staleConfigured));
        Assert.AreEqual("live default", File.ReadAllText(liveDefaultFile));
        Assert.AreEqual("live configured", File.ReadAllText(liveConfiguredFile));
        string cleanerSession = Directory.EnumerateDirectories(scope.ManagedRoot, "session-*").Single(path => cleaner.IsManagedPath(path));
        AssertLeaseHeld(cleanerSession);
    }

    /// <summary>入口より前の終了は確定を既定ルート・フォールバックなしで完了させ、その後に入口が呼ばれても指定を適用せず例外も投げない。確定結果の照会は期限内に完了する。</summary>
    [TestMethod]
    public async Task RemoveAllBeforeStartupCompletesResolutionAsDefault()
    {
        await using var scope = new SessionScope();
        TemporaryDirectorySession owner = scope.CreateOwner();

        await owner.RemoveAllAsync().WaitAsync(Timeout);
        Task late = owner.StartAsync(scope.ConfiguredFolder);
        await late.WaitAsync(Timeout);
        TemporaryDirectoryResolution resolution = await owner.Resolution.WaitAsync(Timeout);

        Assert.IsFalse(resolution.IsFallback);
        Assert.AreEqual(scope.Root, resolution.EffectiveRoot);
        Assert.IsFalse(Directory.Exists(scope.ConfiguredFolder));
        Assert.AreEqual(0, scope.SessionCount(scope.Root));
    }

    /// <summary>入口が指定を受け取った直後に終了が来ても、確定結果は期限内に完了し、終了後に両ルートへセッションを残さない。</summary>
    /// <remarks>バックグラウンド処理の開始前に終了が先着した場合は既定ルート・フォールバックなし、開始後は指定側で確定する。どちらでも終端の後にセッションが残らないことを確認する。</remarks>
    [TestMethod]
    public async Task RemoveAllRightAfterStartupLeavesNoSession()
    {
        await using var scope = new SessionScope();
        TemporaryDirectorySession owner = scope.CreateOwner();

        Task startup = owner.StartAsync(scope.ConfiguredFolder);
        Task terminal = owner.RemoveAllAsync();
        TemporaryDirectoryResolution resolution = await owner.Resolution.WaitAsync(Timeout);
        await startup.WaitAsync(Timeout);
        await terminal.WaitAsync(Timeout);

        Assert.IsFalse(resolution.IsFallback);
        Assert.AreEqual(0, scope.SessionCount(scope.Root));
        Assert.AreEqual(0, scope.SessionCount(scope.ManagedRoot));
    }

    /// <summary>実効ルートの回収中に終了が来ても、回収の終端まで現在のセッションと排他保持を残し、解放後に指定側のセッションを削除する。確定結果は回収中でも完了済みである。</summary>
    [TestMethod]
    public async Task RemoveAllDuringConfiguredRootCleanupWaitsForCleanup()
    {
        await using var scope = new SessionScope();
        scope.CreateMarkedSession(KnownMarker, scope.ManagedRoot);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        TemporaryDirectorySession owner = scope.CreateOwner();
        Task cleanup = owner.StartAsync(scope.ConfiguredFolder, _ =>
        {
            entered.TrySetResult();
            if (!release.Wait(Timeout)) { throw new TimeoutException("回収終端の解放通知がありません。"); }
        });
        Task? terminal = null;
        try
        {
            await entered.Task.WaitAsync(Timeout);
            TemporaryDirectoryResolution resolution = await owner.Resolution.WaitAsync(Timeout);
            Assert.AreEqual(scope.ManagedRoot, resolution.EffectiveRoot);
            string session = Directory.EnumerateDirectories(scope.ManagedRoot, "session-*").Single(path => owner.IsManagedPath(path));
            terminal = owner.RemoveAllAsync();
            Assert.IsFalse(terminal.IsCompleted);
            Assert.ThrowsExactly<ObjectDisposedException>(() => owner.Get("after-stop"));
            AssertLeaseHeld(session);
        }
        finally
        {
            release.Set();
            await cleanup.WaitAsync(Timeout);
            if (terminal != null) { await terminal.WaitAsync(Timeout); }
        }
        Assert.AreEqual(0, scope.SessionCount(scope.ManagedRoot));
    }

    /// <summary>作業フォルダへ一つのファイルを置き、そのパスを返す。</summary>
    private static string CreateWork(string folder)
    {
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "work.bin");
        File.WriteAllText(file, "work");
        return file;
    }

    private static void AssertLeaseHeld(string session)
    {
        Assert.ThrowsExactly<IOException>(() =>
        {
            using var marker = new FileStream(Path.Combine(session, MarkerName), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        });
    }

    private sealed class SessionScope : IAsyncDisposable
    {
        private readonly List<TemporaryDirectorySession> owners = [];
        private readonly TestWorkspace workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        internal string Root => workspace.RootDirectory;
        /// <summary>利用者が指定するフォルダー。既定ルート（<see cref="Root"/>）の直下に置き、存在しない状態から始める。</summary>
        internal string ConfiguredFolder => Path.Combine(workspace.RootDirectory, "configured");
        /// <summary>指定フォルダーを使うときの管理ルート。</summary>
        internal string ManagedRoot => Path.Combine(ConfiguredFolder, "BeMusicSeeker");

        internal int SessionCount(string root)
            => Directory.Exists(root) ? Directory.EnumerateDirectories(root, "session-*").Count() : 0;

        internal TemporaryDirectorySession CreateOwner()
        {
            var owner = new TemporaryDirectorySession(Root);
            owners.Add(owner);
            return owner;
        }

        internal string CreateMarkedSession(string content, string? root = null)
        {
            string path = Path.Combine(root ?? Root, "session-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, MarkerName), content);
            File.WriteAllText(Path.Combine(path, "archive.zip"), "stale archive");
            return path;
        }

        public async ValueTask DisposeAsync()
        {
            var failures = new List<Exception>();
            foreach (TemporaryDirectorySession owner in owners)
            {
                try { await owner.RemoveAllAsync((path, error) => failures.Add(new IOException("所有セッションの回収失敗: " + path, error))).WaitAsync(Timeout); }
                catch (Exception ex) { failures.Add(ex); }
            }
            try { workspace.Dispose(); }
            catch (Exception ex) { failures.Add(ex); }
            if (failures.Count != 0) { throw new AggregateException(failures); }
        }
    }
}
