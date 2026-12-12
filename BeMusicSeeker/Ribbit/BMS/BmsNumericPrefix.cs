#nullable enable
using System;
using System.Globalization;
using System.Numerics;
using System.Text;
using Ribbit.Math;

namespace Ribbit.BMS;

/// <summary>BMSの小数定義が値の先頭から読む数値の先頭部分です。最も近い二進64ビットの値を保持し、厳密値は要求されたときだけ作ります。</summary>
/// <remarks>
/// 標準方式は崩れた記述でも作者の意図を復元して再生するため、文字列全体の一致を求めず最長の先頭部分だけを読み、続く文字を無視します。
/// 字句は地域設定に依存しません。値の範囲の検査は定義ごとに異なるため、この型は符号を含む値を返すだけで検査しません。
/// 厳密値は指数が巨大だと巨大な整数になるため、字句の読取りと範囲の検査、診断の通知を終えた後に <see cref="CreateExact"/> で作ります。
/// </remarks>
internal readonly struct BmsNumericPrefix
{
    private readonly string digits;
    private readonly BigInteger exponent;
    private readonly bool negative;
    private readonly bool hexadecimal;

    private BmsNumericPrefix(string digits, BigInteger exponent, bool negative, bool hexadecimal, double nearest, bool isInfinity)
    {
        this.digits = digits;
        this.exponent = exponent;
        this.negative = negative;
        this.hexadecimal = hexadecimal;
        Nearest = nearest;
        IsInfinity = isInfinity;
    }

    // 従来のen-US解析が受理した無限大の記号を、OSの地域設定から独立して保ちます。
    private static readonly string EnglishInfinitySymbol = CultureInfo.GetCultureInfo("en-US").NumberFormat.PositiveInfinitySymbol;

    /// <summary>厳密値に最も近い二進64ビットの値です。範囲外は符号付きの無限大、`Infinity` も符号付きの無限大です。</summary>
    public double Nearest { get; }

    /// <summary>明示的な `Infinity` を読んだ場合だけtrueです。</summary>
    public bool IsInfinity { get; }

    /// <summary>診断用に、小数点を除いた係数の桁数を返します。`Infinity` では0です。</summary>
    public int CoefficientDigits => digits?.Length ?? 0;

    /// <summary>診断用に、小数点を除いた係数に対する十進指数を返します。十進数以外ではnullです。</summary>
    public string? DecimalExponent => digits == null || hexadecimal ? null : exponent.ToString(CultureInfo.InvariantCulture);

    /// <summary>符号を含む厳密な有限値を作ります。<see cref="IsInfinity"/> のときは呼べません。</summary>
    public Fraction CreateExact()
    {
        BigInteger coefficient = hexadecimal
            ? BigInteger.Parse("0" + digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)
            : BigInteger.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);
        if (coefficient.IsZero)
        {
            return Fraction.Zero;
        }
        if (negative)
        {
            coefficient = -coefficient;
        }

        if (hexadecimal)
        {
            int shift = (int)exponent;
            return shift < 0 ? new Fraction(coefficient, BigInteger.One << -shift) : new Fraction(coefficient << shift, BigInteger.One);
        }
        BigInteger scale = PowerOfTen(BigInteger.Abs(exponent));
        return exponent.Sign < 0 ? new Fraction(coefficient, scale) : new Fraction(coefficient * scale, BigInteger.One);
    }

    /// <summary>値の前後の空白を除き、先頭から最長の数値を読みます。数値がなければfalseです。</summary>
    /// <remarks>
    /// 十進数、16進数と二進指数、`Infinity` を受理し、`NaN` は数値にしません。16進数字のない `0x` は十進の `0` です。
    /// 二進指数が `int` に収まらない16進数は厳密値を作れないため、数値として読みません。
    /// </remarks>
    public static bool TryRead(string text, out BmsNumericPrefix result)
    {
        result = default;
        string s = text.Trim();
        int i = 0;
        bool negative = false;
        if (i < s.Length && s[i] is '+' or '-')
        {
            negative = s[i] == '-';
            i++;
        }

        if (StartsWithInfinity(s, i))
        {
            result = new BmsNumericPrefix(string.Empty, BigInteger.Zero, negative, false,
                negative ? double.NegativeInfinity : double.PositiveInfinity, true);
            return true;
        }

        if (TryReadHexadecimal(s, i, negative, out result, out bool exponentOutOfRange))
        {
            return true;
        }

        // 16進数字を伴う `0x` の二進指数が範囲外のときは、先頭の `0` へ戻さず定義を無視します。
        return !exponentOutOfRange && TryReadDecimal(s, i, negative, out result);
    }

    /// <summary>`Infinity`、または従来のen-US解析が受理した無限大の記号で始まるかを返します。大文字と小文字は区別しません。</summary>
    private static bool StartsWithInfinity(string s, int start) =>
        string.Compare(s, start, "Infinity", 0, 8, StringComparison.OrdinalIgnoreCase) == 0 && s.Length - start >= 8
        || s.AsSpan(start).StartsWith(EnglishInfinitySymbol, StringComparison.OrdinalIgnoreCase);

    private static bool TryReadHexadecimal(string s, int start, bool negative, out BmsNumericPrefix result, out bool exponentOutOfRange)
    {
        result = default;
        exponentOutOfRange = false;
        if (start + 1 >= s.Length || s[start] != '0' || (s[start + 1] | 0x20) != 'x')
        {
            return false;
        }

        int i = start + 2;
        int integerStart = i;
        while (i < s.Length && char.IsAsciiHexDigit(s[i]))
        {
            i++;
        }
        string integer = s[integerStart..i];
        string fraction = string.Empty;
        if (i < s.Length && s[i] == '.')
        {
            int fractionStart = ++i;
            while (i < s.Length && char.IsAsciiHexDigit(s[i]))
            {
                i++;
            }
            fraction = s[fractionStart..i];
        }
        if (integer.Length + fraction.Length == 0)
        {
            return false;
        }

        BigInteger exponent = BigInteger.Zero;
        if (TryReadExponent(s, i, 'p', out BigInteger exponentValue))
        {
            exponent = exponentValue;
        }
        exponent -= 4 * fraction.Length;
        if (exponent > int.MaxValue || exponent < int.MinValue)
        {
            exponentOutOfRange = true;
            return false;
        }

        string hexDigits = integer + fraction;
        double nearest = NearestHexadecimal(BigInteger.Parse("0" + hexDigits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture),
            (int)exponent);
        result = new BmsNumericPrefix(hexDigits, exponent, negative, true, negative ? -nearest : nearest, false);
        return true;
    }

    /// <summary>正の仮数×2^指数を、最近接偶数で一度だけ丸めて二進64ビットにします。非正規化数の範囲では目標の精度を減らし、二重丸めを避けます。</summary>
    private static double NearestHexadecimal(BigInteger mantissa, int binaryExponent)
    {
        if (mantissa.IsZero)
        {
            return 0;
        }

        long top = mantissa.GetBitLength() - 1 + binaryExponent;
        if (top > 1023)
        {
            return double.PositiveInfinity;
        }

        // 結果の最下位ビットの重みを2^unitとします。正規化数は53ビット、非正規化数は最小の重み2^-1074で打ち切ります。
        int unit = (int)System.Math.Max(top - 52, -1074);
        BigInteger quotient;
        if (binaryExponent >= unit)
        {
            quotient = mantissa << (binaryExponent - unit);
        }
        else
        {
            long drop = (long)unit - binaryExponent;
            if (drop > mantissa.GetBitLength() + 1)
            {
                return 0;
            }
            quotient = mantissa >> (int)drop;
            BigInteger remainder = mantissa - (quotient << (int)drop);
            BigInteger half = BigInteger.One << (int)(drop - 1);
            if (remainder > half || (remainder == half && !quotient.IsEven))
            {
                quotient += 1;
            }
        }
        return System.Math.ScaleB((double)quotient, unit);
    }

    private static bool TryReadDecimal(string s, int start, bool negative, out BmsNumericPrefix result)
    {
        result = default;
        int i = start;
        var integer = new StringBuilder();
        if (i < s.Length && char.IsAsciiDigit(s[i]))
        {
            // 整数部の2文字目以降の `,` は桁区切りとして読み飛ばします。
            while (i < s.Length && (char.IsAsciiDigit(s[i]) || s[i] == ','))
            {
                if (s[i] != ',')
                {
                    integer.Append(s[i]);
                }
                i++;
            }
        }

        string fraction = string.Empty;
        if (i < s.Length && s[i] == '.' && (integer.Length > 0 || (i + 1 < s.Length && char.IsAsciiDigit(s[i + 1]))))
        {
            int fractionStart = ++i;
            while (i < s.Length && char.IsAsciiDigit(s[i]))
            {
                i++;
            }
            fraction = s[fractionStart..i];
        }
        if (integer.Length + fraction.Length == 0)
        {
            return false;
        }

        BigInteger exponent = TryReadExponent(s, i, 'e', out BigInteger exponentValue) ? exponentValue : BigInteger.Zero;
        string digits = integer.ToString() + fraction;

        // 指数の桁数が極端でもdouble.Parseの前提を崩さないよう、結果が変わらない範囲へ丸めます。
        var clamped = BigInteger.Min(BigInteger.Max(exponent, -1_000_000_000), 1_000_000_000);
        string nearestText = (integer.Length == 0 ? "0" : integer.ToString())
            + (fraction.Length == 0 ? string.Empty : "." + fraction)
            + "E" + clamped.ToString(CultureInfo.InvariantCulture);
        double nearest = double.Parse(nearestText, NumberStyles.Float, CultureInfo.InvariantCulture);
        result = new BmsNumericPrefix(digits, exponent - fraction.Length, negative, false, negative ? -nearest : nearest, false);
        return true;
    }

    /// <summary>指数の記号に続く符号付きの1桁以上の十進数字を読みます。数字がなければ指数として読みません。</summary>
    private static bool TryReadExponent(string s, int start, char marker, out BigInteger value)
    {
        value = BigInteger.Zero;
        int i = start;
        if (i >= s.Length || (s[i] | 0x20) != marker)
        {
            return false;
        }

        i++;
        bool negative = false;
        if (i < s.Length && s[i] is '+' or '-')
        {
            negative = s[i] == '-';
            i++;
        }
        int digitsStart = i;
        while (i < s.Length && char.IsAsciiDigit(s[i]))
        {
            i++;
        }
        if (i == digitsStart)
        {
            return false;
        }

        value = BigInteger.Parse(s.AsSpan(digitsStart, i - digitsStart), NumberStyles.None, CultureInfo.InvariantCulture);
        if (negative)
        {
            value = -value;
        }
        return true;
    }

    private static BigInteger PowerOfTen(BigInteger exponent)
    {
        if (exponent <= int.MaxValue)
        {
            return BigInteger.Pow(10, (int)exponent);
        }

        BigInteger result = BigInteger.One;
        BigInteger power = 10;
        while (exponent > 0)
        {
            if (!exponent.IsEven)
            {
                result *= power;
            }

            exponent >>= 1;
            if (exponent > 0)
            {
                power *= power;
            }
        }
        return result;
    }
}
