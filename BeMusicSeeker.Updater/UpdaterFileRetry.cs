using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace BeMusicSeeker.Updater;

/// <summary>再試行を許すWin32エラーの組を、操作の種類ごとに選びます。</summary>
internal enum UpdaterRetryScope
{
    /// <summary>共有違反（32）・ロック違反（33）・アクセス拒否（5）だけを対象にする、移動・削除・書込みオープンなどの操作です。</summary>
    Common,

    /// <summary><see cref="Common"/>に加え、ディレクトリが空でない（145）を対象にするディレクトリ削除です。</summary>
    DirectoryDelete,

    /// <summary><see cref="Common"/>に加え、置換先を削除できない（1175）・置換元を移動できない（1176）を対象にするファイル置換です。</summary>
    FileReplace
}

/// <summary>
/// 更新ツールのファイル操作で、ウイルス対策や索引作成が短時間ファイルを保持して起きる一時的な競合を、
/// 待機して同じ操作をやり直すことで吸収します。
/// </summary>
/// <remarks>
/// 期限と待機は固定値です。待機は短い保持を素早く拾いつつ、長い保持でも細かく調べすぎないよう50ミリ秒から倍にし、
/// 500ミリ秒で頭打ちにします。一回の操作は、最初の失敗から10秒で諦めます。
/// 事前確認は管理ファイルの数に比例して長くなり得るため、全体で一つの30秒を共有します。
/// 期限を過ぎたら最後の例外を包まずそのまま送出し、再試行がない場合と同じ失敗・巻き戻しへ進めます。
/// </remarks>
internal static class UpdaterFileRetry
{
    /// <summary>一回の操作が、最初の失敗から再試行を続ける時間（ミリ秒）です。</summary>
    internal const int OperationBudgetMilliseconds = 10000;

    /// <summary>事前確認の全体が、最初の失敗から再試行を続ける時間（ミリ秒）です。</summary>
    internal const int PreflightBudgetMilliseconds = 30000;

    /// <summary>最初の待機時間（ミリ秒）です。</summary>
    internal const int InitialDelayMilliseconds = 50;

    /// <summary>待機時間の上限（ミリ秒）です。</summary>
    internal const int MaximumDelayMilliseconds = 500;

    private const int SharingViolation = 32;
    private const int LockViolation = 33;
    private const int AccessDenied = 5;
    private const int DirectoryNotEmpty = 145;
    private const int UnableToRemoveReplaced = 1175;
    private const int UnableToMoveReplacement = 1176;

    private static readonly AsyncLocal<RetryClock> ClockOverride = new();

    /// <summary>事前確認のように複数の操作が共有する期限です。最初の失敗の時刻から数えます。</summary>
    internal sealed class SharedDeadline(int budgetMilliseconds)
    {
        private long? firstFailureMilliseconds;

        internal long Remaining(long now)
        {
            firstFailureMilliseconds ??= now;
            return firstFailureMilliseconds.Value + budgetMilliseconds - now;
        }
    }

    /// <summary>
    /// 現在の呼出しの流れ（AsyncLocal）だけで、時刻と待機の取得元を差し替えます。破棄すると元へ戻り、
    /// 並行して動く他のケースへは影響しません。期限と待機の値そのものは差し替えません。
    /// 別アセンブリのテストが型を共有せず反射で呼べるよう、引数は標準のデリゲートにしています。
    /// </summary>
    /// <param name="nowMilliseconds">単調増加する現在時刻（ミリ秒）です。</param>
    /// <param name="sleep">指定時間（ミリ秒）の待機です。</param>
    internal static IDisposable UseClock(Func<long> nowMilliseconds, Action<int> sleep)
    {
        RetryClock previous = ClockOverride.Value;
        ClockOverride.Value = new RetryClock(
            nowMilliseconds ?? throw new ArgumentNullException(nameof(nowMilliseconds)),
            sleep ?? throw new ArgumentNullException(nameof(sleep)));
        return new ClockScope(previous);
    }

    /// <summary>操作を実行し、対象のWin32エラーで失敗した間だけ期限まで待って同じ操作をやり直します。</summary>
    /// <param name="scope">再試行するエラーの組です。</param>
    /// <param name="operation">やり直せる操作です。試行ごとに状態を確認し直します。</param>
    /// <param name="sharedDeadline">共有する期限です。省略すると、この操作だけで最初の失敗から10秒を数えます。</param>
    internal static T Run<T>(UpdaterRetryScope scope, Func<T> operation, SharedDeadline sharedDeadline = null)
    {
        RetryClock clock = ClockOverride.Value ?? RetryClock.System;
        SharedDeadline deadline = sharedDeadline ?? new SharedDeadline(OperationBudgetMilliseconds);
        int delay = InitialDelayMilliseconds;
        while (true)
        {
            try
            {
                return operation();
            }
            catch (Exception exception) when (IsRetryable(exception, scope))
            {
                long remaining = deadline.Remaining(clock.Now());
                if (remaining <= 0)
                {
                    throw;
                }

                clock.Sleep((int)Math.Min(delay, remaining));
                delay = Math.Min(delay * 2, MaximumDelayMilliseconds);
            }
        }
    }

    /// <summary>戻り値のない操作を<see cref="Run{T}"/>で実行します。</summary>
    internal static void Run(UpdaterRetryScope scope, Action operation, SharedDeadline sharedDeadline = null)
    {
        Run(scope, () =>
        {
            operation();
            return 0;
        }, sharedDeadline);
    }

    /// <summary>例外のWin32エラーが、操作の種類で再試行を許すものかを判定します。</summary>
    internal static bool IsRetryable(Exception exception, UpdaterRetryScope scope)
    {
        if (exception is not (IOException or UnauthorizedAccessException))
        {
            return false;
        }

        // Win32由来のHRESULT（0x8007xxxx）だけを読みます。それ以外は対象外です。
        int hResult = exception.HResult;
        if ((hResult & unchecked((int)0xFFFF0000)) != unchecked((int)0x80070000))
        {
            return false;
        }

        int code = hResult & 0xFFFF;
        return code switch
        {
            SharingViolation or LockViolation or AccessDenied => true,
            DirectoryNotEmpty => scope == UpdaterRetryScope.DirectoryDelete,
            UnableToRemoveReplaced or UnableToMoveReplacement => scope == UpdaterRetryScope.FileReplace,
            _ => false
        };
    }

    private sealed record RetryClock(Func<long> Now, Action<int> Sleep)
    {
        internal static readonly RetryClock System = new(
            () => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency,
            Thread.Sleep);
    }

    private sealed class ClockScope(RetryClock previous) : IDisposable
    {
        public void Dispose() => ClockOverride.Value = previous;
    }
}
