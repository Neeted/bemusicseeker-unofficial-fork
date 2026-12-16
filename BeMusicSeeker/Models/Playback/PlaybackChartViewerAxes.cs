#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using Ribbit.BMS;

namespace BeMusicSeeker.Models;

/// <summary>同じ時刻に進む複数の拍も、打切りの前後で区別するための時系列キーです。</summary>
internal readonly record struct PlaybackChartViewerKey(TimeSpan Time, double Beat) : IComparable<PlaybackChartViewerKey>
{
    /// <summary>時刻を先に比較し、同時刻では譜面の拍順に並べます。</summary>
    public int CompareTo(PlaybackChartViewerKey other)
    {
        int timeOrder = Time.CompareTo(other.Time);
        return timeOrder != 0 ? timeOrder : Beat.CompareTo(other.Beat);
    }

    /// <summary>曲内時刻に置く範囲の下限です。</summary>
    internal static PlaybackChartViewerKey StartOf(TimeSpan time) => new(time, double.NegativeInfinity);

    /// <summary>曲内時刻をすべて含む範囲の上限です。</summary>
    internal static PlaybackChartViewerKey EndOf(TimeSpan time) => new(time, double.PositiveInfinity);
}

/// <summary>譜面の位置を三軸へ投影するための確定済みの座標です。</summary>
internal readonly record struct PlaybackChartViewerPoint(PlaybackChartViewerKey Key, double Game)
{
    /// <summary>指定された軸の単位に揃えた座標を返します。</summary>
    internal double Coordinate(PlaybackChartViewerMode mode) => mode switch
    {
        PlaybackChartViewerMode.Game => Game,
        PlaybackChartViewerMode.Time => Key.Time.TotalSeconds,
        _ => Key.Beat,
    };
}

/// <summary>STOPとBPMに従う現在拍、およびSCROLLを積分した演奏軸を求めます。</summary>
internal sealed class PlaybackChartViewerAxes
{
    private readonly ClockAnchor[] clock;
    private readonly ScrollAnchor[] scroll;
    private readonly Lr2PlaybackClock? lr2Clock;

    /// <summary>制御は元譜面の拍順で受け取ります。</summary>
    internal PlaybackChartViewerAxes(PlaybackDisplayData source, CancellationToken cancellationToken)
    {
        lr2Clock = source.Lr2Clock;
        if (lr2Clock != null)
        {
            clock = [];
            scroll = [];
            return;
        }

        var clockAnchors = new List<ClockAnchor> { new(0, TimeSpan.Zero, 0, source.InitialBpm) };
        var scrollAnchors = new List<ScrollAnchor> { new(0, 0, 1) };
        foreach (PlaybackDisplayControl control in source.Controls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double beat = control.Position.Beat;
            if (!double.IsFinite(beat))
            {
                continue;
            }

            if (control.Kind == PlaybackDisplayControlKind.Scroll)
            {
                ScrollAnchor previous = scrollAnchors[^1];
                double distance = previous.At(beat);
                var anchor = new ScrollAnchor(beat, distance, control.Value);
                if (previous.Beat == beat)
                {
                    scrollAnchors[^1] = anchor;
                }
                else
                {
                    scrollAnchors.Add(anchor);
                }

                continue;
            }

            ClockAnchor last = clockAnchors[^1];
            bool samePoint = last.Beat == beat && last.Time == control.Position.Time;
            var next = new ClockAnchor(beat, control.Position.Time, samePoint ? last.StopSeconds : 0, last.Bpm);
            next = control.Kind == PlaybackDisplayControlKind.Bpm
                ? next with { Bpm = control.Value }
                : next with { StopSeconds = control.Value };
            if (samePoint)
            {
                clockAnchors[^1] = next;
            }
            else
            {
                clockAnchors.Add(next);
            }
        }

        // BMSの小節境界でのtick切捨てを積み上げず、確定済み時刻へ拍を合わせます。
        int phaseCount = clockAnchors.Count;
        int phaseIndex = 0;
        foreach (PlaybackMeasureLine measure in source.Measures)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!double.IsFinite(measure.Position.Beat))
            {
                continue;
            }

            var key = new PlaybackChartViewerKey(measure.Position.Time, measure.Position.Beat);
            while (phaseIndex + 1 < phaseCount && clockAnchors[phaseIndex + 1].Key.CompareTo(key) <= 0)
            {
                phaseIndex++;
            }

