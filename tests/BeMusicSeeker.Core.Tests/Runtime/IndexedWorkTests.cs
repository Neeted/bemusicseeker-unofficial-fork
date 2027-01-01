using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.Tests;

/// <summary>件数によらない、分けた計算の終わり方を検証します。全番号を一度ずつ処理することは、詳細の構築の全行照合が担います。</summary>
[TestClass]
public sealed class IndexedWorkTests
{
    /// <summary>計算中の失敗は、集約例外で包まずに元の例外として届き、実行中の計算を残さない。</summary>
    [TestMethod]
    [DataRow(8)]
    [DataRow(IndexedWork.ParallelThreshold)]
    public void For_BodyFailure_ThrowsOriginalExceptionAfterAllBodiesEnd(int count)
    {
        var failure = new InvalidOperationException("body");
        int running = 0;

        InvalidOperationException thrown = Assert.ThrowsExactly<InvalidOperationException>(() => IndexedWork.For(count, index =>
        {
            Interlocked.Increment(ref running);
            try { if (index == count / 2) { throw failure; } }
            finally { Interlocked.Decrement(ref running); }
        }, CancellationToken.None));

        Assert.AreSame(failure, thrown);
        Assert.AreEqual(0, Volatile.Read(ref running));
    }

    /// <summary>計算中に取消を要求すると、正常終了や集約例外に替えず、取消として終わる。</summary>
    [TestMethod]
    [DataRow(8)]
    [DataRow(IndexedWork.ParallelThreshold)]
    public void For_CancelledDuringWork_ThrowsOperationCanceled(int count)
    {
        using var cancellation = new CancellationTokenSource();
        int running = 0;

        Assert.Throws<OperationCanceledException>(() => IndexedWork.For(count, index =>
        {
            Interlocked.Increment(ref running);
            try { if (index == 0) { cancellation.Cancel(); } }
            finally { Interlocked.Decrement(ref running); }
        }, cancellation.Token));

        Assert.AreEqual(0, Volatile.Read(ref running));
    }

    /// <summary>同時に実行した独立した処理の一つが失敗すると、ほかの処理の完了後に元の例外が届く。</summary>
    [TestMethod]
    public void Run_ActionFailure_ThrowsOriginalExceptionAfterOthersComplete()
    {
        var failure = new InvalidOperationException("action");
        int completed = 0;

        InvalidOperationException thrown = Assert.ThrowsExactly<InvalidOperationException>(() => IndexedWork.Run(
            () => Interlocked.Increment(ref completed),
            () => throw failure,
            () => Interlocked.Increment(ref completed)));

        Assert.AreSame(failure, thrown);
        Assert.AreEqual(2, completed);
    }
}
