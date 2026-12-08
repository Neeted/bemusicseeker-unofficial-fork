#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Ribbit.Logging;
using Ribbit.Math;

namespace Ribbit.BMS;

public partial class BMSFile
{
    // 従来のen-US入力で受理する符号・桁区切り・特殊値を、OSの地域設定から独立させます。
    private static readonly CultureInfo NumericCulture = CultureInfo.GetCultureInfo("en-US");

    private void RecordRandomChoice(RandomNumber choice)
    {
        randomPattern.Add(choice);
        parseOptions?.RandomChoice?.Invoke(choice);
    }

    /// <summary>固定en-USの既存字句規則で正値を検査し、丸める前の十進文字列を厳密値へ分解します。</summary>
    private bool TryParseNumber(string text, bool decimalSyntax, out BmsNumber value)
    {
        value = default;
        bool wasParsedAsPositiveInfinity = false;
        // 旧TryParseの数値は演算へ戻さず、特殊STOPの受理に必要な正∞分類だけを保持します。
        if (decimalSyntax)
        {
            if (!decimal.TryParse(text, NumberStyles.Number, NumericCulture, out decimal parsed) || parsed <= 0)
            {
                return false;
            }
        }
        else
        {
            if (!double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, NumericCulture, out double parsed) || !(parsed > 0))
            {
                return false;
            }

            wasParsedAsPositiveInfinity = double.IsPositiveInfinity(parsed);
        }

        NumberFormatInfo format = NumericCulture.NumberFormat;
        string input = text.Trim().TrimEnd('\0').TrimEnd();
        if (!decimalSyntax && (input.Equals(format.PositiveInfinitySymbol, StringComparison.OrdinalIgnoreCase)
            || input.Equals(format.PositiveSign + format.PositiveInfinitySymbol, StringComparison.OrdinalIgnoreCase)))
        {
            value = BmsNumber.PositiveInfinity;
            return true;
        }
        if (input.StartsWith(format.PositiveSign, StringComparison.Ordinal))
        {
            input = input[format.PositiveSign.Length..];
        }

        if (decimalSyntax && input.EndsWith(format.PositiveSign, StringComparison.Ordinal))
        {
            input = input[..^format.PositiveSign.Length].TrimEnd();
        }

        BigInteger exponent = BigInteger.Zero;
        int exponentAt = input.IndexOfAny(['e', 'E']);
        if (!decimalSyntax && exponentAt >= 0)
        {
            exponent = BigInteger.Parse(input[(exponentAt + 1)..], NumberStyles.AllowLeadingSign, format);
            input = input[..exponentAt];
        }
        if (!string.IsNullOrEmpty(format.NumberGroupSeparator))
        {
            input = input.Replace(format.NumberGroupSeparator, string.Empty);
        }
        int point = input.IndexOf(format.NumberDecimalSeparator, StringComparison.Ordinal);
        if (point >= 0)
        {
            exponent -= input.Length - point - format.NumberDecimalSeparator.Length;
            input = input.Remove(point, format.NumberDecimalSeparator.Length);
        }
        parseOptions?.TimingDiagnostic?.Invoke(new BmsTimingDiagnostic(-1, "input", 0, 0, CoefficientDigits: input.Length,
            DecimalExponent: exponent.ToString(CultureInfo.InvariantCulture)));
        var coefficient = BigInteger.Parse(input, NumberStyles.None, CultureInfo.InvariantCulture);
        BigInteger scale = PowerOfTen(BigInteger.Abs(exponent));
        value = new BmsNumber(exponent.Sign < 0 ? new Fraction(coefficient, scale) : new Fraction(coefficient * scale, BigInteger.One),
            wasParsedAsPositiveInfinity);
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

