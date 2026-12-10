#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Threading;
using Ribbit.Math;

namespace Ribbit.BMS;

internal static partial class BmsonPlaybackParser
{
    /// <summary>採用したbmsonのモード名を表示用のレーン配置へ変換します。</summary>
    internal static PlaybackLaneMode GetDisplayMode(string mode) => mode.Trim().ToLowerInvariant() switch
    {
        "beat-5k" => PlaybackLaneMode.Beat5,
        "beat-7k" => PlaybackLaneMode.Beat7,
        "beat-10k" => PlaybackLaneMode.Beat10,
        "beat-14k" => PlaybackLaneMode.Beat14,
        "popn-5k" => PlaybackLaneMode.Popn5,
        "popn-9k" => PlaybackLaneMode.Popn9,
        "keyboard-24k" => PlaybackLaneMode.Keyboard24,
        "keyboard-24k-double" => PlaybackLaneMode.Keyboard48,
        _ => PlaybackLaneMode.Unsupported,
    };

    private static int GetDisplayLane(PlaybackLaneMode mode, BigInteger x)
    {
        if (x < 1 || x > 52)
        {
            return 0;
        }

        int lane = (int)x;
        bool supported = mode switch
        {
            PlaybackLaneMode.Beat5 => lane is <= 5 or 8,
            PlaybackLaneMode.Beat7 => lane <= 8,
            PlaybackLaneMode.Beat10 => lane is <= 5 or 8 or (>= 9 and <= 13) or 16,
            PlaybackLaneMode.Beat14 => lane <= 16,
            PlaybackLaneMode.Popn5 => lane <= 5,
            PlaybackLaneMode.Popn9 => lane <= 9,
            PlaybackLaneMode.Keyboard24 => lane <= 26,
            PlaybackLaneMode.Keyboard48 => true,
            _ => false,
        };
        return supported ? lane : 0;
    }

    private static bool TryDisplayNumber(JsonElement value, out Fraction number)
    {
        number = default;
        if (value.ValueKind is not (JsonValueKind.Number or JsonValueKind.String))
        {
            return false;
        }

        try
        {
            number = Number(value);
            return true;
        }
        catch (Exception exception) when (exception is InvalidDataException or FormatException or ArithmeticException or InvalidOperationException)
        {
            // 表示にのみ使う値の不正は、パーサーの必須入力の失敗と分けます。
            return false;
        }
    }

    private static bool TryDisplayPosition(JsonElement value, out BigInteger position)
    {
        bool success = TryDisplayNumber(value, out Fraction number) && number >= Fraction.Zero && number.Denominator.IsOne;
        position = number.Numerator;
        return success;
    }

    private static PlaybackNoteKind ReadLongKind(JsonElement value, PlaybackNoteKind fallback) =>
        TryDisplayPosition(value, out BigInteger kind) && kind >= 1 && kind <= 3
            ? PlaybackDisplayNote.GetLongKind((int)kind) : fallback;

    private static IEnumerable<JsonElement> DisplayArray(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];

    private static void ReadDisplayNotes(JsonElement root, string name, PlaybackNoteKind kind,
        PlaybackLaneMode mode, List<DisplayNote> displayNotes)
    {
        if (mode == PlaybackLaneMode.Unsupported)
        {
            return;
        }

        foreach (JsonElement channel in DisplayArray(Get(root, name)))
        {
            foreach (JsonElement note in DisplayArray(Get(channel, "notes")))
            {
                if (TryDisplayPosition(Get(note, "x"), out BigInteger x) && GetDisplayLane(mode, x) is int lane and not 0
                    && TryDisplayPosition(Get(note, "y"), out BigInteger y))
                {
                    displayNotes.Add(new DisplayNote(lane, kind, y, y));
                }
            }
        }
    }

    private static DisplayScroll[] ReadDisplayScrolls(JsonElement root)
    {
        var scrolls = new List<DisplayScroll>();
        foreach (JsonElement item in DisplayArray(Get(root, "scroll_events")))
        {
            if (TryDisplayPosition(Get(item, "y"), out BigInteger pulse) && TryDisplayNumber(Get(item, "rate"), out Fraction value))
            {
                double rate = value.ToDouble();
                if (double.IsFinite(rate))
                {
                    scrolls.Add(new DisplayScroll(pulse, rate));
                }
            }
        }

        return [.. scrolls.OrderBy(scroll => scroll.Pulse)];
    }

