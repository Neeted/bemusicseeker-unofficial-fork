#nullable enable
using System;
using System.Collections.Generic;

namespace Ribbit.BMS;

/// <summary>LR2互換の実時刻から、描画に使う拍と逆走発火後の配送可否を引き出します。</summary>
internal sealed class Lr2PlaybackClock
{
    /// <summary>制御と制御の間、または正のSTOP中の補間区間です。</summary>
    internal readonly record struct Segment(TimeSpan Start, TimeSpan End, double StartBeat, double EndBeat);

    private readonly Segment[] segments;
    private readonly double finalBeat;
    private readonly TimeSpan finalTime;
    private readonly double finalBpm;
    private readonly double reverseBeat;

    /// <summary>負の拡張BPMが最初に発火する実時刻です。負の発火がなければnullです。</summary>
    internal TimeSpan? ReverseTime { get; }

    /// <summary>実時刻が重なるときに譜面順で最初に到達する補間区間を索引化します。</summary>
    internal Lr2PlaybackClock(List<Segment> chartOrder, TimeSpan finalTime, double finalBeat, double finalBpm, TimeSpan? reverseTime)
    {
        var firstReached = new List<Segment>(chartOrder.Count);
        TimeSpan latest = TimeSpan.Zero;
        foreach (Segment segment in chartOrder)
        {
            // 負STOPで時刻が戻っても、それ以前に到達済みの時刻の区間は置き換えません。
            // 各区間は前の区間かSTOPの端点から始まるので、0から最大到達点までは隙間なく覆われます。
            if (segment.End > latest)
            {
                firstReached.Add(segment);
                latest = segment.End;
            }
        }
        segments = [.. firstReached];
        this.finalTime = finalTime;
        this.finalBeat = finalBeat;
        this.finalBpm = finalBpm;
        ReverseTime = reverseTime;
        reverseBeat = reverseTime is TimeSpan time ? GetRawBeatAt(time) : 0;
    }

    /// <summary>逆走基点を含む、それまでに発火する対象を配送します。</summary>
    internal bool IsDispatched(TimeSpan time) => ReverseTime is not TimeSpan reverse || time <= reverse;

    /// <summary>逆走開始後は基点の拍で鏡映します。曲の先頭より前の拍も保持します。</summary>
    internal double GetBeatAt(TimeSpan time)
    {
        double beat = GetRawBeatAt(time);
        return IsDispatched(time) ? beat : reverseBeat - (beat - reverseBeat);
    }

    private double GetRawBeatAt(TimeSpan time)
    {
        if (time <= TimeSpan.Zero)
        {
            return 0;
        }

        int first = 0;
        int last = segments.Length;
        while (first < last)
        {
            int middle = first + (last - first) / 2;
            if (segments[middle].End < time)
            {
                first = middle + 1;
            }
            else
            {
                last = middle;
            }
        }

        if (first == segments.Length)
        {
            // 素材の末尾まで演奏が続くときも、最後の有効BPMで拍を進めます。
            double elapsedMinutes = ((double)time.Ticks - finalTime.Ticks) / TimeSpan.TicksPerMinute;
            return finalBeat + elapsedMinutes * finalBpm;
        }

        Segment segment = segments[first];
        double progress = ((double)time.Ticks - segment.Start.Ticks) / ((double)segment.End.Ticks - segment.Start.Ticks);
        return segment.StartBeat + (segment.EndBeat - segment.StartBeat) * progress;
    }
}
