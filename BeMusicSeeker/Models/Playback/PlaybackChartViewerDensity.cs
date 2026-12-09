#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using Ribbit.BMS;

namespace BeMusicSeeker.Models;

/// <summary>一秒区間の可視判定始点を鍵と皿・ホイールに分けた件数です。</summary>
internal readonly record struct PlaybackChartViewerDensityCount(int Keys, int Scratches)
{
    /// <summary>グラフの棒を比較するための合計です。</summary>
    internal int Total => Keys + Scratches;
}

/// <summary>採用譜面の秒別密度を疎に保持し、横一画素ごとに最大秒を検索します。</summary>
internal sealed class PlaybackChartViewerDensity
{
    private readonly long[] seconds;
    private readonly PlaybackChartViewerDensityCount[] maximum;
    private readonly int leafCount;

    /// <summary>末端位置はこの索引から推定せず、実際の再生曲長を描画時に受け取ります。</summary>
    internal PlaybackChartViewerDensity(PlaybackDisplayData source, CancellationToken cancellationToken, TimeSpan? duration = null)
    {
        SpeedTimeline = new PlaybackChartViewerSpeedTimeline(source, duration ?? source.Duration, cancellationToken);
        var counts = new SortedDictionary<long, PlaybackChartViewerDensityCount>();
        foreach (PlaybackDisplayNote note in source.Notes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (note.Start.Time < TimeSpan.Zero || note.Kind is PlaybackNoteKind.Invisible or PlaybackNoteKind.Mine
                || source.Lr2Clock?.IsDispatched(note.Start.Time) == false)
            {
                continue;
            }

            long second = note.Start.Time.Ticks / TimeSpan.TicksPerSecond;
            counts.TryGetValue(second, out PlaybackChartViewerDensityCount count);
            counts[second] = PlaybackChartViewerLanes.IsScratch(source.Mode, note.Lane)
                ? count with { Scratches = count.Scratches + 1 }
                : count with { Keys = count.Keys + 1 };
        }

        seconds = new long[counts.Count];
        leafCount = 1;
        while (leafCount < seconds.Length)
        {
            leafCount *= 2;
        }

        maximum = new PlaybackChartViewerDensityCount[2 * leafCount];
        int i = 0;
        foreach ((long second, PlaybackChartViewerDensityCount count) in counts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            seconds[i] = second;
            maximum[leafCount + i] = count;
            i++;
        }

        for (i = leafCount - 1; i > 0; i--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            maximum[i] = EarlierMaximum(maximum[2 * i], maximum[2 * i + 1]);
        }
    }

    /// <summary>採用した再生時計に沿う速度の区間です。</summary>
    internal PlaybackChartViewerSpeedTimeline SpeedTimeline { get; }

    /// <summary>一画素にかかる秒区間のうち合計が最大の内訳を返します。同率なら手前の秒です。</summary>
    internal PlaybackChartViewerDensityCount GetColumn(TimeSpan duration, int column, double widthInPixels)
    {
        if (seconds.Length == 0 || duration <= TimeSpan.Zero || column < 0 || column >= widthInPixels)
        {
            return default;
        }

        // 表示幅の端数は末尾の画素だけに割り当てます。秒と画素の境界が一致する場合は隣の秒を拾いません。
        decimal denominator = (decimal)widthInPixels * TimeSpan.TicksPerSecond;
        long first = (long)decimal.Floor((decimal)duration.Ticks * column / denominator);
        long exclusive = column + 1 >= widthInPixels
            ? duration.Ticks / TimeSpan.TicksPerSecond + 1
            : (long)decimal.Ceiling((decimal)duration.Ticks * (column + 1) / denominator);
        int left = leafCount + FindSecond(first);
        int right = leafCount + FindSecond(exclusive);
        PlaybackChartViewerDensityCount before = default;
        PlaybackChartViewerDensityCount after = default;
        while (left < right)
        {
            if ((left & 1) != 0)
            {
                before = EarlierMaximum(before, maximum[left++]);
            }

            if ((right & 1) != 0)
            {
                after = EarlierMaximum(maximum[--right], after);
            }

            left /= 2;
            right /= 2;
        }

        return EarlierMaximum(before, after);
    }

    private int FindSecond(long second)
    {
        int index = Array.BinarySearch(seconds, second);
        return index >= 0 ? index : ~index;
    }

    private static PlaybackChartViewerDensityCount EarlierMaximum(PlaybackChartViewerDensityCount earlier, PlaybackChartViewerDensityCount later)
        => earlier.Total >= later.Total ? earlier : later;
}
