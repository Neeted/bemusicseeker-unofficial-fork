using System.Collections.Concurrent;

namespace BeMusicSeeker.TestSupport.Components;

/// <summary>
/// テストが受け取った起動時バックグラウンド処理の予約を実行Taskとして所有し、実行順に依存せず終端を判定します。
/// 終了要求の前は正常完了だけを受理し、内部故障と終了要求なしの取消しを本体の失敗として検出します。
/// 終了要求の後は、未開始で正常終了した処理と、開始済みで終了要求のトークンにより取消し終端した処理を受理し、
/// それ以外の例外・別のトークンの取消しを失敗として返します。
/// 合流済みのTaskは待機列から外すため、二重に計上しません。
/// </summary>
internal sealed class ReservedBackgroundTaskJoin
{
    private readonly ConcurrentQueue<Task> reserved = new();

    /// <summary>予約された処理を実行Taskとして記録します。<c>StartupBackgroundTaskScheduler</c> から呼び、常に受付成功を返します。</summary>
    internal bool Reserve(Func<Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        reserved.Enqueue(Task.Run(work));
        return true;
    }

    /// <summary>
    /// 終了要求の前に、予約済みの全処理の正常完了を待ちます。待機中に増えた予約も、未合流がなくなるまで待ちます。
    /// 故障・取消し（<see cref="OperationCanceledException"/> を含む）はそのまま送出し、呼出し側の本体の失敗にします。
    /// </summary>
    /// <param name="awaitTask">元のTaskを待つ処理。呼出し側の待ち方（操作token付きの待機など）に合わせます。</param>
    internal async Task JoinBeforeShutdownAsync(Func<Task, Task> awaitTask)
    {
        ArgumentNullException.ThrowIfNull(awaitTask);
        while (reserved.TryDequeue(out Task? task)) { await awaitTask(task).ConfigureAwait(false); }
    }

    /// <summary>
    /// 終了要求の後に、残りの予約済み処理を合流します。正常完了と、元のTaskを待って得た終了要求のトークンによる
    /// <see cref="OperationCanceledException"/> を受理し、それ以外の終端は例外として <paramref name="clean"/> へ返します。
    /// </summary>
    /// <param name="shutdownToken">製品側の終了要求のトークン。</param>
    /// <param name="clean">期限付きで待ち、失敗を集める後片付けの窓口。</param>
    internal async Task JoinAfterShutdownAsync(CancellationToken shutdownToken, Func<Func<Task>, Task> clean)
    {
        ArgumentNullException.ThrowIfNull(clean);
        while (reserved.TryDequeue(out Task? task)) { await clean(() => AcceptShutdownTerminationAsync(task, shutdownToken)).ConfigureAwait(false); }
    }

    /// <summary>終了要求後の終端の受理規則です。Taskが取消し・故障のどちらで終端しても、例外が終了要求のトークンによる取消しなら受理します。</summary>
    internal static async Task AcceptShutdownTerminationAsync(Task task, CancellationToken shutdownToken)
    {
        try { await task.ConfigureAwait(false); }
        catch (OperationCanceledException canceled) when (canceled.CancellationToken == shutdownToken && shutdownToken.IsCancellationRequested) { }
    }
}
