#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using Ribbit.BMS;

namespace BeMusicSeeker.Models;

/// <summary>拍表示で小節線の間に置く補助線です。</summary>
internal readonly record struct PlaybackChartViewerGridLine(double Y, bool IsBeat);

/// <summary>レーンのキービーム、通常ボム、保持ボムが再生された進行実秒です。描かない演出は正の無限大です。</summary>
internal readonly record struct PlaybackChartViewerEffectAt(int Lane, double PressAge, double HitAge, double HeldBombAge, bool IsHeld)
{
    /// <summary>タップなど保持のない入力でキービームが見える秒数です。</summary>
    internal const double TransientPressSeconds = 0.12;

    /// <summary>ボムが見える秒数です。</summary>
    internal const double BombSeconds = 0.25;

    /// <summary>ninth のボムが見える秒数です。</summary>
    internal const double NinthBombSeconds = 0.15;
}

/// <summary>判定群の最新打点からの進行実秒と、この時点で表示する共通コンボ値です。</summary>
internal readonly record struct PlaybackChartViewerJudgmentAt(int Group, double Age, long? Combo)
{
    /// <summary>判定文字と数字が見える秒数です。</summary>
    internal const double VisibleSeconds = 0.5;
}

/// <summary>
/// 描画に使う作業領域です。譜面索引や曲内時計の状態は所有しません。
/// 各一覧は描画ごとに作り直し、注記の配置だけは同じ条件の間、描画をまたいで使い回します。
/// </summary>
internal sealed class PlaybackChartViewerFrame
{
    /// <summary>現在の描画に適用する設定です。</summary>
    internal PlaybackChartViewerSettings Settings { get; private set; } = PlaybackChartViewerSettings.Default;

    /// <summary>現在の描画の判定位置と座標変換です。</summary>
    internal PlaybackChartViewerProjection Projection { get; private set; }

    /// <summary>小節線、注記、ノーツ頭です。</summary>
    internal List<PlaybackChartViewerMarkAt> Marks { get; } = [];

    /// <summary>視野と交わるLN胴です。</summary>
    internal List<PlaybackChartViewerBody> Bodies { get; } = [];

    /// <summary>拍軸の補助線です。</summary>
    internal List<PlaybackChartViewerGridLine> Grid { get; } = [];

    /// <summary>保持中のLNのうち、各レーンで最後に始まったLNの胴と頭の範囲です。</summary>
    internal List<PlaybackChartViewerBody> HeldLongs { get; } = [];

    /// <summary>演奏軸で現在表示する押下・判定の経過時間です。</summary>
    internal List<PlaybackChartViewerEffectAt> Effects { get; } = [];

    /// <summary>演奏軸で表示する各群の判定です。</summary>
    internal List<PlaybackChartViewerJudgmentAt> Judgments { get; } = [];

    /// <summary>間引いた後に画面内へ描く注記の行です。</summary>
    internal List<PlaybackChartViewerAnnotationAt> Annotations { get; } = [];

    /// <summary>
    /// 譜面の先頭から詰めた注記の配置です。表示索引・表示方式・尺度・表示設定が変わるまで、<see cref="Reset"/> をまたいで使い回します。
    /// </summary>
    internal PlaybackChartViewerAnnotationLayout? AnnotationLayout { get; set; }

    /// <summary>グローを描く場合の、小節頭を起点とする現在の拍内位相です。</summary>
    internal double? GlowPhase { get; set; }

    private readonly Dictionary<(int Lane, PlaybackChartViewerMarkKind Kind, int Row), int> markIndices = [];

