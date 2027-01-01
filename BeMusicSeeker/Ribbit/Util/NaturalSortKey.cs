using System;
using System.Collections.Generic;
using System.Globalization;

namespace Ribbit.Util;

/// <summary>
/// 文字列を「文字、数値、文字、…、文字」へ一度だけ分割した、変更不能な自然順の比較キーです。
/// 数値は符号と小数部を含み、隣に文字がなければ空の文字を置きます。
/// </summary>
internal sealed class NaturalSortKey
{
    private readonly bool isBlank;

    // texts は常に numbers より一つ多く、texts[i] の直後が numbers[i] です。
    private readonly string[] texts;

    private readonly double[] numbers;

    private NaturalSortKey(bool isBlank, string[] texts, double[] numbers)
    {
        this.isBlank = isBlank;
        this.texts = texts;
        this.numbers = numbers;
    }

    /// <summary>文字列から比較キーを作ります。数値は文化圏によらず <c>.</c> を小数点として読みます。</summary>
    internal static NaturalSortKey Create(string value)
    {
        value ??= string.Empty;
        List<string> texts = null;
        List<double> numbers = null;
        int textStart = 0;
        for (int index = 0; index < value.Length;)
        {
            if (!char.IsAsciiDigit(value[index])) { index++; continue; }
            int start = index > textStart && (value[index - 1] is '+' or '-') ? index - 1 : index;
            int end = SkipDigits(value, index);
            if (end < value.Length && value[end] == '.') { end = SkipDigits(value, end + 1); }
            (texts ??= []).Add(value[textStart..start]);
            (numbers ??= []).Add(double.Parse(value.AsSpan(start, end - start), NumberStyles.Float, CultureInfo.InvariantCulture));
            textStart = index = end;
        }
        return numbers == null
            ? new NaturalSortKey(string.IsNullOrWhiteSpace(value), [value], [])
            : new NaturalSortKey(isBlank: false, [.. texts, value[textStart..]], [.. numbers]);
    }

    /// <summary>
    /// 左の部分から順に比べ、同じ扱いの部分は読み飛ばして続きで決めます。ここで打ち切ると推移が崩れ、整列した並びの二分探索が失敗します。
    /// 続きのある側を前に置き、空・空白だけの値は互いに同じ扱いで指定側へ置きます。
    /// </summary>
    internal static int Compare(NaturalSortKey left, NaturalSortKey right, bool isWhiteSpacePrior)
    {
        if (left.isBlank || right.isBlank)
        {
            return left.isBlank == right.isBlank ? 0 : left.isBlank == isWhiteSpacePrior ? -1 : 1;
        }
        for (int index = 0; ; index++)
        {
            string leftText = left.texts[index], rightText = right.texts[index];
            int compared = string.Equals(leftText, rightText, StringComparison.Ordinal)
                ? 0 : string.Compare(leftText, rightText, StringComparison.CurrentCulture);
            if (compared != 0) { return compared; }
            if (index == left.numbers.Length || index == right.numbers.Length)
            {
                return right.numbers.Length.CompareTo(left.numbers.Length);
            }
            compared = left.numbers[index].CompareTo(right.numbers[index]);
            if (compared != 0) { return compared; }
        }
    }

    private static int SkipDigits(string value, int index)
    {
        while (index < value.Length && char.IsAsciiDigit(value[index])) { index++; }
        return index;
    }
}