    private static BgaSource? ReadDisplayBga(JsonElement bga)
    {
        if (bga.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var names = new Dictionary<BigInteger, string>();
        foreach (JsonElement header in DisplayArray(Alias(bga, "bga_header", "bgaHeader")))
        {
            JsonElement name = Get(header, "name");
            if (name.ValueKind == JsonValueKind.String && TryDisplayPosition(Alias(header, "id", "ID"), out BigInteger id))
            {
                try
                {
                    if (name.GetString() is string fileName && !string.IsNullOrWhiteSpace(fileName))
                    {
                        names[id] = fileName;
                    }
                }
                catch (InvalidOperationException)
                {
                    // 宣言名の文字列を復号できない場合も、音声に必要な情報は有効です。
                }
            }
        }

        DisplayBgaEvent[] ReadLayer(JsonElement layer)
        {
            var events = new Dictionary<BigInteger, string?>();
            foreach (JsonElement item in DisplayArray(layer))
            {
                if (TryDisplayPosition(Get(item, "y"), out BigInteger pulse)
                    && TryDisplayPosition(Alias(item, "id", "ID"), out BigInteger id))
                {
                    events[pulse] = names.GetValueOrDefault(id);
                }
            }
            return [.. events.OrderBy(entry => entry.Key).Select(entry => new DisplayBgaEvent(entry.Key, entry.Value))];
        }

        return new BgaSource(ReadLayer(Alias(bga, "bga_events", "bgaNotes")), ReadLayer(Alias(bga, "layer_events", "layerNotes")));
    }

    private readonly record struct DisplayNote(int Lane, PlaybackNoteKind Kind, BigInteger Start, BigInteger End);
    private readonly record struct DisplayScroll(BigInteger Pulse, double Rate);
    private readonly record struct DisplayBgaEvent(BigInteger Pulse, string? FileName);
    private readonly record struct BgaSource(DisplayBgaEvent[] Base, DisplayBgaEvent[] Layer);

    // 解析済みの採否と時計を所有し、元のJSONやレーン競合の検索集合を再生中まで保持しません。
    private sealed class DisplaySource(PlaybackLaneMode mode, double initialBpm, PulseClock clock,
        DisplayNote[] sourceNotes, BigInteger[]? linePulses, int generatedLineCount, DisplayScroll[] scrolls, BgaSource? bga)
    {
        private double BeatAt(BigInteger pulse) => (new Fraction(pulse, BigInteger.One) / clock.Resolution).ToDouble();

        private PlaybackDisplayPoint PointAt(BigInteger pulse, out Fraction bpm) =>
            new(BeatAt(pulse), clock.TimeAt(pulse, out bpm).ToTimeSpan());

        internal PlaybackDisplayData Create(CancellationToken cancellationToken)
        {
            var mainBpm = new MainBpmSelection();
            var controls = new List<PlaybackDisplayControl>();
            int scrollIndex = 0;
            foreach (Anchor anchor in clock.Anchors)
            {
                cancellationToken.ThrowIfCancellationRequested();
                while (scrollIndex < scrolls.Length && scrolls[scrollIndex].Pulse < anchor.Pulse)
                {
                    AddScroll(scrolls[scrollIndex++]);
                }

                double bpm = anchor.Bpm.ToDouble();
                mainBpm.Add(bpm, 0);
                double beat = BeatAt(anchor.Pulse);
                if (!double.IsFinite(beat))
                {
                    continue;
                }

                var point = new PlaybackDisplayPoint(beat, anchor.Arrival.ToTimeSpan());
                if (anchor.ChangesBpm)
                {
                    controls.Add(new PlaybackDisplayControl(point, PlaybackDisplayControlKind.Bpm, bpm));
                }

                PlaybackTime stop = anchor.Departure - anchor.Arrival;
                if (stop.Subticks.Sign > 0)
                {
                    double seconds = (double)stop.Subticks / ((double)PlaybackTime.SubticksPerTick * TimeSpan.TicksPerSecond);
                    controls.Add(new PlaybackDisplayControl(point, PlaybackDisplayControlKind.Stop, seconds));
                }
            }

            while (scrollIndex < scrolls.Length)
            {
                AddScroll(scrolls[scrollIndex++]);
            }

            void AddScroll(DisplayScroll scroll)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    PlaybackDisplayPoint point = PointAt(scroll.Pulse, out _);
                    if (double.IsFinite(point.Beat))
                    {
                        controls.Add(new PlaybackDisplayControl(point, PlaybackDisplayControlKind.Scroll, scroll.Rate));
                    }
                }
                catch (OverflowException)
                {
                    // 音声の終端には含まれない表示位置だけが時刻型の範囲を超えています。
                }
            }

            var notes = new List<PlaybackDisplayNote>(sourceNotes.Length);
            foreach (DisplayNote source in sourceNotes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    PlaybackDisplayPoint start = PointAt(source.Start, out Fraction bpm);
                    bool hasEnd = source.Start != source.End;
                    Fraction endBpm = bpm;
                    PlaybackDisplayPoint end = hasEnd ? PointAt(source.End, out endBpm) : start;
                    if (source.Kind is not (PlaybackNoteKind.Mine or PlaybackNoteKind.Invisible))
                    {
                        mainBpm.Add(bpm.ToDouble(), 1);
                        if (hasEnd && source.Kind is PlaybackNoteKind.Charge or PlaybackNoteKind.HellCharge)
                        {
                            mainBpm.Add(endBpm.ToDouble(), 1);
                        }
                    }

                    if (double.IsFinite(start.Beat) && double.IsFinite(end.Beat))
                    {
                        notes.Add(new PlaybackDisplayNote(source.Lane, source.Kind, start, end));
                    }
                }
                catch (OverflowException) when (source.Kind is PlaybackNoteKind.Mine or PlaybackNoteKind.Invisible)
                {
                    // 追加表示だけの位置は、音声や進行の有効性に影響しません。
                }
            }

