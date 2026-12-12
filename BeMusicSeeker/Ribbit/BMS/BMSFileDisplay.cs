#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Ribbit.Math;
using NoteType = Ribbit.BMS.BMSFile.Chart.Note.NoteType;

namespace Ribbit.BMS;

public partial class BMSFile
{
    private bool displayHasSecondPlayer;
    private bool displayHasSevenKeys;
    private PlaybackNoteKind displayLongNoteKind = PlaybackNoteKind.Long;
    private readonly Dictionary<int, List<ChartScroll>> displayScrolls = [];
    private PlaybackBgaEvent[] displayBgaUpper = [];

    private readonly record struct ChartScroll(Fraction Position, double Value, TimeSpan Time = default);
    private readonly record struct ChartBga(int Measure, Fraction Position, int Id);

    private static void AddUpperBgaReferences(List<ChartBga> references, int measure, string data)
    {
        int count = data.Length / 2;
        for (int i = 0; i < count; i++)
        {
            string id = data.Substring(i * 2, 2);
            if (id != "00" && id.IsBMSBase64())
            {
                references.Add(new ChartBga(measure, new Fraction(i, count), BMSBase64.ToInt(id)));
            }
        }
    }

    /// <summary>採用枝の小節と標準・LR2時計から、通常再生のBGAの発火を取得します。</summary>
    internal PlaybackBgaTimeline CreateBgaTimeline(CancellationToken cancellationToken)
    {
        Lr2PlaybackClock? clock = Lr2Clock;
        PlaybackBgaEvent[] baseEvents = CreateLayer(Measures.BgaBaseNotes);
        PlaybackBgaEvent[] layerEvents = CreateLayer(Measures.BgaLayerNotes);
        PlaybackBgaEvent[] upperEvents = clock is null ? displayBgaUpper : OrderDispatchedEvents(displayBgaUpper, clock);
        return baseEvents.Length == 0 && layerEvents.Length == 0 && upperEvents.Length == 0
            ? PlaybackBgaTimeline.Empty
            : new PlaybackBgaTimeline(blackKeyLayers: true, baseEvents, layerEvents, upperEvents);

        PlaybackBgaEvent[] CreateLayer(Measure.AllNotes notes)
        {
            IEnumerable<PlaybackBgaEvent> events = notes.Select(note =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new PlaybackBgaEvent(note.AbsoluteTime, BmpArray[note.Index]);
            });
            return clock == null ? events.ToArray() : OrderDispatchedEvents(events, clock);
        }