    /// <summary>各小節の制御とノーツの絶対時刻を設定し、同じ時計から追加レイヤーの発火を返します。</summary>
    /// <remarks>
    /// 区間係数 <c>2,400,000,000 × L / b</c> は、0でない位置の進行に初めて必要になった時点で取得し、同じ有効BPMの区間で再利用します。
    /// BPMが変わったときは取得済みの係数を無効にするだけで先行計算しません。末尾のBPM 0のように係数を使わない小節を失敗させないためです。
    /// 小節ごとの作業状態は解析中のローカル変数に集約し、ノーツには元の位置と確定した絶対時刻だけを保持します。
    /// </remarks>
    private PlaybackBgaEvent[] CalculateMeasureTiming(List<ChartBga> upperBga)
    {
        const long ticksPerMeasureAtBpmOne = 2_400_000_000L;
        ChartBga[] bgaReferences = [.. upperBga.OrderBy(note => note.Measure).ThenBy(note => note.Position)];
        var bgaEvents = new List<PlaybackBgaEvent>(bgaReferences.Length);
        int bgaIndex = 0;

        void AddBga(ChartBga note, TimeSpan time) =>
            bgaEvents.Add(new PlaybackBgaEvent(time, BmpArray[IndexMapper[note.Id]]));

        BmsNumber currentBpm = Bpm.GetValueOrDefault();
        MinBpm = MaxBpm = currentBpm;
        for (int measureIndex = 0; measureIndex <= Measures.LastIndex; measureIndex++)
        {
            Chart measure = Measures[measureIndex];
            measure.Control = [.. measure.GetPropertiesAllControlNotes.SelectMany(c => c()).OrderByNotes()];
            IList<Chart.Note>[] lanes = [.. measure.GetPropertiesAllNotes.Select(c => c())];
            int[] cursors = new int[lanes.Length];
            measure.Time = measureIndex == 0 ? TimeSpan.Zero : Measures[measureIndex - 1].BarLine.First().AbsoluteTime;
            Action<BmsTimingDiagnostic>? diagnostic = parseOptions?.TimingDiagnostic;
            if (diagnostic != null && parseOptions?.DiagnoseMeasure?.Invoke(measureIndex) == false)
            {
                diagnostic = null;
            }

            void Observe(string stage, Fraction result)
            {
                if (diagnostic != null)
                {
                    diagnostic(new BmsTimingDiagnostic(measureIndex, stage,
                    BigInteger.Abs(result.Numerator).GetBitLength(), result.Denominator.GetBitLength()));
                }
            }
            Fraction Operate(string operation, Fraction left, Fraction right, bool report = true)
            {
                if (report && diagnostic != null)
                {
                    long ln = BigInteger.Abs(left.Numerator).GetBitLength(), ld = left.Denominator.GetBitLength();
                    long rn = BigInteger.Abs(right.Numerator).GetBitLength(), rd = right.Denominator.GetBitLength();
                    long upper = operation switch
                    {
                        "add" => System.Math.Max(System.Math.Max(ln + rd, rn + ld) + 1, ld + rd),
                        "multiply" => System.Math.Max(ln + rn, ld + rd),
                        _ => System.Math.Max(ln + rd, ld + rn)
                    };
                    diagnostic(new BmsTimingDiagnostic(measureIndex, "before-" + operation, 0, 0, upper));
                }
                Fraction result = operation switch { "add" => left + right, "multiply" => left * right, _ => left / right };
                if (report)
                {
                    Observe("result", result);
                }
                return result;
            }
            Fraction Ratio(long ticks, BmsNumber numerator, bool report = true)
            {
                // 旧STOP×係数の順序では、正∞STOPでも正∞BPMの係数ゼロが優先されます。
                if (currentBpm.IsPositiveInfinity)
                {
                    return Fraction.Zero;
                }

                if (numerator.IsPositiveInfinity)
                {
                    // 有限文字列BPMの厳密値は維持し、明示∞STOPだけ旧パース時のゼロ作用に従います。
                    if (currentBpm.WasParsedAsPositiveInfinity)
                    {
                        return Fraction.Zero;
                    }

                    throw new ArithmeticException(BeMusicSeeker.Properties.Resources.BmsInfiniteStopTimingFailure);
                }
                Fraction bpm = currentBpm.FiniteValue.GetValueOrDefault();
                return Operate("multiply", Operate("divide", ticks, bpm, report), numerator.FiniteValue.GetValueOrDefault(), report);
            }
            Fraction accumulated = Fraction.Zero;
            Fraction previousPosition = Fraction.Zero;
            Fraction groupPosition = Fraction.Zero;
            Fraction groupTime = Fraction.Zero;
            Fraction? coefficient = null;
            bool firstControl = true;
            Observe("measure-start", accumulated);
            // 旧小節長はBPM係数を掛ける前に位置へ適用され、正∞BPMでも確定できません。
            if (measure.Length.IsPositiveInfinity)
            {
                throw new ArithmeticException(BeMusicSeeker.Properties.Resources.BmsInfiniteMeasureLengthTimingFailure);
            }

            Fraction TimeAt(Fraction position, bool report = true)
            {
                Fraction distance = Operate("add", position, -previousPosition, report);
                // 旧処理では距離0の時刻は変わらず、末尾BPM0や次小節先頭での復帰に係数は不要です。
                if (distance == Fraction.Zero)
                {
                    return accumulated;
                }

                Fraction ratio = coefficient ?? Ratio(ticksPerMeasureAtBpmOne, measure.Length, report);
                if (report)
                {
                    coefficient = ratio;
                }

                return Operate("add", accumulated, Operate("multiply", distance, ratio, report), report);
            }
            displayScrolls.TryGetValue(measureIndex, out List<ChartScroll>? scrolls);
            int scrollIndex = 0;
            foreach (Chart.Note control in measure.Control)
            {
                if (firstControl || control.Position != groupPosition)
                {
                    groupTime = TimeAt(control.Position);
                    // 制御前の時刻を観測します。SCは区間・STOPの累積や解析診断を変えません。
                    while (scrolls != null && scrollIndex < scrolls.Count && scrolls[scrollIndex].Position <= control.Position)
                    {
                        ChartScroll scroll = scrolls[scrollIndex];
                        Fraction time = scroll.Position == control.Position ? groupTime : TimeAt(scroll.Position, report: false);
                        scrolls[scrollIndex++] = scroll with { Time = TimeSpan.FromTicks(checked(measure.Time.Ticks + time.ToInt64())) };
                    }
                    while (bgaIndex < bgaReferences.Length && bgaReferences[bgaIndex].Measure == measureIndex
                        && bgaReferences[bgaIndex].Position <= control.Position)
                    {
                        ChartBga note = bgaReferences[bgaIndex++];
                        // 音声・制御の処理を変えず、制御前の時刻を共有します。
                        try
                        {
                            Fraction time = note.Position == control.Position ? groupTime : TimeAt(note.Position, report: false);
                            AddBga(note, TimeSpan.FromTicks(checked(measure.Time.Ticks + time.ToInt64())));
                        }
                        catch (ArithmeticException)
                        {
                            // 追加レイヤーだけの位置の算術失敗は既存の時刻計算へ伝えません。
                        }
                    }
                    // 同位置の全ノーツは制御前時刻です。制御自体には整数tickを逆流させません。
                    for (int laneIndex = 0; laneIndex < lanes.Length; laneIndex++)
                    {
                        IList<Chart.Note> lane = lanes[laneIndex];
                        while (cursors[laneIndex] < lane.Count && lane[cursors[laneIndex]].Position <= control.Position)
                        {
                            Chart.Note note = lane[cursors[laneIndex]++];
                            Fraction time = note.Position == control.Position ? groupTime : TimeAt(note.Position);
                            note.AbsoluteTime = TimeSpan.FromTicks(checked(measure.Time.Ticks + time.ToInt64()));
                        }
                    }
                    groupPosition = control.Position;
                    firstControl = false;
                }
                // 旧処理の同位置resetを保持し、STOPは最後のものだけを後続へ反映します。
                accumulated = groupTime;
                previousPosition = control.Position;
                bool changedBpm = false;
                switch (control.Type)
                {
                    case Chart.Note.NoteType.BPM:
                        currentBpm = (int)control.Value;
                        changedBpm = true;
                        break;
                    case Chart.Note.NoteType.EX_BPM:
                        if (BpmArray[control.Index] is BmsNumber bpm)
                        {
                            currentBpm = bpm;
                            control.Value = bpm;
                            changedBpm = true;
                        }
                        else
                        {
                            NLogWrapper.GetLogger()?.Warn("BMS Parser: #BPM" + BMSBase64.FromInt(control.Index) + " not found.");
                        }

                        break;
                    case Chart.Note.NoteType.STOP:
                        if (StopArray[control.Index] is BmsNumber stop)
                        {
                            Fraction increment = Ratio(12500000L, stop);
                            accumulated = Operate("add", accumulated, increment);
                            control.Value = TimeSpan.FromTicks(increment.ToInt64());
                        }
                        else
                        {
                            NLogWrapper.GetLogger()?.Warn("BMS Parser: #STOP" + BMSBase64.FromInt(control.Index) + " not found.");
                        }

                        break;
                }
                if (changedBpm)
                {
                    if (currentBpm.CompareTo(MinBpm.GetValueOrDefault()) < 0)
                    {
                        MinBpm = currentBpm;
                    }

                    if (currentBpm.CompareTo(MaxBpm.GetValueOrDefault()) > 0)
                    {
                        MaxBpm = currentBpm;
                    }

                    coefficient = null;
                }
                Observe("control", accumulated);
            }
            Observe("measure-complete", accumulated);

            if (measureIndex == Measures.LastIndex && bgaIndex < bgaReferences.Length)
            {
                // 追加レイヤーだけの後続小節は既存の終端を起点にし、小節を作らず通常の長さで時刻化します。
                long lastBarLine = measure.BarLine[0].AbsoluteTime.Ticks;
                Fraction? tailCoefficient = null;
                while (bgaIndex < bgaReferences.Length)
                {
                    ChartBga note = bgaReferences[bgaIndex++];
                    int fullMeasures = note.Measure - measureIndex - 1;
                    try
                    {
                        long ticks = lastBarLine;
                        if (fullMeasures != 0 || note.Position != Fraction.Zero)
                        {
                            Fraction ratio = tailCoefficient ??= Ratio(ticksPerMeasureAtBpmOne, 1L, report: false);
                            if (fullMeasures != 0)
                            {
                                ticks = checked(ticks + fullMeasures * ratio.ToInt64());
                            }
                            ticks = checked(ticks + (note.Position * ratio).ToInt64());
                        }
                        AddBga(note, TimeSpan.FromTicks(ticks));
                    }
                    catch (ArithmeticException)
                    {
                        // 後続の表示だけでは到達できない時刻を除き、既存の曲終端を保持します。
                    }
                }
            }
        }
        return [.. bgaEvents];
    }
}