    /// <summary>同じレーン・種別の点を各物理画素行へ一度だけ登録し、画面端に掛かるPMS Defaultの頭を残します。</summary>
    internal void AddMark(PlaybackChartViewerMarkAt mark, bool pmsBands = false)
    {
        (int Lane, PlaybackChartViewerMarkKind Kind, int) key = (mark.Lane, mark.Kind, Projection.Row(mark.Y));
        if (markIndices.TryAdd(key, Marks.Count))
        {
            Marks.Add(mark);
        }
        else if (pmsBands)
        {
            int index = markIndices[key];
            double previousY = Marks[index].Y;
            if (previousY < 0 && mark.Y > previousY || previousY > Projection.Height && mark.Y < previousY)
            {
                // 演奏の区間やCN・HCNの始端と終端をまたいでも、最初の描画順を保ちます。
                Marks[index] = mark;
            }
        }
    }

    /// <summary>一レーンのLN胴を合成する作業領域です。</summary>
    internal List<PlaybackChartViewerBody> BodyScratch { get; } = [];

    /// <summary>同じバッファを最新の描画だけに使います。</summary>
    internal void Reset(PlaybackChartViewerSettings settings, PlaybackChartViewerProjection projection)
    {
        Settings = settings;
        Projection = projection;
        Marks.Clear();
        Bodies.Clear();
        Grid.Clear();
        markIndices.Clear();
        HeldLongs.Clear();
        Effects.Clear();
        Judgments.Clear();
        Annotations.Clear();
        GlowPhase = null;
    }
}

/// <summary>採用済みの譜面から作る変更不能な表示索引です。表示方式や設定の切替では作り直しません。</summary>
internal sealed partial class PlaybackChartViewerData
{
    /// <summary>基準BPMのOFFで使う固定BPMです。</summary>
    /// <remarks>LR2が緑数字固定で `150 / 基準BPM` を速度倍率とし、固定しない場合を倍率1とする扱いに合わせます。</remarks>
    internal const double FixedReferenceBpm = 150;

    private readonly PlaybackChartViewerAxes axes;
    private readonly TimeSpan? reverseTime;
    private readonly PlaybackChartViewerGameCutoff cutoff;
    private readonly PlaybackChartViewerPointIndex[] points;
    private readonly LaneNotes[] lanes;
    private readonly double[] gridStarts;
    private readonly double[] gridEnds;
    private readonly double[] measureBeats;

    /// <summary>再生側から得た譜面だけを使用し、準備中の曲替えに伴う取消を受けます。</summary>
    internal PlaybackChartViewerData(PlaybackDisplayData source, CancellationToken cancellationToken = default, TimeSpan? duration = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LaneMode = source.Mode;
        reverseTime = source.Lr2Clock?.ReverseTime;
        Density = new PlaybackChartViewerDensity(source, cancellationToken, duration ?? source.Duration);
        axes = new PlaybackChartViewerAxes(source, cancellationToken);
        var timeline = new List<PlaybackChartViewerPoint>(source.Notes.Count);
        var markGroups = new Dictionary<(int Lane, PlaybackChartViewerMarkKind Kind), List<PlaybackChartViewerMark>>();
        var laneGroups = new Dictionary<int, (List<TimeSpan> Presses, List<TimeSpan> Hits, List<PlaybackChartViewerLong> Longs)>();

        var starts = new List<double>();
        var ends = new List<double>();
        var measureStarts = new List<double>();
        double previousMeasure = double.NaN;
        foreach (PlaybackMeasureLine measure in source.Measures)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AddMark(0, PlaybackChartViewerMarkKind.Measure, axes.Project(measure.Position), measure.Number);
            double beat = measure.Position.Beat;
            if (double.IsFinite(beat))
            {
                if (beat - previousMeasure > 0.25)
                {
                    starts.Add(previousMeasure);
                    ends.Add(beat);
                }

                measureStarts.Add(beat);
                previousMeasure = beat;
            }
        }

        if (double.IsFinite(previousMeasure))
        {
            starts.Add(previousMeasure);
            ends.Add(double.PositiveInfinity);
        }

