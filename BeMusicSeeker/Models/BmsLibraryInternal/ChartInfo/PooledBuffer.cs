using System;
using System.Buffers;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>解析の間だけ使う連続領域を配列プールから借り、必要に応じて伸ばします。</summary>
/// <remarks>
/// 数千ノートの譜面では一時領域が大型オブジェクトになり、譜面ごとに確保すると全世代のGCを頻発させるため、解析どうしで再利用します。
/// 使い終わったら必ず <see cref="Dispose"/> し、その後は <see cref="WrittenSpan"/> を使いません。追加で領域が伸びると、先に取得した領域や要素の参照も無効になります。
/// </remarks>
internal sealed class PooledBuffer<T>(int capacity) : IDisposable
    where T : unmanaged
{
    private T[] items = ArrayPool<T>.Shared.Rent(capacity);

    /// <summary>書込み済みの要素数です。減らすと、その位置まで書込みを戻します。</summary>
    public int Count { get; set; }

    public Span<T> WrittenSpan => items.AsSpan(0, Count);

    public ref T this[int index] => ref items[index];

    public void Add(T item)
    {
        if (Count == items.Length)
        {
            Grow(1);
        }
        items[Count++] = item;
    }

    /// <summary>続けて書き込める、少なくとも <paramref name="length"/> 要素の領域を返します。書いた分だけ <see cref="Count"/> を進めます。</summary>
    public Span<T> GetSpan(int length)
    {
        if (items.Length - Count < length)
        {
            Grow(length);
        }
        return items.AsSpan(Count);
    }

    public void Dispose()
    {
        T[] returned = items;
        items = [];
        Count = 0;
        if (returned.Length > 0)
        {
            ArrayPool<T>.Shared.Return(returned);
        }
    }

    private void Grow(int addition)
    {
        T[] grown = ArrayPool<T>.Shared.Rent(Math.Max(checked(Count + addition), checked(items.Length * 2)));
        WrittenSpan.CopyTo(grown);
        ArrayPool<T>.Shared.Return(items);
        items = grown;
    }
}
