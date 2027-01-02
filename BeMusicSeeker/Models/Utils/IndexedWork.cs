using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace BeMusicSeeker.Models.Utils;

/// <summary>番号ごとの独立した計算と番号の整列を件数に応じて並列に行い（整数だけの整列は呼出元のスレッドで行います）、互いに独立した少数の処理を同時に実行します。どれも結果は逐次と同じです。</summary>
internal static class IndexedWork
{
    /// <summary>並列に分ける最小の件数です。これより少ない件数では短縮が小さいため、呼出元のスレッドで順に処理します。</summary>
    internal const int ParallelThreshold = 4096;

    /// <summary>並列に整列する最小の件数です。実測では8,000件で逐次と同程度、32,000件で約2倍速くなります。</summary>
    internal const int ParallelSortThreshold = 16384;

    /// <summary>0 から <paramref name="count"/> 未満の各番号に一度ずつ <paramref name="body"/> を適用し、全件の完了まで戻りません。</summary>
    /// <param name="count">項目数。</param>
    /// <param name="body">ほかの番号の結果に依存しない計算。件数が多いと複数のスレッドから同時に呼ばれ、呼出元が保持するロックを取得してはなりません。</param>
    /// <param name="cancellationToken">項目の境界で確認する取消。</param>
    /// <exception cref="OperationCanceledException">取消が要求された。</exception>
    /// <remarks>計算が失敗したときは、並列でも集約例外で包まず、最初の一件の例外をそのまま送出します。</remarks>
    internal static void For(int count, Action<int> body, CancellationToken cancellationToken)
    {
        if (count < ParallelThreshold)
        {
            for (int index = 0; index < count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                body(index);
            }
            return;
        }
        ThrowOriginal(() => Parallel.For(0, count,
            new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Environment.ProcessorCount }, body));
    }

    /// <summary>互いに独立した処理を同時に実行し、全ての完了まで戻りません。失敗の扱いは <see cref="For"/> と同じです。</summary>
    internal static void Run(params Action[] actions) => ThrowOriginal(() => Parallel.Invoke(actions));

    /// <summary>
    /// 捕捉済みのキーで、0 からの番号を主キー、副キー、番号の順に整列します。方向は主キーだけに適用します。
    /// 並列の整列は安定でないため、番号までを比較して逐次と同じ順序に確定します。
    /// </summary>
    /// <param name="seconds">番号ごとの副キー。主キーが同じなら番号だけで決まる場合は null。</param>
    /// <param name="allowParallel">呼出し側が既に並列なら偽にし、並列を重ねません。</param>
    internal static int[] SortIndexes<TKey, TSecond>(TKey[] keys, IComparer<TKey> comparer, TSecond[] seconds, IComparer<TSecond> secondComparer,
        ListSortDirection direction, bool allowParallel = true)
    {
        bool descending = direction == ListSortDirection.Descending;
        if (allowParallel && keys.Length >= ParallelSortThreshold && Environment.ProcessorCount > 1)
        {
            ParallelQuery<int> source = ParallelEnumerable.Range(0, keys.Length);
            OrderedParallelQuery<int> ordered = descending
                ? source.OrderByDescending(index => keys[index], comparer)
                : source.OrderBy(index => keys[index], comparer);
            if (seconds != null) { ordered = ordered.ThenBy(index => seconds[index], secondComparer); }
            return [.. ordered.ThenBy(index => index)];
        }
        IEnumerable<int> sequential = Enumerable.Range(0, keys.Length);
        IOrderedEnumerable<int> stable = descending
            ? sequential.OrderByDescending(index => keys[index], comparer)
            : sequential.OrderBy(index => keys[index], comparer);
        if (seconds != null) { stable = stable.ThenBy(index => seconds[index], secondComparer); }
        return [.. stable];
    }

    /// <summary>
    /// 整数のキーと重複しない整数の副キーで、0 からの番号を整列します。方向は主キーだけに適用します。
    /// 比較が整数だけで済み、並列に分けなくても約22万件を30ms未満で整列できるため、呼出元のスレッドで処理します。
    /// </summary>
    internal static int[] SortIndexes(long[] keys, int[] uniqueSeconds, ListSortDirection direction)
    {
        bool descending = direction == ListSortDirection.Descending;
        var items = new NumberItem[keys.Length];
        // ビット反転は、全ての整数の大小を桁あふれなしに逆にする。
        for (int index = 0; index < items.Length; index++) { items[index] = new(descending ? ~keys[index] : keys[index], uniqueSeconds[index], index); }
        Array.Sort(items);
        return Array.ConvertAll(items, item => item.Index);
    }

    private readonly record struct NumberItem(long Key, int Second, int Index) : IComparable<NumberItem>
    {
        public int CompareTo(NumberItem other)
        {
            int compared = Key.CompareTo(other.Key);
            return compared != 0 ? compared : Second.CompareTo(other.Second);
        }
    }

    private static void ThrowOriginal(Action work)
    {
        try
        {
            work();
        }
        catch (AggregateException ex)
        {
            ExceptionDispatchInfo.Throw(ex.InnerExceptions[0]);
        }
    }
}
