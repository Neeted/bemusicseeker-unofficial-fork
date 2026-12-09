#nullable enable
using System;

namespace Ribbit.BMS;

/// <summary>一回の描画で使う曲内位置・シーク世代と、その位置までに確定した再生倍率です。</summary>
internal readonly record struct PlaybackClockFrame(TimeSpan Position, long Revision, PlaybackRateTimeline Rates)
{
    /// <summary>時計を持たない描画に使う、等速での曲内位置です。</summary>
    internal PlaybackClockFrame(TimeSpan position) : this(position, 0, new PlaybackRateTimeline(1)) { }

    /// <summary>現在または一時停止から再開するときに使う再生倍率です。</summary>
    internal double Rate => Rates.Rate;

    /// <summary>指定曲内時刻からの進行実秒を返します。一時停止中の時間は含みません。</summary>
    internal double AgeSince(TimeSpan time) => Rates.ElapsedSeconds(time.Ticks, Position.Ticks);
}

/// <summary>一つのシーク世代の倍率区間を、曲内tickから進行実時間へ引ける形で保持します。</summary>
internal readonly record struct PlaybackRateTimeline
{
    private readonly RateChange current;
    private readonly RateChange[]? history;
    private readonly int count;

    /// <summary>世代の開始点より前も、到着時点の倍率を使います。</summary>
    internal PlaybackRateTimeline(double rate) : this(new RateChange(0, 0, rate), null, 0) { }

    private PlaybackRateTimeline(RateChange current, RateChange[]? history, int count)
    {
        this.current = current;
        this.history = history;
        this.count = count;
    }

    /// <summary>現在の区間の倍率を、過去の区間を検索せずに返します。</summary>
    internal double Rate => current.Rate;

    /// <summary>制御ロックの所有者が、新倍率を指定曲内位置から公開します。</summary>
    internal PlaybackRateTimeline ChangeAt(double positionTicks, double rate)
    {
        if (positionTicks == current.PositionTicks)
        {
            return new PlaybackRateTimeline(current with { Rate = rate }, history, count);
        }

        // 公開済みの配列の範囲には書き込まず、過去のフレームも同じ範囲を参照できます。
        // 同位置での連続変更は現在区間の差し替えだけなので、履歴は増えません。
        RateChange[]? previous = history;
        if (previous is null || previous.Length == count)
        {
            Array.Resize(ref previous, count == 0 ? 4 : count * 2);
        }
        previous[count] = current;
        return new PlaybackRateTimeline(new RateChange(positionTicks, current.ElapsedAt(positionTicks), rate), previous, count + 1);
    }

    /// <summary>現在位置と指定された過去の曲内時刻の差を、進行実秒で返します。</summary>
    internal double ElapsedSeconds(long startTicks, long endTicks)
    {
        if (startTicks >= current.PositionTicks || history is not { } previous)
        {
            return (endTicks - startTicks) / current.Rate / TimeSpan.TicksPerSecond;
        }

        int left = 0;
        int right = count;
        while (left < right)
        {
            int middle = left + (right - left) / 2;
            if (previous[middle].PositionTicks <= startTicks)
            {
                left = middle + 1;
            }
            else
            {
                right = middle;
            }
        }

        RateChange start = previous[System.Math.Max(0, left - 1)];
        return (current.ElapsedAt(endTicks) - start.ElapsedAt(startTicks)) / TimeSpan.TicksPerSecond;
    }

    private readonly record struct RateChange(double PositionTicks, double ElapsedTicks, double Rate)
    {
        internal double ElapsedAt(double positionTicks) => ElapsedTicks + (positionTicks - PositionTicks) / Rate;
    }
}
