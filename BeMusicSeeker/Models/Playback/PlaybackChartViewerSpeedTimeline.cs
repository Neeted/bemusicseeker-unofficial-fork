#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Threading;
using Ribbit.BMS;
using Ribbit.Math;

namespace BeMusicSeeker.Models;

/// <summary>譜面の採用枝と再生時計で使う元BPMです。表示倍率と停止は含めません。</summary>
/// <param name="StartBpm">初期BPMです。LR2風で初期値が0の場合は最初の実採用BPMです。</param>
/// <param name="MainBpm">譜面ビューアが採用するメインBPMです。</param>
/// <param name="MinimumBpm">初期値と実際に使う元BPMのうち最小の正有限値です。</param>
/// <param name="MaximumBpm">初期値と実際に使う元BPMのうち最大の正有限値です。</param>
/// <remarks>該当する正有限値がなければ NaN です。</remarks>
internal readonly record struct PlaybackChartViewerSpeeds(double StartBpm, double MainBpm, double MinimumBpm, double MaximumBpm);

/// <summary>区間始点の実効速度（停止中は0）です。線形変化区間は次の境界直前の速度と、列ごとの積に使う元のBPM・SCROLLを持ちます。</summary>
internal readonly record struct PlaybackChartViewerSpeedChange(TimeSpan Start, double Speed,
    double? EndSpeed = null, double Bpm = 0, double Scroll = 1);

/// <summary>速度線の種別です。値の昇順に描き、同じ物理画素では後の種別を表示します。</summary>
internal enum PlaybackChartViewerSpeedLineKind
{
    /// <summary>主・最小・最大以外の正の速度です。</summary>
    Other,

    /// <summary>正の最大速度です。</summary>
    Maximum,

    /// <summary>正の最小速度です。</summary>
    Minimum,

    /// <summary>主BPMと等しい速度です。</summary>
    Main,

    /// <summary>0以下の速度です。最下行に描き、同じ行の1/8倍以下の速度より優先します。</summary>
    Stopped,
}

/// <summary>物理画素の列 <paramref name="Column"/> から <paramref name="ColumnCount"/> 列にわたり、行 <paramref name="Row"/> に引く一本の速度線です。</summary>
internal readonly record struct PlaybackChartViewerSpeedLineRun(int Column, int ColumnCount, int Row, PlaybackChartViewerSpeedLineKind Kind);

/// <summary>現在の時計が実際に使用する区間から、譜面の元BPMと密度グラフの速度を求めます。</summary>
internal sealed class PlaybackChartViewerSpeedTimeline
{
    private readonly IReadOnlyList<PlaybackDisplaySpeed> factors;
    private readonly TimeSpan timelineEnd;

    /// <summary>元BPMの選定とは独立に、採用したSPで各速度区間を分割します。BMZでは正のアンカーだけを使います。</summary>
    internal PlaybackChartViewerSpeedTimeline(PlaybackDisplayData source, TimeSpan duration, CancellationToken cancellationToken,
        bool positiveOnly = false)
    {
        timelineEnd = duration;
        factors = source.SupportsDrawStyle ? source.Speeds : [];
        List<PlaybackDisplaySpeed>? positive = positiveOnly ? [] : null;
        foreach (PlaybackDisplaySpeed factor in factors)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (factor.Value > 0)
            {
                positive?.Add(factor);
            }
            else
            {
                HasNonPositiveSpeed = true;
            }
        }
        if (positive != null)
        {
            factors = positive;
        }

        var changes = new List<PlaybackChartViewerSpeedChange>();
        double start = NormalizeBpm(source.InitialBpm);
        double minimum = start;
        double maximum = start;
        IEnumerable<(TimeSpan Time, double Bpm, double Scroll)> intervals = source.Lr2Clock is { } clock
            ? EnumerateLr2Intervals(clock)
            : EnumerateStandardIntervals(source, cancellationToken);
        int next = 0;
        using IEnumerator<(TimeSpan Time, double Bpm, double Scroll)> iterator = intervals.GetEnumerator();
        bool more = iterator.MoveNext();
        while (more && iterator.Current.Time < duration)
        {
            (TimeSpan time, double bpm, double scroll) = iterator.Current;
            double original = NormalizeBpm(bpm);
            if (!double.IsNaN(original))
            {
                minimum = double.IsNaN(minimum) ? original : Math.Min(minimum, original);
                maximum = double.IsNaN(maximum) ? original : Math.Max(maximum, original);
            }

            // BPM×SCROLLだけでは、ともに無限大でもSPEEDを掛けると異なる有限値になり得ます。
            // 元の二つの値が一致するときだけ区間を延ばし、実効速度の比較はSPEED適用後に行います。
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                more = iterator.MoveNext();
            }
            while (more && iterator.Current.Time < duration && iterator.Current.Bpm == bpm && iterator.Current.Scroll == scroll);

