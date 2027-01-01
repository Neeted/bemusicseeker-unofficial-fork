using System;
using System.Collections.Generic;

namespace Ribbit.Util;

/// <summary>
/// 数値を値で比べる自然順の比較器です。<see cref="NaturalSortKey"/> を、この比較器の寿命の間だけ文字列ごとに再利用します。
/// </summary>
/// <param name="isWhiteSpacePrior">空・空白だけの文字列を前に置くならtrue、後に置くならfalseです。</param>
internal sealed class NaturalComparer(bool isWhiteSpacePrior = false) : Comparer<string>
{
    private readonly Dictionary<string, NaturalSortKey> keys = new(StringComparer.Ordinal);

    /// <summary>二つの文字列を自然順で比べます。反対称・推移を満たし、0は自然順で区別しない表記を表します。</summary>
    /// <param name="x">左辺文字列。</param>
    /// <param name="y">右辺文字列。</param>
    /// <returns>左辺が前なら負、後なら正、同じ扱いなら0。</returns>
    public override int Compare(string x, string y)
        => string.Equals(x, y, StringComparison.Ordinal) ? 0 : NaturalSortKey.Compare(GetKey(x), GetKey(y), isWhiteSpacePrior);

    private NaturalSortKey GetKey(string value)
    {
        value ??= string.Empty;
        if (!keys.TryGetValue(value, out NaturalSortKey key))
        {
            key = NaturalSortKey.Create(value);
            keys.Add(value, key);
        }
        return key;
    }
}
