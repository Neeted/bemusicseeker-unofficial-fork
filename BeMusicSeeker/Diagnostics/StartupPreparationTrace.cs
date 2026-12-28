#nullable enable

using System;
using System.Diagnostics;

namespace BeMusicSeeker.Diagnostics;

/// <summary>
/// 起動前半の処理区間を、開始と終端の組として性能ログへ記録します。
/// 開始を先に残すため、途中で停止した場合も最後に入った区間を判別できます。
/// </summary>
/// <remarks>出力先の失敗は処理結果に影響させません。出力先がなければ区間も文字列も作りません。</remarks>
/// <param name="write">性能ログへの出力先。無効ならnull。</param>
/// <param name="identity">同じ起動の試行を識別する <c>key=value</c>。</param>
internal sealed class StartupPreparationTrace(Action<string>? write, string identity)
{
    /// <summary>何も記録しない共有の実体です。</summary>
    internal static StartupPreparationTrace Disabled { get; } = new(null, string.Empty);

    private readonly long origin = Stopwatch.GetTimestamp();

    /// <summary>記録が有効かを取得します。</summary>
    internal bool IsEnabled => write != null;

    /// <summary>区間の開始を記録します。無効ならnullを返します。</summary>
    /// <param name="phase">区間の固定名。</param>
    /// <param name="details">個人情報と絶対パスを含まない <c>key=value</c>。</param>
    internal Span? Begin(string phase, string? details = null)
    {
        if (!IsEnabled) { return null; }
        WriteStart(phase, details);
        return new Span(this, phase, details);
    }

    /// <summary>区間の開始だけを記録します。</summary>
    internal void WriteStart(string phase, string? details = null) => Write(phase, "start", null, details);

    /// <summary>計測済みの区間の終端を記録します。</summary>
    internal void WriteEnd(string phase, string outcome, long elapsedMilliseconds, string? details = null) =>
        Write(phase, "end", "outcome=" + outcome + " elapsedMs=" + elapsedMilliseconds, details);

    /// <summary>実行しなかった処理を、所要時間を付けずに理由だけで記録します。</summary>
    internal void WriteSkipped(string phase, string reason)
    {
        if (!IsEnabled) { return; }
        Write(phase, "skipped", "reason=" + reason, null);
    }

    private void Write(string phase, string state, string? result, string? details)
    {
        if (write == null) { return; }
        try
        {
            string message = "startup_preparation phase=" + phase + " state=" + state + " " + identity
                + " offsetMs=" + (long)Stopwatch.GetElapsedTime(origin).TotalMilliseconds;
            if (result != null) { message += " " + result; }
            if (!string.IsNullOrEmpty(details)) { message += " " + details; }
            write(message);
        }
        catch
        {
            // 任意の性能記録で起動処理の結果を変更しません。
        }
    }

    /// <summary>一つの区間です。結果を確定せずに破棄した場合は中断として記録します。</summary>
    internal sealed class Span(StartupPreparationTrace owner, string phase, string? details) : IDisposable
    {
        private readonly long started = Stopwatch.GetTimestamp();
        private bool ended;

        /// <summary>区間を終端します。二回目以降の呼出しは無視します。</summary>
        /// <param name="outcome">区間の結果を表す固定名。</param>
        /// <param name="result">終端時に加える <c>key=value</c>。</param>
        internal void Complete(string outcome = "completed", string? result = null)
        {
            if (ended) { return; }
            ended = true;
            owner.WriteEnd(phase, outcome, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                string.IsNullOrEmpty(result) ? details : string.IsNullOrEmpty(details) ? result : details + " " + result);
        }

        /// <summary>例外や早期終了で未確定の区間を中断として終端します。</summary>
        public void Dispose() => Complete("aborted");
    }
}
