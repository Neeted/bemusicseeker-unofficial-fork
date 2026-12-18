#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using Ribbit.BMS;
using Distance = BeMusicSeeker.Models.PlaybackChartViewerDistance;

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

/// <summary>大きなSCROLL積算値の直後でも微小な拍差を失わないよう、加算の残差を差し引くまで保持する座標です。</summary>
internal readonly record struct PlaybackChartViewerDistance(double Value, double Residual = 0) : IComparable<Distance>
{
    /// <summary>拍・時間などの単独の座標を、残差なしで受け取ります。</summary>
    public static implicit operator Distance(double value) => new(value);

    /// <summary>物理画素への投影前に、残差も含めた順序で比較します。</summary>
    public int CompareTo(Distance other)
    {
        int order = Value.CompareTo(other.Value);
        return order == 0 ? Residual.CompareTo(other.Residual) : order;
    }

    /// <summary>同じ積算の起点を持つ二点間の符号付き距離です。</summary>
    internal double From(Distance origin) => (Value - origin.Value) + (Residual - origin.Residual);

    /// <summary>加算の丸め誤差をTwoSumで取り出し、主値と残差の順序を正規化します。</summary>
    internal Distance Offset(double delta)
    {
        double sum = Value + delta;
        if (!double.IsFinite(sum))
        {
            return sum;
        }

        double added = sum - Value;
        double error = ((Value - (sum - added)) + (delta - added)) + Residual;
        double value = sum + error;
        return new Distance(value, (sum - value) + error);
    }
}

/// <summary>譜面の位置を三軸へ投影するための確定済みの座標です。</summary>
internal readonly record struct PlaybackChartViewerPoint(PlaybackChartViewerKey Key, Distance Game)
{
    /// <summary>指定された軸の単位に揃えた座標を返します。</summary>
    internal Distance Coordinate(PlaybackChartViewerMode mode) => mode switch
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
    private readonly bool isBms;
    private readonly bool isPms;
    private readonly bool supportsDrawStyle;

    /// <summary>制御は元譜面の拍順で受け取ります。</summary>
    internal PlaybackChartViewerAxes(PlaybackDisplayData source, CancellationToken cancellationToken)
    {
        isBms = source.IsBms;
        isPms = PlaybackChartViewerPlacement.IsPms(source.Mode);
        supportsDrawStyle = source.SupportsDrawStyle;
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
                Distance distance = previous.At(beat, supportsDrawStyle);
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

    /// <summary>実高とリフトから判定線とカバー下端を決め、演奏時だけ露出距離と選択方式の現在倍率を投影に使います。</summary>
    internal PlaybackChartViewerProjection At(PlaybackClockFrame playback, double height, double dpi,
        PlaybackChartViewerSettings settings, double referenceBpm, PlaybackChartViewerSpeedTimeline timeline)
    {
        TimeSpan position = playback.Position;
        if (!PlaybackChartViewerProjection.HasHeight(height, dpi)) { return default; }
        double judge = PlaybackChartViewerProjection.JudgePosition(settings, isPms, height, dpi);
        double beat = settings.Mode == PlaybackChartViewerMode.Time && !settings.Skin.Pulses ? double.NaN : BeatAt(position);
        bool game = settings.Mode == PlaybackChartViewerMode.Game;
        double coverEnd = game && isBms ? judge * (settings.Skin.CoverPermille / 1000d) : 0;
        PlaybackChartViewerDrawStyle? style = game && supportsDrawStyle ? settings.DrawStyle : null;
        Distance origin = settings.Mode switch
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
            _ when coverEnd == judge => 0,
            _ when double.IsFinite(effectiveBpm) && effectiveBpm > 0 => (judge - coverEnd) / (effectiveBpm / 60 * (settings.GameTravelMilliseconds / 1000)),
            _ => double.NaN,
        };
        bool interpolating = false;
        double speed = style.HasValue ? timeline.FactorAt(position, out interpolating) : 1;
        return new PlaybackChartViewerProjection(settings.Mode, height, dpi, judge, origin, scale, settings.Skin.NoteThickness, beat,
            style, coverEnd, speed, interpolating);
    }

    /// <summary>整数tickでSCROLLが移動・衝突するBMSだけ、BMZ用の系列を初回選択時に作ります。拍時計と音声は共有します。</summary>
    internal static Lazy<PlaybackDisplayData>? BmzVariant(PlaybackDisplayData source, PlaybackChartViewerAxes? axes, CancellationToken cancellationToken)
    {
        if (!source.SupportsDrawStyle)
        {
            return null;
        }

        PlaybackDisplayPoint Rounded(PlaybackDisplayPoint point, int index)
        {
            if (source.BmzScrollPositions.Count != 0)
            {
                return source.BmzScrollPositions[index];
            }

            // 元の分数時計を持たない合成入力だけ、表示用の拍時計から時刻を補います。
            double beat = Math.Floor(point.Beat * 960) / 960;
            if (beat == point.Beat)
            {
                return point;
            }
            axes ??= new PlaybackChartViewerAxes(source, CancellationToken.None);
            return new PlaybackDisplayPoint(beat, axes.TimeAt(beat));
        }

        double previous = double.NaN;
        int ordinal = 0;
        foreach (PlaybackDisplayControl control in source.Controls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (control.Kind != PlaybackDisplayControlKind.Scroll)
            {
                continue;
            }
            double beat = control.Position.Beat;
            if (beat == previous || control.Position != Rounded(control.Position, ordinal++))
            {
                return new Lazy<PlaybackDisplayData>(Create);
            }
            previous = beat;
        }
        return null;

        PlaybackDisplayData Create()
        {
            var scrolls = new List<PlaybackDisplayControl>();
            int index = 0;
            foreach (PlaybackDisplayControl control in source.Controls)
            {
                if (control.Kind != PlaybackDisplayControlKind.Scroll)
                {
                    continue;
                }
                PlaybackDisplayControl rounded = control with { Position = Rounded(control.Position, index++) };
                if (scrolls.Count > 0 && scrolls[^1].Position.Beat == rounded.Position.Beat)
                {
                    scrolls[^1] = rounded;
                }
                else
                {
                    scrolls.Add(rounded);
                }
            }

            // 元のBPMとSTOPの並びを変えず、同拍の制御の後ろに丸めたSCROLLを置きます。
            var controls = new List<PlaybackDisplayControl>(source.Controls.Count);
            index = 0;
            foreach (PlaybackDisplayControl control in source.Controls)
            {
                if (control.Kind == PlaybackDisplayControlKind.Scroll)
                {
                    continue;
                }
                while (index < scrolls.Count && scrolls[index].Position.Beat < control.Position.Beat)
                {
                    controls.Add(scrolls[index++]);
                }
                controls.Add(control);
            }
            while (index < scrolls.Count)
            {
                controls.Add(scrolls[index++]);
            }
            return source with { Controls = controls.AsReadOnly(), BmzScrollPositions = [] };
        }
    }

    // 合成入力のBMZ用に、同拍のSTOPは始まる前、異なる拍へ進む場合だけ停止時間を含めます。
    private TimeSpan TimeAt(double beat)
    {
        int left = 0;
        int right = clock.Length;
        while (left < right)
        {
            int mid = left + (right - left) / 2;
            if (clock[mid].Beat <= beat)
            {
                left = mid + 1;
            }
            else
            {
                right = mid;
            }
        }

        ClockAnchor anchor = clock[Math.Max(0, left - 1)];
        if (anchor.Beat == beat)
        {
            return anchor.Time;
        }
        double seconds = anchor.StopSeconds + (beat - anchor.Beat) * (60 / anchor.Bpm);
        return anchor.Time + TimeSpan.FromSeconds(seconds);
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

    private Distance GameAt(double beat)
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

        return scroll[Math.Max(0, left - 1)].At(beat, supportsDrawStyle);
    }

    private readonly record struct ClockAnchor(double Beat, TimeSpan Time, double StopSeconds, double Bpm)
    {
        internal PlaybackChartViewerKey Key => new(Time, Beat);
    }

    private readonly record struct ScrollAnchor(double Beat, Distance Distance, double Multiplier)
    {
        /// <summary>区間左端の倍率で進みます。bmsonでは従来の丸めを保ちます。</summary>
        internal Distance At(double beat, bool compensated)
        {
            double delta = (beat - Beat) * Multiplier;
            return compensated ? Distance.Offset(delta) : Distance.Value + delta;
        }
    }
}