        measureBeats = measureStarts.ToArray();
        gridStarts = starts.ToArray();
        gridEnds = ends.ToArray();
        foreach (PlaybackDisplayControl control in source.Controls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PlaybackChartViewerMarkKind kind = control.Kind switch
            {
                PlaybackDisplayControlKind.Bpm => PlaybackChartViewerMarkKind.Bpm,
                PlaybackDisplayControlKind.Stop => PlaybackChartViewerMarkKind.Stop,
                _ => PlaybackChartViewerMarkKind.Scroll,
            };
            AddMark(0, kind, axes.Project(control.Position), control.Value);
        }

        foreach (PlaybackDisplayNote note in source.Notes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PlaybackChartViewerMarkKind kind = note.Kind switch
            {
                PlaybackNoteKind.Normal => PlaybackChartViewerMarkKind.Normal,
                PlaybackNoteKind.Mine => PlaybackChartViewerMarkKind.Mine,
                PlaybackNoteKind.Invisible => PlaybackChartViewerMarkKind.Invisible,
                PlaybackNoteKind.Charge => PlaybackChartViewerMarkKind.Charge,
                PlaybackNoteKind.HellCharge => PlaybackChartViewerMarkKind.HellCharge,
                _ => PlaybackChartViewerMarkKind.Long,
            };
            PlaybackChartViewerPoint head = axes.Project(note.Start);
            AddMark(note.Lane, kind, head);
            if (kind >= PlaybackChartViewerMarkKind.Mine)
            {
                continue;
            }

            if (!laneGroups.TryGetValue(note.Lane, out (List<TimeSpan> Presses, List<TimeSpan> Hits, List<PlaybackChartViewerLong> Longs) group))
            {
                group = ([], [], []);
                laneGroups.Add(note.Lane, group);
            }

            bool hasEnd = kind != PlaybackChartViewerMarkKind.Normal && note.Start != note.End;
            if (source.Lr2Clock?.IsDispatched(note.Start.Time) != false)
            {
                if (!hasEnd || note.End.Time <= note.Start.Time)
                {
                    group.Presses.Add(note.Start.Time);
                }
                if (kind != PlaybackChartViewerMarkKind.Long)
                {
                    group.Hits.Add(note.Start.Time);
                }
            }

            if (!hasEnd)
            {
                continue;
            }

            PlaybackChartViewerPoint tail = axes.Project(note.End);
            if (source.Lr2Clock?.IsDispatched(note.End.Time) != false)
            {
                group.Hits.Add(note.End.Time);
            }
            switch (kind)
            {
                case PlaybackChartViewerMarkKind.Charge:
                    AddMark(note.Lane, PlaybackChartViewerMarkKind.ChargeEnd, tail);
                    break;
                case PlaybackChartViewerMarkKind.HellCharge:
                    AddMark(note.Lane, PlaybackChartViewerMarkKind.HellChargeEnd, tail);
                    break;
                default:
                    // 通常LNの終端は頭を描かなくても、演奏軸の探索を打ち切る点には含めます。
                    timeline.Add(tail);
                    break;
            }

            group.Longs.Add(new PlaybackChartViewerLong(head, tail, kind));
        }

        lanes = new LaneNotes[laneGroups.Count];
        int laneIndex = 0;
        foreach ((int lane, (List<TimeSpan> Presses, List<TimeSpan> Hits, List<PlaybackChartViewerLong> Longs) group) in laneGroups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TimeSpan[] presses = group.Presses.ToArray();
            TimeSpan[] hits = group.Hits.ToArray();
            Array.Sort(presses);
            Array.Sort(hits);
            PlaybackChartViewerLongIndex? longIndex = group.Longs.Count == 0
                ? null : new PlaybackChartViewerLongIndex(lane, group.Longs, source.Lr2Clock != null, cancellationToken);
            lanes[laneIndex++] = new LaneNotes(lane, presses, hits, longIndex);
        }

