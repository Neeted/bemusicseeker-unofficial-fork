#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using Ribbit.Math;

namespace Ribbit.BMS;

public partial class BMSFile
{
    /// <summary>内蔵再生でLR2互換を選んだ譜面の表示・配送時計です。標準の解析ではnullです。</summary>
    internal Lr2PlaybackClock? Lr2Clock { get; private set; }

    private static bool IsLr2TimingReference(Chart.Note.NoteType type) =>
        type is Chart.Note.NoteType.EX_BPM or Chart.Note.NoteType.STOP;

    private sealed class Lr2TimingDefinitions
    {
        // LR2のatof / atolに合わせ、末尾の文字は数値の先頭部分の解釈に含めません。
        private static readonly Regex FloatPrefix = new(
            @"^\s*[+-]?(?:[0-9]+(?:\.[0-9]*)?(?:[eE][+-]?[0-9]+)?|\.[0-9]+(?:[eE][+-]?[0-9]+)?|inf(?:inity)?|nan)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex IntegerPrefix = new(@"^\s*[+-]?[0-9]+");

        private readonly double?[] bpms = new double?[BMSBase36.MaxValue + 1];
        private readonly int?[] stops = new int?[BMSBase36.MaxValue + 1];

        public double InitialBpm { get; set; }

        public static double ParseBpm(string value)
        {
            string prefix = FloatPrefix.Match(value).Value.TrimStart();
            if (prefix.TrimStart('+', '-').Equals("inf", StringComparison.OrdinalIgnoreCase))
            {
                return prefix[0] == '-' ? double.NegativeInfinity : double.PositiveInfinity;
            }
            return double.TryParse(prefix, NumberStyles.Float, CultureInfo.InvariantCulture, out double bpm) ? bpm : 0;
        }

        public void DefineBpm(string id, string value)
        {
            if (id != "00" && id.IsBMSBase36())
            {
                bpms[BMSBase36.ToInt(id)] = ParseBpm(value);
            }
        }

        public void DefineStop(string id, string value)
        {
            if (id == "00" || !id.IsBMSBase36())
            {
                return;
            }
            string prefix = IntegerPrefix.Match(value).Value.TrimStart();
            if (prefix.Length == 0 || prefix[0] == '-')
            {
                return;
            }
            // LR2のatolはWindowsの符号付き32bit longを返します。
            int stop = int.TryParse(prefix, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
                ? parsed : int.MaxValue;
            if (stop > 0)
            {
                stops[BMSBase36.ToInt(id)] = stop;
            }
        }

        public double GetBpm(int index) => bpms[index] ?? -1;
        public int GetStop(int index) => stops[index] ?? -1;
    }

    private static ArithmeticException UnsupportedLr2Timing(string command) =>
        new(string.Format(CultureInfo.CurrentCulture, BeMusicSeeker.Properties.Resources.Lr2PlaybackTimingUnsupportedValue, command));

    private static TimeSpan ToLr2Time(double ticks, string command) =>
        TryToLr2Time(ticks, out TimeSpan time) ? time : throw UnsupportedLr2Timing(command);

    private static bool TryToLr2Time(double ticks, out TimeSpan time)
    {
        double rounded = System.Math.Round(ticks);
        // doubleにするとlong.MaxValueは2^63になるため、上限は排他的にします。
        if (rounded >= long.MinValue && rounded < -(double)long.MinValue)
        {
            time = TimeSpan.FromTicks((long)rounded);
            return true;
        }
        time = default;
        return false;
    }

    private static BmsNumber ToLr2BmsNumber(double bpm)
    {
        // 既にatof相当で確定した有限値の符号と精度を、そのままBmsNumberへ移します。
        long bits = BitConverter.DoubleToInt64Bits(bpm);
        int storedExponent = (int)((bits >> 52) & 0x7ff);
        long mantissa = bits & ((1L << 52) - 1);
        if (storedExponent != 0)
        {
            mantissa |= 1L << 52;
        }
        if (bits < 0)
        {
            mantissa = -mantissa;
        }
        int exponent = System.Math.Max(1, storedExponent) - 1023 - 52;
        return exponent < 0
            ? new Fraction(mantissa, BigInteger.One << -exponent)
            : new Fraction((BigInteger)mantissa << exponent, BigInteger.One);
    }

    private (Lr2PlaybackClock Clock, PlaybackBgaEvent[] UpperBga) CalculateLr2MeasureTiming(
        Lr2TimingDefinitions definitions, List<ChartBga> upperBga)
    {
        const long TicksPerBeatAtOneBpm = TimeSpan.TicksPerMinute;
        double bpm = definitions.InitialBpm;
        string bpmCommand = "#BPM";
        if (!double.IsFinite(bpm) || bpm < 0)
        {
            throw UnsupportedLr2Timing(bpmCommand);
        }
        Bpm = MinBpm = MaxBpm = bpm > 0 ? ToLr2BmsNumber(bpm) : null;
        double ticks = 0;
        double beat = 0;
        TimeSpan time = TimeSpan.Zero;
        TimeSpan? reverseTime = null;
        var segments = new List<Lr2PlaybackClock.Segment>();
        ChartBga[] bgaReferences = [.. upperBga.OrderBy(note => note.Measure).ThenBy(note => note.Position)];
        var bgaEvents = new List<PlaybackBgaEvent>(bgaReferences.Length);
        int bgaIndex = 0;

        for (int measureIndex = 0; measureIndex <= Measures.LastIndex; measureIndex++)
        {
            Chart measure = Measures[measureIndex];
            measure.Time = time;
            measure.Control = [.. measure.GetPropertiesAllControlNotes.SelectMany(get => get()).OrderByNotes()];
            IList<Chart.Note>[] lanes = [.. measure.GetPropertiesAllNotes.Select(get => get()).Where(lane => lane.Count != 0)];
            int[] cursors = new int[lanes.Length];
            double beatsPerMeasure = 4 * measure.Length.ToDouble();
            if (!double.IsFinite(beatsPerMeasure) || beatsPerMeasure <= 0 || !double.IsFinite(beat + beatsPerMeasure))
            {
                throw UnsupportedLr2Timing($"#{measureIndex:000}02");
            }

            Fraction previousPosition = Fraction.Zero;
            double measureBeat = beat;

            double TicksAt(Fraction position)
            {
                Fraction distance = position - previousPosition;
                if (distance == Fraction.Zero)
                {
                    return ticks;
                }
                if (bpm == 0)
                {
                    throw UnsupportedLr2Timing(bpmCommand);
                }
                return ticks + (distance.ToDouble() * beatsPerMeasure / bpm) * TicksPerBeatAtOneBpm;
            }

            foreach (IGrouping<Fraction, Chart.Note> group in measure.Control.GroupBy(control => control.Position))
            {
                double arrivalTicks = TicksAt(group.Key);
                TimeSpan arrival = ToLr2Time(arrivalTicks, bpmCommand);
                // 同じ位置のノーツ、BGA、小節線はSTOPの加算前に到達します。
                while (bgaIndex < bgaReferences.Length && bgaReferences[bgaIndex].Measure == measureIndex
                    && bgaReferences[bgaIndex].Position <= group.Key)
                {
                    ChartBga note = bgaReferences[bgaIndex++];
                    AddBga(note, note.Position == group.Key ? arrivalTicks : TicksAt(note.Position));
                }
                for (int laneIndex = 0; laneIndex < lanes.Length; laneIndex++)
                {
                    IList<Chart.Note> lane = lanes[laneIndex];
                    while (cursors[laneIndex] < lane.Count && lane[cursors[laneIndex]].Position <= group.Key)
                    {
                        Chart.Note note = lane[cursors[laneIndex]++];
                        note.AbsoluteTime = note.Position == group.Key ? arrival : ToLr2Time(TicksAt(note.Position), bpmCommand);
                    }
                }
                double arrivalBeat = measureBeat + group.Key.ToDouble() * beatsPerMeasure;
                if (arrival > time)
                {
                    segments.Add(new Lr2PlaybackClock.Segment(time, arrival, beat, arrivalBeat, bpm));
                }
                beat = arrivalBeat;
                previousPosition = group.Key;

                double stopTicks = 0;
                string stopCommand = "#STOP";
                foreach (Chart.Note control in group)
                {
                    control.AbsoluteTime = arrival;
                    switch (control.Type)
                    {
                        case Chart.Note.NoteType.BPM when control.Value is int direct && direct > 0:
                            ChangeBpm(direct, $"#{measureIndex:000}03");
                            break;
                        case Chart.Note.NoteType.EX_BPM:
                            double extended = definitions.GetBpm(control.Index);
                            ChangeBpm(extended, "#BPM" + BMSBase36.FromInt(control.Index));
                            control.Value = ToLr2BmsNumber(extended);
                            if (System.Math.Truncate(extended) < 0 && (reverseTime == null || arrival < reverseTime.Value))
                            {
                                reverseTime = arrival;
                            }
                            break;
                        case Chart.Note.NoteType.STOP:
                            stopCommand = "#STOP" + BMSBase36.FromInt(control.Index);
                            if (bpm == 0)
                            {
                                throw UnsupportedLr2Timing(bpmCommand);
                            }
                            // 同位置の最後の09だけが累積を変えます。小節長はSTOPの長さに影響しません。
                            stopTicks = (definitions.GetStop(control.Index) * (TicksPerBeatAtOneBpm / 48d)) / bpm;
                            control.Value = ToLr2Time(stopTicks, stopCommand);
                            break;
                    }
                }

                ticks = arrivalTicks + stopTicks;
                time = stopTicks == 0 ? arrival : ToLr2Time(ticks, stopCommand);
                if (time > arrival)
                {
                    segments.Add(new Lr2PlaybackClock.Segment(arrival, time, beat, beat, 0));
                }
            }
        }

        // 追加レイヤーだけの後続位置は、最後の再開時刻と標準の小節長から求めます。
        while (bgaIndex < bgaReferences.Length)
        {
            ChartBga note = bgaReferences[bgaIndex++];
            double offset = note.Measure - Measures.LastIndex - 1 + note.Position.ToDouble();
            AddBga(note, ticks + (offset * 4 / bpm) * TicksPerBeatAtOneBpm);
        }

        return (new Lr2PlaybackClock(segments, time, beat, bpm, reverseTime, definitions.InitialBpm), [.. bgaEvents]);

        void AddBga(ChartBga note, double eventTicks)
        {
            // 追加レイヤーだけの時刻が範囲外なら、その画像だけを投影から省きます。
            if (TryToLr2Time(eventTicks, out TimeSpan eventTime))
            {
                bgaEvents.Add(new PlaybackBgaEvent(eventTime, BmpArray[IndexMapper[note.Id]]));
            }
        }

        void ChangeBpm(double signedValue, string command)
        {
            if (!double.IsFinite(signedValue) || signedValue == 0)
            {
                throw UnsupportedLr2Timing(command);
            }
            bpm = System.Math.Abs(signedValue);
            bpmCommand = command;
            BmsNumber magnitude = ToLr2BmsNumber(bpm);
            Bpm ??= magnitude;
            if (MinBpm is not BmsNumber min || magnitude.CompareTo(min) < 0)
            {
                MinBpm = magnitude;
            }
            if (MaxBpm is not BmsNumber max || magnitude.CompareTo(max) > 0)
            {
                MaxBpm = magnitude;
            }
        }
    }
}