            ClockAnchor phase = clockAnchors[phaseIndex];
            if (phase.Key != key)
            {
                clockAnchors.Add(new ClockAnchor(key.Beat, key.Time, 0, phase.Bpm));
            }
        }

        clock = clockAnchors.ToArray();
        Array.Sort(clock, static (a, b) => a.Key.CompareTo(b.Key));
        scroll = scrollAnchors.ToArray();
    }

    /// <summary>元の時刻・拍を保持して演奏軸の位置を準備します。</summary>
    internal PlaybackChartViewerPoint Project(PlaybackDisplayPoint point)
        => new(new PlaybackChartViewerKey(point.Time, point.Beat), GameAt(point.Beat));

    /// <summary>描画高・DPI・現在の再生倍率から、曲座標を表示へ投影します。</summary>
    internal PlaybackChartViewerProjection At(PlaybackClockFrame playback, double height, double dpi,
        PlaybackChartViewerSettings settings, double referenceBpm)
    {
        TimeSpan position = playback.Position;
        if (!PlaybackChartViewerProjection.HasHeight(height, dpi)) { return default; }
        // 下端からの希望距離は保存したまま、縮小中でも通過距離を1物理画素以上にする。
        double judge = Math.Max(1 / dpi, height - settings.Skin.LiftDip);
        double beat = settings.Mode == PlaybackChartViewerMode.Time && !settings.Skin.Pulses ? double.NaN : BeatAt(position);
        double origin = settings.Mode switch
        {
            PlaybackChartViewerMode.Time => position.TotalSeconds,
            PlaybackChartViewerMode.Beat => beat,
            _ => GameAt(beat),
        };
        double effectiveBpm = referenceBpm * playback.Rate;
        double scale = settings.Mode switch
        {
            PlaybackChartViewerMode.Time => settings.TimePixelsPerSecond / playback.Rate,
            PlaybackChartViewerMode.Beat => settings.BeatPixelsPerBeat,
            _ when double.IsFinite(effectiveBpm) && effectiveBpm > 0 => judge / (effectiveBpm / 60 * (settings.GameTravelMilliseconds / 1000)),
            _ => double.NaN,
        };
        return new PlaybackChartViewerProjection(settings.Mode, height, dpi, judge, origin, scale, settings.Skin.NoteThickness, beat);
    }

    private double BeatAt(TimeSpan position)
    {
        if (lr2Clock != null)
        {
            return lr2Clock.GetBeatAt(position);
        }

        int left = 0;
        int right = clock.Length;
        while (left < right)
        {
            int mid = left + (right - left) / 2;
            if (clock[mid].Time < position)
            {
                left = mid + 1;
            }
            else
            {
                right = mid;
            }
        }

        if (left < clock.Length && clock[left].Time == position)
        {
            return clock[left].Beat;
        }

        ClockAnchor anchor = clock[Math.Max(0, left - 1)];
        double elapsed = (position - anchor.Time).TotalSeconds;
        if (elapsed <= 0 || elapsed <= anchor.StopSeconds)
        {
            return anchor.Beat;
        }

        double moving = elapsed - anchor.StopSeconds;
        if (left < clock.Length)
        {
            ClockAnchor next = clock[left];
            double travel = (next.Time - anchor.Time).TotalSeconds - anchor.StopSeconds;
            if (travel > 0)
            {
                return anchor.Beat + (next.Beat - anchor.Beat) * (moving / travel);
            }
        }

        return double.IsFinite(anchor.Bpm) && anchor.Bpm > 0 ? anchor.Beat + moving * (anchor.Bpm / 60) : double.NaN;
    }

    private double GameAt(double beat)
    {
        if (!double.IsFinite(beat))
        {
            return double.NaN;
        }

        if (lr2Clock != null)
        {
            return beat;
        }

        int left = 0;
        int right = scroll.Length;
        while (left < right)
        {
            int mid = left + (right - left) / 2;
            if (scroll[mid].Beat <= beat)
            {
                left = mid + 1;
            }
            else
            {
                right = mid;
            }
        }

        return scroll[Math.Max(0, left - 1)].At(beat);
    }

    private readonly record struct ClockAnchor(double Beat, TimeSpan Time, double StopSeconds, double Bpm)
    {
        internal PlaybackChartViewerKey Key => new(Time, Beat);
    }

    private readonly record struct ScrollAnchor(double Beat, double Distance, double Multiplier)
    {
        internal double At(double beat) => beat == Beat ? Distance : Distance + (beat - Beat) * Multiplier;
    }
}

/// <summary>軸の単位とDIPを変換し、画素をまとめるときだけ物理画素行を使います。</summary>
internal readonly record struct PlaybackChartViewerProjection(
    PlaybackChartViewerMode Mode, double Height, double Dpi, double Judge, double Origin, double Scale, double HeadThickness, double Beat)
{
    /// <summary>レーン内に判定位置までの距離を1物理画素以上確保できるかを返します。</summary>
    internal static bool HasHeight(double height, double dpi) =>
        dpi > 0 && double.IsFinite(height * dpi) && height * dpi >= 1;

    /// <summary>現在位置と縦方向の尺度を有限値で確定できるかを返します。</summary>
    internal bool IsValid => double.IsFinite(Origin) && double.IsFinite(Scale) && Scale > 0;

    /// <summary>譜面座標を下向きのY座標へ変換します。</summary>
    internal double Y(double coordinate) => Judge - (coordinate - Origin) * Scale;

    /// <summary>下向きのY座標を正方向の譜面座標へ変換します。</summary>
    internal double Coordinate(double y) => Origin + (Judge - y) / Scale;

    /// <summary>描画位置以下のDIPに対応する物理画素行です。</summary>
    internal int Row(double y)
    {
        int row = (int)Math.Floor(y * Dpi);
        return y == Judge ? Math.Max(1, row) : row;
    }
}