/// <summary>軸の単位とDIPを変換し、画素をまとめるときだけ物理画素行を使います。</summary>
internal readonly record struct PlaybackChartViewerProjection(
    PlaybackChartViewerMode Mode, double Height, double Dpi, double Judge, Distance Origin, double BaseScale, double HeadThickness, double Beat,
    PlaybackChartViewerDrawStyle? DrawStyle, double CoverEnd, double Speed, bool Interpolating)
{
    /// <summary>レーン内に判定位置までの距離を1物理画素以上確保できるかを返します。</summary>
    internal static bool HasHeight(double height, double dpi) =>
        dpi > 0 && double.IsFinite(height * dpi) && height * dpi >= 1;

    /// <summary>白枠の下端からリフトを取り、全閉時のカバーと投影で共通の判定位置を1物理画素以上確保します。</summary>
    internal static double JudgePosition(PlaybackChartViewerSettings settings, bool isPms, double height, double dpi)
    {
        double border = settings.Mode == PlaybackChartViewerMode.Game && !isPms ? settings.Skin.LaneLineThickness : 0;
        return Math.Max(1 / dpi, height - settings.Skin.LiftDip - border);
    }

    /// <summary>カバーが判定線まで達し、中央だけを非表示にする状態です。横の短線・注記と演出は残します。</summary>
    internal bool IsFullyCovered => Judge > 0 && CoverEnd == Judge;

    /// <summary>SPの反転・停止と全閉を含めた実効尺度です。</summary>
    internal double Scale => Speed == 0 ? 0 : BaseScale * Speed;

    /// <summary>正の基準尺度または全閉で投影できます。SPの0と負は有効です。</summary>
    internal bool IsValid => IsFullyCovered || (DrawStyle.HasValue && Speed == 0)
        || (double.IsFinite(Origin.Value) && double.IsFinite(BaseScale) && BaseScale > 0);

    /// <summary>譜面座標を下向きのY座標へ変換します。</summary>
    internal double Y(Distance coordinate)
    {
        if (Scale == 0)
        {
            return Judge;
        }

        double distance = coordinate.From(Origin);
        return Judge - (double.IsFinite(Scale) ? distance * Scale : distance * Speed * BaseScale);
    }

    /// <summary>時間・拍や従来の正の単調軸の検索用に、DIPを譜面座標へ戻します。</summary>
    internal double Coordinate(double y) => Origin.Value + (Judge - y) / Scale;

    /// <summary>描画位置以下のDIPに対応する物理画素行です。</summary>
    internal int Row(double y)
    {
        int row = (int)Math.Floor(y * Dpi);
        return y == Judge ? Math.Max(1, row) : row;
    }
}
