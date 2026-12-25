using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace BeMusicSeeker.Models.Utils;

/// <summary>
/// 一つのディレクトリにある多数のファイル名を、名前ごとのオブジェクトを作らずに保持します。
/// </summary>
/// <remarks>
/// 数百万件の名前を短時間だけ保持する用途では、文字列の割当とGCが処理時間の大きな部分を占めます。
/// 固定長の領域を足していくため、件数が増えても保持済みの名前を複製しません。名前は既定値（NUL）を含められません。
/// </remarks>
/// <typeparam name="T">名前の符号単位。UTF-8なら <see cref="byte"/>、UTF-16なら <see cref="char"/>。</typeparam>
internal sealed class NameBlockList<T>
    where T : unmanaged, IEquatable<T>
{
    private const int BlockBytes = 1024;

    private readonly List<(T[] Data, int Used)> blocks = new(1);

    internal int Count { get; private set; }

    internal void Add(ReadOnlySpan<T> name)
    {
        int required = name.Length + 1;
        if (blocks.Count == 0 || blocks[^1].Data.Length - blocks[^1].Used < required)
        {
            blocks.Add((new T[Math.Max(BlockBytes / Unsafe.SizeOf<T>(), required)], 0));
        }
        ref (T[] Data, int Used) block = ref CollectionsMarshal.AsSpan(blocks)[^1];
        name.CopyTo(block.Data.AsSpan(block.Used));
        block.Used += required;
        Count++;
    }

    public Enumerator GetEnumerator() => new(blocks);

    /// <summary>追加した順に名前を返します。</summary>
    internal ref struct Enumerator(List<(T[] Data, int Used)> blocks)
    {
        private int blockIndex;

        private ReadOnlySpan<T> remaining;

        public ReadOnlySpan<T> Current { get; private set; }

        public bool MoveNext()
        {
            while (remaining.IsEmpty)
            {
                if (blockIndex == blocks.Count)
                {
                    return false;
                }
                (T[] data, int used) = blocks[blockIndex++];
                remaining = data.AsSpan(0, used);
            }
            int length = remaining.IndexOf(default(T));
            Current = remaining[..length];
            remaining = remaining[(length + 1)..];
            return true;
        }
    }
}
