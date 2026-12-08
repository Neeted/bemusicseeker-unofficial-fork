#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Note = Ribbit.BMS.BMSFile.Chart.Note;

namespace Ribbit.BMS;

/// <summary>解析済みの時刻から、通常前進とシークに共通の演奏統計・制御状態を求めます。</summary>
internal sealed class BMSPlayerDisplayIndex
{
    private static readonly TimeSpan DensityWindow = TimeSpan.FromSeconds(1);

    private readonly TimeSpan[][] countTimesByLane;
    private readonly ControlState[] controls;
    private readonly TimeSpan[] measureStarts;

    /// <summary>解析で確定したレーンの時刻と、元の制御順での適用結果を索引にします。</summary>
    internal BMSPlayerDisplayIndex(PlaybackChart chart)
    {
        InitialBpm = chart.DisplayBpm;
        if (chart.Bms is BMSFile bms)
        {
            BMSFile.Measure measures = bms.Measures;
            // 解析後の各レーンは時刻順です。DPの同時打点とLNの両端も一件ずつ保持します。
            countTimesByLane = measures.VisibleNotes1P.Concat(measures.VisibleNotes2P)
                .Concat(measures.LongNotes1P).Concat(measures.LongNotes2P)
                .Select(lane => lane.Select(note => note.AbsoluteTime).ToArray())
                .Where(times => times.Length != 0).ToArray();
            controls = IndexBmsControls(measures);
            measureStarts = measures.Select(measure => measure.Time).ToArray();
        }
        else
        {
            countTimesByLane = [chart.CountTimes.Select(time => time.ToTimeSpan()).ToArray()];
            controls = IndexBmsonControls(chart.Controls);
            measureStarts = chart.Controls
                .Where(control => control.Kind is PlaybackControlKind.BarLine or PlaybackControlKind.InitialBarLine)
                .Select(control => control.Time.ToTimeSpan()).ToArray();
        }
    }

    /// <summary>最初の制御を適用する前のBPMです。</summary>
    internal double InitialBpm { get; }

    /// <summary>時刻までのコンボと、直前1秒間の両端を含むノーツ密度を返します。</summary>
    internal (int Combo, int Density) GetNoteStatisticsAt(TimeSpan time)
    {
        TimeSpan windowStart = time - DensityWindow;
        int combo = 0;
        int beforeWindow = 0;
        foreach (TimeSpan[] countTimes in countTimesByLane)
        {
            combo += FindBoundary(countTimes, time, includeTime: true, static item => item);
            beforeWindow += FindBoundary(countTimes, windowStart, includeTime: false, static item => item);
        }
        return (combo, combo - beforeWindow);
    }

    /// <summary>同時刻の全制御を適用した小節・BPMと、その時刻でのSTOP残り時間を返します。</summary>
    internal (double Bpm, int Measure, TimeSpan StopRemaining) GetControlsAt(TimeSpan time)
    {
        int count = FindBoundary(controls, time, includeTime: true, static state => state.Time);
        if (count == 0)
        {
            return (InitialBpm, 0, TimeSpan.Zero);
        }

        ControlState state = controls[count - 1];
        TimeSpan elapsed = time - state.Time;
        TimeSpan stopRemaining = state.StopRemaining > elapsed ? state.StopRemaining - elapsed : TimeSpan.Zero;
        return (state.Bpm, state.Measure, stopRemaining);
    }

    /// <summary>指定方向にある最寄りの小節頭を返します。同じ時刻の小節頭はまとめて飛ばします。</summary>
    internal TimeSpan? FindAdjacentMeasure(TimeSpan time, bool forward)
    {
        int boundary = FindBoundary(measureStarts, time, includeTime: forward, static item => item);
        int index = forward ? boundary : boundary - 1;
        return index >= 0 && index < measureStarts.Length ? measureStarts[index] : null;
    }

    private ControlState[] IndexBmsControls(BMSFile.Measure measures)
    {
        var states = new List<ControlState>();
        int measure = 0;
        double bpm = InitialBpm;
        foreach (Note control in measures.ControlNotes)
        {
            TimeSpan stop = TimeSpan.Zero;
            switch (control.Type)
            {
                case Note.NoteType.BAR_LINE:
                    if (measure < measures.LastIndex)
                    {
                        measure++;
                    }
                    break;
                case Note.NoteType.BPM when control.Value is int standardBpm:
                    bpm = standardBpm;
                    break;
                case Note.NoteType.EX_BPM when control.Value is BmsNumber extendedBpm:
                    bpm = extendedBpm.ToDouble();
                    break;
                case Note.NoteType.STOP when control.Value is TimeSpan duration:
                    stop = duration;
                    break;
            }
            // BMSは最後に適用された制御が有効なSTOPの場合にだけ残り時間を表示します。
            states.Add(new ControlState(control.AbsoluteTime, bpm, measure, stop));
        }
        return states.ToArray();
    }

    private ControlState[] IndexBmsonControls(IReadOnlyList<PlaybackControl> chartControls)
    {
        var states = new ControlState[chartControls.Count];
        int measure = 0;
        double bpm = InitialBpm;
        TimeSpan stopEnd = TimeSpan.Zero;
        for (int i = 0; i < chartControls.Count; i++)
        {
            PlaybackControl control = chartControls[i];
            var time = control.Time.ToTimeSpan();
            switch (control.Kind)
            {
                case PlaybackControlKind.Bpm:
                    bpm = control.Bpm;
                    break;
                case PlaybackControlKind.BarLine:
                    measure++;
                    break;
                case PlaybackControlKind.Stop:
                    stopEnd = (control.Time + control.Stop).ToTimeSpan();
                    break;
            }
            // 初期線は小節を進めず、新しいSTOP以外の制御は以前のSTOPの終端を変えません。
            TimeSpan stop = stopEnd > time ? stopEnd - time : TimeSpan.Zero;
            states[i] = new ControlState(time, bpm, measure, stop);
        }
        return states;
    }

    private static int FindBoundary<T>(T[] items, TimeSpan time, bool includeTime, Func<T, TimeSpan> timeOf)
    {
        int start = 0;
        int end = items.Length;
        while (start < end)
        {
            int middle = start + (end - start) / 2;
            TimeSpan itemTime = timeOf(items[middle]);
            if (itemTime < time || (includeTime && itemTime == time))
            {
                start = middle + 1;
            }
            else
            {
                end = middle;
            }
        }
        return start;
    }

    private readonly record struct ControlState(TimeSpan Time, double Bpm, int Measure, TimeSpan StopRemaining);
}