        PlaybackBgaEvent[] OrderDispatchedEvents(IEnumerable<PlaybackBgaEvent> events, Lr2PlaybackClock lr2Clock)
        {
            // 負STOPで発火順が入れ替わります。同時刻は譜面順を保ち、素材未定義の発火も層の消去に使います。
            return events.Where(item =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return lr2Clock.IsDispatched(item.Start);
            }).OrderBy(item => item.Start).ToArray();
        }
    }

    private static int? GetDisplayScrollId(string id) =>
        id is not "00" && id.Length == 2 && char.IsAsciiLetterOrDigit(id[0]) && char.IsAsciiLetterOrDigit(id[1])
            ? BMSBase64.ToInt(id) : null;

    private static void AddDisplayScrollReferences(List<(int Measure, Fraction Position, int Id)> references,
        int measure, string data)
    {
        int count = data.Length / 2;
        for (int i = 0; i < count; i++)
        {
            if (GetDisplayScrollId(data.Substring(i * 2, 2)) is int id)
            {
                references.Add((measure, new Fraction(i, count), id));
            }
        }
    }

    private void PrepareDisplayScrolls(List<(int Id, double Value)> definitions,
        List<(int Measure, Fraction Position, int Id)> references, bool preserveCase)
    {
        int Map(int id) => preserveCase ? id : BMSBase64.MapToBase36Subset[id];
        var values = new Dictionary<int, double>();
        foreach ((int id, double value) in definitions)
        {
            values[Map(id)] = value;
        }

        foreach ((int measure, Fraction position, int id) in references.OrderBy(reference => reference.Position))
        {
            // SCだけの後続小節は音声の終端へ追加せず、既存の小節内にある制御を保持します。
            if (measure <= Measures.LastIndex && values.TryGetValue(Map(id), out double value))
            {
                if (!displayScrolls.TryGetValue(measure, out List<ChartScroll>? scrolls))
                {
                    displayScrolls.Add(measure, scrolls = []);
                }

                scrolls.Add(new ChartScroll(position, value));
            }
        }
    }

    private static bool IsSecondPlayer(NoteType group) => group is NoteType.NOTE_2P_VISIBLE_ALL
        or NoteType.NOTE_2P_INVISIBLE_ALL or NoteType.NOTE_2P_LONG_START_ALL or NoteType.NOTE_2P_LONG_END_ALL
        or NoteType.NOTE_2P_BOMB_ALL;

    private void ObserveDisplayLane(NoteType type)
    {
        int key = (int)(type & NoteType.NOTE_KEYNUM_MASK);
        NoteType group = type & NoteType.NOTE_TYPE_MASK;
        if (group != NoteType.NOTE_NONKEYS_ALL)
        {
            displayHasSevenKeys |= key is 8 or 9;
            displayHasSecondPlayer |= IsSecondPlayer(group);
        }
    }

    private static int GetDisplayLane(PlaybackLaneMode mode, bool secondPlayer, int key)
    {
        if (mode == PlaybackLaneMode.Popn9)
        {
            return secondPlayer
                ? (key is >= 2 and <= 5 ? key + 4 : 0)
                : (key is >= 1 and <= 5 ? key : 0);
        }

        int lane = key switch
        {
            >= 1 and <= 5 => key,
            6 => 8,
            8 or 9 => key - 2,
            _ => 0,
        };
        return lane != 0 && secondPlayer ? lane + 8 : lane;
    }

    /// <summary>採用枝の2P・拡張鍵チャンネルとPMS拡張子から確定したレーン配置です。</summary>
    internal PlaybackLaneMode DisplayLaneMode => string.Equals(System.IO.Path.GetExtension(Path), ".pms", StringComparison.OrdinalIgnoreCase)
        ? PlaybackLaneMode.Popn9
        : (displayHasSecondPlayer, displayHasSevenKeys) switch
        {
            (false, false) => PlaybackLaneMode.Beat5,
            (false, true) => PlaybackLaneMode.Beat7,
            (true, false) => PlaybackLaneMode.Beat10,
            _ => PlaybackLaneMode.Beat14,
        };

    /// <summary>採用済みノーツと制御の元位置・確定時刻から、物理配置を組み立てます。</summary>
    internal PlaybackDisplayData CreateDisplayData(CancellationToken cancellationToken)
    {
        PlaybackLaneMode mode = DisplayLaneMode;
        double initialBpm = Lr2Clock?.StartBpm ?? Bpm?.ToDouble() ?? 0;
        double currentBpm = initialBpm;
        var mainBpm = new MainBpmSelection();
        var notes = new List<PlaybackDisplayNote>();
        var measures = new List<PlaybackMeasureLine>();
        var controls = new List<PlaybackDisplayControl>();
        var bpmChanges = new List<(Fraction Position, double Bpm)>();
        int?[] longHeads = new int?[17];
        Fraction measureBeat = Fraction.Zero;
        foreach (Chart measure in Measures)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Fraction measureLength = 4 * measure.Length.FiniteValue.GetValueOrDefault();
            PlaybackDisplayPoint Point(Fraction position, TimeSpan time) =>
                new((measureBeat + measureLength * position).ToDouble(), time);
            measures.Add(new PlaybackMeasureLine(measure.Index, Point(Fraction.Zero, measure.Time)));
            double measureBpm = currentBpm;
            bpmChanges.Clear();
            List<ChartScroll>? scrolls = Lr2Clock == null ? displayScrolls.GetValueOrDefault(measure.Index) : null;
            int scrollIndex = 0;
            for (int controlIndex = 0; controlIndex < measure.Control.Count; controlIndex++)
            {
                Chart.Note control = measure.Control[controlIndex];
                cancellationToken.ThrowIfCancellationRequested();
                while (scrolls != null && scrollIndex < scrolls.Count && scrolls[scrollIndex].Position < control.Position)
                {
                    AddScroll(scrolls[scrollIndex++]);
                }

                PlaybackDisplayPoint point = Point(control.Position, control.AbsoluteTime);
                switch (control.Type)
                {
                    case NoteType.BPM when control.Value is int bpm:
                        AddBpm(bpm, control.Position, point);
                        break;
                    case NoteType.EX_BPM when control.Value is BmsNumber bpm:
                        AddBpm(bpm.ToDouble(), control.Position, point);
                        break;
                    case NoteType.STOP when control.Value is TimeSpan stop:
                        // 同位置の最後のSTOPだけが進行に作用します。最後が未定義の場合も先行分は残しません。
                        int nextControl = controlIndex + 1;
                        if (nextControl == measure.Control.Count || measure.Control[nextControl].Type != NoteType.STOP
                            || measure.Control[nextControl].Position != control.Position)
                        {
                            controls.Add(new PlaybackDisplayControl(point, PlaybackDisplayControlKind.Stop, stop.TotalSeconds));
                        }

                        break;
                }
            }

            while (scrolls != null && scrollIndex < scrolls.Count)
            {
                AddScroll(scrolls[scrollIndex++]);
            }

            void AddScroll(ChartScroll scroll)
            {
                cancellationToken.ThrowIfCancellationRequested();
                controls.Add(new PlaybackDisplayControl(Point(scroll.Position, scroll.Time), PlaybackDisplayControlKind.Scroll, scroll.Value));
            }
            void AddBpm(double bpm, Fraction position, PlaybackDisplayPoint point)
            {
                currentBpm = Lr2Clock == null ? bpm : System.Math.Abs(bpm);
                controls.Add(new PlaybackDisplayControl(point, PlaybackDisplayControlKind.Bpm, bpm));
                if (bpmChanges.Count > 0 && bpmChanges[^1].Position == position)
                {
                    bpmChanges[^1] = (position, currentBpm);
                }
                else
                {
                    bpmChanges.Add((position, currentBpm));
                }
            }

            if (bpmChanges.Count == 0 || bpmChanges[0].Position != Fraction.Zero)
            {
                mainBpm.Add(measureBpm, 0);
            }

            foreach ((Fraction _, double bpm) in bpmChanges)
            {
                mainBpm.Add(bpm, 0);
            }

            foreach (Func<IList<Chart.Note>> laneNotes in measure.GetPropertiesAllNotes)
            {
                int nextBpm = 0;
                double laneBpm = measureBpm;
                foreach (Chart.Note note in laneNotes())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    NoteType group = note.Type & NoteType.NOTE_TYPE_MASK;
                    if (group == NoteType.NOTE_NONKEYS_ALL)
                    {
                        continue;
                    }

                    int lane = GetDisplayLane(mode, IsSecondPlayer(group), (int)(note.Type & NoteType.NOTE_KEYNUM_MASK));
                    if (lane == 0)
                    {
                        continue;
                    }

                    PlaybackDisplayPoint point = Point(note.Position, note.AbsoluteTime);
                    while (nextBpm < bpmChanges.Count && bpmChanges[nextBpm].Position <= note.Position)
                    {
                        laneBpm = bpmChanges[nextBpm++].Bpm;
                    }

                    switch (group)
                    {
                        case NoteType.NOTE_1P_VISIBLE_ALL:
                        case NoteType.NOTE_2P_VISIBLE_ALL:
                            mainBpm.Add(laneBpm, 1);
                            notes.Add(new PlaybackDisplayNote(lane, PlaybackNoteKind.Normal, point, point));
                            break;
                        case NoteType.NOTE_1P_LONG_START_ALL:
                        case NoteType.NOTE_2P_LONG_START_ALL:
                            mainBpm.Add(laneBpm, 1);
                            longHeads[lane] = notes.Count;
                            notes.Add(new PlaybackDisplayNote(lane, displayLongNoteKind, point, point));
                            break;
                        case NoteType.NOTE_1P_LONG_END_ALL:
                        case NoteType.NOTE_2P_LONG_END_ALL:
                            if (longHeads[lane] is int head)
                            {
                                if (displayLongNoteKind is PlaybackNoteKind.Charge or PlaybackNoteKind.HellCharge)
                                {
                                    mainBpm.Add(laneBpm, 1);
                                }

                                notes[head] = notes[head] with { End = point };
                                longHeads[lane] = null;
                            }

                            break;
                        case NoteType.NOTE_1P_BOMB_ALL:
                        case NoteType.NOTE_2P_BOMB_ALL:
                            notes.Add(new PlaybackDisplayNote(lane, PlaybackNoteKind.Mine, point, point));
                            break;
                        case NoteType.NOTE_1P_INVISIBLE_ALL:
                        case NoteType.NOTE_2P_INVISIBLE_ALL:
                            notes.Add(new PlaybackDisplayNote(lane, PlaybackNoteKind.Invisible, point, point));
                            break;
                    }
                }
            }

            measureBeat += measureLength;
        }

        return new PlaybackDisplayData(mode, initialBpm, mainBpm.SelectMainBpmInJavaHashMapOrder(initialBpm),
            notes.AsReadOnly(), measures.AsReadOnly(), controls.AsReadOnly())
        {
            Lr2Clock = Lr2Clock,
        };
    }
}
