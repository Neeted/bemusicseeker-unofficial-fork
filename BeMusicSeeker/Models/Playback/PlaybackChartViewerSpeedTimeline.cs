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