            var lines = new List<PlaybackMeasureLine>();
            if (linePulses == null)
            {
                BigInteger step = clock.Resolution.Numerator * 4;
                for (int i = 0; i <= generatedLineCount; i++)
                {
                    AddLine(i, step * i);
                }
            }
            else
            {
                int number = 0;
                foreach (BigInteger pulse in linePulses)
                {
                    AddLine(pulse.IsZero ? 0 : ++number, pulse);
                }
            }

            void AddLine(int number, BigInteger pulse)
            {
                cancellationToken.ThrowIfCancellationRequested();
                PlaybackDisplayPoint point = PointAt(pulse, out _);
                if (double.IsFinite(point.Beat))
                {
                    lines.Add(new PlaybackMeasureLine(number, point));
                }
            }

            return new PlaybackDisplayData(mode, initialBpm, mainBpm.SelectMainBpmInJavaHashMapOrder(initialBpm),
                notes.AsReadOnly(), lines.AsReadOnly(), controls.AsReadOnly());
        }

        /// <summary>採用したpulse時計から、通常再生のBGAの発火を独立に取得します。</summary>
        internal PlaybackBgaTimeline CreateBgaTimeline(CancellationToken cancellationToken)
        {
            if (bga is not { } bgaSource) { return PlaybackBgaTimeline.Empty; }
            PlaybackBgaEvent[] baseEvents = CreateLayer(bgaSource.Base);
            PlaybackBgaEvent[] layerEvents = CreateLayer(bgaSource.Layer);
            return baseEvents.Length == 0 && layerEvents.Length == 0
                ? PlaybackBgaTimeline.Empty
                : new PlaybackBgaTimeline(blackKeyLayers: false, baseEvents, layerEvents, []);

            PlaybackBgaEvent[] CreateLayer(DisplayBgaEvent[] source)
            {
                var events = new List<PlaybackBgaEvent>(source.Length);
                foreach (DisplayBgaEvent item in source)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        events.Add(new PlaybackBgaEvent(clock.TimeAt(item.Pulse).ToTimeSpan(), item.FileName));
                    }
                    catch (OverflowException)
                    {
                        // 音声の終端に含まれないBGAだけの位置は、再生可能な時計の範囲外なら省きます。
                    }
                }
                return [.. events];
            }
        }
    }
}
