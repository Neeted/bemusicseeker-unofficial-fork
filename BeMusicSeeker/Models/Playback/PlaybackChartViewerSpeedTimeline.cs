#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Ribbit.BMS;

namespace BeMusicSeeker.Models;

/// <summary>譜面の採用枝と再生時計で使う元BPMです。表示倍率と停止は含めません。</summary>
/// <param name="StartBpm">初期BPMです。LR2風で初期値が0の場合は最初の実採用BPMです。</param>
/// <param name="MainBpm">譜面ビューアが採用するメインBPMです。</param>
/// <param name="MinimumBpm">初期値と実際に使う元BPMのうち最小の正有限値です。</param>
/// <param name="MaximumBpm">初期値と実際に使う元BPMのうち最大の正有限値です。</param>
/// <remarks>該当する正有限値がなければ NaN です。</remarks>
internal readonly record struct PlaybackChartViewerSpeeds(double StartBpm, double MainBpm, double MinimumBpm, double MaximumBpm);

/// <summary>進行に作用する速度が変わる時刻です。速度はBPMと同じ単位で、停止中は0です。</summary>
internal readonly record struct PlaybackChartViewerSpeedChange(TimeSpan Start, double Speed);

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
    /// <summary>速度の変化を曲内時刻順に保持し、元BPMを演奏表示へ提供します。</summary>
    internal PlaybackChartViewerSpeedTimeline(PlaybackDisplayData source, TimeSpan duration, CancellationToken cancellationToken)
    {
        var changes = new List<PlaybackChartViewerSpeedChange>();
        double start = NormalizeBpm(source.InitialBpm);
        double minimum = start;
        double maximum = start;
        IEnumerable<(TimeSpan Time, double Bpm, double Speed)> intervals = source.Lr2Clock is { } clock
            ? EnumerateLr2Intervals(clock)
            : EnumerateStandardIntervals(source, cancellationToken);
        foreach ((TimeSpan time, double bpm, double speed) in intervals)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (time >= duration)
            {
                break;
            }

            double original = NormalizeBpm(bpm);
            if (!double.IsNaN(original))
            {
                minimum = double.IsNaN(minimum) ? original : Math.Min(minimum, original);
                maximum = double.IsNaN(maximum) ? original : Math.Max(maximum, original);
            }

            if (changes.Count == 0 || !changes[^1].Speed.Equals(speed))
            {
                changes.Add(new PlaybackChartViewerSpeedChange(time, speed));
            }
        }

        Speeds = new PlaybackChartViewerSpeeds(start, NormalizeBpm(source.MainBpm), minimum, maximum);
        Changes = changes.AsReadOnly();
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
        if (Changes.Count < 2 || Changes[1].Start >= duration || !(widthInPixels > 0) || usableRows < 0)
        {
            return [];
        }

        int count = 0;
        double minimum = double.PositiveInfinity;
        double maximum = 0;
        while (count < Changes.Count && Changes[count].Start < duration)
        {
            double speed = Changes[count++].Speed;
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
            double speed = Changes[i].Speed;
            if (double.IsNaN(speed) || (speed > 0 && (!double.IsFinite(speed) || double.IsNaN(main))))
            {
                continue;
            }

            PlaybackChartViewerSpeedLineKind kind = speed switch
            {
                <= 0 => PlaybackChartViewerSpeedLineKind.Stopped,
                _ when speed == main => PlaybackChartViewerSpeedLineKind.Main,
                _ when speed == minimum => PlaybackChartViewerSpeedLineKind.Minimum,
                _ when speed == maximum => PlaybackChartViewerSpeedLineKind.Maximum,
                _ => PlaybackChartViewerSpeedLineKind.Other,
            };
            int row = speed <= 0 ? usableRows
                : (int)Math.Round(usableRows * (3 - Math.Clamp(Math.Log2(speed) - mainLog, -3, 3)) / 6, MidpointRounding.AwayFromZero);
            long startTicks = Math.Max(0, Changes[i].Start.Ticks);
            long endTicks = i + 1 < count ? Changes[i + 1].Start.Ticks : duration.Ticks;
            if (endTicks <= startTicks)
            {
                continue;
            }

            // 密度の棒と同じく掛けてから一度だけ割り、列境界を正確に判定します。先に割ると循環小数の丸めで境界の列がずれます。
            // 終端が列境界に一致する場合は次の列へ進めず、始点の列は区間が短くても必ず含めます。
            int first = (int)Math.Min(columns - 1, decimal.Floor(startTicks * width / durationTicks));
            int end = (int)Math.Clamp(decimal.Ceiling(endTicks * width / durationTicks), first + 1, columns);
            if (open.TryGetValue((row, kind), out (int Column, int End) line) && line.End >= first)
            {
                open[(row, kind)] = (line.Column, Math.Max(line.End, end));
                continue;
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

    private static IEnumerable<(TimeSpan Time, double Bpm, double Speed)> EnumerateLr2Intervals(Lr2PlaybackClock clock)
    {
        foreach ((TimeSpan start, double bpm) in clock.EnumerateSpeeds())
        {
            yield return (start, bpm, bpm);
        }
    }

    private static IEnumerable<(TimeSpan Time, double Bpm, double Speed)> EnumerateStandardIntervals(PlaybackDisplayData source, CancellationToken cancellationToken)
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
                foreach ((TimeSpan Time, double Bpm, double Speed) interval in SplitStop(current, next, stopSeconds, bpm, scroll))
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

        foreach ((TimeSpan Time, double Bpm, double Speed) interval in SplitStop(current, TimeSpan.MaxValue, stopSeconds, bpm, scroll))
        {
            yield return interval;
        }
    }

    private static IEnumerable<(TimeSpan Time, double Bpm, double Speed)> SplitStop(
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

        yield return (start, bpm, MultiplyDisplaySpeed(bpm, scroll));
    }

    private static double MultiplyDisplaySpeed(double bpm, double scroll)
    {
        if (scroll == 1 || bpm == 0 || scroll == 0 || !double.IsFinite(bpm) || !double.IsFinite(scroll))
        {
            return bpm * scroll;
        }

        // 入力を識別できる最短の十進表記へ戻し、正確な積を一度だけdoubleへ丸めます。
        // 区間の比較と主・最小・最大の判定に同じ値を使い、近いが異なる速度も残します。
        (ulong bpmCoefficient, int bpmExponent) = GetDecimalParts(Math.Abs(bpm));
        (ulong scrollCoefficient, int scrollExponent) = GetDecimalParts(Math.Abs(scroll));
        UInt128 product = (UInt128)bpmCoefficient * scrollCoefficient;

        // 17桁同士の積と、指数をバッファに収めます。
        Span<char> text = stackalloc char[40];
        product.TryFormat(text, out int length, provider: CultureInfo.InvariantCulture);
        text[length++] = 'E';
        (bpmExponent + scrollExponent).TryFormat(text[length..], out int exponentLength, provider: CultureInfo.InvariantCulture);
        double speed = double.Parse(text[..(length + exponentLength)], NumberStyles.Float, CultureInfo.InvariantCulture);
        return double.IsNegative(bpm) == double.IsNegative(scroll) ? speed : -speed;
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