        cutoff = new PlaybackChartViewerGameCutoff(timeline, cancellationToken);
        points = new PlaybackChartViewerPointIndex[markGroups.Count];
        int i = 0;
        foreach (((int lane, PlaybackChartViewerMarkKind kind), List<PlaybackChartViewerMark> group) in markGroups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var index = new PlaybackChartViewerPointIndex(lane, kind, group, cancellationToken);
            points[i++] = index;
            switch (kind)
            {
                case PlaybackChartViewerMarkKind.Measure:
                    measureIndex = index;
                    break;
                case PlaybackChartViewerMarkKind.Scroll:
                    scrollIndex = index;
                    break;
                case PlaybackChartViewerMarkKind.Stop:
                    stopIndex = index;
                    break;
                case PlaybackChartViewerMarkKind.Bpm:
                    bpmIndex = index;
                    break;
            }
        }

        void AddMark(int lane, PlaybackChartViewerMarkKind kind, PlaybackChartViewerPoint point, double value = 0)
        {
            timeline.Add(point);
            if (!markGroups.TryGetValue((lane, kind), out List<PlaybackChartViewerMark>? group))
            {
                group = [];
                markGroups.Add((lane, kind), group);
            }

            group.Add(new PlaybackChartViewerMark(point, value));
        }
    }

    /// <summary>レーンを地図化できない場合は、パネルが説明文を表示できます。</summary>
    internal bool IsSupported => LaneMode != PlaybackLaneMode.Unsupported;

    /// <summary>描画面が採用する物理入力の配置です。</summary>
    internal PlaybackLaneMode LaneMode { get; }

    /// <summary>秒別密度です。グラフの横軸は再生の曲長に従います。</summary>
    internal PlaybackChartViewerDensity Density { get; }

    /// <summary>演奏の基準表示に使う、採用譜面の元BPMです。</summary>
    internal PlaybackChartViewerSpeeds Speeds => Density.SpeedTimeline.Speeds;

    /// <summary>単独の描画用に、指定曲内時刻を等速で投影します。</summary>
    internal void Collect(TimeSpan position, double height, double dpi, PlaybackChartViewerSettings settings,
        PlaybackChartViewerFrame frame, PlaybackChartViewerLanes? layout = null) =>
        Collect(new PlaybackClockFrame(position), height, dpi, settings, frame, layout);

    /// <summary>同じ再生時計から投影と演出を集めます。判定の群と同時打点の順序には描画時の実配置を使います。</summary>
    internal void Collect(PlaybackClockFrame playback, double height, double dpi, PlaybackChartViewerSettings settings,
        PlaybackChartViewerFrame frame, PlaybackChartViewerLanes? layout = null)
    {
        TimeSpan position = playback.Position;
        double referenceBpm = settings.ReferenceBpm switch
        {
            PlaybackChartViewerReferenceBpm.Start => Speeds.StartBpm,
            PlaybackChartViewerReferenceBpm.Maximum => Speeds.MaximumBpm,
            PlaybackChartViewerReferenceBpm.Minimum => Speeds.MinimumBpm,
            PlaybackChartViewerReferenceBpm.Off => FixedReferenceBpm,
            _ => Speeds.MainBpm,
        };
        PlaybackChartViewerProjection view = axes.At(playback, height, dpi, settings, referenceBpm);
        frame.Reset(settings, view);
        if (!IsSupported || !view.IsValid || height <= 0)
        {
            return;
        }

        // 逆走中も未到達の配置を保持し、判定線の拍だけを逆向きに動かします。
        PlaybackChartViewerKey start = reverseTime is TimeSpan reverse && position > reverse
            ? PlaybackChartViewerKey.EndOf(reverse)
            : PlaybackChartViewerKey.StartOf(position);
        PlaybackChartViewerKey upper = view.Mode == PlaybackChartViewerMode.Game
            ? cutoff.Find(start, view.Coordinate(-view.HeadThickness - 24))
            : PlaybackChartViewerGameCutoff.NoCutoff;

        bool gameMode = view.Mode == PlaybackChartViewerMode.Game;
        bool showBeam = gameMode && settings.ShowKeyBeam;
        bool showHeld = gameMode && settings.HighlightHeldLong;
        bool showBomb = gameMode && settings.ShowHitExplosion;
        bool showHeldBomb = showBomb && settings.HeldLongExplosionSkin == PlaybackChartViewerHeldLongExplosionSkin.SmogStar;
        double bombDuration = settings.HitExplosionSkin == PlaybackChartViewerHitExplosionSkin.Ninth
            ? PlaybackChartViewerEffectAt.NinthBombSeconds : PlaybackChartViewerEffectAt.BombSeconds;
        PlaybackChartViewerLanes? judgmentLayout = gameMode && settings.ShowJudgmentText ? layout : null;
        Span<JudgedHit> latestHits = stackalloc JudgedHit[judgmentLayout?.JudgmentGroups.Count ?? 0];
        latestHits.Clear();
        if (gameMode && settings.ShowHitGlow)
        {
            int measure = LatestIndex(measureBeats, view.Beat);
            double offset = view.Beat - (measure >= 0 ? measureBeats[measure] : 0);
            frame.GlowPhase = offset - Math.Floor(offset);
        }

        foreach (LaneNotes lane in lanes)
        {
            PlaybackChartViewerLong? held = null;
            if (lane.LongIndex is { } index)
            {
                index.Collect(view, start, upper, frame);
                if (showHeld || showBeam || showHeldBomb)
                {
                    held = index.FindHeldLong(position, reverseTime);
                }
            }

            if (showHeld && held is { } note)
            {
                double endY = note.End.Key.CompareTo(upper) >= 0 ? 0 : view.Y(note.End.Game);
                double top = double.IsFinite(endY) ? Math.Clamp(endY, 0, view.Judge) : view.Judge;
                frame.HeldLongs.Add(new PlaybackChartViewerBody(lane.Lane, top, view.Judge));
            }

            int pressIndex = showBeam ? LatestIndex(lane.Presses, position) : -1;
            double press = pressIndex >= 0 ? playback.AgeSince(lane.Presses[pressIndex]) : double.PositiveInfinity;
            if (press >= PlaybackChartViewerEffectAt.TransientPressSeconds)
            {
                press = double.PositiveInfinity;
            }

            // 同じレーンに複数の押下があれば、描画時間内の最後の押下を使います。
            double heldAge = (showBeam || showHeldBomb) && held is { } active
                ? playback.AgeSince(active.Start.Key.Time) : double.PositiveInfinity;
            bool isHeld = showBeam && double.IsFinite(heldAge) && heldAge <= press;
            bool hasHeldBomb = showHeldBomb && double.IsFinite(heldAge);
            int hitIndex = (showBomb && !hasHeldBomb) || judgmentLayout != null ? LatestIndex(lane.Hits, position) : -1;
            double hitAge = hitIndex >= 0 ? playback.AgeSince(lane.Hits[hitIndex]) : double.PositiveInfinity;
            bool hasHitBomb = showBomb && !hasHeldBomb && hitAge < bombDuration;
            if (isHeld || double.IsFinite(press) || hasHitBomb || hasHeldBomb)
            {
                frame.Effects.Add(new PlaybackChartViewerEffectAt(lane.Lane, isHeld ? heldAge : press,
                    hasHitBomb ? hitAge : double.PositiveInfinity, hasHeldBomb ? heldAge : double.PositiveInfinity, isHeld));
            }

            if (judgmentLayout != null && hitAge < PlaybackChartViewerJudgmentAt.VisibleSeconds
                && judgmentLayout.TryGetJudgmentLane(lane.Lane, out PlaybackChartViewerJudgmentLane target))
            {
                var hit = new JudgedHit(lane.Hits[hitIndex], target.Order + 1, hitAge);
                if (hit.IsLaterThan(latestHits[target.Group]))
                {
                    latestHits[target.Group] = hit;
                }
            }
        }

        if (judgmentLayout != null)
        {
            AddJudgments(judgmentLayout, latestHits, frame.Judgments);
        }

        bool showsPmsNoteBands = settings.ShowsPmsNoteBands(PlaybackChartViewerPlacement.IsPms(LaneMode));
        foreach (PlaybackChartViewerPointIndex index in points)
        {
            index.Collect(view, start, upper, frame, showsPmsNoteBands);
        }

        CollectAnnotations(view, start, upper, frame);

        if (view.Mode == PlaybackChartViewerMode.Beat && settings.MeasureLineThickness > 0)
        {
            AddBeatGrid(view, settings.MeasureLineThickness, frame.Grid);
        }
    }

    private void AddJudgments(PlaybackChartViewerLanes layout, ReadOnlySpan<JudgedHit> hits,
        List<PlaybackChartViewerJudgmentAt> judgments)
    {
        int lastGroup = -1;
        if (layout.IsPopn)
        {
            JudgedHit last = default;
            for (int group = 0; group < hits.Length; group++)
            {
                if (hits[group].IsLaterThan(last))
                {
                    lastGroup = group;
                    last = hits[group];
                }
            }
        }

        for (int group = 0; group < hits.Length; group++)
        {
            JudgedHit hit = hits[group];
            if (hit.Order == 0)
            {
                continue;
            }

            long? combo = !layout.IsPopn || group == lastGroup ? CountCombo(hit, layout) : null;
            judgments.Add(new PlaybackChartViewerJudgmentAt(group, hit.Age, combo));
        }
    }

    private long CountCombo(JudgedHit hit, PlaybackChartViewerLanes layout)
    {
        // 左側と当該レーンの同時刻打点は全件含め、右側では同時刻直前までを数えます。
        // 累計や直近の打点の列を別途保持せず、既存のレーン別索引から復元します。
        long count = 0;
        foreach (LaneNotes lane in lanes)
        {
            if (layout.TryGetJudgmentLane(lane.Lane, out PlaybackChartViewerJudgmentLane target))
            {
                count += CountUntil(lane.Hits, hit.Time, includeSameTime: target.Order + 1 <= hit.Order);
            }
        }

        return count;
    }

    private static int CountUntil(TimeSpan[] times, TimeSpan position, bool includeSameTime)
    {
        int left = 0;
        int right = times.Length;
        while (left < right)
        {
            int mid = left + (right - left) / 2;
            if (times[mid] < position || (includeSameTime && times[mid] == position))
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

    // 時刻の逆戻りや飛び越しでも、その時刻までの直近の配送点を索引から復元します。
    private static int LatestIndex<T>(T[] values, T value)
    {
        int index = Array.BinarySearch(values, value);
        return index >= 0 ? index : ~index - 1;
    }

    private readonly record struct JudgedHit(TimeSpan Time, int Order, double Age)
    {
        internal bool IsLaterThan(JudgedHit other) => Order != 0
            && (other.Order == 0 || Time > other.Time || (Time == other.Time && Order > other.Order));
    }

    private readonly record struct LaneNotes(int Lane, TimeSpan[] Presses, TimeSpan[] Hits, PlaybackChartViewerLongIndex? LongIndex);

    private void AddBeatGrid(PlaybackChartViewerProjection view, double thickness, List<PlaybackChartViewerGridLine> lines)
    {
        double low = view.Coordinate(view.Height + thickness);
        double high = view.Coordinate(0);
        int first = Array.BinarySearch(gridEnds, low);
        int i = first >= 0 ? first + 1 : ~first;
        while (i < gridStarts.Length && gridStarts[i] < high)
        {
            double start = gridStarts[i];
            double end = gridEnds[i];
            double index = Math.Max(1, Math.Ceiling((low - start) * 4));
            for (double coordinate = start + index / 4; coordinate < end && coordinate <= high;)
            {
                bool isBeat = index % 4 == 0;
                lines.Add(new PlaybackChartViewerGridLine(view.Y(coordinate), isBeat));
                index++;
                double next = start + index / 4;
                if (next <= coordinate)
                {
                    break;
                }

                coordinate = next;
            }

            i++;
        }
    }
}
