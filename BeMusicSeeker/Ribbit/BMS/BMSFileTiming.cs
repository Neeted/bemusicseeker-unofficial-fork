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
    // 整数の定義を従来のen-USの書式で読み、OSの地域設定から独立させます。
    private static readonly CultureInfo NumericCulture = CultureInfo.GetCultureInfo("en-US");

    private void RecordRandomChoice(RandomNumber choice)
    {
        randomPattern.Add(choice);
        parseOptions?.RandomChoice?.Invoke(choice);
    }

    /// <summary>値の先頭の数値を読み、正の厳密値を作ります。BPM・STOP・小節長の共通の入口です。</summary>
    /// <remarks>
    /// 厳密値を二進64ビットへ丸めて0になる値と、負の値・負の無限大は無視します。丸めると正の無限大になる有限文字列は、
    /// 有限の厳密値のまま分類だけを保持し、特殊STOPの受理に使います。
    /// </remarks>
    private bool TryParseNumber(string text, out BmsNumber value)
    {
        value = default;
        if (!BmsNumericPrefix.TryRead(text, out BmsNumericPrefix prefix) || !(prefix.Nearest > 0))
        {
            return false;
        }
        if (prefix.IsInfinity)
        {
            value = BmsNumber.PositiveInfinity;
            return true;
        }

        // 厳密値が巨大になり得るため、診断は係数と指数だけの段階で通知します。
        parseOptions?.TimingDiagnostic?.Invoke(new BmsTimingDiagnostic(-1, "input", 0, 0, CoefficientDigits: prefix.CoefficientDigits,
            DecimalExponent: prefix.DecimalExponent));
        value = new BmsNumber(prefix.CreateExact(), double.IsPositiveInfinity(prefix.Nearest));
        return true;
    }

    /// <summary>値の先頭の数値を、最も近い二進64ビットの値として読みます。#TOTAL・#PLAYLEVEL・#SCROLLxxの入口です。</summary>
    private static bool TryParseDouble(string text, out double value)
    {
        bool read = BmsNumericPrefix.TryRead(text, out BmsNumericPrefix prefix);
        value = read ? prefix.Nearest : 0;
        return read;
    }

    // 小節頭のSCROLLも直前の小節内へ移り得るので、丸め後の拍を譜面の先頭から順に時計へ渡します。
    private IEnumerable<Fraction> EnumerateBmzScrollBeats()
    {
        if (displayScrolls.Count == 0)
        {
            yield break;
        }

        Fraction start = Fraction.Zero;
        foreach (Chart measure in Measures)
        {
            Fraction length = 4 * measure.Length.FiniteValue.GetValueOrDefault();
            if (displayScrolls.TryGetValue(measure.Index, out List<ChartMultiplier>? scrolls))
            {
                // 列挙中に標準時計が同じリストのTimeを確定します。位置と件数は変わりません。
                for (int i = 0; i < scrolls.Count; i++)
                {
                    Fraction beat = start + length * scrolls[i].Position;
                    // double化してからfloorすると整数tickちょうどの指定を1つ前へずらし得ます。
                    yield return new Fraction(beat.Numerator * 960 / beat.Denominator, 960);
                }
            }
            start += length;
        }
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

        using IEnumerator<Fraction> bmz = EnumerateBmzScrollBeats().GetEnumerator();
        bool hasBmz = bmz.MoveNext();
        Fraction measureBeat = Fraction.Zero;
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
            displayScrolls.TryGetValue(measureIndex, out List<ChartMultiplier>? scrolls);
            displaySpeeds.TryGetValue(measureIndex, out List<ChartMultiplier>? speeds);
            int scrollIndex = 0;
            int speedIndex = 0;

            // 他の表示点と同じく小節内では分数を保ち、制御前の時刻を読み出すときに一度だけ切り捨てます。
            TimeSpan DisplayTime(Fraction position, Fraction controlPosition)
            {
                Fraction time = position == controlPosition ? groupTime : TimeAt(position, report: false);
                return TimeSpan.FromTicks(checked(measure.Time.Ticks + time.ToInt64()));
            }
            Fraction length = hasBmz ? 4 * measure.Length.FiniteValue.GetValueOrDefault() : Fraction.Zero;
            Fraction endBeat = measureBeat + length;
            Fraction? BmzPosition() => hasBmz && bmz.Current < endBeat ? (bmz.Current - measureBeat) / length : null;
            Fraction? bmzPosition = BmzPosition();

            void Stamp(List<ChartMultiplier>? points, ref int index, Fraction position)
            {
                // どちらの倍率も制御前の時刻だけを観測し、区間・STOPの累積や解析診断を変えません。
                while (points != null && index < points.Count && points[index].Position <= position)
                {
                    ChartMultiplier point = points[index];
                    points[index++] = point with { Time = DisplayTime(point.Position, position) };
                }
            }

            foreach (Chart.Note control in measure.Control)
            {
                if (firstControl || control.Position != groupPosition)
                {
                    groupTime = TimeAt(control.Position);
                    Stamp(scrolls, ref scrollIndex, control.Position);
                    Stamp(speeds, ref speedIndex, control.Position);
                    while (bmzPosition is Fraction position && position <= control.Position)
                    {
                        bmzScrollPositions.Add(new PlaybackDisplayPoint(bmz.Current.ToDouble(), DisplayTime(position, control.Position)));
                        hasBmz = bmz.MoveNext();
                        bmzPosition = BmzPosition();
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
            measureBeat = endBeat;
            Observe("measure-complete", accumulated);

            if (measureIndex == Measures.LastIndex && (bgaIndex < bgaReferences.Length || displaySpeeds.Count > 0))
            {
                // 末尾の追加レイヤーと補間先だけの小節は、曲を延長せず最後の小節線から通常の長さで時刻化します。
                long lastBarLine = measure.BarLine[0].AbsoluteTime.Ticks;
                Fraction? tailCoefficient = null;
                TimeSpan? TailTime(int index, Fraction position)
                {
                    int fullMeasures = index - measureIndex - 1;
                    try
                    {
                        long ticks = lastBarLine;
                        if (fullMeasures != 0 || position != Fraction.Zero)
                        {
                            Fraction ratio = tailCoefficient ??= Ratio(ticksPerMeasureAtBpmOne, 1L, report: false);
                            if (fullMeasures != 0)
                            {
                                ticks = checked(ticks + fullMeasures * ratio.ToInt64());
                            }
                            ticks = checked(ticks + (position * ratio).ToInt64());
                        }
                        return TimeSpan.FromTicks(ticks);
                    }
                    catch (ArithmeticException)
                    {
                        // 後続の表示だけでは到達できない時刻を除き、既存の曲終端を保持します。
                        return null;
                    }
                }
                while (bgaIndex < bgaReferences.Length)
                {
                    ChartBga note = bgaReferences[bgaIndex++];
                    if (TailTime(note.Measure, note.Position) is TimeSpan time)
                    {
                        AddBga(note, time);
                    }
                }
                foreach ((int index, List<ChartMultiplier> points) in displaySpeeds)
                {
                    if (index <= measureIndex)
                    {
                        continue;
                    }
                    for (int i = points.Count - 1; i >= 0; i--)
                    {
                        if (TailTime(index, points[i].Position) is TimeSpan time)
                        {
                            points[i] = points[i] with { Time = time };
                        }
                        else
                        {
                            points.RemoveAt(i);
                        }
                    }
                }
            }
        }
        return [.. bgaEvents];
    }
}
