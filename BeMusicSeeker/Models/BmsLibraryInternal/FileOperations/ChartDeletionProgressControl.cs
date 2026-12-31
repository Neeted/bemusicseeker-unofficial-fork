using System;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>
/// 一回の譜面削除で、物理処理と受付を持つ管理主体を結ぶ窓口です。取消の照会、対象ごとの進捗、反映の開始だけを渡し、
/// 表示や確定結果は扱いません。渡さない操作は、進捗を出さず最後まで処理します。
/// </summary>
/// <param name="isCancellationRequested">次の対象へ進む前に読む取消の要求です。</param>
/// <param name="report">処理済み譜面数、総数、これから処理する対象のパスを受け取ります。待たずに戻る必要があります。</param>
/// <param name="enterApplying">物理処理が終わり、DB・索引への反映を始める直前に一回呼びます。以後の取消は受け付けません。</param>
internal sealed class ChartDeletionProgressControl(
    Func<bool> isCancellationRequested,
    Action<int, int, string> report,
    Action enterApplying)
{
    /// <summary>取消が要求されたかどうかを取得します。</summary>
    internal bool IsCancellationRequested => isCancellationRequested();

    /// <summary>対象の処理を始める前と、最後の対象を終えた後に、現在の件数を伝えます。</summary>
    internal void Report(int processed, int total, string currentPath) => report(processed, total, currentPath);

    /// <summary>取消できない反映段階へ移ったことを伝えます。</summary>
    internal void EnterApplying() => enterApplying();
}
