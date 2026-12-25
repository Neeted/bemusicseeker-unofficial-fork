using System;
using System.Buffers;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.Models;

/// <summary>
/// 正規化済みの譜面相対キーから、索引・譜面参照・健康度・配置推定が共有する照合値を計算します。
/// </summary>
/// <remarks>
/// 値は <see cref="MemoryExtensions.ToUpperInvariant(ReadOnlySpan{char}, Span{char})"/> で大文字化したUTF-16LEのバイト列に対する
/// xxHash32（seed 0）です。索引と参照の片方だけを変えると一致しなくなるため、すべての利用元がここで計算します。
/// </remarks>
internal static class ChartResourceKeyHash
{
    private const int StackKeyLength = 512;

    internal static uint GetFileNameHash(string fileName)
    {
        return GetLookupHash(ChartResourcePathNormalizer.NormalizeFileNameForLookup(fileName));
    }

    /// <summary>正規化済みのキーの照合値を返します。空または空白だけのキーは、索引に入れない0です。</summary>
    internal static uint GetLookupHash(string normalizedLookupValue) => GetLookupHash(normalizedLookupValue.AsSpan());

    /// <inheritdoc cref="GetLookupHash(string)"/>
    internal static uint GetLookupHash(ReadOnlySpan<char> normalizedLookupValue) => GetLookupHash([], normalizedLookupValue);

    /// <summary>
    /// 相対ディレクトリの接頭辞と拡張子を除いた末尾名を連結したキーの照合値を、連結文字列を作らずに返します。
    /// </summary>
    /// <param name="upperPrefix">大文字化済みで、末尾の区切りを含む相対ディレクトリ。譜面と同じディレクトリの資源では空です。</param>
    /// <param name="stem">拡張子を除いた末尾名。大文字化は不要です。</param>
    internal static uint GetLookupHash(ReadOnlySpan<char> upperPrefix, ReadOnlySpan<char> stem)
    {
        if (upperPrefix.IsWhiteSpace() && stem.IsWhiteSpace())
        {
            return 0u;
        }

        int length = checked(upperPrefix.Length + stem.Length);
        char[] rented = null;
        Span<char> buffer = length <= StackKeyLength
            ? stackalloc char[StackKeyLength]
            : rented = ArrayPool<char>.Shared.Rent(length);
        try
        {
            Span<char> key = buffer[..length];
            upperPrefix.CopyTo(key);
            if (stem.ToUpperInvariant(key[upperPrefix.Length..]) != stem.Length)
            {
                throw new InvalidOperationException("Resource key upper-casing did not preserve its length.");
            }
            return XxHash32.HashToUInt32(MemoryMarshal.AsBytes(key));
        }
        finally
        {
            if (rented != null)
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }
    }
}
