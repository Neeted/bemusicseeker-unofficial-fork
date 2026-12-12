using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class ChartFileOperationSynchronizerTests
{
    /// <summary>
    /// 保証：活動中の新規受付を待たずに拒否し、旧権限の重複解放では後から受理した現行権限を解放しない。
    /// </summary>
    [TestMethod]
    public void TryEnter_IsFailFastNonReentrantAndLeaseIsIdempotent()
    {
        var synchronizer = new ChartFileOperationSynchronizer();

        Assert.IsTrue(synchronizer.TryEnter(out IDisposable first));
        Assert.IsFalse(synchronizer.TryEnter(out _));

        first.Dispose();
        first.Dispose();

        Assert.IsTrue(synchronizer.TryEnter(out IDisposable second));
        try
        {
            // 古い権限の重複解放で現行の受付を解除しません。
            first.Dispose();
            Assert.IsFalse(synchronizer.TryEnter(out _));
        }
        finally
        {
            second.Dispose();
        }

        Assert.IsTrue(synchronizer.TryEnter(out IDisposable finalLease));
        finalLease.Dispose();
    }

    /// <summary>
    /// Taskで取得した権限を解放でき、保持中は拒否して解放後は次のファイル操作を受理する。
    /// </summary>
    [TestMethod]
    public async Task TryEnter_LeaseCanBeDisposedByAnotherThread()
    {
        var synchronizer = new ChartFileOperationSynchronizer();
        IDisposable workerLease = await Task.Run(() =>
        {
            Assert.IsTrue(synchronizer.TryEnter(out IDisposable lease));
            return lease;
        });

        Assert.IsFalse(synchronizer.TryEnter(out _));
        workerLease.Dispose();

        Assert.IsTrue(synchronizer.TryEnter(out IDisposable nextLease));
        nextLease.Dispose();
    }

    /// <summary>
    /// 登録用コピーは通常受付・後着コピーと互いに排他であり、コピー中も共通の活動・終端を公開します。
    /// 閉鎖後は新規コピーを拒否し、コピーに先行された受理済み背景更新は終端を待って通常受付を取得します。
    /// </summary>
    [TestMethod]
    public async Task ScoreViewerCopy_SharesAdmissionAndLetsAcceptedBackgroundWaitThroughClosure()
    {
        var owner = new ChartFileOperationSynchronizer();
        Assert.IsTrue(owner.TryEnter(out IDisposable mutation));
        using (mutation)
        {
            Assert.IsTrue(owner.BlocksOrdinaryPlayback);
            Assert.IsFalse(owner.TryEnterScoreViewerCopy(out _));
        }

        Assert.IsTrue(owner.TryEnterScoreViewerCopy(out IDisposable copy));
        Task<IDisposable>? background = null;
        try
        {
            Assert.IsTrue(owner.IsActive);
            Assert.IsFalse(owner.CanEnter);
            Assert.IsFalse(owner.BlocksOrdinaryPlayback);
            Assert.IsFalse(owner.TryEnter(out _));
            Assert.IsFalse(owner.TryEnterScoreViewerCopy(out _));

            Task copyIdle = owner.WaitForIdleAsync();
            background = owner.EnterAcceptedBackgroundAsync();
            owner.CloseAdmission();
            Assert.IsFalse(copyIdle.IsCompleted);
            Assert.IsFalse(background.IsCompleted);
            Assert.IsFalse(owner.CanEnter);

            copy.Dispose();
            await copyIdle;
            using (await background)
            {
                Assert.IsTrue(owner.IsActive);
                Assert.IsTrue(owner.BlocksOrdinaryPlayback);
                Assert.IsFalse(owner.TryEnter(out _));
                Assert.IsFalse(owner.TryEnterScoreViewerCopy(out _));
            }
            Assert.IsTrue(owner.WaitForIdleAsync().IsCompletedSuccessfully);
            Assert.IsFalse(owner.IsActive);
            Assert.IsFalse(owner.TryEnterScoreViewerCopy(out _), "閉鎖後に先行コピーを解放しても新規コピーを受理しません。");
        }
        finally
        {
            copy.Dispose();
            if (background != null) { (await background).Dispose(); }
        }
    }

    /// <summary>
    /// 保証：null・別所有者・解放済み権限の借用を拒否し、有効な内側借用を解放しても元の受付を保持する。
    /// </summary>
    [TestMethod]
    public void MutationCapability_RejectsNullForeignAndReleasedAuthorityAndBorrowDoesNotReleaseOwner()
    {
        var owner = new ChartFileOperationSynchronizer();
        var foreign = new ChartFileOperationSynchronizer();
        Assert.IsTrue(owner.TryEnter(out IDisposable lease));
        using LibraryFileMutationCapability capability = owner.CreateMutationCapability(lease);
        try
        {
            Assert.ThrowsExactly<ArgumentNullException>(() => owner.Borrow(null));
            Assert.ThrowsExactly<InvalidOperationException>(() => foreign.Borrow(capability));
            using (owner.Borrow(capability)) { Assert.IsTrue(owner.IsActive); }
            Assert.IsTrue(owner.IsActive, "借用した内側scopeは外側受付を解放しません。");
            capability.Validate(owner);
        }
        finally { lease.Dispose(); }
        Assert.ThrowsExactly<InvalidOperationException>(() => owner.Borrow(capability));
        Assert.IsTrue(owner.TryEnter(out IDisposable next));
        try { lease.Dispose(); Assert.IsTrue(owner.IsActive); }
        finally { next.Dispose(); }
    }

    /// <summary>
    /// 保証：idle・活動中の両方で閉鎖後の新規要求を拒否し、受理済み継続だけを順番に通して終端後も受付を再開しない。
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ClosedAdmissionRejectsNewRequestsAndRetainsAcceptedContinuation(bool activeAtClose)
    {
        var owner = new ChartFileOperationSynchronizer();
        IDisposable? initial = null;
        Task<IDisposable>? continuation = null;
        try
        {
            if (activeAtClose) { Assert.IsTrue(owner.TryEnter(out initial)); }
            owner.CloseAdmission();
            owner.CloseAdmission();
            Assert.IsFalse(owner.TryEnter(out _), "Closeはidle/activeのどちらからも新規受付を閉じます。");
            if (initial != null)
            {
                using LibraryFileMutationCapability capability = owner.CreateMutationCapability(initial);
                using (owner.Borrow(capability)) { capability.Validate(owner); }
                Assert.IsTrue(owner.IsActive, "閉鎖は受理済み権限を失効させません。");
            }
            continuation = owner.EnterAcceptedBackgroundAsync();
            if (activeAtClose) { Assert.IsFalse(continuation.IsCompleted); }
            initial?.Dispose();
            using (IDisposable accepted = await continuation)
            {
                Assert.IsTrue(owner.IsActive);
                Assert.IsFalse(owner.WaitForIdleAsync().IsCompleted);
                Assert.IsFalse(owner.TryEnter(out _));
            }
            Assert.IsTrue(owner.WaitForIdleAsync().IsCompletedSuccessfully);
            Assert.IsFalse(owner.TryEnter(out _), "受理済み処理の終端でも受付を再開しません。");
        }
        finally
        {
            initial?.Dispose();
            if (continuation != null) { (await continuation).Dispose(); }
        }
    }

}
