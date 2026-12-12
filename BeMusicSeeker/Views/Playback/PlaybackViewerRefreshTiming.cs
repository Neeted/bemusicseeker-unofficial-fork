#nullable enable
using System;

namespace BeMusicSeeker.Views;

/// <summary>統計を共有できる、単一の表示出力に属する再生面の物理配置です。</summary>
internal readonly record struct PlaybackViewerRefreshOutput(nint Monitor, int Left, int Top, int Right, int Bottom,
    int Width, int Height, double ScaleX, double ScaleY);

/// <summary>描画スレッドで、安定して観測できたリフレッシュに限り次の表示時刻を見積もります。</summary>
internal sealed class PlaybackViewerRefreshTiming
{
    private PlaybackViewerRefreshOutput? output;
    private long outputSince;
    private (uint Refresh, long Timestamp)? previous;
    private double previousPeriod;

    /// <summary>遮蔽からの復帰など、直前の出力統計が新しい提示に属さなくなる場合に呼びます。</summary>
    internal void Reset()
    {
        output = null;
        previous = null;
        previousPeriod = 0;
    }

    /// <summary>同じ出力の固有標本から連続する二つの周期を照合し、現在より先の最初のリフレッシュを返します。</summary>
    /// <param name="currentOutput">再生面全体の出力を確定できた場合の物理配置。</param>
    /// <param name="sample">DXGIから取得したリフレッシュ番号と、同じ標本のQPC。</param>
    /// <param name="now">待機と統計読取りを終えた時点のQPC。</param>
    internal long SelectTimestamp(PlaybackViewerRefreshOutput? currentOutput, (uint Refresh, long Timestamp)? sample, long now)
    {
        if (currentOutput is null || currentOutput != output)
        {
            Reset();
            output = currentOutput;
            outputSince = now;
            return now;
        }

        if (sample is not { } sync || sync.Timestamp <= 0 || sync.Timestamp < outputSince || sync.Timestamp > now)
        {
            previous = null;
            previousPeriod = 0;
            return now;
        }

        (uint Refresh, long Timestamp)? last = previous;
        previous = sync;
        long age = now - sync.Timestamp;
        if (previousPeriod > 0 && age > 2 * previousPeriod)
        {
            previous = null;
            previousPeriod = 0;
            return now;
        }
        if (last == sync)
        {
            return now;
        }
        if (last is not { } earlier)
        {
            return now;
        }
        if (sync.Refresh <= earlier.Refresh || sync.Timestamp <= earlier.Timestamp)
        {
            previous = null;
            previousPeriod = 0;
            return now;
        }

        double period = (double)(sync.Timestamp - earlier.Timestamp) / (sync.Refresh - earlier.Refresh);
        double priorPeriod = previousPeriod;
        previousPeriod = period;
        if (age > 2 * period)
        {
            previous = null;
            previousPeriod = 0;
            return now;
        }

        // QPCの丸めと微小な観測差だけを許し、出力の公称Hzを仮定しません。
        if (priorPeriod <= 0 || Math.Abs(priorPeriod - period) > Math.Max(1, period * 0.005))
        {
            return now;
        }

        double stablePeriod = (priorPeriod + period) / 2;
        double lead = (Math.Floor(age / stablePeriod) + 1) * stablePeriod - age;
        return lead > 0 && lead < long.MaxValue - now ? now + (long)Math.Ceiling(lead) : now;
    }
}
