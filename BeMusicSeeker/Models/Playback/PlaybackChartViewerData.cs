#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using Ribbit.BMS;

namespace BeMusicSeeker.Models;

/// <summary>拍表示で小節線の間に置く補助線です。</summary>
internal readonly record struct PlaybackChartViewerGridLine(double Y, bool IsBeat);

/// <summary>一回の描画に使う作業領域です。譜面索引や曲内時計の状態を所有しません。</summary>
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

    private readonly HashSet<(int Lane, PlaybackChartViewerMarkKind Kind, int Row)> occupiedRows = [];

    /// <summary>同じレーン・種別の点を各物理画素行へ一度だけ登録します。</summary>
    internal void AddMark(PlaybackChartViewerMarkAt mark)
    {
        if (occupiedRows.Add((mark.Lane, mark.Kind, Projection.Row(mark.Y))))
        {
            Marks.Add(mark);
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
        occupiedRows.Clear();
    }
}

/// <summary>採用済みの譜面から作る変更不能な表示索引です。表示方式や設定の切替では作り直しません。</summary>
internal sealed class PlaybackChartViewerData
{
    private readonly PlaybackChartViewerAxes axes;
    private readonly TimeSpan? reverseTime;
    private readonly PlaybackChartViewerGameCutoff cutoff;
    private readonly PlaybackChartViewerPointIndex[] points;
    private readonly PlaybackChartViewerLongIndex[] longs;
    private readonly double[] gridStarts;
    private readonly double[] gridEnds;

    /// <summary>再生側から得た譜面だけを使用し、準備中の曲替えに伴う取消を受けます。</summary>
    internal PlaybackChartViewerData(PlaybackDisplayData source, CancellationToken cancellationToken = default, TimeSpan? duration = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LaneMode = source.Mode;
        Bga = source.Bga;
        reverseTime = source.Lr2Clock?.ReverseTime;
        Density = new PlaybackChartViewerDensity(source, cancellationToken, duration ?? source.Duration);
        axes = new PlaybackChartViewerAxes(source, cancellationToken);
        var timeline = new List<PlaybackChartViewerPoint>(source.Notes.Count);
        var markGroups = new Dictionary<(int Lane, PlaybackChartViewerMarkKind Kind), List<PlaybackChartViewerMark>>();
        var longGroups = new Dictionary<int, List<PlaybackChartViewerLong>>();

        var starts = new List<double>();
        var ends = new List<double>();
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

                previousMeasure = beat;
            }
        }

        if (double.IsFinite(previousMeasure))
        {
            starts.Add(previousMeasure);
            ends.Add(double.PositiveInfinity);
        }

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
            if (kind is not (PlaybackChartViewerMarkKind.Long or PlaybackChartViewerMarkKind.Charge or PlaybackChartViewerMarkKind.HellCharge)
                || note.Start == note.End)
            {
                continue;
            }

            PlaybackChartViewerPoint tail = axes.Project(note.End);
            if (kind == PlaybackChartViewerMarkKind.Long)
            {
                timeline.Add(tail);
            }
            else
            {
                AddMark(note.Lane, kind, tail);
            }

            if (!longGroups.TryGetValue(note.Lane, out List<PlaybackChartViewerLong>? group))
            {
                group = [];
                longGroups.Add(note.Lane, group);
            }

            group.Add(new PlaybackChartViewerLong(head, tail, kind));
        }

        cutoff = new PlaybackChartViewerGameCutoff(timeline, cancellationToken);
        points = new PlaybackChartViewerPointIndex[markGroups.Count];
        int i = 0;
        foreach (((int lane, PlaybackChartViewerMarkKind kind), List<PlaybackChartViewerMark> group) in markGroups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            points[i++] = new PlaybackChartViewerPointIndex(lane, kind, group, cancellationToken);
        }

        longs = new PlaybackChartViewerLongIndex[longGroups.Count];
        i = 0;
        foreach ((int lane, List<PlaybackChartViewerLong> group) in longGroups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            longs[i++] = new PlaybackChartViewerLongIndex(lane, group, source.Lr2Clock != null, cancellationToken);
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

    /// <summary>表示中の譜面と同じ採用枝・時計で発火するBGAの時系列です。</summary>
    internal PlaybackBgaTimeline Bga { get; }

    /// <summary>秒別密度です。グラフの横軸は再生の曲長に従います。</summary>
    internal PlaybackChartViewerDensity Density { get; }

    /// <summary>演奏の基準表示に使う、採用譜面の元BPMです。</summary>
    internal PlaybackChartViewerSpeeds Speeds => Density.SpeedTimeline.Speeds;

    /// <summary>最新時刻の描画に必要な幾何だけを、再利用可能な出力に集めます。</summary>
    internal void Collect(TimeSpan position, double height, double dpi, PlaybackChartViewerSettings settings, PlaybackChartViewerFrame frame)
    {
        PlaybackChartViewerProjection view = axes.At(position, height, dpi, settings);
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

        foreach (PlaybackChartViewerLongIndex index in longs)
        {
            index.Collect(view, start, upper, frame);
        }

        foreach (PlaybackChartViewerPointIndex index in points)
        {
            index.Collect(view, start, upper, frame);
        }

        if (view.Mode == PlaybackChartViewerMode.Beat)
        {
            AddBeatGrid(view, settings.MeasureLineThickness, frame.Grid);
        }
    }

    private void AddBeatGrid(PlaybackChartViewerProjection view, double thickness, List<PlaybackChartViewerGridLine> lines)
    {
        double low = view.Coordinate(view.Height + thickness / 2);
        double high = view.Coordinate(-thickness / 2);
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