            TimeSpan limit = more && iterator.Current.Time < duration ? iterator.Current.Time : duration;
            AppendChanges(changes, time, limit, bpm, scroll, ref next, cancellationToken);
        }

        Speeds = new PlaybackChartViewerSpeeds(start, NormalizeBpm(source.MainBpm), minimum, maximum);
        Changes = changes.AsReadOnly();
    }

    /// <summary>BMZ用の別の補間列が必要になる0・負のSPが含まれます。</summary>
    internal bool HasNonPositiveSpeed { get; }

    /// <summary>STOP中も進む曲内時刻で補間した倍率です。同時刻の直前は先頭、到達時は末尾の拍を採ります。</summary>
    internal double FactorAt(TimeSpan position, out bool interpolating)
        => FactorBefore(NextFactor(position), position, out interpolating);

    private int NextFactor(TimeSpan position)
    {
        int left = 0;
        int right = factors.Count;
        while (left < right)
        {
            int mid = left + (right - left) / 2;
            if (factors[mid].Position.Time <= position)
            {
                left = mid + 1;
            }
            else
            {
                right = mid;
            }
        }
        return left;
    }

    private PlaybackDisplaySpeed PreviousFactor(int next) => next == 0 ? new PlaybackDisplaySpeed(default, 1) : factors[next - 1];

    private double FactorBefore(int next, TimeSpan position, out bool interpolating)
    {
        PlaybackDisplaySpeed previous = PreviousFactor(next);
        interpolating = next < factors.Count && factors[next].Value != previous.Value;
        if (!interpolating || position <= previous.Position.Time)
        {
            return previous.Value;
        }

        PlaybackDisplaySpeed target = factors[next];
        return Interpolate(previous.Value, target.Value, (position - previous.Position.Time).Ticks,
            (target.Position.Time - previous.Position.Time).Ticks);
    }

    private static double Interpolate(double start, double end, decimal elapsed, decimal span)
    {
        if (elapsed <= 0)
        {
            return start;
        }
        if (elapsed >= span)
        {
            return end;
        }

        // 二つの重みを時刻から別々に求め、端に近い方の時刻差を引き算の丸めで失わないようにします。
        decimal remaining = span - elapsed;
        double fromStart = (double)elapsed / (double)span;
        double fromEnd = (double)remaining / (double)span;
        if (start >= 0 && end >= 0 || start <= 0 && end <= 0)
        {
            return Math.Abs(start) <= Math.Abs(end) ? start + (end - start) * fromStart : end + (start - end) * fromEnd;
        }

        // 異符号の巨大な支点は差を先に求めず、相殺に近い場合だけ元の二進数と未丸めの重みで再計算します。
        double before = start * fromEnd;
        double after = end * fromStart;
        double sum = before + after;
        // この幅は厳密計算を選ぶ条件だけで、値を0と見なす許容誤差ではありません。
        if (Math.Abs(sum) > Math.ScaleB(Math.Max(Math.Abs(before), Math.Abs(after)), -48))
        {
            return sum;
        }

        Fraction exact = BinaryFraction(start) * remaining + BinaryFraction(end) * elapsed;
        return (exact / (Fraction)span).ToDouble();
    }

    private static Fraction BinaryFraction(double value)
    {
        int exponent = Math.ILogB(value) - 52;
        long mantissa = (long)Math.ScaleB(value, -exponent);
        return exponent < 0 ? new Fraction(mantissa, BigInteger.One << -exponent)
            : new Fraction((BigInteger)mantissa << exponent, BigInteger.One);
    }

    private void AppendChanges(List<PlaybackChartViewerSpeedChange> changes, TimeSpan start, TimeSpan limit,
        double bpm, double scroll, ref int next, CancellationToken cancellationToken)
    {
        while (start < limit)
        {
            cancellationToken.ThrowIfCancellationRequested();
            while (next < factors.Count && factors[next].Position.Time <= start)
            {
                next++;
            }

            TimeSpan end = next < factors.Count && factors[next].Position.Time < limit ? factors[next].Position.Time : limit;
            double speed = MultiplyDisplaySpeed(bpm, scroll, FactorBefore(next, start, out bool changing));
            double last = changing ? MultiplyDisplaySpeed(bpm, scroll, FactorBefore(next, end, out _)) : speed;
            bool ramp = !last.Equals(speed);
            if (changes.Count == 0 || changes[^1].EndSpeed.HasValue || !changes[^1].Speed.Equals(speed) || ramp)
            {
                changes.Add(ramp ? new PlaybackChartViewerSpeedChange(start, speed, last, bpm, scroll)
                    : new PlaybackChartViewerSpeedChange(start, speed));
            }
            start = end;
        }
    }

    /// <summary>演奏の基準表示に用いる正有限の元BPMです。</summary>
    internal PlaybackChartViewerSpeeds Speeds { get; }

    /// <summary>曲内に存在する、正味の速度が異なる区間の始点です。</summary>
    internal IReadOnlyList<PlaybackChartViewerSpeedChange> Changes { get; }

    /// <summary>
    /// 速度区間を物理画素の列と行へ割り当て、同じ行・種別で連続する列を一本にまとめます。
    /// </summary>
    /// <param name="duration">帯の右端に当たる曲長です。</param>
    /// <param name="widthInPixels">帯の物理画素幅です。列 x は曲内時刻 [duration·x/W, duration·(x+1)/W) で、密度の棒と同じ割当です。</param>
    /// <param name="usableRows">線の厚みを除いた行の範囲です。行0が8倍以上、行 <paramref name="usableRows"/> が1/8倍以下と0以下です。</param>
    /// <returns>種別・行・列の昇順の線です。この順に描くと、同じ物理画素では優先度の高い種別が上になります。</returns>
    /// <remarks>
    /// 区間ごとに描くと、数万のBPM変化やSTOPを持つ譜面で矩形数が区間数に比例し、表示が極端に重くなります。
    /// 線の数を列数と行数で抑えるため、1画素未満の区間も始点を含む列に一列分として残し、隣接列と結合します。
    /// </remarks>
    internal IReadOnlyList<PlaybackChartViewerSpeedLineRun> BuildLines(TimeSpan duration, double widthInPixels, int usableRows)
    {
        if (Changes.Count == 0 || duration <= TimeSpan.Zero || !(widthInPixels > 0) || usableRows < 0
            || (!Changes[0].EndSpeed.HasValue && (Changes.Count < 2 || Changes[1].Start >= duration)))
        {
            return [];
        }

        int count = 0;
        double minimum = double.PositiveInfinity;
        double maximum = 0;
        while (count < Changes.Count && Changes[count].Start < duration)
        {
            PlaybackChartViewerSpeedChange change = Changes[count++];
            Include(change.Speed);
            if (change.EndSpeed is double last)
            {
                Include(last);
            }
        }

        void Include(double speed)
        {
            if (double.IsFinite(speed) && speed > 0)
            {
                minimum = Math.Min(minimum, speed);
                maximum = Math.Max(maximum, speed);
            }
        }

        double main = Speeds.MainBpm;
        double mainLog = Math.Log2(main);
        int columns = (int)Math.Ceiling(widthInPixels);
        decimal width = (decimal)widthInPixels;
        decimal durationTicks = duration.Ticks;
        var open = new Dictionary<(int Row, PlaybackChartViewerSpeedLineKind Kind), (int Column, int End)>();
        var lines = new List<PlaybackChartViewerSpeedLineRun>();
        for (int i = 0; i < count; i++)
        {
            PlaybackChartViewerSpeedChange change = Changes[i];
            double speed = change.Speed;
            // 元BPMが有限なら、区間端の積が表現範囲外でも支点から内部の符号を求められます。
            double? rampEnd = double.IsFinite(change.Bpm) ? change.EndSpeed : null;
            if (double.IsNaN(speed) || (!rampEnd.HasValue && speed > 0 && (!double.IsFinite(speed) || double.IsNaN(main))))
            {
                continue;
            }

            long startTicks = Math.Max(0, change.Start.Ticks);
            long endTicks = i + 1 < count ? Changes[i + 1].Start.Ticks : duration.Ticks;
            if (endTicks <= startTicks)
            {
                continue;
            }

            // 密度の棒と同じく掛けてから一度だけ割り、列境界を正確に判定します。先に割ると循環小数の丸めで境界の列がずれます。
            // 終端が列境界に一致する場合は次の列へ進めず、始点の列は区間が短くても必ず含めます。
            int first = (int)Math.Min(columns - 1, decimal.Floor(startTicks * width / durationTicks));
            int end = (int)Math.Clamp(decimal.Ceiling(endTicks * width / durationTicks), first + 1, columns);
            if (rampEnd is not double last)
            {
                Add(Row(speed), Kind(speed), first, end);
                continue;
            }

            // 各物理列の両端から通る行を塗ります。SCROLL等で分けた後の実効値を再補間すると、境界のゼロ点がずれます。
            // 時刻を列幅倍して整数列の境界を保ち、演奏軸と同じ元のSP支点から倍率を求めます。
            int next = NextFactor(change.Start);
            PlaybackDisplaySpeed previous = PreviousFactor(next);
            PlaybackDisplaySpeed target = factors[next];
            decimal anchor = previous.Position.Time.Ticks * width;
            decimal span = (target.Position.Time - previous.Position.Time).Ticks * width;
            decimal segmentEnd = (i + 1 < Changes.Count ? Changes[i + 1].Start.Ticks : timelineEnd.Ticks) * width;
            decimal visibleEnd = Math.Min(segmentEnd, endTicks * width);
            double from = speed;
            for (int column = first; column < end; column++)
            {
                decimal edge = Math.Min(visibleEnd, (column + 1) * durationTicks);
                double to = edge == segmentEnd ? last
                    : MultiplyDisplaySpeed(change.Bpm, change.Scroll, Interpolate(previous.Value, target.Value, edge - anchor, span));
                double low = Math.Min(from, to);
                double high = Math.Max(from, to);
                // 列の右端は次の列の始点です。ちょうど右端で0になる間だけは、手前の列を停止色にしません。
                if (from <= 0 || to < 0)
                {
                    Add(usableRows, PlaybackChartViewerSpeedLineKind.Stopped, column, column + 1);
                }
                if (high > 0 && !double.IsNaN(main))
                {
                    int bottom = Row(low);
                    for (int row = Row(high); row <= bottom; row++)
                    {
                        Add(row, PlaybackChartViewerSpeedLineKind.Other, column, column + 1);
                    }
                    if (from == main || low < main && main < high)
                    {
                        Add(Row(main), PlaybackChartViewerSpeedLineKind.Main, column, column + 1);
                    }
                    if (double.IsFinite(minimum) && (from == minimum || low < minimum && minimum < high))
                    {
                        Add(Row(minimum), Kind(minimum), column, column + 1);
                    }
                    if (from == maximum)
                    {
                        Add(Row(maximum), Kind(maximum), column, column + 1);
                    }
                }
                from = to;
            }
        }

        int Row(double speed) => speed <= 0 ? usableRows
            : (int)Math.Round(usableRows * (3 - Math.Clamp(Math.Log2(speed) - mainLog, -3, 3)) / 6, MidpointRounding.AwayFromZero);

        PlaybackChartViewerSpeedLineKind Kind(double speed) => speed switch
        {
            <= 0 => PlaybackChartViewerSpeedLineKind.Stopped,
            _ when speed == main => PlaybackChartViewerSpeedLineKind.Main,
            _ when speed == minimum => PlaybackChartViewerSpeedLineKind.Minimum,
            _ when speed == maximum => PlaybackChartViewerSpeedLineKind.Maximum,
            _ => PlaybackChartViewerSpeedLineKind.Other,
        };

        void Add(int row, PlaybackChartViewerSpeedLineKind kind, int first, int end)
        {
            if (open.TryGetValue((row, kind), out (int Column, int End) line) && line.End >= first)
            {
                open[(row, kind)] = (line.Column, Math.Max(line.End, end));
                return;
            }

            if (line.End > 0)
            {
                lines.Add(new PlaybackChartViewerSpeedLineRun(line.Column, line.End - line.Column, row, kind));
            }

            open[(row, kind)] = (first, end);
        }

        foreach (((int row, PlaybackChartViewerSpeedLineKind kind), (int column, int end)) in open)
        {
            lines.Add(new PlaybackChartViewerSpeedLineRun(column, end - column, row, kind));
        }

        lines.Sort(static (left, right) => (left.Kind, left.Row, left.Column).CompareTo((right.Kind, right.Row, right.Column)));
        return lines;
    }

    private static double NormalizeBpm(double bpm)
        => double.IsFinite(bpm) && bpm != 0 ? Math.Abs(bpm) : double.NaN;

    private static IEnumerable<(TimeSpan Time, double Bpm, double Scroll)> EnumerateLr2Intervals(Lr2PlaybackClock clock)
    {
        foreach ((TimeSpan start, double bpm) in clock.EnumerateSpeeds())
        {
            yield return (start, bpm, 1);
        }
    }

    private static IEnumerable<(TimeSpan Time, double Bpm, double Scroll)> EnumerateStandardIntervals(PlaybackDisplayData source, CancellationToken cancellationToken)
    {
        TimeSpan current = TimeSpan.Zero;
        double bpm = source.InitialBpm;
        double scroll = 1;
        double stopSeconds = 0;
        foreach (PlaybackDisplayControl control in source.Controls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TimeSpan next = control.Position.Time;
            if (next > current)
            {
                foreach ((TimeSpan Time, double Bpm, double Scroll) interval in SplitStop(current, next, stopSeconds, bpm, scroll))
                {
                    yield return interval;
                }

                current = next;
                stopSeconds = 0;
            }

            switch (control.Kind)
            {
                case PlaybackDisplayControlKind.Bpm:
                    bpm = control.Value;
                    break;
                case PlaybackDisplayControlKind.Scroll:
                    scroll = control.Value;
                    break;
                case PlaybackDisplayControlKind.Stop:
                    stopSeconds = control.Value;
                    break;
            }
        }

        foreach ((TimeSpan Time, double Bpm, double Scroll) interval in SplitStop(current, TimeSpan.MaxValue, stopSeconds, bpm, scroll))
        {
            yield return interval;
        }
    }

    private static IEnumerable<(TimeSpan Time, double Bpm, double Scroll)> SplitStop(
        TimeSpan start, TimeSpan end, double stopSeconds, double bpm, double scroll)
    {
        if (stopSeconds >= (end - start).TotalSeconds)
        {
            yield return (start, 0, 0);
            yield break;
        }

        if (stopSeconds > 0)
        {
            TimeSpan resume = start + TimeSpan.FromSeconds(stopSeconds);
            if (resume > start)
            {
                yield return (start, 0, 0);
                start = resume;
            }
        }

        yield return (start, bpm, scroll);
    }

    private static double MultiplyDisplaySpeed(double bpm, double scroll, double factor)
    {
        if (scroll == 1)
        {
            scroll = factor;
            factor = 1;
        }
        if (scroll == 1 || !double.IsFinite(bpm) || !double.IsFinite(scroll) || !double.IsFinite(factor))
        {
            return bpm * scroll * factor;
        }

        bool negative = double.IsNegative(bpm) ^ double.IsNegative(scroll) ^ double.IsNegative(factor);
        if (bpm == 0 || scroll == 0 || factor == 0)
        {
            return negative ? -0d : 0d;
        }

        // 入力を識別できる最短の十進表記へ戻し、三つの積を一度だけdoubleへ丸めます。
        // 中間積での桁あふれ・桁落ちを避け、区間の比較と主・最小・最大の判定に同じ値を使います。
        (ulong bpmCoefficient, int bpmExponent) = GetDecimalParts(Math.Abs(bpm));
        (ulong scrollCoefficient, int scrollExponent) = GetDecimalParts(Math.Abs(scroll));
        (ulong factorCoefficient, int factorExponent) = factor == 1 ? (1UL, 0) : GetDecimalParts(Math.Abs(factor));
        UInt128 product = (UInt128)bpmCoefficient * scrollCoefficient;

        // 17桁三つと指数を収めます。二つの積と通常の三つの積は従来どおり固定長だけで処理できます。
        Span<char> text = stackalloc char[60];
        int length;
        if (factorCoefficient == 1 || product <= UInt128.MaxValue / factorCoefficient)
        {
            (product * factorCoefficient).TryFormat(text, out length, provider: CultureInfo.InvariantCulture);
        }
        else
        {
            ((BigInteger)product * factorCoefficient).TryFormat(text, out length, provider: CultureInfo.InvariantCulture);
        }
        text[length++] = 'E';
        (bpmExponent + scrollExponent + factorExponent).TryFormat(text[length..], out int exponentLength, provider: CultureInfo.InvariantCulture);
        double speed = double.Parse(text[..(length + exponentLength)], NumberStyles.Float, CultureInfo.InvariantCulture);
        return negative ? -speed : speed;
    }

    private static (ulong Coefficient, int Exponent) GetDecimalParts(double value)
    {
        Span<char> text = stackalloc char[24];
        value.TryFormat(text, out int length, "R", CultureInfo.InvariantCulture);
        int exponentStart = text[..length].IndexOf('E');
        int exponent = exponentStart < 0 ? 0 : int.Parse(text[(exponentStart + 1)..length], CultureInfo.InvariantCulture);
        ReadOnlySpan<char> mantissa = text[..(exponentStart < 0 ? length : exponentStart)];
        int decimalPoint = mantissa.IndexOf('.');
        if (decimalPoint >= 0)
        {
            exponent -= mantissa.Length - decimalPoint - 1;
        }

        ulong coefficient = 0;
        foreach (char digit in mantissa)
        {
            if (digit != '.') { coefficient = coefficient * 10 + (uint)(digit - '0'); }
        }

        return (coefficient, exponent);
    }
}
